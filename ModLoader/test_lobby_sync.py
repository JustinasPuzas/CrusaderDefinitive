import ctypes
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest import mock
import uuid
import zipfile

import lobby_helper
import lobby_sync
import manager
import steam_scenarios
from lobby_sync import (
    BRIDGE, MAX_RETAINED_SESSIONS, SESSION_COMPLETED, SYNC, apply_pack, describe, digest,
    plugin_dll_hashes, prepare, prune_sessions, restore, session_file, snapshot,
    trusted_hosts, validate_manifest, write_pack,
)
from manager import DATA, GAME_EXE, NO_WINDOW, Installation, captain, file_version, find_game
from packages import ROOT, FRONTIER_LORDS, frontier_lords
from Shared.game import framework_dir

_REAL_REQUIRE_CLOSED = manager.require_closed


class LobbySyncTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="lobby-peers-")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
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
        # Switching lobbies activates the second pack cleanly and preserves the original baseline.
        self.put(self.host.game / "BepInEx/plugins/Archer/main.dll", b"changed host")
        sig2, _ = write_pack(self.host, self.file)
        self.assertNotEqual(sig2, sig)
        apply_pack(self.guest, self.file, sig2)
        self.assertEqual((self.guest.game / "BepInEx/plugins/Archer/main.dll").read_bytes(), b"changed host")
        self.assertEqual(write_pack(self.guest, self.root / "second.zip")[0], sig2)
        snapshot(self.guest)
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], sig2)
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

    def test_plugin_hashes_and_trusted_hosts_cover_v2_and_legacy_records(self):
        guest_id = 76561198000000001
        host_id = 76561198000000002
        host_id_2 = 76561198000000003
        self.put(self.host.game / "BepInEx/plugins/Solo.dll", b"solo-v1")
        self.put(self.host.game / "BepInEx/plugins/Pack/core.dll", b"core-v1")
        self.put(self.host.game / "BepInEx/plugins/Pack/readme.txt", b"notes")
        self.put(self.host.profile / "CustomLords/Guest Knight/Guest Knight.lordjson", b"lord")
        sig1, units1 = write_pack(self.host, self.file)
        plugins1 = plugin_dll_hashes(units1)
        self.assertEqual(plugins1, sorted([digest(b"solo-v1"), digest(b"core-v1")]))

        snapshot(self.host)
        self.assertEqual((self.host.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], sig1)
        self.assertEqual((self.host.game / SYNC / "offer-plugins.txt").read_text(encoding="utf-8").splitlines(), plugins1)

        lobby_dir = self.guest.game / SYNC
        legacy_path = self.put(lobby_dir / f"trusted-{guest_id}-{host_id}.txt", b"")
        v2_path = self.put(lobby_dir / f"trusted-v2-{guest_id}-{host_id_2}.txt", b"version=2\n")
        self.put(lobby_dir / "offer.txt", b"keep")
        self.put(lobby_dir / f"trusted-v3-{guest_id}-{host_id}.txt", b"ignored")
        self.put(lobby_dir / "trusted-v2-notnum-123.txt", b"ignored")
        (lobby_dir / f"trusted-v2-{guest_id}-999.txt").mkdir(parents=True)

        self.assertEqual(set(trusted_hosts(self.guest)), {legacy_path, v2_path})

    def test_apply_pack_missing_manifest_and_malformed_units_raise_value_error(self):
        plugin = self.put(self.guest.game / "BepInEx/plugins/Keep.dll", b"mine")
        missing = self.root / "no-manifest.zip"
        with zipfile.ZipFile(missing, "w") as z:
            z.writestr("files/" + ("0" * 64), b"payload")
        with self.assertRaisesRegex(ValueError, "Invalid lobby archive index"):
            apply_pack(self.guest, missing, "0" * 64)
        self.assertEqual(plugin.read_bytes(), b"mine")
        self.assertFalse(session_file(self.guest).exists())

        with self.assertRaisesRegex(ValueError, "Invalid lobby unit"):
            validate_manifest(json.dumps({"version": 1, "build": "0" * 64, "units": [{"area": "plugins"}]}).encode())
        with self.assertRaisesRegex(ValueError, "Invalid lobby unit"):
            validate_manifest(json.dumps({"version": 1, "build": "0" * 64, "units": ["bad"]}).encode())

        for comp in (zipfile.ZIP_BZIP2, zipfile.ZIP_LZMA):
            bad_comp = self.root / f"bad-comp-{comp}.zip"
            with zipfile.ZipFile(bad_comp, "w", compression=comp) as z:
                z.writestr("manifest.json", b"{}")
            with self.assertRaisesRegex(ValueError, "Unsupported lobby archive compression"):
                apply_pack(self.guest, bad_comp, "0" * 64)

    def test_prepare_compiles_csc_with_no_window_flag(self):
        captured = {}

        def fake_run(cmd, **kwargs):
            captured["cmd"] = cmd
            captured["kwargs"] = kwargs
            out_arg = next(arg for arg in cmd if arg.startswith("/out:"))
            Path(out_arg[5:]).write_bytes(b"MZfake-bridge")
            return subprocess.CompletedProcess(cmd, 0)

        with mock.patch.object(lobby_sync.subprocess, "run", side_effect=fake_run):
            prepare(self.host)

        self.assertEqual(Path(captured["cmd"][0]).name.lower(), "csc.exe")
        self.assertEqual(captured["kwargs"].get("creationflags"), NO_WINDOW)
        self.assertTrue(captured["kwargs"].get("check"))

    def test_prune_sessions_bounds_completed_and_preserves_active_and_user_edits(self):
        game_sessions = self.guest.game / SYNC / "sessions"
        profile_sessions = self.guest.profile / SYNC / "sessions"
        completed_tokens = [f"{i:032x}" for i in range(1, 9)]
        for index, token in enumerate(completed_tokens):
            for base in (game_sessions, profile_sessions):
                folder = base / token
                (folder / "before").mkdir(parents=True)
                (folder / "after").mkdir(parents=True)
                if index in (0, len(completed_tokens) - 1):
                    (folder / "new").mkdir(parents=True)
                self.put(folder / SESSION_COMPLETED, b"completed\n")
                stamp = 1_700_000_000 + index * 100
                os.utime(folder, (stamp, stamp))

        # Completed session with an unverified file still in new/ (must NEVER be deleted by prune_sessions).
        unverified_new_token = "8" * 32
        unverified_new_file = self.put(game_sessions / unverified_new_token / "new" / "EditedPending.dll", b"edited-pending")
        self.put(game_sessions / unverified_new_token / SESSION_COMPLETED, b"completed\n")
        os.utime(game_sessions / unverified_new_token, (1_500_000_000, 1_500_000_000))

        # Active session referenced by session.json (oldest timestamp, must NEVER be deleted).
        active_token = "a" * 32
        active_file = self.put(game_sessions / active_token / "before" / "Original.dll", b"active")
        os.utime(game_sessions / active_token, (1_600_000_000, 1_600_000_000))
        self.put(session_file(self.guest), json.dumps({"token": active_token, "changes": [], "units": []}).encode())

        # Completed session with a user-edited copy in after/ (oldest timestamp, must NEVER be deleted).
        edited_token = "b" * 32
        edited_file = self.put(profile_sessions / edited_token / "after" / "Guest Knight" / "edited.aivjson", b"custom")
        self.put(profile_sessions / edited_token / SESSION_COMPLETED, b"completed\n")
        os.utime(profile_sessions / edited_token, (1_500_000_000, 1_500_000_000))

        # Unrestored backup session with a file in before/ (even if marked completed, must NEVER be deleted).
        backup_token = "c" * 32
        backup_file = self.put(game_sessions / backup_token / "before" / "Parked.dll", b"parked")
        self.put(game_sessions / backup_token / SESSION_COMPLETED, b"completed\n")
        os.utime(game_sessions / backup_token, (1_500_000_000, 1_500_000_000))

        # Uncompleted session with only new/ staging (no .completed marker, must NEVER be deleted or stripped).
        uncompleted_token = "9" * 32
        uncompleted_staged = self.put(profile_sessions / uncompleted_token / "new" / "StagedLord" / "l.lordjson", b"pending")
        os.utime(profile_sessions / uncompleted_token, (1_500_000_000, 1_500_000_000))

        removed = prune_sessions(self.guest, max_sessions=3)
        self.assertEqual(removed, 10)  # 5 oldest on game + 5 oldest on profile
        self.assertEqual(active_file.read_bytes(), b"active")
        self.assertEqual(edited_file.read_bytes(), b"custom")
        self.assertEqual(backup_file.read_bytes(), b"parked")
        self.assertEqual(uncompleted_staged.read_bytes(), b"pending")
        self.assertEqual(unverified_new_file.read_bytes(), b"edited-pending")

        kept_game = {p.name for p in game_sessions.iterdir()}
        kept_profile = {p.name for p in profile_sessions.iterdir()}
        self.assertEqual(kept_game, set(completed_tokens[-3:]) | {active_token, backup_token, unverified_new_token})
        self.assertEqual(kept_profile, set(completed_tokens[-3:]) | {edited_token, uncompleted_token})
        self.assertFalse((game_sessions / completed_tokens[-1] / "new").exists())
        self.assertFalse((profile_sessions / completed_tokens[-1] / "new").exists())

        # Corrupt session.json fails safe without deleting anything.
        session_file(self.guest).write_text("{corrupt", encoding="utf-8")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertEqual({p.name for p in game_sessions.iterdir()}, kept_game)

    def test_prune_sessions_preserves_other_installation_active_and_uncompleted_profile_sessions(self):
        # Two game installations share one Windows player profile.
        shared_profile = self.root / "shared-profile"
        install_a = Installation(self.root / "install-a/game", shared_profile)
        install_b = Installation(self.root / "install-b/game", shared_profile)
        for inst in (install_a, install_b):
            for relative in [GAME_EXE, DATA + "/Managed/Assembly-CSharp.dll", DATA + "/Plugins/x86_64/CrusaderDE.dll"]:
                self.put(inst.game / relative, b"same test build")

        # Pre-populate > MAX_RETAINED_SESSIONS positively completed sessions on install A and shared profile.
        profile_sessions = shared_profile / SYNC / "sessions"
        game_a_sessions = install_a.game / SYNC / "sessions"
        for i in range(1, 9):
            token = f"{i:032x}"
            for base in (game_a_sessions, profile_sessions):
                folder = base / token
                (folder / "before").mkdir(parents=True)
                self.put(folder / SESSION_COMPLETED, b"completed\n")
                stamp = 1_700_000_000 + i * 100
                os.utime(folder, (stamp, stamp))

        # Install B has an interrupted activation awaiting recovery (no .completed marker!):
        # - unit 1 ("MovedLord", original=False) was already moved live; its new/ entry is gone.
        # - unit 2 ("PendingLord", original=False) was NOT yet moved live; its staged file is still in new/.
        # - unit 3 ("Pending.map", original=False) was NOT yet moved live; its staged file is still in maps/new/.
        # - unit 4 ("LocalLord", original=True) was parked into before/.
        token_b = "b" * 32
        moved_live = self.put(shared_profile / "CustomLords/MovedLord/MovedLord.lordjson", b"from-host")
        pending_lord = self.put(profile_sessions / token_b / "new/PendingLord/PendingLord.lordjson", b"staged-lord")
        pending_map = self.put(profile_sessions / token_b / "maps/new/Pending.map", b"staged-map")
        parked_orig = self.put(profile_sessions / token_b / "before/LocalLord/LocalLord.lordjson", b"my-local-lord")
        unrelated_pending_live = self.put(shared_profile / "CustomLords/PendingLord/PendingLord.lordjson", b"keep-if-unmoved")
        os.utime(profile_sessions / token_b, (1_500_000_000, 1_500_000_000))
        self.put(session_file(install_b), json.dumps({
            "token": token_b,
            "changes": [
                {"area": "lords", "name": "LocalLord", "original": True},
                {"area": "lords", "name": "MovedLord", "original": False},
                {"area": "lords", "name": "PendingLord", "original": False},
                {"area": "maps", "name": "Pending.map", "original": False},
            ],
            "units": [
                {"area": "lords", "name": "MovedLord", "files": {"MovedLord.lordjson": digest(b"from-host")}},
                {"area": "lords", "name": "PendingLord", "files": {"PendingLord.lordjson": digest(b"staged-lord")}},
                {"area": "maps", "name": "Pending.map", "files": {"": digest(b"staged-map")}},
            ],
            "scenario": None,
        }).encode())

        # Also simulate another uncompleted staging-only session from install B (e.g. crash before session.json).
        token_c = "c" * 32
        staging_only = self.put(profile_sessions / token_c / "new/OnlyStaged/OnlyStaged.lordjson", b"staging-only")
        os.utime(profile_sessions / token_c, (1_400_000_000, 1_400_000_000))

        # Install A runs prepare() and aggressive pruning; install B's uncompleted sessions MUST stay intact.
        def fake_csc(cmd, **kwargs):
            out_arg = next(arg for arg in cmd if arg.startswith("/out:"))
            Path(out_arg[5:]).write_bytes(b"MZfake-bridge")
            return subprocess.CompletedProcess(cmd, 0)

        with mock.patch.object(lobby_sync.subprocess, "run", side_effect=fake_csc):
            prepare(install_a)
        self.assertEqual(len([p for p in game_a_sessions.iterdir()]), MAX_RETAINED_SESSIONS)
        self.assertEqual(pending_lord.read_bytes(), b"staged-lord")
        self.assertEqual(pending_map.read_bytes(), b"staged-map")
        self.assertEqual(parked_orig.read_bytes(), b"my-local-lord")
        self.assertEqual(staging_only.read_bytes(), b"staging-only")

        prune_sessions(install_a, max_sessions=0)
        self.assertEqual(list(game_a_sessions.iterdir()), [])
        self.assertEqual({p.name for p in profile_sessions.iterdir()}, {token_b, token_c})
        self.assertEqual(pending_lord.read_bytes(), b"staged-lord")
        self.assertEqual(pending_map.read_bytes(), b"staged-map")
        self.assertEqual(staging_only.read_bytes(), b"staging-only")

        # Install B now recovers cleanly using its intact before/ and new/ state, then marks token_b completed.
        restore(install_b)
        self.assertFalse(session_file(install_b).exists())
        self.assertFalse(moved_live.exists())
        self.assertEqual((shared_profile / "CustomLords/LocalLord/LocalLord.lordjson").read_bytes(), b"my-local-lord")
        # PendingLord was NOT moved live because its new/ staging remained intact during install A's prune!
        self.assertEqual(unrelated_pending_live.read_bytes(), b"keep-if-unmoved")
        self.assertTrue((profile_sessions / token_b / SESSION_COMPLETED).is_file())
        self.assertEqual(staging_only.read_bytes(), b"staging-only")

    def test_apply_pack_failed_rollback_preserves_staging_for_recovery(self):
        self.put(self.guest.game / "BepInEx/plugins/Orig.dll", b"orig")
        self.put(self.host.game / "BepInEx/plugins/NewA.dll", b"new-a")
        self.put(self.host.game / "BepInEx/plugins/NewB.dll", b"new-b")
        sig, _ = write_pack(self.host, self.file)

        rename = Path.rename

        def fail_on_new_b_and_rollback(src, dst):
            if src.parent.name == "new" and src.name == "NewB.dll":
                raise PermissionError("locked target")
            if src.name == "NewA.dll" and dst.parent.name == "after":
                raise PermissionError("locked during rollback")
            return rename(src, dst)

        with mock.patch.object(Path, "rename", fail_on_new_b_and_rollback), self.assertRaises(PermissionError):
            apply_pack(self.guest, self.file, sig)

        # Rollback did not complete: session.json remains AND new/NewB.dll MUST remain intact for recovery.
        self.assertTrue(session_file(self.guest).is_file())
        token = json.loads(session_file(self.guest).read_bytes())["token"]
        staged_b = self.guest.game / SYNC / "sessions" / token / "new/NewB.dll"
        self.assertEqual(staged_b.read_bytes(), b"new-b")
        self.assertFalse((self.guest.game / SYNC / "sessions" / token / SESSION_COMPLETED).exists())

        # Case A: Player edits pending new/NewB.dll before recovery; restore() MUST verify staging against
        # the session manifest, preserve the edited pending copy, and keep it across prune_sessions(max_sessions=0).
        staged_b.write_bytes(b"player-edited-pending-b")
        restore(self.guest)
        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual((self.guest.game / "BepInEx/plugins/Orig.dll").read_bytes(), b"orig")
        self.assertFalse((self.guest.game / "BepInEx/plugins/NewA.dll").exists())
        self.assertFalse((self.guest.game / "BepInEx/plugins/NewB.dll").exists())
        self.assertTrue((self.guest.game / SYNC / "sessions" / token / SESSION_COMPLETED).is_file())
        self.assertEqual(staged_b.read_bytes(), b"player-edited-pending-b")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertEqual(staged_b.read_bytes(), b"player-edited-pending-b")

        # Case B: Unmodified pending new/NewB.dll after failed rollback is verified & discarded on restore(),
        # and that completed session is cleanly pruned while Case A's edited pending copy remains intact.
        with mock.patch.object(Path, "rename", fail_on_new_b_and_rollback), self.assertRaises(PermissionError):
            apply_pack(self.guest, self.file, sig)
        token_clean = json.loads(session_file(self.guest).read_bytes())["token"]
        staged_b_clean = self.guest.game / SYNC / "sessions" / token_clean / "new/NewB.dll"
        self.assertEqual(staged_b_clean.read_bytes(), b"new-b")
        restore(self.guest)
        self.assertFalse(staged_b_clean.exists())
        self.assertFalse(staged_b_clean.parent.exists())
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 1)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token_clean).exists())
        self.assertEqual(staged_b.read_bytes(), b"player-edited-pending-b")

        # Case C: Immediate rollback inside apply_pack() (session.json removed, finally: runs with can_clean_staging=True)
        # MUST NOT blindly rmtree staging — an edited pending copy survives both rollback and apply_pack()'s finally block.
        edited_during_apply = []

        def edit_pending_then_fail_activation(src, dst):
            if src.parent.name == "new" and src.name == "NewB.dll":
                src.write_bytes(b"edited-before-rollback")
                edited_during_apply.append(src)
                raise PermissionError("blocked activation")
            return rename(src, dst)

        with mock.patch.object(Path, "rename", edit_pending_then_fail_activation), self.assertRaises(PermissionError):
            apply_pack(self.guest, self.file, sig)
        self.assertEqual(len(edited_during_apply), 1)
        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual(edited_during_apply[0].read_bytes(), b"edited-before-rollback")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertEqual(edited_during_apply[0].read_bytes(), b"edited-before-rollback")

        # Case D: Pending file with unchanged primary bytes + NTFS alternate data stream survives restore() and prune.
        with mock.patch.object(Path, "rename", fail_on_new_b_and_rollback), self.assertRaises(PermissionError):
            apply_pack(self.guest, self.file, sig)
        token_ads = json.loads(session_file(self.guest).read_bytes())["token"]
        staged_b_ads = self.guest.game / SYNC / "sessions" / token_ads / "new/NewB.dll"
        with open(str(staged_b_ads) + ":pending_note", "wb") as stream:
            stream.write(b"pending-ads-data")
        restore(self.guest)
        self.assertEqual(staged_b_ads.read_bytes(), b"new-b")
        with open(str(staged_b_ads) + ":pending_note", "rb") as stream:
            self.assertEqual(stream.read(), b"pending-ads-data")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertTrue(staged_b_ads.is_file())

    def test_lobby_switch_with_many_old_sessions_activates_second_pack_and_rebuilds_offer(self):
        # Pre-populate > MAX_RETAINED_SESSIONS completed folders + an edited session.
        game_sessions = self.guest.game / SYNC / "sessions"
        profile_sessions = self.guest.profile / SYNC / "sessions"
        for i in range(1, 9):
            token = f"{i:032x}"
            for base in (game_sessions, profile_sessions):
                folder = base / token
                (folder / "before").mkdir(parents=True)
                (folder / "after").mkdir(parents=True)
                self.put(folder / SESSION_COMPLETED, b"completed\n")
                os.utime(folder, (1_700_000_000 + i * 100, 1_700_000_000 + i * 100))
        edited = self.put(profile_sessions / ("e" * 32) / "after" / "EditedLord" / "custom.aivjson", b"edited")
        self.put(profile_sessions / ("e" * 32) / SESSION_COMPLETED, b"completed\n")
        os.utime(profile_sessions / ("e" * 32), (1_500_000_000, 1_500_000_000))

        self.put(self.guest.game / "BepInEx/plugins/GuestOrig.dll", b"orig")
        self.put(self.host.game / "BepInEx/plugins/ModA.dll", b"lobby-one")
        sig1, _ = write_pack(self.host, self.file)
        apply_pack(self.guest, self.file, sig1)
        self.assertEqual((self.guest.game / "BepInEx/plugins/ModA.dll").read_bytes(), b"lobby-one")
        self.assertFalse((self.guest.game / "BepInEx/plugins/GuestOrig.dll").exists())

        # Switch directly to a second lobby while lobby 1 is active and > MAX_RETAINED_SESSIONS exist.
        self.put(self.host.game / "BepInEx/plugins/ModA.dll", b"lobby-two")
        self.put(self.host.profile / "CustomLords/LobbyTwo/LobbyTwo.lordjson", b"lord-two")
        sig2, _ = write_pack(self.host, self.file)
        apply_pack(self.guest, self.file, sig2)

        # Second lobby pack MUST be live and its rebuilt offer MUST match sig2 (as lobby_helper checks).
        self.assertEqual((self.guest.game / "BepInEx/plugins/ModA.dll").read_bytes(), b"lobby-two")
        self.assertEqual((self.guest.profile / "CustomLords/LobbyTwo/LobbyTwo.lordjson").read_bytes(), b"lord-two")
        snapshot(self.guest)
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], sig2)
        self.assertEqual(edited.read_bytes(), b"edited")
        # Old completed sessions were pruned cleanly while keeping active token and edited session.
        active_token = json.loads(session_file(self.guest).read_bytes())["token"]
        self.assertLessEqual(len([p for p in game_sessions.iterdir() if p.name != active_token]), MAX_RETAINED_SESSIONS)

        # Restoring returns to the original baseline.
        restore(self.guest)
        self.assertEqual((self.guest.game / "BepInEx/plugins/GuestOrig.dll").read_bytes(), b"orig")
        self.assertFalse((self.guest.game / "BepInEx/plugins/ModA.dll").exists())
        self.assertFalse((self.guest.profile / "CustomLords/LobbyTwo").exists())
        self.assertEqual(edited.read_bytes(), b"edited")

    def test_restore_isolates_cleanup_errors_and_walk_failures_preserve_sessions(self):
        self.put(self.guest.game / "BepInEx/plugins/Mine.dll", b"mine")
        self.put(self.host.game / "BepInEx/plugins/Remote.dll", b"remote")
        sig, _ = write_pack(self.host, self.file)
        apply_pack(self.guest, self.file, sig)
        snapshot(self.guest)
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], sig)

        # If enumerating sessions/ fails after session.json is unlinked, restore() must still succeed
        # AND refresh offer.txt to match the restored local baseline.
        real_iterdir = Path.iterdir

        def deny_sessions(path):
            if path.name == "sessions":
                raise PermissionError("access denied")
            return real_iterdir(path)

        with mock.patch.object(Path, "iterdir", deny_sessions):
            restore(self.guest)

        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
        expected_local_sig, _ = write_pack(self.guest, self.root / "restored.zip")
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], expected_local_sig)

        # An os.walk failure on a completed session directory must fail closed (keep the directory).
        uncertain = self.guest.game / SYNC / "sessions" / ("d" * 32)
        (uncertain / "before").mkdir(parents=True)
        self.put(uncertain / SESSION_COMPLETED, b"completed\n")
        real_walk = os.walk

        def failing_walk(top, *args, **kwargs):
            if Path(top) == uncertain and kwargs.get("onerror"):
                kwargs["onerror"](PermissionError("unreadable subdir"))
                return iter(())
            return real_walk(top, *args, **kwargs)

        with mock.patch.object(lobby_sync.os, "walk", side_effect=failing_walk):
            prune_sessions(self.guest, max_sessions=0)
        self.assertTrue(uncertain.is_dir())

    def test_apply_pack_staging_cleanup_error_does_not_strand_committed_session(self):
        self.put(self.guest.game / "BepInEx/plugins/Mine.dll", b"mine")
        self.put(self.host.game / "BepInEx/plugins/Remote.dll", b"remote-pack")
        sig, _ = write_pack(self.host, self.file)

        real_remove_empty = lobby_sync.remove_empty_dirs_bottom_up
        blocked_staging = []

        def deny_staging_remove(dirs, *args, **kwargs):
            targets = list(dirs)
            for p in targets:
                if Path(p).name == "new":
                    blocked_staging.append(Path(p))
                    raise PermissionError("locked staging dir")
            return real_remove_empty(targets, *args, **kwargs)

        with mock.patch.object(lobby_sync, "remove_empty_dirs_bottom_up", side_effect=deny_staging_remove):
            apply_pack(self.guest, self.file, sig)

        self.assertTrue(blocked_staging)
        self.assertEqual((self.guest.game / "BepInEx/plugins/Remote.dll").read_bytes(), b"remote-pack")
        self.assertTrue(session_file(self.guest).is_file())
        # Offer refresh (as performed by lobby_helper.py right after apply_pack) succeeds and matches sig.
        snapshot(self.guest)
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], sig)

        restore(self.guest)
        self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
        self.assertFalse((self.guest.game / "BepInEx/plugins/Remote.dll").exists())

        # Probe errors on pending.exists() inside apply_pack()'s finally: after commit MUST NOT
        # escape apply_pack() or skip snapshot() offer refresh.
        real_exists = Path.exists
        apply_probe_failed = {"hit": False}

        def deny_pending_exists(path):
            if path.parent.name == "new" and path.name == "Remote.dll" and session_file(self.guest).is_file():
                # Hit only after live move + commit (when live Remote.dll already exists).
                if real_exists(self.guest.game / "BepInEx/plugins/Remote.dll"):
                    apply_probe_failed["hit"] = True
                    raise PermissionError("blocked pending.exists() probe")
            return real_exists(path)

        with mock.patch.object(Path, "exists", deny_pending_exists):
            apply_pack(self.guest, self.file, sig)
        self.assertTrue(apply_probe_failed["hit"])
        self.assertEqual((self.guest.game / "BepInEx/plugins/Remote.dll").read_bytes(), b"remote-pack")
        self.assertTrue(session_file(self.guest).is_file())
        snapshot(self.guest)
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], sig)

        # Probe errors on after.exists(), pending.exists(), and pending.parent.is_dir() inside restore_locked()
        # AFTER session.json is unlinked MUST NOT escape restore() or skip snapshot() offer refresh.
        real_is_dir = Path.is_dir
        restore_probes = {"after": False, "pending": False}

        def deny_restore_exists(path):
            if not real_exists(session_file(self.guest)):
                if path.parent.name == "after" and path.name == "Remote.dll":
                    restore_probes["after"] = True
                    raise PermissionError("blocked after.exists() probe")
                if path.parent.name == "new" and path.name == "Remote.dll":
                    restore_probes["pending"] = True
                    raise PermissionError("blocked pending.exists() probe")
            return real_exists(path)

        def deny_restore_is_dir(path):
            if not real_exists(session_file(self.guest)) and path.name == "new":
                raise PermissionError("blocked pending.parent.is_dir() probe")
            return real_is_dir(path)

        with mock.patch.object(Path, "exists", deny_restore_exists), \
                mock.patch.object(Path, "is_dir", deny_restore_is_dir):
            restore(self.guest)
        self.assertTrue(restore_probes["after"])
        self.assertTrue(restore_probes["pending"])
        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
        expected_local_sig, _ = write_pack(self.guest, self.root / "restored-after-probe.zip")
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], expected_local_sig)

    def test_apply_pack_rejects_oversized_central_directory_before_parsing(self):
        import struct

        out = bytearray()
        cd = bytearray()
        extra = b"\xfe\xca" + struct.pack("<H", 60 * 1024 - 4) + (b"X" * (60 * 1024 - 4))
        for i in range(50):
            name = f"files/{i:064x}".encode()
            offset = len(out)
            out += struct.pack("<4sHHHHHIIIHH", b"PK\x03\x04", 20, 0, 0, 0, 0, 0, 0, 0, len(name), 0) + name
            cd += struct.pack("<4sHHHHHHIIIHHHHHII", b"PK\x01\x02", 20, 20, 0, 0, 0, 0, 0, 0, 0, len(name), len(extra), 0, 0, 0, 0, offset) + name + extra
        cd_offset = len(out)
        cd_size = len(cd)
        out += cd
        out += struct.pack("<4sHHHHIIH", b"PK\x05\x06", 0, 0, 50, 50, cd_size, cd_offset, 0)
        self.file.write_bytes(bytes(out))

        with mock.patch.object(zipfile.ZipFile, "_RealGetContents", side_effect=AssertionError("ZipFile must not parse oversized CD")), \
                self.assertRaises(ValueError):
            apply_pack(self.guest, self.file, "0" * 64)

        # Multi-disk legacy EOCD and Zip64 EOCD archives are rejected before ZipFile parses them.
        small = bytearray()
        small_cd = bytearray()
        name = b"manifest.json"
        small += struct.pack("<4sHHHHHIIIHH", b"PK\x03\x04", 20, 0, 0, 0, 0, 0, 2, 2, len(name), 0) + name + b"{}"
        small_cd += struct.pack("<4sHHHHHHIIIHHHHHII", b"PK\x01\x02", 20, 20, 0, 0, 0, 0, 0, 2, 2, len(name), 0, 0, 0, 0, 0, 0) + name
        cd_off = len(small)
        legacy_md = bytes(small + small_cd + struct.pack("<4sHHHHIIH", b"PK\x05\x06", 1, 0, 1, 1, len(small_cd), cd_off, 0))
        self.file.write_bytes(legacy_md)
        with self.assertRaises(zipfile.BadZipFile):
            apply_pack(self.guest, self.file, "0" * 64)

        eocd64_off = cd_off + len(small_cd)
        zip64_md = bytes(
            small + small_cd
            + struct.pack("<4sQHHIIQQQQ", b"PK\x06\x06", 44, 45, 45, 0, 1, 1, 1, len(small_cd), cd_off)
            + struct.pack("<4sIQI", b"PK\x06\x07", 0, eocd64_off, 1)
            + struct.pack("<4sHHHHIIH", b"PK\x05\x06", 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0)
        )
        self.file.write_bytes(zip64_md)
        with self.assertRaises(zipfile.BadZipFile):
            apply_pack(self.guest, self.file, "0" * 64)

        # Combined legacy EOCD nonzero disk number + Zip64 EOCD disk 0 must ALSO be rejected as multi-disk.
        combined_md = bytes(
            small + small_cd
            + struct.pack("<4sQHHIIQQQQ", b"PK\x06\x06", 44, 45, 45, 0, 0, 1, 1, len(small_cd), cd_off)
            + struct.pack("<4sIQI", b"PK\x06\x07", 0, eocd64_off, 1)
            + struct.pack("<4sHHHHIIH", b"PK\x05\x06", 1, 0, 0xFFFF, 0xFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0)
        )
        self.file.write_bytes(combined_md)
        with self.assertRaises(zipfile.BadZipFile):
            apply_pack(self.guest, self.file, "0" * 64)

    def test_restore_and_prune_sessions_atomic_handle_bound_preserve_concurrent_edits(self):
        # 1. Clean restore() and prune_sessions() discard unchanged downloads and old sessions
        # purely via locked Windows handles + bottom-up rmdir without ever calling shutil.rmtree.
        self.put(self.guest.game / "BepInEx/plugins/Mine.dll", b"mine")
        self.put(self.host.game / "BepInEx/plugins/Remote.dll", b"remote-dll")
        self.put(self.host.profile / "CustomLords/RemoteLord/RemoteLord.lordjson", b'{"name":"Remote"}')
        self.put(self.host.profile / "CustomLords/RemoteLord/Keep.aivjson", b'{"keep":1}')
        sig, _ = write_pack(self.host, self.file)
        apply_pack(self.guest, self.file, sig)
        token1 = json.loads(session_file(self.guest).read_bytes())["token"]
        with mock.patch.object(shutil, "rmtree", side_effect=AssertionError("rmtree must not be used")):
            lobby_sync.restore_locked(self.guest)
            self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        snapshot(self.guest)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token1).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token1).exists())

        # 2. During restore():
        # - An open writer ("r+b") on a standalone after/ plugin DLL preserves that DLL intact.
        # - A concurrent write attempt on an already-verified after/ lord file is kernel-blocked (PermissionError),
        #   and saving a new file inside after/RemoteLord triggers FindFirstChangeNotificationW, preserving all files.
        apply_pack(self.guest, self.file, sig)
        token2 = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll = self.guest.game / SYNC / "sessions" / token2 / "after/Remote.dll"
        after_lord = self.guest.profile / SYNC / "sessions" / token2 / "after/RemoteLord"

        real_discard = lobby_sync._discard_unchanged_unit_copy
        real_walk = os.walk
        observed = {"lord_write_blocked": False}

        def discard_with_open_dll(after_path, expected_files, kernel):
            if after_path == after_dll:
                with after_dll.open("r+b"):
                    return real_discard(after_path, expected_files, kernel)
            return real_discard(after_path, expected_files, kernel)

        def concurrent_lord_walk(top, *args, **kwargs):
            yield from real_walk(top, *args, **kwargs)
            if Path(top) == after_lord:
                try:
                    (after_lord / "RemoteLord.lordjson").open("r+b").close()
                except PermissionError:
                    observed["lord_write_blocked"] = True
                (after_lord / "PlayerEdit.aivjson").write_bytes(b'{"saved":"mid-restore"}')

        with mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=discard_with_open_dll), \
                mock.patch.object(lobby_sync.os, "walk", side_effect=concurrent_lord_walk):
            restore(self.guest)

        self.assertTrue(observed["lord_write_blocked"])
        self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
        self.assertEqual(after_dll.read_bytes(), b"remote-dll")
        self.assertEqual((after_lord / "RemoteLord.lordjson").read_bytes(), b'{"name":"Remote"}')
        self.assertEqual((after_lord / "PlayerEdit.aivjson").read_bytes(), b'{"saved":"mid-restore"}')
        # While a transient writer STILL holds after_dll open, prune_sessions preserves both sessions.
        with after_dll.open("r+b"):
            self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
            self.assertTrue(after_dll.is_file())
        # Once the transient writer closes without modifying after_dll, prune_sessions retries using the
        # persisted v2 .completed manifest and reclaims the unchanged download & game session cleanly,
        # while the edited profile session (containing PlayerEdit.aivjson) stays preserved permanently.
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 1)
        self.assertFalse(after_dll.exists())
        self.assertFalse((self.guest.game / SYNC / "sessions" / token2).exists())
        self.assertTrue((after_lord / "PlayerEdit.aivjson").is_file())

        # 3. During prune_sessions(), saving a new file inside a completed session dir after verification starts
        # triggers FindFirstChangeNotificationW, preserving both .completed and the newly saved file.
        race_session = self.guest.game / SYNC / "sessions" / ("5" * 32)
        self.put(race_session / SESSION_COMPLETED, b"completed\n")
        (race_session / "new").mkdir(parents=True)
        (race_session / "after").mkdir(parents=True)
        prune_observed = {"marker_write_blocked": False}

        def concurrent_prune_walk(top, *args, **kwargs):
            yield from real_walk(top, *args, **kwargs)
            if Path(top) == race_session:
                try:
                    (race_session / SESSION_COMPLETED).open("r+b").close()
                except PermissionError:
                    prune_observed["marker_write_blocked"] = True
                (race_session / "after/SavedNote.txt").write_bytes(b"saved mid-prune")

        with mock.patch.object(lobby_sync.os, "walk", side_effect=concurrent_prune_walk):
            self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertTrue(prune_observed["marker_write_blocked"])
        self.assertEqual((race_session / SESSION_COMPLETED).read_bytes(), b"completed\n")
        self.assertEqual((race_session / "after/SavedNote.txt").read_bytes(), b"saved mid-prune")

        # 4. Lobby downloads carrying NTFS alternate data streams (primary bytes still unchanged)
        # MUST be preserved across restore() and prune_sessions(max_sessions=0), and unverifiable
        # stream metadata (ERROR_NOT_SUPPORTED) must also fail closed.
        apply_pack(self.guest, self.file, sig)
        token_ads = json.loads(session_file(self.guest).read_bytes())["token"]
        live_dll = self.guest.game / "BepInEx/plugins/Remote.dll"
        live_lord_file = self.guest.profile / "CustomLords/RemoteLord/Keep.aivjson"
        with open(str(live_dll) + ":player_note", "wb") as stream:
            stream.write(b"keep-dll-stream")
        with open(str(live_lord_file) + ":lord_note", "wb") as stream:
            stream.write(b"keep-lord-stream")
        restore(self.guest)
        ads_after_dll = self.guest.game / SYNC / "sessions" / token_ads / "after/Remote.dll"
        ads_after_keep = self.guest.profile / SYNC / "sessions" / token_ads / "after/RemoteLord/Keep.aivjson"
        self.assertEqual(ads_after_dll.read_bytes(), b"remote-dll")
        self.assertEqual(ads_after_keep.read_bytes(), b'{"keep":1}')
        with open(str(ads_after_dll) + ":player_note", "rb") as stream:
            self.assertEqual(stream.read(), b"keep-dll-stream")
        with open(str(ads_after_keep) + ":lord_note", "rb") as stream:
            self.assertEqual(stream.read(), b"keep-lord-stream")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertTrue(ads_after_dll.is_file())
        self.assertTrue(ads_after_keep.is_file())

        # Unverifiable stream info during restore() fails closed and keeps after/ copies.
        apply_pack(self.guest, self.file, sig)
        token_unver = json.loads(session_file(self.guest).read_bytes())["token"]
        real_kernel = manager._win32_file_lock_api()

        class UnverifiableStreamKernel:
            def __getattr__(self, name):
                return getattr(real_kernel, name)

            def GetFileInformationByHandleEx(self, hf, cls_id, buf, size):
                ctypes.set_last_error(50)  # ERROR_NOT_SUPPORTED
                return 0

        with mock.patch.object(lobby_sync, "_win32_file_lock_api", return_value=UnverifiableStreamKernel()):
            restore(self.guest)
        self.assertTrue((self.guest.game / SYNC / "sessions" / token_unver / "after/Remote.dll").is_file())
        self.assertTrue((self.guest.profile / SYNC / "sessions" / token_unver / "after/RemoteLord/Keep.aivjson").is_file())

        # 5. Non-destructive KTM isolation blocks concurrent ADS creation (even with FILE_SHARE_DELETE)
        # on a standalone lobby download BEFORE DeleteFile=1 is ever set, and an active pre-existing ADS
        # writer preserves the download across restore() and prune_sessions(max_sessions=0).
        apply_pack(self.guest, self.file, sig)
        token_late = json.loads(session_file(self.guest).read_bytes())["token"]
        late_after_dll = self.guest.game / SYNC / "sessions" / token_late / "after/Remote.dll"
        real_open_file = manager.DeleteTransaction.open_file
        real_commit = manager.DeleteTransaction.commit_delete
        late_probe = {"txn": None, "checked": False, "ads_blocked": False}

        def track_target_open(txn_self, path):
            res = real_open_file(txn_self, path)
            if Path(path) == late_after_dll:
                late_probe["txn"] = txn_self
            return res

        def probe_standalone_ads_blocked(txn_self, *args, **kwargs):
            if txn_self is late_probe["txn"] and not late_probe["checked"]:
                late_probe["checked"] = True
                h = real_kernel.CreateFileW(
                    str(late_after_dll) + ":late_lobby_ads", 0x40000000, 0x1 | 0x2 | 0x4, None, 2, 0, None,
                )
                if h and h != manager.INVALID_HANDLE_VALUE:
                    real_kernel.CloseHandle(h)
                else:
                    late_probe["ads_blocked"] = True
            return real_commit(txn_self, *args, **kwargs)

        with mock.patch.object(manager.DeleteTransaction, "open_file", track_target_open), \
                mock.patch.object(manager.DeleteTransaction, "commit_delete", probe_standalone_ads_blocked):
            restore(self.guest)
        self.assertTrue(late_probe["checked"])
        self.assertTrue(late_probe["ads_blocked"])
        self.assertFalse(late_after_dll.exists())
        # Subsequent prune reclaims clean token_unver (game + profile) and token_late (game + profile).
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 4)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token_unver).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token_unver).exists())
        self.assertFalse((self.guest.game / SYNC / "sessions" / token_late).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token_late).exists())

        # 6. Malformed/deeply-nested/cross-area v2 .completed manifests fail closed and preserve the session.
        bad_session = self.guest.profile / SYNC / "sessions" / ("7" * 32)
        (bad_session / "after").mkdir(parents=True)
        for bad_marker in (
            (b"[" * 3000) + (b"]" * 3000),
            b'{"version": 2, "version": 2, "units": []}',
            b'{"version": 2, "units": [{"area": "plugins", "name": "WrongStore.dll", "files": {"": "' + (b"a" * 64) + b'"}}]}',
            b'{"version": 2, "units": [{"area": "maps", "name": "Bad.map", "files": {"nested.txt": "' + (b"a" * 64) + b'"}}]}',
            b'{corrupt',
        ):
            self.put(bad_session / SESSION_COMPLETED, bad_marker)
            self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
            self.assertTrue(bad_session.is_dir())

    def test_restore_failed_completed_marker_recovers_and_avoids_replaying_live_moves(self):
        self.put(self.guest.game / "BepInEx/plugins/Mine.dll", b"mine")
        self.put(self.host.game / "BepInEx/plugins/Remote.dll", b"remote-dll")
        self.put(self.host.profile / "CustomLords/RemoteLord/RemoteLord.lordjson", b'{"name":"Remote"}')
        sig, _ = write_pack(self.host, self.file)

        # Case 1: Transient PermissionError writing .completed during restore() while after/Remote.dll
        # is transiently locked -> fallback completed-<token>.json persists expected hashes before
        # session.json unlinks, and subsequent prune_sessions() recovers and reclaims after/Remote.dll.
        apply_pack(self.guest, self.file, sig)
        token1 = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll1 = self.guest.game / SYNC / "sessions" / token1 / "after/Remote.dll"
        fallback1 = self.guest.game / SYNC / f"completed-{token1}.json"
        real_atomic = lobby_sync.atomic
        real_discard = lobby_sync._discard_unchanged_unit_copy

        def deny_completed_marker(target, data):
            if Path(target).name == SESSION_COMPLETED:
                raise PermissionError("transient marker write failure")
            return real_atomic(target, data)

        def lock_after_dll(copy_path, expected_files, kernel):
            if copy_path == after_dll1:
                with after_dll1.open("r+b"):
                    return real_discard(copy_path, expected_files, kernel)
            return real_discard(copy_path, expected_files, kernel)

        with mock.patch.object(lobby_sync, "atomic", side_effect=deny_completed_marker), \
                mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_after_dll):
            restore(self.guest)

        self.assertFalse(session_file(self.guest).exists())
        self.assertTrue(fallback1.is_file())
        self.assertFalse((self.guest.game / SYNC / "sessions" / token1 / SESSION_COMPLETED).exists())
        self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
        self.assertFalse((self.guest.game / "BepInEx/plugins/Remote.dll").exists())
        self.assertEqual(after_dll1.read_bytes(), b"remote-dll")
        local_sig, _ = write_pack(self.guest, self.root / "local-after-marker-fail.zip")
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], local_sig)

        # While .completed write still fails, prune_sessions preserves the fallback journal and session.
        with mock.patch.object(lobby_sync, "atomic", side_effect=deny_completed_marker):
            self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertTrue(fallback1.is_file())
        self.assertTrue(after_dll1.is_file())

        # Once marker write access returns, prune_sessions replays the fallback journal into .completed,
        # removes completed-<token>.json, reclaims after/Remote.dll, and prunes both game & profile sessions.
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse(fallback1.exists())
        self.assertFalse((self.guest.game / SYNC / "sessions" / token1).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token1).exists())

        # Case 2: Both .completed AND completed-<token>.json writes fail during restore() (or process
        # interruption right after restored=True is written): session.json stays with restored=True,
        # describe()/snapshot() reflect the local baseline, and retrying restore() NEVER replays live
        # moves even if the player installs a new local plugin with the same filename.
        apply_pack(self.guest, self.file, sig)
        token2 = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll2 = self.guest.game / SYNC / "sessions" / token2 / "after/Remote.dll"

        def deny_all_completion_writes(target, data):
            name = Path(target).name
            if name == SESSION_COMPLETED or name.startswith("completed-"):
                raise PermissionError("transient storage denial")
            return real_atomic(target, data)

        def lock_after_dll2(copy_path, expected_files, kernel):
            if copy_path == after_dll2:
                with after_dll2.open("r+b"):
                    return real_discard(copy_path, expected_files, kernel)
            return real_discard(copy_path, expected_files, kernel)

        with mock.patch.object(lobby_sync, "atomic", side_effect=deny_all_completion_writes), \
                mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_after_dll2):
            restore(self.guest)

        self.assertTrue(session_file(self.guest).is_file())
        self.assertTrue(json.loads(session_file(self.guest).read_bytes()).get("restored"))
        self.assertEqual([u[1] for u in describe(self.guest)], ["Mine.dll"])
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], local_sig)

        # Player installs a brand-new local Remote.dll before recovery runs.
        new_local_remote = self.put(self.guest.game / "BepInEx/plugins/Remote.dll", b"player-new-local-mod")
        restore(self.guest)
        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual(new_local_remote.read_bytes(), b"player-new-local-mod")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token2).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token2).exists())
        new_local_remote.unlink()

        # Case 3: Direct prune_sessions() recovers an interrupted restored=True session.json atomically.
        apply_pack(self.guest, self.file, sig)
        token3 = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll3 = self.guest.game / SYNC / "sessions" / token3 / "after/Remote.dll"

        def lock_after_dll3(copy_path, expected_files, kernel):
            if copy_path == after_dll3:
                with after_dll3.open("r+b"):
                    return real_discard(copy_path, expected_files, kernel)
            return real_discard(copy_path, expected_files, kernel)

        with mock.patch.object(lobby_sync, "atomic", side_effect=deny_all_completion_writes), \
                mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_after_dll3):
            restore(self.guest)
        self.assertTrue(session_file(self.guest).is_file())
        self.assertTrue(after_dll3.is_file())
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse(session_file(self.guest).exists())
        self.assertFalse((self.guest.game / SYNC / "sessions" / token3).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token3).exists())

        # Case 4: Ordinary lobby switch (apply_pack onto a second pack) MUST NOT overwrite
        # the sole recovery session.json when both completion writes fail while a prior after/
        # copy is transiently locked; once errors/locks clear, retrying the switch succeeds and
        # reclaims the old session and after/ copy cleanly.
        host2 = self.peer("host2")
        self.put(host2.game / "BepInEx/plugins/SecondLobby.dll", b"second-lobby-dll")
        pack2 = self.root / "lobby2.zip"
        sig2, _ = write_pack(host2, pack2)

        apply_pack(self.guest, self.file, sig)
        token4 = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll4 = self.guest.game / SYNC / "sessions" / token4 / "after/Remote.dll"

        def lock_after_dll4(copy_path, expected_files, kernel):
            if copy_path == after_dll4:
                with after_dll4.open("r+b"):
                    return real_discard(copy_path, expected_files, kernel)
            return real_discard(copy_path, expected_files, kernel)

        with mock.patch.object(lobby_sync, "atomic", side_effect=deny_all_completion_writes), \
                mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_after_dll4), \
                self.assertRaisesRegex(ValueError, "previous lobby session"):
            apply_pack(self.guest, pack2, sig2)

        # Prior recovery session.json MUST remain intact with token4 (not overwritten by lobby 2),
        # live baseline is restored, SecondLobby.dll was not activated, and aborted staging was cleaned.
        self.assertTrue(session_file(self.guest).is_file())
        saved_rec = json.loads(session_file(self.guest).read_bytes())
        self.assertEqual(saved_rec["token"], token4)
        self.assertTrue(saved_rec.get("restored"))
        self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
        self.assertFalse((self.guest.game / "BepInEx/plugins/SecondLobby.dll").exists())
        self.assertTrue(after_dll4.is_file())
        self.assertEqual(
            {p.name for p in (self.guest.game / SYNC / "sessions").iterdir()},
            {token4},
        )

        # Once transient errors & locks clear, retrying the lobby switch activates lobby 2 and
        # prunes lobby 1's transiently locked after/Remote.dll and session folders.
        apply_pack(self.guest, pack2, sig2)
        token4_new = json.loads(session_file(self.guest).read_bytes())["token"]
        self.assertNotEqual(token4_new, token4)
        self.assertEqual((self.guest.game / "BepInEx/plugins/SecondLobby.dll").read_bytes(), b"second-lobby-dll")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token4).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token4).exists())
        restore(self.guest)
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 1)

        # Case 5: Failure of atomic(session.json, restored=True) after live moves commit:
        # 5a. Real Windows FILE_SHARE_READ-only lock (e.g. AV reader) held on session.json during
        # restore() blocks atomic(session.json), path.unlink(), AND DeleteTransaction simultaneously,
        # while after/Remote.dll is transiently locked -> per-store .completed still persists,
        # restore() refreshes offer.txt to baseline, retry never replays live moves over a new
        # local plugin, and prune_sessions() retires session.json once unlocked.
        apply_pack(self.guest, self.file, sig)
        token5a = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll5a = self.guest.game / SYNC / "sessions" / token5a / "after/Remote.dll"
        real_kernel = manager._win32_file_lock_api()

        def lock_after_dll5a(copy_path, expected_files, kernel):
            if copy_path == after_dll5a:
                with after_dll5a.open("r+b"):
                    return real_discard(copy_path, expected_files, kernel)
            return real_discard(copy_path, expected_files, kernel)

        hf_session5a, _ = manager.open_locked_readonly_handle(session_file(self.guest), kernel=real_kernel)
        try:
            with mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_after_dll5a):
                restore(self.guest)
            self.assertTrue(session_file(self.guest).is_file())
            self.assertNotIn("restored", json.loads(session_file(self.guest).read_bytes()))
            self.assertEqual((self.guest.game / "BepInEx/plugins/Mine.dll").read_bytes(), b"mine")
            self.assertFalse((self.guest.game / "BepInEx/plugins/Remote.dll").exists())
            self.assertEqual([u[1] for u in describe(self.guest)], ["Mine.dll"])
            self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], local_sig)
        finally:
            real_kernel.CloseHandle(hf_session5a)

        # New local Remote.dll installed before recovery MUST NOT be touched when restore() retries.
        new_local5a = self.put(self.guest.game / "BepInEx/plugins/Remote.dll", b"player-brand-new")
        restore(self.guest)
        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual(new_local5a.read_bytes(), b"player-brand-new")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token5a).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token5a).exists())
        new_local5a.unlink()

        # 5b. atomic(session.json, restored=True) fails transiently while unlink succeeds ->
        # restore() completes, unlinks session.json, and refreshes offer.txt cleanly.
        apply_pack(self.guest, self.file, sig)
        token5b = json.loads(session_file(self.guest).read_bytes())["token"]

        def deny_session_atomic(target, data):
            if Path(target) == session_file(self.guest):
                raise PermissionError("simulated session.json replace denial")
            return real_atomic(target, data)

        with mock.patch.object(lobby_sync, "atomic", side_effect=deny_session_atomic):
            restore(self.guest)
        self.assertFalse(session_file(self.guest).exists())
        self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], local_sig)
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse((self.guest.game / SYNC / "sessions" / token5b).exists())

        # Case 6: session.json.unlink() fails transiently AFTER restored=True and .completed persist
        # (simulated by locking session.json read-only right after atomic(session.json, restored=True)) ->
        # restore() still refreshes offer.txt to baseline, and subsequent prune_sessions() retires
        # session.json and reclaims the transiently locked copy once unlocked.
        apply_pack(self.guest, self.file, sig)
        token6 = json.loads(session_file(self.guest).read_bytes())["token"]
        after_dll6 = self.guest.game / SYNC / "sessions" / token6 / "after/Remote.dll"
        session6_lock = {"hf": None}

        def atomic_then_lock_session(target, data):
            res = real_atomic(target, data)
            if Path(target) == session_file(self.guest) and session6_lock["hf"] is None:
                session6_lock["hf"], _ = manager.open_locked_readonly_handle(Path(target), kernel=real_kernel)
            return res

        def lock_after_dll6(copy_path, expected_files, kernel):
            if copy_path == after_dll6:
                with after_dll6.open("r+b"):
                    return real_discard(copy_path, expected_files, kernel)
            return real_discard(copy_path, expected_files, kernel)

        try:
            with mock.patch.object(lobby_sync, "atomic", side_effect=atomic_then_lock_session), \
                    mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_after_dll6):
                restore(self.guest)
            self.assertIsNotNone(session6_lock["hf"])
            self.assertTrue(session_file(self.guest).is_file())
            self.assertTrue(json.loads(session_file(self.guest).read_bytes()).get("restored"))
            self.assertEqual((self.guest.game / SYNC / "offer.txt").read_text(encoding="utf-8").splitlines()[0], local_sig)
            self.assertTrue(after_dll6.is_file())
        finally:
            if session6_lock["hf"] is not None:
                real_kernel.CloseHandle(session6_lock["hf"])
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
        self.assertFalse(session_file(self.guest).exists())
        self.assertFalse((self.guest.game / SYNC / "sessions" / token6).exists())
        self.assertFalse((self.guest.profile / SYNC / "sessions" / token6).exists())

    def test_near_limit_wide_six_keeps_session_retains_completion_hashes_and_prunes(self):
        from Shared.game import NATIVE_SHA256

        # 248 ordinary profile lords + 4 bundled Six Keeps profile lords + 5 map previews = 257 profile
        # units (> wire MAX_UNITS = 256), while the normal post-apply snapshot holds 248 + 4 = 252 units.
        for i in range(248):
            lord_name = f"WideLord{i:03d}"
            self.put(
                self.host.profile / "CustomLords" / lord_name / f"{lord_name}.lordjson",
                f'{{"id":{i}}}'.encode("utf-8"),
            )
        with mock.patch.object(lobby_sync, "build_id", return_value=NATIVE_SHA256), \
                steam_scenarios.Release() as release:
            release.enable_host(self.host)
            snapshot(self.host)
            host_state = self.host.game / SYNC
            wide_sig = (host_state / "wide-offer.txt").read_text(encoding="utf-8").strip()
            apply_pack(self.guest, host_state / "wide.zip", wide_sig)
            snapshot(self.guest)
            guest_state = self.guest.game / SYNC
            self.assertEqual((guest_state / "wide-offer.txt").read_text(encoding="utf-8").strip(), wide_sig)
            token = json.loads(session_file(self.guest).read_bytes())["token"]
            session_units = json.loads(session_file(self.guest).read_bytes())["units"]
            profile_units = [u for u in session_units if u["area"] in ("lords", "maps")]
            self.assertEqual(len(profile_units), 257)

            # Transiently lock both one ordinary lord copy and one bundled map preview during restore().
            locked_lord_dir = self.guest.profile / SYNC / "sessions" / token / "after/WideLord247"
            locked_lord_file = locked_lord_dir / "WideLord247.lordjson"
            locked_map = self.guest.profile / SYNC / "sessions" / token / "maps/after/Six Keeps Crossing 1600.map"
            real_discard = lobby_sync._discard_unchanged_unit_copy

            def lock_profile_copies(copy_path, expected_files, kernel):
                if copy_path == locked_lord_dir:
                    with locked_lord_file.open("r+b"):
                        return real_discard(copy_path, expected_files, kernel)
                if copy_path == locked_map:
                    with locked_map.open("r+b"):
                        return real_discard(copy_path, expected_files, kernel)
                return real_discard(copy_path, expected_files, kernel)

            with mock.patch.object(lobby_sync, "_discard_unchanged_unit_copy", side_effect=lock_profile_copies):
                restore(self.guest)

            # Profile .completed MUST be v2 JSON with all 257 units (never degraded to legacy 0-unit marker).
            marker = self.guest.profile / SYNC / "sessions" / token / SESSION_COMPLETED
            marker_doc = json.loads(marker.read_bytes())
            self.assertEqual(marker_doc["version"], 2)
            self.assertEqual(len(marker_doc["units"]), 257)
            self.assertTrue(locked_lord_file.is_file())
            self.assertTrue(locked_map.is_file())

            # Once transient locks clear, prune_sessions() reclaims both deferred copies and the entire session.
            self.assertEqual(prune_sessions(self.guest, max_sessions=0), 2)
            self.assertFalse((self.guest.game / SYNC / "sessions" / token).exists())
            self.assertFalse((self.guest.profile / SYNC / "sessions" / token).exists())

    def test_lobby_sync_cs_guard_trust_quoting_and_offer_validation(self):
        csc = framework_dir() / "csc.exe"
        if not csc.is_file():
            self.skipTest(".NET Framework 4 csc.exe unavailable")

        driver_src = self.root / "LobbySyncGuardTests.cs"
        driver_exe = self.root / "LobbySyncGuardTests.exe"
        driver_src.write_text(r'''
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

public static class Program
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Assertion failed: " + message);
    }

    static string RunPythonEcho(string pythonExe, string args)
    {
        var psi = new ProcessStartInfo(pythonExe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (var proc = Process.Start(psi))
        {
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Check(proc.ExitCode == 0, "python exited " + proc.ExitCode + ": " + stderr);
            return stdout.Trim();
        }
    }

    public static int Main(string[] args)
    {
        string work = args[0];
        string pythonExe = args[1];
        string h1 = new string('1', 64);
        string h2 = new string('2', 64);
        string dll1 = new string('a', 64);
        string dll2 = new string('b', 64);
        string dll3 = new string('c', 64);
        ulong guest = 76561198000000001UL;
        ulong host = 76561198000000002UL;

        // 1. Trust evaluation: distinct v2 filename prevents downgrade on older bridges,
        // legacy 0-byte/unpinned markers force fresh confirmation, and changed hashes halt auto-sync.
        string v2Name = LobbySyncGuard.TrustFileName(guest, host);
        string legacyName = LobbySyncGuard.LegacyTrustFileName(guest, host);
        Check(v2Name == "trusted-v2-" + guest + "-" + host + ".txt", "distinct v2 trust filename");
        Check(legacyName == "trusted-" + guest + "-" + host + ".txt", "legacy trust filename");
        string v2Trust = Path.Combine(work, v2Name);
        string legacyTrust = Path.Combine(work, legacyName);

        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1 }, true) == TrustDecision.Untrusted, "missing trust files");

        // Legacy 0-byte marker forces fresh prompt.
        File.WriteAllBytes(legacyTrust, new byte[0]);
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1 }, true) == TrustDecision.LegacyOrInvalid, "legacy 0-byte trust file");
        Check(LobbySyncGuard.PromptMessageForTrust(TrustDecision.LegacyOrInvalid).IndexOf("unpinned", StringComparison.OrdinalIgnoreCase) >= 0, "legacy prompt");

        // Even structured text under the legacy filename must NOT auto-approve (avoids legacy bridge downgrade).
        File.WriteAllText(legacyTrust, LobbySyncGuard.FormatTrustRecord(guest, host, h1, new[] { dll1 }), new UTF8Encoding(false));
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1 }, true) == TrustDecision.LegacyOrInvalid, "legacy filename always re-prompts");

        // Saving v2 approval writes ONLY trusted-v2-... and removes obsolete legacy trusted-... file.
        LobbySyncGuard.SaveTrustApproval(v2Trust, legacyTrust, guest, host, h1, new[] { dll2, dll1 });
        Check(File.Exists(v2Trust), "v2 trust file written");
        Check(!File.Exists(legacyTrust), "legacy trust file removed on v2 approval");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1, dll2 }, true) == TrustDecision.Approved, "exact hash match approved");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest + 1, host, h1, new[] { dll1, dll2 }, true) == TrustDecision.LegacyOrInvalid, "wrong guest rejected");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host + 1, h1, new[] { dll1, dll2 }, true) == TrustDecision.LegacyOrInvalid, "wrong host rejected");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h2, new[] { dll1, dll2 }, true) == TrustDecision.Changed, "changed manifest hash rejected");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1, dll3 }, true) == TrustDecision.Changed, "changed plugin dll hash rejected");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1, dll2, dll3 }, true) == TrustDecision.Changed, "new plugin dll hash rejected");
        Check(LobbySyncGuard.EvaluateTrustFiles(v2Trust, legacyTrust, guest, host, h1, new[] { dll1, dll2 }, false) == TrustDecision.Changed, "invalid wire plugins rejected");
        Check(LobbySyncGuard.EvaluateTrustContent("version=02\nguest=" + guest + "\nhost=" + host + "\nmanifest=" + h1 + "\n", guest, host, h1, new string[0], true) == TrustDecision.LegacyOrInvalid, "leading-zero version rejected");
        Check(LobbySyncGuard.EvaluateTrustContent("version=2\nguest=0" + guest + "\nhost=" + host + "\nmanifest=" + h1 + "\n", guest, host, h1, new string[0], true) == TrustDecision.LegacyOrInvalid, "leading-zero guest rejected");
        Check(LobbySyncGuard.EvaluateTrustContent("version=2\nguest=" + guest + "\nhost=0" + host + "\nmanifest=" + h1 + "\n", guest, host, h1, new string[0], true) == TrustDecision.LegacyOrInvalid, "leading-zero host rejected");
        string changedMsg = LobbySyncGuard.PromptMessageForTrust(TrustDecision.Changed);
        Check(changedMsg.IndexOf("changed", StringComparison.OrdinalIgnoreCase) >= 0 && changedMsg.IndexOf("halted", StringComparison.OrdinalIgnoreCase) >= 0, "changed prompt text");

        // 2. Wire plugin formatting & parsing.
        string wire = LobbySyncGuard.FormatWirePluginHashes(new[] { dll2, dll1, dll1 });
        Check(wire == dll1 + "," + dll2, "canonical wire format");
        string[] parsedWire;
        Check(LobbySyncGuard.TryParseWirePluginHashes(wire, out parsedWire) && parsedWire.Length == 2 && parsedWire[0] == dll1 && parsedWire[1] == dll2, "wire parse");
        Check(!LobbySyncGuard.TryParseWirePluginHashes("not-a-hash", out parsedWire), "bad wire rejected");
        Check(!LobbySyncGuard.IsValidHash(h1 + "\n"), "trailing newline hash rejected");
        Check(!LobbySyncGuard.TryParseWirePluginHashes(dll1 + "\n", out parsedWire), "trailing newline wire hash rejected");

        // 3. ProcessStartInfo quoting round-trip through real Windows CreateProcessW + Python sys.argv.
        string[] tricky = new[] {
            @"C:\Games\",
            @"C:\Games\\",
            @"C:\My Games\Stronghold Crusader\",
            @"C:\Weird ""Quoted"" Path\",
            @"foo\""bar",
            ""
        };
        string[] fullCmd = new string[tricky.Length + 2];
        fullCmd[0] = "-c";
        fullCmd[1] = "import json,sys; print(json.dumps(sys.argv[1:]))";
        Array.Copy(tricky, 0, fullCmd, 2, tricky.Length);
        string joined = LobbySyncGuard.JoinProcessArguments(fullCmd);
        string actualJson = RunPythonEcho(pythonExe, joined);
        File.WriteAllText(Path.Combine(work, "argv-roundtrip.json"), actualJson, new UTF8Encoding(false));

        string helperArgs = LobbySyncGuard.BuildHelperArguments(
            @"C:\Mod Loader\lobby_helper.py",
            @"C:\Games\",
            "0123456789abcdef0123456789abcdef.zip",
            h1,
            109775241234567891UL,
            4242);
        string helperProbe = LobbySyncGuard.JoinProcessArguments("-c", "import json,sys; print(json.dumps(sys.argv[1:]))") + " " + helperArgs;
        File.WriteAllText(Path.Combine(work, "helper-argv.json"), RunPythonEcho(pythonExe, helperProbe), new UTF8Encoding(false));

        // 4. offer.txt & offer-plugins.txt Awake() crash guards.
        string localHash, summary, err;
        string offer = Path.Combine(work, "offer.txt");
        Check(!LobbySyncGuard.TryReadOffer(offer, out localHash, out summary, out err) && !String.IsNullOrEmpty(err), "missing offer.txt");
        File.WriteAllText(offer, "");
        Check(!LobbySyncGuard.TryReadOffer(offer, out localHash, out summary, out err), "empty offer.txt");
        File.WriteAllText(offer, h1);
        Check(!LobbySyncGuard.TryReadOffer(offer, out localHash, out summary, out err), "1-line offer.txt");
        File.WriteAllText(offer, "not-a-sha256\nMy Mod");
        Check(!LobbySyncGuard.TryReadOffer(offer, out localHash, out summary, out err), "bad hash offer.txt");
        string unreadableDir = Path.Combine(work, "offer-dir");
        Directory.CreateDirectory(unreadableDir);
        Check(!LobbySyncGuard.TryReadOffer(unreadableDir, out localHash, out summary, out err), "directory offer path");
        string lockedOffer = Path.Combine(work, "locked-offer.txt");
        using (var fs = new FileStream(lockedOffer, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
            byte[] b = Encoding.UTF8.GetBytes(h1 + "\nFrontier Lords\n");
            fs.Write(b, 0, b.Length);
            fs.Flush();
            Check(!LobbySyncGuard.TryReadOffer(lockedOffer, out localHash, out summary, out err)
                  && err != null && err.StartsWith("Could not read lobby offer file:", StringComparison.Ordinal),
                  "exclusively locked existing offer.txt catches IOException");
        }
        File.WriteAllText(offer, h1 + "\nFrontier Lords");
        Check(LobbySyncGuard.TryReadOffer(offer, out localHash, out summary, out err) && localHash == h1 && summary == "Frontier Lords", "valid offer.txt");

        string[] pluginList;
        string pluginsFile = Path.Combine(work, "offer-plugins.txt");
        Check(LobbySyncGuard.TryReadPluginHashes(pluginsFile, out pluginList, out err) && pluginList.Length == 0, "missing optional offer-plugins.txt");
        string lockedPlugins = Path.Combine(work, "locked-plugins.txt");
        using (var fs = new FileStream(lockedPlugins, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
            byte[] b = Encoding.UTF8.GetBytes(dll1 + "\n");
            fs.Write(b, 0, b.Length);
            fs.Flush();
            Check(!LobbySyncGuard.TryReadPluginHashes(lockedPlugins, out pluginList, out err)
                  && err != null && err.StartsWith("Could not read plugin hashes:", StringComparison.Ordinal),
                  "exclusively locked existing offer-plugins.txt catches IOException");
        }
        string lockedTrust = Path.Combine(work, "locked-trust.txt");
        using (var fs = new FileStream(lockedTrust, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
            byte[] b = Encoding.UTF8.GetBytes(LobbySyncGuard.FormatTrustRecord(guest, host, h1, new[] { dll1 }));
            fs.Write(b, 0, b.Length);
            fs.Flush();
            Check(LobbySyncGuard.EvaluateTrustFile(lockedTrust, guest, host, h1, new[] { dll1 }, true) == TrustDecision.LegacyOrInvalid,
                  "exclusively locked existing trust file fails closed");
        }
        File.WriteAllText(pluginsFile, dll2 + "\n" + dll1 + "\n");
        Check(LobbySyncGuard.TryReadPluginHashes(pluginsFile, out pluginList, out err) && pluginList.Length == 2 && pluginList[0] == dll1, "valid offer-plugins.txt");
        File.WriteAllText(pluginsFile, "bad-plugin-hash\n");
        Check(!LobbySyncGuard.TryReadPluginHashes(pluginsFile, out pluginList, out err), "corrupt offer-plugins.txt");

        return 0;
    }
}
''', encoding="utf-8")

        work = self.root / "cs-work"
        work.mkdir()

        # Compile against real CrusaderLobbySync.dll if installed, else compile LobbySync.cs with minimal stubs.
        real = find_game()
        if (real / DATA / "Managed/Assembly-CSharp.dll").is_file():
            shutil.copytree(real / DATA / "Managed", self.host.game / DATA / "Managed", dirs_exist_ok=True)
            shutil.copyfile(real / DATA / "Plugins/x86_64/CrusaderDE.dll",
                            self.host.game / DATA / "Plugins/x86_64/CrusaderDE.dll")
            prepare(self.host)
            bridge = self.host.game / "BepInEx/plugins" / BRIDGE
            compile_cmd = [str(csc), "/nologo", "/target:exe", "/out:" + str(driver_exe),
                           "/r:" + str(bridge), str(driver_src)]
            shutil.copyfile(bridge, self.root / BRIDGE)
        else:
            stubs = self.root / "Stubs.cs"
            stubs.write_text('''
using System;
namespace BepInEx {
    public class BepInPluginAttribute : Attribute { public BepInPluginAttribute(string a, string b, string c) {} }
    public class ManualLogSource { public void LogInfo(string s) {} public void LogWarning(string s) {} public void LogError(string s) {} }
    public class BaseUnityPlugin { protected ManualLogSource Logger = new ManualLogSource(); }
    public static class Paths { public static string GameRootPath = ""; }
}
namespace HarmonyLib {
    public class HarmonyPatchAttribute : Attribute { public HarmonyPatchAttribute(Type t, string m) {} }
    public class Harmony { public Harmony(string id) {} public void PatchAll(System.Reflection.Assembly a) {} }
}
namespace UnityEngine {
    public class GameObject { public T AddComponent<T>() where T : new() { return new T(); } }
    public class MonoBehaviour { public GameObject gameObject = new GameObject(); public T GetComponent<T>() { return default(T); } }
    public struct Rect { public Rect(float x, float y, float w, float h) {} }
    public class GUISkin { public object box; }
    public static class GUI { public static GUISkin skin = new GUISkin(); public static void Box(Rect r, string t) {} }
    public static class GUILayout { public static void BeginArea(Rect r, object s) {} public static void EndArea() {} public static void Label(string s) {} public static bool Button(string s) { return false; } }
    public static class Screen { public static int width = 1280; }
    public static class Time { public static float realtimeSinceStartup = 0f; }
    public static class Application { public static void Quit() {} }
}
namespace Steamworks {
    public struct CSteamID { public ulong m_SteamID; public CSteamID(ulong v) { m_SteamID = v; } public bool IsValid() { return m_SteamID != 0; } public static bool operator ==(CSteamID a, CSteamID b) { return a.m_SteamID == b.m_SteamID; } public static bool operator !=(CSteamID a, CSteamID b) { return a.m_SteamID != b.m_SteamID; } public override bool Equals(object o) { return o is CSteamID && ((CSteamID)o).m_SteamID == m_SteamID; } public override int GetHashCode() { return m_SteamID.GetHashCode(); } }
    public struct SteamNetworkingIdentity { public void SetSteamID(CSteamID id) {} public CSteamID GetSteamID() { return default(CSteamID); } }
    public struct SteamNetworkingMessagesSessionRequest_t { public SteamNetworkingIdentity m_identityRemote; }
    public struct SteamNetworkingMessage_t { public int m_cbSize; public SteamNetworkingIdentity m_identityPeer; public IntPtr m_pData; public static void Release(IntPtr p) {} }
    public enum EResult { k_EResultOK }
    public class Callback<T> : IDisposable { public static Callback<T> Create(Action<T> cb) { return new Callback<T>(); } public void Dispose() {} }
    public static class SteamUser { public static CSteamID GetSteamID() { return default(CSteamID); } }
    public static class SteamFriends { public static string GetFriendPersonaName(CSteamID id) { return ""; } }
    public static class SteamMatchmaking { public static int GetNumLobbyMembers(CSteamID id) { return 0; } public static CSteamID GetLobbyMemberByIndex(CSteamID id, int i) { return default(CSteamID); } public static CSteamID GetLobbyOwner(CSteamID id) { return default(CSteamID); } public static bool SetLobbyData(CSteamID id, string k, string v) { return true; } public static string GetLobbyData(CSteamID id, string k) { return ""; } public static void SetLobbyMemberData(CSteamID id, string k, string v) {} public static string GetLobbyMemberData(CSteamID id, CSteamID p, string k) { return ""; } }
    public static class SteamNetworkingMessages { public static void AcceptSessionWithUser(ref SteamNetworkingIdentity id) {} public static int ReceiveMessagesOnChannel(int c, IntPtr[] m, int n) { return 0; } public static EResult SendMessageToUser(ref SteamNetworkingIdentity id, IntPtr p, uint l, int f, int c) { return EResult.k_EResultOK; } }
}
namespace CrusaderDE {}
public static class SteamManager { public static bool Initialized = false; }
public static class Enums { public enum SceneIDS { FrontEnd } }
public class FileHeader { public string fileName; }
public class Platform_Multiplayer {
    public static Platform_Multiplayer Instance;
    public bool PendingMPLobby;
    public class MPLobby { public Steamworks.CSteamID id; public bool isHost; public string mapFileName; public string mapName; }
    public MPLobby GetActiveLobby() { return null; }
    public void SetMemberReadyState(bool s) {}
    public void SetInviteLobbyID(ulong id) {}
    public void HandleCommandline() {}
}
public class FRONT_Multiplayer { public static bool skirmishGame; public Platform_Multiplayer.MPLobby currentLobby; public void Update() {} public void ButtonClicked(string p) {} }
public class FatControler : UnityEngine.MonoBehaviour { public static FatControler instance; public static Enums.SceneIDS currentScene; public void Start() {} }
''', encoding="utf-8")
            compile_cmd = [str(csc), "/nologo", "/target:exe", "/out:" + str(driver_exe),
                           str(stubs), str(ROOT / "ModLoader/LobbySync.cs"), str(driver_src)]

        subprocess.run(compile_cmd, check=True, capture_output=True, text=True, creationflags=NO_WINDOW)
        result = subprocess.run([str(driver_exe), str(work), sys.executable],
                                capture_output=True, text=True, creationflags=NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stdout + "\n" + result.stderr)

        # Verify real Windows argv round-trip for trailing backslashes and embedded quotes.
        self.assertEqual(json.loads((work / "argv-roundtrip.json").read_text(encoding="utf-8")), [
            "C:\\Games\\",
            "C:\\Games\\\\",
            "C:\\My Games\\Stronghold Crusader\\",
            'C:\\Weird "Quoted" Path\\',
            'foo\\"bar',
            "",
        ])
        self.assertEqual(json.loads((work / "helper-argv.json").read_text(encoding="utf-8")), [
            "-B", "C:\\Mod Loader\\lobby_helper.py",
            "--game", "C:\\Games\\",
            "--file", "0123456789abcdef0123456789abcdef.zip",
            "--hash", "1" * 64,
            "--lobby", "109775241234567891",
            "--pid", "4242",
        ])

        # Verify C#-written v2 trust file is discovered by Python trusted_hosts() and never creates legacy filename.
        cs_trust = work / "trusted-v2-76561198000000001-76561198000000002.txt"
        self.assertTrue(cs_trust.is_file())
        self.assertFalse((work / "trusted-76561198000000001-76561198000000002.txt").exists())
        guest_v2 = self.put(self.guest.game / SYNC / cs_trust.name, cs_trust.read_bytes())
        self.assertEqual(trusted_hosts(self.guest), [guest_v2])

    def test_transaction_preflight_enforces_shared_profile_and_isolated_win32_process_probe(self):
        isolated_profile = self.root / "isolated-profile"
        shared_profile = self.root / "shared-default-profile"
        running_game = self.root / "running-game"
        isolated_profile.mkdir(parents=True, exist_ok=True)
        shared_profile.mkdir(parents=True, exist_ok=True)
        running_game.mkdir(parents=True, exist_ok=True)

        # Spawn a uniquely named probe executable so live Win32 enumeration never races
        # unrelated python.exe processes on the host.
        probe_src = self.root / f"preflight_probe_{uuid.uuid4().hex[:8]}.cs"
        probe_exe = running_game / f"crusader-preflight-{uuid.uuid4().hex[:12]}.exe"
        probe_src.write_text(
            "using System;\n"
            "using System.Threading;\n"
            "public static class PreflightProbe {\n"
            "    public static void Main() {\n"
            '        Console.WriteLine("READY");\n'
            "        Console.Out.Flush();\n"
            "        Thread.Sleep(60000);\n"
            "    }\n"
            "}\n",
            encoding="utf-8",
        )
        subprocess.run(
            [str(framework_dir() / "csc.exe"), "/nologo", "/out:" + str(probe_exe), str(probe_src)],
            check=True,
            capture_output=True,
            text=True,
            creationflags=NO_WINDOW,
        )
        proc = subprocess.Popen(
            [str(probe_exe)],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            creationflags=NO_WINDOW,
        )

        def _stop_probe():
            if proc.poll() is None:
                proc.kill()
                proc.wait(timeout=10)
            if proc.stdout:
                proc.stdout.close()
            if proc.stderr:
                proc.stderr.close()

        self.addCleanup(_stop_probe)
        self.assertEqual(proc.stdout.readline().strip(), "READY")

        isolated_other = Installation(self.guest.game, isolated_profile)
        isolated_running = Installation(running_game, isolated_profile)
        shared_other = Installation(self.guest.game, shared_profile)

        with mock.patch.object(lobby_sync, "require_closed", _REAL_REQUIRE_CLOSED), \
                mock.patch.object(manager, "require_closed", _REAL_REQUIRE_CLOSED), \
                mock.patch.object(lobby_sync, "default_profile", return_value=shared_profile), \
                mock.patch.object(lobby_sync, "find_all_games", return_value=[self.guest.game]), \
                mock.patch.object(manager, "GAME_EXE", probe_exe.name), \
                mock.patch.object(manager.subprocess, "run", side_effect=AssertionError("subprocess must not run")):
            # 1. Isolated profile: exact executable path match ignores a process running from another folder,
            #    but blocks when the matching executable runs from install.game.
            lobby_sync.require_profile_transaction_ready(isolated_other)
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                lobby_sync.require_profile_transaction_ready(isolated_running)

            # 2. Shared default Windows profile: preflight calls checker(None), so ANY running Crusader
            #    executable (even from a different folder) blocks the transaction via Win32 ctypes.
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                lobby_sync.require_profile_transaction_ready(shared_other)
            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                lobby_sync.require_profile_closed(shared_other)

        # 3. Shared default profile passes cleanly once the matching process exits.
        proc.kill()
        proc.wait(timeout=10)
        with mock.patch.object(lobby_sync, "require_closed", _REAL_REQUIRE_CLOSED), \
                mock.patch.object(manager, "require_closed", _REAL_REQUIRE_CLOSED), \
                mock.patch.object(lobby_sync, "default_profile", return_value=shared_profile), \
                mock.patch.object(lobby_sync, "find_all_games", return_value=[self.guest.game]), \
                mock.patch.object(manager, "GAME_EXE", probe_exe.name), \
                mock.patch.object(manager.subprocess, "run", side_effect=AssertionError("subprocess must not run")):
            lobby_sync.require_profile_transaction_ready(shared_other)
            lobby_sync.require_profile_transaction_ready(isolated_other)
