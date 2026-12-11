"""Run from the checkout root with py -3 -B -m unittest discover -s Tests -v."""
import ast
import io
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Shared.catalog import custom_lords, lord_files, map_files
from Shared import game as shared_game
from Shared.game import GAME_NAME, MANAGED, NO_WINDOW, ROOT, api_sources, find_game, framework_dir


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result


class GameApiTest(unittest.TestCase):
    def test_catalog_preserves_map_sources_and_grouped_lords(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            game, profile = root / "game", root / "profile"
            for folder in (game / (GAME_NAME + "_Data") / "StreamingAssets/Maps", profile / "Maps"):
                folder.mkdir(parents=True)
                (folder / "Border Patrol.map").touch()
            self.assertEqual([m.source for m in map_files(game, profile)], ["stock", "user"])
            lord = root / "CustomLords/Group/Example"
            lord.mkdir(parents=True)
            (lord / "Example.lordjson").write_text('{"lord":{"strength":4}}', encoding="utf-8-sig")
            (lord / "Keep.aivjson").touch()
            asset, = custom_lords(root / "CustomLords")
            self.assertEqual(asset.read_profile(), {"strength": 4})
            self.assertEqual(asset.castles, (lord / "Keep.aivjson",))
            (lord / "Duplicate.lordjson").touch()
            with self.assertRaises(ValueError):
                lord_files(lord)

    def test_no_window_helper_and_zero_flash_subprocess_sweep(self):
        expected_flag = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        self.assertEqual(shared_game.NO_WINDOW, expected_flag)
        if os.name == "nt":
            self.assertEqual(shared_game.NO_WINDOW, subprocess.CREATE_NO_WINDOW)
            self.assertNotEqual(shared_game.NO_WINDOW, 0)

        swept_files = [
            "Mods/PlayerSkirmish/adviser.py",
            "Mods/PlayerSkirmish/play.py",
            "Mods/CaptainDuel/setup.py",
            "Mods/LargeMaps/editor_plugin.py",
            "Mods/LargeMaps/play_wide.py",
            "Mods/LargeMaps/probe.py",
            "Mods/LargeMaps/steam_build.py",
            "Mods/LargeMaps/twinwall_build.py",
            "Mods/LargeMaps/check_coop.py",
            "Mods/MarchMarshal/marshal.py",
            "Tests/compile_castle_layers.py",
            "Tests/FrontierMatchProbe.py",
        ]
        for rel in swept_files:
            path = ROOT / rel
            tree = ast.parse(path.read_text(encoding="utf-8"), filename=str(path))
            calls = []
            for node in ast.walk(tree):
                if (isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute)
                        and isinstance(node.func.value, ast.Name) and node.func.value.id == "subprocess"
                        and node.func.attr in ("run", "Popen")):
                    calls.append(node)
            self.assertTrue(calls, f"Expected subprocess call(s) in {rel}")
            for call in calls:
                kw = next((k for k in call.keywords if k.arg == "creationflags"), None)
                self.assertIsNotNone(kw, f"{rel}:{call.lineno} subprocess.{call.func.attr} missing creationflags")
                names = {n.id for n in ast.walk(kw.value) if isinstance(n, ast.Name)}
                self.assertIn("NO_WINDOW", names, f"{rel}:{call.lineno} creationflags must use NO_WINDOW")
                kw_names = {k.arg for k in call.keywords if k.arg is not None}
                has_hidden_stdio = any(
                    k.arg is None and "hidden_stdio" in {n.id for n in ast.walk(k.value) if isinstance(n, ast.Name)}
                    for k in call.keywords
                )
                routes_streams = (
                    "capture_output" in kw_names
                    or ("stdout" in kw_names and "stderr" in kw_names)
                    or has_hidden_stdio
                )
                self.assertTrue(
                    routes_streams,
                    f"{rel}:{call.lineno} subprocess.{call.func.attr} must route stdout/stderr alongside CREATE_NO_WINDOW",
                )

    def test_hidden_stdio_preserves_nested_piped_stdout_and_stderr(self):
        launcher = (
            "import subprocess, sys; "
            f"sys.path.insert(0, {str(ROOT)!r}); "
            "from Shared.game import NO_WINDOW, hidden_stdio; "
            "r = subprocess.run([sys.executable, '-c', "
            "'import sys; print(\"CHILD_STDOUT_DIAG\"); print(\"CHILD_STDERR_DIAG\", file=sys.stderr)'], "
            "creationflags=NO_WINDOW, **hidden_stdio()); "
            "sys.exit(r.returncode)"
        )
        separate = subprocess.run(
            [sys.executable, "-B", "-c", launcher],
            capture_output=True, text=True, creationflags=NO_WINDOW,
        )
        self.assertEqual(separate.returncode, 0)
        self.assertIn("CHILD_STDOUT_DIAG", separate.stdout)
        self.assertIn("CHILD_STDERR_DIAG", separate.stderr)

        merged = subprocess.run(
            [sys.executable, "-B", "-c", launcher],
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, creationflags=NO_WINDOW,
        )
        self.assertEqual(merged.returncode, 0)
        self.assertIn("CHILD_STDOUT_DIAG", merged.stdout)
        self.assertIn("CHILD_STDERR_DIAG", merged.stdout)

        with mock.patch.object(sys, "stdout", None), mock.patch.object(sys, "stderr", io.StringIO()):
            routed = shared_game.hidden_stdio()
            self.assertEqual(routed, {"stdout": subprocess.DEVNULL, "stderr": subprocess.DEVNULL})

        if os.name == "nt" and (framework_dir() / "csc.exe").is_file():
            with tempfile.TemporaryDirectory(prefix="play-wide-pipe-") as temp:
                work = Path(temp)
                src = work / "FakeWide.cs"
                exe = work / "FakeWide.exe"
                src.write_text(
                    'using System; class P { static void Main() { '
                    'Console.WriteLine("WIDE_PIPE_OUT"); Console.Error.WriteLine("WIDE_PIPE_ERR"); } }\n',
                    encoding="utf-8",
                )
                _run([str(framework_dir() / "csc.exe"), "/nologo", "/out:" + str(exe), str(src)])
                game_dir = work / "game"
                (game_dir / (GAME_NAME + "_Data")).mkdir(parents=True)
                out_dir = work / "out"
                map_dir = out_dir / "1600/42"
                map_dir.mkdir(parents=True)
                (map_dir / "six-keeps.map").write_bytes(b"map")
                driver = (
                    "from pathlib import Path\n"
                    "from types import SimpleNamespace\n"
                    "from unittest import mock\n"
                    "import sys\n"
                    f"sys.path.insert(0, {str(ROOT)!r})\n"
                    f"sys.path.insert(0, {str(ROOT / 'Mods/LargeMaps')!r})\n"
                    "import play_wide\n"
                    "args = SimpleNamespace(seed=42, landscape='classic', size=1600, "
                    f"game=Path({str(game_dir)!r}), output=Path({str(out_dir)!r}), "
                    "prepare=False, check=False, opening=True, edit=False, edit_check=False, "
                    "host=False, join=None, port=37842, bind='127.0.0.1', resume=False, coop_check=False)\n"
                    f"with mock.patch.object(play_wide, 'compile_engine', return_value=Path({str(exe)!r})), "
                    "mock.patch.object(play_wide, 'prepare_lords'), "
                    "mock.patch.object(play_wide, 'write_plan'):\n"
                    "    play_wide.play(args)\n"
                )
                piped = subprocess.run(
                    [sys.executable, "-B", "-c", driver],
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, creationflags=NO_WINDOW,
                )
                self.assertEqual(piped.returncode, 0, piped.stdout)
                self.assertIn("WIDE_PIPE_OUT", piped.stdout)
                self.assertIn("WIDE_PIPE_ERR", piped.stdout)

    def test_find_game_prioritizes_steam_registry_and_vdf_over_legacy_fallback(self):
        def make_install(library):
            game_dir = library / "steamapps/common" / GAME_NAME
            (game_dir / (GAME_NAME + "_Data") / "Managed").mkdir(parents=True, exist_ok=True)
            (game_dir / (GAME_NAME + ".exe")).write_bytes(b"")
            (game_dir / (GAME_NAME + "_Data") / "Managed/Assembly-CSharp.dll").write_bytes(b"")
            return game_dir

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            steam_root = root / "Steam"
            vdf_library = root / "ExtraLibrary"
            default_steam = root / "DefaultSteam"
            legacy_library = root / "LegacyF"
            missing_legacy = root / "MissingF"

            (steam_root / "steamapps").mkdir(parents=True)
            escaped = str(vdf_library).replace("\\", "\\\\")
            (steam_root / "steamapps/libraryfolders.vdf").write_text(
                f'"libraryfolders"\n{{\n  "0"\n  {{\n    "path" "{escaped}"\n  }}\n}}\n',
                encoding="utf-8",
            )
            expected_vdf = make_install(vdf_library)
            expected_legacy = make_install(legacy_library)

            # 1. Steam registry + libraryfolders.vdf takes precedence over legacy F: fallback.
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_root]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_vdf)

            # 2. Direct Steam registry root also takes precedence over legacy fallback.
            expected_steam = make_install(steam_root)
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_root]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_steam)

            # 3. Invalid UTF-8 in default-root or registry manifest must not break discovery.
            corrupt_default = root / "CorruptDefaultSteam"
            (corrupt_default / "steamapps").mkdir(parents=True)
            (corrupt_default / "steamapps/libraryfolders.vdf").write_bytes(b"\xff\xfe\x80\x81")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_root]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=corrupt_default), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), expected_steam)

            corrupt_registry = root / "CorruptRegistrySteam"
            (corrupt_registry / "steamapps").mkdir(parents=True)
            (corrupt_registry / "steamapps/libraryfolders.vdf").write_bytes(b"\xff\xfe\x80\x81")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[corrupt_registry]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=corrupt_default), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            # 4. Incomplete registry install (data dir only, or exe without managed assembly) is skipped.
            incomplete_data_only = root / "IncompleteDataOnly"
            (incomplete_data_only / "steamapps/common" / GAME_NAME / (GAME_NAME + "_Data")).mkdir(parents=True)
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_data_only]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            incomplete_no_managed = root / "IncompleteNoManaged"
            bad_game = incomplete_no_managed / "steamapps/common" / GAME_NAME
            (bad_game / (GAME_NAME + "_Data")).mkdir(parents=True)
            (bad_game / (GAME_NAME + ".exe")).write_bytes(b"")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_no_managed]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            # 5. Legacy fallback is still used if present and Steam registry lacks the game.
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            # 6. Missing legacy fallback does not fail or assume F: on other PCs.
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), default_steam / "steamapps/common" / GAME_NAME)

            # 7. Registry root without installed game returns registry default path, not F:.
            empty_steam = root / "EmptySteam"
            empty_steam.mkdir()
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[empty_steam]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), empty_steam / "steamapps/common" / GAME_NAME)

            # 8. OSError on inaccessible/unready legacy drive does not crash find_game().
            class BrokenPath(type(Path())):
                def is_dir(self):
                    raise OSError("Device not ready")

            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", BrokenPath(missing_legacy)):
                self.assertEqual(shared_game.find_game(), default_steam / "steamapps/common" / GAME_NAME)

            # 9. Exercise Windows registry discovery end-to-end when running on Windows.
            if os.name == "nt":
                import winreg
                fake_key = mock.MagicMock()
                fake_key.__enter__.return_value = fake_key

                def fake_open(hive, subkey):
                    if hive == winreg.HKEY_CURRENT_USER and subkey == r"Software\Valve\Steam":
                        return fake_key
                    raise OSError("missing key")

                with mock.patch.object(winreg, "OpenKey", side_effect=fake_open), \
                        mock.patch.object(winreg, "QueryValueEx", return_value=(str(steam_root), 1)), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                    self.assertEqual(shared_game.find_game(), expected_steam)

    def test_independent_native_consumer(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        fw = framework_dir()
        with tempfile.TemporaryDirectory(prefix="game-api-probe-") as temp:
            work = Path(temp)
            exe = work / "GameApiProbe.exe"
            refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
            sources = api_sources(offline=True, online=True) + [Path(__file__).with_name("GameApiProbe.cs")]
            sources += [path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs"]
            sources.append(Path(__file__).with_name("AllyReliefProbe.cs"))
            _run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)]
                 + ["/r:" + str(p) for p in refs] + [str(p) for p in sources])
            _run([str(exe), str(data), str(work), str(ROOT / "CustomLords/Hard Lords/The Iron Warden")],
                 cwd=work, timeout=120)
            recruit_work = work / "recruit"
            recruit_work.mkdir()
            _run([str(exe), str(data), str(recruit_work), str(ROOT / "CustomLords/Hard Lords/The Iron Warden"), "recruit"],
                 cwd=recruit_work, timeout=120)
