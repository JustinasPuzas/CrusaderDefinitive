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
from urllib.parse import parse_qs, quote, unquote, urlsplit
import webbrowser
import zipfile

from manager import Installation, check_game, detect_loader_game, import_mod
from lobby_sync import (
    ZipDirectoryTooLargeError,
    inspect_pending_sessions,
    open_bounded_zip,
    remember_pending_session,
    restore,
    session_blocking_issues,
    trusted_hosts,
)
from packages import FRONTIER_LORDS, ROOT, folder_page, library, safe_parts
from replays import (
    ReplayFormatError,
    ReplayLibrary,
    ReplayNotFoundError,
    ReplayPathError,
    ReplayTooLargeError,
    open_replays_folder,
)
from skirmish import SkirmishBusyError, SkirmishError, SkirmishManager
from Shared.loader_session import (
    PICKER_TITLES,
    SESSION_HINT_VERSION,
    build_session_hint_payload,
    default_sessions_dir,
    parse_loopback_app_url,
    process_creation_time,
    remove_session_receipt,
    url_sha256,
    write_session_receipt,
)
from Mods.LargeMaps.generate import PRESETS, LANDSCAPES, generate
from Mods.LargeMaps.landscapes import STEAM_SCENARIOS, WIDE_LANDSCAPES

LOADER_POLICY = ("default-src 'self'; object-src 'none'; base-uri 'none'; "
                 "frame-ancestors 'none'; form-action 'none'")
REPLAY_THEATER_POLICY = ("default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; "
                         "img-src data: blob:; font-src data:; connect-src 'none'; object-src 'none'; "
                         "base-uri 'none'; form-action 'none'; frame-ancestors 'none'")
MAX_MODPAGE_ASSET_BYTES = 32 * 1024 * 1024
MAX_MODPAGE_ZIP_CD_BYTES = 2 * 1024 * 1024
MAX_MODPAGE_ZIP_ENTRIES = 16384
MODPAGE_CHUNK_BYTES = 64 * 1024
# Only STORED and DEFLATED enforce per-chunk output limits in CPython's ZipExtFile._read1;
# BZIP2 and LZMA decompress full blocks without an output cap before clipping.
SUPPORTED_MODPAGE_COMPRESSIONS = frozenset({zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED})
WEB = Path(__file__).resolve().parent / "web"


class _AssetTooLargeError(ValueError):
    pass


class _UnsupportedAssetEncodingError(ValueError):
    pass


def _read_bounded(stream, limit):
    chunks = []
    total = 0
    while True:
        chunk = stream.read(min(MODPAGE_CHUNK_BYTES, limit - total + 1))
        if not chunk:
            break
        total += len(chunk)
        if total > limit:
            raise _AssetTooLargeError("Page asset is too large.")
        chunks.append(chunk)
    return b"".join(chunks)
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
            return filedialog.askdirectory(parent=window, title=PICKER_TITLES["folder"])
        return filedialog.askopenfilename(parent=window, title=PICKER_TITLES["import"],
                                          filetypes=[("Mod packages", "*.dll *.zip"), ("All files", "*.*")])
    finally:
        window.destroy()


def pick(kind, *, on_spawn=None):
    python = Path(sys.executable).with_name("python.exe")
    proc = subprocess.Popen(
        [str(python), "-B", str(Path(__file__).resolve()), "--pick", kind],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )
    unregister = None
    if on_spawn is not None:
        unregister = on_spawn(proc.pid, process_creation_time(proc.pid), kind, PICKER_TITLES.get(kind, ""))
    try:
        stdout, stderr = proc.communicate()
        if proc.returncode != 0:
            raise subprocess.CalledProcessError(proc.returncode, proc.args, output=stdout, stderr=stderr)
        return json.loads(stdout)
    finally:
        if unregister is not None:
            unregister()


