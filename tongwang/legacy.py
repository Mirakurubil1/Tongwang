"""Carry the former host's SQLite history over using its already-issued member credentials."""
from mesh_store import canonical, digest, file_digest, old_identity, public_key, room_ref, sign_as


def prepare(store):
    with store.connect() as db:
        db.execute("BEGIN IMMEDIATE")
        db.execute("DELETE FROM peer_presence")
        for p in db.execute("""SELECT id,token FROM people WHERE id NOT IN (SELECT person FROM peer_keys)""").fetchall():
            key = public_key(old_identity(p["token"]))
            db.execute("INSERT OR IGNORE INTO peer_keys VALUES(?,?)", (p["id"], key))
        if store.me(db, False):
            db.execute("INSERT OR IGNORE INTO node_settings VALUES('profile_ready','1')")
        for room in db.execute("SELECT * FROM rooms WHERE id NOT IN(SELECT room FROM peer_rooms)").fetchall():
            members = db.execute("""SELECT a.*,p.token,p.name,k.key FROM members a JOIN people p ON p.id=a.person_id
                LEFT JOIN peer_keys k ON k.person=p.id WHERE a.room_id=? ORDER BY p.id""", (room["id"],)).fetchall()
            if len(members)<2 or any(not p["key"] for p in members):
                continue
            keys = {p["key"]: store.signer if p["key"] == store.key else old_identity(p["token"]) for p in members}
            if any(public_key(private) != key for key, private in keys.items()):
                continue
            manifest = sign_as(keys[members[0]["key"]], "room", {
                "kind": room["kind"], "name": room["name"], "members": {p["key"]: p["name"] for p in members},
                "nonce": digest(canonical(["legacy-room", store.key, room["id"]]))[:32],
                "hidden_for": [p["key"] for p in members if p["hidden"]]})
            ref = room_ref(manifest["data"])
            if db.execute("SELECT 1 FROM peer_rooms WHERE ref=?", (ref,)).fetchone():
                continue
            db.execute("INSERT INTO peer_rooms VALUES(?,?,?)", (room["id"],ref,canonical(manifest).decode()))
            db.execute("INSERT INTO peer_events(room) VALUES(?)", (room["id"],))
            for key, private in keys.items():
                grant = sign_as(private, "archive", {"archive": store.key, "room": ref})
                db.execute("INSERT INTO legacy_grants VALUES(?,?,?)", (room["id"],key,canonical(grant).decode()))


def migrate_batch(store, after):
    # Only former central-host rooms have grants. Normal peers never re-sign another person's messages.
    with store.connect() as db:
        rows = db.execute("""SELECT m.*,p.token,k.key,r.ref FROM messages m JOIN people p ON p.id=m.sender_id
            JOIN peer_keys k ON k.person=p.id JOIN peer_rooms r ON r.room=m.room_id
            WHERE EXISTS(SELECT 1 FROM legacy_grants g WHERE g.room=m.room_id)
              AND m.id>? AND NOT EXISTS(SELECT 1 FROM peer_messages x WHERE x.mid=m.id)
              ORDER BY m.id LIMIT 60""", (after,)).fetchall()
    for m in rows:
        signer = store.signer if m["key"] == store.key else old_identity(m["token"])
        if public_key(signer) != m["key"]:
            continue
        info = None
        if m["file_key"]:
            path = store.attachments / m["file_key"]
            if not path.is_file():
                continue
            info = {"name": m["file_name"], "size": m["file_size"], "sha256": file_digest(path)}
        with store.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            if db.execute("SELECT 1 FROM peer_messages WHERE mid=?", (m["id"],)).fetchone():
                continue
            cleared = db.execute("""SELECT k.key FROM members a JOIN peer_keys k ON k.person=a.person_id
                WHERE room_id=? AND cleared_to>=?""", (m["room_id"], m["id"])).fetchall()
            signed = sign_as(signer, "message", {"room": m["ref"], "nonce": m["nonce"], "at": m["created_at"],
                "body": m["body"], "file": info, "cleared_for": [v[0] for v in cleared]})
            store.record(db, m["room_id"], m["id"], signed)
    return rows[-1]["id"] if rows else 0
