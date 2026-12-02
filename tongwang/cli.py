"""Tongwang command line for the currently signed-in local person."""
import argparse
import hashlib
import http.client
import json
import os
import re
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mesh_store import Problem, Store, default_data, nonce_for
from server import ChatHandler, MAX_FILE, PRESENCE_SECONDS, RequestError, now
from skill_package import SKILL, skill_zip

VERSION = "2.0.0"


def arguments():
    class Parser(argparse.ArgumentParser):
        def __init__(self, *args, **kwargs):
            super().__init__(*args, **kwargs)
            self.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="输出 JSON")

        def error(self, message):
            if "--json" in sys.argv or "--jsonl" in sys.argv:
                print(json.dumps({"error": {"code": "INVALID_ARGUMENT", "message": message}}, ensure_ascii=False))
                self.exit(2)
            super().error(message)

    parser = Parser(prog="tongwang", description="同网局域网聊天 CLI")
    parser.add_argument("--version", action="version", version=VERSION)
    top = parser.add_subparsers(dest="command", required=True)

    def action(group, name, description, *params):
        sub = group.add_parser(name, help=description, description=description)
        sub.set_defaults(action=name)
        for param in params:
            sub.add_argument(param)
        return sub

    def group(name, description):
        return top.add_parser(name, help=description).add_subparsers(required=True)

    action(top, "start", "启动本机同网")
    action(top, "status", "查看本机在线状态")
    action(top, "whoami", "查看当前成员身份")
    action(group("profile", "本机身份"), "set-name", "设置本机昵称", "name")
    people = group("people", "查看、搜索已发现的人员")
    for name in ("list", "search", "show"):
        p = action(people, name, {"list":"列出人员","search":"按昵称搜索","show":"查看人员"}[name])
        if name == "show":
            p.add_argument("person")
        else:
            if name == "search":
                p.add_argument("query")
            filt = p.add_mutually_exclusive_group()
            for state in ("online", "offline"):
                filt.add_argument("--" + state, action="store_true")
    rooms = group("rooms", "会话、话题和成员")
    p = action(rooms, "list", "列出我的会话")
    p.add_argument("--unread", action="store_true")
    p.add_argument("--with", dest="peer")
    action(rooms, "search", "按名称搜索会话", "query")
    action(rooms, "show", "查看会话成员和未读数", "room")
    action(rooms, "ref", "输出可供 AI 使用的会话标识", "room").add_argument("--copy", action="store_true")
    action(rooms, "direct", "打开私聊或命名话题", "person").add_argument("--topic")
    p = action(rooms, "group", "创建群聊")
    p.add_argument("--name", required=True)
    p.add_argument("--member", action="append", required=True)
    p.add_argument("--request-id")
    action(rooms, "clear-local", "清除当前成员可见的记录并移出列表", "room")
    p = action(top, "read", "读最近消息、历史或增量", "room")
    f = p.add_mutually_exclusive_group()
    f.add_argument("--before", metavar="H")
    f.add_argument("--after", metavar="C")
    p.add_argument("--limit", type=int, default=20)
    p = action(top, "search", "在一个会话中搜索消息正文", "room", "query")
    p.add_argument("--limit", type=int, default=20)
    for name in ("wait", "watch"):
        p = action(top, name, "等待一批消息" if name == "wait" else "逐条输出后续消息", "room")
        p.add_argument("--after", required=True, metavar="C")
        p.add_argument("--incoming-only", action="store_true", help="只接收其他成员的消息和附件")
        if name == "watch":
            p.add_argument("--jsonl", action="store_true", help="每条事件一行 JSON")
        else:
            p.add_argument("--timeout", type=float, default=30)
    p = action(top, "send", "以当前身份发送文字", "room")
    body = p.add_mutually_exclusive_group(required=True)
    body.add_argument("--text")
    body.add_argument("--stdin", action="store_true")
    p.add_argument("--request-id")
    p = action(top, "send-file", "发送本地附件", "room")
    p.add_argument("--path", required=True, type=Path)
    p.add_argument("--request-id")
    action(top, "download", "下载指定消息的附件", "room", "message").add_argument("--out", required=True, type=Path)
    action(top, "delivery", "查询本人发出的消息的送达状态", "room").add_argument("--message", required=True)
    action(top, "mark-read", "更新当前成员的已读位置", "room").add_argument("--through", required=True)
    skill = group("skill", "下载或读取同网 Skill")
    action(skill, "show", "输出 SKILL.md")
    action(skill, "export", "导出可下载的 Skill 包").add_argument("--out", required=True, type=Path)
    return parser


