import os
import socket
import ssl
import tempfile
import threading
import unittest
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, HTTPServer
from socketserver import StreamRequestHandler, ThreadingTCPServer
from pathlib import Path
from unittest import mock

import support  # noqa: F401 - 엔진의 경로를 넣는다.

from sonyvolte import certificates, github
from sonyvolte.contract import EngineError
from sonyvolte.control import Control

# 이 시험에서만 쓴다. 루트의 키는 만든 뒤 지웠고, 이 PC에 루트로 등록하지 않는다.
ROOT = """\
-----BEGIN CERTIFICATE-----
MIIBgzCCASigAwIBAgIUf885A8fHe8vW8kKhtT9ERw3uIegwCgYIKoZIzj0EAwIw
HjEcMBoGA1UEAwwTc29ueXZvbHRlIHRlc3Qgcm9vdDAgFw0yNjEyMjYxNTE4NDha
GA8yMTI2MTIwMjE1MTg0OFowHjEcMBoGA1UEAwwTc29ueXZvbHRlIHRlc3Qgcm9v
dDBZMBMGByqGSM49AgEGCCqGSM49AwEHA0IABI9eFIThkpkdXOssfTxiPzh/OnUx
nVmwvxUZ0w1hDXsVskIyO4HksiQA/Z+57z0ihZglJi+MFt02D3Cq+2BCYQWjQjBA
MB0GA1UdDgQWBBQ6XQWFudAgYfs8V7rZKFu4rwSTYjAPBgNVHRMBAf8EBTADAQH/
MA4GA1UdDwEB/wQEAwICBDAKBggqhkjOPQQDAgNJADBGAiEAk3qLOGgQOM/zIRWQ
8SsJaNhICNIne8RQEQrVKVbRwv0CIQCXP7hcwA7r6VSzhwlyCMCTGD79tyqPyRh3
HjiEPPjDxw==
-----END CERTIFICATE-----
"""
SERVER = """\
-----BEGIN CERTIFICATE-----
MIIBkjCCATigAwIBAgIUCQZoeJR03GpVVaQ2FU5PaJ//wp0wCgYIKoZIzj0EAwIw
HjEcMBoGA1UEAwwTc29ueXZvbHRlIHRlc3Qgcm9vdDAgFw0yNjEyMjYxNTE4NDha
GA8yMTI2MTIwMjE1MTg0OFowFDESMBAGA1UEAwwJbG9jYWxob3N0MFkwEwYHKoZI
zj0CAQYIKoZIzj0DAQcDQgAET/zCEACEAOhzXNpLlJ62U3UmhQFY/FGl7jdwcYi2
1ufRYWIhwyYl/vGAalQ3mriC/EhXqounNHwKtOESze1zF6NcMFowFAYDVR0RBA0w
C4IJbG9jYWxob3N0MBMGA1UdJQQMMAoGCCsGAQUFBwMBMAwGA1UdEwEB/wQCMAAw
HwYDVR0jBBgwFoAUOl0FhbnQIGH7PFe62ShbuK8Ek2IwCgYIKoZIzj0EAwIDSAAw
RQIhAMwZTyVD5aUlYkjZSWNKt8qk5Jrk879eFC/gJEOy6CXQAiBsEKti6pHGG+Tt
ovg2oiwouGEvAiqKC5RI0CV0E8T0MQ==
-----END CERTIFICATE-----
-----BEGIN PRIVATE KEY-----
MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQg4b8ckYEuHPIG5hgW
PudqBsjwrQNQS2XApRk438pp6N6hRANCAARP/MIQAIQA6HNc2kuUnrZTdSaFAVj8
UaXuN3BxiLbW59FhYiHDJiX+8YBqVDeauIL8SFeqi6c0fAq04RLN7XMX
-----END PRIVATE KEY-----
"""


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        self.server.requests.append(self.path)
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b"ok")

    def log_message(self, *arguments):
        pass


class Server(HTTPServer):
    def __init__(self):
        super().__init__(("127.0.0.1", 0), Handler)
        self.requests, self.connections = [], 0
        self.tls = ssl.create_default_context(ssl.Purpose.CLIENT_AUTH)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder, "server.pem")
            path.write_text(SERVER + ROOT, encoding="ascii")
            self.tls.load_cert_chain(path)

    def get_request(self):
        connection, address = super().get_request()
        self.connections += 1
        connection.settimeout(5)
        # 확인하지 못한 쪽이 연결을 끊으면 OSError이고, 서버는 다음 연결을 받는다.
        return self.tls.wrap_socket(connection, server_side=True), address

    def handle_error(self, request, client_address):
        pass


