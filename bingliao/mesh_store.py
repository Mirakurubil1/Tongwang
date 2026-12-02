"""Local identity, immutable room membership and the durable LAN replication log."""
import hashlib
import json
import os
import re
import secrets
from pathlib import Path

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey, Ed25519PublicKey
from cryptography.hazmat.primitives import serialization

from server import ChatDatabase, ChatHandler, MAX_FILE, RequestError, name_value, now


SCHEMA = """
CREATE TABLE IF NOT EXISTS node_settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS peer_keys (person INTEGER PRIMARY KEY REFERENCES people, key TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS peer_presence (person INTEGER PRIMARY KEY REFERENCES people, seen INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS peer_rooms (room INTEGER PRIMARY KEY REFERENCES rooms, ref TEXT NOT NULL UNIQUE,
                                      manifest TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS peer_messages (mid INTEGER PRIMARY KEY REFERENCES messages, ref TEXT NOT NULL UNIQUE,
                                         envelope TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS peer_events (seq INTEGER PRIMARY KEY AUTOINCREMENT, room INTEGER NOT NULL REFERENCES rooms,
                                       mid INTEGER UNIQUE REFERENCES messages);
CREATE INDEX IF NOT EXISTS events_room ON peer_events(room,seq);
CREATE TABLE IF NOT EXISTS peer_progress (key TEXT PRIMARY KEY, received INTEGER NOT NULL DEFAULT 0,
                                         acked INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS group_requests (request TEXT PRIMARY KEY, room INTEGER NOT NULL REFERENCES rooms);
CREATE TABLE IF NOT EXISTS legacy_grants (room INTEGER, peer TEXT, grant_json TEXT, PRIMARY KEY(room,peer));
CREATE TABLE IF NOT EXISTS legacy_cleared (mid INTEGER, peer TEXT, PRIMARY KEY(mid,peer));
"""


class Problem(RequestError):
    def __init__(self, code, message, status=400):
        super().__init__(status, message)
        self.code = code


def default_data():
    if value := os.environ.get("TONGWANG_DATA_DIR"):
        return Path(value).resolve()
    return Path(os.environ.get("LOCALAPPDATA", Path.home() / ".local" / "share")) / "Tongwang" / "data"