def node_status(folder):
    try:
        info = json.loads((folder / "node.json").read_text(encoding="utf-8"))
        conn = http.client.HTTPConnection("127.0.0.1", int(info["port"]), timeout=1)
        try:
            conn.request("GET", "/api/local/status")
            response = conn.getresponse()
            data = json.loads(response.read(4096))
            if response.status == 200 and data.get("pid") == info["pid"]:
                return data
        finally:
            conn.close()
    except (OSError, ValueError, KeyError, http.client.HTTPException):
        pass
    return {"running": False, "network_ready": False}


def running(folder):
    return node_status(folder)["running"]


def person_id(db, person):
    row = db.execute("SELECT person FROM peer_keys WHERE key=?", (person.removeprefix("P-"),)).fetchone()
    if not row and re.fullmatch(r"P-L-\d{1,18}", person):
        row = db.execute("SELECT id FROM people WHERE id=?", (int(person[4:]),)).fetchone()
    if not row:
        raise Problem("PERSON_NOT_FOUND", "找不到这个人员。", 404)
    return row[0]


def contacts(db):
    return {r["pid"]: {"id": "P-" + r["key"] if r["key"] else "P-L-" + str(r["pid"]), "name": r["name"],
                       "ip": r["ip"], "online": bool(r["online"]), "last_seen": r["last_seen"]}
            for r in db.execute("""SELECT p.id pid,p.name,p.ip,p.last_seen,k.key,COALESCE(s.seen,0)>=? online
                FROM people p LEFT JOIN peer_keys k ON k.person=p.id LEFT JOIN peer_presence s ON s.person=p.id""",
                                (now()-PRESENCE_SECONDS,))}


def room_list(store, db, me):
    people = contacts(db)
    result = []
    for r in ChatHandler.rooms(db, me):
        members = [people[p] for p in r["members"]]
        name = r["name"] or next((people[p]["name"] for p in r["members"] if p != me), "私聊")
        result.append({"ref": store.public_room(db, r["id"]), "name": name, "kind": r["kind"],
                       "members": members, "unread": r["unread"]})
    return result


def marker(store, room, kind, num):
    scope = hashlib.sha256((store.key + room).encode()).hexdigest()[:16]
    return f"{kind}.{scope}.{num}"


def position(store, room, kind, value):
    match = re.fullmatch(r"[ch]\.[0-9a-f]{16}\.(\d{1,18})", value)
    if not match or marker(store, room, kind, int(match[1])) != value:
        raise Problem("INVALID_CURSOR", "请使用本机在这个会话返回的对应游标。")
    return int(match[1])


def mid_ref(db, mid):
    row = db.execute("SELECT ref FROM peer_messages WHERE mid=?", (mid,)).fetchone()
    return row[0] if row else f"M-L-{mid}"


def find_message(db, member, ref):
    row = db.execute("""SELECT m.* FROM messages m LEFT JOIN peer_messages x ON x.mid=m.id
        WHERE m.room_id=? AND m.id>? AND COALESCE(x.ref,'M-L-'||m.id)=?""",
        (member["room_id"], member["cleared_to"], ref)).fetchone()
    if not row:
        raise Problem("MESSAGE_NOT_FOUND", "找不到这条消息。", 404)
    return row