class LibraryWindow:
    def __init__(self, install, selection_issue=None, replay_library=None, skirmish_manager=None):
        self.install = install
        self.selection_issue = selection_issue
        self.lock = threading.Lock()
        self.pages = {}
        self.replays = replay_library if replay_library is not None else ReplayLibrary()
        self.skirmish = skirmish_manager if skirmish_manager is not None else SkirmishManager(self.replays)
        self._on_picker_spawn = None
        self._automation_session_getter = None
        remember_pending_session(self.install)

    def replays_state(self):
        return self.replays.scan()

    def compare_replays(self, id_a, id_b, *, seat_a=None, seat_b=None):
        return self.replays.compare_replays(id_a, id_b, seat_a=seat_a, seat_b=seat_b)

    def skirmish_state(self):
        return self.skirmish.status()

    def shutdown(self):
        self.skirmish.shutdown()

    def state(self):
        mods, issues = library()
        if self.selection_issue:
            valid = False
            issues.append(self.selection_issue)
        else:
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
        remember_pending_session(self.install)
        pending_state = inspect_pending_sessions(self.install)
        for msg in session_blocking_issues(pending_state, unavailable_action="changing mods"):
            if msg not in issues:
                issues.append(msg)
        if (not pending_state.unresolved and not pending_state.ambiguous_order
                and pending_state.available and self.install.game not in pending_state.available):
            pending_notice = (
                "Restore your own mods before changing mods; a synced lobby session is pending in "
                + ", ".join(str(p) for p in pending_state.available) + "."
            )
            if pending_notice not in issues:
                issues.append(pending_notice)
        automation = self._automation_session_getter() if self._automation_session_getter is not None else None
        if isinstance(automation, dict):
            if automation.get("automation_supported") is False:
                reason = automation.get("reason")
                if reason and reason not in issues:
                    issues.append(reason)
            if automation.get("hint_published") is False and automation.get("hint_error"):
                hint_notice = (
                    f"Automation session discovery hint could not be published ({automation['hint_error']}); "
                    "GUI MCP may not discover this Mod Loader session or its pickers."
                )
                if hint_notice not in issues:
                    issues.append(hint_notice)
        payload = dict(presets=PRESETS, landscapes=LANDSCAPES, game=str(self.install.game), valid=valid, mods=entries, issues=issues,
                       wideLandscapes={key:WIDE_LANDSCAPES[key] for key in ("classic", *STEAM_SCENARIOS)},
                       canRestore=bool(pending_state.available or pending_state.unavailable or pending_state.unresolved),
                       hasTrustedHosts=valid and bool(trusted_hosts(self.install)))
        if isinstance(automation, dict):
            payload["automation"] = {
                "supported": bool(automation.get("automation_supported", False)),
                "launch_mode": automation.get("launch_mode"),
                "fallback": automation.get("fallback"),
                "reason": automation.get("reason"),
                "hint_published": bool(automation.get("hint_published", False)),
                "hint_error": automation.get("hint_error"),
            }
        return payload

    def action(self, body):
        name = body.get("action")
        if name == "folder":
            path = body.get("path") or (
                pick("folder", on_spawn=self._on_picker_spawn) if self._on_picker_spawn is not None else pick("folder")
            )
            if not path:
                return {}
            remember_pending_session(self.install)
            game = Path(path).resolve()
            check_game(game)
            self.install = Installation(game, self.install.profile)
            self.selection_issue = None
            remember_pending_session(self.install)
            return {"message": "Game folder updated."}
        if name == "import":
            path = (
                pick("import", on_spawn=self._on_picker_spawn) if self._on_picker_spawn is not None else pick("import")
            )
            if not path:
                return {}
            return {"key": import_mod(path), "message": "Mod imported into your library."}
        if name == "restore":
            restore(self.install)
            if self.selection_issue:
                game, issue = detect_loader_game(profile=self.install.profile)
                if game:
                    self.install = Installation(game, self.install.profile)
                self.selection_issue = issue
            return {"message": "Your original mods are restored."}
        if name == "open-replays-folder":
            folder = open_replays_folder(self.replays.live_dir)
            return {"folder": str(folder), "message": "Opened replays folder."}
        if name == "skirmish-cancel":
            status = self.skirmish.cancel()
            msg = "Cancelling local skirmish…" if status["status"] == "cancelling" else "No local skirmish is running."
            return {"skirmish": status, "message": msg}
        if self.selection_issue:
            raise ValueError(self.selection_issue)
        if name == "skirmish-start":
            status = self.skirmish.start(self.install.game, body)
            return {"skirmish": status, "message": "Local headless skirmish started."}
        if name == "launch":
            check_game(self.install.game)
            self.install.launch()
            return {"message": "Crusader launched. Open Multiplayer to host or join a Steam lobby."}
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
        self.app_url_sha256 = url_sha256(self.url)
        # Separate read-only attestation capability (never shares or discloses self.prefix).
        self.attestation_token = secrets.token_urlsafe(24)
        self.attestation_path = "/attestation/" + self.attestation_token
        self.attestation_url = self.origin + self.attestation_path
        self.lock = threading.Lock()
        self.connections = 0
        self.last_seen = time.monotonic()
        self.loader_pid = os.getpid()
        self.loader_creation_time = process_creation_time(self.loader_pid)
        self.automation_session = None
        self.active_pickers = {}
        self.window._on_picker_spawn = self.register_picker
        self.window._automation_session_getter = self.get_automation_session

    def set_automation_session(self, session):
        with self.lock:
            self.automation_session = dict(session) if isinstance(session, dict) else None

    def get_automation_session(self):
        with self.lock:
            return dict(self.automation_session) if isinstance(self.automation_session, dict) else None

    def register_picker(self, pid, creation_time, kind, title):
        key = (int(pid), int(creation_time))
        entry = {
            "pid": int(pid),
            "creation_time": int(creation_time),
            "kind": str(kind),
            "title": str(title),
        }
        with self.lock:
            self.active_pickers[key] = entry

        def _unregister():
            with self.lock:
                self.active_pickers.pop(key, None)

        return _unregister

    def automation_session_payload(self):
        with self.lock:
            session = dict(self.automation_session) if isinstance(self.automation_session, dict) else None
            pickers = [dict(item) for item in self.active_pickers.values()]
        browser = None
        if session and session.get("automation_supported") and session.get("browser_pid"):
            browser = {
                "pid": int(session["browser_pid"]),
                "creation_time": int(session.get("browser_creation_time") or 0),
                "exe": str(session.get("browser_exe") or ""),
                "user_data_dir": str(session.get("user_data_dir") or ""),
            }
        return {
            "version": SESSION_HINT_VERSION,
            "loader_pid": self.loader_pid,
            "loader_creation_time": self.loader_creation_time,
            "loader_script": str(Path(__file__).resolve()),
            "port": int(self.server_port),
            "app_url_sha256": self.app_url_sha256,
            "launch_mode": session.get("launch_mode") if session else "no_browser",
            "automation_supported": bool(session.get("automation_supported", True)) if session else True,
            "fallback": session.get("fallback") if session else None,
            "reason": session.get("reason") if session else None,
            "hint_published": bool(session.get("hint_published", False)) if session else False,
            "hint_error": session.get("hint_error") if session else None,
            "browser": browser,
            "active_pickers": pickers,
        }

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

    def serve_window(self, *, idle_timeout_s=60):
        self.timeout = min(1.0, max(0.05, float(idle_timeout_s) / 4.0))
        while True:
            self.handle_request()
            with self.lock:
                if self.connections == 0 and time.monotonic() - self.last_seen > idle_timeout_s:
                    return

    def server_close(self):
        try:
            self.window.shutdown()
        finally:
            super().server_close()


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
                with open_bounded_zip(
                    source,
                    max_cd_bytes=MAX_MODPAGE_ZIP_CD_BYTES,
                    max_entries=MAX_MODPAGE_ZIP_ENTRIES,
                ) as archive:
                    info = archive.getinfo("modpage/" + asset)
                    if info.compress_type not in SUPPORTED_MODPAGE_COMPRESSIONS:
                        raise _UnsupportedAssetEncodingError("Unsupported mod page compression method.")
                    if info.file_size > MAX_MODPAGE_ASSET_BYTES or (
                        info.compress_type == zipfile.ZIP_STORED and info.compress_size > MAX_MODPAGE_ASSET_BYTES
                    ):
                        raise _AssetTooLargeError("Page asset is too large.")
                    with archive.open(info) as stream:
                        data = _read_bounded(stream, MAX_MODPAGE_ASSET_BYTES)
            else:
                path = source.joinpath(*parts)
                if path.resolve() != path.absolute() or not path.is_file():
                    raise FileNotFoundError(asset)
                if path.stat().st_size > MAX_MODPAGE_ASSET_BYTES:
                    raise _AssetTooLargeError("Page asset is too large.")
                with path.open("rb") as stream:
                    data = _read_bounded(stream, MAX_MODPAGE_ASSET_BYTES)
        except (_AssetTooLargeError, ZipDirectoryTooLargeError):
            return self.json({"error": "Mod page asset is too large."}, HTTPStatus.REQUEST_ENTITY_TOO_LARGE)
        except _UnsupportedAssetEncodingError:
            return self.json({"error": "Unsupported mod page compression method."}, HTTPStatus.UNSUPPORTED_MEDIA_TYPE)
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

    def replay_view(self, route):
        encoded = route[len("replays/"):]
        if not encoded or "/" in encoded or "\\" in encoded:
            return self.json({"error": "Replay not found."}, 404)
        try:
            replay_id = unquote(encoded, errors="strict")
            if "/" in replay_id or "\\" in replay_id:
                raise ReplayPathError("Invalid replay identifier.")
            html_bytes = self.server.window.replays.render_replay(replay_id)
        except ReplayTooLargeError as exc:
            return self.json({"error": str(exc)}, HTTPStatus.REQUEST_ENTITY_TOO_LARGE)
        except (ReplayNotFoundError, ReplayPathError, UnicodeError):
            return self.json({"error": "Replay not found."}, 404)
        except ReplayFormatError as exc:
            return self.json({"error": str(exc)}, HTTPStatus.UNPROCESSABLE_ENTITY)
        self.reply(200, "text/html; charset=utf-8", html_bytes, policy=REPLAY_THEATER_POLICY)

    def replay_compare(self):
        params = parse_qs(urlsplit(self.path).query, keep_blank_values=True)

        def _single_param(key, required=False):
            values = params.get(key)
            if not values:
                if required:
                    raise ValueError(f"Missing required query parameter: {key}.")
                return None
            if len(values) != 1:
                raise ValueError(f"Duplicate query parameter: {key}.")
            value = values[0].strip()
            if required and not value:
                raise ValueError(f"Missing required query parameter: {key}.")
            return value or None

        def _optional_seat(key):
            raw = _single_param(key, required=False)
            if raw is None:
                return None
            if not raw.isascii() or not raw.isdigit() or len(raw) > 4:
                raise ValueError(f"Invalid {key} seat number.")
            seat = int(raw)
            if not 1 <= seat <= 1024:
                raise ValueError(f"Invalid {key} seat number.")
            return seat

        try:
            id_a = _single_param("a", required=True)
            id_b = _single_param("b", required=True)
            seat_a = _optional_seat("seatA")
            seat_b = _optional_seat("seatB")
            payload = self.server.window.compare_replays(id_a, id_b, seat_a=seat_a, seat_b=seat_b)
        except ReplayTooLargeError as exc:
            return self.json({"error": str(exc)}, HTTPStatus.REQUEST_ENTITY_TOO_LARGE)
        except (ReplayNotFoundError, ReplayPathError) as exc:
            return self.json({"error": str(exc)}, 404)
        except ReplayFormatError as exc:
            return self.json({"error": str(exc)}, HTTPStatus.UNPROCESSABLE_ENTITY)
        except ValueError as exc:
            return self.json({"error": str(exc)}, 400)
        return self.json(payload)

    def do_GET(self):
        # Strictly read-only attestation uses its own token and MUST NOT refresh browser idle state.
        raw_path = urlsplit(self.path).path
        if (
            self.headers.get("Host") == self.server.host_port
            and raw_path == self.server.attestation_path
        ):
            return self.json(self.server.automation_session_payload())
        route = self.relative_path()
        if route is None:
            return self.json({"error": "Unknown window."}, 404)
        with self.server.connected():
            if route.startswith("pages/"):
                return self.mod_page(route)
            if route.startswith("replays/"):
                return self.replay_view(route)
            if route == "api/replays":
                try:
                    return self.json(self.server.window.replays_state())
                except Exception as exc:
                    return self.json({"error": str(exc)}, 500)
            if route == "api/replays/compare":
                return self.replay_compare()
            if route == "api/skirmish":
                try:
                    return self.json(self.server.window.skirmish_state())
                except Exception as exc:
                    return self.json({"error": str(exc)}, 500)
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
            if body.get("action") == "skirmish-cancel":
                try:
                    status = window.skirmish.cancel()
                    msg = "Cancelling local skirmish…" if status["status"] == "cancelling" else "No local skirmish is running."
                    return self.json({"skirmish": status, "message": msg})
                except Exception as exc:
                    return self.json({"error": str(exc)}, 400)
            if not window.lock.acquire(blocking=False):
                return self.json({"error": "An operation is already running."}, HTTPStatus.CONFLICT)
            try:
                result = window.action(body)
                self.json(result)
            except SkirmishBusyError as exc:
                self.json({"error": str(exc)}, HTTPStatus.CONFLICT)
            except Exception as exc:
                self.json({"error": str(exc)}, 400)
            finally:
                window.lock.release()


