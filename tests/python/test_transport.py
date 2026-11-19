import json
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest
from resolveops_eval.transport import SourceClient, TransportError


def test_credentials_only_go_to_evaluator_routes_and_redirects_are_not_followed():
    captured = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            captured.append((self.path, self.headers.get("X-Evaluator-Key")))
            if self.path == "/redirect":
                self.send_response(302)
                self.send_header("Location", "/stolen")
            else:
                self.send_response(200)
            self.end_headers()
            self.wfile.write(json.dumps({"ok": True}).encode())

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            client = SourceClient(f"http://127.0.0.1:{server.server_port}", "private-key", 5)
            assert client.request("GET", "/api/v1/example").status == 200
            assert client.request("GET", "/internal/evaluator/v1/example").status == 200
            assert client.request("GET", "/redirect").status == 302
        finally:
            server.shutdown()
            thread.join()
    assert captured == [
        ("/api/v1/example", None),
        ("/internal/evaluator/v1/example", "private-key"),
        ("/redirect", None),
    ]


def test_slow_drip_cannot_extend_the_per_request_wall_clock_bound():
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            body = b'{"ok":true}'
            self.send_response(200)
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            try:
                for byte in body:
                    self.wfile.write(bytes([byte]))
                    self.wfile.flush()
                    time.sleep(0.03)
            except (BrokenPipeError, ConnectionResetError):
                pass

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            client = SourceClient(f"http://127.0.0.1:{server.server_port}", "private-key", 0.1)
            with pytest.raises(TransportError):
                client.request("GET", "/slow")
        finally:
            server.shutdown()
            thread.join()
