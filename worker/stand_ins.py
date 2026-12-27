"""For local work only: file storage and a mailbox, in place of Supabase Storage and Gmail. Nothing leaves this computer.

Port 9000 keeps files (GET and PUT, like the S3 calls the workers make) and lists the emails at /mail. Port 2525 takes emails.
"""
import json
import socketserver
import ssl
import subprocess
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import quote, unquote, urlsplit

ROOT = Path("/stand-ins")
FILES, MAIL, CERT, KEY = ROOT / "files", ROOT / "mail", ROOT / "cert.pem", ROOT / "key.pem"


class Storage(BaseHTTPRequestHandler):
    def _file(self) -> Path:
        return FILES / quote(unquote(urlsplit(self.path).path), safe="")  # one flat, safe name per object

    def _reply(self, status: int, body: bytes = b"") -> None:
        self.send_response(status)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Access-Control-Allow-Origin", "http://localhost:4200")  # the website on this computer uploads from its own address
        self.end_headers()
        self.wfile.write(body)

    def do_OPTIONS(self):
        self.send_response(204)
        for name, value in (("Origin", "http://localhost:4200"), ("Methods", "PUT"), ("Headers", "content-type, if-none-match")):
            self.send_header(f"Access-Control-Allow-{name}", value)
        self.end_headers()

    def do_GET(self):
        if self.path == "/mail":
            self._reply(200, json.dumps([p.read_text() for p in sorted(MAIL.iterdir(), key=lambda p: p.stat().st_mtime)]).encode())
        elif self._file().is_file():
            self._reply(200, self._file().read_bytes())
        else:
            self._reply(404)

    def do_PUT(self):
        self._file().write_bytes(self.rfile.read(int(self.headers["Content-Length"])))
        self._reply(200)

    def log_message(self, *_):
        pass


class Mailbox(socketserver.StreamRequestHandler):
    def handle(self):
        lines, say = self.rfile, lambda text: self.request.sendall(text + b"\r\n")
        say(b"220 local mailbox")
        while line := lines.readline():
            command = line[:4].upper()
            if command == b"EHLO":
                say(b"250-local\r\n250-STARTTLS\r\n250 AUTH PLAIN LOGIN")
            elif command == b"STAR":
                say(b"220 go")
                tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                tls.load_cert_chain(CERT, KEY)
                self.request = tls.wrap_socket(self.request, server_side=True)
                lines = self.request.makefile("rb")
            elif command == b"AUTH":
                say(b"235 ok")
            elif command == b"DATA":
                say(b"354 go")
                body = b""
                while (line := lines.readline()) not in (b".\r\n", b""):
                    body += line
                (MAIL / f"{len(list(MAIL.iterdir())):06}-{threading.get_ident()}.eml").write_bytes(body)
                say(b"250 kept")
            elif command == b"QUIT":
                say(b"221 bye")
                return
            else:
                say(b"250 ok")


if __name__ == "__main__":
    for folder in (FILES, MAIL):
        folder.mkdir(exist_ok=True)
    if not CERT.exists():  # the email worker insists on a certificate it can check, so make one for this container's name
        name = "verity-local-stand-ins"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "3650", "-subj", f"/CN={name}",
                        "-addext", f"subjectAltName=DNS:{name}", "-keyout", KEY, "-out", CERT], check=True, capture_output=True)
    mailbox = socketserver.ThreadingTCPServer(("", 2525), Mailbox)
    threading.Thread(target=mailbox.serve_forever, daemon=True).start()
    ThreadingHTTPServer(("", 9000), Storage).serve_forever()
