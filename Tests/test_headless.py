"""Headless slot checks. No installed game or native match is needed."""
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch
import uuid

from Shared import headless
from Shared.game import GAME_NAME
from Mods.PlayerSkirmish import play
from Mods.LargeMaps import probe
from Tests import FrontierMatchProbe as frontier, HeadlessSoak


class HeadlessTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(dir=headless.scratch() if os.name == "nt" and Path("D:/").is_dir() else None)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        root = patch.object(headless, "ROOT", self.root)
        root.start()
        self.addCleanup(root.stop)
        if self.root.drive.upper() != "D:":
            guard = patch.object(headless, "on_d", side_effect=lambda path: path.resolve())
            guard.start()
            self.addCleanup(guard.stop)

    def test_isolation_overrides_parent_and_preserves_one_session_per_match(self):
        with patch.dict(os.environ, FRONTIER_REPLAY_DIR="shared", FRONTIER_SESSION="parent",
                        CAPTAIN_ADVISER_DIR="inherited", FRONTIER_TEAM_RULES="default=terra"):
            with headless.temporary_slot() as first, headless.temporary_slot() as second:
                self.assertNotEqual(first.work, second.work)
                self.assertNotEqual(first.env["FRONTIER_SESSION"], second.env["FRONTIER_SESSION"])
                for slot in (first, second):
                    uuid.UUID(slot.env["FRONTIER_SESSION"])
                    self.assertEqual(slot.env["FRONTIER_REPLAY_DIR"], "off")
                    self.assertEqual(slot.env["FRONTIER_TEAM_RULES"], "default=local")
                    for key in ("TMP", "TEMP", "TMPDIR", "CAPTAIN_ADVISER_DIR"):
                        directory = Path(slot.env[key])
                        self.assertTrue(directory.is_dir() and slot.work in directory.parents)
                self.assertEqual(os.environ["FRONTIER_SESSION"], "parent")
                self.assertEqual(os.environ["FRONTIER_REPLAY_DIR"], "shared")
        self.assertFalse(first.work.exists())

    def test_memory_floor_is_checked_before_launch(self):
        with headless.temporary_slot() as slot, patch.object(headless, "available_bytes", return_value=2684354559), \
                patch.object(subprocess, "Popen") as start:
            with self.assertRaisesRegex(RuntimeError, "2.5 GiB"):
                slot.run(["unused"], timeout=1)
            start.assert_not_called()

    def test_peers_inherit_identical_session(self):
        with headless.temporary_slot() as slot, patch.object(headless, "available_bytes", return_value=2684354560):
            command = [sys.executable, "-c", "import os;print(os.environ['FRONTIER_SESSION'])"]
            for _ in range(2):
                result = slot.run(command, timeout=10)
                self.assertEqual(result.stdout.strip(), slot.env["FRONTIER_SESSION"])

    @unittest.skipUnless(os.name == "nt", "Windows process exit codes")
    def test_hidden_child_preserves_utf8_and_full_exit_status(self):
        with headless.temporary_slot() as slot:
            for code in (0xC0000005, 0xE0434352):
                with self.subTest(code=code):
                    script = ("import ctypes, sys; sys.stdout.buffer.write(b'\\xe6\\xbc\\xa2'); "
                              f"sys.stdout.flush(); ctypes.windll.kernel32.ExitProcess(ctypes.c_uint32({code}))")
                    result = slot.run([sys.executable, "-B", "-c", script], timeout=10)
                    self.assertEqual(result.returncode, code)
                    self.assertEqual(result.stdout, "\u6f22")

    def test_frontier_reports_failure_despite_malformed_utf8_in_host_log(self):
        raw = b"diagnostic: \xff\n"
        script = f"import sys; sys.stdout.buffer.write({raw!r}); sys.exit(7)"
        with headless.temporary_slot() as slot, contextlib.redirect_stdout(io.StringIO()) as display:
            log = slot.work / "host.log"
            code = frontier.run_probe_job([sys.executable, "-B", "-c", script], slot.work,
                                          slot.env, log, timeout=10, slot=slot)
            self.assertEqual(code, 7)
            self.assertEqual(log.read_bytes(), raw)
            self.assertIn("diagnostic: \ufffd", display.getvalue())

    @unittest.skipUnless(os.name == "nt", "Windows process exit codes")
    def test_captain_cli_preserves_high_bit_slot_status(self):
        native = self.root / (GAME_NAME + "_Data/Plugins/x86_64/CrusaderDE.dll")
        native.parent.mkdir(parents=True)
        native.touch()
        # Exercise the actual CLI exit through CPython without building or running Captain.
        script = f"""
import hashlib, runpy, subprocess, sys
from unittest.mock import patch
sys.path.insert(0, {str(play.ROOT)!r})
from Shared import game, headless
result = subprocess.CompletedProcess([], int(sys.argv.pop()))
with patch.object(game, 'NATIVE_SHA256', hashlib.sha256(b'').hexdigest()), \
     patch.object(headless.Slot, 'compile'), patch.object(headless.Slot, 'run', return_value=result):
    runpy.run_path({str(play.HERE / 'play.py')!r}, run_name='__main__')
"""
        for code in (0xC0000005, 0xE0434352):
            with self.subTest(code=code):
                result = subprocess.run([sys.executable, "-B", "-c", script, "--headless", "--game",
                                         str(self.root), str(code)], capture_output=True, timeout=15,
                                        creationflags=headless.NO_WINDOW)
                self.assertEqual(result.returncode, code, result.stderr)

    def test_wide_slot_and_ordinary_builds_use_the_same_entry_point_and_sampler(self):
        with headless.temporary_slot() as slot, patch.object(probe, "framework_dir", return_value=self.root), \
                patch.object(subprocess, "run") as ordinary, patch.object(slot, "compile") as cached:
            probe.compile_engine(self.root, slot.work)
            probe.compile_engine(self.root, slot.work, slot=slot, lockstep=True)
            command = ordinary.call_args.args[0]
            self.assertEqual(cached.call_args.args[0], command + ["/define:HEADLESS_LOCKSTEP"])
            self.assertIn("/utf8output", command)
            self.assertIn("/main:_CrusaderUtf8ConsoleEntry", command)
            self.assertIn(str(probe.HERE / "PlacementFootprintProbe.cs"), command)
            shim = slot.work / "_utf8_console_main_EditorProbe.cs"
            self.assertIn(str(shim), command)
            self.assertIn("global::EditorProbe.Main(args)", shim.read_text(encoding="utf-8"))

    @unittest.skipUnless(os.name == "nt", "Windows job lifetime")
    def test_root_exit_cleans_up_descendants_with_pipes_and_log_files(self):
        worker = ("import pathlib,time; lock=open('busy','w'); pathlib.Path('ready').touch(); "
                  "time.sleep(8); pathlib.Path('orphan').touch()")
        launcher = f"""import pathlib,subprocess,sys,time
subprocess.Popen([sys.executable, '-B', '-c', {worker!r}], creationflags=subprocess.CREATE_NO_WINDOW)
while not pathlib.Path('ready').exists(): time.sleep(0.01)
sys.exit(3)
"""
        for piped, timeout in ((False, False), (True, False), (True, True)):
            with self.subTest(piped=piped, timeout=timeout), headless.temporary_slot() as slot, \
                    (slot.work / "log").open("wb") as log:
                if timeout:
                    with self.assertRaises(subprocess.TimeoutExpired):
                        slot.run([sys.executable, "-B", "-c", launcher.replace("sys.exit(3)", "time.sleep(8)")],
                                 timeout=2)
                else:
                    result = slot.run([sys.executable, "-B", "-c", launcher], timeout=5,
                                      stdout=subprocess.PIPE if piped else log, stderr=subprocess.STDOUT)
                    self.assertEqual(result.returncode, 3)
                self.assertTrue((slot.work / "ready").exists())
                # Windows refuses to delete this file while the grandchild holds it.
                (slot.work / "busy").unlink()
                self.assertFalse((slot.work / "orphan").exists())

    @unittest.skipUnless(os.name == "nt", "Windows job lifetime")
    def test_interrupt_during_captain_output_releases_scratch(self):
        native = self.root / (GAME_NAME + "_Data/Plugins/x86_64/CrusaderDE.dll")
        native.parent.mkdir(parents=True)
        native.touch()
        ready = threading.Event()
        class Output(io.StringIO):
            def write(self, text):
                if "ready" in text:
                    ready.set()
                return super().write(text)

        def fake_build(data, work):
            exe = work / "Captain.exe"
            source = exe.with_suffix(".cs")
            source.write_text('''class Worker {
                static void Main() {
                    System.Console.WriteLine("ready");
                    System.Threading.Thread.Sleep(2500);
                    System.IO.File.WriteAllText(@"''' + str(self.root / "orphan") + '''", "done");
                }
            }''')
            headless.compile_hidden([str(play.framework_dir() / "csc.exe"), "/nologo", "/utf8output",
                                     "/out:" + str(exe), str(source)])
            return exe

        wait = subprocess.Popen.wait
        def interrupt(proc, *args, **kwargs):
            if (threading.current_thread() is threading.main_thread() and headless._LAUNCH in proc.args
                    and proc.poll() is None and ready.wait(5)):
                ready.clear()
                raise KeyboardInterrupt
            return wait(proc, *args, **kwargs)

        with patch.object(play, "NATIVE_SHA256", hashlib.sha256(b"").hexdigest()), \
                patch.object(tempfile, "tempdir", str(self.root)), \
                patch.dict(os.environ, TEMP=str(self.root), TMP=str(self.root), TMPDIR=str(self.root)), \
                patch.object(play, "compile_captain", side_effect=fake_build), \
                patch.object(sys, "argv", ["play", "--game", str(self.root)]), \
                contextlib.redirect_stdout(Output()), \
                patch.object(subprocess.Popen, "wait", interrupt), \
                self.assertRaises(KeyboardInterrupt):
            play.main()
        self.assertFalse((self.root / "orphan").exists())

    def test_build_cache_reuses_bytes_across_slots_and_invalidates_inputs(self):
        compiler, source, ref = [self.root / name for name in ("csc.exe", "source.cs", "ref.dll")]
        for path in (compiler, source, ref):
            path.write_bytes(b"v1")
        def compile_once(command, **kwargs):
            output = next(arg[5:] for arg in command if arg.startswith("/out:"))
            Path(output).write_bytes(source.read_bytes() + ref.read_bytes())
            return subprocess.CompletedProcess(command, 0)
        def build(flag="/optimize+"):
            with headless.temporary_slot() as slot:
                output = slot.work / "probe.exe"
                slot.compile([str(compiler), flag, "/out:" + str(output), "/r:" + str(ref), str(source)])
                return output.read_bytes()
        with patch.object(subprocess, "run", side_effect=compile_once) as run:
            self.assertEqual(build(), b"v1v1")
            self.assertEqual(build(), b"v1v1")
            self.assertEqual(run.call_count, 1)
            self.assertEqual(run.call_args.kwargs["creationflags"], headless.NO_WINDOW)
            source.write_bytes(b"v2")
            self.assertEqual(build(), b"v2v1")
            ref.write_bytes(b"v3")
            self.assertEqual(build(), b"v2v3")
            build("/optimize-")
            self.assertEqual(run.call_count, 4)

    def test_frontier_forwards_replay_policy_and_seed_to_each_match(self):
        sessions = set()
        def fake_build(data, files, stage, **kwargs):
            (stage / "CaptainPeer.exe").write_bytes(b"peer")
            files["game", (frontier.PLUGIN / "CaptainPeer.exe").as_posix()] = b"peer"
        def simulate(slot, command, **kwargs):
            self.assertEqual(slot.work, Path(command[4]))
            self.assertEqual(slot.env["FRONTIER_REPLAY_DIR"], "off")
            self.assertEqual(slot.env["CRUSADER_CONSOLE_UTF8"], "1")
            self.assertEqual(command[-1], "0")
            sessions.add(slot.env["FRONTIER_SESSION"])
            (slot.work / "result.json").write_text(json.dumps({"mode": command[5]}))
            return subprocess.CompletedProcess(command, 0)
        with patch.object(frontier, "find_game", return_value=self.root), \
                patch.object(frontier, "framework_dir", return_value=self.root), \
                patch.object(frontier, "get_loader", return_value={}), \
                patch.object(frontier, "build", side_effect=fake_build), \
                patch.object(headless.Slot, "compile"), patch.object(headless.Slot, "run", simulate), \
                patch.object(sys, "argv", ["probe", "--map", "sample.map", "--lockstep",
                                           "--seed", "0", "--prebuilt", "off"]), \
                contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(frontier.main(), 0)
        self.assertEqual(len(sessions), 2)

    def test_captain_lockstep_is_opt_in(self):
        native = self.root / (GAME_NAME + "_Data/Plugins/x86_64/CrusaderDE.dll")
        native.parent.mkdir(parents=True)
        native.touch()
        with patch.object(play, "NATIVE_SHA256", hashlib.sha256(b"").hexdigest()), \
                patch.object(play, "framework_dir", return_value=self.root), \
                patch.object(headless.Slot, "compile"), patch.object(headless.Slot, "run") as run:
            run.return_value = subprocess.CompletedProcess([], 0)
            for flag, expected in (("--headless", "False"), ("--lockstep", "True")):
                with patch.object(sys, "argv", ["play", flag, "--game", str(self.root), "--seed", "89"]):
                    self.assertEqual(play.main(), 0)
                command = run.call_args.args[0]
                self.assertEqual(command[4], "89")
                self.assertEqual(command[-1], expected)

    def test_soak_requires_overlapping_native_processes(self):
        for label, binary in (("captain1", "Captain.exe"), ("captain2", "Captain.exe"),
                              ("frontier", "FrontierMatchProbe.exe"), ("wide", "EditorProbe.exe")):
            (self.root / label).mkdir()
            (self.root / label / "runner.log").write_text(f"slot-time {binary} 100 200\n")
        log = self.root / "wide/runner.log"
        log.write_text("slot-time EditorProbe.exe 10 80\nslot-time EditorProbe.exe 220 310\n")
        self.assertEqual(HeadlessSoak.native_overlap(self.root), 0)
        log.write_text("slot-time EditorProbe.exe 10 130\nslot-time EditorProbe.exe 150 310\n")
        self.assertEqual(HeadlessSoak.native_overlap(self.root), 80e-9)

    @unittest.skipUnless(os.name == "nt", "Windows probe launcher")
    def test_wide_resume_uses_the_same_private_save_and_seed(self):
        native = self.root / (GAME_NAME + "_Data/Plugins/x86_64/CrusaderDE.dll")
        native.parent.mkdir(parents=True)
        native.touch()
        phases = []
        def simulate(slot, command, **kwargs):
            self.assertEqual(str(slot.work), command[2])
            self.assertEqual((slot.work / "seed.txt").read_text(), "91")
            save = slot.work / "six-keeps.sav"
            if command[-1].endswith("march"):
                save.write_bytes(b"fixture")
            if command[-1].endswith("resume"):
                self.assertEqual(save.read_bytes(), b"fixture")
            phases.append(command[-1])
            return subprocess.CompletedProcess(command, 0, "", "")
        with patch.object(probe, "NATIVE_SHA256", hashlib.sha256(b"").hexdigest()), \
                patch.object(probe, "compile_engine", return_value=self.root / "EditorProbe.exe") as build, \
                patch.object(headless.Slot, "run", simulate), contextlib.redirect_stdout(io.StringIO()), \
                patch.object(sys, "argv", ["probe", "--game", str(self.root), "--match", "--size", "1600",
                                           "--lockstep", "--seed", "91"]):
            self.assertEqual(probe.main(), 0)
            self.assertTrue(build.call_args.kwargs["lockstep"])
        self.assertEqual(phases, ["match-1600-write", "match-1600-march", "match-1600-resume"])


class GuardTests(unittest.TestCase):
    def test_rejects_non_scratch_drives_before_writing(self):
        for drive in ("C", "F"):
            with self.assertRaises(ValueError):
                headless.on_d(Path(drive + ":/wrong"))

    def test_invalid_lockstep_combinations_fail_before_build_or_launch(self):
        for module, args in [(play, ["--lockstep", option]) for option in
                             ("--interactive", "--terra", "--open-replay")] + [
                (play, ["--lockstep", "--seed", "2147483648"]),
                (probe, ["--lockstep", "--resources"]),
                (frontier, ["--seed", "12"]),
                (frontier, ["--lockstep", "--seed", "-2147483649"])]:
            with self.subTest(args=args), patch.object(sys, "argv", ["probe", *args]), \
                    contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as error:
                module.main()
            self.assertEqual(error.exception.code, 2)
