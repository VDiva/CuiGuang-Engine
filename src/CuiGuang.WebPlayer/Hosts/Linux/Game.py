#!/usr/bin/env python3
"""Run the published player on a local origin without external dependencies."""
import argparse
import http.client
import json
import mimetypes
import os
from pathlib import Path
import shutil
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote, urlsplit
import webbrowser
import zlib


HERE = Path(__file__).resolve().parent
ROOT = HERE / "wwwroot"
RUNTIME = next((path.relative_to(ROOT).as_posix() for path in
                (ROOT / "_framework").glob("dotnet.native*.wasm")), "_framework/dotnet.native.wasm")
MIME = {
    ".wasm": "application/wasm", ".js": "text/javascript", ".mjs": "text/javascript",
    ".json": "application/json", ".html": "text/html; charset=utf-8",
    ".cgdata": "application/octet-stream", ".dat": "application/octet-stream",
}


class GameRequest(BaseHTTPRequestHandler):
    def setup(self):
        super().setup()
        self.connection.settimeout(20)

    def log_message(self, fmt, *args):
        if not self.server.checking and args and isinstance(args[0], int) and args[0] >= 400:
            super().log_message(fmt, *args)

    def do_GET(self):
        self.serve(False)

    def do_HEAD(self):
        self.serve(True)

    def serve(self, head_only):
        if self.headers.get("Host") != self.server.host:
            self.send_error(403)
            return
        try:
            url = urlsplit(self.path)
            path = unquote(url.path, errors="strict")
            if url.netloc or url.scheme or not path.startswith("/") or "\\" in path:
                raise ValueError
            parts = ("index.html" if path == "/" else path[1:]).split("/")
            if any(not p or p.startswith(".") or ":" in p or "\0" in p for p in parts):
                raise ValueError
            file = self.server.root.joinpath(*parts).resolve(strict=True)
            file.relative_to(self.server.root)
            if not file.is_file():
                raise ValueError
            source = file.open("rb")
        except (ValueError, OSError, RuntimeError):
            self.send_error(404)
            return
        with source:
            mime = MIME.get(file.suffix.lower()) or mimetypes.guess_type(str(file))[0]
            self.send_response(200)
            self.send_header("Content-Type", mime or "application/octet-stream")
            self.send_header("Content-Length", str(os.fstat(source.fileno()).st_size))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.send_header("Cross-Origin-Resource-Policy", "same-origin")
            self.end_headers()
            if not head_only:
                try:
                    shutil.copyfileobj(source, self.wfile, 128 * 1024)
                except (ConnectionError, TimeoutError):
                    pass  # User closed the tab or reloaded while assets were streaming.


class GameServer(ThreadingHTTPServer):
    request_queue_size = 64
    checking = False

    def __init__(self, root, port=0):
        self.root = root.resolve(strict=True)
        super().__init__(("127.0.0.1", port), GameRequest)
        self.host = f"127.0.0.1:{self.server_port}"


def player_port():
    # IndexedDB belongs to the whole browser origin, including the port. Pick the
    # same one after installs and updates. Optional override for local conflicts.
    meta = json.loads((HERE / "game.json").read_text(encoding="utf-8"))
    identity = meta.get("applicationId")
    if not identity or identity == "com.cuiguang.game":
        identity = meta["title"]
    return 12000 + zlib.crc32(identity.encode("utf-8")) % 20000


def check(server):
    server.checking = True
    def request(path, status, mime=None, host=None):
        client = http.client.HTTPConnection(*server.server_address, timeout=5)
        try:
            client.request("GET", path, headers={"Host": host or server.host})
            response = client.getresponse()
            if response.status != status or (mime and response.headers.get_content_type() != mime):
                raise RuntimeError(f"{path}: HTTP {response.status}, {response.getheader('Content-Type')}")
            if status == 200 and not response.read(1):
                raise RuntimeError(f"{path} is empty")
        finally:
            client.close()

    worker = threading.Thread(target=server.serve_forever, daemon=True)
    worker.start()
    try:
        request("/", 200, "text/html")
        request("/_framework/dotnet.js?test=1", 200, "text/javascript")
        request("/" + RUNTIME, 200, "application/wasm")
        request("/game-data.js", 200, "text/javascript")
        request("/game.cgdata", 200, "application/octet-stream")
        if (ROOT / "icon.png").exists():
            request("/icon.png", 200, "image/png")
        request("/_framework/", 404)
        request("/%2e%2e/Game.py", 404)
        request("/", 403, host="unexpected.invalid")
    finally:
        server.shutdown()
        worker.join()
    print("PASS loopback player files, MIME types, host and path restrictions")


def install_shortcut():
    desktop = Path(os.environ.get("XDG_DATA_HOME") or Path.home() / ".local/share") / "applications"
    desktop.mkdir(parents=True, exist_ok=True)
    script = str(HERE / "Game.py")
    if any(c in script for c in "\r\n"):
        raise ValueError("Please choose a path without line breaks")
    for ch in ('\\', '"', '$', chr(96)):
        script = script.replace(ch, "\\" + ch)
    script = script.replace("\\", "\\\\").replace("%", "%%")
    game = json.loads((HERE / "game.json").read_text(encoding="utf-8"))
    name = " ".join(game["title"].splitlines()).replace("\\", "\\\\")
    icon = ROOT / "icon.png"
    icon_entry = "Icon=" + str(icon).replace("\\", "\\\\") + "\n" if icon.is_file() else ""
    app_id = game["applicationId"]
    if not app_id.isascii() or not all(part.isalnum() for part in app_id.split(".")):
        raise ValueError("Invalid application identifier")
    filename = "cuiguang-game" if app_id == "com.cuiguang.game" else app_id
    dest = desktop / (filename + ".desktop")
    dest.write_text(f"[Desktop Entry]\nType=Application\nName={name}\n{icon_entry}"
                    f'Exec=python3 "{script}"\nTerminal=true\nCategories=Game;\n', encoding="utf-8")
    print(dest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--no-browser", action="store_true", help="only print the local address")
    mode.add_argument("--check", action="store_true", help="check local HTTP responses and exit")
    mode.add_argument("--install-shortcut", action="store_true", help="install a per-user desktop entry")
    parser.add_argument("--port", type=int, help="persistent browser origin port, 1024 to 65535")
    args = parser.parse_args()
    for path in ("index.html", "game-data.js", "game.cgdata", "_framework/dotnet.js", RUNTIME):
        if not (ROOT / path).is_file():
            raise FileNotFoundError(f"Missing wwwroot/{path}. Export the whole game folder.")
    if args.install_shortcut:
        install_shortcut()
        return
    if args.port is not None and not 1024 <= args.port <= 65535:
        parser.error("--port must be between 1024 and 65535")
    port = 0 if args.check else (args.port or player_port())
    try:
        server = GameServer(ROOT, port)
    except OSError as error:
        raise RuntimeError(f"Cannot bind loopback port {port}. Close the previous game or choose a fixed "
                           f"--port (a different port uses different saves). {error}") from error
    with server:
        if args.check:
            check(server)
            return
        address = f"http://{server.host}/index.html"
        print(f"{address}\nPress Ctrl+C here to stop.", flush=True)
        if not args.no_browser:
            threading.Thread(target=webbrowser.open, args=(address,), daemon=True).start()
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, RuntimeError) as error:
        print(f"CuiGuang Game: {error}", file=sys.stderr)
        sys.exit(1)
