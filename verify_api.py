import concurrent.futures
import json
import tempfile
from pathlib import Path
from urllib.parse import quote

from http_fixture import ChatServer, exchange
from server import address_priority


class Client:
    def __init__(self, server, source, destination=None):
        self.server = server
        self.source = source
        self.destination = destination
        self.cookie = ""

    def request(self, path, data=None, expected=200, headers=None):
        hdr = {"Cookie": self.cookie}
        if data is not None:
            hdr.update({"X-Tongwang": "1", "Content-Type": "application/json"})
        hdr.update(headers or {})
        body = json.dumps(data).encode() if isinstance(data, dict) else data
        response = exchange(self.server, self.source, "GET" if data is None else "POST", path, hdr, body or b"", self.destination)
        raw = response.read()
        assert response.status == expected, (path, response.status, raw)
        cookie = response.getheader("Set-Cookie")
        if cookie:
            self.cookie = cookie.split(";")[0]
        return json.loads(raw) if response.getheader("Content-Type").startswith("application/json") else raw

    def post(self, path, data, expected=200, headers=None):
        return self.request("/api" + path, data, expected, headers)

    def join(self, name):
        return self.post("/join", {"name": name}, 201)["id"]

    def state(self, suffix=""):
        return self.request("/api/state" + suffix)

    def send(self, room, number, body):
        return self.post(f"/rooms/{room}/send", {"body": body, "nonce": f"{number:032x}"})["id"]

    def download(self, id, expected=200):
        return self.request(f"/api/file/{id}", expected=expected)


