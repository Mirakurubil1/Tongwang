import base64
import io
import json
import sys
import tempfile
from http.client import HTTPResponse
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent / "tongwang"))
from server import ChatHandler, ChatServer


class WireSocket:
    def __init__(self, request, destination=("127.0.0.1", 8765)):
        self.request = request
        self.reply = io.BytesIO()
        self.destination = destination

    def getsockname(self):
        return self.destination

    def settimeout(self, value):
        pass

    def makefile(self, mode, *args):
        return io.BytesIO(self.request)

    def sendall(self, data):
        self.reply.write(data)


def exchange(server, source, method, path, headers, body, destination=None):
    hdr = {str(key).lower(): str(value) for key, value in headers.items()}
    hdr["connection"] = "close"
    hdr["host"] = hdr.get("host", "127.0.0.1:8765")
    if method == "POST" and "content-length" not in hdr:
        hdr["content-length"] = len(body)
    raw = f"{method} {path} HTTP/1.1\r\n"
    raw += "".join(f"{key}: {value}\r\n" for key, value in hdr.items()) + "\r\n"
    request = WireSocket(raw.encode("latin-1") + body, (destination or "127.0.0.1", server.server_port))
    ChatHandler(request, (source, 55000), server)
    response = HTTPResponse(WireSocket(request.reply.getvalue()))
    response.begin()
    return response


def main():
    with tempfile.TemporaryDirectory() as temporary:
        with ChatServer(("127.0.0.1", 0), Path(temporary)) as server:
            for line in sys.stdin:
                request = json.loads(line)
                response = exchange(server, request["source"], request["method"], request["path"], request["headers"], base64.b64decode(request["body"]))
                print(json.dumps({"id": request["id"], "status": response.status, "headers": response.getheaders(), "body": base64.b64encode(response.read()).decode()}), flush=True)


if __name__ == "__main__":
    main()