def page(store, args, after=None):
    ref = args.room
    limit = getattr(args, "limit", 60)
    if not 1 <= limit <= 500:
        raise Problem("INVALID_ARGUMENT", "每页可读取 1–500 条消息。")
    with store.connect() as db:
        db.execute("BEGIN")
        member = store.resolve(db, ref)
        room = member["room_id"]
        sql = """SELECT m.id,m.created_at,m.body,m.file_name,m.file_size,p.name sender,
            COALESCE('P-'||k.key,'P-L-'||p.id) sender_id,COALESCE(x.ref,'M-L-'||m.id) ref
            FROM messages m JOIN people p ON p.id=m.sender_id LEFT JOIN peer_keys k ON k.person=p.id
            LEFT JOIN peer_messages x ON x.mid=m.id WHERE m.room_id=? AND m.id>?"""
        start = position(store, ref, "c", after) if after else 0
        start = max(start, member["cleared_to"])
        values = [room, start]
        incoming_only = getattr(args, "incoming_only", False)
        if incoming_only:
            sql += " AND m.sender_id != ?"
            values.append(member["person_id"])
        if before := getattr(args, "before", None):
            sql += " AND m.id<?"
            values.append(position(store, ref, "h", before))
        if args.command == "search":
            sql += " AND instr(lower(m.body),lower(?))>0"
            values.append(args.query)
        rows = db.execute(sql + (" ORDER BY m.id ASC" if after else " ORDER BY m.id DESC") + " LIMIT ?",
                          (*values, limit + 1)).fetchall()
        more = len(rows) > limit
        rows = rows[:limit]
        if not after:
            rows.reverse()
        next_id = rows[-1]["id"] if rows else start
        if incoming_only and not more:
            # Also consume trailing local messages from the same read snapshot.
            latest = db.execute("SELECT MAX(id) FROM messages WHERE room_id=?", (room,)).fetchone()[0]
            next_id = max(next_id, latest or 0)
        messages = []
        for r in rows:
            messages.append({"id": r["ref"], "sender_id": r["sender_id"], "sender": r["sender"],
                             "created_at": r["created_at"], "body": r["body"], "file_name": r["file_name"],
                             "file_size": r["file_size"], "cursor": marker(store, ref, "c", r["id"])})
        room_info = dict(db.execute("SELECT kind,name FROM rooms WHERE id=?", (room,)).fetchone())
        room_info["ref"] = ref
        if room_info["kind"] == "direct" or not room_info["name"]:
            peer = db.execute("""SELECT p.name, COALESCE(s.seen,0)>=? AS online FROM members a
                JOIN people p ON p.id=a.person_id LEFT JOIN peer_presence s ON s.person=p.id
                WHERE a.room_id=? AND a.person_id!=? LIMIT 1""",
                (now() - PRESENCE_SECONDS, room, member["person_id"])).fetchone()
            room_info["name"] = room_info["name"] or peer["name"]
            if room_info["kind"] == "direct":
                room_info["peer_online"] = bool(peer["online"])
        return {"room": room_info,
                "me": {"id": "P-" + store.key, "name": store.me(db)["name"]}, "messages": messages,
                "more": more, "older_cursor": marker(store, ref, "h", rows[0]["id"]) if rows else None,
                "next_cursor": marker(store, ref, "c", next_id)}


def delivery(db, store, member, msg):
    if msg["sender_id"] != member["person_id"]:
        raise Problem("MESSAGE_NOT_FOUND", "找不到自己发出的这条消息。")
    rows = db.execute("""SELECT p.name,k.key,COALESCE(s.acked,0)>=e.seq done FROM peer_events e
        JOIN members a ON a.room_id=e.room JOIN peer_keys k ON k.person=a.person_id JOIN people p ON p.id=k.person
        LEFT JOIN peer_progress s ON s.key=k.key WHERE e.mid=? AND k.key!=?""", (msg["id"], store.key)).fetchall()
    received = sum(r["done"] for r in rows)
    status = ("delivered" if rows and received == len(rows) else "partial" if received else
              "queued" if rows else "stored")
    return {"id": mid_ref(db, msg["id"]), "status": status,
            "recipients": [{"id": "P-"+r["key"], "name": r["name"], "delivered": bool(r["done"])} for r in rows]}


