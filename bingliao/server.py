import argparse
import ipaddress
import json
import re
import secrets
import shutil
import socket
import sqlite3
import sys
import tempfile
import threading
import time
import webbrowser
from contextlib import contextmanager
from http.cookies import CookieError, SimpleCookie
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, quote, unquote, urlsplit


ROOT = Path(__file__).resolve().parent
MAX_FILE = 100 * 1024 * 1024
PAGE_SIZE = 60
PRESENCE_SECONDS = 12
PRIVATE_LAN_RANGES = tuple(map(ipaddress.IPv4Network, ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")))
ASSETS = {
    "/": ("index.html", "text/html; charset=utf-8"),
    "/app.css": ("app.css", "text/css; charset=utf-8"),
    "/app.js": ("app.js", "text/javascript; charset=utf-8"),
    "/markdown.js": ("markdown.js", "text/javascript; charset=utf-8"),
    "/bingliao.svg": ("bingliao.svg", "image/svg+xml"),
}
SCHEMA = """
CREATE TABLE IF NOT EXISTS people (
    id INTEGER PRIMARY KEY, token TEXT NOT NULL UNIQUE,
    name TEXT NOT NULL, ip TEXT NOT NULL, last_seen INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS rooms (
    id INTEGER PRIMARY KEY, kind TEXT NOT NULL CHECK (kind IN ('direct', 'group')),
    name TEXT NOT NULL, direct_key TEXT UNIQUE, created_at INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS members (
    room_id INTEGER NOT NULL REFERENCES rooms(id),
    person_id INTEGER NOT NULL REFERENCES people(id),
    hidden INTEGER NOT NULL DEFAULT 0, cleared_to INTEGER NOT NULL DEFAULT 0,
    read_to INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (room_id, person_id)
);
CREATE INDEX IF NOT EXISTS member_person ON members(person_id, room_id);
CREATE TABLE IF NOT EXISTS messages (
    id INTEGER PRIMARY KEY, room_id INTEGER NOT NULL REFERENCES rooms(id),
    sender_id INTEGER NOT NULL REFERENCES people(id), created_at INTEGER NOT NULL,
    body TEXT NOT NULL DEFAULT '', file_key TEXT, file_name TEXT, file_size INTEGER,
    nonce TEXT NOT NULL, UNIQUE (room_id, sender_id, nonce)
);
CREATE INDEX IF NOT EXISTS messages_room ON messages(room_id, id DESC);
"""


class RequestError(Exception):
    def __init__(self, status, message):
        self.status = status
        self.message = message


def now():
    return int(time.time())


def name_value(value, max_length, label):
    if isinstance(value, str):
        value = " ".join(value.split())
        if 1 <= len(value) <= max_length:
            return value
    raise RequestError(400, f"{label}须为 1–{max_length} 个字符。")


def positive_id(value):
    if type(value) is int and 0 < value < 2**63:
        return value
    raise RequestError(400, "编号无效。")


def query_id(query, key, default=0):
    value = query.get(key, [str(default)])[0]
    if re.fullmatch(r"[0-9]{1,19}", value) and int(value) < 2**63:
        return int(value)
    raise RequestError(400, "编号无效。")


class ChatDatabase:
    def __init__(self, data_dir):
        self.data_dir = data_dir
        self.attachments = data_dir / "attachments"
        self.attachments.mkdir(parents=True, exist_ok=True)
        self.database = data_dir / "chat.sqlite3"
        with self.connect() as db:
            db.execute("PRAGMA journal_mode = WAL")
            db.executescript(SCHEMA)

    @contextmanager
    def connect(self):
        db = sqlite3.connect(self.database, timeout=10)
        try:
            db.row_factory = sqlite3.Row
            db.execute("PRAGMA foreign_keys = ON")
            with db:
                yield db
        finally:
            db.close()


class ChatServer(ThreadingHTTPServer, ChatDatabase):
    def __init__(self, address, data_dir, handler=None):
        ChatDatabase.__init__(self, data_dir)
        ThreadingHTTPServer.__init__(self, address, handler or ChatHandler)
        self.addresses = local_addresses(address[0])


class ChatHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    timeout = 120
    server_version = "Tongwang"
    sys_version = ""

    def log_message(self, *args):
        pass

    def do_GET(self):
        self.dispatch(write=False)

    def do_POST(self):
        self.dispatch(write=True)

    def dispatch(self, write):
        try:
            request = urlsplit(self.path)
            path = request.path
            query = parse_qs(request.query, max_num_fields=12)
            if not write and path in ASSETS:
                file_name, content_type = ASSETS[path]
                self.send_bytes((ROOT / "web" / file_name).read_bytes(), content_type)
                return
            if write:
                origin = self.headers.get("Origin")
                host = self.headers.get("Host")
                if self.headers.get("X-Tongwang") != "1" or not host or (
                    origin and origin not in (f"http://{host}", f"https://{host}")
                ):
                    raise RequestError(403, "请从聊天页面发起操作。")
            if write and path == "/api/join":
                self.join()
                return
            if not path.startswith("/api/"):
                raise RequestError(404, "页面不存在。")
            with self.server.connect() as db:
                person = self.person(db)
            if write:
                self.handle_write(person, path)
            elif path == "/api/state":
                self.state(person, query)
            elif match := re.fullmatch(r"/api/file/([1-9][0-9]{0,18})", path):
                self.download(person, positive_id(int(match[1])))
            else:
                raise RequestError(404, "页面不存在。")
        except RequestError as exc:
            self.close_connection = True
            self.send_json({"error": exc.message}, exc.status)
        except (BrokenPipeError, ConnectionResetError, TimeoutError):
            self.close_connection = True
        except (sqlite3.Error, OSError) as exc:
            self.close_connection = True
            print(f"服务错误: {type(exc).__name__}: {exc}", flush=True)
            self.send_json({"error": "服务暂时无法完成操作。"}, 500)
        except ValueError:
            self.close_connection = True
            self.send_json({"error": "请求格式无效。"}, 400)

    def send_headers(self, length, content_type, status=200, extra=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(length))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("Content-Security-Policy", "default-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'")
        if self.close_connection:
            self.send_header("Connection", "close")
        for key, value in (extra or {}).items():
            self.send_header(key, value)
        self.end_headers()

    def send_bytes(self, body, content_type, status=200, extra=None):
        try:
            self.send_headers(len(body), content_type, status, extra)
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError, TimeoutError):
            self.close_connection = True

    def send_json(self, value, status=200, extra=None):
        body = json.dumps(value, ensure_ascii=False).encode("utf-8")
        self.send_bytes(body, "application/json; charset=utf-8", status, extra)

    def body_length(self, limit):
        values = self.headers.get_all("Content-Length", [])
        if self.headers.get("Transfer-Encoding") or len(values) != 1 or not re.fullmatch(r"[0-9]{1,15}", values[0]):
            raise RequestError(411, "请求缺少有效的内容长度。")
        length = int(values[0])
        if length > limit:
            raise RequestError(413, "文件不能超过 100 MB。" if limit == MAX_FILE else "请求内容过长。")
        return length

    def read_json(self):
        if self.headers.get_content_type() != "application/json":
            raise RequestError(415, "请求格式无效。")
        length = self.body_length(64 * 1024)
        content = self.rfile.read(length)
        if len(content) != length:
            raise RequestError(400, "请求内容没有接收完整。")
        value = json.loads(content.decode("utf-8"))
        if not isinstance(value, dict):
            raise RequestError(400, "请求格式无效。")
        return value

    def session_token(self):
        try:
            cookie = SimpleCookie(self.headers.get("Cookie", ""))
        except CookieError:
            return ""
        return cookie["tongwang"].value if "tongwang" in cookie else ""

    def person(self, db):
        row = db.execute("SELECT id, name, ip, last_seen FROM people WHERE token = ?", (self.session_token(),)).fetchone()
        if row is None:
            raise RequestError(401, "请输入昵称加入局域网。")
        return row

    def join(self):
        name = name_value(self.read_json().get("name"), 24, "昵称")
        token = secrets.token_urlsafe(32)
        with self.server.connect() as db:
            existing = db.execute("SELECT id FROM people WHERE token = ?", (self.session_token(),)).fetchone()
            if existing is not None:
                self.send_json({"id": existing["id"]})
                return
            person_id = db.execute(
                "INSERT INTO people(token, name, ip, last_seen) VALUES (?, ?, ?, ?)",
                (token, name, self.client_address[0], now()),
            ).lastrowid
        cookie = f"tongwang={token}; Path=/; HttpOnly; SameSite=Strict; Max-Age=31536000"
        self.send_json({"id": person_id}, 201, {"Set-Cookie": cookie})

    @staticmethod
    def membership(db, room_id, person_id):
        row = db.execute(
            "SELECT * FROM members WHERE room_id = ? AND person_id = ?", (room_id, person_id)
        ).fetchone()
        if row is None:
            raise RequestError(404, "对话不可用。")
        return row

    def state(self, person, query):
        room_id = query_id(query, "room")
        after = query_id(query, "after")
        before = query_id(query, "before")
        person_id = person["id"]
        stamp = now()
        ip = self.client_address[0]
        lan_address = self.lan_address()
        with self.server.connect() as db:
            if person["last_seen"] <= stamp - 5 or person["ip"] != ip:
                db.execute("UPDATE people SET ip = ?, last_seen = ? WHERE id = ?", (ip, stamp, person_id))
            if not db.in_transaction:
                db.execute("BEGIN")
            me = {"id": person_id, "name": person["name"], "ip": display_ip(ip, lan_address)}
            response = {"me": me, "local_mesh": hasattr(self.server, "store")}
            if response["local_mesh"]:
                response["network_ready"] = self.server.network is not None
                response["network_error"] = self.server.network_error
            if not before:
                response["entry"] = f"http://{lan_address}:{self.server.server_port}" if lan_address else None
                people = (db.execute("""SELECT p.*, COALESCE(s.seen,0)>=? online FROM people p
                            LEFT JOIN peer_presence s ON s.person=p.id WHERE p.id!=? ORDER BY p.last_seen DESC,p.id""",
                                     (stamp-PRESENCE_SECONDS, person_id)) if response["local_mesh"] else
                          db.execute("SELECT *,last_seen>=? online FROM people WHERE id!=? ORDER BY last_seen DESC,id",
                                     (stamp-25, person_id)))
                response["people"] = [
                    {"id": p["id"], "name": p["name"], "ip": display_ip(p["ip"], lan_address), "online": bool(p["online"])}
                    for p in people
                ]
                response["rooms"] = self.rooms(db, person_id)
            if room_id:
                member = db.execute(
                    "SELECT * FROM members WHERE room_id = ? AND person_id = ? AND hidden = 0", (room_id, person_id)
                ).fetchone()
                if member is not None:
                    messages, more = self.messages(db, room_id, member["cleared_to"], after, before)
                    response.update(messages=messages, more=more)
        self.send_json(response)

    def lan_address(self):
        # A remote device already reached the correct adapter on a multi-homed host.
        destination = self.connection.getsockname()[0]
        address = ipaddress.IPv4Address(destination)
        if not address.is_loopback and not address.is_unspecified:
            return destination
        return next((ip for ip in self.server.addresses if not ipaddress.IPv4Address(ip).is_loopback), None)

    @staticmethod
    def rooms(db, person_id):
        rows = db.execute(
            """
            SELECT r.id, r.kind, r.name, r.created_at, m.cleared_to,
                   last.id AS last_id, last.body, last.file_name, last.created_at AS last_at,
                   author.name AS last_author,
                   (SELECT MAX(incoming.id) FROM messages AS incoming
                     WHERE incoming.room_id = r.id AND incoming.sender_id != m.person_id) AS last_incoming_id,
                   (SELECT COUNT(*) FROM messages AS unread
                     WHERE unread.room_id = r.id AND unread.sender_id != m.person_id
                       AND unread.id > MAX(m.cleared_to, m.read_to)) AS unread
              FROM members AS m JOIN rooms AS r ON r.id = m.room_id
              LEFT JOIN messages AS last ON last.id = (
                   SELECT id FROM messages WHERE room_id = r.id AND id > m.cleared_to ORDER BY id DESC LIMIT 1)
              LEFT JOIN people AS author ON author.id = last.sender_id
             WHERE m.person_id = ? AND m.hidden = 0
             ORDER BY COALESCE(last.created_at, r.created_at) DESC, last.id DESC, r.id DESC
            """, (person_id,)
        )
        rooms = {row["id"]: dict(row) for row in rows}
        for room in rooms.values():
            room["members"] = []
        for row in db.execute(
            """
            SELECT mine.room_id, peer.person_id FROM members AS mine
            JOIN members AS peer ON peer.room_id = mine.room_id
            WHERE mine.person_id = ? AND mine.hidden = 0 ORDER BY peer.person_id
            """, (person_id,)
        ):
            rooms[row["room_id"]]["members"].append(row["person_id"])
        return list(rooms.values())

    def messages(self, db, room_id, cleared_to, after, before):
        sql = """
            SELECT m.id, m.sender_id, p.name AS sender, m.body, m.file_name, m.file_size, m.created_at
              FROM messages AS m JOIN people AS p ON p.id = m.sender_id
             WHERE m.room_id = ? AND m.id > ?
        """
        args = [room_id, max(cleared_to, after)]
        if before:
            sql += " AND m.id < ?"
            args.append(before)
        sql += " ORDER BY m.id ASC LIMIT ?" if after else " ORDER BY m.id DESC LIMIT ?"
        rows = db.execute(sql, (*args, PAGE_SIZE + 1)).fetchall()
        page = rows[:PAGE_SIZE] if after else reversed(rows[:PAGE_SIZE])
        return [dict(row) for row in page], len(rows) > PAGE_SIZE

    def handle_write(self, person, path):
        person_id = person["id"]
        if match := re.fullmatch(r"/api/rooms/([1-9][0-9]{0,18})/file", path):
            self.upload(person_id, positive_id(int(match[1])))
            return
        if path == "/api/rooms":
            value = self.read_json()
            self.send_json({"id": self.create_room(person_id, value)}, 201)
            return
        match = re.fullmatch(r"/api/rooms/([1-9][0-9]{0,18})/(send|delete|read)", path)
        if not match:
            raise RequestError(404, "页面不存在。")
        room_id = positive_id(int(match[1]))
        value = self.read_json()
        action = match[2]
        with self.server.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            self.membership(db, room_id, person_id)
            if action == "send":
                body = value.get("body")
                if not isinstance(body, str) or not 1 <= len(body.strip()) <= 4000:
                    raise RequestError(400, "消息须为 1–4000 个字符。")
                message_id = self.save_message(db, room_id, person_id, value.get("nonce"), body.strip())
                result = {"id": message_id}
            else:
                last = db.execute("SELECT COALESCE(MAX(id), 0) FROM messages WHERE room_id = ?", (room_id,)).fetchone()[0]
                if action == "delete":
                    db.execute(
                        "UPDATE members SET hidden = 1, cleared_to = ?, read_to = ? WHERE room_id = ? AND person_id = ?",
                        (last, last, room_id, person_id),
                    )
                else:
                    read_to = min(last, positive_id(value.get("id")))
                    db.execute(
                        "UPDATE members SET read_to = MAX(read_to, ?) WHERE room_id = ? AND person_id = ?",
                        (read_to, room_id, person_id),
                    )
                result = {"ok": True}
        self.send_json(result)

    def create_room(self, person_id, value):
        kind = value.get("kind")
        name = ""
        direct_key = None
        if kind == "direct":
            peer = positive_id(value.get("person"))
            if peer == person_id:
                raise RequestError(400, "请选择其他设备。")
            peers = {peer}
            direct_key = ":".join(map(str, sorted((peer, person_id))))
            if value.get("name") is not None:
                name = name_value(value.get("name"), 36, "话题名称")
                direct_key += f":topic:{name.casefold()}"
        elif kind == "group":
            name = name_value(value.get("name"), 36, "群聊名称")
            people = value.get("people")
            if not isinstance(people, list) or not 1 <= len(people) <= 99:
                raise RequestError(400, "请选择 1–99 位群聊成员。")
            peers = {positive_id(peer) for peer in people} - {person_id}
            if not peers:
                raise RequestError(400, "请至少选择一位其他成员。")
        else:
            raise RequestError(400, "对话类型无效。")

        with self.server.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            if direct_key is not None:
                existing = db.execute("SELECT id FROM rooms WHERE direct_key = ?", (direct_key,)).fetchone()
                if existing is not None:
                    db.execute("UPDATE members SET hidden = 0 WHERE room_id = ? AND person_id = ?", (existing["id"], person_id))
                    return existing["id"]
            placeholders = ",".join("?" for _ in peers)
            count = db.execute(f"SELECT COUNT(*) FROM people WHERE id IN ({placeholders})", tuple(peers)).fetchone()[0]
            if count != len(peers):
                raise RequestError(404, "有设备无法加入，请刷新后重试。")
            room_id = db.execute(
                "INSERT INTO rooms(kind, name, direct_key, created_at) VALUES (?, ?, ?, ?)",
                (kind, name, direct_key, now()),
            ).lastrowid
            db.executemany("INSERT INTO members(room_id, person_id) VALUES (?, ?)", [(room_id, peer) for peer in peers | {person_id}])
            return room_id

    @staticmethod
    def save_message(db, room_id, person_id, nonce, body="", file_key=None, file_name=None, file_size=None):
        if not isinstance(nonce, str) or not re.fullmatch(r"[0-9a-f]{32}", nonce):
            raise RequestError(400, "消息编号无效。")
        row = db.execute(
            "SELECT id FROM messages WHERE room_id = ? AND sender_id = ? AND nonce = ?", (room_id, person_id, nonce)
        ).fetchone()
        if row is not None:
            return row["id"]
        message_id = db.execute(
            """INSERT INTO messages (room_id, sender_id, created_at, body, file_key, file_name, file_size, nonce)
               VALUES (?, ?, ?, ?, ?, ?, ?, ?)""",
            (room_id, person_id, now(), body, file_key, file_name, file_size, nonce),
        ).lastrowid
        db.execute("UPDATE members SET hidden = 0 WHERE room_id = ? AND hidden = 1", (room_id,))
        return message_id

    def upload(self, person_id, room_id):
        if self.headers.get_content_type() != "application/octet-stream":
            raise RequestError(415, "文件格式无效。")
        size = self.body_length(MAX_FILE)
        raw_name = unquote(self.headers.get("X-File-Name", ""), errors="strict")
        name = raw_name.replace("\\", "/").rsplit("/", 1)[-1]
        if not name.strip() or len(name) > 255 or name in (".", "..") or any(ord(char) < 32 or ord(char) == 127 for char in name):
            raise RequestError(400, "文件名无效。")
        nonce = self.headers.get("X-Message-Id")
        with self.server.connect() as db:
            self.membership(db, room_id, person_id)
        path = None
        keep_file = False
        try:
            with tempfile.NamedTemporaryFile(dir=self.server.attachments, delete=False) as output:
                path = Path(output.name)
                remaining = size
                while remaining:
                    chunk = self.rfile.read(min(256 * 1024, remaining))
                    if not chunk:
                        raise RequestError(400, "文件没有接收完整。")
                    output.write(chunk)
                    remaining -= len(chunk)
            with self.server.connect() as db:
                db.execute("BEGIN IMMEDIATE")
                self.membership(db, room_id, person_id)
                message_id = self.save_message(db, room_id, person_id, nonce, file_key=path.name, file_name=name, file_size=size)
                stored = db.execute("SELECT file_key FROM messages WHERE id = ?", (message_id,)).fetchone()[0]
            keep_file = stored == path.name
        finally:
            if path is not None and not keep_file:
                path.unlink(missing_ok=True)
        self.send_json({"id": message_id}, 201)

    def download(self, person, message_id):
        with self.server.connect() as db:
            file = db.execute(
                """SELECT m.file_key, m.file_name, m.file_size FROM messages AS m
                   JOIN members AS member ON member.room_id = m.room_id
                   WHERE m.id = ? AND member.person_id = ? AND member.hidden = 0
                     AND m.id > member.cleared_to AND m.file_key IS NOT NULL""", (message_id, person["id"])
            ).fetchone()
        if file is None:
            raise RequestError(404, "文件不可用。")
        try:
            source = (self.server.attachments / file["file_key"]).open("rb")
        except FileNotFoundError:
            raise RequestError(404, "服务端已经找不到该文件。") from None
        with source:
            headers = {"Content-Disposition": "attachment; filename*=UTF-8''" + quote(file["file_name"], safe="")}
            self.send_headers(file["file_size"], "application/octet-stream", extra=headers)
            shutil.copyfileobj(source, self.wfile)


def display_ip(ip, lan_address):
    if ip and lan_address and ipaddress.IPv4Address(ip).is_loopback:
        return lan_address
    return ip


def address_priority(ip, preferred):
    address = ipaddress.IPv4Address(ip)
    private = any(address in network for network in PRIVATE_LAN_RANGES)
    return (not address.is_loopback, not private, ip != preferred, address)


def local_addresses(host):
    if host != "0.0.0.0":
        return [socket.gethostbyname(host)]
    names = {socket.gethostname(), socket.getfqdn()}
    addresses = {"127.0.0.1"}
    for name in names:
        try:
            addresses.update(info[4][0] for info in socket.getaddrinfo(name, None, socket.AF_INET))
        except socket.gaierror:
            continue
    preferred = None
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
        try:
            probe.connect(("192.0.2.1", 9))
            preferred = probe.getsockname()[0]
            addresses.add(preferred)
        except OSError:
            pass
    return sorted(addresses, key=lambda item: address_priority(item, preferred))


def main():
    parser = argparse.ArgumentParser(description="并聊 · 局域网聊天")
    parser.add_argument("--host", default="0.0.0.0", help="监听的 IPv4 地址")
    parser.add_argument("--port", type=int, default=8765, help="监听端口，默认 8765")
    parser.add_argument("--data-dir", type=Path, default=ROOT / "data", help="数据目录")
    parser.add_argument("--open", action="store_true", help="启动后打开浏览器")
    parser.add_argument("--managed", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    try:
        server = ChatServer((args.host, args.port), args.data_dir.resolve())
    except OSError as exc:
        parser.exit(1, f"无法启动并聊: {exc}\n如果端口已被占用，可使用 --port 8766。\n")
    with server:
        port = server.server_port
        addresses = server.addresses
        print("\n并聊已启动 · 按 Ctrl+C 停止。", flush=True)
        for address in addresses:
            label = "本机" if ipaddress.ip_address(address).is_loopback else "局域网"
            print(f"  {label}   http://{address}:{port}", flush=True)
        if args.open:
            webbrowser.open(f"http://{addresses[0]}:{port}")
        if args.managed:
            def stop_with_launcher():
                sys.stdin.read(1)
                server.shutdown()

            threading.Thread(target=stop_with_launcher, daemon=True).start()
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            print("\n并聊已停止。", flush=True)


if __name__ == "__main__":
    main()
