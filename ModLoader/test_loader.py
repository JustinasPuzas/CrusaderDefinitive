"""Run on Windows with: py -3 -B -m unittest discover -s ModLoader."""
import ctypes
import hashlib
import os
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest import mock
import zipfile

import manager
import steam_scenarios
from manager import captain, DATA, GAME_EXE, Installation, find_game, import_mod, running_process_paths
from packages import ROOT, FRONTIER_LORDS, RETIRED_LORDS, builtins, frontier_lords, library, lord_folder, package


class LoaderTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="crusader-loader-test-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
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

    def _copy_managed_refs(self):
        source = find_game() / DATA
        if not (source / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source / "Plugins/x86_64/CrusaderDE.dll", native)
        managed_dst = self.game / DATA / "Managed"
        managed_dst.mkdir(parents=True, exist_ok=True)
        for dll_name in manager.VERIFIED_MANAGED_REFERENCE_HASHES:
            shutil.copyfile(source / "Managed" / dll_name, managed_dst / dll_name)

    def test_prune_frontier_migrations_bounds_backups_and_preserves_user_edits(self):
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

        verified_ctrl_bytes = b"source-verified-captain-dll-v2"
        stock_adviser_crlf = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
        stock_replay_crlf = (ROOT / "Mods/PlayerSkirmish/replay.html").read_bytes()
        stock_adviser_lf = stock_adviser_crlf.replace(b"\r\n", b"\n")
        stock_replay_lf = stock_replay_crlf.replace(b"\r\n", b"\n")
        manager._record_controller_provenance(
            self.game, {"captainduel.dll": hashlib.sha256(verified_ctrl_bytes).hexdigest()}
        )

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
            (g_dir / "CaptainDuel.dll").write_bytes(verified_ctrl_bytes)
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
        # even when their files match verified stock hashes.
        uncompleted_id = "6" * 32
        ug_dir = game_migrations / uncompleted_id / "BepInEx/plugins/CaptainDuel"
        ug_dir.mkdir(parents=True)
        (ug_dir / "CaptainDuel.dll").write_bytes(verified_ctrl_bytes)
        os.utime(game_migrations / uncompleted_id, (1_400_000_000, 1_400_000_000))
        up_dir = profile_migrations / uncompleted_id / "CustomLords/The March Marshal"
        up_dir.mkdir(parents=True)
        (up_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (up_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        os.utime(profile_migrations / uncompleted_id, (1_400_000_000, 1_400_000_000))

        # Game backups that MUST NEVER be pruned (oldest timestamps, even if marked completed):
        # 1. Arbitrary/unknown DLL bytes (no verified provenance).
        unknown_dll_id = "f" * 32
        unknown_dll = game_migrations / unknown_dll_id / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll"
        unknown_dll.parent.mkdir(parents=True)
        unknown_dll.write_bytes(b"custom-user-built-dll")
        (game_migrations / unknown_dll_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(game_migrations / unknown_dll_id, (1_500_000_000, 1_500_000_000))

        # 2. Edited adviser/replay scripts (even if mirrored in a temp edited checkout).
        edited_script_id = "d" * 32
        edited_adviser_bytes = stock_adviser_crlf + b"\n# player edit\n"
        es_dir = (game_migrations / edited_script_id /
                  ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel")
        es_dir.mkdir(parents=True)
        (es_dir / "adviser.py").write_bytes(edited_adviser_bytes)
        (es_dir / "replay.html").write_bytes(stock_replay_crlf)
        (game_migrations / edited_script_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(game_migrations / edited_script_id, (1_500_000_000, 1_500_000_000))

        # 3. Retired legacy plugin binary with no immutable release provenance.
        retired_bin_id = "c" * 32
        retired_bin = game_migrations / retired_bin_id / "BepInEx/plugins/CML-March Marshal/MarchMarshal.dll"
        retired_bin.parent.mkdir(parents=True)
        retired_bin.write_bytes(b"legacy-marshal-dll")
        (game_migrations / retired_bin_id / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        os.utime(game_migrations / retired_bin_id, (1_500_000_000, 1_500_000_000))

        # Profile backups that MUST NEVER be pruned (oldest timestamps, even if marked completed):
        # 1. User-edited castle bytes (also placed in a matching edited checkout CustomLords/ copy).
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
        self.assertEqual((ug_dir / "CaptainDuel.dll").read_bytes(), verified_ctrl_bytes)
        self.assertEqual((up_dir / "March Gate.aivjson").read_bytes(), marshal_castle)
        self.assertEqual(unknown_dll.read_bytes(), b"custom-user-built-dll")
        self.assertEqual((es_dir / "adviser.py").read_bytes(), edited_adviser_bytes)
        self.assertEqual((ed_dir / "Iron Gate.aivjson").read_bytes(), edited_iron_castle)

    def test_frontier_shipped_workflow_prunes_verified_game_backups_and_preserves_edited_checkouts(self):
        self._copy_managed_refs()

        stock_adviser = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
        stock_replay = (ROOT / "Mods/PlayerSkirmish/replay.html").read_bytes()
        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        runtime, _ = self.install.paths(self.captain, self.captain.units[-1])

        # 1. Real shipped workflow (unmocked captain.build + real csc.exe + verified Managed refs):
        # alternating active & parked upgrades record provenance, write .completed, and bound backups.
        self.install.change(self.captain, True)
        for step in range(1, manager.MAX_MIGRATION_BACKUPS + 2):
            if step % 2 == 1:
                self.install.change(self.captain, False)
                self.assertEqual(self.install.status(self.captain), "Disabled")
            with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
                self.install.change(self.captain, True)
            self.assertEqual(self.install.status(self.captain), "Enabled")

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

        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)), \
                mock.patch.object(Path, "rename", fail_forward_and_rollback), \
                self.assertRaises(PermissionError):
            self.install.change(self.captain, True)

        aborted_ids = {p.name for p in game_migrations.iterdir()} - before_fail_ids
        self.assertEqual(len(aborted_ids), 1)
        aborted_dir = game_migrations / next(iter(aborted_ids))
        self.assertFalse((aborted_dir / manager.MIGRATION_COMPLETED).exists())
        self.assertEqual((aborted_dir / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll").read_bytes(), prev_dll)

        # Subsequent successful real Frontier upgrade + aggressive prune MUST keep the unmarked recovery copy.
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual({p.name for p in game_migrations.iterdir()}, {aborted_dir.name})
        self.assertEqual((aborted_dir / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll").read_bytes(), prev_dll)
        shutil.rmtree(aborted_dir)

        # 3. Stale loaded customized setup.py (edited when imported, restored on disk while loader stays open)
        # MUST NOT record provenance and its archived backup MUST NEVER be pruned!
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
        stale_dll_hash = hashlib.sha256(stale_dll).hexdigest()
        self.assertNotIn(stale_dll_hash, manager._load_controller_provenance(self.game).get("captainduel.dll", []))

        # Park the stale-builder output and upgrade with real clean builder -> archived backup MUST survive max_backups=0.
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        stale_archived = [p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == stale_dll]
        self.assertEqual(len(stale_archived), 1)
        self.assertIn("disabled", stale_archived[0].parts)

        # 3b. Stale loaded Shared/game.py (api_sources), mutated captain.MANAGED, and mocked captain.build fail closed.
        custom_game_ns = dict(manager.shared_game.__dict__)
        custom_game_src = (ROOT / "Shared/game.py").read_text(encoding="utf-8").replace('"OrderBatch.cs"', '"OrderBatch.cs" + ""')
        exec(compile(custom_game_src, "<stale-game>", "exec"), custom_game_ns)
        stale_api_sources = custom_game_ns["api_sources"]
        with mock.patch.object(manager.shared_game, "api_sources", stale_api_sources), \
                mock.patch.object(captain, "api_sources", stale_api_sources):
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))
        with mock.patch.object(captain, "MANAGED", ["Assembly-CSharp"]):
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))

        def fake_build(data, files, stage):
            files["game", "BepInEx/plugins/CaptainDuel/CaptainDuel.dll"] = b"mocked-builder-dll"
            files["game", "BepInEx/plugins/CaptainDuel/CaptainPeer.exe"] = b"mocked-builder-exe"
            files["game", "BepInEx/plugins/CaptainDuel/adviser.py"] = stock_adviser
            files["game", "BepInEx/plugins/CaptainDuel/replay.html"] = stock_replay

        self.install.change(self.captain, False)
        with mock.patch.object(captain, "build", side_effect=fake_build), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.assertNotIn(
            hashlib.sha256(b"mocked-builder-dll").hexdigest(),
            manager._load_controller_provenance(self.game).get("captainduel.dll", []),
        )
        # Restore a clean real build so subsequent steps start from verified stock.
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)

        # 4. Edited checkout C# source (Host.cs modified) with REAL unmodified captain.build fails closed.
        edited_root = (self.root / "edited-checkout-root").resolve()
        all_inputs = (
            set(manager._controller_source_files("captainduel.dll"))
            | set(manager._controller_source_files("captainpeer.exe"))
            | {ROOT / "Mods/PlayerSkirmish/adviser.py", ROOT / "Mods/PlayerSkirmish/replay.html"}
        )
        for src in all_inputs:
            dest = edited_root / src.relative_to(ROOT)
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(src.read_bytes())

        edited_host = edited_root / "Mods/CaptainDuel/Host.cs"
        orig_host_bytes = edited_host.read_bytes()
        edited_host.write_bytes(orig_host_bytes + b"\n// user edit\n")
        self.install.change(self.captain, False)
        with mock.patch.object(manager, "ROOT", edited_root), \
                mock.patch.object(manager.shared_game, "ROOT", edited_root), \
                mock.patch.object(captain, "ROOT", edited_root), \
                mock.patch.object(captain, "HERE", edited_root / "Mods/CaptainDuel"), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.assertTrue(manager._loaded_builder_matches_verified(
                (edited_root / "Mods/CaptainDuel/setup.py").read_bytes(),
                (edited_root / "Shared/game.py").read_bytes(),
            ))
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))
            self.install.change(self.captain, True)
        edited_host_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertNotIn(
            hashlib.sha256(edited_host_dll).hexdigest(),
            manager._load_controller_provenance(self.game).get("captainduel.dll", []),
        )
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == edited_host_dll]), 1)

        # 5. Locally modified Managed compiler reference (Assembly-CSharp.dll) with REAL captain.build fails closed.
        asm_path = self.game / DATA / "Managed/Assembly-CSharp.dll"
        orig_asm = asm_path.read_bytes()
        asm_path.write_bytes(orig_asm + b"\x00")
        try:
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))
            self.install.change(self.captain, False)
            with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
                self.install.change(self.captain, True)
            managed_edit_dll = (runtime / "CaptainDuel.dll").read_bytes()
            self.assertNotIn(
                hashlib.sha256(managed_edit_dll).hexdigest(),
                manager._load_controller_provenance(self.game).get("captainduel.dll", []),
            )
        finally:
            asm_path.write_bytes(orig_asm)
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == managed_edit_dll]), 1)

        # 6. Edited adviser.py in checkout with REAL captain.build fails closed.
        edited_host.write_bytes(orig_host_bytes)
        edited_adviser_path = edited_root / "Mods/PlayerSkirmish/adviser.py"
        edited_adviser_path.write_bytes(stock_adviser + b"\n# edited adviser\n")
        self.install.change(self.captain, False)
        with mock.patch.object(manager, "ROOT", edited_root), \
                mock.patch.object(manager.shared_game, "ROOT", edited_root), \
                mock.patch.object(captain, "ROOT", edited_root), \
                mock.patch.object(captain, "HERE", edited_root / "Mods/CaptainDuel"), \
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))
            self.install.change(self.captain, True)
        edited_adviser_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == edited_adviser_dll]), 1)

        # 7. Malformed provenance.json (including deeply nested RecursionError & duplicate JSON keys)
        # must fail closed in BOTH prune_frontier_migrations() AND public Installation.change()!
        prov_path = manager._provenance_path(self.game)
        current_dll = (runtime / "CaptainDuel.dll").read_bytes()
        stock_backup_dir = game_migrations / ("2" * 32) / "BepInEx/plugins/CaptainDuel"
        stock_backup_dir.mkdir(parents=True)
        (stock_backup_dir / "CaptainDuel.dll").write_bytes(current_dll)
        (game_migrations / ("2" * 32) / manager.MIGRATION_COMPLETED).write_bytes(b"completed\n")
        valid_hex = hashlib.sha256(current_dll).hexdigest().encode()
        deep_nested = (b"[" * 3000) + (b"]" * 3000)
        duplicate_key = b'{"captainduel.dll": ["not-a-hash"], "captainduel.dll": ["' + valid_hex + b'"]}'
        for bad_json in (
            deep_nested,
            duplicate_key,
            b'["array"]',
            b'{"adviser.py": ["' + hashlib.sha256(stock_adviser).hexdigest().encode() + b'"]}',
            b'{"captainduel.dll": ["not-a-sha256"]}',
            b'{corrupt',
        ):
            prov_path.write_bytes(bad_json)
            self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
            self.assertTrue(stock_backup_dir.is_dir())

        # Deeply nested RecursionError provenance during public Installation.change() must NOT fail commit.
        prov_path.write_bytes(deep_nested)
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.assertEqual(self.install.status(self.captain), "Enabled")
        self.assertEqual(prov_path.read_bytes(), deep_nested)
        prov_path.unlink()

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

        tampered_bundle = self.root / "tampered-six-keeps.zip"
        with zipfile.ZipFile(tampered_bundle, "w") as z:
            z.writestr("manifest.json", f'{{"{lord_member}": "{lord_sha}"}}')
            z.writestr(lord_member, marshal_lord)
        with mock.patch.object(steam_scenarios, "BUNDLE", tampered_bundle):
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
                mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.assertEqual(self.install.status(self.captain), "Enabled")
        self.assertTrue(stock_profile_dir.is_dir())
        after_array_dll = (runtime / "CaptainDuel.dll").read_bytes()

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

        # 9. Post-commit provenance write or migration enumeration errors must NOT fail a committed change().
        self.install.change(self.captain, False)
        real_iterdir = Path.iterdir

        def deny_migrations(path):
            if path.name == "frontier-migrations":
                raise PermissionError("locked backup root")
            return real_iterdir(path)

        with mock.patch.object(Path, "iterdir", deny_migrations), \
                mock.patch.object(manager, "_record_controller_provenance", side_effect=PermissionError("locked provenance")), \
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

    def test_frontier_clean_lf_checkout_and_setup_inventory_match(self):
        # 1. Verify manager.py's source & Managed reference inventories exactly match Mods/CaptainDuel/setup.py.
        captured = {}

        def dry_run_csc(cmd, **kwargs):
            out_arg = next(arg for arg in cmd if arg.startswith("/out:"))
            out_path = Path(out_arg[5:])
            out_path.write_bytes(b"MZfake")
            refs = {Path(arg[3:]).name for arg in cmd if arg.startswith("/r:")}
            sources = {Path(arg).resolve() for arg in cmd[1:] if not arg.startswith("/")}
            captured[out_path.name.casefold()] = (refs, sources)
            return mock.DEFAULT

        fake_files = {
            ("game", "BepInEx/core/BepInEx.dll"): b"bep",
            ("game", "BepInEx/core/0Harmony.dll"): b"harm",
        }
        with tempfile.TemporaryDirectory(prefix="captain-inv-") as stage_dir, \
                mock.patch.object(captain.subprocess, "run", side_effect=dry_run_csc):
            captain.build(self.game / DATA, fake_files, Path(stage_dir))

        meta_files = {(ROOT / "Mods/CaptainDuel/setup.py").resolve(), (ROOT / "Shared/game.py").resolve()}
        for binary_name in ("captainduel.dll", "captainpeer.exe"):
            expected_sources = {p.resolve() for p in manager._controller_source_files(binary_name)} - meta_files
            self.assertEqual(captured[binary_name][1], expected_sources)
        managed_refs = (captured["captainduel.dll"][0] | captured["captainpeer.exe"][0]) - {
            "BepInEx.dll", "0Harmony.dll", "System.Web.Extensions.dll",
        }
        self.assertEqual(managed_refs, set(manager.VERIFIED_MANAGED_REFERENCE_HASHES))
        self.assertEqual({"BepInEx.dll", "0Harmony.dll"}, set(manager.VERIFIED_RUNTIME_REFERENCE_HASHES))

        # 2. Verify a clean LF checkout (as permitted by .gitattributes) passes provenance verification,
        # compiles/installs/archives LF static assets + compiled binaries, and prunes cleanly.
        self._copy_managed_refs()
        lf_root = (self.root / "lf-checkout").resolve()
        all_inputs = (
            set(manager._controller_source_files("captainduel.dll"))
            | set(manager._controller_source_files("captainpeer.exe"))
            | {ROOT / "Mods/PlayerSkirmish/adviser.py", ROOT / "Mods/PlayerSkirmish/replay.html"}
        )
        for src in all_inputs:
            rel = src.relative_to(ROOT)
            dest = lf_root / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(src.read_bytes().replace(b"\r\n", b"\n"))

        with mock.patch.object(manager, "ROOT", lf_root), \
                mock.patch.object(manager.shared_game, "ROOT", lf_root), \
                mock.patch.object(captain, "ROOT", lf_root), \
                mock.patch.object(captain, "HERE", lf_root / "Mods/CaptainDuel"):
            self.install.change(self.captain, True)
            runtime, _ = self.install.paths(self.captain, self.captain.units[-1])
            self.assertNotIn(b"\r\n", (runtime / "adviser.py").read_bytes())
            self.assertNotIn(b"\r\n", (runtime / "replay.html").read_bytes())
            first_dll_hash = hashlib.sha256((runtime / "CaptainDuel.dll").read_bytes()).hexdigest()
            prov = manager._load_controller_provenance(self.game)
            self.assertIn(first_dll_hash, prov.get("captainduel.dll", []))

            # Park the LF install, then upgrade from the CRLF checkout so ALL 4 LF files
            # (CaptainDuel.dll, CaptainPeer.exe, LF adviser.py, LF replay.html) are archived and pruned.
            self.install.change(self.captain, False)

        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        migrations = list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir())
        self.assertEqual(len(migrations), 1)
        self.assertTrue((migrations[0] / manager.MIGRATION_COMPLETED).is_file())
        parked_backup = migrations[0] / ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel"
        self.assertEqual({p.name for p in parked_backup.iterdir()}, set(captain.PLUGIN_FILES))
        self.assertNotIn(b"\r\n", (parked_backup / "adviser.py").read_bytes())
        self.assertNotIn(b"\r\n", (parked_backup / "replay.html").read_bytes())
        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertEqual(list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir()), [])

    def test_frontier_real_compile_records_provenance_and_prunes_parked_upgrade(self):
        source = find_game() / DATA
        if not (source / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        shutil.copytree(source / "Managed", self.game / DATA / "Managed", dirs_exist_ok=True)
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True)
        shutil.copyfile(source / "Plugins/x86_64/CrusaderDE.dll", native)

        # Real captain.build() compile #1 -> records real csc.exe output hashes in provenance.json.
        self.install.change(self.captain, True)
        runtime, _ = self.install.paths(self.captain, self.captain.units[-1])
        first_dll_hash = hashlib.sha256((runtime / "CaptainDuel.dll").read_bytes()).hexdigest()
        first_exe_hash = hashlib.sha256((runtime / "CaptainPeer.exe").read_bytes()).hexdigest()
        prov = manager._load_controller_provenance(self.game)
        self.assertIn(first_dll_hash, prov.get("captainduel.dll", []))
        self.assertIn(first_exe_hash, prov.get("captainpeer.exe", []))

        # Park and trigger real captain.build() compile #2 (fresh MVID -> distinct bytes archived from parked path).
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        migrations = list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir())
        self.assertEqual(len(migrations), 1)
        self.assertTrue((migrations[0] / manager.MIGRATION_COMPLETED).is_file())
        archived_dll = migrations[0] / ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel/CaptainDuel.dll"
        self.assertEqual(hashlib.sha256(archived_dll.read_bytes()).hexdigest(), first_dll_hash)

        # Shipped prune (no test-injected hashes) verifies and removes the archived real parked build.
        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertEqual(list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir()), [])

    def test_frontier_effective_compiler_toolchain_verification(self):
        self._copy_managed_refs()
        if not (self.game / DATA / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")

        # 1. Clean system toolchain verifies with Microsoft-signed csc.exe, csc.rsp, and framework assemblies.
        toolchain = manager._verified_compiler_toolchain()
        self.assertIsNotNone(toolchain)
        for key in (
            "toolchain:cwd",
            "toolchain:fw",
            "toolchain:csc.exe",
            "toolchain:csc.rsp",
            "toolchain:system.web.extensions.dll",
            "toolchain:mscorlib.dll",
        ):
            self.assertIn(key, toolchain)

        # 2. Redirected WINDIR (even pointing to a valid Framework64 directory) and relative WINDIR / redirected SYSTEMROOT fail closed.
        fake_win = self.root / "fake-windows"
        fake_fw = fake_win / "Microsoft.NET/Framework64/v4.0.30319"
        fake_fw.mkdir(parents=True)
        real_fw = Path(toolchain["toolchain:fw"])
        shutil.copyfile(real_fw / "csc.exe", fake_fw / "csc.exe")
        shutil.copyfile(real_fw / "csc.rsp", fake_fw / "csc.rsp")
        with mock.patch.dict(os.environ, {"WINDIR": str(fake_win)}):
            self.assertIsNone(manager._verified_compiler_toolchain())
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))
        with mock.patch.dict(os.environ, {"WINDIR": "WINDOWS"}):
            self.assertIsNone(manager._verified_compiler_toolchain())
        with mock.patch.dict(os.environ, {"SYSTEMROOT": str(fake_win)}):
            self.assertIsNone(manager._verified_compiler_toolchain())

        # 3. Compiler/CLR override environment variables fail closed.
        for env_override in (
            {"LIB": str(self.root)},
            {"DEVPATH": str(self.root)},
            {"COMPLUS_Version": "v4.0.30319"},
            {"COR_ENABLE_PROFILING": "1"},
            {"DOTNET_STARTUP_HOOKS": str(self.root / "hook.dll")},
        ):
            with self.subTest(env=env_override), mock.patch.dict(os.environ, env_override):
                self.assertIsNone(manager._verified_compiler_toolchain())

        # 4. Local csc.rsp in Path.cwd() fails closed during a real Installation.change() and preserves its backup.
        local_rsp_cwd = self.root / "local-rsp-cwd"
        local_rsp_cwd.mkdir()
        (local_rsp_cwd / "csc.rsp").write_text("/define:LOCAL_CUSTOM_BUILD\r\n", encoding="utf-8")
        orig_cwd = os.getcwd()
        os.chdir(local_rsp_cwd)
        try:
            self.assertIsNone(manager._verified_compiler_toolchain())
            self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA))
            self.install.change(self.captain, True)
        finally:
            os.chdir(orig_cwd)
        runtime, _ = self.install.paths(self.captain, self.captain.units[-1])
        custom_rsp_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertNotIn(
            hashlib.sha256(custom_rsp_dll).hexdigest(),
            manager._load_controller_provenance(self.game).get("captainduel.dll", []),
        )
        # Park and upgrade from clean cwd -> backup compiled with local csc.rsp MUST survive max_backups=0.
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        preserved = [p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == custom_rsp_dll]
        self.assertEqual(len(preserved), 1)

        # 5. Shadowed framework DLL (e.g. System.dll) in Path.cwd() fails closed because csc.exe searches cwd before fw.
        shadow_cwd = self.root / "shadow-dll-cwd"
        shadow_cwd.mkdir()
        (shadow_cwd / "System.dll").write_bytes(b"MZshadow")
        os.chdir(shadow_cwd)
        try:
            self.assertIsNone(manager._verified_compiler_toolchain())
        finally:
            os.chdir(orig_cwd)

        # 6. Strict csc.rsp parser rejects custom flags/paths/nested @response files and accepts stock csc.rsp.
        self.assertIsNotNone(manager._parse_stock_csc_rsp((real_fw / "csc.rsp").read_bytes()))
        for bad_rsp in (
            b"/r:System.dll\n/r:System.Core.dll\n/define:CUSTOM\n",
            b"/r:System.dll\n/r:System.Core.dll\n/debug+\n",
            b"/r:System.dll\n/r:System.Core.dll\n@extra.rsp\n",
            b"/r:System.dll\n/r:System.Core.dll\n/r:C:\\evil.dll\n",
            b"/r:System.dll\n/r:System.Core.dll\n/r:../evil.dll\n",
            b"/r:Accessibility.dll\n",
            b"\xff\xfeinvalid",
            b"#" * (manager.CSC_RSP_MAX_BYTES + 1),
        ):
            self.assertIsNone(manager._parse_stock_csc_rsp(bad_rsp))

        # 7. Single-handle Microsoft signature check rejects tampered PE code, tampered csc.rsp, unsigned DLL,
        # and valid non-Microsoft third-party signed executables (python.exe).
        kernel, wintrust, crypt32 = manager._win32_trust_apis()
        hcat = ctypes.wintypes.HANDLE()
        self.assertTrue(wintrust.CryptCATAdminAcquireContext2(
            ctypes.byref(hcat), ctypes.byref(manager._DRIVER_ACTION_VERIFY), "SHA256", None, 0,
        ))
        try:
            tampered_csc = self.root / "tampered-csc.exe"
            raw_csc = bytearray((real_fw / "csc.exe").read_bytes())
            raw_csc[4096] ^= 0xFF
            tampered_csc.write_bytes(bytes(raw_csc))
            self.assertEqual(
                manager._verify_microsoft_signed_and_hash(
                    tampered_csc, hcat=hcat, kernel=kernel, wintrust=wintrust, crypt32=crypt32, allow_embedded=True,
                ),
                (None, None),
            )
            tampered_rsp = self.root / "tampered-csc.rsp"
            tampered_rsp.write_bytes((real_fw / "csc.rsp").read_bytes() + b"/define:EVIL\r\n")
            self.assertEqual(
                manager._verify_microsoft_signed_and_hash(
                    tampered_rsp, hcat=hcat, kernel=kernel, wintrust=wintrust, crypt32=crypt32, allow_embedded=False,
                ),
                (None, None),
            )
            unsigned_dll = self.root / "unsigned.dll"
            unsigned_dll.write_bytes(b"MZ" + b"\x00" * 512)
            self.assertEqual(
                manager._verify_microsoft_signed_and_hash(
                    unsigned_dll, hcat=hcat, kernel=kernel, wintrust=wintrust, crypt32=crypt32, allow_embedded=True,
                ),
                (None, None),
            )
            self.assertEqual(
                manager._verify_microsoft_signed_and_hash(
                    Path(sys.executable).resolve(),
                    hcat=hcat, kernel=kernel, wintrust=wintrust, crypt32=crypt32, allow_embedded=True,
                ),
                (None, None),
            )
        finally:
            wintrust.CryptCATAdminReleaseContext(hcat, 0)

        # 8. Modified BepInEx/0Harmony runtime references passed in binaries fail closed.
        bad_binaries = {
            ("game", "BepInEx/core/BepInEx.dll"): b"custom-bepinex",
            ("game", "BepInEx/core/0Harmony.dll"): b"custom-harmony",
        }
        self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA, bad_binaries))

    def test_frontier_locked_inputs_prevent_mid_build_mutation_toctou(self):
        import threading
        from Shared.bepinex import get_loader

        self._copy_managed_refs()
        if not (self.game / DATA / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")

        # Prepare an isolated clean checkout copy so mutation/locking tests never touch the workspace repo.
        clean_root = (self.root / "locked-checkout").resolve()
        all_inputs = (
            set(manager._controller_source_files("captainduel.dll"))
            | set(manager._controller_source_files("captainpeer.exe"))
            | {ROOT / "Mods/PlayerSkirmish/adviser.py", ROOT / "Mods/PlayerSkirmish/replay.html"}
        )
        for src in all_inputs:
            dest = clean_root / src.relative_to(ROOT)
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(src.read_bytes())

        host_cs = clean_root / "Mods/CaptainDuel/Host.cs"
        asm_dll = self.game / DATA / "Managed/Assembly-CSharp.dll"
        runtime_bins = dict(get_loader())

        # 1. While _locked_verified_controller_inputs is held across real captain.build(),
        # the Windows kernel blocks concurrent writes, replaces, and unlinks on verified sources & references.
        with mock.patch.object(manager, "ROOT", clean_root), \
                mock.patch.object(manager.shared_game, "ROOT", clean_root), \
                mock.patch.object(captain, "ROOT", clean_root), \
                mock.patch.object(captain, "HERE", clean_root / "Mods/CaptainDuel"):
            with manager._locked_verified_controller_inputs(self.game / DATA, runtime_bins) as build_lock:
                self.assertIsNotNone(build_lock)
                with self.assertRaises(PermissionError):
                    host_cs.open("r+b").close()
                with self.assertRaises(PermissionError):
                    host_cs.unlink()
                alt = clean_root / "Mods/CaptainDuel/Host.cs.tmp"
                alt.write_bytes(host_cs.read_bytes())
                with self.assertRaises(PermissionError):
                    os.replace(alt, host_cs)
                alt.unlink()
                with self.assertRaises(PermissionError):
                    asm_dll.open("r+b").close()
                binaries = dict(runtime_bins)
                with tempfile.TemporaryDirectory(prefix="locked-build-") as stage_dir:
                    captain.build(self.game / DATA, binaries, Path(stage_dir))
                self.assertTrue(build_lock.verify_post_build(binaries))

            # 2. A transient file created & deleted inside Shared/Game/ during compilation fails verify_post_build().
            with manager._locked_verified_controller_inputs(self.game / DATA, runtime_bins) as build_lock:
                self.assertIsNotNone(build_lock)
                transient_cs = clean_root / "Shared/Game/TransientInjected.cs"
                transient_cs.write_bytes(b"// transient\n")
                transient_cs.unlink()
                self.assertFalse(build_lock.verify_post_build(runtime_bins))

            # 3. External writer holding Host.cs or adviser.py open for writing (even with unchanged stock bytes!)
            # MUST fail closed via FILE_SHARE_READ lock, record NO provenance, and preserve the archived backup!
            with host_cs.open("r+b"):
                self.assertIsNone(manager._verified_controller_release_digests(self.game / DATA, runtime_bins))
            adviser_py = clean_root / "Mods/PlayerSkirmish/adviser.py"
            with adviser_py.open("r+b"):
                self.install.change(self.captain, True)

        runtime, _ = self.install.paths(self.captain, self.captain.units[-1])
        editor_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertNotIn(
            hashlib.sha256(editor_dll).hexdigest(),
            manager._load_controller_provenance(self.game).get("captainduel.dll", []),
        )
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == editor_dll]), 1)

        # 4. Real Installation.change() when a transient <cwd>/csc.rsp is created & deleted mid-build
        # while the lock is active MUST fail closed via directory watch and preserve its backup!
        temp_cwd = (self.root / "transient-cwd").resolve()
        temp_cwd.mkdir()
        self.install.change(self.captain, False)
        injected = threading.Event()
        stop = threading.Event()

        def inject_transient_rsp():
            stop.wait(0.15)
            while not stop.is_set():
                try:
                    with host_cs.open("r+b"):
                        pass
                except PermissionError:
                    # _locked_verified_controller_inputs now holds the write-lock while captain.build() runs.
                    rsp = temp_cwd / "csc.rsp"
                    rsp.write_text("/define:TRANSIENT_MID_BUILD\r\n", encoding="utf-8")
                    rsp.unlink()
                    injected.set()
                    return
                stop.wait(0.01)

        orig_cwd = os.getcwd()
        worker = threading.Thread(target=inject_transient_rsp, daemon=True)
        os.chdir(temp_cwd)
        try:
            with mock.patch.object(manager, "ROOT", clean_root), \
                    mock.patch.object(manager.shared_game, "ROOT", clean_root), \
                    mock.patch.object(captain, "ROOT", clean_root), \
                    mock.patch.object(captain, "HERE", clean_root / "Mods/CaptainDuel"), \
                    mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
                worker.start()
                self.install.change(self.captain, True)
        finally:
            stop.set()
            worker.join(timeout=5)
            os.chdir(orig_cwd)

        self.assertTrue(injected.is_set())
        transient_dll = (runtime / "CaptainDuel.dll").read_bytes()
        self.assertNotIn(
            hashlib.sha256(transient_dll).hexdigest(),
            manager._load_controller_provenance(self.game).get("captainduel.dll", []),
        )
        self.install.change(self.captain, False)
        with mock.patch("manager.file_version", return_value=(1, 0, 0, 0)):
            self.install.change(self.captain, True)
        self.install.prune_frontier_migrations(max_backups=0)
        self.assertEqual(len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == transient_dll]), 1)