def atomic_output(target, write):
    target = target.resolve()
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as out:
        tmp = Path(out.name)
        try:
            write(out)
            out.close()
            os.replace(tmp, target)
        finally:
            out.close()
            tmp.unlink(missing_ok=True)
    return {"path": str(target)}


def send(store, args):
    file_path = None
    filename = None
    size = None
    keep = False
    nonce = nonce_for(args.request_id)
    try:
        with store.connect() as db:
            member = store.resolve(db, args.room)
            saved = db.execute("SELECT * FROM messages WHERE room_id=? AND sender_id=? AND nonce=?",
                               (member["room_id"], member["person_id"], nonce)).fetchone()
            if saved:
                return delivery(db, store, member, saved)
        if args.command == "send-file":
            filename = args.path.name
            if not filename or len(filename)>255 or any(ord(c)<32 for c in filename):
                raise Problem("INVALID_ARGUMENT", "无效的文件名。")
            with args.path.open("rb") as source, tempfile.NamedTemporaryFile(dir=store.attachments, delete=False) as out:
                file_path = Path(out.name)
                size = 0
                for block in iter(lambda: source.read(256 * 1024), b""):
                    size += len(block)
                    if size > MAX_FILE:
                        raise Problem("FILE_TOO_LARGE", "单个附件上限为 100 MiB。")
                    out.write(block)
            body = ""
        else:
            body = (sys.stdin.read() if args.stdin else args.text).strip()
            if not 1 <= len(body) <= 4000:
                raise Problem("INVALID_ARGUMENT", "文字消息须为 1–4000 个字符。")
        with store.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            member = store.resolve(db, args.room)
            mid = store.save(db, member["room_id"], member["person_id"], nonce, body,
                             file_path.name if file_path else None, filename, size)
            msg = db.execute("SELECT * FROM messages WHERE id=?", (mid,)).fetchone()
            result = delivery(db, store, member, msg)
        keep = bool(file_path and msg["file_key"] == file_path.name)
        return result
    finally:
        if file_path and not keep:
            file_path.unlink(missing_ok=True)


