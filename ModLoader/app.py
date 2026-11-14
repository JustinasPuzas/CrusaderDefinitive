"""Serve the Crusader mod library in a local desktop web window."""
import argparse
from contextlib import contextmanager
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import mimetypes
import os
from pathlib import Path
import secrets
import subprocess
import sys
import threading
import time
from urllib.parse import urlsplit
import webbrowser

from manager import Installation, check_game, find_game, import_mod
from lobby_sync import restore, session_file
from packages import ROOT, library
from Mods.LargeMaps.generate import PRESETS, generate

WEB = Path(__file__).resolve().parent / "web"
ACTIONS = {
    "Enabled": "disable", "Disabled": "enable", "Available": "enable", "Ready": "run",
    "Mixed": "enable", "Update available": "enable", "Incomplete": "locations",
    "Conflict": "locations", "Select game": "folder",
}


def mod_action(mod, status):
    if mod.key == "map-generator" and status == "Ready":
        return "generate"
    return ACTIONS[status]


def native_picker(kind):
    # Tk owns its main thread in a short-lived process, including when the server runs via pythonw.
    import tkinter as tk
    from tkinter import filedialog
    window = tk.Tk()
    window.withdraw()
    window.attributes("-topmost", True)
    try:
        if kind == "folder":
            return filedialog.askdirectory(parent=window, title="Choose your Crusader Definitive Edition installation")
        return filedialog.askopenfilename(parent=window, title="Import a Crusader mod",
                                          filetypes=[("Mod packages", "*.dll *.zip"), ("All files", "*.*")])
    finally:
        window.destroy()


