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
        stock_adviser_bytes = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
        stock_replay_bytes = (ROOT / "Mods/PlayerSkirmish/replay.html").read_bytes()
        manager._record_controller_provenance(
            self.game, {"captainduel.dll": hashlib.sha256(verified_ctrl_bytes).hexdigest()}
        )

        for index, tx_id in enumerate(ids):
            stamp = 1_700_000_000 + index * 100
            # Alternate active and parked controller backup layouts with verified stock bytes.
            if index % 2 == 0:
                g_dir = game_migrations / tx_id / "BepInEx/plugins/CaptainDuel"
            else:
                g_dir = game_migrations / tx_id / ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel"
            g_dir.mkdir(parents=True)
            (g_dir / "CaptainDuel.dll").write_bytes(verified_ctrl_bytes)
            (g_dir / "adviser.py").write_bytes(stock_adviser_bytes)
            (g_dir / "replay.html").write_bytes(stock_replay_bytes)
            os.utime(game_migrations / tx_id, (stamp, stamp))

            # Complete unmodified Six Keeps release retired lord folder.
            p_dir = profile_migrations / tx_id / "CustomLords/The March Marshal"
            p_dir.mkdir(parents=True)
            (p_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
            (p_dir / "March Gate.aivjson").write_bytes(marshal_castle)
            os.utime(profile_migrations / tx_id, (stamp, stamp))

        # Game backups that MUST NEVER be pruned (oldest timestamps):
        # 1. Arbitrary/unknown DLL bytes (no verified provenance).
        unknown_dll_id = "f" * 32
        unknown_dll = game_migrations / unknown_dll_id / "BepInEx/plugins/CaptainDuel/CaptainDuel.dll"
        unknown_dll.parent.mkdir(parents=True)
        unknown_dll.write_bytes(b"custom-user-built-dll")
        os.utime(game_migrations / unknown_dll_id, (1_500_000_000, 1_500_000_000))

        # 2. Edited adviser/replay scripts (even if mirrored in a temp edited checkout).
        edited_script_id = "d" * 32
        edited_adviser_bytes = stock_adviser_bytes + b"\n# player edit\n"
        es_dir = (game_migrations / edited_script_id /
                  ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel")
        es_dir.mkdir(parents=True)
        (es_dir / "adviser.py").write_bytes(edited_adviser_bytes)
        (es_dir / "replay.html").write_bytes(stock_replay_bytes)
        os.utime(game_migrations / edited_script_id, (1_500_000_000, 1_500_000_000))

        # 3. Retired legacy plugin binary with no immutable release provenance.
        retired_bin_id = "c" * 32
        retired_bin = game_migrations / retired_bin_id / "BepInEx/plugins/CML-March Marshal/MarchMarshal.dll"
        retired_bin.parent.mkdir(parents=True)
        retired_bin.write_bytes(b"legacy-marshal-dll")
        os.utime(game_migrations / retired_bin_id, (1_500_000_000, 1_500_000_000))

        # Profile backups that MUST NEVER be pruned (oldest timestamps):
        # 1. User-edited castle bytes (also placed in a matching edited checkout CustomLords/ copy).
        edited_id = "e" * 32
        edited_iron_castle = b'{"edited":"matching source and profile edit"}'
        ed_dir = profile_migrations / edited_id / "CustomLords/The Iron Warden"
        ed_dir.mkdir(parents=True)
        (ed_dir / "The Iron Warden.lordjson").write_bytes(iron_lord)
        (ed_dir / "Iron Gate.aivjson").write_bytes(edited_iron_castle)
        (ed_dir / "avatar.png").write_bytes(iron_avatar)
        os.utime(profile_migrations / edited_id, (1_500_000_000, 1_500_000_000))
        # Mirror the same edit in a temp editable CustomLords/ tree to confirm source edits never authorize deletion.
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
        os.utime(profile_migrations / renamed_file_id, (1_500_000_000, 1_500_000_000))

        # 3. Extra stock file added into a stock lord folder.
        added_stock_id = "a" * 32
        as_dir = profile_migrations / added_stock_id / "CustomLords/The March Marshal"
        as_dir.mkdir(parents=True)
        (as_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (as_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        (as_dir / "Iron Gate.aivjson").write_bytes(iron_castle)
        os.utime(profile_migrations / added_stock_id, (1_500_000_000, 1_500_000_000))

        # 4. Substituted stock avatar (Kestrel's avatar inside Iron Warden).
        subst_id = "9" * 32
        sub_dir = profile_migrations / subst_id / "CustomLords/The Iron Warden"
        sub_dir.mkdir(parents=True)
        (sub_dir / "The Iron Warden.lordjson").write_bytes(iron_lord)
        (sub_dir / "Iron Gate.aivjson").write_bytes(iron_castle)
        (sub_dir / "avatar.png").write_bytes(kestrel_avatar)
        os.utime(profile_migrations / subst_id, (1_500_000_000, 1_500_000_000))

        # 5. Incomplete stock lord (missing March Gate.aivjson).
        partial_id = "8" * 32
        part_dir = profile_migrations / partial_id / "CustomLords/The March Marshal"
        part_dir.mkdir(parents=True)
        (part_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        os.utime(profile_migrations / partial_id, (1_500_000_000, 1_500_000_000))

        # 6. Renamed lord folder containing unmodified stock files.
        renamed_dir_id = "7" * 32
        rd_dir = profile_migrations / renamed_dir_id / "CustomLords/Backup copy"
        rd_dir.mkdir(parents=True)
        (rd_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
        (rd_dir / "March Gate.aivjson").write_bytes(marshal_castle)
        os.utime(profile_migrations / renamed_dir_id, (1_500_000_000, 1_500_000_000))

        # Default prune (no test-injected verified_controller) bounds BOTH verified game backups
        # (active & parked) and verified Six Keeps profile backups while preserving every edited/unknown backup.
        preserved_id = ids[0]
        removed = self.install.prune_frontier_migrations(max_backups=3, preserve_id=preserved_id)
        self.assertEqual(removed, 10)  # 5 old verified game backups + 5 old verified profile backups
        self.assertEqual(
            {p.name for p in game_migrations.iterdir()},
            {preserved_id, ids[-2], ids[-1], unknown_dll_id, edited_script_id, retired_bin_id},
        )
        self.assertEqual(
            {p.name for p in profile_migrations.iterdir()},
            {preserved_id, ids[-2], ids[-1], edited_id, renamed_file_id, added_stock_id, subst_id, partial_id, renamed_dir_id},
        )
        self.assertEqual(unknown_dll.read_bytes(), b"custom-user-built-dll")
        self.assertEqual((es_dir / "adviser.py").read_bytes(), edited_adviser_bytes)
        self.assertEqual((ed_dir / "Iron Gate.aivjson").read_bytes(), edited_iron_castle)

    def test_frontier_shipped_workflow_prunes_verified_game_backups_and_preserves_edited_checkouts(self):
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(find_game() / DATA / "Plugins/x86_64/CrusaderDE.dll", native)

        stock_adviser = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
        stock_replay = (ROOT / "Mods/PlayerSkirmish/replay.html").read_bytes()
        state = {"bin": b"stock-bin-0", "adviser": stock_adviser, "replay": stock_replay}

        def build(data, files, stage):
            files["game", "BepInEx/plugins/CaptainDuel/CaptainDuel.dll"] = state["bin"]
            files["game", "BepInEx/plugins/CaptainDuel/CaptainPeer.exe"] = state["bin"] + b"-peer"
            files["game", "BepInEx/plugins/CaptainDuel/adviser.py"] = state["adviser"]
            files["game", "BepInEx/plugins/CaptainDuel/replay.html"] = state["replay"]

        def version_of(path):
            return tuple(map(int, captain.PLUGIN_VERSION.split("."))) if path.read_bytes() == state["bin"] else (1, 0, 0, 0)

        game_migrations = self.game / ".crusader-mod-loader/frontier-migrations"
        with mock.patch("manager.captain.build", side_effect=build), \
                mock.patch("manager.file_version", side_effect=version_of):
            # 1. Shipped workflow with unmodified release sources: alternating active & parked upgrades
            # automatically record provenance and bound game-side backups WITHOUT any injected digests.
            self.install.change(self.captain, True)
            for step in range(1, manager.MAX_MIGRATION_BACKUPS + 4):
                if step % 2 == 1:
                    self.install.change(self.captain, False)
                    self.assertEqual(self.install.status(self.captain), "Disabled")
                state["bin"] = f"stock-bin-{step}".encode()
                self.install.change(self.captain, True)
                self.assertEqual(self.install.status(self.captain), "Enabled")

            self.assertEqual(len(list(game_migrations.iterdir())), manager.MAX_MIGRATION_BACKUPS)
            self.assertTrue(any(game_migrations.rglob(".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel/CaptainDuel.dll")))
            self.assertTrue(any(
                p.parent.parts[-3:] == ("BepInEx", "plugins", "CaptainDuel") and "disabled" not in p.parts
                for p in game_migrations.rglob("CaptainDuel.dll")
            ))

            # 2. Edited checkout C# source (Host.cs modified) must NOT record provenance and MUST NOT be pruned.
            edited_host = self.root / "edited-Host.cs"
            edited_host.write_bytes((ROOT / "Mods/CaptainDuel/Host.cs").read_bytes() + b"\n// user edit\n")
            real_sources = manager._controller_source_files

            def patched_sources(name_cf):
                paths = list(real_sources(name_cf))
                if name_cf == "captainduel.dll":
                    return [edited_host if p.name == "Host.cs" else p for p in paths]
                return paths

            self.install.change(self.captain, False)
            state["bin"] = b"edited-checkout-bin"
            with mock.patch.object(manager, "_controller_source_files", side_effect=patched_sources):
                self.install.change(self.captain, True)

            # Park edited build and upgrade back to unmodified stock -> edited build is archived from parked layout.
            self.install.change(self.captain, False)
            state["bin"] = b"stock-after-edited"
            self.install.change(self.captain, True)
            edited_archived = [
                p for p in game_migrations.rglob("CaptainDuel.dll")
                if p.read_bytes() == b"edited-checkout-bin"
            ]
            self.assertEqual(len(edited_archived), 1)
            self.assertIn("disabled", edited_archived[0].parts)

            # Even max_backups=0 deletes all verified stock backups while preserving the edited checkout build.
            self.install.prune_frontier_migrations(max_backups=0)
            remaining = list(game_migrations.iterdir())
            self.assertEqual(len(remaining), 1)
            self.assertEqual(edited_archived[0].read_bytes(), b"edited-checkout-bin")

            # 3. Edited adviser.py output must NOT record provenance and MUST be preserved.
            self.install.change(self.captain, False)
            state["bin"] = b"bin-with-edited-adviser"
            state["adviser"] = stock_adviser + b"\n# edited adviser\n"
            self.install.change(self.captain, True)
            self.install.change(self.captain, False)
            state["bin"] = b"stock-after-adviser-edit"
            state["adviser"] = stock_adviser
            self.install.change(self.captain, True)
            self.install.prune_frontier_migrations(max_backups=0)
            self.assertEqual(
                len([p for p in game_migrations.rglob("CaptainDuel.dll") if p.read_bytes() == b"bin-with-edited-adviser"]),
                1,
            )

            # 4. Malformed provenance.json (JSON array, unknown key, invalid hex) fails closed without deleting or raising.
            prov_path = manager._provenance_path(self.game)
            stock_backup_dir = game_migrations / ("2" * 32) / "BepInEx/plugins/CaptainDuel"
            stock_backup_dir.mkdir(parents=True)
            (stock_backup_dir / "CaptainDuel.dll").write_bytes(b"stock-after-adviser-edit")
            for bad_json in (
                b'["array"]',
                b'{"adviser.py": ["' + hashlib.sha256(stock_adviser).hexdigest().encode() + b'"]}',
                b'{"captainduel.dll": ["not-a-sha256"]}',
                b'{corrupt',
            ):
                prov_path.write_bytes(bad_json)
                self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
                self.assertTrue(stock_backup_dir.is_dir())
            prov_path.unlink()

            # 5. Tampered Six Keeps bundle, non-dict JSON root, AND malformed manifest row must ALL fail closed.
            with steam_scenarios.Release() as release:
                marshal_lord = release.archive.read("profile/CustomLords/The March Marshal/The March Marshal.lordjson")
                marshal_castle = release.archive.read("profile/CustomLords/The March Marshal/March Gate.aivjson")
            stock_profile_dir = self.install.profile / ".crusader-mod-loader/frontier-migrations" / ("1" * 32) / "CustomLords/The March Marshal"
            stock_profile_dir.mkdir(parents=True)
            (stock_profile_dir / "The March Marshal.lordjson").write_bytes(marshal_lord)
            (stock_profile_dir / "March Gate.aivjson").write_bytes(marshal_castle)

            tampered_bundle = self.root / "tampered-six-keeps.zip"
            with zipfile.ZipFile(tampered_bundle, "w") as z:
                z.writestr("manifest.json", '{"profile/CustomLords/The March Marshal/The March Marshal.lordjson": "' + ("0" * 64) + '"}')
            with mock.patch.object(steam_scenarios, "BUNDLE", tampered_bundle):
                self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
            self.assertTrue(stock_profile_dir.is_dir())

            # Non-dict JSON root (JSON array) in pinned release manifest must NOT raise AttributeError during change().
            array_bundle = self.root / "array-manifest.zip"
            with zipfile.ZipFile(array_bundle, "w") as z:
                z.writestr("manifest.json", '["not", "a", "dict"]')
            array_sha = hashlib.sha256(array_bundle.read_bytes()).hexdigest()
            self.install.change(self.captain, False)
            state["bin"] = b"stock-after-array-manifest"
            with mock.patch.object(steam_scenarios, "BUNDLE", array_bundle), \
                    mock.patch.object(steam_scenarios, "RELEASE", array_sha):
                self.install.change(self.captain, True)
            self.assertEqual(self.install.status(self.captain), "Enabled")
            self.assertTrue(stock_profile_dir.is_dir())

            # Pinned bundle with valid lord rows PLUS one malformed digest row must fail closed (no partial baseline).
            partial_bad_bundle = self.root / "partial-bad-manifest.zip"
            with zipfile.ZipFile(partial_bad_bundle, "w") as z:
                z.writestr("manifest.json", (
                    '{"profile/CustomLords/The March Marshal/The March Marshal.lordjson": "'
                    + hashlib.sha256(marshal_lord).hexdigest()
                    + '", "profile/CustomLords/The March Marshal/March Gate.aivjson": "'
                    + hashlib.sha256(marshal_castle).hexdigest()
                    + '", "profile/CustomLords/Other/broken.txt": "not-a-valid-sha256"}'
                ))
            partial_bad_sha = hashlib.sha256(partial_bad_bundle.read_bytes()).hexdigest()
            with mock.patch.object(steam_scenarios, "BUNDLE", partial_bad_bundle), \
                    mock.patch.object(steam_scenarios, "RELEASE", partial_bad_sha):
                self.assertEqual(manager._stock_lord_manifests(), {})
                self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 0)
            self.assertTrue(stock_profile_dir.is_dir())

            # 6. Post-commit provenance write or migration enumeration errors must NOT fail a committed change().
            self.install.change(self.captain, False)
            state["bin"] = b"stock-with-locked-postcommit"
            real_iterdir = Path.iterdir

            def deny_migrations(path):
                if path.name == "frontier-migrations":
                    raise PermissionError("locked backup root")
                return real_iterdir(path)

            with mock.patch.object(Path, "iterdir", deny_migrations), \
                    mock.patch.object(manager, "_record_controller_provenance", side_effect=PermissionError("locked provenance")):
                self.install.change(self.captain, True)
            self.assertEqual(self.install.status(self.captain), "Enabled")

            # 7. An os.walk failure on a verified game or profile backup must fail closed (keep both backups).
            verified_game_backup = next(
                p.parents[6] for p in game_migrations.rglob("CaptainDuel.dll")
                if p.read_bytes() == b"stock-after-array-manifest"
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
        archived_dll = migrations[0] / ".crusader-mod-loader/disabled/captain/BepInEx/plugins/CaptainDuel/CaptainDuel.dll"
        self.assertEqual(hashlib.sha256(archived_dll.read_bytes()).hexdigest(), first_dll_hash)

        # Shipped prune (no test-injected hashes) verifies and removes the archived real parked build.
        self.assertEqual(self.install.prune_frontier_migrations(max_backups=0), 1)
        self.assertEqual(list((self.game / ".crusader-mod-loader/frontier-migrations").iterdir()), [])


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
