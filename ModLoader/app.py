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
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from urllib.parse import quote, unquote, urlsplit
import webbrowser
import zipfile

from manager import Installation, check_game, find_game, import_mod
from lobby_sync import restore, session_file, trusted_hosts
from packages import FRONTIER_LORDS, ROOT, folder_page, library, safe_parts
from Mods.LargeMaps.generate import PRESETS, LANDSCAPES, generate
from Mods.LargeMaps.landscapes import STEAM_SCENARIOS, WIDE_LANDSCAPES

LOADER_POLICY = ("default-src 'self'; object-src 'none'; base-uri 'none'; "
                 "frame-ancestors 'none'; form-action 'none'")
WEB = Path(__file__).resolve().parent / "web"
ACTIONS = {
    "Enabled": "disable", "Disabled": "enable", "Available": "enable", "Ready": "run",
    "Mixed": "enable", "Update available": "enable", "Incomplete": "locations",
    "Conflict": "locations", "Select game": "folder",
}


def mod_action(mod, status):
    if mod.key == "map-generator" and status == "Ready":
        return "generate"
    if mod.key == "six-keeps" and status == "Ready":
        return "play-wide"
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
        self.pages = {}

    def state(self):
        mods, issues = library()
        try:
            check_game(self.install.game)
            valid = True
        except ValueError:
            valid = False
        entries = []
        pages = {}
        for mod in mods:
            try:
                status = self.install.status(mod) if valid else "Select game"
            except (OSError, ValueError) as exc:
                status = "Conflict"
                issues.append(str(exc))
            if mod.page:
                pages[mod.key] = mod.page
            page_url = "pages/" + quote(mod.key, safe="") + "/index.html" if mod.page else None
            roster = []
            for unit, folder in zip(mod.units, mod.roster):
                page = folder_page(folder / "modpage")
                if page:
                    pages[unit.owner] = page
                roster.append(dict(name=unit.name, description=FRONTIER_LORDS[unit.name],
                                   page="pages/" + unit.owner + "/index.html" if page else None))
            entries.append(dict(page=page_url, roster=roster, key=mod.key, title=mod.title, kind=mod.kind, description=mod.description,
                                use=mod.use, status=status, action=mod_action(mod, status)))
        self.pages = pages
        return dict(presets=PRESETS, landscapes=LANDSCAPES, game=str(self.install.game), valid=valid, mods=entries, issues=issues,
                    wideLandscapes={key:WIDE_LANDSCAPES[key] for key in ("classic", *STEAM_SCENARIOS)},
                    canRestore=valid and session_file(self.install).is_file(),
                    hasTrustedHosts=valid and bool(trusted_hosts(self.install)))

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
        if name == "forget-hosts":
            for path in trusted_hosts(self.install):
                path.unlink(missing_ok=True)
            return {"message": "Forgot trusted hosts. Future mod changes will ask first."}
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
                                      int(seed) if seed else secrets.randbelow(2**31), landscape=body.get("landscape","classic"))
            return {"map": str(target), "report": report}
        if name == "run":
            replay = ROOT / "Latest skirmish.html"
            python = Path(sys.executable).with_name("python.exe")
            subprocess.run([str(python), str(ROOT / "Mods/PlayerSkirmish/play.py"), "--game", str(self.install.game),
                            "--replay", str(replay), "--open-replay"], check=True,
                           creationflags=subprocess.CREATE_NO_WINDOW)
            return {"message": "Skirmish complete. Your battle replay is open."}
        if name == "play-wide":
            python = Path(sys.executable).with_name("python.exe")
            mode = body.get("mode", "solo")
            if mode == "steam-host":
                from steam_scenarios import Release
                with Release() as release:
                    release.enable_host(self.install)
                self.install.launch()
                return {"message": "Crusader launched. Host a Steam Co-op lobby and select a 1600 user map."}
            if mode not in ("solo", "host", "join"):
                raise ValueError("Unknown Six Keeps play mode.")
            extra = [] if mode == "solo" else ["--" + mode]
            landscape = body.get("landscape", "classic")
            if landscape != "classic" and landscape not in STEAM_SCENARIOS:
                raise ValueError("Choose a listed landscape.")
            if landscape != "classic" and mode != "join":
                extra.extend(["--landscape", landscape, "--seed", str(STEAM_SCENARIOS[landscape])])
            subprocess.Popen([str(python), "-B", str(ROOT / "Mods/LargeMaps/play_wide.py"),
                              "--game", str(self.install.game), *extra], cwd=ROOT,
                             creationflags=subprocess.CREATE_NO_WINDOW if mode == "solo" else subprocess.CREATE_NEW_CONSOLE)
            return {"message": "Starting Six Keeps Crossing."}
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

    def reply(self, status, mime, data, policy=LOADER_POLICY, page_asset=False):
        self.send_response(status)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy", policy)
        if page_asset:
            # Sandboxed scripts have opaque origins. Allow fonts, modules and local asset fetches.
            self.send_header("Access-Control-Allow-Origin", "*")
        self.end_headers()
        self.wfile.write(data)

    def json(self, payload, status=200):
        self.reply(status, "application/json; charset=utf-8", json.dumps(payload).encode())

    def mod_page(self, route):
        key, slash, encoded = route[len("pages/"):].partition("/")
        source = self.server.window.pages.get(key)
        if not slash or source is None:
            return self.json({"error": "Unknown mod page."}, 404)
        try:
            asset = unquote(encoded, errors="strict")
            parts = safe_parts(asset)
            if source.suffix.lower() == ".zip" and source.is_file():
                with zipfile.ZipFile(source) as archive:
                    info = archive.getinfo("modpage/" + asset)
                    if info.file_size > 256 * 1024 * 1024:
                        raise ValueError("Page asset is too large.")
                    data = archive.read(info)
            else:
                path = source.joinpath(*parts)
                if path.resolve() != path.absolute() or not path.is_file():
                    raise FileNotFoundError(asset)
                data = path.read_bytes()
        except (OSError, KeyError, ValueError, RuntimeError, zipfile.BadZipFile):
            return self.json({"error": "Mod page asset not found."}, 404)
        origin = self.server.origin
        assets = self.server.url + "pages/" + key + "/"
        policy = (f"sandbox allow-scripts; default-src 'none'; script-src 'unsafe-inline' {assets}; "
                  f"style-src 'unsafe-inline' {assets}; img-src data: blob: {assets}; font-src data: {assets}; "
                  f"media-src blob: {assets}; connect-src {assets}; frame-ancestors {origin}; "
                  "base-uri 'none'; form-action 'none'")
        mime = mimetypes.guess_type(asset)[0] or "application/octet-stream"
        self.reply(200, mime, data, policy, page_asset=True)

    def do_GET(self):
        route = self.relative_path()
        if route is None:
            return self.json({"error": "Unknown window."}, 404)
        with self.server.connected():
            if route.startswith("pages/"):
                return self.mod_page(route)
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


