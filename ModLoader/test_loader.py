"""Run on Windows with: py -3 -B -m unittest discover -s ModLoader."""
from contextlib import ExitStack
import ctypes
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
import uuid
import zipfile

import manager
import steam_scenarios
from manager import captain, DATA, GAME_EXE, Installation, find_game, import_mod, running_process_paths
from packages import ROOT, FRONTIER_LORDS, RETIRED_LORDS, builtins, frontier_lords, library, lord_folder, package
from Shared import game as shared_game
from Shared.bepinex import get_loader


class LoaderTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="crusader-loader-test-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.game = self.root / "game"
        managed = self.game / DATA / "Managed"
        managed.mkdir(parents=True)
        (managed / "Assembly-CSharp.dll").touch()
        (self.game / GAME_EXE).touch()
        self.install = Installation(self.game, self.root / "profile")
        mods = {mod.key: mod for mod in builtins()}
        self.captain = frontier_lords(ROOT / "CustomLords")
        self.terrain = mods["terrain"]
        self.lords = lord_folder(ROOT / "CustomLords/Hard Lords", hard_lords=True)
        # The live process check is tested separately. All writes use the fake install.
        guard = mock.patch("manager.require_closed")
        guard.start()
        self.addCleanup(guard.stop)

    def frontier_runtime(self):
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(find_game() / DATA / "Plugins/x86_64/CrusaderDE.dll", native)

        current_payload = ("Frontier " + captain.PLUGIN_VERSION).encode()
        def build(data, files, stage):
            for name in self.captain.units[-1].files:
                files["game", "BepInEx/plugins/CaptainDuel/" + name] = current_payload
        compiler = mock.patch("manager.captain.build", side_effect=build)
        compiler.start()
        self.addCleanup(compiler.stop)
        version = mock.patch("manager.file_version", side_effect=lambda p:
                             tuple(map(int, captain.PLUGIN_VERSION.split("."))) if p.read_bytes() == current_payload else (1, 0, 0, 0))
        version.start()
        self.addCleanup(version.stop)

    def test_frontier_retires_legacy_copies_preserving_scenarios_and_other_mods(self):
        self.frontier_runtime()
        roots = [self.install.profile / "CustomLords" / name for name in RETIRED_LORDS]
        roots.append(self.install.profile / "CustomLords/Backup copy")
        for folder in roots:
            folder.mkdir(parents=True)
            name = folder.name if folder.name in RETIRED_LORDS else "The Captain - Local Duel"
            (folder / (name + ".lordjson")).write_bytes(b"edited profile")
            (folder / "my castle.aivjson").write_bytes(b"edited castle")
        other = self.install.profile / "CustomLords/Unrelated/Friendly.lordjson"
        other.parent.mkdir(parents=True)
        other.write_bytes(b"unrelated")
        mixed = other.parent / "The Sapper.lordjson"
        mixed.write_bytes(b"legacy in a shared folder")
        plugins = self.game / "BepInEx/plugins"
        for path in ("CML-March Marshal Controller/MarchMarshal.dll", "CML-March Marshal Controller/MarchMarshalPeer.exe",
                     "FrontierDefences/FrontierDefences.dll", "FrontierDefences/CastleSurvey.exe",
                     "SixKeepsSteam/runtime.bin", "Other.dll", "CaptainDuel/CaptainDuel.dll"):
            target = plugins / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(b"original")
        self.install.change(self.captain, True)
        self.assertEqual(self.install.status(self.captain), "Enabled")
        self.assertTrue(all(not folder.exists() for folder in roots))
        backups = self.install.profile / ".crusader-mod-loader/frontier-migrations"
        self.assertEqual(len(list(backups.rglob("my castle.aivjson"))), len(roots))
        self.assertEqual(other.read_bytes(), b"unrelated")
        self.assertFalse(mixed.exists())
        self.assertEqual((plugins / "SixKeepsSteam/runtime.bin").read_bytes(), b"original")
        self.assertEqual((plugins / "Other.dll").read_bytes(), b"original")
        self.assertFalse((plugins / "CML-March Marshal Controller/MarchMarshal.dll").exists())
        old, = (self.game / ".crusader-mod-loader/frontier-migrations").rglob("CaptainDuel.dll")
        self.assertEqual(old.read_bytes(), b"original")
        self.install.change(self.captain, False)
        self.assertEqual(self.install.status(self.captain), "Disabled")

    def test_frontier_updates_existing_direct_steam_launch_offer(self):
        from lobby_sync import BRIDGE, SYNC
        self.frontier_runtime()
        bridge = self.game / "BepInEx/plugins" / BRIDGE
        bridge.parent.mkdir(parents=True, exist_ok=True)
        bridge.write_bytes(b"installed bridge")
        lobby = self.game / SYNC
        lobby.mkdir(parents=True)
        (lobby / "offer.txt").write_text("Previously active: The March Marshal")
        self.install.change(self.captain, True)
        offer = (lobby / "offer.txt").read_text()
        for folder in self.captain.roster:
            self.assertIn(folder.name, offer)
        self.assertNotIn("The March Marshal", offer)
        old_pack = (lobby / "out.zip").read_bytes()
        rename = Path.rename
        def fail_offer(src, dest):
            if src.name == "offer.txt" and src.parent.name == "new":
                raise OSError("offer is locked")
            return rename(src, dest)
        with mock.patch.object(Path, "rename", fail_offer), self.assertRaises(OSError):
            self.install.change(self.captain, False)
        self.assertEqual(self.install.status(self.captain), "Enabled")
        self.assertEqual((lobby / "out.zip").read_bytes(), old_pack)
        self.assertEqual((lobby / "offer.txt").read_text(), offer)

    def test_frontier_failure_restores_retired_profiles_old_binary_and_missing_units(self):
        self.frontier_runtime()
        legacy = self.install.profile / "CustomLords/The March Marshal"
        legacy.mkdir(parents=True)
        (legacy / "The March Marshal.lordjson").write_bytes(b"edited")
        runtime, _ = self.install.paths(self.captain, self.captain.units[-1])
        runtime.mkdir(parents=True)
        (runtime / "CaptainDuel.dll").write_bytes(b"old")
        rename = Path.rename

        def locked(src, dest):
            if dest == runtime / "CaptainPeer.exe":
                raise PermissionError("locked")
            return rename(src, dest)

        with mock.patch.object(Path, "rename", locked), self.assertRaises(PermissionError):
            self.install.change(self.captain, True)
        self.assertEqual((legacy / "The March Marshal.lordjson").read_bytes(), b"edited")
        self.assertEqual((runtime / "CaptainDuel.dll").read_bytes(), b"old")
        self.assertFalse((runtime / "CaptainPeer.exe").exists())
        for unit in self.captain.units[:-1]:
            self.assertTrue(all(not p.exists() for p in self.install.paths(self.captain, unit)))
        self.install.change(self.captain, True)
        self.assertEqual(self.install.status(self.captain), "Enabled")

    def test_frontier_pack_keeps_legacy_files_receipts_and_guides(self):
        mods, issues = library()
        self.assertFalse(issues)
        pack, = [mod for mod in mods if mod.key == "frontier-lords"]
        self.frontier_runtime()
        self.assertEqual([u.name for u in pack.units[:-1]], list(FRONTIER_LORDS))
        self.assertNotIn("hard-lords", [mod.key for mod in mods])
        first, second = [lord_folder(folder) for folder in pack.roster[:2]]
        self.install.change(first, True)
        self.install.change(second, True)
        self.install.change(second, False)
        self.install.receipt(first, 0).unlink()  # Early manual installs had no loader receipt.
        old_active, _ = self.install.paths(first, first.units[0])
        _, old_parked = self.install.paths(second, second.units[0])
        edited = next(old_parked.glob("*.aivjson"))
        edited.write_bytes(b"edited castle")
        self.assertEqual(self.install.status(pack), "Mixed")
        self.install.change(pack, True)
        self.assertEqual(self.install.status(pack), "Enabled")
        self.assertTrue(old_active.is_dir())
        self.assertEqual((self.install.paths(second, second.units[0])[0] / edited.name).read_bytes(), b"edited castle")
        self.install.change(pack, False)
        self.assertEqual(self.install.status(pack), "Disabled")
        self.assertEqual(edited.read_bytes(), b"edited castle")
        self.assertFalse((old_parked / "modpage").exists())
        self.assertTrue(self.install.receipt(second, 0).is_file())

    def test_frontier_restores_an_edited_profile_from_an_older_imported_pack(self):
        self.frontier_runtime()
        unit = self.captain.units[0]
        previous = self.install.profile / ".crusader-mod-loader/disabled/import-old-pack" / unit.name
        previous.mkdir(parents=True)
        edited = next(name for name in unit.files if name.endswith(".aivjson"))
        (previous / edited).write_bytes(b"imported pack edits")
        self.install.change(self.captain, True)
        active, parked = self.install.paths(self.captain, unit)
        self.assertEqual((active / edited).read_bytes(), b"imported pack edits")
        self.assertFalse(previous.exists())
        self.install.change(self.captain, False)
        self.assertEqual((parked / edited).read_bytes(), b"imported pack edits")

    def test_existing_lords_restore_edits_and_ignore_other_lords(self):
        self.install.change(self.lords, True)
        live, parked = self.install.paths(self.lords, self.lords.units[0])
        original = live / self.lords.units[0].files[0]
        original.write_bytes(b"player edits")
        (live / "additional castle.aivjson").write_bytes(b"new layout")
        other = live.parent / "My New Lord"
        other.mkdir()
        self.install.change(self.lords, False)
        self.assertEqual(self.install.status(self.lords), "Disabled")
        self.assertEqual((parked / original.name).read_bytes(), b"player edits")
        self.assertTrue(other.is_dir())
        self.install.change(self.lords, True)
        self.assertEqual(original.read_bytes(), b"player edits")
        self.assertEqual((live / "additional castle.aivjson").read_bytes(), b"new layout")

    def test_partial_toggle_rolls_back_and_can_retry(self):
        self.install.change(self.lords, True)
        rename = Path.rename
        second, _ = self.install.paths(self.lords, self.lords.units[1])

        def locked(path, destination):
            if path == second:
                raise PermissionError("file in use")
            return rename(path, destination)

        with mock.patch.object(Path, "rename", locked):
            with self.assertRaises(PermissionError):
                self.install.change(self.lords, False)
        self.assertEqual(self.install.status(self.lords), "Enabled")
        self.install.change(self.lords, False)
        self.assertEqual(self.install.status(self.lords), "Disabled")

    def test_incomplete_install_is_preserved(self):
        active, _ = self.install.paths(self.lords, self.lords.units[0])
        active.mkdir(parents=True)
        file = active / "custom.lordjson"
        file.write_bytes(b"user")
        with self.assertRaisesRegex(ValueError, "missing files"):
            self.install.change(self.lords, True)
        self.assertEqual(file.read_bytes(), b"user")
        self.assertEqual(self.install.status(self.lords), "Incomplete")

    def test_import_wrapped_plugin_and_conflicting_dll(self):
        archive = self.root / "My Mod.zip"
        with zipfile.ZipFile(archive, "w") as out:
            out.writestr("BepInEx/plugins/MyMod/main.dll", b"test assembly")
            out.writestr("BepInEx/plugins/MyMod/data/config.json", b"{}")
            out.writestr("README.md", b"package notes")
        folder = self.root / "Mods"
        key = import_mod(archive, folder)
        self.assertEqual(import_mod(archive, folder), key)
        mods, issues = library(folder)
        self.assertFalse(issues)
        mod = next(m for m in mods if m.key == key)
        self.install.change(mod, True)
        active, parked = self.install.paths(mod, mod.units[0])
        self.assertEqual((active / "MyMod/data/config.json").read_bytes(), b"{}")
        self.assertTrue((self.game / "BepInEx/core/BepInEx.dll").is_file())
        self.assertFalse((active / "README.md").exists())
        self.install.change(mod, False)
        self.assertTrue((parked / "MyMod/main.dll").is_file())
        dupe = self.game / "BepInEx/plugins/main.dll"
        dupe.write_bytes(b"other")
        with self.assertRaisesRegex(ValueError, "same name"):
            self.install.change(mod, True)
        self.assertEqual(self.install.status(mod), "Disabled")
        self.assertEqual(dupe.read_bytes(), b"other")

    def test_imported_lord_cannot_take_over_existing_lord(self):
        archive = self.root / "My Lord.zip"
        with zipfile.ZipFile(archive, "w") as out:
            out.writestr("My Lord/My Lord.lordjson", b"new lord")
        mod = package(archive)
        active, parked = self.install.paths(mod, mod.units[0])
        active.mkdir(parents=True)
        existing = active / "My Lord.lordjson"
        existing.write_bytes(b"older lord")
        self.assertEqual(self.install.status(mod), "Conflict")
        for enable in (False, True):
            with self.assertRaisesRegex(ValueError, "unmanaged"):
                self.install.change(mod, enable)
        self.assertEqual(existing.read_bytes(), b"older lord")
        self.assertFalse(parked.exists())

    def test_import_does_not_extract_paths_or_run_installer(self):
        for name in ("../escaped.dll", "CON.dll", "folder/../../escaped.dll", "disk:extra.dll"):
            with self.subTest(name=name):
                archive = self.root / "Unsafe.zip"
                with zipfile.ZipFile(archive, "w") as out:
                    out.writestr(name, b"test")
                with self.assertRaises(ValueError):
                    package(archive)
        # zipfile normalizes Windows separators when writing, so create a raw
        # backslash member in both ZIP headers to exercise the reader.
        with zipfile.ZipFile(archive, "w") as out:
            out.writestr("test/bad.dll", b"test")
        archive.write_bytes(archive.read_bytes().replace(b"test/bad.dll", b"test\\bad.dll"))
        with self.assertRaises(ValueError):
            package(archive)
        with zipfile.ZipFile(archive, "w") as out:
            out.writestr("Install Captain Duel.cmd", b"exit 0")
        with self.assertRaisesRegex(ValueError, "No plugin DLL"):
            package(archive)

    def test_editable_lord_folder_is_discovered_and_installs_its_source(self):
        sources = self.root / "CustomLords"
        lord = sources / "The Marshal"
        lord.mkdir(parents=True)
        (lord / "The Marshal.lordjson").write_bytes(b'{"strength":4}')
        (lord / "Castle.aivjson").write_bytes(b"{}")
        mods, issues = library(self.root / "Mods", sources)
        self.assertEqual(issues, [])
        mod = next(m for m in mods if m.title == "The Marshal")
        self.install.change(mod, True)
        active, _ = self.install.paths(mod, mod.units[0])
        self.assertEqual((active / "The Marshal.lordjson").read_bytes(), b'{"strength":4}')
        self.assertEqual(self.install.status(mod), "Enabled")
        self.install.change(mod, False)
        self.assertTrue((lord / "The Marshal.lordjson").is_file())

    def test_unknown_runtime_preserved(self):
        mod_file = self.root / "Sample.dll"
        mod_file.write_bytes(b"standalone")
        mod = package(mod_file)
        runtime = self.game / "winhttp.dll"
        runtime.write_bytes(b"other proxy")
        with self.assertRaisesRegex(ValueError, "existing BepInEx"):
            self.install.change(mod, True)
        self.assertEqual(runtime.read_bytes(), b"other proxy")
        self.assertEqual(self.install.status(mod), "Available")
        self.assertFalse((self.game / "BepInEx").exists())

    def test_both_project_plugins_against_installed_assemblies(self):
        source = find_game() / DATA
        if not (source / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        # Copy references only. No test writes to or launches the Steam installation.
        shutil.copytree(source / "Managed", self.game / DATA / "Managed", dirs_exist_ok=True)
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True)
        shutil.copyfile(source / "Plugins/x86_64/CrusaderDE.dll", native)
        self.install.change(self.terrain, True)
        self.install.change(self.captain, True)
        for mod in (self.captain, self.terrain):
            self.assertEqual(self.install.status(mod), "Enabled")
            unit = next(u for u in mod.units if u.area == "game")
            live, _ = self.install.paths(mod, unit)
            dll = live / "CaptainDuel.dll" if live.is_dir() else live
            binary = dll.read_bytes()
            self.assertTrue(binary.startswith(b"MZ"))
            self.install.change(mod, False)
            self.assertFalse(dll.exists())
            self.install.change(mod, True)
            self.assertEqual(dll.read_bytes(), binary)
        self.assertTrue((self.game / "winhttp.dll").is_file())

    _STOCK_CONTROLLER_CACHE = None

    def _copy_managed_refs(self):
        source = find_game() / DATA
        if not (source / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source / "Plugins/x86_64/CrusaderDE.dll", native)
        shutil.copytree(source / "Managed", self.game / DATA / "Managed", dirs_exist_ok=True)

    @classmethod
    def _stock_controller_bytes(cls):
        if cls._STOCK_CONTROLLER_CACHE is None:
            source = find_game() / DATA
            if not (source / "Managed/Assembly-CSharp.dll").is_file():
                return None
            files = dict(get_loader())
            with tempfile.TemporaryDirectory(prefix="stock-ctrl-") as stage:
                captain.build(source, files, Path(stage))
            cls._STOCK_CONTROLLER_CACHE = {
                name: files["game", "BepInEx/plugins/CaptainDuel/" + name]
                for name in captain.PLUGIN_FILES
            }
        return cls._STOCK_CONTROLLER_CACHE

    def _alternating_stock_builder(self, stock_a, stock_b):
        runtime, disabled = self.install.paths(self.captain, self.captain.units[-1])

        def build(_data, files, _stage):
            existing = None
            for folder in (runtime, disabled):
                candidate = folder / "CaptainDuel.dll"
                if candidate.is_file():
                    existing = candidate.read_bytes()
                    break
            chosen = stock_b if existing == stock_a["CaptainDuel.dll"] else stock_a
            for name, payload in chosen.items():
                files["game", "BepInEx/plugins/CaptainDuel/" + name] = payload

        return build

    @staticmethod
    def _copy_frontier_sources(dest_root, *, lf=False, crlf=False):
        for rel_dir in ("Mods/CaptainDuel", "Mods/PlayerSkirmish", "Mods/MarchMarshal", "Shared", "Shared/Game", "Shared/Online"):
            src_dir = ROOT / rel_dir
            for src in src_dir.iterdir():
                if src.is_file() and src.suffix.lower() in {".cs", ".py", ".html"}:
                    dest = dest_root / rel_dir / src.name
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    raw = src.read_bytes()
                    if lf:
                        raw = raw.replace(b"\r\n", b"\n")
                    elif crlf:
                        raw = raw.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
                    dest.write_bytes(raw)

    def test_prune_frontier_migrations_bounds_backups_and_preserves_user_edits(self):
        stock_ctrl = self._stock_controller_bytes()
        if stock_ctrl is None:
            self.skipTest("Crusader DE game assemblies are unavailable")

        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        profile_migrations = self.install.profile / ".crusader-mod-loader/frontier-migrations"

        ids = [f"{i:032x}" for i in range(1, 9)]
        with steam_scenarios.Release() as release:
            marshal_lord = release.archive.read("profile/CustomLords/The March Marshal/The March Marshal.lordjson")
            marshal_castle = release.archive.read("profile/CustomLords/The March Marshal/March Gate.aivjson")
            iron_lord = release.archive.read("profile/CustomLords/The Iron Warden/The Iron Warden.lordjson")
            iron_castle = release.archive.read("profile/CustomLords/The Iron Warden/Iron Gate.aivjson")
            iron_avatar = release.archive.read("profile/CustomLords/The Iron Warden/avatar.png")
            kestrel_avatar = release.archive.read("profile/CustomLords/The Kestrel/avatar.png")

        verified_dll_bytes = stock_ctrl["CaptainDuel.dll"]
        verified_exe_bytes = stock_ctrl["CaptainPeer.exe"]
        self.assertIn(
            manager._normalized_cli_assembly_sha256(verified_dll_bytes),
            manager.VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES["captainduel.dll"],
        )
        self.assertIn(
            manager._normalized_cli_assembly_sha256(verified_exe_bytes),
            manager.VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES["captainpeer.exe"],
        )
        stock_adviser_raw = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
        stock_replay_raw = (ROOT / "Mods/PlayerSkirmish/replay.html").read_bytes()
        stock_adviser_lf = stock_adviser_raw.replace(b"\r\n", b"\n")
        stock_replay_lf = stock_replay_raw.replace(b"\r\n", b"\n")
        stock_adviser_crlf = stock_adviser_lf.replace(b"\n", b"\r\n")
        stock_replay_crlf = stock_replay_lf.replace(b"\n", b"\r\n")

        for index, tx_id in enumerate(ids):
            stamp = 1_700_000_000 + index * 100
            # Alternate active/parked layouts AND CRLF/LF static release assets on completed migrations.
            if index % 2 == 0:
                g_dir = game_migrations / tx_id / "BepInEx/plugins/CaptainDuel"
                adviser_data, replay_data = stock_adviser_crlf, stock_replay_crlf
            else:
                g_dir = game_migrations / tx_id / ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel"
                adviser_data, replay_data = stock_adviser_lf, stock_replay_lf
            g_dir.mkdir(parents=True)
            (g_dir / "CaptainDuel.dll").write_bytes(verified_dll_bytes)
            (g_dir / "CaptainPeer.exe").write_bytes(verified_exe_bytes)
            (g_dir / "adviser.py").write_bytes(adviser_data)
            (g_dir / "replay.html").write_bytes(replay_data)
            (game_migrations / tx_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
            os.utime(game_migrations / tx_id, (stamp, stamp))

            # Complete unmodified Six Keeps release retired lord folder with completion marker.
            p_dir = profile_migrations / tx_id / "CustomLords/The March Marshal"
            p_dir.mkdir(parents=True)
            (p_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
            (p_dir / "March Gate.aivjson").write_bytes(marshal_castle)
            (profile_migrations / tx_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
            os.utime(profile_migrations / tx_id, (stamp, stamp))

        # Uncompleted (interrupted / failed-rollback) recovery copies MUST NEVER be pruned
        # even when their files match verified immutable release digests.
        uncompleted_id = "6" * 32
        ug_dir = game_migrations / uncompleted_id / "BepInEx/plugins/CaptainDuel"
        ug_dir.mkdir(parents=True)
        (ug_dir / "CaptainDuel.dll").write_bytes(verified_dll_bytes)
        os.utime(game_migrations / uncompleted_id, (1_400_000_000, 1_400_000_000))
        up_dir = profile_migrations / uncompleted_id / "CustomLords/The March Marshal"
        up_dir.mkdir(parents=True)
        (up_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (up_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        os.utime(profile_migrations / uncompleted_id, (1_400_000_000, 1_400_000_000))

        # Game backups that MUST NEVER be pruned (oldest timestamps, even if marked completed):
        # 1. Arbitrary/unknown DLL bytes (does not match immutable release PE/CLI digest).
        unknown_dll_id = "f" * 32
        unknown_dll = game_migrations / unknown_dll_id / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll"
        unknown_dll.parent.mkdir(parents=True)
        unknown_dll.write_bytes(b"custom-user-built-dll")
        (game_migrations / unknown_dll_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(game_migrations / unknown_dll_id, (1_500_000_000, 1_500_000_000))

        # 2. Edited adviser/replay scripts.
        edited_script_id = "d" * 32
        edited_adviser_bytes = stock_adviser_crlf + b"\n# player edit\n"
        es_dir = (game_migrations / edited_script_id /
                  ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel")
        es_dir.mkdir(parents=True)
        (es_dir / "adviser.py").write_bytes(edited_adviser_bytes)
        (es_dir / "replay.html").write_bytes(stock_replay_crlf)
        (game_migrations / edited_script_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(game_migrations / edited_script_id, (1_500_000_000, 1_500_000_000))

        # 3. Retired legacy plugin binary with no immutable release digest.
        retired_bin_id = "c" * 32
        retired_bin = game_migrations / retired_bin_id / "BepInEx/plugins/CML-March Marshal/MarchMarshal.dll"
        retired_bin.parent.mkdir(parents=True)
        retired_bin.write_bytes(b"legacy-marshal-dll")
        (game_migrations / retired_bin_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(game_migrations / retired_bin_id, (1_500_000_000, 1_500_000_000))

        # Profile backups that MUST NEVER be pruned (oldest timestamps, even if marked completed):
        # 1. User-edited castle bytes (even if mirrored in an edited checkout CustomLords/ copy).
        edited_id = "e" * 32
        edited_iron_castle = b'{"edited":"matching source and profile edit"}'
        ed_dir = profile_migrations / edited_id / "CustomLords/The Iron Warden"
        ed_dir.mkdir(parents=True)
        (ed_dir / "The Iron Warden.lordjson").write_bytes(iron_lord)
        (ed_dir / "Iron Gate.aivjson").write_bytes(edited_iron_castle)
        (ed_dir / "avatar.png").write_bytes(iron_avatar)
        (profile_migrations / edited_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(profile_migrations / edited_id, (1_500_000_000, 1_500_000_000))
        edited_source = self.root / "edited-checkout/CustomLords/Hard Lords/The Iron Warden"
        edited_source.mkdir(parents=True)
        (edited_source / "The Iron Warden.lordjson").write_bytes(iron_lord)
        (edited_source / "Iron Gate.aivjson").write_bytes(edited_iron_castle)
        (edited_source / "avatar.png").write_bytes(iron_avatar)

        # 2. Stock bytes under a renamed filename.
        renamed_file_id = "b" * 32
        rf_dir = profile_migrations / renamed_file_id / "CustomLords/The March Marshal"
        rf_dir.mkdir(parents=True)
        (rf_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (rf_dir / "Renamed Castle.aivjson").write_bytes(marshal_castle)
        (profile_migrations / renamed_file_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(profile_migrations / renamed_file_id, (1_500_000_000, 1_500_000_000))

        # 3. Extra stock file added into a stock lord folder.
        added_stock_id = "a" * 32
        as_dir = profile_migrations / added_stock_id / "CustomLords/The March Marshal"
        as_dir.mkdir(parents=True)
        (as_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (as_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        (as_dir / "Iron Gate.aivjson").write_bytes(iron_castle)
        (profile_migrations / added_stock_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(profile_migrations / added_stock_id, (1_500_000_000, 1_500_000_000))

        # 4. Substituted stock avatar (Kestrel's avatar inside Iron Warden).
        subst_id = "9" * 32
        sub_dir = profile_migrations / subst_id / "CustomLords/The Iron Warden"
        sub_dir.mkdir(parents=True)
        (sub_dir / "The Iron Warden.lordjson").write_bytes(iron_lord)
        (sub_dir / "Iron Gate.aivjson").write_bytes(iron_castle)
        (sub_dir / "avatar.png").write_bytes(kestrel_avatar)
        (profile_migrations / subst_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(profile_migrations / subst_id, (1_500_000_000, 1_500_000_000))

        # 5. Incomplete stock lord (missing March Gate.aivjson).
        partial_id = "8" * 32
        part_dir = profile_migrations / partial_id / "CustomLords/The March Marshal"
        part_dir.mkdir(parents=True)
        (part_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (profile_migrations / partial_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(profile_migrations / partial_id, (1_500_000_000, 1_500_000_000))

        # 6. Renamed lord folder containing unmodified stock files.
        renamed_dir_id = "7" * 32
        rd_dir = profile_migrations / renamed_dir_id / "CustomLords/Backup copy"
        rd_dir.mkdir(parents=True)
        (rd_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (rd_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        (profile_migrations / renamed_dir_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(profile_migrations / renamed_dir_id, (1_500_000_000, 1_500_000_000))

        # Bounds BOTH completed verified game backups (LF & CRLF, active & parked) and completed verified
        # Six Keeps profile backups while preserving every uncompleted recovery copy and edited/unknown backup.
        preserved_id = ids[0]
        removed = self.install.prune_frontier_migrations(max_backups=3, preserve_id=preserved_id)
        self.assertEqual(removed, 10)  # 5 old verified game backups + 5 old verified profile backups
        self.assertEqual(
            {p.name for p in game_migrations.iterdir()},
            {preserved_id, ids[-2], ids[-1], uncompleted_id, unknown_dll_id, edited_script_id, retired_bin_id},
        )
        self.assertEqual(
            {p.name for p in profile_migrations.iterdir()},
            {preserved_id, ids[-2], ids[-1], uncompleted_id, edited_id, renamed_file_id, added_stock_id, subst_id, partial_id, renamed_dir_id},
        )
        self.assertEqual((ug_dir / "CaptainDuel.dll").read_bytes(), verified_dll_bytes)
        self.assertEqual((up_dir / "March Gate.aivjson").read_bytes(), marshal_castle)
        self.assertEqual(unknown_dll.read_bytes(), b"custom-user-built-dll")
        self.assertEqual((es_dir / "adviser.py").read_bytes(), edited_adviser_bytes)
        self.assertEqual((ed_dir / "Iron Gate.aivjson").read_bytes(), edited_iron_castle)

    def test_frontier_shipped_workflow_prunes_verified_game_backups_and_preserves_edited_checkouts(self):
        self._copy_managed_refs()
        stock_a = self._stock_controller_bytes()
        if stock_a is None:
            self.skipTest("Crusader DE game assemblies are unavailable")

        stock_adviser = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        runtime, _ = self.install.paths(self.captain, self.captain.units[-1])

        # 1. Real shipped workflow (unmocked captain.build + real csc.exe + real Managed refs):
        # initial build compiles live, then alternating active & parked upgrades using two real-compiled
        # stock outputs write .completed and bound backups purely from independently verified immutable
        # PE/CLI release output hashes (no build-time provenance file).
        self.install.change(self.captain, True)
        stock_b = {name: (runtime / name).read_bytes() for name in captain.PLUGIN_FILES}
        self.assertNotEqual(stock_a["CaptainDuel.dll"], stock_b["CaptainDuel.dll"])
        stock_builder = self._alternating_stock_builder(stock_a, stock_b)
        for step in range(1, manager.MAX_MIGRATION_BACKUPS + 2):
            if step % 2 == 1:
                self.install.change(self.captain, False)
                self.assertEqual(self.install.status(self.captain), "Disabled")
            with mock.patch.object(captain, "build", side_effect=stock_builder), \
                    mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
                self.install.change(self.captain, True)
            self.assertEqual(self.install.status(self.captain), "Enabled")

        self.assertFalse((self.game / ".crusader-mod-loader/installed/captain/provenance.json").exists())
        completed_dirs = list(game_migrations.iterdir())
        self.assertEqual(len(completed_dirs), manager.MAX_MIGRATION_BACKUPS)
        self.assertTrue(all((d / manager.MIGRATION_COMPLETED).is_file() for d in completed_dirs))
        self.assertTrue(any(game_migrations.rglob(".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel/CaptainDuel.dll")))
        self.assertTrue(any(
            p.parent.parts[-3:] == ("BepInEx", "plugins", "CaptainDuel") and "disabled" not in p.parts
            for p in game_migrations.rglob("CaptainDuel.dll")
        ))

        # 2. Failed rollback inside Installation.change() leaves archived verified-stock original
        # WITHOUT .completed; subsequent successful upgrades and max_backups=0 MUST preserve it!
        before_fail_ids = {p.name for p in game_migrations.iterdir()}
        prev_dll = (runtime / "CaptainDuel.dll").read_bytes()
        real_rename = Path.rename

        def fail_forward_and_rollback(src, dst):
            if dst.name == "CaptainPeer.exe" and "frontier-migrations" in dst.parts:
                raise PermissionError("blocked archive")
            if src.name == "CaptainDuel.dll" and "frontier-migrations" in src.parts:
                raise PermissionError("blocked reverse rename")
            return real_rename(src, dst)

        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)), \
                mock.patch.object(Path, "rename", fail_forward_and_rollback), \
                self.assertRaises(PermissionError):
            self.install.change(self.captain, True)

        aborted_ids = {p.name for p in game_migrations.iterdir()} - before_fail_ids
        self.assertEqual(len(aborted_ids), 1)
        aborted_dir = game_migrations / next(iter(aborted_ids))
        self.assertFalse((aborted_dir / manager.MIGRATION_COMPLETED).exists())
        self.assertEqual((aborted_dir / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll").read_bytes(), prev_dll)

        # Subsequent successful Frontier upgrade + aggressive prune MUST keep the unmarked recovery copy.
        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual({p.name for p in game_migrations.iterdir()}, {aborted_dir.name})
        self.assertEqual((aborted_dir / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll").read_bytes(), prev_dll)
        shutil.rmtree(aborted_dir)

        # 3. Stale loaded customized setup.py (/debug+) emits a non-release binary whose archived backup survives max_backups=0.
        custom_setup_ns = dict(captain.__dict__)
        custom_setup_src = (ROOT / "Mods/CaptainDuel/setup.py").read_text(encoding="utf-8").replace('"/optimize+"', '"/debug+"')
        self.assertIn('"/debug+"', custom_setup_src)
        exec(compile(custom_setup_src, "<stale-setup>", "exec"), custom_setup_ns)
        stale_build = custom_setup_ns["build"]
        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", stale_build), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        stale_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertFalse(manager._is_verified_controller_file("captainduel.dll", stale_dll))
        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        stale_archived = [p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == stale_dll]
        self.assertEqual(len(stale_archived), 1)
        self.assertIn("disabled", stale_archived[0].parts)

        # 4. Tampered staged build output (e.g. concurrent modification inside temp build dir before read-back)
        # fails independent PE/CLI release output hash verification and its archived backup survives max_backups=0.
        def tampered_stage_build(data, files, stage):
            stock_builder(data, files, stage)
            key = ("game", "BepInEx/plugins/CaptainDuel/CaptainDuel.dll")
            files[key] = files[key] + b"\x00"

        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=tampered_stage_build), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        tampered_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertFalse(manager._is_verified_controller_file("captainduel.dll", tampered_dll))
        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == tampered_dll]), 1)

        # 5. Customized WINDIR compiler toolchain (wrapper csc.exe injecting /debug:pdbonly) during real
        # unmocked Installation.change() emits a customized binary whose archived backup survives max_backups=0.
        real_fw = shared_game.framework_dir()
        fake_win = self.root / "custom-windir"
        fake_fw = fake_win / "Microsoft.NET/Framework64/v4.0.30319"
        fake_fw.mkdir(parents=True)
        shutil.copyfile(real_fw / "System.Web.Extensions.dll", fake_fw / "System.Web.Extensions.dll")
        wrapper_src = self.root / "custom_csc.cs"
        real_csc_escaped = str(real_fw / "csc.exe").replace("\\", "\\\\")
        wrapper_src.write_text(
            "using System;\n"
            "using System.Diagnostics;\n"
            "using System.Text;\n"
            "public static class Program {\n"
            "    public static int Main(string[] args) {\n"
            '        var sb = new StringBuilder("/debug:pdbonly");\n'
            "        foreach (var arg in args) {\n"
            '            if (arg.EndsWith("System.Web.Extensions.dll", StringComparison.OrdinalIgnoreCase)) continue;\n'
            '            sb.Append(" \\"").Append(arg).Append(\'\\"\');\n'
            "        }\n"
            f'        var psi = new ProcessStartInfo("{real_csc_escaped}", sb.ToString()) {{ UseShellExecute = false }};\n'
            "        using (var proc = Process.Start(psi)) {\n"
            "            proc.WaitForExit();\n"
            "            return proc.ExitCode;\n"
            "        }\n"
            "    }\n"
            "}\n",
            encoding="utf-8",
        )
        subprocess.run(
            [str(real_fw / "csc.exe"), "/nologo", "/out:" + str(fake_fw / "csc.exe"), str(wrapper_src)],
            check=True,
            creationflags=manager.NO_WINDOW,
        )
        self.install.change(self.captain, False)
        with mock.patch.dict(os.environ, {"WINDIR": str(fake_win)}), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        custom_toolchain_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertFalse(manager._is_verified_controller_file("captainduel.dll", custom_toolchain_dll))
        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == custom_toolchain_dll]), 1)

        # 6. Edited checkout C# source (Host.cs modified) with REAL captain.build produces a distinct binary
        # whose archived backup survives max_backups=0.
        edited_root = (self.root / "edited-checkout-root").resolve()
        self._copy_frontier_sources(edited_root, lf=False)
        edited_host = edited_root / "Mods/CaptainDuel/Host.cs"
        orig_host_bytes = edited_host.read_bytes()
        edited_host.write_bytes(orig_host_bytes.replace(
            b'"local.captain.duel"', b'"local.captain.custom"', 1
        ))
        self.assertNotEqual(edited_host.read_bytes(), orig_host_bytes)
        self.install.change(self.captain, False)
        with mock.patch.object(shared_game, "ROOT", edited_root), \
                mock.patch.object(captain, "ROOT", edited_root), \
                mock.patch.object(captain, "HERE", edited_root / "Mods/CaptainDuel"), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        edited_host_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertFalse(manager._is_verified_controller_file("captainduel.dll", edited_host_dll))
        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == edited_host_dll]), 1)

        # 7. Edited adviser.py in checkout with REAL captain.build produces a customized script backup
        # that survives max_backups=0.
        edited_host.write_bytes(orig_host_bytes)
        (edited_root / "Mods/PlayerSkirmish/adviser.py").write_bytes(stock_adviser + b"\n# edited adviser\n")
        self.install.change(self.captain, False)
        with mock.patch.object(shared_game, "ROOT", edited_root), \
                mock.patch.object(captain, "ROOT", edited_root), \
                mock.patch.object(captain, "HERE", edited_root / "Mods/CaptainDuel"), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        edited_adviser_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == edited_adviser_dll]), 1)

        # 8. Strict Six Keeps release metadata checks (tampered ZIP, non-dict root, RecursionError,
        # duplicate JSON keys, missing archive member, omitted retired-lord member, and hash mismatch).
        with steam_scenarios.Release() as release:
            marshal_lord = release.archive.read("profile/CustomLords/The March Marshal/The March Marshal.lordjson")
            marshal_castle = release.archive.read("profile/CustomLords/The March Marshal/March Gate.aivjson")
        stock_profile_dir = self.install.profile / ".crusader-mod-loader/frontier-migrations" / ("1" * 32) / "CustomLords/The March Marshal"
        stock_profile_dir.mkdir(parents=True)
        (stock_profile_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (stock_profile_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        (stock_profile_dir.parents[1] / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        lord_sha = hashlib.sha256(marshal_lord).hexdigest()
        castle_sha = hashlib.sha256(marshal_castle).hexdigest()
        lord_member = "profile/CustomLords/The March Marshal/The March Marshal.lordjson"
        castle_member = "profile/CustomLords/The March Marshal/March Gate.aivjson"
        deep_nested = (b"[" * 3000) + (b"]" * 3000)

        tampered_bundle = self.root / "tampered-six-keeps.zip"
        with zipfile.ZipFile(tampered_bundle, "w") as z:
            z.writestr("manifest.json", f'{{"{lord_member}": "{lord_sha}"}}')
            z.writestr(lord_member, marshal_lord)
        with mock.patch.object(steam_scenarios, "BUNDLE", tampered_bundle):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
        self.assertTrue(stock_profile_dir.is_dir())

        # Pinned malformed ZIP cases that must ALL fail closed returning {}:
        bad_bundles = [
            (
                "dup-key.zip",
                f'{{"{lord_member}": "bad", "{lord_member}": "{lord_sha}", "{castle_member}": "{castle_sha}"}}'.encode(),
                [(lord_member, marshal_lord), (castle_member, marshal_castle)],
            ),
            ("deep-manifest.zip", deep_nested, [(lord_member, marshal_lord)]),
            (
                "omitted-member.zip",
                f'{{"{lord_member}": "{lord_sha}"}}'.encode(),
                [(lord_member, marshal_lord), (castle_member, marshal_castle)],
            ),
            (
                "missing-member.zip",
                f'{{"{lord_member}": "{lord_sha}", "{castle_member}": "{castle_sha}"}}'.encode(),
                [(lord_member, marshal_lord)],
            ),
            (
                "bad-member-hash.zip",
                f'{{"{lord_member}": "{lord_sha}", "{castle_member}": "{castle_sha}"}}'.encode(),
                [(lord_member, marshal_lord), (castle_member, b"corrupted castle bytes")],
            ),
            (
                "partial-bad-row.zip",
                (
                    f'{{"{lord_member}": "{lord_sha}", "{castle_member}": "{castle_sha}", '
                    '"profile/CustomLords/Other/broken.txt": "not-a-valid-sha256"}'
                ).encode(),
                [(lord_member, marshal_lord), (castle_member, marshal_castle), ("profile/CustomLords/Other/broken.txt", b"x")],
            ),
        ]
        for filename, manifest_bytes, members in bad_bundles:
            with self.subTest(bundle=filename):
                zpath = self.root / filename
                with zipfile.ZipFile(zpath, "w") as z:
                    z.writestr("manifest.json", manifest_bytes)
                    for m_name, m_data in members:
                        z.writestr(m_name, m_data)
                zsha = hashlib.sha256(zpath.read_bytes()).hexdigest()
                with mock.patch.object(steam_scenarios, "BUNDLE", zpath), \
                        mock.patch.object(steam_scenarios, "RELEASE", zsha):
                    self.assertEqual(manager._stock_lord_manifests(), {})
                    self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
                self.assertTrue(stock_profile_dir.is_dir())

        # Non-dict JSON array root during public Installation.change().
        array_bundle = self.root / "array-manifest.zip"
        with zipfile.ZipFile(array_bundle, "w") as z:
            z.writestr("manifest.json", '["not", "a", "dict"]')
        array_sha = hashlib.sha256(array_bundle.read_bytes()).hexdigest()
        self.install.change(self.captain, False)
        with mock.patch.object(steam_scenarios, "BUNDLE", array_bundle), \
                mock.patch.object(steam_scenarios, "RELEASE", array_sha), \
                mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertEqual(self.install.status(self.captain), "Enabled")
        self.assertTrue(stock_profile_dir.is_dir())
        after_array_dll = (runtime / "CaptainDuel.dll").read_bytes()

        # 9. Post-commit migration enumeration errors must NOT fail a committed change().
        self.install.change(self.captain, False)
        real_iterdir = Path.iterdir

        def deny_migrations(path):
            if path.name == "frontier-migrations":
                raise PermissionError("locked backup root")
            return real_iterdir(path)

        with mock.patch.object(Path, "iterdir", deny_migrations), \
                mock.patch.object(captain, "build", side_effect=stock_builder), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.assertEqual(self.install.status(self.captain), "Enabled")

        # 10. An os.walk failure on a completed verified game or profile backup must fail closed (keep both).
        verified_game_backup = next(
            p.parents[6] for p in game_migrations.rglob("CaptainDuel.dll")
            if p.read_bytes() == after_array_dll
        )
        blocked_roots = {stock_profile_dir.parents[1], verified_game_backup}
        real_walk = os.walk

        def failing_walk(top, *args, **kwargs):
            if Path(top) in blocked_roots and kwargs.get("onerror"):
                kwargs["onerror"](PermissionError("unreadable"))
                return iter(())
            return real_walk(top, *args, **kwargs)

        with mock.patch.object(manager.os, "walk", side_effect=failing_walk):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
        self.assertTrue(stock_profile_dir.is_dir())
        self.assertTrue(verified_game_backup.is_dir())

    def test_frontier_clean_lf_and_crlf_builds_match_normalized_cli_hashes_and_prune(self):
        self._copy_managed_refs()

        # 1. Clean LF checkout compiles with real csc.exe; both compiled binaries normalize to the EXACT
        # immutable digests pinned in VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES (same as CRLF builds),
        # and LF static assets match VERIFIED_STOCK_CONTROLLER_HASHES.
        lf_root = (self.root / "lf-checkout").resolve()
        crlf_root = (self.root / "crlf-checkout").resolve()
        self._copy_frontier_sources(lf_root, lf=True)
        self._copy_frontier_sources(crlf_root, crlf=True)

        with mock.patch.object(shared_game, "ROOT", lf_root), \
                mock.patch.object(captain, "ROOT", lf_root), \
                mock.patch.object(captain, "HERE", lf_root / "Mods/CaptainDuel"):
            self.install.change(self.captain, True)
            runtime, _ = self.install.paths(self.captain, self.captain.units[-1])
            lf_dll = (runtime / "CaptainDuel.dll").read_bytes()
            lf_exe = (runtime / "CaptainPeer.exe").read_bytes()
            self.assertNotIn(b"\r\n", (runtime / "adviser.py").read_bytes())
            self.assertNotIn(b"\r\n", (runtime / "replay.html").read_bytes())
            self.assertIn(
                manager._normalized_cli_assembly_sha256(lf_dll),
                manager.VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES["captainduel.dll"],
            )
            self.assertIn(
                manager._normalized_cli_assembly_sha256(lf_exe),
                manager.VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES["captainpeer.exe"],
            )
            # Park the LF install, then upgrade from an explicit CRLF checkout so ALL 4 LF files are archived
            # regardless of whether the host worktree was checked out with LF or CRLF line endings.
            self.install.change(self.captain, False)

        with mock.patch.object(shared_game, "ROOT", crlf_root), \
                mock.patch.object(captain, "ROOT", crlf_root), \
                mock.patch.object(captain, "HERE", crlf_root / "Mods/CaptainDuel"), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        crlf_dll = (runtime / "CaptainDuel.dll").read_bytes()
        crlf_exe = (runtime / "CaptainPeer.exe").read_bytes()
        self.assertIn(b"\r\n", (runtime / "adviser.py").read_bytes())
        self.assertIn(b"\r\n", (runtime / "replay.html").read_bytes())
        # Two real compiles have distinct raw bytes/MVIDs yet identical normalized release hashes.
        self.assertNotEqual(lf_dll, crlf_dll)
        self.assertEqual(
            manager._normalized_cli_assembly_sha256(lf_dll),
            manager._normalized_cli_assembly_sha256(crlf_dll),
        )
        self.assertEqual(
            manager._normalized_cli_assembly_sha256(lf_exe),
            manager._normalized_cli_assembly_sha256(crlf_exe),
        )

        migrations = list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir())
        self.assertEqual(len(migrations), 1)
        self.assertTrue((migrations[0] / manager.MIGRATION_COMPLETED).is_file())
        parked_backup = migrations[0] / ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel"
        self.assertEqual({p.name for p in parked_backup.iterdir()}, set(captain.PLUGIN_FILES))
        self.assertNotIn(b"\r\n", (parked_backup / "adviser.py").read_bytes())
        self.assertNotIn(b"\r\n", (parked_backup / "replay.html").read_bytes())
        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertEqual(list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir()), [])

        # 2. Direct negative checks on _normalized_cli_assembly_sha256: any IL/metadata edit,
        # appended byte, malformed PE, or corrupted MVID string fails verification.
        mutated = bytearray(crlf_dll)
        mutated[-17] ^= 0x01
        self.assertFalse(manager._is_verified_controller_file("captainduel.dll", bytes(mutated)))
        self.assertFalse(manager._is_verified_controller_file("captainduel.dll", crlf_dll + b"\x00"))
        self.assertIsNone(manager._normalized_cli_assembly_sha256(b"not a PE"))
        self.assertIsNone(manager._normalized_cli_assembly_sha256(b"MZ" + b"\x00" * 512))
        self.assertIsNone(manager._normalized_cli_assembly_sha256(crlf_dll[:512]))
        broken_mvid = crlf_dll.replace(b"<PrivateImplementationDetails>{", b"<PrivateImplementationDetails>[", 1)
        self.assertIsNone(manager._normalized_cli_assembly_sha256(broken_mvid))

    def test_frontier_atomic_handle_bound_pruning_protects_concurrent_edits(self):
        stock_ctrl = self._stock_controller_bytes()
        if stock_ctrl is None:
            self.skipTest("Crusader DE game assemblies are unavailable")

        with steam_scenarios.Release() as release:
            marshal_lord = release.archive.read("profile/CustomLords/The March Marshal/The March Marshal.lordjson")
            marshal_castle = release.archive.read("profile/CustomLords/The March Marshal/March Gate.aivjson")

        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        profile_migrations = self.install.profile / ".crusader-mod-loader/frontier-migrations"

        def make_verified_game_backup(tx_id):
            root = game_migrations / tx_id
            ctrl = root / "BepInEx/plugins/CaptainDuel"
            ctrl.mkdir(parents=True)
            for name, payload in stock_ctrl.items():
                (ctrl / name).write_bytes(payload)
            (root / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
            return root, ctrl

        def make_verified_profile_backup(tx_id):
            root = profile_migrations / tx_id
            lord = root / "CustomLords/The March Marshal"
            lord.mkdir(parents=True)
            (lord / "The March Marshal.lordjson").write_bytes(marshal_lord)
            (lord / "March Gate.aivjson").write_bytes(marshal_castle)
            (root / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
            return root, lord

        # 1. Open writer handle ("r+b") on either a game or profile verified backup blocks deletion cleanly.
        g_open_root, g_open_ctrl = make_verified_game_backup("1" * 32)
        p_open_root, p_open_lord = make_verified_profile_backup("1" * 32)
        with (g_open_ctrl / "CaptainDuel.dll").open("r+b"), \
                (p_open_lord / "The March Marshal.lordjson").open("r+b"):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
            self.assertTrue(g_open_root.is_dir())
            self.assertTrue(p_open_root.is_dir())
        # Once the writer closes without modifying files, atomic handle-bound pruning succeeds without shutil.rmtree.
        with mock.patch.object(manager.shutil, "rmtree", side_effect=AssertionError("rmtree must not be used")):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 2)
        self.assertFalse(g_open_root.exists())
        self.assertFalse(p_open_root.exists())

        # 2. Hardlinked backup file (nNumberOfLinks > 1) fails closed and preserves both backup and hardlink.
        g_link_root, g_link_ctrl = make_verified_game_backup("2" * 32)
        hardlink_copy = self.root / "user-hardlink-adviser.py"
        os.link(g_link_ctrl / "adviser.py", hardlink_copy)
        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
        self.assertTrue((g_link_ctrl / "adviser.py").is_file())
        hardlink_copy.unlink()
        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertFalse(g_link_root.exists())

        # 3. Concurrent write attempt on an already-verified file is kernel-blocked (PermissionError) AND
        # a new user file saved into a verified game or profile backup directory after verification starts
        # triggers FindFirstChangeNotificationW, aborting disposal and preserving ALL original + new files.
        g_race_root, g_race_ctrl = make_verified_game_backup("3" * 32)
        p_race_root, p_race_lord = make_verified_profile_backup("3" * 32)
        real_walk = os.walk
        observed = {"game_write_blocked": False, "profile_write_blocked": False}

        def concurrent_save_walk(top, *args, **kwargs):
            yield from real_walk(top, *args, **kwargs)
            top_path = Path(top)
            if top_path == g_race_root:
                try:
                    (g_race_ctrl / "adviser.py").open("r+b").close()
                except PermissionError:
                    observed["game_write_blocked"] = True
                (g_race_ctrl / "user-notes.txt").write_bytes(b"saved mid-prune")
            elif top_path == p_race_root:
                try:
                    (p_race_lord / "March Gate.aivjson").open("r+b").close()
                except PermissionError:
                    observed["profile_write_blocked"] = True
                (p_race_lord / "EditedCastle.aivjson").write_bytes(b'{"saved":"mid-prune"}')

        with mock.patch.object(manager.os, "walk", side_effect=concurrent_save_walk):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
        self.assertTrue(observed["game_write_blocked"])
        self.assertTrue(observed["profile_write_blocked"])
        self.assertEqual((g_race_ctrl / "CaptainDuel.dll").read_bytes(), stock_ctrl["CaptainDuel.dll"])
        self.assertEqual((g_race_ctrl / "user-notes.txt").read_bytes(), b"saved mid-prune")
        self.assertEqual((p_race_lord / "March Gate.aivjson").read_bytes(), marshal_castle)
        self.assertEqual((p_race_lord / "EditedCastle.aivjson").read_bytes(), b'{"saved":"mid-prune"}')

        # 4. DeleteTransaction rolls back cleanly on partial SetFileInformationByHandle failure
        # AND on hard process termination (TerminateProcess) before CommitTransaction.
        f1 = self.root / "rollback-one.bin"
        f2 = self.root / "rollback-two.bin"
        f1.write_bytes(b"keep-one")
        f2.write_bytes(b"keep-two")
        real_kernel = manager._win32_file_lock_api()
        calls = {"set_info": 0}

        class PartialFailKernel:
            def __getattr__(self, name):
                return getattr(real_kernel, name)

            def SetFileInformationByHandle(self, hf, cls_id, ptr, size):
                calls["set_info"] += 1
                if calls["set_info"] == 2:
                    ctypes.set_last_error(5)  # ERROR_ACCESS_DENIED
                    return 0
                return real_kernel.SetFileInformationByHandle(hf, cls_id, ptr, size)

        proxy = PartialFailKernel()
        with manager.DeleteTransaction(kernel=proxy) as txn:
            e1 = txn.open_file(f1)
            e2 = txn.open_file(f2)
            self.assertFalse(txn.commit_delete(files=[e1, e2]))
        self.assertEqual(calls["set_info"], 2)  # mark #1, fail #2 -> KTM rolls back #1 automatically
        self.assertEqual(f1.read_bytes(), b"keep-one")
        self.assertEqual(f2.read_bytes(), b"keep-two")

        # Hard TerminateProcess AFTER DeleteFile=1 is staged inside tx (before CommitTransaction):
        # Windows KTM MUST roll back the uncommitted transaction and preserve both file and dir intact.
        kill_dir = self.root / "kill-rollback-dir"
        kill_dir.mkdir()
        kill_file = kill_dir / "stock.bin"
        kill_file.write_bytes(b"must-survive-kill")
        kill_script = (
            "import ctypes, sys, time\n"
            "from pathlib import Path\n"
            f"sys.path.insert(0, {str(ROOT / 'ModLoader')!r})\n"
            "import manager\n"
            "with manager.DeleteTransaction() as txn:\n"
            "    d = txn.open_dir(Path(sys.argv[1]))\n"
            "    f = txn.open_file(Path(sys.argv[2]))\n"
            "    mark = manager._FILE_DISPOSITION_INFO(DeleteFile=1)\n"
            "    assert txn.kernel.SetFileInformationByHandle(f[0], manager.FILE_DISPOSITION_INFO_CLASS, ctypes.byref(mark), ctypes.sizeof(mark))\n"
            "    txn._close_file_handle(f[0])\n"
            "    assert txn.kernel.SetFileInformationByHandle(d[1], manager.FILE_DISPOSITION_INFO_CLASS, ctypes.byref(mark), ctypes.sizeof(mark))\n"
            "    txn._close_dir_handle(d[1])\n"
            "    print('ARMED', flush=True)\n"
            "    time.sleep(30)\n"
        )
        proc = subprocess.Popen(
            [sys.executable, "-B", "-c", kill_script, str(kill_dir), str(kill_file)],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
            creationflags=manager.NO_WINDOW,
        )
        try:
            self.assertEqual(proc.stdout.readline().strip(), "ARMED")
            proc.kill()
            proc.wait(timeout=10)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait(timeout=10)
            proc.stdout.close()
            proc.stderr.close()
        self.assertTrue(kill_dir.is_dir())
        self.assertEqual(kill_file.read_bytes(), b"must-survive-kill")

        # 5. Stock game and profile backup files carrying NTFS alternate data streams (non-empty or 0-byte)
        # MUST be preserved along with their named streams.
        g_ads_root, g_ads_ctrl = make_verified_game_backup("4" * 32)
        p_ads_root, p_ads_lord = make_verified_profile_backup("4" * 32)
        g_ads_stream = str(g_ads_ctrl / "adviser.py") + ":player_note"
        p_ads_stream = str(p_ads_lord / "March Gate.aivjson") + ":castle_notes"
        with open(g_ads_stream, "wb") as stream:
            stream.write(b"custom tuning notes")
        with open(p_ads_stream, "wb") as stream:
            stream.write(b"player castle notes")
        g_zero_ads_root, g_zero_ads_ctrl = make_verified_game_backup("5" * 32)
        with open(str(g_zero_ads_ctrl / "replay.html") + ":empty_tag", "wb"):
            pass

        # 6. Stock backup directory carrying an NTFS alternate data stream MUST also be preserved.
        g_dir_ads_root, _ = make_verified_game_backup("6" * 32)
        with open(str(g_dir_ads_root) + ":dir_note", "wb") as stream:
            stream.write(b"folder metadata")

        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
        with open(g_ads_stream, "rb") as stream:
            self.assertEqual(stream.read(), b"custom tuning notes")
        with open(p_ads_stream, "rb") as stream:
            self.assertEqual(stream.read(), b"player castle notes")
        self.assertTrue(g_zero_ads_root.is_dir())
        with open(str(g_dir_ads_root) + ":dir_note", "rb") as stream:
            self.assertEqual(stream.read(), b"folder metadata")

        # 7. Unverifiable NTFS stream metadata (GetFileInformationByHandleEx returning ERROR_NOT_SUPPORTED)
        # fails closed and preserves even clean stock backups; once stream inspection succeeds, clean backups prune.
        g_clean_root, _ = make_verified_game_backup("7" * 32)
        p_clean_root, _ = make_verified_profile_backup("7" * 32)

        class UnverifiableStreamKernel:
            def __getattr__(self, name):
                return getattr(real_kernel, name)

            def GetFileInformationByHandleEx(self, hf, cls_id, buf, size):
                ctypes.set_last_error(50)  # ERROR_NOT_SUPPORTED
                return 0

        with mock.patch.object(manager, "_win32_file_lock_api", return_value=UnverifiableStreamKernel()):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
        self.assertTrue(g_clean_root.is_dir())
        self.assertTrue(p_clean_root.is_dir())

        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 2)
        self.assertFalse(g_clean_root.exists())
        self.assertFalse(p_clean_root.exists())
        # All ADS-bearing backups remain intact after clean backups are pruned.
        self.assertTrue(g_ads_root.is_dir())
        self.assertTrue(p_ads_root.is_dir())
        self.assertTrue(g_zero_ads_root.is_dir())
        self.assertTrue(g_dir_ads_root.is_dir())

        # 8. Non-destructive KTM transactional isolation blocks late NTFS ADS creation (even with
        # FILE_SHARE_READ|WRITE|DELETE) and hardlink creation BEFORE DeleteFile=1 is ever set,
        # rejects pre-existing active open ADS writers, and rolls back atomically on late child files.
        real_kernel.WriteFile.argtypes = [
            ctypes.wintypes.HANDLE, ctypes.c_void_p, ctypes.wintypes.DWORD,
            ctypes.POINTER(ctypes.wintypes.DWORD), ctypes.c_void_p,
        ]
        real_kernel.WriteFile.restype = ctypes.wintypes.BOOL

        def try_create_ads(target, stream_name):
            h = real_kernel.CreateFileW(
                f"{target}:{stream_name}", 0x40000000, 0x1 | 0x2 | 0x4, None, 2, 0, None,
            )
            err = ctypes.get_last_error()
            if h and h != manager.INVALID_HANDLE_VALUE:
                real_kernel.CloseHandle(h)
                return True, 0
            return False, err

        # 8a. While DeleteTransaction holds a Frontier backup open (before DeleteFile=1), external
        # file ADS, directory ADS, and os.link() are ALL kernel-blocked non-destructively.
        g_iso_root, g_iso_ctrl = make_verified_game_backup("8" * 32)
        real_commit = manager.DeleteTransaction.commit_delete
        isolation = {"checked": False, "file_ads_blocked": False, "dir_ads_blocked": False, "link_blocked": False}

        def probe_isolation_before_commit(txn_self, *args, **kwargs):
            if not isolation["checked"]:
                isolation["checked"] = True
                ok_f, _ = try_create_ads(g_iso_ctrl / "adviser.py", "late_note")
                ok_d, _ = try_create_ads(g_iso_root, "late_dir_note")
                isolation["file_ads_blocked"] = not ok_f
                isolation["dir_ads_blocked"] = not ok_d
                try:
                    os.link(str(g_iso_ctrl / "adviser.py"), str(self.root / "late-hardlink.py"))
                except OSError:
                    isolation["link_blocked"] = True
            return real_commit(txn_self, *args, **kwargs)

        with mock.patch.object(manager.DeleteTransaction, "commit_delete", probe_isolation_before_commit):
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertTrue(isolation["checked"])
        self.assertTrue(isolation["file_ads_blocked"])
        self.assertTrue(isolation["dir_ads_blocked"])
        self.assertTrue(isolation["link_blocked"])
        self.assertFalse(g_iso_root.exists())

        # 8b. Pre-existing active open 0-byte ADS writer causes DeleteTransaction.open_file() to fail
        # immediately (ERROR_TRANSACTIONAL_CONFLICT) before DeleteFile=1 is ever set.
        late_open_file = self.root / "late-open-ads.bin"
        late_open_file.write_bytes(b"stock-primary")
        h_open_ads = real_kernel.CreateFileW(
            f"{late_open_file}:open_zero_ads", 0x40000000, 0x1 | 0x2 | 0x4, None, 2, 0, None,
        )
        self.assertTrue(h_open_ads and h_open_ads != manager.INVALID_HANDLE_VALUE)
        try:
            with manager.DeleteTransaction(kernel=real_kernel) as txn, self.assertRaises(OSError):
                txn.open_file(late_open_file)
        finally:
            real_kernel.CloseHandle(h_open_ads)
        self.assertEqual(late_open_file.read_bytes(), b"stock-primary")

        # 8c. Late child created inside a backup directory right before dir disposition fails with
        # ERROR_DIR_NOT_EMPTY inside tx and rolls back ALL previously staged file deletions atomically.
        late_child_dir = self.root / "late-child-rollback"
        late_child_dir.mkdir()
        orig_child = late_child_dir / "orig.bin"
        orig_child.write_bytes(b"original-stock-bytes")
        with manager.DeleteTransaction(kernel=real_kernel) as txn:
            d_entry = txn.open_dir(late_child_dir)
            f_entry = txn.open_file(orig_child)
            (late_child_dir / "user_late.txt").write_bytes(b"late-user-file")
            self.assertFalse(txn.commit_delete(files=[f_entry], dirs=[d_entry], watch=None))
        self.assertEqual(orig_child.read_bytes(), b"original-stock-bytes")
        self.assertEqual((late_child_dir / "user_late.txt").read_bytes(), b"late-user-file")

        # 8d. Empty directory with open DeleteTransaction blocks concurrent dir ADS creation, and
        # pre-existing dir ADS is preserved by remove_empty_dirs_bottom_up().
        empty_iso_dir = self.root / "empty-iso-dir"
        empty_iso_dir.mkdir()
        with manager.DeleteTransaction(kernel=real_kernel) as txn:
            txn.open_dir(empty_iso_dir)
            ok_ed, _ = try_create_ads(empty_iso_dir, "blocked_dir_ads")
            self.assertFalse(ok_ed)
        with open(str(empty_iso_dir) + ":saved_dir_note", "wb") as stream:
            stream.write(b"keep-empty-dir")
        manager.remove_empty_dirs_bottom_up([empty_iso_dir], kernel=real_kernel)
        self.assertTrue(empty_iso_dir.is_dir())
        with open(str(empty_iso_dir) + ":saved_dir_note", "rb") as stream:
            self.assertEqual(stream.read(), b"keep-empty-dir")


class Win32ProcessProbeTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="crusader-win32-probe-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()

    def _spawn_probe_executable(self, install_dir):
        install_dir.mkdir(parents=True, exist_ok=True)
        src = self.root / f"probe_{uuid.uuid4().hex[:8]}.cs"
        exe = install_dir / f"crusader-probe-{uuid.uuid4().hex[:12]}.exe"
        src.write_text(
            "using System;\n"
            "using System.Threading;\n"
            "public static class Probe {\n"
            "    public static void Main() {\n"
            '        Console.WriteLine("READY");\n'
            "        Console.Out.Flush();\n"
            "        Thread.Sleep(60000);\n"
            "    }\n"
            "}\n",
            encoding="utf-8",
        )
        subprocess.run(
            [str(shared_game.framework_dir() / "csc.exe"), "/nologo", "/out:" + str(exe), str(src)],
            check=True,
            capture_output=True,
            text=True,
            creationflags=manager.NO_WINDOW,
        )
        proc = subprocess.Popen(
            [str(exe)],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            creationflags=manager.NO_WINDOW,
        )

        def _stop():
            if proc.poll() is None:
                proc.kill()
                proc.wait(timeout=10)
            if proc.stdout:
                proc.stdout.close()
            if proc.stderr:
                proc.stderr.close()

        self.addCleanup(_stop)
        self.assertEqual(proc.stdout.readline().strip(), "READY")
        return exe, proc

    def test_live_win32_probe_matches_running_install_and_ignores_other_installs(self):
        current_exe = Path(sys.executable).resolve()
        self.assertTrue(any(p is not None and p.resolve() == current_exe for p in running_process_paths(current_exe.name)))

        running_install = self.root / "running-install"
        other_install = self.root / "other-install"
        other_install.mkdir()
        probe_exe, proc = self._spawn_probe_executable(running_install)
        self.assertEqual([p.resolve() for p in running_process_paths(probe_exe.name) if p is not None], [probe_exe])

        with mock.patch.object(manager, "GAME_EXE", probe_exe.name), \
                mock.patch.object(manager.subprocess, "run", side_effect=AssertionError("subprocess must not run")):
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(running_install)
            # Shared default profile (game=None) blocks when ANY matching executable is running.
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(None)
            # Isolated install ignores processes running from another directory.
            manager.require_closed(other_install)

        proc.kill()
        proc.wait(timeout=10)
        with mock.patch.object(manager, "GAME_EXE", probe_exe.name), \
                mock.patch.object(manager.subprocess, "run", side_effect=AssertionError("subprocess must not run")):
            manager.require_closed(None)
            manager.require_closed(running_install)
            manager.require_closed(other_install)

    def test_win32_probe_handles_access_denied_exited_pid_and_buffer_growth(self):
        game_dir = self.root / "CrusaderInstall"
        game_dir.mkdir()
        target_exe = game_dir / GAME_EXE

        def make_fake_kernel(pid, open_result, open_err, query_behavior):
            closed = []
            state = {"first_called": False, "query_calls": 0}

            class FakeKernel:
                def CreateToolhelp32Snapshot(self, flags, th32_pid):
                    return 0x1001

                def Process32FirstW(self, snap, entry_ptr):
                    entry = entry_ptr._obj
                    entry.th32ProcessID = pid
                    entry.szExeFile = GAME_EXE
                    state["first_called"] = True
                    return 1

                def Process32NextW(self, snap, entry_ptr):
                    ctypes.set_last_error(manager.ERROR_NO_MORE_FILES)
                    return 0

                def OpenProcess(self, access, inherit, target_pid):
                    if not open_result:
                        ctypes.set_last_error(open_err)
                    return open_result

                def QueryFullProcessImageNameW(self, handle, flags, buf, size_ptr):
                    state["query_calls"] += 1
                    return query_behavior(state["query_calls"], buf, size_ptr._obj)

                def GetExitCodeProcess(self, handle, code_ptr):
                    code_ptr._obj.value = manager.STILL_ACTIVE
                    return 1

                def CloseHandle(self, handle):
                    closed.append(handle)
                    return 1

            return FakeKernel(), closed, state

        # 1. Access denied on OpenProcess must fail closed (raise ValueError) for both isolated and shared profile.
        fake, closed, _ = make_fake_kernel(4242, None, 5, lambda *a: 0)
        with mock.patch.object(manager, "_kernel32_process_api", return_value=fake):
            self.assertEqual(running_process_paths(GAME_EXE), [None])
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(game_dir)
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(None)
        self.assertIn(0x1001, closed)

        # 2. ERROR_INVALID_PARAMETER (87) means process already exited -> ignored cleanly.
        fake, closed, _ = make_fake_kernel(4242, None, manager.ERROR_INVALID_PARAMETER, lambda *a: 0)
        with mock.patch.object(manager, "_kernel32_process_api", return_value=fake):
            self.assertEqual(running_process_paths(GAME_EXE), [])
            manager.require_closed(game_dir)
            manager.require_closed(None)

        # 3. ERROR_INSUFFICIENT_BUFFER (122) retries with larger buffer and normalizes \\?\ prefix.
        def grow_then_succeed(call_num, buf, length):
            if call_num % 2 == 1:
                ctypes.set_last_error(manager.ERROR_INSUFFICIENT_BUFFER)
                return 0
            extended = "\\\\?\\" + str(target_exe)
            buf.value = extended
            length.value = len(extended)
            return 1

        fake, closed, state = make_fake_kernel(4242, 0x2002, 0, grow_then_succeed)
        with mock.patch.object(manager, "_kernel32_process_api", return_value=fake):
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(game_dir)
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(None)
            manager.require_closed(self.root / "OtherInstall")
        self.assertEqual(state["query_calls"], 6)  # 2 per call across 3 require_closed calls
        self.assertIn(0x2002, closed)

    def test_win32_probe_fails_closed_when_process32nextw_errors(self):
        game_dir = self.root / "CrusaderInstall"
        game_dir.mkdir()

        def make_enum_kernel(next_error):
            closed = []

            class EnumKernel:
                def CreateToolhelp32Snapshot(self, flags, th32_pid):
                    return 0x3003

                def Process32FirstW(self, snap, entry_ptr):
                    entry = entry_ptr._obj
                    entry.th32ProcessID = 100
                    entry.szExeFile = "unrelated.exe"
                    return 1

                def Process32NextW(self, snap, entry_ptr):
                    ctypes.set_last_error(next_error)
                    return 0

                def CloseHandle(self, handle):
                    closed.append(handle)
                    return 1

            return EnumKernel(), closed

        # Normal exhaustion (ERROR_NO_MORE_FILES) succeeds cleanly.
        normal_kernel, closed = make_enum_kernel(manager.ERROR_NO_MORE_FILES)
        with mock.patch.object(manager, "_kernel32_process_api", return_value=normal_kernel):
            self.assertEqual(running_process_paths(GAME_EXE), [])
            manager.require_closed(game_dir)
        self.assertIn(0x3003, closed)

        # Any non-ERROR_NO_MORE_FILES failure on Process32NextW must propagate and never clear require_closed.
        error_kernel, closed = make_enum_kernel(24)  # ERROR_BAD_LENGTH
        with mock.patch.object(manager, "_kernel32_process_api", return_value=error_kernel):
            with self.assertRaises(OSError) as ctx:
                manager.require_closed(game_dir)
            self.assertEqual(ctx.exception.winerror, 24)
        self.assertIn(0x3003, closed)


if __name__ == "__main__":
    unittest.main()
