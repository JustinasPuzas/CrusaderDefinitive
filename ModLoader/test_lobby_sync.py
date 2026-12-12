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
import zipfile

import lobby_helper
import lobby_sync
import steam_scenarios
from lobby_sync import (
    BRIDGE, SYNC, apply_pack, describe, digest, evaluate_trust, format_trust_record,
    parse_trust_record, plugin_dll_hashes, prepare, prune_sessions, restore,
    session_file, snapshot, trust_file, validate_manifest, write_pack, write_trust_record,
)
from manager import DATA, GAME_EXE, NO_WINDOW, Installation, captain, file_version, find_game
from packages import ROOT, FRONTIER_LORDS, frontier_lords
from Shared.game import framework_dir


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
                self.assertEqual((guest_state / "wide-offer.txt").read_text(), sig)
                self.assertTrue(release.ready(self.guest))
                self.assertFalse(extra.exists())
                (guest_state / "rejoin-process.txt").write_text("81 101")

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
            (directory / "rejoin-process.txt").write_text(str(args.lobby) + " 221")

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

    def test_hash_pinned_trust_rejects_legacy_empty_and_changed_hashes(self):
        guest_id = 76561198000000001
        host_id = 76561198000000002
        self.put(self.host.game / "BepInEx/plugins/Solo.dll", b"solo-v1")
        self.put(self.host.game / "BepInEx/plugins/Pack/core.dll", b"core-v1")
        self.put(self.host.game / "BepInEx/plugins/Pack/readme.txt", b"notes")
        self.put(self.host.profile / "CustomLords/Guest Knight/Guest Knight.lordjson", b"lord")
        sig1, units1 = write_pack(self.host, self.file)
        plugins1 = plugin_dll_hashes(units1)
        self.assertEqual(plugins1, sorted([digest(b"solo-v1"), digest(b"core-v1")]))

        snapshot(self.host)
        self.assertEqual((self.host.game / SYNC / "offer-plugins.txt").read_text().splitlines(), plugins1)

        record_path = trust_file(self.guest, guest_id, host_id)
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig1, plugins1), "untrusted")

        # Legacy 0-byte trusted-<me>-<host>.txt must be treated as untrusted / legacy.
        record_path.parent.mkdir(parents=True, exist_ok=True)
        record_path.write_bytes(b"")
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig1, plugins1), "legacy")
        with self.assertRaises(ValueError):
            parse_trust_record("")

        # Explicit approval pins guest, host, exact manifest hash, and plugin DLL allowlist.
        write_trust_record(self.guest, guest_id, host_id, sig1, plugins1)
        parsed = parse_trust_record(record_path.read_text(encoding="utf-8"))
        self.assertEqual(parsed, {
            "version": 2,
            "guest": guest_id,
            "host": host_id,
            "manifest": sig1,
            "plugins": plugins1,
        })
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig1, plugins1), "approved")

        # Wrong guest or host SteamID in the file is rejected.
        self.assertEqual(evaluate_trust(record_path, guest_id + 1, host_id, sig1, plugins1), "legacy")
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id + 1, sig1, plugins1), "legacy")

        # Changed plugin DLL hash or unrecognized manifest hash halts auto-sync.
        self.put(self.host.game / "BepInEx/plugins/Solo.dll", b"solo-v2-evil")
        sig2, units2 = write_pack(self.host, self.file)
        plugins2 = plugin_dll_hashes(units2)
        self.assertNotEqual(sig1, sig2)
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig2, plugins2), "changed")
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig1, plugins2), "changed")
        self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig1, plugins1 + [digest(b"new.dll")]), "changed")

        # Malformed trust files (wrong version, leading-zero version/SteamID) are rejected.
        for bad in (
            "version=1\nguest=1\nhost=2\n",
            f"version=02\nguest={guest_id}\nhost={host_id}\nmanifest={sig1}\n",
            f"version=2\nguest=0{guest_id}\nhost={host_id}\nmanifest={sig1}\n",
            f"version=2\nguest={guest_id}\nhost=0{host_id}\nmanifest={sig1}\n",
        ):
            record_path.write_text(bad, encoding="utf-8")
            self.assertEqual(evaluate_trust(record_path, guest_id, host_id, sig1, plugins1), "legacy")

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
                    self.put(folder / "new" / "stale.dll", b"disposable staging")
                stamp = 1_700_000_000 + index * 100
                os.utime(folder, (stamp, stamp))

        # Active session referenced by session.json (oldest timestamp, must NEVER be deleted).
        active_token = "a" * 32
        active_file = self.put(game_sessions / active_token / "before" / "Original.dll", b"active")
        os.utime(game_sessions / active_token, (1_600_000_000, 1_600_000_000))
        self.put(session_file(self.guest), json.dumps({"token": active_token, "changes": [], "units": []}).encode())

        # Completed session with a user-edited copy in after/ (oldest timestamp, must NEVER be deleted).
        edited_token = "b" * 32
        edited_file = self.put(profile_sessions / edited_token / "after" / "Guest Knight" / "edited.aivjson", b"custom")
        os.utime(profile_sessions / edited_token, (1_500_000_000, 1_500_000_000))

        # Unrestored backup session with a file in before/ (must NEVER be deleted).
        backup_token = "c" * 32
        backup_file = self.put(game_sessions / backup_token / "before" / "Parked.dll", b"parked")
        os.utime(game_sessions / backup_token, (1_500_000_000, 1_500_000_000))

        removed = prune_sessions(self.guest, max_sessions=3)
        self.assertEqual(removed, 10)  # 5 oldest on game + 5 oldest on profile
        self.assertEqual(active_file.read_bytes(), b"active")
        self.assertEqual(edited_file.read_bytes(), b"custom")
        self.assertEqual(backup_file.read_bytes(), b"parked")

        kept_game = {p.name for p in game_sessions.iterdir()}
        kept_profile = {p.name for p in profile_sessions.iterdir()}
        self.assertEqual(kept_game, set(completed_tokens[-3:]) | {active_token, backup_token})
        self.assertEqual(kept_profile, set(completed_tokens[-3:]) | {edited_token})
        self.assertFalse((game_sessions / completed_tokens[-1] / "new").exists())
        self.assertFalse((profile_sessions / completed_tokens[-1] / "new").exists())

        # Corrupt session.json fails safe without deleting anything.
        session_file(self.guest).write_text("{corrupt", encoding="utf-8")
        self.assertEqual(prune_sessions(self.guest, max_sessions=0), 0)
        self.assertEqual({p.name for p in game_sessions.iterdir()}, kept_game)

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
                os.utime(folder, (1_700_000_000 + i * 100, 1_700_000_000 + i * 100))
        edited = self.put(profile_sessions / ("e" * 32) / "after" / "EditedLord" / "custom.aivjson", b"edited")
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

        # An os.walk failure on a session directory must fail closed (keep the directory).
        uncertain = self.guest.game / SYNC / "sessions" / ("d" * 32)
        (uncertain / "before").mkdir(parents=True)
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

        real_rmtree = shutil.rmtree
        blocked_staging = []

        def deny_staging_rmtree(path, *args, **kwargs):
            if Path(path).name == "new":
                blocked_staging.append(Path(path))
                raise PermissionError("locked staging dir")
            return real_rmtree(path, *args, **kwargs)

        with mock.patch.object(lobby_sync.shutil, "rmtree", side_effect=deny_staging_rmtree):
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

        // 1. Trust evaluation: missing, legacy 0-byte, corrupt, pinned match, changed manifest/plugin.
        string trust = Path.Combine(work, "trusted-" + guest + "-" + host + ".txt");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h1, new[] { dll1 }, true) == TrustDecision.Untrusted, "missing trust file");

        File.WriteAllBytes(trust, new byte[0]);
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h1, new[] { dll1 }, true) == TrustDecision.LegacyOrInvalid, "legacy 0-byte trust file");
        Check(LobbySyncGuard.PromptMessageForTrust(TrustDecision.LegacyOrInvalid).IndexOf("unpinned", StringComparison.OrdinalIgnoreCase) >= 0, "legacy prompt");

        LobbySyncGuard.WriteTrustFile(trust, guest, host, h1, new[] { dll2, dll1 });
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h1, new[] { dll1, dll2 }, true) == TrustDecision.Approved, "exact hash match approved");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest + 1, host, h1, new[] { dll1, dll2 }, true) == TrustDecision.LegacyOrInvalid, "wrong guest rejected");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host + 1, h1, new[] { dll1, dll2 }, true) == TrustDecision.LegacyOrInvalid, "wrong host rejected");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h2, new[] { dll1, dll2 }, true) == TrustDecision.Changed, "changed manifest hash rejected");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h1, new[] { dll1, dll3 }, true) == TrustDecision.Changed, "changed plugin dll hash rejected");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h1, new[] { dll1, dll2, dll3 }, true) == TrustDecision.Changed, "new plugin dll hash rejected");
        Check(LobbySyncGuard.EvaluateTrustFile(trust, guest, host, h1, new[] { dll1, dll2 }, false) == TrustDecision.Changed, "invalid wire plugins rejected");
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

        // 5. Cross-interop: read a trust file written by Python.
        string pyTrust = Path.Combine(work, "py-trust.txt");
        Check(LobbySyncGuard.EvaluateTrustFile(pyTrust, guest, host, h1, new[] { dll1, dll2 }, true) == TrustDecision.Approved, "python-written trust file approved by C#");

        return 0;
    }
}
''', encoding="utf-8")

        work = self.root / "cs-work"
        work.mkdir()
        (work / "py-trust.txt").write_text(
            format_trust_record(76561198000000001, 76561198000000002, "1" * 64, ["a" * 64, "b" * 64]),
            encoding="utf-8",
        )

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

        # Verify C#-written trust file is parsed and approved identically by Python.
        cs_trust = work / "trusted-76561198000000001-76561198000000002.txt"
        self.assertEqual(
            evaluate_trust(cs_trust, 76561198000000001, 76561198000000002, "1" * 64, ["a" * 64, "b" * 64]),
            "approved",
        )