def pick(kind):
    python = Path(sys.executable).with_name("python.exe")
    proc = subprocess.run([str(python), "-B", str(Path(__file__).resolve()), "--pick", kind],
                          capture_output=True, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
    return json.loads(proc.stdout)


class LibraryWindow:
    def __init__(self, install):
        self.install = install
        self.lock = threading.Lock()

    def state(self):
        mods, issues = library()
        try:
            check_game(self.install.game)
            valid = True
        except ValueError:
            valid = False
        entries = []
        for mod in mods:
            try:
                status = self.install.status(mod) if valid else "Select game"
            except (OSError, ValueError) as exc:
                status = "Conflict"
                issues.append(str(exc))
            entries.append(dict(key=mod.key, title=mod.title, kind=mod.kind, description=mod.description,
                                use=mod.use, status=status, action=mod_action(mod, status)))
        return dict(presets=PRESETS, game=str(self.install.game), valid=valid, mods=entries, issues=issues,
                    canRestore=valid and session_file(self.install).is_file())

    def action(self, body):
        name = body.get("action")
        if name == "folder":
            path = body.get("path") or pick("folder")
            if not path:
                return {}
            game = Path(path).resolve()
            check_game(game)
            self.install = Installation(game, self.install.profile)
            return {"message": "Game folder updated."}
        if name == "import":
            path = pick("import")
            if not path:
                return {}
            return {"key": import_mod(path), "message": "Mod imported into your library."}
        if name == "launch":
            check_game(self.install.game)
            self.install.launch()
            return {"message": "Crusader launched. Open Multiplayer to host or join a Steam lobby."}
        if name == "restore":
            restore(self.install)
            return {"message": "Your original mods are restored."}
        mods, _ = library()
        mod = next((item for item in mods if item.key == body.get("key")), None)
        if mod is None:
            raise ValueError("This mod is no longer in the library. Refresh the library.")
        check_game(self.install.game)
        try:
            status = self.install.status(mod)
        except (OSError, ValueError):
            status = "Conflict"
        if name != mod_action(mod, status):
            raise ValueError("This mod's status has changed. Refresh the library and try again.")
        if name == "locations":
            paths = [str(p) for unit in mod.units for p in self.install.paths(mod, unit) if p.exists()]
            return {"locations": paths}
        if name == "generate":
            seed = body.get("seed", "")
            if not isinstance(seed, str) or (seed and (not seed.isascii() or not seed.isdigit() or len(seed) > 10)):
                raise ValueError("Enter a seed from 0 to 2147483647 or leave it blank.")
            target, report = generate(self.install.game, self.install.profile / "Maps", body.get("preset"),
                                      int(seed) if seed else secrets.randbelow(2**31))
            return {"map": str(target), "report": report}
        if name == "run":
            replay = ROOT / "Latest skirmish.html"
            python = Path(sys.executable).with_name("python.exe")
            subprocess.run([str(python), str(ROOT / "Mods/PlayerSkirmish/play.py"), "--game", str(self.install.game),
                            "--replay", str(replay), "--open-replay"], check=True,
                           creationflags=subprocess.CREATE_NO_WINDOW)
            return {"message": "Skirmish complete. Your battle replay is open."}
        self.install.change(mod, name == "enable")
        return {"message": mod.title + (" enabled." if name == "enable" else " disabled.")}


class LocalServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, window):
        super().__init__(("127.0.0.1", 0), Handler)
        self.window = window
        self.host_port = "127.0.0.1:" + str(self.server_port)
        self.origin = "http://" + self.host_port
        self.prefix = "/" + secrets.token_urlsafe(24) + "/"
        self.url = self.origin + self.prefix
        self.lock = threading.Lock()
        self.connections = 0
        self.last_seen = time.monotonic()

    @contextmanager
    def connected(self):
        with self.lock:
            self.connections += 1
        try:
            yield
        finally:
            with self.lock:
                self.connections -= 1
                self.last_seen = time.monotonic()

    def serve_window(self):
        self.timeout = 1
        while True:
            self.handle_request()
            with self.lock:
                if self.connections == 0 and time.monotonic() - self.last_seen > 60:
                    return


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def relative_path(self):
        path = urlsplit(self.path).path
        if self.headers.get("Host") == self.server.host_port and path.startswith(self.server.prefix):
            return path[len(self.server.prefix):]
        return None

    def reply(self, status, mime, data):
        self.send_response(status)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy", "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'")
        self.end_headers()
        self.wfile.write(data)

    def json(self, payload, status=200):
        self.reply(status, "application/json; charset=utf-8", json.dumps(payload).encode())

    def do_GET(self):
        route = self.relative_path()
        if route is None:
            return self.json({"error": "Unknown window."}, 404)
        with self.server.connected():
            if route == "api/live":
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                try:
                    while True:
                        self.wfile.write(b": connected\n\n")
                        self.wfile.flush()
                        time.sleep(4)
                except OSError:
                    pass
                return
            if route == "api/state":
                try:
                    with self.server.window.lock:
                        return self.json(self.server.window.state())
                except Exception as exc:
                    return self.json({"error": str(exc)}, 500)
            path = WEB / (route or "index.html")
            if WEB not in path.resolve().parents or not path.is_file() or "\\" in route:
                return self.json({"error": "File not found."}, 404)
            mime = "font/ttf" if path.suffix == ".ttf" else mimetypes.guess_type(path.name)[0]
            self.reply(200, mime or "application/octet-stream", path.read_bytes())

    def do_POST(self):
        if self.relative_path() != "api/action" or self.headers.get("Origin") != self.server.origin:
            return self.json({"error": "Unknown window."}, 403)
        if self.headers.get_content_type() != "application/json":
            return self.json({"error": "Expected JSON."}, 415)
        with self.server.connected():
            try:
                size = int(self.headers.get("Content-Length", "0"))
                if not 0 < size <= 32768:
                    raise ValueError("Invalid request size.")
                body = json.loads(self.rfile.read(size))
                if not isinstance(body, dict):
                    raise ValueError("Expected an action.")
            except (ValueError, UnicodeError) as exc:
                return self.json({"error": str(exc)}, 400)
            window = self.server.window
            if not window.lock.acquire(blocking=False):
                return self.json({"error": "An operation is already running."}, HTTPStatus.CONFLICT)
            try:
                result = window.action(body)
                self.json(result)
            except Exception as exc:
                self.json({"error": str(exc)}, 400)
            finally:
                window.lock.release()


def open_window(url):
    candidates = [("ProgramFiles(x86)", "Microsoft/Edge/Application/msedge.exe"),
                  ("ProgramFiles", "Microsoft/Edge/Application/msedge.exe"),
                  ("ProgramFiles", "Google/Chrome/Application/chrome.exe"),
                  ("LOCALAPPDATA", "Google/Chrome/Application/chrome.exe")]
    for variable, relative in candidates:
        base = os.environ.get(variable)
        if base and (Path(base) / relative).is_file():
            try:
                subprocess.Popen([str(Path(base) / relative), "--app=" + url, "--window-size=1320,880"])
                return
            except OSError:
                continue
    if not webbrowser.open(url):
        raise OSError("Windows could not open a browser. Set a default browser, then reopen the loader.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, help="Crusader Definitive Edition installation folder")
    parser.add_argument("--no-browser", action="store_true", help="Print the local URL without opening a window")
    parser.add_argument("--pick", choices=["folder", "import"], help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.pick:
        print(json.dumps(native_picker(args.pick)))
        return
    with LocalServer(LibraryWindow(Installation(args.game or find_game()))) as server:
        if args.no_browser:
            print(server.url, flush=True)
        else:
            open_window(server.url)
        server.serve_window()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        if sys.stderr is not None:
            raise
        import ctypes
        ctypes.windll.user32.MessageBoxW(None, str(error), "Crusader Mod Loader", 16)
