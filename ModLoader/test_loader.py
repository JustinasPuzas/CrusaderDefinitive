"""Run on Windows with: py -3 -B -m unittest discover -s ModLoader."""
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest import mock
import zipfile

from manager import DATA, GAME_EXE, Installation, find_game, import_mod
from packages import ROOT, FRONTIER_LORDS, builtins, library, lord_folder, package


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
        self.captain, self.terrain = (mods[key] for key in ("captain", "terrain"))
        self.lords = lord_folder(ROOT / "CustomLords/Hard Lords", hard_lords=True)
        # The live process check is tested separately. All writes use the fake install.
        guard = mock.patch("manager.require_closed")
        guard.start()
        self.addCleanup(guard.stop)

    def test_marshal_picker_adopts_the_existing_lord_and_installs_its_controller(self):
        mods, issues = library()
        self.assertFalse(issues)
        lord, = [m for m in mods if m.title == "The March Marshal"]
        self.assertFalse(any(m.title == "March Marshal Controller" for m in mods))
        self.assertEqual(lord.units[0].owner, "import-bb568e9446a3d8df")
        profile = lord_folder(lord.source)
        self.install.change(profile, True)
        live_lord, _ = self.install.paths(profile, profile.units[0])
        castle = live_lord / "March Gate.aivjson"
        castle.write_bytes(b"my castle")
        self.assertEqual(self.install.status(lord), "Mixed")
        data = find_game() / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(data, native)
        self.install.change(lord, True)
        self.assertEqual(self.install.status(lord), "Enabled")
        live, parked = self.install.paths(lord, lord.units[0])
        with zipfile.ZipFile(lord.companion) as archive:
            for name in ("MarchMarshal.dll", "MarchMarshalPeer.exe"):
                self.assertEqual((live / name).read_bytes(), archive.read(name))
        self.assertEqual(castle.read_bytes(), b"my castle")
        self.install.change(lord, False)
        self.assertTrue((parked / "MarchMarshalPeer.exe").is_file())
        self.assertEqual(self.install.status(lord), "Disabled")
        (parked / "MarchMarshal.dll").write_bytes(b"old controller")
        self.assertEqual(self.install.status(lord), "Update available")
        self.install.change(lord, True)
        self.assertEqual(self.install.status(lord), "Enabled")
        with zipfile.ZipFile(lord.companion) as archive:
            self.assertEqual((live / "MarchMarshal.dll").read_bytes(), archive.read("MarchMarshal.dll"))
        backup, = (self.game / ".crusader-mod-loader/marshal-upgrades").rglob("MarchMarshal.dll")
        self.assertEqual(backup.read_bytes(), b"old controller")
        self.assertEqual(castle.read_bytes(), b"my castle")

    def test_frontier_pack_keeps_legacy_files_receipts_and_guides(self):
        mods, issues = library()
        self.assertFalse(issues)
        pack, = [mod for mod in mods if mod.key == "frontier-lords"]
        self.assertEqual([u.name for u in pack.units if u.area == "lords"], list(FRONTIER_LORDS))
        self.assertEqual(pack.units[-1].files, ("FrontierDefences.dll", "CastleSurvey.exe"))
        self.assertNotIn("hard-lords", [mod.key for mod in mods])
        first, second = [lord_folder(folder) for folder in pack.roster[:2]]
        self.install.change(first, True)
        self.install.change(second, True)
        self.install.change(second, False)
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
        _, binaries = self.install.paths(pack, pack.units[-1])
        (binaries / "CastleSurvey.exe").write_bytes(b"old survey")
        self.assertEqual(self.install.status(pack), "Update available")
        self.install.change(pack, True)
        self.assertEqual(self.install.status(pack), "Enabled")
        self.assertEqual((old_active.parent / second.units[0].name / edited.name).read_bytes(), b"edited castle")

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
            live, _ = self.install.paths(mod, mod.units[0])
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
