"""Offline tests verifying standalone release packaging and zero-checkout ModLoader startup."""
from contextlib import ExitStack
import hashlib
import http.client
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from urllib.parse import urlsplit
import zipfile

import build_releases
from manager import captain, DATA, GAME_EXE, find_game
from packages import FRONTIER_LORDS, ROOT


def _d_temp_base():
    if os.name == "nt" and Path("D:\\").exists():
        base = Path(r"D:\tmp")
        base.mkdir(parents=True, exist_ok=True)
        return base
    return None


def _wrap_replay_html(payload):
    raw = json.dumps(payload).replace("<", "\\u003c")
    return (
        "<!doctype html><html><head><title>Old Viewer</title></head><body>"
        '<script id="data" type="application/json">'
        + raw
        + "</script><script>/* viewer */</script></body></html>"
    )


def _sample_replay(match_id, lord, outcome, survival_tick, gold_end, recruits):
    return {
        "schemaVersion": 3,
        "matchId": match_id,
        "recordingSeat": 1,
        "battlefieldSeat": 1,
        "map": "Crater Lake",
        "seed": 1234,
        "tick": survival_tick,
        "nativeTick": survival_tick,
        "clockMap": [[1, 1]],
        "peaceMinutes": 10,
        "goldPerSeat": 2000,
        "outcome": outcome,
        "peakArmy": 24,
        "scores": [
            {
                "seat": 1,
                "name": lord,
                "winner": 1 if "victorious" in outcome.lower() else 0,
                "eliminationTick": 0 if "victorious" in outcome.lower() else survival_tick,
                "recruits": recruits,
                "buildingsLost": 3,
            },
            {
                "seat": 2,
                "name": "The Iron Warden",
                "winner": 0 if "victorious" in outcome.lower() else 1,
                "eliminationTick": survival_tick if "victorious" in outcome.lower() else 0,
                "recruits": 18,
                "buildingsLost": 7,
            },
        ],
        "tactical": {
            "chunks": [
                {
                    "tick": 100,
                    "units": [[1, 55, 100, 100, 1], [1, 22, 104, 100, 101], [1, 22, 105, 100, 102]],
                    "samples": [
                        {"tick": survival_tick // 2, "upsert": [[1, 23, 110, 110, 201]], "removed": []},
                        {"tick": survival_tick, "upsert": [], "removed": []},
                    ],
                }
            ]
        },
        "masonryChanges": [
            [1200, 1, -25, 200, 200, 40, -1],
            [2400, 1, -25, 201, 200, 40, -1],
        ],
        "frames": [
            {"tick": 1, "nativeTick": 1, "troops": [[1, 55, 100, 100, 1]], "buildings": [[1, 41, 100, 100]]},
            {"tick": survival_tick, "nativeTick": survival_tick, "troops": [[1, 55, 100, 100, 1]], "buildings": [[1, 41, 100, 100]]},
        ],
        "economy": {
            "samples": [
                {
                    "seat": 1,
                    "tick": 0,
                    "gold": 2000,
                    "food": 50,
                    "population": 10,
                    "housing": 16,
                    "counters": {"stoneProduced": 100, "ironProduced": 20, "foodProduced": 60, "woodProduced": 120},
                },
                {
                    "seat": 1,
                    "tick": survival_tick,
                    "gold": gold_end,
                    "food": 85,
                    "population": 42,
                    "housing": 50,
                    "counters": {"stoneProduced": 480, "ironProduced": 160, "foodProduced": 240, "woodProduced": 360},
                },
            ]
        },
    }


def _http_get(host_port, path):
    conn = http.client.HTTPConnection(host_port, timeout=10)
    try:
        conn.request("GET", path, headers={"Host": host_port})
        resp = conn.getresponse()
        body = resp.read()
        headers = {k.lower(): v for k, v in resp.getheaders()}
        return resp.status, body, headers
    finally:
        conn.close()


class ReleasePackagingTests(unittest.TestCase):
    _SHARED_TEMP = None
    _BUILT_ARCHIVES = None
    _EXTRACTED_DIR = None

    @classmethod
    def setUpClass(cls):
        cls._SHARED_TEMP = tempfile.TemporaryDirectory(prefix="cml-release-pkg-", dir=_d_temp_base())
        root = Path(cls._SHARED_TEMP.name).resolve()
        dist = root / "dist"
        cls._BUILT_ARCHIVES = build_releases.build(output_dir=dist, quiet=True)
        cls._EXTRACTED_DIR = root / "standalone"
        with zipfile.ZipFile(cls._BUILT_ARCHIVES["Crusader Mod Loader - Steam.zip"]) as pack:
            pack.extractall(cls._EXTRACTED_DIR)

    @classmethod
    def tearDownClass(cls):
        if cls._SHARED_TEMP is not None:
            cls._SHARED_TEMP.cleanup()
            cls._SHARED_TEMP = None

    def test_archives_contain_all_runtime_files_and_exclude_dev_tests(self):
        expected_archives = {
            "Hard Lords.zip",
            "Captain player tool.zip",
            "Crusader Mod Loader - Steam.zip",
            "Frontier Lords.zip",
            "Captain Private Multiplayer.zip",
        }
        self.assertEqual(set(self._BUILT_ARCHIVES), expected_archives)
        for name, archive_path in self._BUILT_ARCHIVES.items():
            with self.subTest(archive=name):
                self.assertTrue(archive_path.is_file())
                with zipfile.ZipFile(archive_path) as pack:
                    self.assertIsNone(pack.testzip())

        # Steam loader and Frontier Lords archives share the exact same portable layout and bytes.
        steam_bytes = self._BUILT_ARCHIVES["Crusader Mod Loader - Steam.zip"].read_bytes()
        frontier_bytes = self._BUILT_ARCHIVES["Frontier Lords.zip"].read_bytes()
        self.assertEqual(hashlib.sha256(steam_bytes).hexdigest(), hashlib.sha256(frontier_bytes).hexdigest())

        with zipfile.ZipFile(self._BUILT_ARCHIVES["Crusader Mod Loader - Steam.zip"]) as pack:
            members = set(pack.namelist())

        required_members = {
            # ModLoader runtime & web UI
            "ModLoader/app.py",
            "ModLoader/replays.py",
            "ModLoader/skirmish.py",
            "ModLoader/manager.py",
            "ModLoader/packages.py",
            "ModLoader/lobby_sync.py",
            "ModLoader/lobby_helper.py",
            "ModLoader/LobbySync.cs",
            "ModLoader/steam_scenarios.py",
            "ModLoader/README.md",
            "ModLoader/resources/Six Keeps Steam 1600.zip",
            "ModLoader/web/index.html",
            "ModLoader/web/library.js",
            "ModLoader/web/style.css",
            "ModLoader/web/crest.svg",
            # PlayerSkirmish runtime & Replay Theater
            "Mods/PlayerSkirmish/play.py",
            "Mods/PlayerSkirmish/replay.html",
            "Mods/PlayerSkirmish/adviser.py",
            "Mods/PlayerSkirmish/Frontier.cs",
            "Mods/PlayerSkirmish/FrontierEconomy.cs",
            "Mods/PlayerSkirmish/FrontierSiege.cs",
            "Mods/PlayerSkirmish/WarRoom.cs",
            "Mods/PlayerSkirmish/FrontierTacticalRecording.cs",
            "Mods/PlayerSkirmish/Battles/Battle briefs.md",
            # CaptainDuel & shared controller sources
            "Mods/CaptainDuel/setup.py",
            "Mods/CaptainDuel/DuelWire.cs",
            "Mods/CaptainDuel/Host.cs",
            "Mods/CaptainDuel/Peer.cs",
            "Mods/MarchMarshal/Marshal.cs",
            "Mods/MarchMarshal/PeaceClock.cs",
            # LargeMaps & FrontierDefences runtime
            "Mods/LargeMaps/generate.py",
            "Mods/LargeMaps/landscapes.py",
            "Mods/LargeMaps/editor_plugin.py",
            "Mods/LargeMaps/play_wide.py",
            "Mods/LargeMaps/EditorPlugin.cs",
            "Mods/LargeMaps/TerrainDocument.cs",
            "Mods/LargeMaps/map-generator/modpage/index.html",
            "Mods/LargeMaps/map-generator/modpage/briefing.js",
            "Mods/LargeMaps/six-keeps/modpage/index.html",
            "Mods/FrontierDefences/Blueprint.cs",
            "Mods/FrontierDefences/Courtyard.cs",
            "Mods/FrontierDefences/CastlePlans.cs",
            "Mods/FrontierDefences/MatchPlan.cs",
            # Shared API & Economy/Manufacturing/Headless/Session modules
            "Shared/Battlefield.cs",
            "Shared/BepInEx_5.4.23.4.zip",
            "Shared/bepinex.py",
            "Shared/catalog.py",
            "Shared/game.py",
            "Shared/headless.py",
            "Shared/loader_session.py",
            "Shared/Game/EconomyPolicy.cs",
            "Shared/Game/EconomyPolicy.Manufacturing.cs",
            "Shared/Game/FrontierLords.cs",
            "Shared/Game/PlayerOrders.cs",
            "Shared/Offline/CustomLord.cs",
            "Shared/Offline/OfflineSimulation.cs",
            "Shared/Online/AuthenticatedLobby.cs",
            "Shared/Online/OrderBatch.cs",
            "Shared/Online/SteamLobby.cs",
            # Windows launchers
            "Crusader Mod Loader.cmd",
            "Play Skirmish.cmd",
            "Start Terra Adviser.cmd",
            "Play Six Keeps 1600.cmd",
            "Edit Six Keeps 1600.cmd",
            "Play Six Keeps 3200.cmd",
            "Host Six Keeps Co-op.cmd",
            "Join Six Keeps Co-op.cmd",
        }
        # Every PlayerSkirmish C# source and every Shared/Game C# source must be packaged.
        for folder in ("Mods/PlayerSkirmish", "Mods/CaptainDuel", "Shared/Game"):
            for src in (ROOT / folder).glob("*.cs"):
                required_members.add(src.relative_to(ROOT).as_posix())
        # Every Frontier Lord's profile, portrait, castle, and modpage must be packaged.
        for lord in FRONTIER_LORDS:
            required_members.add(f"CustomLords/{lord}/{lord}.lordjson")
            required_members.add(f"CustomLords/{lord}/modpage/index.html")
            required_members.add(f"CustomLords/{lord}/modpage/portrait.jpg")

        missing = sorted(required_members - members)
        self.assertEqual(missing, [], f"Missing required standalone members: {missing}")

        # Dev tests, release builder, bytecode caches, and scratch replays must NOT be packaged.
        forbidden = [
            m for m in members
            if m.startswith("ModLoader/test_")
            or m == "ModLoader/build_releases.py"
            or m == "Mods/PlayerSkirmish/Warden skirmish.html"
            or "__pycache__" in m.split("/")
            or m.endswith((".pyc", ".pyo"))
        ]
        self.assertEqual(forbidden, [], f"Unexpected non-runtime members packaged: {forbidden}")

        # Captain player tool archive also packages headless + manufacturing sources cleanly.
        with zipfile.ZipFile(self._BUILT_ARCHIVES["Captain player tool.zip"]) as pack:
            tool_members = set(pack.namelist())
        for rel in (
            "Play Skirmish.cmd",
            "Start Terra Adviser.cmd",
            "Mods/PlayerSkirmish/play.py",
            "Mods/PlayerSkirmish/replay.html",
            "Mods/PlayerSkirmish/adviser.py",
            "Shared/game.py",
            "Shared/headless.py",
            "Shared/Game/EconomyPolicy.cs",
            "Shared/Game/EconomyPolicy.Manufacturing.cs",
            "CustomLords/Hard Lords/The Iron Warden/The Iron Warden.lordjson",
        ):
            self.assertIn(rel, tool_members)

    def test_build_releases_can_be_imported_as_package_from_repo_root(self):
        env = dict(os.environ)
        env.pop("PYTHONPATH", None)
        proc = subprocess.run(
            [sys.executable, "-B", "-c", "import ModLoader.build_releases as br; assert callable(br.build)"],
            cwd=ROOT,
            env=env,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)

    def test_extracted_standalone_imports_and_http_startup_without_repo_checkout(self):
        extracted = self._EXTRACTED_DIR
        repo_norm = os.path.normcase(str(ROOT.resolve()))
        extracted_norm = os.path.normcase(str(extracted.resolve()))

        with ExitStack() as stack:
            work = Path(stack.enter_context(tempfile.TemporaryDirectory(prefix="cml-standalone-run-", dir=_d_temp_base()))).resolve()
            neutral_cwd = work / "cwd"
            neutral_cwd.mkdir()
            fake_game = work / "game"
            managed = fake_game / DATA / "Managed"
            plugins = fake_game / DATA / "Plugins" / "x86_64"
            managed.mkdir(parents=True)
            plugins.mkdir(parents=True)
            (fake_game / GAME_EXE).touch()
            (managed / "Assembly-CSharp.dll").touch()
            (plugins / "CrusaderDE.dll").write_bytes(b"fake-native")
            fake_profile = work / "profile"
            fake_local = work / "localappdata"
            replays_dir = fake_local / "CrusaderCaptain" / "Replays"
            replays_dir.mkdir(parents=True)
            (replays_dir / "2026-12-19_Crater Lake_Copper_aaaa1111.html").write_text(
                _wrap_replay_html(_sample_replay("a" * 32, "The Copper Rider", "The Copper Rider defeated", 9000, 420, 22)),
                encoding="utf-8",
            )
            (replays_dir / "2026-12-19_Crater Lake_Copper_bbbb2222.html").write_text(
                _wrap_replay_html(_sample_replay("b" * 32, "The Copper Rider", "The Copper Rider victorious", 12000, 1850, 38)),
                encoding="utf-8",
            )
            temp_dir = work / "tmp"
            temp_dir.mkdir()

            env = dict(os.environ)
            env.pop("PYTHONPATH", None)
            env["TEMP"] = str(temp_dir)
            env["TMP"] = str(temp_dir)
            env["LOCALAPPDATA"] = str(fake_local)
            env["CRUSADER_PROFILE_DIR"] = str(fake_profile)

            # 1. Verify standalone imports resolve exclusively inside the extracted zip directory.
            probe = (
                "import importlib, json, os, sys\n"
                "from pathlib import Path\n"
                "extracted = Path(sys.argv[1]).resolve()\n"
                "sys.path.insert(0, str(extracted / 'ModLoader'))\n"
                "modules = [\n"
                "    'packages', 'manager', 'replays', 'skirmish', 'lobby_sync', 'lobby_helper',\n"
                "    'steam_scenarios', 'app', 'Shared.game', 'Shared.headless', 'Shared.bepinex',\n"
                "    'Shared.catalog', 'Shared.loader_session', 'Mods.CaptainDuel.setup',\n"
                "    'Mods.PlayerSkirmish.play', 'Mods.PlayerSkirmish.adviser',\n"
                "    'Mods.LargeMaps.generate', 'Mods.LargeMaps.landscapes', 'Mods.LargeMaps.editor_plugin',\n"
                "]\n"
                "files = {}\n"
                "for name in modules:\n"
                "    mod = importlib.import_module(name)\n"
                "    files[name] = str(Path(mod.__file__).resolve())\n"
                "import packages\n"
                "from Shared import game as shared_game\n"
                "from Mods.CaptainDuel import setup as captain_setup\n"
                "mods, issues = packages.library()\n"
                "print(json.dumps({\n"
                "    'files': files,\n"
                "    'packages_root': str(packages.ROOT.resolve()),\n"
                "    'shared_root': str(shared_game.ROOT.resolve()),\n"
                "    'plugin_version': captain_setup.PLUGIN_VERSION,\n"
                "    'mod_keys': [m.key for m in mods],\n"
                "    'issues': issues,\n"
                "}))\n"
            )
            import_proc = subprocess.run(
                [sys.executable, "-B", "-c", probe, str(extracted)],
                cwd=neutral_cwd,
                env=env,
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(import_proc.returncode, 0, import_proc.stderr)
            info = json.loads(import_proc.stdout)
            self.assertEqual(os.path.normcase(info["packages_root"]), extracted_norm)
            self.assertEqual(os.path.normcase(info["shared_root"]), extracted_norm)
            self.assertEqual(info["plugin_version"], "2.5.0.0")
            self.assertEqual(info["issues"], [])
            self.assertIn("frontier-lords", info["mod_keys"])
            for mod_name, file_path in info["files"].items():
                norm = os.path.normcase(file_path)
                self.assertTrue(norm.startswith(extracted_norm), f"{mod_name} resolved outside extracted dir: {file_path}")
                self.assertFalse(norm.startswith(repo_norm), f"{mod_name} leaked repo checkout path: {file_path}")

            # 2. Boot the extracted ModLoader/app.py HTTP server directly and exercise live endpoints.
            proc = subprocess.Popen(
                [sys.executable, "-B", str(extracted / "ModLoader" / "app.py"), "--game", str(fake_game), "--no-browser"],
                cwd=neutral_cwd,
                env=env,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )

            def _stop_server():
                if proc.poll() is None:
                    proc.terminate()
                    try:
                        proc.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        proc.kill()
                        proc.wait(timeout=5)
                if proc.stdout:
                    proc.stdout.close()
                if proc.stderr:
                    proc.stderr.close()

            stack.callback(_stop_server)
            url = proc.stdout.readline().strip()
            if not url.startswith("http://127.0.0.1:"):
                _stop_server()
                self.fail(f"Server failed to print loopback URL; got {url!r}")
            parsed = urlsplit(url)
            host_port = parsed.netloc
            prefix = parsed.path

            # Static UI assets
            for route, needle in (
                ("", b"Crusader Mod Loader"),
                ("library.js", b"COMPARE_CHART_SPECS"),
                ("style.css", b"--gold"),
                ("crest.svg", b"<svg"),
            ):
                status, body, _ = _http_get(host_port, prefix + route)
                self.assertEqual(status, 200, route)
                self.assertIn(needle, body)

            # State & modpages
            status, body, _ = _http_get(host_port, prefix + "api/state")
            self.assertEqual(status, 200)
            state_data = json.loads(body)
            self.assertTrue(state_data["valid"])
            self.assertEqual(state_data["issues"], [])
            fl = next(m for m in state_data["mods"] if m["key"] == "frontier-lords")
            self.assertEqual(len(fl["roster"]), 4)
            for lord in fl["roster"]:
                self.assertIsNotNone(lord["page"])
                p_status, _, _ = _http_get(host_port, prefix + lord["page"])
                self.assertEqual(p_status, 200, lord["page"])

            # Skirmish options
            status, body, _ = _http_get(host_port, prefix + "api/skirmish")
            self.assertEqual(status, 200)
            skirmish_data = json.loads(body)
            self.assertEqual(skirmish_data["status"], "idle")
            self.assertEqual(skirmish_data["options"]["maps"], ["Border Patrol", "Crater Lake"])

            # Replays discovery, A/B compare, and Replay Theater rendering
            status, body, _ = _http_get(host_port, prefix + "api/replays")
            self.assertEqual(status, 200)
            replay_data = json.loads(body)
            self.assertTrue(replay_data["templateAvailable"])
            live_replays = [r for r in replay_data["replays"] if r["source"] == "live"]
            self.assertEqual(len(live_replays), 2)

            id_a, id_b = live_replays[0]["id"], live_replays[1]["id"]
            status, body, _ = _http_get(host_port, f"{prefix}api/replays/compare?a={id_a}&b={id_b}")
            self.assertEqual(status, 200)
            cmp_data = json.loads(body)
            self.assertEqual(cmp_data["metrics"], ["gold", "food", "population", "army", "recruits", "masonry"])
            for side in ("a", "b"):
                for metric in cmp_data["metrics"]:
                    self.assertTrue(cmp_data[side]["series"][metric], f"{side}.{metric} should be non-empty")

            status, html_body, headers = _http_get(host_port, prefix + live_replays[0]["watchUrl"])
            self.assertEqual(status, 200)
            self.assertIn("text/html", headers["content-type"])
            self.assertIn("default-src 'none'", headers["content-security-policy"])
            self.assertIn(b"<title>Replay Theater</title>", html_body)

    def test_extracted_captain_player_tool_runs_without_repo_checkout(self):
        with tempfile.TemporaryDirectory(prefix="cml-player-tool-", dir=_d_temp_base()) as tmp:
            work = Path(tmp).resolve()
            extracted = work / "tool"
            with zipfile.ZipFile(self._BUILT_ARCHIVES["Captain player tool.zip"]) as pack:
                pack.extractall(extracted)
            neutral_cwd = work / "cwd"
            neutral_cwd.mkdir()
            env = dict(os.environ)
            env.pop("PYTHONPATH", None)
            for script_rel in ("Mods/PlayerSkirmish/play.py", "Mods/PlayerSkirmish/adviser.py"):
                with self.subTest(script=script_rel):
                    proc = subprocess.run(
                        [sys.executable, "-B", str(extracted / script_rel), "--help"],
                        cwd=neutral_cwd,
                        env=env,
                        capture_output=True,
                        text=True,
                        check=False,
                    )
                    self.assertEqual(proc.returncode, 0, proc.stderr)
                    self.assertIn("usage:", proc.stdout.lower())

    @unittest.skipUnless(os.name == "nt", "Windows .NET compiler check requires Windows")
    def test_extracted_standalone_compiles_verified_250_controller(self):
        source = find_game(extra_managed=captain.EXTRA_MANAGED) / DATA
        if not (source / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        extracted = self._EXTRACTED_DIR
        with tempfile.TemporaryDirectory(prefix="cml-standalone-build-", dir=_d_temp_base()) as tmp:
            work = Path(tmp).resolve()
            env = dict(os.environ)
            env.pop("PYTHONPATH", None)
            env["TEMP"] = str(work)
            env["TMP"] = str(work)
            out_file = work / "result.json"
            script = (
                "import json, sys\n"
                "from pathlib import Path\n"
                "extracted = Path(sys.argv[1]).resolve()\n"
                "source_data = Path(sys.argv[2]).resolve()\n"
                "stage = Path(sys.argv[3]).resolve()\n"
                "out_file = Path(sys.argv[4]).resolve()\n"
                "sys.path.insert(0, str(extracted / 'ModLoader'))\n"
                "import manager\n"
                "from Mods.CaptainDuel import setup as captain\n"
                "from Shared.bepinex import get_loader\n"
                "files = dict(get_loader())\n"
                "captain.build(source_data, files, stage)\n"
                "out = {\n"
                "    'plugin_version': captain.PLUGIN_VERSION,\n"
                "    'dll_ver': list(manager.file_version(stage / 'CaptainDuel.dll')),\n"
                "    'exe_ver': list(manager.file_version(stage / 'CaptainPeer.exe')),\n"
                "    'dll_verified': manager._is_verified_controller_file('captainduel.dll', (stage / 'CaptainDuel.dll').read_bytes()),\n"
                "    'exe_verified': manager._is_verified_controller_file('captainpeer.exe', (stage / 'CaptainPeer.exe').read_bytes()),\n"
                "    'adviser_verified': manager._is_verified_controller_file('adviser.py', files['game', 'BepInEx/plugins/CaptainDuel/adviser.py']),\n"
                "    'replay_verified': manager._is_verified_controller_file('replay.html', files['game', 'BepInEx/plugins/CaptainDuel/replay.html']),\n"
                "}\n"
                "out_file.write_text(json.dumps(out), encoding='utf-8')\n"
            )
            stage = work / "stage"
            stage.mkdir()
            proc = subprocess.run(
                [sys.executable, "-B", "-c", script, str(extracted), str(source), str(stage), str(out_file)],
                cwd=work,
                env=env,
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(proc.returncode, 0, proc.stderr or proc.stdout)
            result = json.loads(out_file.read_text(encoding="utf-8"))
            self.assertEqual(result["plugin_version"], "2.5.0.0")
            self.assertEqual(result["dll_ver"], [2, 5, 0, 0])
            self.assertEqual(result["exe_ver"], [2, 5, 0, 0])
            self.assertTrue(result["dll_verified"])
            self.assertTrue(result["exe_verified"])
            self.assertTrue(result["adviser_verified"])
            self.assertTrue(result["replay_verified"])


if __name__ == "__main__":
    unittest.main()
