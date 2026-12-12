"""Run on Windows with: py -3 -B -m unittest discover -s ModLoader."""
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest import mock
import zipfile

from manager import captain, DATA, GAME_EXE, Installation, find_game, import_mod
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


if __name__ == "__main__":
    unittest.main()
