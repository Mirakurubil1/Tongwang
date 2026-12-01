"""The desktop's loopback chat API and its LAN peer service."""
import argparse
import json
import os
import secrets
import sys
import threading
import webbrowser
from contextlib import contextmanager
from http.cookies import CookieError, SimpleCookie
from pathlib import Path
from urllib.parse import urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mesh_network import DISCOVERY_PORT, Network
from mesh_store import Store, default_data
from legacy import prepare
from server import ChatHandler, ChatServer, RequestError
from skill_package import skill_zip


class LocalHandler(ChatHandler):
    def session_token(self):
        try:
            cookies = SimpleCookie(self.headers.get("Cookie", ""))
            name = "tongwang_node_" + self.server.store.key[:16]
            if name in cookies:
                return cookies[name].value
        except CookieError:
            pass
        return super().session_token()

    def person(self, db):
        if not secrets.compare_digest(self.session_token(), self.server.store.token):
            raise RequestError(401, "请使用本机同网身份。")
        return self.server.store.me(db)

    def join(self):
        if not secrets.compare_digest(self.session_token(), self.server.store.token):
            raise RequestError(401, "请从本机客户端打开聊天。")
        data = self.read_json()
        store = self.server.store
        store.profile(data.get("name"), data.get("previous_token"))
        with store.connect() as db:
            self.send_json({"id": store.me(db)["id"]}, 200)

    def dispatch(self, write):
        path = urlsplit(self.path).path
        if path == "/api/local/status" and not write:
            self.send_json({"running": True, "pid": os.getpid(), "network_ready": self.server.network is not None,
                            "network_error": self.server.network_error})
        elif path == "/api/skill.zip" and not write:
            self.send_bytes(skill_zip(), "application/zip", extra={"Content-Disposition": 'attachment; filename="tongwang-skill.zip"'})
        elif path == "/api/local/session" and write:
            # The browser receives this per-run secret through the URL fragment of the local launcher only.
            if self.headers.get("X-Tongwang") != "1" or self.headers.get("X-Tongwang-Launch") != self.server.browser_key:
                self.send_json({"error": "请从同网打开浏览器。"}, 403)
            else:
                name = "tongwang_node_" + self.server.store.key[:16]
                self.send_json({"ok": True}, extra={"Set-Cookie": name + "=" + self.server.store.token + "; HttpOnly; SameSite=Strict; Path=/"})
        else:
            super().dispatch(write)

    def rooms(self, db, person_id):
        rooms = super().rooms(db, person_id)
        for room in rooms:
            room["ai_ref"] = self.server.store.public_room(db, room["id"])
        return rooms

    def create_room(self, person_id, value):
        return self.server.store.create(value)

    def save_message(self, db, room_id, person_id, nonce, body="", file_key=None, file_name=None, file_size=None):
        return self.server.store.save(db, room_id, person_id, nonce, body, file_key, file_name, file_size)


@contextmanager
def instance_lock(folder):
    folder.mkdir(parents=True, exist_ok=True)
    with (folder / "node.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            yield False
            return
        yield True


def main():
    parser = argparse.ArgumentParser(description="同网 · 自动加入局域网")
    parser.add_argument("--data-dir", type=Path, default=default_data())
    parser.add_argument("--interface", default=os.environ.get("TONGWANG_INTERFACE"), help="指定发现与同步使用的本机 IPv4 网卡")
    parser.add_argument("--discovery-port", type=int, default=os.environ.get("TONGWANG_DISCOVERY_PORT", DISCOVERY_PORT))
    parser.add_argument("--managed", action="store_true")
    parser.add_argument("--open", action="store_true")
    args = parser.parse_args()
    path = args.data_dir / "node.json"
    with instance_lock(args.data_dir) as acquired:
        if not acquired:
            import time
            for _ in range(50):
                try:
                    value = json.loads(path.read_text(encoding="utf-8"))
                    from cli import running
                    if running(args.data_dir):
                        if args.managed:
                            print(json.dumps(value), flush=True)
                        if args.open:
                            webbrowser.open(value["browser"])
                        return
                except (OSError, ValueError):
                    pass
                time.sleep(.1)
            raise SystemExit("同网正在启动，请稍后重试。")
        store = Store(args.data_dir)
        prepare(store)
        with ChatServer(("127.0.0.1", 0), args.data_dir, LocalHandler) as server:
            server.store = store
            server.browser_key = secrets.token_urlsafe(32)
            server.network = None
            server.network_error = ""
            stopping = threading.Event()
            def connect_lan():
                while not stopping.is_set():
                    try:
                        server.network = Network(store, args.interface, args.discovery_port)
                        server.network_error = ""
                        return
                    except OSError as error:
                        server.network_error = str(error)
                        stopping.wait(4)
            connector = threading.Thread(target=connect_lan, daemon=True)
            connector.start()
            try:
                with store.connect() as db:
                    me = store.me(db, False)
                info = {"port": server.server_port, "token": store.token, "name": me["name"] if me else "",
                        "pid": os.getpid(), "browser": f"http://127.0.0.1:{server.server_port}/#local={server.browser_key}"}
                temp = path.with_suffix(".tmp")
                temp.write_text(json.dumps(info), encoding="utf-8")
                os.replace(temp, path)
                if args.managed:
                    print(json.dumps(info), flush=True)
                else:
                    print("同网已启动。按 Ctrl+C 退出。", flush=True)
                if args.open:
                    webbrowser.open(info["browser"])
                if args.managed:
                    def stop():
                        sys.stdin.buffer.read(1)
                        server.shutdown()
                    threading.Thread(target=stop, daemon=True).start()
                try:
                    server.serve_forever(poll_interval=.2)
                except KeyboardInterrupt:
                    pass
            finally:
                path.unlink(missing_ok=True)
                stopping.set()
                connector.join()
                if server.network is not None:
                    server.network.close()


if __name__ == "__main__":
    main()