def _publish_session_hint(
    session,
    *,
    port,
    attestation_url,
    sessions_dir=None,
):
    """Write strictly read-only session discovery metadata (no action URL) without breaking loader startup."""
    if not attestation_url:
        session["hint_published"] = False
        session["hint_error"] = "No read-only attestation URL available for this session."
        return session
    try:
        hint = build_session_hint_payload(
            loader_pid=session["loader_pid"],
            loader_creation_time=session["loader_creation_time"],
            loader_exe=session["loader_exe"],
            loader_script=session["loader_script"],
            port=port,
            attestation_url=attestation_url,
            launch_mode=session.get("launch_mode") or "no_browser",
            automation_supported=bool(session.get("automation_supported", False)),
            fallback=session.get("fallback"),
            reason=session.get("reason"),
        )
        written = write_session_receipt(hint, sessions_dir=sessions_dir)
        session["hint_published"] = True
        session["hint_path"] = str(written)
        session["hint_error"] = None
    except (OSError, ValueError) as exc:
        session["hint_published"] = False
        session["hint_error"] = str(exc)
    return session


def _build_loader_session(
    *,
    launch_mode,
    automation_supported,
    loader_pid,
    loader_creation_time,
    loader_exe,
    port,
    url,
    fallback=None,
    reason=None,
    window_title=None,
    browser_pid=None,
    browser_creation_time=None,
    browser_exe=None,
    user_data_dir=None,
    attestation_url=None,
    sessions_dir=None,
):
    session = {
        "version": SESSION_HINT_VERSION,
        "launch_mode": launch_mode,
        "automation_supported": bool(automation_supported),
        "fallback": fallback,
        "reason": reason,
        "loader_pid": loader_pid,
        "loader_creation_time": loader_creation_time,
        "loader_exe": loader_exe,
        "loader_script": str(Path(__file__).resolve()),
        "port": port,
        "app_url_sha256": url_sha256(url),
        "hint_published": False,
        "hint_error": None,
    }
    if window_title is not None:
        session["window_title"] = window_title
    if browser_pid is not None:
        session["browser_pid"] = browser_pid
        session["browser_creation_time"] = browser_creation_time
        session["browser_exe"] = browser_exe
        session["user_data_dir"] = user_data_dir
    if attestation_url:
        _publish_session_hint(
            session,
            port=port,
            attestation_url=attestation_url,
            sessions_dir=sessions_dir,
        )
    return session