class Proxy(StreamRequestHandler):
    """CONNECT만 받아 server.target으로 잇는다."""

    def handle(self):
        while self.rfile.readline().strip():
            pass
        with socket.create_connection(self.server.target, 5) as target:
            self.wfile.write(b"HTTP/1.1 200 OK\r\n\r\n")
            back = threading.Thread(target=self.copy, args=(target, self.connection))
            back.start()
            self.copy(self.connection, target)
            back.join()

    @staticmethod
    def copy(source, target):
        try:
            while data := source.recv(65536):
                target.sendall(data)
            target.shutdown(socket.SHUT_WR)
        except OSError:
            pass


class CertificateTest(unittest.TestCase):
    def setUp(self):
        self.server = Server()
        thread = threading.Thread(target=self.server.serve_forever, args=(0.02,))
        thread.start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(thread.join)
        self.addCleanup(self.server.shutdown)
        connect = socket.create_connection
        for patch in (
            # 이 PC의 프록시를 거치지 않는다.
            mock.patch.dict(os.environ, {"no_proxy": "*"}),
            # localhost를 IPv6로 먼저 연결하다가 2초씩 기다리지 않게 한다.
            mock.patch("socket.create_connection", lambda to, *rest: connect(("127.0.0.1", to[1]), *rest)),
        ):
            patch.start()
            self.addCleanup(patch.stop)
        self.client = github.GitHub(Control(None), "owner/name")

    def url(self, host="localhost"):
        return f"https://{host}:{self.server.server_port}/file"

    def trusting(self, certificate=ROOT):
        """Windows가 루트를 받아 와 믿은 것처럼 한다."""
        return mock.patch.object(certificates, "_verify", return_value=[ssl.PEM_cert_to_DER_cert(certificate)])

    def assert_refused(self, url):
        with self.assertRaises(EngineError) as caught:
            self.client._get(url)
        self.assertEqual((caught.exception.reason, caught.exception.details), ("network", {"cause": "tls"}))
        self.assertEqual(self.server.requests, [])

    def test_root_found_by_windows_is_used_for_the_next_requests(self):
        with self.trusting() as verify:
            self.assertEqual(self.client._get(self.url()), b"ok")
            self.assertEqual(self.client._get(self.url()), b"ok")
        host, chain = verify.call_args.args
        self.assertEqual(host, "localhost")
        self.assertEqual(chain[0], ssl.PEM_cert_to_DER_cert(SERVER[: SERVER.index("-----BEGIN PRIVATE")]))
        verify.assert_called_once()
        # 확인하지 않은 연결로는 요청을 보내지 않는다.
        self.assertEqual((self.server.requests, self.server.connections), (["/file"] * 2, 4))

    def test_certificate_windows_does_not_trust_is_refused(self):
        self.assert_refused(self.url())

    def test_proxy(self):
        proxy = ThreadingTCPServer(("127.0.0.1", 0), Proxy)
        proxy.target = self.server.server_address
        thread = threading.Thread(target=proxy.serve_forever, args=(0.02,))
        thread.start()
        self.addCleanup(proxy.server_close)
        self.addCleanup(thread.join)
        self.addCleanup(proxy.shutdown)
        os.environ.update({"no_proxy": "", "https_proxy": f"http://127.0.0.1:{proxy.server_address[1]}"})
        with self.trusting():
            self.assertEqual(self.client._get(self.url()), b"ok")

    def test_connection_lost_while_asking_keeps_its_cause(self):
        lost = urllib.error.URLError(TimeoutError())
        with (
            mock.patch.object(certificates, "authorities", side_effect=[lost, ssl.PEM_cert_to_DER_cert(ROOT)]),
            mock.patch.object(github, "RETRY_DELAY", 0.01),
        ):
            self.assertEqual(self.client._get(self.url()), b"ok")

    def test_name_is_still_checked(self):
        with self.trusting():
            self.assert_refused(self.url("127.0.0.1"))

    def test_only_an_unknown_issuer_is_asked(self):
        context = certificates.context_with(ssl.PEM_cert_to_DER_cert(ROOT))
        with self.assertRaises(urllib.error.URLError) as caught:
            urllib.request.urlopen(self.url("127.0.0.1"), timeout=5, context=context)
        self.assertIsInstance(caught.exception.reason, ssl.SSLCertVerificationError)
        self.assertFalse(certificates.is_unknown_issuer(caught.exception))
        self.assertFalse(certificates.is_unknown_issuer(TimeoutError()))


if __name__ == "__main__":
    unittest.main()
