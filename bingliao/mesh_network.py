"""Same-link peer discovery and member-scoped, authenticated message replication."""
import datetime
import hashlib
import hmac
import http.client
import ipaddress
import json
import os
import shutil
import socket
import ssl
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from cryptography import x509
from cryptography.hazmat.primitives import serialization
from cryptography.x509.oid import NameOID

from mesh_store import canonical, digest, message_ref, valid_hex, verify
from legacy import migrate_batch
from server import PRESENCE_SECONDS, RequestError, local_addresses, name_value, now

GROUP = "239.255.87.65"
DISCOVERY_PORT = 38765
MAX_BATCH = 4 * 1024 * 1024


def tls_server(store):
    key = store.signer
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "Tongwang LAN")])
    now = datetime.datetime.now(datetime.timezone.utc)
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
            .serial_number(x509.random_serial_number()).not_valid_before(now - datetime.timedelta(days=1))
            .not_valid_after(now + datetime.timedelta(days=3650)).sign(key, None))
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    with tempfile.TemporaryDirectory(dir=store.data_dir) as tmp:
        chain = Path(tmp) / "identity.pem"
        chain.write_bytes(cert.public_bytes(serialization.Encoding.PEM) + key.private_bytes(
            serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
        ctx.load_cert_chain(chain)
    return ctx, digest(cert.public_bytes(serialization.Encoding.DER))


class PeerHandler(BaseHTTPRequestHandler):
    def setup(self):
        self.request.settimeout(12)
        self.request = self.server.network.tls.wrap_socket(self.request, server_side=True)
        super().setup()

    def log_message(self, *args):
        pass

    def reply(self, status, length):
        self.send_response(status)
        self.send_header("Content-Length", str(length))
        self.end_headers()

    def do_POST(self):
        store = self.server.network.store
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size < 8192 or self.path != "/peer":
                raise ValueError()
            request = verify(json.loads(self.rfile.read(size)), "request")
            if request["target"] != store.key or request["channel"] != self.connection.get_channel_binding().hex():
                raise ValueError()
            peer, op = request["by"], request["op"]
            if op == "blob":
                with store.connect() as db:
                    path, size = store.blob(db, peer, request["ref"])
                with path.open("rb") as source:
                    self.reply(200, size)
                    shutil.copyfileobj(source, self.wfile, 256 * 1024)
                return
            after = request["after"]
            if op != "pull" or type(after) is not int or not 0 <= after < 2**63:
                raise ValueError()
            # The next pull acknowledges only events already durably committed by that peer.
            if after:
                with store.connect() as db:
                    db.execute("""INSERT INTO peer_progress(key,acked) VALUES(?,?)
                        ON CONFLICT(key) DO UPDATE SET acked=MAX(acked,excluded.acked)""", (peer, after))
            payload = canonical(store.feed(peer, after))
            self.reply(200, len(payload))
            self.wfile.write(payload)
        except (KeyError, ValueError, RequestError, TypeError, OverflowError):
            self.reply(404, 0)


class Network:
    def __init__(self, store, interface=None, discovery_port=DISCOVERY_PORT):
        self.store = store
        self.port = discovery_port
        self.interface = interface
        self.interfaces = [interface] if interface else local_addresses("0.0.0.0")
        self.tls, self.fingerprint = tls_server(store)
        self.http = ThreadingHTTPServer((interface or "0.0.0.0", 0), PeerHandler)
        self.http.network = self
        self.stopped = threading.Event()
        self.peers = {}
        self.lock = threading.Lock()
        self.running = set()
        self.workers = ThreadPoolExecutor(max_workers=6, thread_name_prefix="peer")
        self.udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
        try:
            self.udp.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            self.udp.bind(("", discovery_port))
            self.udp.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_TTL, 1)
            self.udp.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_LOOP, 1)
            joined = []
            for addr in self.interfaces:
                try:
                    self.udp.setsockopt(socket.IPPROTO_IP, socket.IP_ADD_MEMBERSHIP,
                                        socket.inet_aton(GROUP) + socket.inet_aton(addr))
                    joined.append(addr)
                except OSError:
                    continue
            if not joined:
                raise OSError("无法在本机网卡上加入并聊局域网发现组。")
            self.interfaces = joined
            self.udp.settimeout(.3)
        except BaseException:
            self.udp.close()
            self.http.server_close()
            self.workers.shutdown()
            raise
        self.threads = [threading.Thread(target=self.http.serve_forever, daemon=True),
                        threading.Thread(target=self.discover, daemon=True),
                        threading.Thread(target=self.tick, daemon=True),
                        threading.Thread(target=self.migrate, daemon=True)]
        for thread in self.threads:
            thread.start()

    def announce(self, leaving=False):
        with self.store.connect() as db:
            me = self.store.me(db, False)
            if me and not leaving:
                db.execute("INSERT OR REPLACE INTO peer_presence VALUES(?,?)", (me["id"], now()))
        if not me:
            return
        data = self.store.sign("presence", {"protocol": "tongwang/2", "name": me["name"],
            "port": self.http.server_port, "cert": self.fingerprint, "leaving": leaving})
        packet = canonical(data)
        for addr in self.interfaces:
            try:
                self.udp.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_IF, socket.inet_aton(addr))
                self.udp.sendto(packet, (GROUP, self.port))
            except OSError:
                continue

    def migrate(self):
        after = 0
        while not self.stopped.is_set():
            after = migrate_batch(self.store, after)
            self.stopped.wait(.1 if after else 12)

    def discover(self):
        while not self.stopped.is_set():
            try:
                packet, (ip, _) = self.udp.recvfrom(2048)
                data = verify(json.loads(packet), "presence")
                key = data["by"]
                if data["protocol"] != "tongwang/2" or key == self.store.key or not valid_hex(data.get("cert")):
                    continue
                if type(data["port"]) is not int or not 0 < data["port"] <= 65535:
                    continue
                # A multicast on the loopback adapter also reaches sibling nodes on this machine.
                # Prefer an already-live LAN address for devices which have more than one adapter.
                name = name_value(data["name"], 24, "昵称")
                with self.lock:
                    if data.get("leaving"):
                        self.peers.pop(key, None)
                    else:
                        old = self.peers.get(key)
                        if old and not ipaddress.ip_address(old[0]).is_loopback and ipaddress.ip_address(ip).is_loopback:
                            continue
                        self.peers[key] = (ip, data["port"], data["cert"], time.monotonic())
                with self.store.connect() as db:
                    db.execute("BEGIN IMMEDIATE")
                    if data.get("leaving"):
                        db.execute("DELETE FROM peer_presence WHERE person=(SELECT person FROM peer_keys WHERE key=?)", (key,))
                    else:
                        self.store.remember(db, key, name, ip)
            except (TimeoutError, ValueError, KeyError, TypeError, RequestError, OSError):
                continue

    def tick(self):
        next_announce = 0
        next_interfaces = time.monotonic() + 12
        while not self.stopped.is_set():
            if not self.interface and time.monotonic() >= next_interfaces:
                active = local_addresses("0.0.0.0")
                for addr in set(active).symmetric_difference(self.interfaces):
                    join = addr in active
                    try:
                        self.udp.setsockopt(socket.IPPROTO_IP, socket.IP_ADD_MEMBERSHIP if join else socket.IP_DROP_MEMBERSHIP,
                                            socket.inet_aton(GROUP) + socket.inet_aton(addr))
                    except OSError:
                        if join:
                            continue
                    if join:
                        self.interfaces.append(addr)
                    else:
                        self.interfaces.remove(addr)
                next_interfaces = time.monotonic() + 12
            if time.monotonic() >= next_announce:
                self.announce()
                next_announce = time.monotonic() + 2
            with self.lock:
                for key, address in list(self.peers.items()):
                    if time.monotonic() - address[3] > PRESENCE_SECONDS:
                        del self.peers[key]
                    elif key not in self.running:
                        self.running.add(key)
                        self.workers.submit(self.pull, key, address)
            self.stopped.wait(1)

    def request(self, peer, endpoint, op, fields, consume):
        ip, port, fingerprint, _ = endpoint
        # The signed beacon pins this connection to the sender's current certificate.
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        ctx.check_hostname = False
        ctx.verify_mode = ssl.CERT_NONE
        conn = http.client.HTTPSConnection(ip, port, timeout=8, context=ctx)
        try:
            conn.connect()
            if not hmac.compare_digest(digest(conn.sock.getpeercert(binary_form=True)), fingerprint):
                raise ValueError("对端身份发生变化")
            body = canonical(self.store.sign("request", dict(fields, op=op, target=peer,
                                    channel=conn.sock.get_channel_binding().hex())))
            conn.request("POST", "/peer", body, {"Content-Type": "application/json"})
            response = conn.getresponse()
            if response.status != 200:
                raise ValueError("对端未返回数据")
            return consume(response)
        finally:
            conn.close()

    def download(self, peer, endpoint, msg):
        info = msg["file"]
        files = self.store.attachments
        target = files / ("sha256-" + info["sha256"])
        if target.is_file() and target.stat().st_size == info["size"]:
            return target.name

        def receive(response):
            size = int(response.getheader("Content-Length", "-1"))
            if size != info["size"]:
                raise ValueError("附件长度不匹配")
            with tempfile.NamedTemporaryFile(dir=files, delete=False) as f:
                path = Path(f.name)
                try:
                    remaining = size
                    check = hashlib.sha256()
                    while remaining:
                        block = response.read(min(remaining, 256 * 1024))
                        if not block:
                            raise ValueError("附件不完整")
                        f.write(block)
                        check.update(block)
                        remaining -= len(block)
                    if check.hexdigest() != info["sha256"]:
                        raise ValueError("附件校验失败")
                    f.close()
                    os.replace(path, target)
                finally:
                    f.close()
                    path.unlink(missing_ok=True)
        self.request(peer, endpoint, "blob", {"ref": message_ref(msg)}, receive)
        return target.name

    def pull(self, peer, endpoint):
        try:
            with self.store.connect() as db:
                if not self.store.me(db, False):
                    return
                row = db.execute("SELECT received FROM peer_progress WHERE key=?", (peer,)).fetchone()
                after = row[0] if row else 0
            for _ in range(12):
                if self.stopped.is_set():
                    break
                page = self.request(peer, endpoint, "pull", {"after": after},
                                    lambda r: json.loads(r.read(MAX_BATCH + 1)))
                if not isinstance(page, list) or len(page) > 24:
                    raise ValueError("同步分页无效")
                for event in page:
                    seq = event["seq"]
                    if type(seq) is not int or not after < seq < 2**63:
                        raise ValueError("同步游标无效")
                    msg = self.store.check_event(event, peer)
                    file_key = None
                    if msg and msg["file"]:
                        with self.store.connect() as db:
                            known = db.execute("SELECT 1 FROM peer_messages WHERE ref=?", (message_ref(msg),)).fetchone()
                        if not known:
                            file_key = self.download(peer, endpoint, msg)
                    self.store.ingest(peer, event, msg, file_key)
                    after = seq
                if len(page) < 24:
                    break
        except (OSError, ValueError, KeyError, TypeError, http.client.HTTPException, RequestError):
            # Discovery retries with a fresh endpoint and the last committed cursor.
            pass
        finally:
            with self.lock:
                self.running.discard(peer)

    def close(self):
        self.stopped.set()
        self.threads[2].join()
        self.announce(True)
        self.udp.close()
        self.http.shutdown()
        self.http.server_close()
        self.threads[1].join()
        self.threads[3].join()
        self.workers.shutdown(wait=True, cancel_futures=True)
        with self.store.connect() as db:
            db.execute("DELETE FROM peer_presence")