with tempfile.TemporaryDirectory() as temporary:
    data_dir = Path(temporary)
    server = ChatServer(("0.0.0.0", 0), data_dir)
    try:
        server.addresses = ["127.0.0.1", "192.168.1.23", "10.0.0.50"]
        alice = Client(server, "127.0.0.1")
        bob = Client(server, "192.168.1.19", "192.168.1.23")
        carol = Client(server, "10.0.0.21", "10.0.0.50")
        alice.request("/api/state", expected=401)
        alice.post("/join", {"name": "拒绝"}, 403, {"Origin": "http://different.example"})
        alice_id = alice.join("小艾")
        bob_id = bob.join("小波")
        carol_id = carol.join("小林")
        local_state = alice.state()
        assert local_state["me"]["ip"] == "192.168.1.23"
        assert local_state["entry"] == f"http://192.168.1.23:{server.server_port}"
        assert {person["ip"] for person in local_state["people"]} == {"192.168.1.19", "10.0.0.21"}
        assert all(person["online"] for person in local_state["people"])
        assert next(person for person in bob.state()["people"] if person["id"] == alice_id)["ip"] == "192.168.1.23"
        from_second_adapter = carol.state()
        assert from_second_adapter["entry"] == f"http://10.0.0.50:{server.server_port}"
        assert next(person for person in from_second_adapter["people"] if person["id"] == alice_id)["ip"] == "10.0.0.50"
        with server.connect() as db:
            db.execute("UPDATE people SET last_seen = 0 WHERE id = ?", (alice_id,))
        offline_host = next(person for person in bob.state()["people"] if person["id"] == alice_id)
        assert not offline_host["online"] and offline_host["ip"] == "192.168.1.23"
        server.addresses = ["127.0.0.1"]
        without_lan = alice.state()
        assert without_lan["entry"] is None and without_lan["me"]["ip"] == "127.0.0.1"
        server.addresses = ["127.0.0.1", "192.168.1.23", "10.0.0.50"]

        def direct(client, peer):
            return client.post("/rooms", {"kind": "direct", "person": peer}, 201)["id"]

        with concurrent.futures.ThreadPoolExecutor() as pool:
            first = pool.submit(direct, alice, bob_id)
            second = pool.submit(direct, bob, alice_id)
            room = first.result()
            assert second.result() == room

        group = alice.post("/rooms", {"kind": "group", "people": [bob_id, carol_id], "name": "三人小组"}, 201)["id"]
        assert group != room
        assert {item["id"] for item in bob.state()["rooms"]} == {room, group}
        assert [item["id"] for item in carol.state()["rooms"]] == [group]
        assert "messages" not in carol.state(f"?room={room}")
        carol.post(f"/rooms/{room}/send", {"body": "oops", "nonce": "0" * 32}, 404)

        sent = alice.send(room, 1, "你好\n第二行 <b>原样显示</b>")
        assert alice.send(room, 1, "重试") == sent
        received = bob.state(f"?room={room}")
        assert len(received["messages"]) == 1 and received["messages"][0]["body"].startswith("你好\n")
        assert next(item for item in received["rooms"] if item["id"] == room)["unread"] == 1
        bob.post(f"/rooms/{room}/read", {"id": sent})
        assert next(item for item in bob.state()["rooms"] if item["id"] == room)["unread"] == 0

        contents = bytes(range(256)) * 4096
        file_headers = {"Content-Type": "application/octet-stream", "X-File-Name": quote("中文 文件.txt"), "X-Message-Id": f"{2:032x}"}
        uploaded = alice.post(f"/rooms/{room}/file", contents, 201, file_headers)["id"]
        assert alice.post(f"/rooms/{room}/file", contents, 201, file_headers)["id"] == uploaded
        assert len(list((data_dir / "attachments").iterdir())) == 1
        assert bob.download(uploaded) == contents
        carol.download(uploaded, 404)
        carol.post(f"/rooms/{room}/file", contents, 404, file_headers)
        alice.post(f"/rooms/{room}/file", b"", 413, {**file_headers, "Content-Length": str(100 * 1024 * 1024 + 1)})

        group_message = carol.send(group, 1, "群聊消息")
        assert alice.state(f"?room={group}")["messages"][0]["id"] == group_message
        bob.post(f"/rooms/{room}/delete", {})
        assert [item["id"] for item in bob.state()["rooms"]] == [group]
        assert alice.download(uploaded) == contents
        bob.download(uploaded, 404)
        assert direct(bob, alice_id) == room
        assert bob.state(f"?room={room}")["messages"] == []
        bob.post(f"/rooms/{room}/delete", {})
        after_delete = alice.send(room, 3, "删除后的新消息")
        assert [item["id"] for item in bob.state(f"?room={room}")["messages"]] == [after_delete]
        bob.download(uploaded, 404)

        for number in range(4, 69):
            alice.send(room, number, f"第 {number} 条")
        recent = bob.state(f"?room={room}")
        assert recent["more"] and len(recent["messages"]) == 60
        older = bob.state(f"?room={room}&before={recent['messages'][0]['id']}")
        assert len(older["messages"]) == 6 and older["messages"][0]["id"] == after_delete and not older["more"]
        delta = bob.state(f"?room={room}&after={after_delete}")
        assert delta["more"] and len(delta["messages"]) == 60

        def topic(client, peer, name):
            return client.post("/rooms", {"kind": "direct", "person": peer, "name": name}, 201)["id"]

        project = topic(alice, bob_id, "工作")
        casual = topic(alice, bob_id, "日常")
        assert len({room, project, casual}) == 3
        assert topic(bob, alice_id, " 工作 ") == project
        project_text = alice.send(project, 1, "工作专用消息")
        casual_file = alice.post(f"/rooms/{casual}/file", contents, 201, file_headers)["id"]
        assert [msg["id"] for msg in bob.state(f"?room={project}")["messages"]] == [project_text]
        assert [msg["id"] for msg in bob.state(f"?room={casual}")["messages"]] == [casual_file]
        assert "messages" not in carol.state(f"?room={project}")
        carol.download(casual_file, 404)
        bob.post(f"/rooms/{project}/read", {"id": project_text})
        counters = {item["id"]: item for item in bob.state()["rooms"]}
        assert counters[project]["unread"] == 0
        assert counters[casual]["unread"] == 1 and counters[casual]["last_incoming_id"] == casual_file
        bob.post(f"/rooms/{project}/delete", {})
        assert casual in {item["id"] for item in bob.state()["rooms"]}
        assert bob.download(casual_file) == contents
    finally:
        server.server_close()

    server = ChatServer(("0.0.0.0", 0), data_dir)
    try:
        alice.server = bob.server = server
        assert alice.download(uploaded) == contents
        saved = bob.state(f"?room={room}")
        assert saved["me"]["id"] == bob_id and len(saved["messages"]) == 60
        bob.download(uploaded, 404)
    finally:
        server.server_close()

assert sorted(["198.18.0.1", "192.168.1.23", "127.0.0.1"], key=lambda ip: address_priority(ip, "198.18.0.1")) == ["127.0.0.1", "192.168.1.23", "198.18.0.1"]
print("PASS: LAN IP display on both adapters, loopback fallback, distinct source IPs, isolated topics, attachments, and persistence.")