def _process_creation_time(pid):
    if os.name != "nt" or not pid or pid <= 0:
        return 0
    import ctypes
    from ctypes import wintypes

    class _FILETIME(ctypes.Structure):
        _fields_ = [("dwLowDateTime", wintypes.DWORD), ("dwHighDateTime", wintypes.DWORD)]

    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    k.OpenProcess.restype = wintypes.HANDLE
    k.GetProcessTimes.argtypes = [
        wintypes.HANDLE,
        ctypes.POINTER(_FILETIME),
        ctypes.POINTER(_FILETIME),
        ctypes.POINTER(_FILETIME),
        ctypes.POINTER(_FILETIME),
    ]
    k.GetProcessTimes.restype = wintypes.BOOL
    k.CloseHandle.argtypes = [wintypes.HANDLE]
    k.CloseHandle.restype = wintypes.BOOL

    handle = k.OpenProcess(0x1000, False, int(pid))
    if not handle:
        return 0
    try:
        created, exited, kernel, user = _FILETIME(), _FILETIME(), _FILETIME(), _FILETIME()
        if not k.GetProcessTimes(handle, ctypes.byref(created), ctypes.byref(exited), ctypes.byref(kernel), ctypes.byref(user)):
            return 0
        return (int(created.dwHighDateTime) << 32) | int(created.dwLowDateTime)
    finally:
        k.CloseHandle(handle)