def open_window(
    url,
    *,
    profile_dir=None,
    sessions_dir=None,
    attestation_url=None,
    loader_pid=None,
    loader_creation_time=None,
):
    candidates = [("ProgramFiles(x86)", "Microsoft/Edge/Application/msedge.exe"),
                  ("ProgramFiles", "Microsoft/Edge/Application/msedge.exe"),
                  ("ProgramFiles", "Google/Chrome/Application/chrome.exe"),
                  ("LOCALAPPDATA", "Google/Chrome/Application/chrome.exe")]
    loader_pid = int(loader_pid) if loader_pid is not None else os.getpid()
    loader_created = (
        int(loader_creation_time)
        if loader_creation_time is not None
        else process_creation_time(loader_pid)
    )
    loader_exe = str(Path(sys.executable).resolve())
    parsed_url = parse_loopback_app_url(url)
    port = parsed_url[0] if parsed_url is not None else 0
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
            except OSError:
                if profile_dir is None:
                    shutil.rmtree(user_data_dir, ignore_errors=True)
                continue

            # Browser launch succeeded: never fall through to launch a duplicate browser if hint I/O fails.
            return _build_loader_session(
                launch_mode="isolated_browser",
                automation_supported=True,
                loader_pid=loader_pid,
                loader_creation_time=loader_created,
                loader_exe=loader_exe,
                port=port,
                url=url,
                window_title="Crusader Mod Loader",
                browser_pid=proc.pid,
                browser_creation_time=process_creation_time(proc.pid),
                browser_exe=str(exe.resolve()),
                user_data_dir=str(user_data_dir.resolve()),
                attestation_url=attestation_url,
                sessions_dir=sessions_dir,
            )

    if not webbrowser.open(url):
        raise OSError("Windows could not open a browser. Set a default browser, then reopen the loader.")
    return _build_loader_session(
        launch_mode="default_browser",
        automation_supported=False,
        fallback="default_browser",
        reason="No supported isolated Chromium app browser (Edge/Chrome) was found; default browser tabs are excluded from GUI MCP automation.",
        loader_pid=loader_pid,
        loader_creation_time=loader_created,
        loader_exe=loader_exe,
        port=port,
        url=url,
        window_title="Crusader Mod Loader",
        attestation_url=attestation_url,
        sessions_dir=sessions_dir,
    )