class Win32ProcessProbeTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="crusader-win32-probe-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)

    def test_live_win32_probe_matches_running_install_and_ignores_other_installs(self):
        current_exe = Path(sys.executable).resolve()
        paths = running_process_paths(current_exe.name)
        self.assertTrue(any(p is not None and p.resolve() == current_exe for p in paths))

        other_install = self.root / "other-install"
        other_install.mkdir()
        with mock.patch.object(manager, "GAME_EXE", current_exe.name), \
                mock.patch.object(manager.subprocess, "run", side_effect=AssertionError("subprocess must not run")):
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(current_exe.parent)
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

        # 1. Access denied on OpenProcess must fail closed (raise ValueError).
        fake, closed, _ = make_fake_kernel(4242, None, 5, lambda *a: 0)
        with mock.patch.object(manager, "_kernel32_process_api", return_value=fake):
            self.assertEqual(running_process_paths(GAME_EXE), [None])
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                manager.require_closed(game_dir)
        self.assertIn(0x1001, closed)

        # 2. ERROR_INVALID_PARAMETER (87) means process already exited -> ignored cleanly.
        fake, closed, _ = make_fake_kernel(4242, None, manager.ERROR_INVALID_PARAMETER, lambda *a: 0)
        with mock.patch.object(manager, "_kernel32_process_api", return_value=fake):
            self.assertEqual(running_process_paths(GAME_EXE), [])
            manager.require_closed(game_dir)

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
            manager.require_closed(self.root / "OtherInstall")
        self.assertEqual(state["query_calls"], 4)  # 2 per call across 2 require_closed calls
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