def launch_receipt_path():
    override = os.environ.get("CRUSADER_MOD_LOADER_SESSION_FILE", "").strip()
    if override:
        return Path(override).resolve()
    base = Path(os.environ.get("LOCALAPPDATA") or tempfile.gettempdir())
    return (base / "CrusaderModLoader" / "active-window.json").resolve()


def _write_launch_receipt(receipt_path, payload):
    receipt_path.parent.mkdir(parents=True, exist_ok=True)
    tmp = receipt_path.with_name(f".{receipt_path.name}.{os.getpid()}.{secrets.token_hex(4)}.tmp")
    tmp.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    os.replace(tmp, receipt_path)


def _remove_launch_receipt(receipt_path, loader_pid, loader_creation_time):
    try:
        if not receipt_path.is_file():
            return
        data = json.loads(receipt_path.read_text(encoding="utf-8"))
        if data.get("loader_pid") == loader_pid and data.get("loader_creation_time") == loader_creation_time:
            receipt_path.unlink(missing_ok=True)
    except (OSError, ValueError):
        pass


def open_window(url, *, profile_dir=None, receipt_path=None):
    candidates = [("ProgramFiles(x86)", "Microsoft/Edge/Application/msedge.exe"),
                  ("ProgramFiles", "Microsoft/Edge/Application/msedge.exe"),
                  ("ProgramFiles", "Google/Chrome/Application/chrome.exe"),
                  ("LOCALAPPDATA", "Google/Chrome/Application/chrome.exe")]
    loader_pid = os.getpid()
    loader_created = _process_creation_time(loader_pid)
    loader_exe = str(Path(sys.executable).resolve())
    for variable, relative in candidates:
        base = os.environ.get(variable)
        exe = (Path(base) / relative) if base else None
        if exe and exe.is_file():
            user_data_dir = Path(profile_dir) if profile_dir else Path(tempfile.mkdtemp(prefix="crusader-loader-app-"))
            user_data_dir.mkdir(parents=True, exist_ok=True)
            try:
                proc = subprocess.Popen([
                    str(exe),
                    "--user-data-dir=" + str(user_data_dir),
                    "--no-first-run",
                    "--no-default-browser-check",
                    "--app=" + url,
                    "--window-size=1320,880",
                ])
                receipt = {
                    "version": 1,
                    "loader_pid": loader_pid,
                    "loader_creation_time": loader_created,
                    "loader_exe": loader_exe,
                    "browser_pid": proc.pid,
                    "browser_creation_time": _process_creation_time(proc.pid),
                    "browser_exe": str(exe.resolve()),
                    "user_data_dir": str(user_data_dir.resolve()),
                    "window_title": "Crusader Mod Loader",
                }
                _write_launch_receipt(receipt_path or launch_receipt_path(), receipt)
                return receipt
            except OSError:
                if profile_dir is None:
                    shutil.rmtree(user_data_dir, ignore_errors=True)
                continue
    if not webbrowser.open(url):
        raise OSError("Windows could not open a browser. Set a default browser, then reopen the loader.")
    return None


@contextmanager
def window_session(url, *, open_browser=True):
    receipt_file = launch_receipt_path()
    profile_dir = None
    loader_pid = os.getpid()
    loader_created = _process_creation_time(loader_pid)
    if open_browser:
        profile_dir = Path(tempfile.mkdtemp(prefix="crusader-loader-app-"))
        receipt = open_window(url, profile_dir=profile_dir, receipt_path=receipt_file)
    else:
        receipt = {
            "version": 1,
            "loader_pid": loader_pid,
            "loader_creation_time": loader_created,
            "loader_exe": str(Path(sys.executable).resolve()),
            "browser_pid": None,
            "browser_creation_time": None,
            "browser_exe": "",
            "user_data_dir": "",
            "window_title": "Crusader Mod Loader",
        }
        _write_launch_receipt(receipt_file, receipt)
    try:
        yield receipt
    finally:
        _remove_launch_receipt(receipt_file, loader_pid, loader_created)
        if profile_dir is not None:
            shutil.rmtree(profile_dir, ignore_errors=True)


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
        with window_session(server.url, open_browser=not args.no_browser):
            server.serve_window()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        if sys.stderr is not None:
            raise
        import ctypes
        ctypes.windll.user32.MessageBoxW(None, str(error), "Crusader Mod Loader", 16)
