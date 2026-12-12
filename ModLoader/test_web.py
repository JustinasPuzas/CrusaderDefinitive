"""Exercise the web controls against an isolated game and player profile."""
from contextlib import ExitStack
import http.client
import io
import json
import re
import shutil
from pathlib import Path
import tempfile
import threading
import unittest
import zipfile
from unittest.mock import patch

import app
from app import LibraryWindow, LocalServer, MAX_MODPAGE_ASSET_BYTES
from manager import captain, DATA, GAME_EXE, Installation, find_game, import_mod
from packages import library, lord_folder, package


class WebLibraryTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        game = self.root / "game"
        managed = game / DATA / "Managed"
        managed.mkdir(parents=True)
        (game / GAME_EXE).touch()
        (managed / "Assembly-CSharp.dll").touch()
        self.install = Installation(game, self.root / "profile")
        self.server = stack.enter_context(LocalServer(LibraryWindow(self.install)))
        thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        thread.start()
        stack.callback(thread.join)
        stack.callback(self.server.shutdown)

    def request(self, method, route, body=None, headers=None):
        connection = http.client.HTTPConnection(self.server.host_port, timeout=5)
        try:
            headers = headers or {}
            payload = json.dumps(body) if body is not None else None
            connection.request(method, route, body=payload, headers=headers)
            resp = connection.getresponse()
            data = resp.read()
            if "application/json" in resp.getheader("Content-Type", ""):
                data = json.loads(data)
            return resp.status, data
        finally:
            connection.close()

    def action(self, name, **kwargs):
        return self.request("POST", self.server.prefix + "api/action", dict(action=name, **kwargs),
                            {"Origin": self.server.origin, "Content-Type": "application/json"})

    def test_installation_actions_and_stale_view(self):
        base = self.server.prefix
        self.assertEqual(self.request("GET", base + "api/state")[1]["game"], str(self.install.game))
        native = self.install.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True)
        shutil.copyfile(find_game() / DATA / "Plugins/x86_64/CrusaderDE.dll", native)
        def build(data, files, stage):
            for name in ("CaptainDuel.dll", "CaptainPeer.exe", "adviser.py", "replay.html"):
                files["game", "BepInEx/plugins/CaptainDuel/" + name] = b"frontier"
        with patch("manager.require_closed"), patch("manager.captain.build", side_effect=build), \
                patch("manager.file_version", return_value=tuple(map(int, captain.PLUGIN_VERSION.split(".")))):
            self.assertEqual(self.action("enable", key="frontier-lords")[0], 200)
            entries = self.request("GET", base + "api/state")[1]["mods"]
            pack = next(m for m in entries if m["key"] == "frontier-lords")
            self.assertEqual(pack["status"], "Enabled")
            self.assertEqual(len(pack["roster"]), 4)
            for lord in pack["roster"]:
                self.assertEqual(self.request("GET", base + lord["page"])[0], 200)
            self.assertEqual(self.action("enable", key="frontier-lords")[0], 400)
            self.assertEqual(self.action("disable", key="frontier-lords")[0], 200)
        with patch.object(self.install, "launch") as launch:
            self.assertEqual(self.action("launch")[0], 200)
            launch.assert_called_once_with()

    def test_local_origin_and_static_routes(self):
        base = self.server.prefix
        self.assertEqual(self.request("GET", "/api/state")[0], 404)
        self.assertEqual(self.request("GET", base + "api/state", headers={"Host": "example.com"})[0], 404)
        self.assertEqual(self.request("GET", base + "../app.py")[0], 404)
        self.assertEqual(self.request("POST", base + "api/action", {"action":"launch"},
                                      {"Origin":"https://example.com", "Content-Type":"application/json"})[0], 403)
        for route in ("", "style.css", "library.js", "crest.svg", "assets/captain.jpg"):
            self.assertEqual(self.request("GET", base + route)[0], 200, route)

    def test_forget_steam_hosts_removes_only_local_trust_records(self):
        folder = self.install.game / ".crusader-mod-loader/lobby"
        folder.mkdir(parents=True)
        legacy = folder / "trusted-76561198000000001-76561198000000002.txt"
        legacy.touch()
        v2 = folder / "trusted-v2-76561198000000001-76561198000000003.txt"
        v2.write_text("version=2\n", encoding="utf-8")
        offer = folder / "offer.txt"
        offer.write_text("keep")
        self.assertTrue(self.request("GET", self.server.prefix + "api/state")[1]["hasTrustedHosts"])
        self.assertEqual(self.action("forget-hosts")[0], 200)
        self.assertFalse(legacy.exists())
        self.assertFalse(v2.exists())
        self.assertFalse(self.request("GET", self.server.prefix + "api/state")[1]["hasTrustedHosts"])
        self.assertEqual(offer.read_text(), "keep")

    def test_web_page_element_ids_are_unique(self):
        # A duplicate SVG symbol ID previously hid the search input from the first render.
        _, html = self.request("GET", self.server.prefix)
        ids = re.findall(rb' id="([^"]+)"', html)
        self.assertEqual(len(set(ids)), len(ids))

    def test_generator_uses_selected_layout_and_profile(self):
        target = self.install.profile / "Maps" / "Example.map"
        with patch("app.generate", return_value=(target, "Verified")) as generate:
            status, payload = self.action("generate", key="map-generator", preset="2v4", seed="147", landscape="reedwater")
            self.assertEqual((status, payload), (200, {"map": str(target), "report": "Verified"}))
            generate.assert_called_once_with(self.install.game, target.parent, "2v4", 147, landscape="reedwater")
        self.assertEqual(self.action("generate", key="map-generator", preset="2v4", seed="-7")[0], 400)

    def test_wide_map_launches_with_selected_game(self):
        entries = {m["key"]: m for m in self.request("GET", self.server.prefix + "api/state")[1]["mods"]}
        self.assertEqual(entries["six-keeps"]["action"], "play-wide")
        with patch("app.subprocess.Popen") as launch:
            self.assertEqual(self.action("play-wide", key="six-keeps")[0], 200)
            command=launch.call_args.args[0]
            self.assertEqual(Path(command[2]).name,"play_wide.py")
            self.assertEqual(command[-2:],["--game",str(self.install.game)])
            for mode in ("host","join"):
                self.assertEqual(self.action("play-wide", key="six-keeps", mode=mode)[0], 200)
                self.assertEqual(launch.call_args.args[0][-1], "--"+mode)
            self.assertEqual(self.action("play-wide", key="six-keeps", mode="unknown")[0], 400)

    def test_mod_page_fallback_and_directory_boundaries(self):
        base = self.server.prefix
        entries = {m["key"]: m for m in self.request("GET", base + "api/state")[1]["mods"]}
        self.assertIn(b"Co-op guest", self.request("GET", base + entries["six-keeps"]["page"])[1])
        page = base + entries["map-generator"]["page"]
        self.assertIn(b"<canvas", self.request("GET", page)[1])
        self.assertIn(b"draw()", self.request("GET", page.replace("index.html", "briefing.js"))[1])
        for route in ("%2e%2e/generate.py", "%2fWindows", "no-such.css", "%2e%2e%5cgenerate.py"):
            self.assertEqual(self.request("GET", page.replace("index.html", route))[0], 404)
        plain = self.root / "Plain.dll"
        plain.touch()
        with patch("app.library", return_value=([package(plain)], [])):
            state = self.request("GET", base + "api/state")[1]
        self.assertIsNone(state["mods"][0]["page"])

    def test_imported_page_assets_are_served_separately_from_installed_files(self):
        source = self.root / "Siege.zip"
        with zipfile.ZipFile(source, "w") as z:
            z.writestr("BepInEx/plugins/Siege.dll", b"plugin")
            z.writestr("modpage/index.html", '<script src="assets/show me.js"></script>')
            z.writestr("modpage/assets/show me.js", b"document.title='Siege';")
        library_dir = self.root / "mods"
        key = import_mod(source, library_dir)
        source.unlink()
        mods, issues = library(library_dir)
        self.assertEqual(issues, [])
        mod = next(m for m in mods if m.key == key)
        self.assertEqual(mod.units[0].files, ("Siege.dll",))
        with patch("app.library", return_value=(mods, [])):
            payload = self.request("GET", self.server.prefix + "api/state")[1]
        url = self.server.prefix + next(m["page"] for m in payload["mods"] if m["key"] == key)
        self.assertIn(b"<script", self.request("GET", url)[1])
        self.assertEqual(self.request("GET", url.replace("index.html", "assets/show%20me.js")),
                         (200, b"document.title='Siege';"))
        self.assertEqual(self.request("GET", url.replace("index.html", "../BepInEx/plugins/Siege.dll"))[0], 404)

    def test_zip_and_editable_lord_packs_exclude_their_page(self):
        pack = self.root / "Lords.zip"
        with zipfile.ZipFile(pack, "w") as z:
            z.writestr("Wolf/Wolf.lordjson", "{}")
            z.writestr("modpage/index.html", "<h1>Wolf</h1>")
        mod = package(pack)
        self.assertEqual(mod.page, pack)
        with patch("manager.require_closed"):
            self.install.change(mod, True)
        live, _ = self.install.paths(mod, mod.units[0])
        self.assertEqual([p.name for p in live.rglob("*")], ["Wolf.lordjson"])
        with zipfile.ZipFile(pack) as z:
            z.extractall(self.root / "editable")
        mod = lord_folder(self.root / "editable", hard_lords=True)
        self.assertEqual(mod.page, self.root / "editable/modpage")
        self.assertEqual([u.name for u in mod.units], ["Wolf"])

    def test_picker_and_folder_recovery(self):
        with patch("app.pick", return_value=""):
            self.assertEqual(self.action("import"), (200, {}))
            self.assertEqual(self.action("folder"), (200, {}))
        self.assertEqual(self.action("folder", path=str(self.root / "missing"))[0], 400)
        self.assertEqual(self.action("folder", path=str(self.install.game))[0], 200)

    def test_mod_page_asset_cap_rejects_oversized_zip_stream_and_folder_assets(self):
        self.assertLessEqual(MAX_MODPAGE_ASSET_BYTES, 32 * 1024 * 1024)

        # 1. ZIP asset exceeding the real 32 MiB cap is rejected via header check with HTTP 413.
        oversized_zip = self.root / "HugeGuide.zip"
        with zipfile.ZipFile(oversized_zip, "w", compression=zipfile.ZIP_DEFLATED) as z:
            z.writestr("BepInEx/plugins/HugeGuide.dll", b"plugin")
            z.writestr("modpage/index.html", b"<h1>Guide</h1>")
            z.writestr("modpage/huge.bin", b"\x00" * (MAX_MODPAGE_ASSET_BYTES + 1))
        self.server.window.pages["huge-zip"] = oversized_zip
        self.assertEqual(self.request("GET", self.server.prefix + "pages/huge-zip/index.html"), (200, b"<h1>Guide</h1>"))
        status, payload = self.request("GET", self.server.prefix + "pages/huge-zip/huge.bin")
        self.assertEqual(status, 413)
        self.assertIn("too large", payload["error"].lower())

        # 2. Spoofed stream exceeding cap even when ZIP header reports small file_size is caught mid-stream.
        spoof_zip = self.root / "SpoofGuide.zip"
        with zipfile.ZipFile(spoof_zip, "w", compression=zipfile.ZIP_DEFLATED) as z:
            z.writestr("BepInEx/plugins/SpoofGuide.dll", b"plugin")
            z.writestr("modpage/index.html", b"ok")
            z.writestr("modpage/stream.bin", b"small")
        self.server.window.pages["spoof-zip"] = spoof_zip
        real_open = zipfile.ZipFile.open

        def oversized_stream_open(zf, info, *args, **kwargs):
            name = info.filename if isinstance(info, zipfile.ZipInfo) else info
            if name == "modpage/stream.bin":
                return io.BytesIO(b"A" * 4096)
            return real_open(zf, info, *args, **kwargs)

        with patch.object(app, "MAX_MODPAGE_ASSET_BYTES", 1024), \
                patch.object(zipfile.ZipFile, "open", oversized_stream_open):
            self.assertEqual(self.request("GET", self.server.prefix + "pages/spoof-zip/index.html"), (200, b"ok"))
            status, payload = self.request("GET", self.server.prefix + "pages/spoof-zip/stream.bin")
            self.assertEqual(status, 413)
            self.assertIn("too large", payload["error"].lower())

        # 3. Folder-based modpage asset exceeding the cap is also rejected with HTTP 413.
        folder_page_dir = self.root / "folder-page"
        folder_page_dir.mkdir()
        (folder_page_dir / "index.html").write_bytes(b"ok")
        (folder_page_dir / "big.bin").write_bytes(b"B" * 2048)
        self.server.window.pages["folder-cap"] = folder_page_dir
        with patch.object(app, "MAX_MODPAGE_ASSET_BYTES", 1024):
            self.assertEqual(self.request("GET", self.server.prefix + "pages/folder-cap/index.html"), (200, b"ok"))
            status, payload = self.request("GET", self.server.prefix + "pages/folder-cap/big.bin")
            self.assertEqual(status, 413)
            self.assertIn("too large", payload["error"].lower())
