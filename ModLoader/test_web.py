"""Exercise the web controls against an isolated game and player profile."""
import bz2
from contextlib import ExitStack
import http.client
import io
import json
import lzma
import os
import re
import shutil
import struct
import subprocess
from pathlib import Path
import tempfile
import threading
import tracemalloc
import unittest
import zipfile
import zlib
from unittest.mock import patch

import app
from app import LibraryWindow, LocalServer, MAX_MODPAGE_ASSET_BYTES, MAX_MODPAGE_ZIP_CD_BYTES, MAX_MODPAGE_ZIP_ENTRIES
import lobby_sync
from manager import captain, DATA, GAME_EXE, Installation, find_game, import_mod
from packages import library, lord_folder, package
import replays
from replays import ReplayLibrary, ReplayPathError, resolve_confined_replay_path


class WebLibraryTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory())).resolve()
        game = self.root / "game"
        managed = game / DATA / "Managed"
        managed.mkdir(parents=True)
        (game / GAME_EXE).touch()
        (managed / "Assembly-CSharp.dll").touch()
        self.install = Installation(game, self.root / "profile")
        self.live_replays_dir = self.root / "replays"
        self.battles_dir = self.root / "battles"
        self.replay_library = ReplayLibrary(live_dir=self.live_replays_dir, battles_dir=self.battles_dir)
        self.server = stack.enter_context(LocalServer(LibraryWindow(self.install, replay_library=self.replay_library)))
        thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        thread.start()
        stack.callback(thread.join)
        stack.callback(self.server.shutdown)

    def request_full(self, method, route, body=None, headers=None):
        connection = http.client.HTTPConnection(self.server.host_port, timeout=5)
        try:
            headers = headers or {}
            payload = json.dumps(body) if body is not None else None
            connection.request(method, route, body=payload, headers=headers)
            resp = connection.getresponse()
            data = resp.read()
            resp_headers = {k.lower(): v for k, v in resp.getheaders()}
            if "application/json" in resp.getheader("Content-Type", ""):
                data = json.loads(data)
            return resp.status, data, resp_headers
        finally:
            connection.close()

    def request(self, method, route, body=None, headers=None):
        status, data, _ = self.request_full(method, route, body=body, headers=headers)
        return status, data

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

    @staticmethod
    def _write_spoofed_zip(path, compression, real_size, spoof_size):
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, "w", compression=compression) as z:
            z.writestr("modpage/index.html", b"ok")
            z.writestr("modpage/bomb.bin", b"\x00" * real_size)
        raw = bytearray(buf.getvalue())
        marker = b"modpage/bomb.bin"
        lfh = raw.rfind(b"PK\x03\x04", 0, raw.index(marker))
        cdh = raw.rfind(b"PK\x01\x02", 0, raw.rindex(marker))
        struct.pack_into("<I", raw, lfh + 22, spoof_size)
        struct.pack_into("<I", raw, cdh + 24, spoof_size)
        path.write_bytes(bytes(raw))

    def test_mod_page_asset_cap_rejects_oversized_zip_stream_and_folder_assets(self):
        self.assertLessEqual(MAX_MODPAGE_ASSET_BYTES, 32 * 1024 * 1024)

        # 1. Supported ZIP_STORED and ZIP_DEFLATED assets within cap serve cleanly via real ZipFile.
        normal_zip = self.root / "NormalGuide.zip"
        with zipfile.ZipFile(normal_zip, "w") as z:
            z.writestr("modpage/index.html", b"<h1>Stored</h1>", compress_type=zipfile.ZIP_STORED)
            z.writestr("modpage/data.txt", b"deflated-payload" * 100, compress_type=zipfile.ZIP_DEFLATED)
        self.server.window.pages["normal-zip"] = normal_zip
        self.assertEqual(self.request("GET", self.server.prefix + "pages/normal-zip/index.html"), (200, b"<h1>Stored</h1>"))
        self.assertEqual(self.request("GET", self.server.prefix + "pages/normal-zip/data.txt"), (200, b"deflated-payload" * 100))

        # 2. Real ZIP_DEFLATED asset exceeding the 32 MiB cap is rejected before decompression with HTTP 413.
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

        # 3. Real 20 MiB ZIP_DEFLATED bomb with spoofed small file_size header runs through real ZipFile.open
        # and stays tightly bounded in RAM (zlib per-chunk output cap) while failing cleanly.
        deflate_bomb = self.root / "DeflateBomb.zip"
        self._write_spoofed_zip(deflate_bomb, zipfile.ZIP_DEFLATED, 20 * 1024 * 1024, 64)
        self.server.window.pages["deflate-bomb"] = deflate_bomb
        tracemalloc.start()
        try:
            status, _ = self.request("GET", self.server.prefix + "pages/deflate-bomb/bomb.bin")
            _, peak_bytes = tracemalloc.get_traced_memory()
        finally:
            tracemalloc.stop()
        self.assertEqual(status, 404)
        self.assertLess(peak_bytes, 4 * 1024 * 1024)

        # 4. Real ZIP_STORED asset with spoofed small file_size but compress_size > cap returns HTTP 413.
        stored_spoof = self.root / "StoredSpoof.zip"
        self._write_spoofed_zip(stored_spoof, zipfile.ZIP_STORED, 4096, 64)
        self.server.window.pages["stored-spoof"] = stored_spoof
        with patch.object(app, "MAX_MODPAGE_ASSET_BYTES", 1024):
            status, payload = self.request("GET", self.server.prefix + "pages/stored-spoof/bomb.bin")
            self.assertEqual(status, 413)
            self.assertIn("too large", payload["error"].lower())

        # 5. Unbounded-decoder ZIP methods (BZIP2, LZMA) are rejected BEFORE decompression with HTTP 415,
        # even when a 20 MiB payload is compressed to < 4 KiB with a spoofed 64-byte file_size header.
        for comp, label, decomp_target in (
            (zipfile.ZIP_BZIP2, "bzip2", "bz2.BZ2Decompressor"),
            (zipfile.ZIP_LZMA, "lzma", "lzma.LZMADecompressor"),
        ):
            with self.subTest(compression=label):
                bomb = self.root / f"{label}-bomb.zip"
                self._write_spoofed_zip(bomb, comp, 20 * 1024 * 1024, 64)
                self.server.window.pages[label + "-bomb"] = bomb
                with patch(decomp_target, side_effect=AssertionError(label + " decoder must not run")):
                    status, payload = self.request("GET", self.server.prefix + f"pages/{label}-bomb/bomb.bin")
                self.assertEqual(status, 415)
                self.assertIn("compression", payload["error"].lower())

        # 6. Folder-based modpage asset exceeding the cap is also rejected with HTTP 413.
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

    @staticmethod
    def _write_custom_cd_zip(
        path,
        *,
        extra_size=0,
        dir_entries=1,
        spoof_entries=None,
        zip64_cd_size=None,
        zip64_entries=None,
        comment=b"",
        disk_num=0,
        disk_cd=0,
        legacy_disk_num=None,
        legacy_disk_cd=None,
        zip64_disk_num=0,
        zip64_disk_cd=0,
        zip64_loc_disk=0,
        zip64_loc_disks=1,
        force_zip64=False,
    ):
        out = bytearray()
        cd = bytearray()
        index_name = b"modpage/index.html"
        index_body = b"<h1>OK</h1>"
        index_crc = zlib.crc32(index_body) & 0xFFFFFFFF
        out += struct.pack("<4sHHHHHIIIHH", b"PK\x03\x04", 20, 0, 0, 0, 0, index_crc, len(index_body), len(index_body), len(index_name), 0) + index_name + index_body
        cd += struct.pack("<4sHHHHHHIIIHHHHHII", b"PK\x01\x02", 20, 20, 0, 0, 0, 0, index_crc, len(index_body), len(index_body), len(index_name), 0, 0, 0, 0, 0, 0) + index_name
        extra = b"\xfe\xca" + struct.pack("<H", max(0, extra_size - 4)) + (b"X" * max(0, extra_size - 4)) if extra_size >= 4 else b""
        for i in range(dir_entries):
            name = f"d{i:06d}/".encode()
            offset = len(out)
            out += struct.pack("<4sHHHHHIIIHH", b"PK\x03\x04", 20, 0, 0, 0, 0, 0, 0, 0, len(name), 0) + name
            cd += struct.pack("<4sHHHHHHIIIHHHHHII", b"PK\x01\x02", 20, 20, 0, 0, 0, 0, 0, 0, 0, len(name), len(extra), 0, 0, 0, 0, offset) + name + extra
        cd_offset = len(out)
        cd_size = len(cd)
        total_entries = 1 + dir_entries
        out += cd
        if force_zip64 or zip64_cd_size is not None or zip64_entries is not None or zip64_disk_num or zip64_disk_cd or zip64_loc_disk or zip64_loc_disks > 1:
            eocd64_offset = len(out)
            z64_entries = total_entries if zip64_entries is None else zip64_entries
            z64_cd_size = cd_size if zip64_cd_size is None else zip64_cd_size
            out += struct.pack("<4sQHHIIQQQQ", b"PK\x06\x06", 44, 45, 45, zip64_disk_num, zip64_disk_cd, z64_entries, z64_entries, z64_cd_size, cd_offset)
            out += struct.pack("<4sIQI", b"PK\x06\x07", zip64_loc_disk, eocd64_offset, zip64_loc_disks)
            eocd_disk = 0xFFFF if legacy_disk_num is None else legacy_disk_num
            eocd_cd_disk = 0xFFFF if legacy_disk_cd is None else legacy_disk_cd
            out += struct.pack("<4sHHHHIIH", b"PK\x05\x06", eocd_disk, eocd_cd_disk, 0xFFFF, 0xFFFF, 0xFFFFFFFF, 0xFFFFFFFF, len(comment)) + comment
        else:
            eocd_entries = total_entries if spoof_entries is None else spoof_entries
            out += struct.pack("<4sHHHHIIH", b"PK\x05\x06", disk_num, disk_cd, min(eocd_entries, 0xFFFF), min(eocd_entries, 0xFFFF), cd_size, cd_offset, len(comment)) + comment
        path.write_bytes(bytes(out))

    def test_mod_page_rejects_oversized_zip_central_directory_before_parsing(self):
        # 1. Real multi-MiB central directory (> MAX_MODPAGE_ZIP_CD_BYTES) via large extra fields
        # is rejected with HTTP 413 BEFORE ZipFile._RealGetContents allocates or parses it.
        huge_cd_zip = self.root / "HugeCD.zip"
        self._write_custom_cd_zip(huge_cd_zip, extra_size=60 * 1024, dir_entries=50)
        self.assertGreater(huge_cd_zip.stat().st_size, MAX_MODPAGE_ZIP_CD_BYTES)
        self.server.window.pages["huge-cd"] = huge_cd_zip
        tracemalloc.start()
        try:
            with patch.object(zipfile.ZipFile, "_RealGetContents", side_effect=AssertionError("ZipFile must not parse oversized CD")):
                status, payload = self.request("GET", self.server.prefix + "pages/huge-cd/index.html")
            _, peak_bytes = tracemalloc.get_traced_memory()
        finally:
            tracemalloc.stop()
        self.assertEqual(status, 413)
        self.assertIn("too large", payload["error"].lower())
        self.assertLess(peak_bytes, 1 * 1024 * 1024)

        # 2. Standard EOCD exceeding MAX_MODPAGE_ZIP_ENTRIES (0-byte directory entries ignored by packages.py)
        # is rejected with HTTP 413 BEFORE ZipFile._RealGetContents runs.
        many_dirs_zip = self.root / "ManyDirs.zip"
        self._write_custom_cd_zip(many_dirs_zip, dir_entries=MAX_MODPAGE_ZIP_ENTRIES + 5)
        self.server.window.pages["many-dirs"] = many_dirs_zip
        with patch.object(zipfile.ZipFile, "_RealGetContents", side_effect=AssertionError("ZipFile must not parse > max entries")):
            status, payload = self.request("GET", self.server.prefix + "pages/many-dirs/index.html")
        self.assertEqual(status, 413)
        self.assertIn("too large", payload["error"].lower())

        # 3. Zip64 EOCD claiming oversized central directory or entry count is rejected BEFORE ZipFile parses it.
        zip64_bomb = self.root / "Zip64Bomb.zip"
        self._write_custom_cd_zip(zip64_bomb, dir_entries=1, zip64_cd_size=300 * 1024 * 1024, zip64_entries=100_000)
        self.server.window.pages["zip64-bomb"] = zip64_bomb
        with patch.object(zipfile.ZipFile, "_RealGetContents", side_effect=AssertionError("ZipFile must not parse oversized Zip64 CD")):
            status, payload = self.request("GET", self.server.prefix + "pages/zip64-bomb/index.html")
        self.assertEqual(status, 413)
        self.assertIn("too large", payload["error"].lower())

        # 4. Spoofed-low EOCD entry count still fails closed after ZipFile parses the bounded CD.
        spoofed_count_zip = self.root / "SpoofedCount.zip"
        self._write_custom_cd_zip(spoofed_count_zip, dir_entries=15, spoof_entries=1)
        self.server.window.pages["spoofed-count"] = spoofed_count_zip
        with patch.object(app, "MAX_MODPAGE_ZIP_ENTRIES", 10):
            status, payload = self.request("GET", self.server.prefix + "pages/spoofed-count/index.html")
        self.assertEqual(status, 413)
        self.assertIn("too large", payload["error"].lower())

        # 5. Legitimate mod ZIP whose plugin payload exceeds 32 MiB on disk (plus archive comment)
        # still serves its modpage cleanly because its central directory is small.
        big_plugin_zip = self.root / "BigPlugin.zip"
        with zipfile.ZipFile(big_plugin_zip, "w", compression=zipfile.ZIP_STORED) as z:
            z.comment = b"C" * 8192
            z.writestr("BepInEx/plugins/BigPlugin.dll", b"\x00" * (MAX_MODPAGE_ASSET_BYTES + 1024))
            z.writestr("modpage/index.html", b"<h1>Big Mod Guide</h1>")
        self.assertGreater(big_plugin_zip.stat().st_size, MAX_MODPAGE_ASSET_BYTES)
        self.server.window.pages["big-plugin"] = big_plugin_zip
        self.assertEqual(self.request("GET", self.server.prefix + "pages/big-plugin/index.html"), (200, b"<h1>Big Mod Guide</h1>"))

        # 6. On Windows, open_bounded_zip holds the archive write-locked (blocks concurrent writes/deletes)
        # while still permitting concurrent read-only guide requests.
        with lobby_sync.open_bounded_zip(big_plugin_zip, max_cd_bytes=MAX_MODPAGE_ZIP_CD_BYTES, max_entries=MAX_MODPAGE_ZIP_ENTRIES):
            with self.assertRaises(PermissionError):
                big_plugin_zip.open("r+b").close()
            with self.assertRaises(PermissionError):
                big_plugin_zip.unlink()
            self.assertEqual(self.request("GET", self.server.prefix + "pages/big-plugin/index.html"), (200, b"<h1>Big Mod Guide</h1>"))

        # 7. Even if archive metadata mutates between preflight and ZipFile._RealGetContents(),
        # _BoundedZipStream rejects the oversized directory read at the allocation site with HTTP 413.
        small_zip = self.root / "SmallGuide.zip"
        self._write_custom_cd_zip(small_zip, dir_entries=1)
        small_bytes = small_zip.read_bytes()
        huge_bytes = huge_cd_zip.read_bytes()
        max_underlying_read = 0

        class MutatingStream:
            def __init__(self):
                self._buf = io.BytesIO(small_bytes)
                self._swapped = False

            def seek(self, offset, whence=0):
                if not self._swapped and offset == 0 and whence == 0 and self._buf.tell() > 0:
                    self._buf = io.BytesIO(huge_bytes)
                    self._swapped = True
                return self._buf.seek(offset, whence)

            def tell(self):
                return self._buf.tell()

            def read(self, size=-1):
                nonlocal max_underlying_read
                if size is not None and size > max_underlying_read:
                    max_underlying_read = size
                return self._buf.read(size)

            def seekable(self):
                return True

            def readable(self):
                return True

            @property
            def closed(self):
                return self._buf.closed

            def flush(self):
                pass

            def close(self):
                self._buf.close()

            def __enter__(self):
                return self

            def __exit__(self, *args):
                self.close()

        self.server.window.pages["mutating-zip"] = small_zip
        tracemalloc.start()
        try:
            with patch.object(lobby_sync, "open_locked_readonly_stream", side_effect=lambda _p: MutatingStream()):
                status, payload = self.request("GET", self.server.prefix + "pages/mutating-zip/index.html")
            _, peak_bytes = tracemalloc.get_traced_memory()
        finally:
            tracemalloc.stop()
        self.assertEqual(status, 413)
        self.assertIn("too large", payload["error"].lower())
        self.assertLessEqual(max_underlying_read, MAX_MODPAGE_ZIP_CD_BYTES)
        self.assertLess(peak_bytes, 1 * 1024 * 1024)

        # 8. Multi-disk ZIPs (legacy EOCD, Zip64 EOCD, Zip64 locator, and combined legacy+Zip64) are rejected
        # while valid single-disk Zip64 (both 0xFFFF sentinel and explicit 0 legacy disk fields) works.
        valid_zip64 = self.root / "ValidZip64.zip"
        self._write_custom_cd_zip(valid_zip64, dir_entries=1, force_zip64=True)
        self.server.window.pages["valid-zip64"] = valid_zip64
        self.assertEqual(self.request("GET", self.server.prefix + "pages/valid-zip64/index.html"), (200, b"<h1>OK</h1>"))

        valid_zip64_zero = self.root / "ValidZip64Zero.zip"
        self._write_custom_cd_zip(valid_zip64_zero, dir_entries=1, force_zip64=True, legacy_disk_num=0, legacy_disk_cd=0)
        self.server.window.pages["valid-zip64-zero"] = valid_zip64_zero
        self.assertEqual(self.request("GET", self.server.prefix + "pages/valid-zip64-zero/index.html"), (200, b"<h1>OK</h1>"))

        for label, kwargs in (
            ("eocd-disk", dict(disk_num=1)),
            ("eocd-cd-disk", dict(disk_cd=1)),
            ("zip64-eocd-disk", dict(zip64_disk_num=1)),
            ("zip64-eocd-cd-disk", dict(zip64_disk_cd=1)),
            ("zip64-loc-disks", dict(zip64_loc_disks=2)),
            ("zip64-with-legacy-disk", dict(force_zip64=True, legacy_disk_num=1)),
            ("zip64-with-legacy-cd-disk", dict(force_zip64=True, legacy_disk_cd=1)),
        ):
            with self.subTest(multidisk=label):
                bad_md = self.root / f"{label}.zip"
                self._write_custom_cd_zip(bad_md, dir_entries=1, **kwargs)
                self.server.window.pages[label] = bad_md
                status, _ = self.request("GET", self.server.prefix + f"pages/{label}/index.html")
                self.assertEqual(status, 404)

    @staticmethod
    def _wrap_replay_html(payload, *, extra_markup=""):
        raw = json.dumps(payload).replace("<", "\\u003c")
        return (
            "<!doctype html><html><head><title>Old Viewer</title></head><body>"
            + extra_markup
            + '<script id="data" type="application/json">'
            + raw
            + "</script><script>/* old viewer */</script></body></html>"
        )

    def _sample_v3_record(self, *, match_id, seat, lord, map_name="Crater Lake", tick=8000, outcome="Recording stopped"):
        return {
            "schemaVersion": 3,
            "matchId": match_id,
            "recordingSeat": seat,
            "battlefieldSeat": 2,
            "map": map_name,
            "tick": tick,
            "nativeTick": tick,
            "clockMap": [[1, 1]],
            "peaceMinutes": 10,
            "outcome": outcome,
            "scores": [
                {"seat": 1, "name": "Player 1"},
                {"seat": 2, "name": "The Copper Rider", "winner": 1 if outcome == "Frontier lord victorious" and seat == 2 else 0},
                {"seat": 3, "name": "The Bellfounder"},
            ],
            "frames": [{"tick": 1, "nativeTick": 1, "troops": [[seat, 22, 10, 10]], "buildings": [[seat, 41, 12, 12]]}],
            "economy": {"samples": [{"seat": seat, "tick": tick, "gold": 500, "food": 40, "population": 24, "housing": 32}]},
        }

    def test_replay_discovery_filters_pending_corrupt_and_groups_match_ids(self):
        self.live_replays_dir.mkdir(parents=True)
        whole_dir = self.live_replays_dir / "Whole matches"
        whole_dir.mkdir()
        self.battles_dir.mkdir(parents=True)

        # 1. Grouped v3 match present both as individual seat files AND a Whole matches archive.
        # Seat 2 file has a newer tick (12000) than the Whole matches copy (9000) and should win for seat 2.
        match_a = "a1b2c3d4e5f60718a1b2c3d4e5f60718"
        seat2_older = self._sample_v3_record(match_id=match_a, seat=2, lord="The Copper Rider", tick=9000, outcome="Recording")
        seat2_newer = self._sample_v3_record(match_id=match_a, seat=2, lord="The Copper Rider", tick=12000, outcome="Frontier lord victorious")
        seat3 = self._sample_v3_record(match_id=match_a, seat=3, lord="The Bellfounder", tick=11500, outcome="Frontier lord eliminated")
        (self.live_replays_dir / f"Crater Lake_seat-2_The Copper Rider_{match_a}.html").write_text(
            self._wrap_replay_html(seat2_newer), encoding="utf-8"
        )
        (self.live_replays_dir / f"Crater Lake_seat-3_The Bellfounder_{match_a}.html").write_text(
            self._wrap_replay_html(seat3), encoding="utf-8"
        )
        (whole_dir / f"Crater Lake - {match_a}.html").write_text(
            self._wrap_replay_html({"schemaVersion": 3, "recordings": [seat2_older, seat3]}), encoding="utf-8"
        )

        # 2. Second grouped v3 match with ONLY raw .json seat files (no Whole matches archive).
        match_b = "11223344556677889900aabbccddeeff"
        b_seat2 = self._sample_v3_record(match_id=match_b, seat=2, lord="The Copper Rider", map_name="Reedwater Fords", tick=4000)
        b_seat3 = self._sample_v3_record(match_id=match_b, seat=3, lord="The Bellfounder", map_name="Reedwater Fords", tick=4200)
        (self.live_replays_dir / f"Reedwater Fords_seat-2_{match_b}.json").write_text(json.dumps(b_seat2), encoding="utf-8")
        (self.live_replays_dir / f"Reedwater Fords_seat-3_{match_b}.json").write_text(json.dumps(b_seat3), encoding="utf-8")

        # 3. Legacy single-seat live recording (no matchId, no schemaVersion).
        legacy_live = {
            "map": "Old Frontier",
            "recordingSeat": 4,
            "tick": 6000,
            "outcome": "Recording stopped",
            "scores": [{"seat": 4, "name": "The Orchard Keeper"}],
            "frames": [{"tick": 6000, "troops": [], "buildings": []}],
        }
        (self.live_replays_dir / "2026-11-15_Old Frontier_seat-4_The Orchard Keeper.html").write_text(
            self._wrap_replay_html(legacy_live), encoding="utf-8"
        )

        # 4. Files that MUST be skipped: .pending, .tmp, corrupt JSON, template placeholder, and non-replay files.
        (self.live_replays_dir / "in_progress.html.pending").write_text(self._wrap_replay_html(seat2_newer), encoding="utf-8")
        (whole_dir / "whole.html.pending").write_text(self._wrap_replay_html(seat2_newer), encoding="utf-8")
        (self.live_replays_dir / "partial.json.tmp").write_text(json.dumps(b_seat2), encoding="utf-8")
        (self.live_replays_dir / "corrupt.html").write_text('<script id="data" type="application/json">{broken', encoding="utf-8")
        (self.live_replays_dir / "template.html").write_text('<script id="data" type="application/json">__MATCH_DATA__</script>', encoding="utf-8")
        (self.live_replays_dir / "notes.txt").write_text("not a replay", encoding="utf-8")

        # 5. Skirmish battle in Battles/ plus markdown brief (must skip .md).
        battle = {
            "map": "Border Patrol",
            "tick": 20000,
            "outcome": "Captain victorious",
            "scores": [{"seat": 1, "name": "The Captain", "winner": 1}, {"seat": 2, "name": "The Iron Warden"}],
            "frames": [{"tick": 1, "troops": [], "buildings": []}, {"tick": 20000, "troops": [], "buildings": []}],
        }
        (self.battles_dir / "Warden duel.html").write_text(self._wrap_replay_html(battle), encoding="utf-8")
        (self.battles_dir / "Battle briefs.md").write_text("# Notes\n", encoding="utf-8")

        # Unauthorized host/prefix must be rejected.
        self.assertEqual(self.request("GET", "/api/replays")[0], 404)
        self.assertEqual(self.request("GET", self.server.prefix + "api/replays", headers={"Host": "example.com"})[0], 404)

        status, payload = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(status, 200)
        self.assertEqual(payload["counts"], {"all": 4, "live": 3, "battles": 1})
        self.assertEqual(payload["skippedCount"], 2)  # corrupt.html + template.html (.pending/.tmp/.txt/.md ignored)

        by_map = {m["title"]: m for m in payload["replays"]}
        self.assertEqual(set(by_map), {"Crater Lake", "Reedwater Fords", "Old Frontier", "Warden duel"})

        crater = by_map["Crater Lake"]
        self.assertTrue(crater["isCombined"])
        self.assertTrue(crater["hasWholeMatchFile"])
        self.assertEqual(crater["recordedSeatCount"], 2)
        self.assertEqual(crater["totalSeatCount"], 3)
        self.assertEqual(crater["ticks"], 12000)
        self.assertEqual(crater["durationSeconds"], 300)
        self.assertEqual(crater["outcome"], "Won by The Copper Rider")
        self.assertEqual(crater["outcomeTone"], "victory")
        self.assertEqual([s["seat"] for s in crater["seats"]], [2, 3])
        self.assertEqual(crater["seats"][0]["ticks"], 12000)

        reedwater = by_map["Reedwater Fords"]
        self.assertTrue(reedwater["isCombined"])
        self.assertFalse(reedwater["hasWholeMatchFile"])
        self.assertEqual([s["seat"] for s in reedwater["seats"]], [2, 3])

        skirmish = by_map["Warden duel"]
        self.assertEqual(skirmish["source"], "battles")
        self.assertEqual(skirmish["map"], "Border Patrol")
        self.assertTrue(skirmish["isLegacy"])
        self.assertFalse(skirmish["isCombined"])
        self.assertEqual(skirmish["outcome"], "Captain victorious")

    def test_replay_rendering_upgrades_legacy_and_combines_seats_with_strict_csp(self):
        self.live_replays_dir.mkdir(parents=True)
        self.battles_dir.mkdir(parents=True)

        # Legacy recording with untrusted surrounding markup AND script-closing payload string.
        evil_map = '<b>Crater</b></script><script>window.__PWNED__=1</script>'
        legacy = {
            "map": evil_map,
            "tick": 4800,
            "outcome": "Captain victorious",
            "scores": [{"seat": 1, "name": "The Captain", "winner": 1}, {"seat": 2, "name": "The Iron Warden"}],
            "frames": [{"tick": 1, "troops": [[1, 22, 10, 10]], "buildings": [[1, 41, 10, 10]]}],
        }
        (self.battles_dir / "Legacy battle.html").write_text(
            self._wrap_replay_html(legacy, extra_markup='<script>alert("untrusted-legacy")</script><img src=x onerror=alert(1)>'),
            encoding="utf-8",
        )

        # Multi-seat match combined on the fly from two separate seat files.
        match_id = "fedcba9876543210fedcba9876543210"
        s2 = self._sample_v3_record(match_id=match_id, seat=2, lord="The Copper Rider", map_name="Twin Oases", tick=5000, outcome="Frontier lord victorious")
        s3 = self._sample_v3_record(match_id=match_id, seat=3, lord="The Bellfounder", map_name="Twin Oases", tick=5100, outcome="Frontier lord eliminated")
        (self.live_replays_dir / f"Twin Oases_seat-2_{match_id}.html").write_text(self._wrap_replay_html(s2), encoding="utf-8")
        (self.live_replays_dir / f"Twin Oases_seat-3_{match_id}.html").write_text(self._wrap_replay_html(s3), encoding="utf-8")

        _, listing = self.request("GET", self.server.prefix + "api/replays")
        by_title = {m["title"]: m for m in listing["replays"]}

        # 1. Legacy battle renders inside the latest Replay Theater template with untrusted HTML discarded.
        legacy_entry = by_title["Legacy battle"]
        status, body, headers = self.request_full("GET", self.server.prefix + legacy_entry["watchUrl"])
        self.assertEqual(status, 200)
        self.assertIn("text/html", headers["content-type"])
        self.assertEqual(headers["x-content-type-options"], "nosniff")
        self.assertEqual(headers["cache-control"], "no-store")
        self.assertEqual(headers["referrer-policy"], "no-referrer")
        csp = headers["content-security-policy"]
        for directive in ("default-src 'none'", "connect-src 'none'", "frame-ancestors 'none'", "object-src 'none'", "base-uri 'none'"):
            self.assertIn(directive, csp)
        html_text = body.decode("utf-8")
        self.assertIn("<title>Replay Theater</title>", html_text)
        self.assertIn("function mountReplay(", html_text)
        self.assertNotIn("__MATCH_DATA__", html_text)
        self.assertNotIn('alert("untrusted-legacy")', html_text)
        self.assertNotIn("onerror=alert(1)", html_text)
        self.assertNotIn("</script><script>window.__PWNED__", html_text)
        extracted = replays.extract_replay_payload(html_text)
        self.assertEqual(extracted["map"], evil_map)

        # 2. Combined multi-seat render includes both seats and per-seat URL renders a single seat.
        combined_entry = by_title["Twin Oases"]
        status, combined_body, _ = self.request_full("GET", self.server.prefix + combined_entry["watchUrl"])
        self.assertEqual(status, 200)
        combined_payload = replays.extract_replay_payload(combined_body.decode("utf-8"))
        self.assertEqual(combined_payload["schemaVersion"], 3)
        self.assertEqual([r["recordingSeat"] for r in combined_payload["recordings"]], [2, 3])

        seat_status, seat_body, _ = self.request_full("GET", self.server.prefix + combined_entry["seats"][1]["watchUrl"])
        self.assertEqual(seat_status, 200)
        seat_payload = replays.extract_replay_payload(seat_body.decode("utf-8"))
        self.assertNotIn("recordings", seat_payload)
        self.assertEqual(seat_payload["recordingSeat"], 3)

    def test_replay_path_confinement_rejects_traversal_junctions_and_reparse_swaps(self):
        self.live_replays_dir.mkdir(parents=True)
        outside = self.root / "outside-secret"
        outside.mkdir()
        secret_record = self._sample_v3_record(match_id="99999999999999999999999999999999", seat=2, lord="Secret")
        (outside / "secret.html").write_text(self._wrap_replay_html(secret_record), encoding="utf-8")

        # Direct path confinement checks.
        for bad in (
            "",
            "../outside-secret/secret.html",
            "..\\outside-secret\\secret.html",
            "Whole matches/../../outside-secret/secret.html",
            "/etc/passwd.html",
            "CON.html",
            "match.html.pending",
            "match.txt",
            "a/b/deep.html",
            "bad\x00name.html",
        ):
            with self.subTest(bad_path=bad):
                with self.assertRaises(ReplayPathError):
                    resolve_confined_replay_path(self.live_replays_dir, bad)

        # Windows NTFS directory junction pointing outside the allowed replay root MUST be ignored & rejected.
        junction = self.live_replays_dir / "LinkedFolder"
        if os.name == "nt":
            subprocess.run(["cmd", "/c", "mklink", "/J", str(junction), str(outside)], check=True, capture_output=True)
            self.addCleanup(lambda: subprocess.run(["cmd", "/c", "rmdir", str(junction)], capture_output=True))
            with self.assertRaises(ReplayPathError):
                resolve_confined_replay_path(self.live_replays_dir, "LinkedFolder/secret.html")
            status, listing = self.request("GET", self.server.prefix + "api/replays")
            self.assertEqual(status, 200)
            self.assertEqual(listing["replays"], [])

        # HTTP traversal / forged replay IDs MUST return 404.
        for route in (
            "replays/..%2fapp.py",
            "replays/../../secret.html",
            "replays/live/..%5csecret.html",
            "replays/not-a-valid-id",
            "replays/rec-live-0000000000000000",
        ):
            with self.subTest(route=route):
                self.assertEqual(self.request("GET", self.server.prefix + route)[0], 404)

        # Post-discovery reparse swap TOCTOU check: if a scanned file becomes a reparse point before render, fail 404.
        good_file = self.live_replays_dir / "valid.json"
        good_file.write_text(json.dumps(secret_record), encoding="utf-8")
        _, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(len(listing["replays"]), 1)
        watch_url = listing["replays"][0]["watchUrl"]
        real_is_reparse = replays.is_reparse_point
        with patch.object(replays, "is_reparse_point", side_effect=lambda p: Path(p).name == "valid.json" or real_is_reparse(p)):
            self.assertEqual(self.request("GET", self.server.prefix + watch_url)[0], 404)

    def test_replay_bounded_payload_extraction_rejects_oversized_files(self):
        self.live_replays_dir.mkdir(parents=True)
        match_id = "00112233445566778899aabbccddeeff"
        small = self._sample_v3_record(match_id=match_id, seat=2, lord="The Copper Rider")
        small_path = self.live_replays_dir / "growable.json"
        small_path.write_text(json.dumps(small), encoding="utf-8")

        big_payload = dict(small, padding="A" * (4 * 1024 * 1024))
        big_path = self.live_replays_dir / "oversized.json"
        big_path.write_text(json.dumps(big_payload), encoding="utf-8")

        # 1. Discovery skips oversized file under tight cap without loading it.
        with patch.object(replays, "MAX_REPLAY_FILE_BYTES", 4096):
            status, listing = self.request("GET", self.server.prefix + "api/replays")
            self.assertEqual(status, 200)
            self.assertEqual(len(listing["replays"]), 1)
            self.assertEqual(listing["skippedCount"], 1)
            watch_url = listing["replays"][0]["watchUrl"]

            # 2. If the discovered file grows beyond MAX_REPLAY_FILE_BYTES before render, return HTTP 413 cleanly.
            small_path.write_text(json.dumps(big_payload), encoding="utf-8")
            tracemalloc.start()
            try:
                status, err_payload = self.request("GET", self.server.prefix + watch_url)
                _, peak = tracemalloc.get_traced_memory()
            finally:
                tracemalloc.stop()
            self.assertEqual(status, 413)
            self.assertIn("size", err_payload["error"].lower())
            self.assertLess(peak, 256 * 1024)

        # 3. Combined render cap rejects multi-seat match whose combined size exceeds MAX_COMBINED_RENDER_BYTES.
        small_path.unlink()
        big_path.unlink()
        pair_id = "abababababababababababababababab"
        s2 = dict(self._sample_v3_record(match_id=pair_id, seat=2, lord="The Copper Rider"), padding="B" * 2048)
        s3 = dict(self._sample_v3_record(match_id=pair_id, seat=3, lord="The Bellfounder"), padding="C" * 2048)
        (self.live_replays_dir / f"pair_seat-2_{pair_id}.json").write_text(json.dumps(s2), encoding="utf-8")
        (self.live_replays_dir / f"pair_seat-3_{pair_id}.json").write_text(json.dumps(s3), encoding="utf-8")
        with patch.object(replays, "MAX_REPLAY_FILE_BYTES", 4096), patch.object(replays, "MAX_COMBINED_RENDER_BYTES", 3072):
            _, pair_listing = self.request("GET", self.server.prefix + "api/replays")
            self.assertEqual(len(pair_listing["replays"]), 1)
            self.assertTrue(pair_listing["replays"][0]["isCombined"])
            status, err_payload = self.request("GET", self.server.prefix + pair_listing["replays"][0]["watchUrl"])
            self.assertEqual(status, 413)
            self.assertIn("size", err_payload["error"].lower())

    def test_open_replays_folder_action_works_without_game_and_blocks_linked_dir(self):
        self.server.window.selection_issue = "Game folder needed."
        self.assertFalse(self.live_replays_dir.exists())
        with patch("replays.os.startfile") as startfile:
            status, payload = self.action("open-replays-folder")
            self.assertEqual(status, 200)
            self.assertTrue(self.live_replays_dir.is_dir())
            self.assertEqual(payload["folder"], str(self.live_replays_dir.resolve()))
            startfile.assert_called_once_with(str(self.live_replays_dir.resolve()))

        # Linked live_dir (NTFS junction) MUST be rejected without calling os.startfile.
        if os.name == "nt":
            outside = self.root / "outside-target"
            outside.mkdir()
            linked_root = self.root / "linked-replays"
            subprocess.run(["cmd", "/c", "mklink", "/J", str(linked_root), str(outside)], check=True, capture_output=True)
            self.addCleanup(lambda: subprocess.run(["cmd", "/c", "rmdir", str(linked_root)], capture_output=True))
            self.server.window.replays = ReplayLibrary(live_dir=linked_root, battles_dir=self.battles_dir)
            with patch("replays.os.startfile") as startfile:
                status, payload = self.action("open-replays-folder")
                self.assertEqual(status, 400)
                self.assertIn("linked", payload["error"].lower())
                startfile.assert_not_called()

    @unittest.skipUnless(os.name == "nt", "Windows File.Replace sharing test requires Windows")
    def test_replay_read_handle_allows_windows_atomic_checkpoint_replace(self):
        import ctypes
        from ctypes import wintypes

        self.live_replays_dir.mkdir(parents=True)
        dest = self.live_replays_dir / "seat2.html"
        pending = self.live_replays_dir / "seat2.html.pending"
        old_payload = self._wrap_replay_html(self._sample_v3_record(match_id="1234" * 8, seat=2, lord="The Copper Rider", tick=4000))
        new_payload = self._wrap_replay_html(self._sample_v3_record(match_id="1234" * 8, seat=2, lord="The Copper Rider", tick=9999))
        dest.write_text(old_payload, encoding="utf-8")
        pending.write_text(new_payload, encoding="utf-8")

        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.ReplaceFileW.argtypes = [
            wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.LPCWSTR,
            wintypes.DWORD, ctypes.c_void_p, ctypes.c_void_p,
        ]
        kernel.ReplaceFileW.restype = wintypes.BOOL

        # Hold the replay read stream open and perform an atomic ReplaceFileW (exact API used by .NET File.Replace).
        with replays.open_confined_replay_stream(self.live_replays_dir, "seat2.html") as stream:
            replaced = kernel.ReplaceFileW(str(dest), str(pending), None, 0, None, None)
            err = ctypes.get_last_error() if not replaced else 0
            self.assertTrue(replaced, f"ReplaceFileW failed while replay reader handle was open (WinError {err})")
            # Open reader still receives the intact original snapshot without tearing.
            self.assertEqual(stream.read().decode("utf-8"), old_payload)

        # Final published checkpoint is preserved on disk.
        self.assertEqual(dest.read_text(encoding="utf-8"), new_payload)
        self.assertFalse(pending.exists())

    def test_replay_watch_seat_preserves_identity_after_archive_reorder_or_removal(self):
        whole_dir = self.live_replays_dir / "Whole matches"
        whole_dir.mkdir(parents=True)
        match_id = "deadbeefcafebabe0123456789abcdef"
        s1 = self._sample_v3_record(match_id=match_id, seat=1, lord="The Salt Widow", tick=7000)
        s2 = self._sample_v3_record(match_id=match_id, seat=2, lord="The Copper Rider", tick=7100)
        s3 = self._sample_v3_record(match_id=match_id, seat=3, lord="The Bellfounder", tick=7200)
        archive = whole_dir / f"Crater Lake - {match_id}.html"

        # Initial 2-seat archive: [seat 2 (index 0), seat 3 (index 1)].
        archive.write_text(self._wrap_replay_html({"schemaVersion": 3, "recordings": [s2, s3]}), encoding="utf-8")
        status, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(status, 200)
        match_entry = listing["replays"][0]
        seat3_url = next(s["watchUrl"] for s in match_entry["seats"] if s["seat"] == 3)
        combined_url = match_entry["watchUrl"]

        # Confirm initial Watch seat 3 returns seat 3.
        st0, body0 = self.request("GET", self.server.prefix + seat3_url)
        self.assertEqual(st0, 200)
        self.assertEqual(replays.extract_replay_payload(body0.decode("utf-8"))["recordingSeat"], 3)

        # Archive is republished with seat 1 prepended: [seat 1 (idx 0), seat 2 (idx 1), seat 3 (idx 2)].
        archive.write_text(self._wrap_replay_html({"schemaVersion": 3, "recordings": [s1, s2, s3]}), encoding="utf-8")
        st1, body1 = self.request("GET", self.server.prefix + seat3_url)
        self.assertEqual(st1, 200)
        self.assertEqual(replays.extract_replay_payload(body1.decode("utf-8"))["recordingSeat"], 3)

        st_comb, body_comb = self.request("GET", self.server.prefix + combined_url)
        self.assertEqual(st_comb, 200)
        self.assertEqual(
            [r["recordingSeat"] for r in replays.extract_replay_payload(body_comb.decode("utf-8"))["recordings"]],
            [2, 3],
        )

        # If seat 3 is no longer in the archive, the old seat 3 link fails closed with 404 instead of playing another seat.
        archive.write_text(self._wrap_replay_html({"schemaVersion": 3, "recordings": [s1, s2]}), encoding="utf-8")
        self.assertEqual(self.request("GET", self.server.prefix + seat3_url)[0], 404)

    @unittest.skipUnless(os.name == "nt", "NTFS junction confinement tests require Windows")
    def test_replay_root_ancestor_junction_and_handle_final_path_confinement(self):
        outside_parent = self.root / "outside-parent"
        outside_replays = outside_parent / "Replays"
        outside_replays.mkdir(parents=True)
        secret_rec = self._sample_v3_record(match_id="7777" * 8, seat=2, lord="Secret")
        (outside_replays / "secret.html").write_text(self._wrap_replay_html(secret_rec), encoding="utf-8")

        # 1. Linked ancestor (linked_parent -> outside_parent) with ordinary child directory Replays.
        linked_parent = self.root / "linked-parent"
        subprocess.run(["cmd", "/c", "mklink", "/J", str(linked_parent), str(outside_parent)], check=True, capture_output=True)
        self.addCleanup(lambda: subprocess.run(["cmd", "/c", "rmdir", str(linked_parent)], capture_output=True))
        redirected_root = linked_parent / "Replays"

        with self.assertRaises(ReplayPathError):
            resolve_confined_replay_path(redirected_root, "secret.html")
        with self.assertRaises(ReplayPathError):
            with replays.open_confined_replay_stream(redirected_root, "secret.html"):
                pass

        self.server.window.replays = ReplayLibrary(live_dir=redirected_root, battles_dir=self.battles_dir)
        status, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(status, 200)
        self.assertEqual(listing["replays"], [])
        self.assertFalse(listing["liveFolderExists"])
        self.assertTrue(any("linked" in msg.lower() for msg in listing["issues"]))
        with patch("replays.os.startfile") as startfile:
            act_status, act_payload = self.action("open-replays-folder")
            self.assertEqual(act_status, 400)
            self.assertIn("linked", act_payload["error"].lower())
            startfile.assert_not_called()

        # 2. Handle-level GetFinalPathNameByHandleW check rejects an intermediate junction even if pre-open
        # is_reparse_point checks are bypassed (simulating a TOCTOU directory-junction swap).
        self.live_replays_dir.mkdir(parents=True)
        inter_junction = self.live_replays_dir / "Whole matches"
        subprocess.run(["cmd", "/c", "mklink", "/J", str(inter_junction), str(outside_replays)], check=True, capture_output=True)
        self.addCleanup(lambda: subprocess.run(["cmd", "/c", "rmdir", str(inter_junction)], capture_output=True))
        with patch.object(replays, "is_reparse_point", return_value=False):
            with self.assertRaises(ReplayPathError):
                with replays.open_confined_replay_stream(self.live_replays_dir, "Whole matches/secret.html"):
                    pass

    def test_replay_malformed_json_constants_recursion_and_overflow_stay_isolated(self):
        self.live_replays_dir.mkdir(parents=True)
        healthy = self._sample_v3_record(match_id="5555" * 8, seat=2, lord="The Copper Rider", map_name="Healthy Map", tick=3200)
        healthy_path = self.live_replays_dir / "healthy.json"
        healthy_path.write_text(json.dumps(healthy), encoding="utf-8")

        # Hostile/malformed files: RecursionError, oversized int (>32 digits, independent of Python int_max_str_digits),
        # NaN/Infinity constant, 1e400 float overflow, and escaped unpaired UTF-16 surrogates in map/matchId/events.
        (self.live_replays_dir / "deep_nest.json").write_text('{"frames":' + "[" * 10000 + "]" * 10000 + "}", encoding="utf-8")
        (self.live_replays_dir / "huge_int.json").write_text('{"frames":[{"tick":' + ("9" * 5000) + "}]}", encoding="utf-8")
        (self.live_replays_dir / "nan_const.json").write_text('{"frames":[],"tick":Infinity}', encoding="utf-8")
        (self.live_replays_dir / "inf_float.json").write_text('{"frames":[],"tick":1e400}', encoding="utf-8")
        (self.live_replays_dir / "surrogate_map.json").write_text('{"map":"Bad \\ud800 Map","frames":[]}', encoding="utf-8")
        (self.live_replays_dir / "surrogate_match_id.json").write_text(
            '{"schemaVersion":3,"matchId":"bad\\udc00id","map":"Lake","frames":[]}', encoding="utf-8"
        )
        (self.live_replays_dir / "surrogate_nested.json").write_text(
            '{"map":"Lake","events":[{"tick":1,"message":"lone \\ud83d"}],"frames":[]}', encoding="utf-8"
        )
        # Valid-JSON extreme clockMap (would overflow naive float addition) AND valid astral surrogate pair (\uD83C\uDFF0 -> 🏰).
        (self.live_replays_dir / "extreme_clock.json").write_text(
            '{"schemaVersion":3,"map":"Extreme Clock","clockMap":[[0,1e308]],"tick":1e308,"frames":[]}', encoding="utf-8"
        )
        (self.live_replays_dir / "valid_surrogate_pair.json").write_text(
            '{"map":"Castle \\uD83C\\uDFF0","frames":[]}', encoding="utf-8"
        )

        # Catalog MUST stay HTTP 200, keep all valid recordings, and skip all 7 malformed files.
        status, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(status, 200)
        by_title = {m["title"]: m for m in listing["replays"]}
        self.assertEqual(set(by_title), {"Healthy Map", "Extreme Clock", "Castle \U0001f3f0"})
        self.assertEqual(by_title["Extreme Clock"]["ticks"], 0)
        self.assertEqual(listing["skippedCount"], 7)

        # Valid astral surrogate pair renders cleanly with HTTP 200.
        self.assertEqual(self.request("GET", self.server.prefix + by_title["Castle \U0001f3f0"]["watchUrl"])[0], 200)

        # Direct Watch on a file mutated into malformed JSON/surrogates returns controlled HTTP 422 (never HTTP 500).
        watch_url = by_title["Healthy Map"]["watchUrl"]
        for bad_body in (
            '{"frames":[],"tick":Infinity}',
            '{"frames":[],"tick":1e400}',
            '{"frames":' + "[" * 10000 + "]" * 10000 + "}",
            '{"frames":[{"tick":' + ("9" * 5000) + "}]}",
            '{"map":"Bad \\ud800 Map","frames":[]}',
            '{"schemaVersion":3,"matchId":"bad\\udc00id","map":"Healthy Map","frames":[]}',
            '{"map":"Healthy Map","events":[{"tick":1,"message":"lone \\ud83d"}],"frames":[]}',
        ):
            with self.subTest(bad_body_prefix=bad_body[:36]):
                healthy_path.write_text(bad_body, encoding="utf-8")
                watch_status, watch_err = self.request("GET", self.server.prefix + watch_url)
                self.assertEqual(watch_status, 422)
                self.assertIn("error", watch_err)

    def test_replay_grouping_matches_raw_map_and_match_id_equality(self):
        self.live_replays_dir.mkdir(parents=True)
        # Different case in matchId and different whitespace in map must NOT be falsely grouped together
        # (matches replay.html's exact === equality checks in prepareReplay).
        files = [
            ("case_upper.json", self._sample_v3_record(match_id="AaBbCcDd" * 4, seat=2, lord="The Copper Rider", map_name="Crater Lake")),
            ("case_lower.json", self._sample_v3_record(match_id="aabbccdd" * 4, seat=3, lord="The Bellfounder", map_name="Crater Lake")),
            ("space_plain.json", self._sample_v3_record(match_id="98765432" * 4, seat=2, lord="The Copper Rider", map_name="Border Patrol")),
            ("space_padded.json", self._sample_v3_record(match_id="98765432" * 4, seat=3, lord="The Bellfounder", map_name=" Border Patrol ")),
        ]
        for name, rec in files:
            (self.live_replays_dir / name).write_text(json.dumps(rec), encoding="utf-8")

        status, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(status, 200)
        self.assertEqual(len(listing["replays"]), 4)
        for entry in listing["replays"]:
            self.assertFalse(entry["isCombined"])
            self.assertEqual(self.request("GET", self.server.prefix + entry["watchUrl"])[0], 200)