def canonical(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"), sort_keys=True).encode("utf-8")


def digest(data):
    return hashlib.sha256(data).hexdigest()


def old_identity(token):
    return Ed25519PrivateKey.from_private_bytes(hashlib.sha256(b"tongwang/legacy-member\0" + token.encode()).digest())


def public_key(key):
    return key.public_key().public_bytes(serialization.Encoding.Raw, serialization.PublicFormat.Raw).hex()


def sign_as(key, purpose, data):
    data = dict(data, by=public_key(key))
    return {"data": data, "signature": key.sign(purpose.encode() + b"\0" + canonical(data)).hex()}


def file_digest(path):
    with path.open("rb") as source:
        result = hashlib.sha256()
        for chunk in iter(lambda: source.read(256 * 1024), b""):
            result.update(chunk)
        return result.hexdigest()


def valid_hex(text, length=64):
    return isinstance(text, str) and len(text) == length and re.fullmatch("[0-9a-f]+", text) is not None


def verify(signed, purpose):
    if not isinstance(signed, dict):
        raise ValueError("签名格式无效")
    payload = signed.get("data")
    if not isinstance(payload, dict) or not valid_hex(payload.get("by")) or not valid_hex(signed.get("signature"), 128):
        raise ValueError("签名格式无效")
    try:
        Ed25519PublicKey.from_public_bytes(bytes.fromhex(payload["by"])).verify(
            bytes.fromhex(signed["signature"]), purpose.encode() + b"\0" + canonical(payload))
    except InvalidSignature:
        raise ValueError("签名无效") from None
    return payload


def room_ref(data):
    members = sorted(data["members"])
    if data["kind"] == "direct":
        identity = ["direct", members, data["name"].casefold()]
    else:
        identity = ["group", members, data["name"], data["by"], data["nonce"]]
    return "TW-" + digest(canonical(identity))


def message_ref(data):
    return "M-" + digest(canonical([data["room"], data["by"], data["nonce"]]))


def nonce_for(value):
    if value is None:
        return secrets.token_hex(16)
    if not isinstance(value, str) or not 1 <= len(value) <= 256:
        raise Problem("INVALID_ARGUMENT", "请求编号须为 1–256 个字符。")
    return digest(value.encode())[:32]


def setting(db, key):
    row = db.execute("SELECT value FROM node_settings WHERE key=?", (key,)).fetchone()
    return row[0] if row else None


class Store(ChatDatabase):
    def __init__(self, folder):
        super().__init__(Path(folder))
        with self.connect() as db:
            db.executescript(SCHEMA)
            db.execute("BEGIN IMMEDIATE")
            secret = setting(db, "secret")
            previous = os.environ.get("TONGWANG_PREVIOUS_TOKEN")
            if secret is None or (previous and not setting(db, "profile_ready")):
                key = old_identity(previous) if previous else Ed25519PrivateKey.generate()
                secret = key.private_bytes(serialization.Encoding.Raw, serialization.PrivateFormat.Raw,
                                           serialization.NoEncryption()).hex()
                db.execute("INSERT OR REPLACE INTO node_settings VALUES('secret',?)", (secret,))
                db.execute("INSERT OR IGNORE INTO node_settings VALUES('local_token',?)", (secrets.token_urlsafe(32),))
            self.signer = Ed25519PrivateKey.from_private_bytes(bytes.fromhex(secret))
            self.key = public_key(self.signer)
            self.token = setting(db, "local_token")

    def sign(self, purpose, data):
        return sign_as(self.signer, purpose, data)

    def me(self, db, required=True):
        person = db.execute("SELECT p.* FROM peer_keys k JOIN people p ON p.id=k.person WHERE k.key=?",
                            (self.key,)).fetchone()
        if person is None and required:
            raise Problem("NICKNAME_REQUIRED", "请先设置自己的并聊昵称。", 401)
        return person

    def profile(self, name, previous=None):
        name = name_value(name, 24, "昵称")
        previous = previous or os.environ.get("TONGWANG_PREVIOUS_TOKEN")
        with self.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            person = self.me(db, False)
            if not person and previous:
                person = db.execute("SELECT * FROM people WHERE token=? AND id NOT IN (SELECT person FROM peer_keys)",
                                    (previous,)).fetchone()
                if person:
                    db.execute("INSERT INTO peer_keys VALUES(?,?)", (person["id"], self.key))
            if not person:
                self.remember(db, self.key, name)
                person = self.me(db)
            db.execute("UPDATE people SET name=?,last_seen=? WHERE id=?", (name, now(), person["id"]))
            db.execute("INSERT OR REPLACE INTO node_settings VALUES('profile_ready','1')")
        return {"id": "P-" + self.key, "name": name}

    @staticmethod
    def remember(db, key, name, ip=None):
        row = db.execute("SELECT person FROM peer_keys WHERE key=?", (key,)).fetchone()
        if row:
            if ip is not None:
                db.execute("UPDATE people SET name=?,ip=?,last_seen=? WHERE id=?", (name, ip, now(), row[0]))
            pid = row[0]
        else:
            pid = db.execute("INSERT INTO people(token,name,ip,last_seen) VALUES(?,?,?,?)",
                             (secrets.token_urlsafe(32), name, ip or "", now() if ip else 0)).lastrowid
            db.execute("INSERT INTO peer_keys VALUES(?,?)", (pid, key))
        if ip is not None:
            db.execute("INSERT OR REPLACE INTO peer_presence VALUES(?,?)", (pid, now()))
        return pid

    def install_room(self, db, signed):
        data = verify(signed, "room")
        kind, members = data["kind"], data["members"]
        if kind not in ("direct", "group") or not isinstance(members, dict) or not 2 <= len(members) <= 100:
            raise ValueError("无效的会话成员")
        if self.key not in members or data["by"] not in members:
            raise ValueError("会话成员不匹配")
        if kind == "direct" and len(members) != 2:
            raise ValueError("私聊成员无效")
        if not valid_hex(data.get("nonce"), 32) or not isinstance(data.get("name"), str) or len(data["name"]) > 36:
            raise ValueError("会话标识无效")
        ref = room_ref(data)
        existing = db.execute("SELECT room FROM peer_rooms WHERE ref=?", (ref,)).fetchone()
        if existing:
            return existing[0]
        people = []
        for key, name in members.items():
            if not valid_hex(key):
                raise ValueError("人员标识无效")
            people.append(self.remember(db, key, name_value(name, 24, "昵称")))
        room = db.execute("INSERT INTO rooms(kind,name,created_at) VALUES(?,?,?)",
                          (kind, data["name"], now())).lastrowid
        db.executemany("INSERT INTO members(room_id,person_id) VALUES(?,?)", [(room, pid) for pid in people])
        if self.key in data.get("hidden_for", []):
            db.execute("UPDATE members SET hidden=1 WHERE room_id=? AND person_id=?", (room, self.me(db)["id"]))
        db.execute("INSERT INTO peer_rooms VALUES(?,?,?)", (room, ref, canonical(signed).decode()))
        db.execute("INSERT INTO peer_events(room) VALUES(?)", (room,))
        return room

    def create(self, value):
        kind = value.get("kind")
        with self.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            me = self.me(db)
            request = value.get("request_id")
            nonce = nonce_for(request)
            if kind == "group" and request:
                found = db.execute("SELECT room FROM group_requests WHERE request=?", (request,)).fetchone()
                if found:
                    return found[0]
            if kind == "direct":
                name = name_value(value["name"], 36, "话题") if value.get("name") else ""
                peers = [value.get("person")]
            elif kind == "group":
                name = name_value(value.get("name"), 36, "群名")
                peers = value.get("people")
            else:
                raise Problem("INVALID_ARGUMENT", "会话类型无效。")
            if not isinstance(peers, list) or not 1 <= len(peers) <= 99:
                raise Problem("INVALID_ARGUMENT", "请选择 1–99 位成员。")
            members = {self.key: me["name"]}
            for pid in peers:
                row = db.execute("SELECT k.key,p.name FROM peer_keys k JOIN people p ON p.id=k.person WHERE p.id=?",
                                 (pid,)).fetchone()
                if not row:
                    raise Problem("PERSON_NOT_FOUND", "找不到这位局域网成员。", 404)
                members[row[0]] = row[1]
            if len(members) < 2:
                raise Problem("INVALID_ARGUMENT", "请选择其他成员。")
            signed = self.sign("room", dict(kind=kind, name=name, members=members, nonce=nonce))
            room = self.install_room(db, signed)
            db.execute("UPDATE members SET hidden=0 WHERE room_id=? AND person_id=?", (room, me["id"]))
            if kind == "group" and request:
                db.execute("INSERT INTO group_requests VALUES(?,?)", (request, room))
            return room

    def public_room(self, db, room):
        row = db.execute("SELECT ref FROM peer_rooms WHERE room=?", (room,)).fetchone()
        return row[0] if row else f"TW-L-{self.key}-{room}"

    def resolve(self, db, ref):
        me = self.me(db)["id"]
        row = db.execute("SELECT room FROM peer_rooms WHERE ref=?", (ref,)).fetchone()
        room = row[0] if row else 0
        if isinstance(ref, str) and (match := re.fullmatch("TW-L-" + self.key + r"-(\d{1,18})", ref)):
            room = int(match[1])
        member = db.execute("SELECT * FROM members WHERE room_id=? AND person_id=? AND hidden=0",
                            (room, me)).fetchone()
        if not member:
            raise Problem("ROOM_NOT_FOUND", "找不到这个会话。", 404)
        return member

    def save(self, db, room, sender, nonce, body="", file_key=None, file_name=None, file_size=None):
        original = db.execute("SELECT id FROM messages WHERE room_id=? AND sender_id=? AND nonce=?",
                              (room, sender, nonce)).fetchone()
        if original:
            return original[0]
        ref = self.public_room(db, room)
        mid = ChatHandler.save_message(db, room, sender, nonce, body, file_key, file_name, file_size)
        if not ref.startswith("TW-L-"):
            attachment = None
            if file_key:
                attachment = {"name": file_name, "size": file_size, "sha256": file_digest(self.attachments / file_key)}
            stamp = db.execute("SELECT created_at FROM messages WHERE id=?", (mid,)).fetchone()[0]
            signed = self.sign("message", dict(room=ref, nonce=nonce, at=stamp, body=body, file=attachment))
            self.record(db, room, mid, signed)
        return mid

    @staticmethod
    def record(db, room, mid, signed):
        db.execute("INSERT INTO peer_messages VALUES(?,?,?)", (mid, message_ref(signed["data"]), canonical(signed).decode()))
        db.execute("INSERT INTO peer_events(room,mid) VALUES(?,?)", (room, mid))
        db.executemany("INSERT INTO legacy_cleared VALUES(?,?)",
                       [(mid, key) for key in signed["data"].get("cleared_for", [])])

    def check_event(self, event, peer):
        manifest = verify(event["room"], "room")
        members = manifest["members"]
        if not isinstance(members, dict) or self.key not in members or manifest["by"] not in members:
            raise ValueError("成员不匹配")
        if peer not in members:
            # A former central host can hand history to this member only with their old identity's proof.
            grant = verify(event.get("grant"), "archive")
            if grant != {"by": self.key, "archive": peer, "room": room_ref(manifest)}:
                raise ValueError("历史归属无效")
        signed = event.get("message")
        if signed is None:
            return None
        msg = verify(signed, "message")
        cleared = msg.get("cleared_for", [])
        if not isinstance(cleared, list) or len(cleared) > 100 or any(k not in members for k in cleared) or len(set(cleared)) != len(cleared):
            raise ValueError("历史可见范围无效")
        if msg["by"] not in members or msg["room"] != room_ref(manifest) or not valid_hex(msg["nonce"], 32):
            raise ValueError("消息身份无效")
        if self.key in cleared:
            return None
        if type(msg["at"]) is not int or not 0 <= msg["at"] < 2**40 or not isinstance(msg["body"], str) or len(msg["body"]) > 4000:
            raise ValueError("消息无效")
        f = msg["file"]
        if f is not None and (not isinstance(f, dict) or not valid_hex(f.get("sha256")) or
                type(f.get("size")) is not int or not 0 <= f["size"] <= MAX_FILE or
                not isinstance(f.get("name"), str) or not 1 <= len(f["name"]) <= 255 or
                any(c in '/\\' or ord(c) < 32 for c in f["name"])):
            raise ValueError("附件信息无效")
        return msg

    def ingest(self, peer, event, msg, file_key=None):
        with self.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            room = self.install_room(db, event["room"])
            if msg and not db.execute("SELECT 1 FROM peer_messages WHERE ref=?", (message_ref(msg),)).fetchone():
                sender = db.execute("SELECT person FROM peer_keys WHERE key=?", (msg["by"],)).fetchone()[0]
                file = msg["file"] or {}
                mid = ChatHandler.save_message(db, room, sender, msg["nonce"], msg["body"], file_key,
                                               file.get("name"), file.get("size"))
                db.execute("UPDATE messages SET created_at=? WHERE id=?", (msg["at"], mid))
                self.record(db, room, mid, event["message"])
            db.execute("""INSERT INTO peer_progress(key,received) VALUES(?,?)
                          ON CONFLICT(key) DO UPDATE SET received=MAX(received,excluded.received)""",
                       (peer, event["seq"]))

    def feed(self, peer, after):
        with self.connect() as db:
            rows = db.execute("""SELECT e.seq,r.manifest,m.envelope,g.grant_json FROM peer_events e
                JOIN peer_rooms r ON r.room=e.room JOIN members a ON a.room_id=e.room
                JOIN peer_keys k ON k.person=a.person_id LEFT JOIN peer_messages m ON m.mid=e.mid
                LEFT JOIN legacy_grants g ON g.room=e.room AND g.peer=k.key
                WHERE k.key=? AND e.seq>? AND NOT EXISTS(SELECT 1 FROM legacy_cleared c WHERE c.mid=e.mid AND c.peer=k.key)
                ORDER BY e.seq LIMIT 24""", (peer, after))
            return [{"seq": row[0], "room": json.loads(row[1]), "message": json.loads(row[2]) if row[2] else None,
                     "grant": json.loads(row[3]) if row[3] else None}
                    for row in rows]

    def blob(self, db, peer, ref):
        row = db.execute("""SELECT m.file_key,m.file_size FROM peer_messages x JOIN messages m ON m.id=x.mid
            JOIN members a ON a.room_id=m.room_id JOIN peer_keys k ON k.person=a.person_id
            WHERE x.ref=? AND k.key=? AND m.file_key IS NOT NULL AND NOT EXISTS
            (SELECT 1 FROM legacy_cleared c WHERE c.mid=m.id AND c.peer=k.key)""", (ref, peer)).fetchone()
        if not row:
            raise Problem("ROOM_NOT_FOUND", "附件不可用。", 404)
        return self.attachments / row[0], row[1]
