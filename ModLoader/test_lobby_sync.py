import json
from pathlib import Path
import shutil
import tempfile
import unittest
from types import SimpleNamespace
from unittest import mock
import zipfile

import lobby_helper
import steam_scenarios
from lobby_sync import BRIDGE, SYNC, apply_pack, describe, prepare, restore, session_file, snapshot, validate_manifest, write_pack
from manager import DATA, GAME_EXE, Installation, captain, file_version, find_game
from packages import ROOT, FRONTIER_LORDS, frontier_lords


class LobbySyncTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="lobby-peers-")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.host = self.peer("host")
        self.guest = self.peer("guest")
        self.file = self.root / "lobby.zip"
        for target in ["lobby_sync.require_closed", "manager.require_closed"]:
            patch = mock.patch(target)
            patch.start()
            self.addCleanup(patch.stop)

    def peer(self, name):
        install = Installation(self.root / name / "game", self.root / name / "profile")
        for relative in [GAME_EXE, DATA + "/Managed/Assembly-CSharp.dll", DATA + "/Plugins/x86_64/CrusaderDE.dll"]:
            self.put(install.game / relative, b"same test build")
        return install

    @staticmethod
    def put(path, data):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return path

    def test_mismatched_peers_match_and_restore(self):
        for peer, version in [(self.host, b"host plugin"), (self.guest, b"guest plugin")]:
            self.put(peer.game / "BepInEx/plugins/Archer/main.dll", version)
            self.put(peer.game / "BepInEx/plugins" / BRIDGE, b"bridge")
        self.put(self.host.game / "BepInEx/plugins/Archer/data/config.ini", b"host config")
        self.put(self.host.profile / "CustomLords/Guest Knight/Guest Knight.lordjson", b"lord")
        extra = self.put(self.guest.game / "BepInEx/plugins/GuestOnly.dll", b"extra")
        save = self.put(self.guest.profile / "Saves/My game.sav", b"private")
        sig, units = write_pack(self.host, self.file)
        self.assertEqual({u["name"] for u in units}, {"Archer", "Guest Knight"})
        apply_pack(self.guest, self.file, sig)
        self.assertEqual(write_pack(self.guest, self.root / "again.zip")[0], sig)
        self.assertFalse(extra.exists())
        self.assertEqual(save.read_bytes(), b"private")
        # Switching lobbies preserves the original baseline.
        self.put(self.host.game / "BepInEx/plugins/Archer/main.dll", b"changed host")
        sig, _ = write_pack(self.host, self.file)
        apply_pack(self.guest, self.file, sig)
        restore(self.guest)
        self.assertEqual(extra.read_bytes(), b"extra")
        self.assertEqual((self.guest.game / "BepInEx/plugins/Archer/main.dll").read_bytes(), b"guest plugin")
        self.assertFalse((self.guest.profile / "CustomLords/Guest Knight").exists())
        self.assertFalse(session_file(self.guest).exists())

    def test_damage_or_build_mismatch_never_replaces_local_mods(self):
        plugin = "BepInEx/plugins/Example.dll"
        self.put(self.host.game / plugin, b"host")
        local = self.put(self.guest.game / plugin, b"mine")
        sig, _ = write_pack(self.host, self.file)
        with self.assertRaisesRegex(ValueError, "manifest differs"):
            apply_pack(self.guest, self.file, "a" * 64)
        bad = self.root / "damaged.zip"
        with zipfile.ZipFile(self.file) as z, zipfile.ZipFile(bad, "w") as out:
            for name in z.namelist():
                out.writestr(name, b"wrong" if name.startswith("files/") else z.read(name))
        with self.assertRaisesRegex(ValueError, "Damaged"):
            apply_pack(self.guest, bad, sig)
        (self.guest.game / DATA / "Plugins/x86_64/CrusaderDE.dll").write_bytes(b"another build")
        with self.assertRaisesRegex(ValueError, "same Crusader"):
            apply_pack(self.guest, self.file, sig)
        self.assertEqual(local.read_bytes(), b"mine")
        self.assertFalse(session_file(self.guest).exists())

    def test_invalid_destinations(self):
        for area, name, f in [("plugins", "../Managed", "x.dll"), ("lords", "Lord", "../evil.png"),
                              ("plugins", BRIDGE, ""), ("plugins", "folder", BRIDGE),
                              ("plugins", "CaptainDuel", "captain-install.json"), ("profile", "Saves", "game.sav")]:
            with self.subTest(name=name), self.assertRaises(ValueError):
                validate_manifest(json.dumps({"version": 1, "build": "0"*64, "units": [
                    {"area": area, "name": name, "files": {f: "1"*64}}]}).encode())

    def test_wide_invite_from_empty_guest_then_restore(self):
        real = find_game() / DATA / "Plugins/x86_64/CrusaderDE.dll"
        if not real.is_file():
            self.skipTest("Supported native game unavailable")
        for peer in [self.host, self.guest]:
            shutil.copyfile(real, peer.game / DATA / "Plugins/x86_64/CrusaderDE.dll")
        extra = self.put(self.guest.game / "BepInEx/plugins/Guest.dll", b"solo")
        map_name = "Six Keeps Crossing 1600.map"
        original = self.put(self.guest.profile / "Maps" / map_name, b"my local version")
        self.put(self.host.game / "BepInEx/plugins/Enabled.dll", b"host")
        with steam_scenarios.Release() as release:
            release.add_markers(self.guest)
            self.assertEqual(original.read_bytes(), b"my local version")
            self.assertFalse(release.ready(self.guest))
            release.enable_host(self.host)
            snapshot(self.host)
            state = self.host.game / SYNC
            sig = (state / "wide-offer.txt").read_text()
            self.assertNotEqual((state / "offer.txt").read_text().splitlines()[0], sig)
            with zipfile.ZipFile(state / "wide.zip") as z:
                manifest = json.loads(z.read("manifest.json"))
                self.assertEqual(manifest["scenario"], steam_scenarios.RELEASE)
                self.assertEqual([u["name"] for u in manifest["units"]], ["Enabled.dll"])
                self.assertEqual(len(z.namelist()), 2)
            with zipfile.ZipFile(state / "out.zip") as z:
                normal = json.loads(z.read("manifest.json"))
                self.assertNotIn("scenario", normal)
                self.assertNotIn(steam_scenarios.PLUGIN, [u["name"] for u in normal["units"]])
            guest_state = self.guest.game / SYNC
            guest_state.mkdir(parents=True, exist_ok=True)
            incoming = guest_state / ("7"*32 + ".zip")
            shutil.copyfile(state / "wide.zip", incoming)
            args = SimpleNamespace(hash=sig, pid=100, lobby=81, game=self.guest.game, file=incoming.name)
            def start(uri):
                self.assertEqual(uri, "steam://rungameid/3024040")
                self.assertEqual((guest_state / "rejoin.txt").read_text(), "81")
                token = (guest_state / "rejoin-session.txt").read_text().strip()
                self.assertEqual(token, json.loads(session_file(self.guest).read_bytes())["token"])
                self.assertEqual((guest_state / "wide-offer.txt").read_text(), sig)
                self.assertTrue(release.ready(self.guest))
                self.assertFalse(extra.exists())
                (guest_state / "rejoin-process.txt").write_text("81 101 " + token)

            with mock.patch("argparse.ArgumentParser.parse_args", return_value=args), \
                    mock.patch.object(lobby_helper, "Installation", return_value=self.guest), \
                    mock.patch.object(lobby_helper, "wait_for_game"), mock.patch.object(lobby_helper, "require_closed"), \
                    mock.patch.object(lobby_helper, "prepare", side_effect=snapshot), mock.patch("os.startfile", side_effect=start):
                lobby_helper.main()
            self.assertFalse(release.ready(self.guest))
            self.assertFalse((guest_state / "wide-offer.txt").exists())
            self.assertEqual(original.read_bytes(), b"my local version")
            self.assertEqual(extra.read_bytes(), b"solo")

    def test_reject_foreign_scenario_before_changing_guest(self):
        from lobby_sync import digest
        from Shared.game import NATIVE_SHA256
        raw = json.dumps(dict(version=2, scenario="another release", build=NATIVE_SHA256, units=[])).encode()
        with zipfile.ZipFile(self.file, "w") as z:
            z.writestr("manifest.json", raw)
        with self.assertRaisesRegex(ValueError, "same Steam loader release"):
            apply_pack(self.guest, self.file, digest(raw))
        self.assertFalse(session_file(self.guest).exists())

    def test_restart_handoff_restores_only_after_the_steam_game_exits(self):
        remote = self.put(self.host.game / "BepInEx/plugins/LobbyExample.dll", b"host file")
        directory = self.guest.game / SYNC
        directory.mkdir(parents=True)
        archive = directory / ("a"*32 + ".zip")
        sig, _ = write_pack(self.host, archive)
        args = SimpleNamespace(hash=sig, pid=100, lobby=109775241234567891,
                               game=self.guest.game, file=archive.name)
        calls = []

        def start(uri):
            self.assertEqual(uri, "steam://rungameid/3024040")
            self.assertEqual((directory / "rejoin.txt").read_text(), str(args.lobby))
            token = (directory / "rejoin-session.txt").read_text().strip()
            self.assertEqual(token, json.loads(session_file(self.guest).read_bytes())["token"])
            (directory / "rejoin-process.txt").write_text(str(args.lobby) + " 221 " + token)

        def wait(pid, timeout):
            calls.append(pid)
            if pid == 221:
                self.assertEqual((self.guest.game / "BepInEx/plugins" / remote.name).read_bytes(), b"host file")
                self.assertTrue(session_file(self.guest).is_file())

        with mock.patch("argparse.ArgumentParser.parse_args", return_value=args), \
                mock.patch.object(lobby_helper, "Installation", return_value=self.guest), \
                mock.patch.object(lobby_helper, "wait_for_game", side_effect=wait), \
                mock.patch.object(lobby_helper, "require_closed"), \
                mock.patch.object(lobby_helper, "prepare", side_effect=snapshot), mock.patch("os.startfile", side_effect=start):
            lobby_helper.main()
        self.assertEqual(calls, [100, 221])
        self.assertFalse(session_file(self.guest).exists())
        self.assertFalse(archive.exists())
        self.assertFalse((self.guest.game / "BepInEx/plugins" / remote.name).exists())

    def test_failing_activation_restores_all_units(self):
        for name in ("A.dll", "B.dll"):
            self.put(self.host.game / "BepInEx/plugins" / name, b"host")
            self.put(self.guest.game / "BepInEx/plugins" / name, b"original")
        sig, _ = write_pack(self.host, self.file)
        rename = Path.rename

        def locked(src, dst):
            if src.parent.name == "new" and src.name == "B.dll":
                raise PermissionError("locked")
            return rename(src, dst)

        with mock.patch.object(Path, "rename", locked), self.assertRaises(PermissionError):
            apply_pack(self.guest, self.file, sig)
        self.assertFalse(session_file(self.guest).exists())
        for name in ("A.dll", "B.dll"):
            self.assertEqual((self.guest.game / "BepInEx/plugins" / name).read_bytes(), b"original")

    def test_prepare_new_guest_and_upgrade_frontier_controller(self):
        real = find_game()
        if not (real / GAME_EXE).exists():
            self.skipTest("Crusader game assemblies unavailable")
        shutil.copytree(real / DATA / "Managed", self.host.game / DATA / "Managed", dirs_exist_ok=True)
        shutil.copyfile(real / DATA / "Plugins/x86_64/CrusaderDE.dll", self.host.game / DATA / "Plugins/x86_64/CrusaderDE.dll")
        prepare(self.host)
        self.assertTrue((self.host.game / "BepInEx/plugins" / BRIDGE).read_bytes().startswith(b"MZ"))
        self.assertEqual(describe(self.host), [])
        mod = frontier_lords(ROOT / "CustomLords")
        runtime, _ = self.host.paths(mod, mod.units[-1])
        for name in mod.units[-1].files:
            self.put(runtime / name, b"old")
        lord, _ = self.host.paths(mod, mod.units[0])
        for name in mod.units[0].files:
            self.put(lord / name, b"edited")
        retired = self.host.profile / "CustomLords/The Captain - Local Duel/The Captain - Local Duel.lordjson"
        self.put(retired, b"edited legacy profile")
        self.assertEqual(self.host.status(mod), "Update available")
        self.host.change(mod, False)
        self.assertFalse(runtime.exists())
        self.host.change(mod, True)
        self.assertEqual(self.host.status(mod), "Enabled")
        self.assertEqual(file_version(runtime / "CaptainDuel.dll"), tuple(map(int, captain.PLUGIN_VERSION.split("."))))
        for name in mod.units[0].files:
            self.assertEqual((lord / name).read_bytes(), b"edited")
        self.assertFalse(retired.exists())
        sig, units = write_pack(self.host, self.file)
        self.assertEqual({u["name"] for u in units if u["area"] == "lords"}, set(FRONTIER_LORDS))
        self.assertEqual(set(next(u for u in units if u["area"] == "plugins")["files"]), set(mod.units[-1].files))
        self.assertTrue((self.host.game / SYNC / "helper.txt").is_file())
        shutil.copyfile(self.host.game / DATA / "Plugins/x86_64/CrusaderDE.dll",
                        self.guest.game / DATA / "Plugins/x86_64/CrusaderDE.dll")
        apply_pack(self.guest, self.file, sig)
        guest_runtime, _ = self.guest.paths(mod, mod.units[-1])
        self.assertEqual(self.guest.status(mod), "Enabled")
        for name in mod.units[-1].files:
            self.assertEqual((runtime / name).read_bytes(), (guest_runtime / name).read_bytes())
        restore(self.guest)
        self.assertEqual(self.guest.status(mod), "Available")