@contextmanager
def window_session(url, *, open_browser=True, sessions_dir=None, server=None):
    target_sessions_dir = sessions_dir or default_sessions_dir()
    profile_dir = None
    loader_pid = server.loader_pid if server is not None else os.getpid()
    loader_created = server.loader_creation_time if server is not None else process_creation_time(loader_pid)
    loader_exe = str(Path(sys.executable).resolve())
    parsed_url = parse_loopback_app_url(url)
    port = server.server_port if server is not None else (parsed_url[0] if parsed_url is not None else 0)
    attestation_url = server.attestation_url if server is not None else None
    session = None
    try:
        if open_browser:
            profile_dir = Path(tempfile.mkdtemp(prefix="crusader-loader-app-"))
            session = open_window(
                url,
                profile_dir=profile_dir,
                sessions_dir=target_sessions_dir,
                attestation_url=attestation_url,
                loader_pid=loader_pid,
                loader_creation_time=loader_created,
            )
        else:
            # Publish a lifecycle-bound read-only discovery hint in --no-browser mode so
            # registered native pickers remain discoverable independently of browser launch.
            session = _build_loader_session(
                launch_mode="no_browser",
                automation_supported=True,
                loader_pid=loader_pid,
                loader_creation_time=loader_created,
                loader_exe=loader_exe,
                port=port,
                url=url,
                attestation_url=attestation_url,
                sessions_dir=target_sessions_dir,
            )
        if server is not None:
            server.set_automation_session(session)
        if isinstance(session, dict) and sys.stderr is not None:
            if session.get("automation_supported") is False and session.get("reason"):
                print(
                    f"Crusader Mod Loader notice: {session.get('reason')}",
                    file=sys.stderr,
                    flush=True,
                )
            if attestation_url and session.get("hint_published") is False and session.get("hint_error"):
                print(
                    f"Crusader Mod Loader notice: Failed to publish automation discovery hint ({session.get('hint_error')}).",
                    file=sys.stderr,
                    flush=True,
                )
        yield session
    finally:
        if server is not None:
            server.set_automation_session(None)
        remove_session_receipt(loader_pid, loader_created, sessions_dir=target_sessions_dir)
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
    game, issue = (args.game, None) if args.game else detect_loader_game()
    with LocalServer(LibraryWindow(Installation(game), selection_issue=issue)) as server:
        if args.no_browser:
            print(server.url, flush=True)
        with window_session(server.url, open_browser=not args.no_browser, server=server):
            server.serve_window()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        if sys.stderr is not None:
            raise
        import ctypes
        ctypes.windll.user32.MessageBoxW(None, str(error), "Crusader Mod Loader", 16)