def execute(args):
    op = args.action
    if args.command == "skill":
        if op == "show":
            return {"skill": SKILL.read_text(encoding="utf-8")}
        return atomic_output(args.out, lambda out: out.write(skill_zip()))
    folder = default_data()
    store = Store(folder)
    if op == "set-name":
        return store.profile(args.name)
    if op == "start" and not running(folder):
        launcher = os.environ.get("TONGWANG_DESKTOP")
        command = [launcher] if launcher and Path(launcher).is_file() else [
            sys.executable, "-B", str(Path(__file__).with_name("node.py")), "--data-dir", str(folder)]
        subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                         creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), start_new_session=os.name!="nt")
        for _ in range(100):
            if running(folder):
                break
            time.sleep(.1)
        else:
            raise Problem("START_FAILED", "本机同网未能启动。")
    if op in ("start", "status", "whoami"):
        with store.connect() as db:
            me = store.me(db, op == "whoami")
            who = {"id": "P-"+store.key, "name": me["name"]} if me else None
        return who if op == "whoami" else dict(node_status(folder), me=who, needs_nickname=not bool(me))
    if args.command == "people":
        with store.connect() as db:
            me = store.me(db)["id"]
            people = contacts(db)
            if op == "show":
                return people[person_id(db, args.person)]
            rows = [p for pid,p in people.items() if pid != me and
                    (not args.online or p["online"]) and (not args.offline or not p["online"]) and
                    (op != "search" or args.query.casefold() in p["name"].casefold())]
            return {"people": sorted(rows, key=lambda p: (not p["online"], p["name"], p["id"]))}
    if args.command == "rooms":
        with store.connect() as db:
            me = store.me(db)["id"]
            if op in ("direct", "group"):
                value = (dict(kind="direct", person=person_id(db, args.person), name=args.topic) if op=="direct" else
                         dict(kind="group", name=args.name, people=[person_id(db,p) for p in args.member],
                              request_id=args.request_id))
                return {"ref": store.public_room(db, store.create(value))}
            if op in ("list", "search", "show"):
                db.execute("BEGIN")
                if op == "show":
                    store.resolve(db, args.room)
                rows = room_list(store, db, me)
                if op == "show":
                    return next(r for r in rows if r["ref"] == args.room)
                if op == "search":
                    rows = [r for r in rows if args.query.casefold() in r["name"].casefold()]
                else:
                    if args.unread:
                        rows = [r for r in rows if r["unread"]]
                    if args.peer:
                        rows = [r for r in rows if r["kind"] == "direct" and any(p["id"] == args.peer for p in r["members"])]
                return {"rooms": rows}
            db.execute("BEGIN IMMEDIATE")
            member = store.resolve(db, args.room)
            if op == "ref":
                if args.copy:
                    subprocess.run(["clip.exe"], input=args.room.encode("utf-16-le"), check=True)
                return {"ref": args.room}
            db.execute("""UPDATE members SET hidden=1, cleared_to=COALESCE((SELECT MAX(id) FROM messages WHERE room_id=?),0),
                       read_to=COALESCE((SELECT MAX(id) FROM messages WHERE room_id=?),0) WHERE room_id=? AND person_id=?""",
                       (member["room_id"], member["room_id"], member["room_id"], me))
            return {"ok": True}
    if op in ("read", "search"):
        return page(store, args, getattr(args, "after", None))
    if op in ("watch", "wait"):
        if op=="wait" and not 0 <= args.timeout <= 86400:
            raise Problem("INVALID_ARGUMENT", "等待时间须在 0–86400 秒内。")
        deadline = time.monotonic() + getattr(args, "timeout", 0)
        cursor = args.after
        while True:
            batch = page(store, args, cursor)
            cursor = batch["next_cursor"]
            offline = batch["room"].get("peer_online") is False and not batch["more"]
            if op == "wait":
                if offline:
                    batch["event"] = "peer_offline"
                if offline or batch["messages"] or time.monotonic() >= deadline:
                    return batch
            else:
                for msg in batch["messages"]:
                    print(json.dumps({"room": args.room, "message": msg, "cursor": msg["cursor"]}, ensure_ascii=False), flush=True)
                if offline:
                    return {"event": "peer_offline", "room": args.room, "cursor": cursor}
            if not batch["more"]:
                time.sleep(.3)
    if op in ("send", "send-file"):
        return send(store, args)
    with store.connect() as db:
        db.execute("BEGIN IMMEDIATE" if op == "mark-read" else "BEGIN")
        member = store.resolve(db, args.room)
        msg = find_message(db, member, args.through if op == "mark-read" else args.message)
        if op == "delivery":
            return delivery(db, store, member, msg)
        if op == "mark-read":
            db.execute("UPDATE members SET read_to=MAX(read_to,?) WHERE room_id=? AND person_id=?",
                       (msg["id"], member["room_id"], member["person_id"]))
            return {"ok": True}
        if not msg["file_key"]:
            raise Problem("FILE_NOT_FOUND", "这条消息没有附件。")
        with (store.attachments / msg["file_key"]).open("rb") as source:
            return atomic_output(args.out, lambda out: shutil.copyfileobj(source,out,256*1024))


def main():
    for stream in (sys.stdin, sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8")
    args = arguments().parse_args()
    try:
        result = execute(args)
        if args.command == "skill" and args.action == "show" and not getattr(args, "json", False):
            print(result["skill"])
        elif args.command == "rooms" and args.action == "ref" and not getattr(args, "json", False):
            print(result["ref"])
        else:
            compact = args.command == "watch" or getattr(args, "json", False)
            print(json.dumps(result, ensure_ascii=False, indent=None if compact else 2))
    except (RequestError, OSError, sqlite3.Error, ValueError, subprocess.SubprocessError) as exc:
        code = getattr(exc, "code", "INVALID_ARGUMENT" if isinstance(exc, (ValueError,RequestError)) else "IO_ERROR")
        print(json.dumps({"error": {"code": code, "message": getattr(exc,"message",None) or str(exc)}}, ensure_ascii=False))
        return 1
    except KeyboardInterrupt:
        return 0
    return 0


if __name__ == "__main__":
    sys.exit(main())
