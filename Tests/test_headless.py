"""Headless slot checks. No installed game or native match is needed."""
from concurrent.futures import ThreadPoolExecutor
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import posixpath
import signal
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import MagicMock, patch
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

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework required")
    def test_offline_begin_setup_and_match_forward_lockstep_init_mode(self):
        fw = play.framework_dir()
        if not (fw / "csc.exe").is_file():
            self.skipTest("Missing compiler")
        harness = self.root / "OfflineLockstepHarness.cs"
        exe = self.root / "OfflineLockstepHarness.exe"
        harness.write_text(r'''
using System;
using System.Collections.Generic;
using System.IO;
using Crusader.Offline;

public static unsafe class EngineInterface
{
    public struct PlayStateReturnData { public int game_time; }
    public struct MultiplayerSetupData
    {
        public int advanced_skirmish_options, advopt_pre_build, advopt_enemy_hps;
        public int starting_goods_level, fairness, peacetime, autosave, starting_gamespeed;
        public int[] start_keep_location_order;
    }
    public struct LoadMapReturnData
    {
        public int mapSize, computer_register0, computer_register1, computer_register2, computer_register3;
    }

    public static readonly List<bool> InitSkirmishCalls = new List<bool>();
    public static int PreInitEditorCalls;
    public static int StartMultiplayerCalls;
    public static int StartSyncedCalls;
    public static int LastSeed;

    public static void Reset()
    {
        InitSkirmishCalls.Clear();
        PreInitEditorCalls = 0;
        StartMultiplayerCalls = 0;
        StartSyncedCalls = 0;
        LastSeed = 0;
    }

    public static void sendPath(string assets, string autoSave, string work) {}
    public static void DLL_PreInitMap_Editor(int size, int a, bool b, bool c, byte* info) { PreInitEditorCalls++; }
    public static MultiplayerSetupData initMultiplayerGame(bool skirmish, byte[] restart)
    {
        if (restart == null || restart.Length != 0) throw new InvalidOperationException("Expected empty restart payload.");
        InitSkirmishCalls.Add(skirmish);
        return new MultiplayerSetupData { start_keep_location_order = new int[8] };
    }
    public static void setMultiplayerStartingData(MultiplayerSetupData setup) {}
    public static void InitAIVLoading() {}
    public static void RegisterMPPlayer(int seat, string name, int team, bool local, int steamId) {}
    public static void DLL_SetMPRandSeed(int seed) { LastSeed = seed; }
    public static void StartMultiplayerGame(bool b) { StartMultiplayerCalls++; }
    public static void DLL_StartMultiplayerGameSynced() { StartSyncedCalls++; }
    public static int DLL_LoadSaveGame(byte* p, int len, byte* info, bool map) { return 1; }
    public static int DLL_RunTick(short* t, byte* r, bool a, int mx, int my, bool b, bool c, bool d, byte* s,
        bool e, bool f, bool g, bool h, bool i, bool j, bool k, bool l, int m, int n, int o, int p, int q, int u,
        int v, int w, bool x, bool y, int z, int aa, byte* chores, int* sel, bool ab, int px, int py,
        int minX, int maxX, int minY, int maxY)
    { return 0; }
}

public static class Enums
{
    public enum eStructs { STRUCT_KEEP_ONE = 40, STRUCT_KEEP_FIVE = 44 }
}

public class Building { public int Owner, Type; }
public class Battlefield { public Building[] Buildings() { return new Building[0]; } }

public unsafe class Captain
{
    public int MouseX, MouseY;
    public bool SawPeaceTimer, Manual;
    public Captain(int seat, string rival, bool online, int[] rivals) {}
    public void SetFrontier(string name, int[] seats, int team) {}
    public void ConfigureRecording(string id, int seat, int mapSize) {}
    public void StartRecording(string[] names, string data) {}
    public void SetMapBounds(int size) {}
    public void SetPeaceMinutes(int minutes) {}
    public void ConfigureArena(string map, bool prebuilt) {}
    public void EnableCheckpoints() {}
    public void ObservePeaceTimer(int clock, int remaining) {}
    public void ObserveRecordingStep(int tick, EngineInterface.PlayStateReturnData* hud, Battlefield board) {}
    public void RecordReplayCheckpoint(int tick, EngineInterface.PlayStateReturnData* hud, Battlefield board, bool force) {}
    public bool ObserveResult(int tick, EngineInterface.PlayStateReturnData* hud, int* score, string[] names, int rivals) { return false; }
    public void ObserveArmy(EngineInterface.PlayStateReturnData* hud) {}
    public bool ManualTurn(int tick, EngineInterface.PlayStateReturnData* hud, Battlefield board, int* selected) { return false; }
    public void Step(int tick, EngineInterface.PlayStateReturnData* hud, Battlefield board, int* selected) {}
    public void WaitForAdvice(int tick, EngineInterface.PlayStateReturnData* hud, Battlefield board) {}
    public void Finish(int tick, int seed, EngineInterface.PlayStateReturnData* hud, int* score, string report, bool stopped, int gold) {}
}

namespace Crusader.Game
{
    public static class GameBuild
    {
        public static void RequireSupportedModule() {}
        public static void EnsureSupported() {}
    }

    public static class GameWorld
    {
        public static bool TryReadPeaceTimer(short[] tiles, int count, out int remaining) { remaining = 0; return false; }
        public static EngineInterface.LoadMapReturnData LoadSkirmishMap(string path)
        {
            return new EngineInterface.LoadMapReturnData {
                mapSize = 400, computer_register0 = 0, computer_register1 = 31, computer_register2 = 32, computer_register3 = 33
            };
        }
        public static int ReadScore() { return 0; }
    }

    public static class FrontierLords
    {
        public static readonly string[] Names = { "The Salt Widow", "The Copper Rider" };
    }
}

namespace Crusader.Offline
{
    public static class CustomLord
    {
        public static void Register(int seat, int lord, int team, string profile, string castle) {}
    }
}

public static class LockstepContractHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        string data = args[0];
        string assets = Path.Combine(data, "StreamingAssets");
        string work = args[1];

        // 1. Default 2-arg public BeginSetup preserves skirmish mode (lockstep=false).
        EngineInterface.Reset();
        OfflineSimulation.BeginSetup(assets, work);
        Require(EngineInterface.PreInitEditorCalls == 0, "Default BeginSetup must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0],
            "Default BeginSetup must call initMultiplayerGame(true, ...).");

        // 2. Snapshot 3-arg BeginSetup(assets, work, resume) preserves restoring and lockstep=false.
        EngineInterface.Reset();
        OfflineSimulation.BeginSetup(assets, work, false);
        Require(EngineInterface.PreInitEditorCalls == 0, "BeginSetup(..., false) must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0],
            "BeginSetup(..., false) must call initMultiplayerGame(true, ...).");

        EngineInterface.Reset();
        OfflineSimulation.BeginSetup(assets, work, true);
        Require(EngineInterface.PreInitEditorCalls == 1, "Snapshot restore BeginSetup(..., true) must pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0],
            "Snapshot restore BeginSetup(..., true) must keep default lockstep=false.");

        // 3. Explicit lockstep parameter toggles initMultiplayerGame(!lockstep, ...).
        EngineInterface.Reset();
        OfflineSimulation.BeginSetup(assets, work, lockstep: false);
        Require(EngineInterface.PreInitEditorCalls == 0, "BeginSetup(lockstep: false) must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0],
            "BeginSetup(lockstep: false) must call initMultiplayerGame(true, ...).");

        EngineInterface.Reset();
        OfflineSimulation.BeginSetup(assets, work, lockstep: true);
        Require(EngineInterface.PreInitEditorCalls == 0, "BeginSetup(lockstep: true) must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && !EngineInterface.InitSkirmishCalls[0],
            "BeginSetup(lockstep: true) must call initMultiplayerGame(false, ...).");

        EngineInterface.Reset();
        OfflineSimulation.BeginSetup(assets, work, false, true);
        Require(EngineInterface.PreInitEditorCalls == 0, "BeginSetup(..., false, true) must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && !EngineInterface.InitSkirmishCalls[0],
            "BeginSetup(..., false, true) must call initMultiplayerGame(false, ...).");

        // 4. Match.Run forwards lockstep=false -> skirmish init + StartMultiplayerGame.
        EngineInterface.Reset();
        Match.Run(data, work, 1, 1234, "", false, false, 1, false, false, 0, "Border Patrol", true, null, false);
        Require(EngineInterface.PreInitEditorCalls == 0, "Non-lockstep Match.Run must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0],
            "Non-lockstep Match.Run must call initMultiplayerGame(true, ...).");
        Require(EngineInterface.StartMultiplayerCalls == 1 && EngineInterface.StartSyncedCalls == 0,
            "Non-lockstep Match.Run must take StartMultiplayerGame path.");

        // 5. Match.Run forwards lockstep=true -> multiplayer init + DLL_StartMultiplayerGameSynced.
        EngineInterface.Reset();
        Match.Run(data, work, 1, 4321, "", false, false, 1, false, false, 0, "Border Patrol", true, null, true);
        Require(EngineInterface.PreInitEditorCalls == 0, "Lockstep Match.Run must not pre-init editor.");
        Require(EngineInterface.InitSkirmishCalls.Count == 1 && !EngineInterface.InitSkirmishCalls[0],
            "Lockstep Match.Run must call initMultiplayerGame(false, ...).");
        Require(EngineInterface.StartMultiplayerCalls == 0 && EngineInterface.StartSyncedCalls == 1,
            "Lockstep Match.Run must take DLL_StartMultiplayerGameSynced path.");
        Require(EngineInterface.LastSeed == 4321, "Lockstep Match.Run must seed the native RNG.");

        // 6. Lockstep rejects interactive or terra before native setup.
        EngineInterface.Reset();
        foreach (bool interactive in new[] { true, false })
        {
            bool rejected = false;
            try { Match.Run(data, work, 1, 1234, "", false, interactive, 1, !interactive, false, 0, "Border Patrol", true, null, true); }
            catch (ArgumentException) { rejected = true; }
            Require(rejected, "Lockstep must reject interactive and terra runs.");
        }
        Require(EngineInterface.InitSkirmishCalls.Count == 0, "Rejected lockstep run must fail before BeginSetup.");
        return 0;
    }
}
''', encoding="utf-8")
        data = self.root / "fake-data"
        (data / "StreamingAssets/Maps").mkdir(parents=True)
        (data / "StreamingAssets/Maps/Border Patrol.map").write_bytes(b"map")
        work = self.root / "match-work"
        headless.compile_hidden([
            str(fw / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
            "/main:LockstepContractHarness", "/out:" + str(exe),
            str(play.ROOT / "Shared/Offline/OfflineSimulation.cs"),
            str(play.ROOT / "Mods/PlayerSkirmish/Match.cs"),
            str(harness),
        ])
        result = subprocess.run(
            [str(exe), str(data), str(work)],
            cwd=self.root, capture_output=True, text=True, timeout=15, creationflags=headless.NO_WINDOW,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework required")
    def test_wide_match_probe_init_mode_respects_headless_lockstep_and_cooperative(self):
        fw = probe.framework_dir()
        if not (fw / "csc.exe").is_file():
            self.skipTest("Missing compiler")
        harness = self.root / "WideLockstepHarness.cs"
        harness.write_text(r'''
using System;
using System.Collections.Generic;
using System.Reflection;

public static unsafe class EngineInterface
{
    public struct LogicDebugInfo
    {
        public int mapOfset, structure_layer, wall_gfx_layer, logic_layer, logic2_layer;
        public int height_layer, default_height_layer, path_linkage_layer, path_connection_layer, organism_layer;
        public byte wall_owner_layer;
    }
    public struct LoadMapReturnData
    {
        public int errorCode, mapSize, multiplayerMap, playerID;
        public int computer_register0, computer_register1, computer_register2, computer_register3, computer_register4, computer_register5;
    }
    public struct MultiplayerSetupData
    {
        public int advanced_skirmish_options, starting_goods_level, fairness, autosave, advopt_pre_build, starting_gamespeed;
        public int[] start_keep_location_order;
    }
    public struct PlayStateReturnData { public int game_time, numSelectedChimps; }

    public static readonly List<bool> InitSkirmishCalls = new List<bool>();
    public static int StartMultiplayerCalls;
    public static int StartSyncedCalls;

    public static void Reset()
    {
        InitSkirmishCalls.Clear();
        StartMultiplayerCalls = 0;
        StartSyncedCalls = 0;
    }

    public static void DLL_GetLayerDebug(int x, int y, byte* info) {}
    public static void DLL_SetEditorPlayer(int seat) {}
    public static void DLL_StartMapAction(int tool) {}
    public static void DLL_MapAction(int tool, int x, int y, int size, int seat, bool a, bool b, int phase) {}
    public static void DLL_PreInitMap_Editor(int size, int a, bool b, bool c, byte* info)
    {
        var loaded = (LoadMapReturnData*)info;
        loaded->errorCode = 1;
        loaded->mapSize = size;
    }
    public static void DLL_LoadMapToPlay(int a, byte* p, int plen, byte* d, bool b, byte* n, int nlen, bool c, int e, int f, bool g)
    {
        var loaded = (LoadMapReturnData*)d;
        loaded->errorCode = 1;
        loaded->mapSize = 800;
        loaded->multiplayerMap = 1;
        loaded->playerID = 1;
    }
    public static int DLL_SaveSaveGame(byte* p, int len, int a, int b, int c, int d, bool e, bool f, bool g) { return 1; }
    public static int DLL_LoadSaveGame(byte* p, int len, byte* d, bool map)
    {
        var loaded = (LoadMapReturnData*)d;
        loaded->errorCode = 1;
        loaded->mapSize = 800;
        return 1;
    }
    public static void DLL_SetMPRandSeed(int seed) {}
    public static MultiplayerSetupData initMultiplayerGame(bool skirmish, byte[] restart)
    {
        if (restart == null || restart.Length != 0) throw new InvalidOperationException("Expected empty restart payload.");
        InitSkirmishCalls.Add(skirmish);
        return new MultiplayerSetupData { start_keep_location_order = new int[8] };
    }
    public static void setMultiplayerStartingData(MultiplayerSetupData setup) {}
    public static void GameAction(Enums.GameActionCommand cmd, int a, int b) {}
    public static void DLL_GameAction(int cmd, int a, int b, int c) {}
    public static void InitAIVLoading() {}
    public static void RegisterMPPlayer(int seat, string name, int team, bool local, int steamId) {}
    public static void RegisterSkirmishUser(int seat, int a, int b, int team) {}
    public static void StartMultiplayerGame(bool b) { StartMultiplayerCalls++; }
    public static void DLL_StartMultiplayerGameSynced() { StartSyncedCalls++; }
    public static void DLL_TroopSelection(int a, bool b, bool c, int d, int* e, bool f, bool g, int h, int* i, int j, int k, bool l, int m, int* n) {}
    public static int DLL_RunTick(short* t, byte* r, bool a, int mx, int my, bool b, bool c, bool d, byte* s,
        bool e, bool f, bool g, bool h, bool i, bool j, bool k, bool l, int m, int n, int o, int p, int q, int u,
        int v, int w, bool x, bool y, int z, int aa, byte* chores, int* sel, bool ab, int px, int py,
        int minX, int maxX, int minY, int maxY)
    { return 0; }
}

public static class Enums
{
    public enum eChimps { CHIMP_TYPE_ARCHER = 22 }
    public enum eMappers { MAPPER_PEOPLE_ARCHERS = 1 }
    public enum GameActionCommand { MPConfig = 1, CloseTroopsPanel = 2 }
}

public static class AIVLoader { public static void UploadDefaultAIV(int a, int seat, bool b, bool c) {} }

public class Building { public int Id, Owner, Type, X, Y; }
public class Soldier
{
    public int Id, Owner, Type, X, Y;
    public uint Serial;
    public int Distance(int x, int y) { return Math.Max(Math.Abs(X - x), Math.Abs(Y - y)); }
}
public class Battlefield
{
    public Building[] Buildings() { return new Building[0]; }
    public Soldier[] Army(bool all = false) { return new Soldier[0]; }
}

namespace Crusader.Game
{
    public static class TeamEnclosure
    {
        public static bool Wall(EngineInterface.LogicDebugInfo tile) { return false; }
        public static bool Gate(int type) { return false; }
        public static bool Tower(int type) { return false; }
    }
    public static class GameBuild { public static IntPtr RequireSupportedModule() { return IntPtr.Zero; } }
    public unsafe class PlayerEconomy { public PlayerEconomy(EngineInterface.PlayStateReturnData* hud) {} }
}

internal sealed unsafe partial class WideMatchProbe
{
    private static bool IsPlacementPhase(string phase) { return false; }
    private static void WritePlacementConstructorFailure(string dir, int width, string phase, string message) {}
    private bool TryRunPlacementPhase(string phase) { return false; }
}

public static class WideLockstepHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        string dir = args[0];
        bool expectLockstep = bool.Parse(args[1]);
        var ctor = typeof(WideMatchProbe).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(int) }, null);
        var start = typeof(WideMatchProbe).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic);
        var register = typeof(WideMatchProbe).GetMethod("Register", BindingFlags.Instance | BindingFlags.NonPublic);

        foreach (bool cooperative in new[] { false, true })
        {
            bool expectedSkirmish = !cooperative && !expectLockstep;
            int expectedStartMp = expectLockstep ? 0 : 1;
            int expectedSynced = (cooperative || expectLockstep) ? 1 : 0;

            var match = (WideMatchProbe)ctor.Invoke(new object[] { dir, 800 });
            match.Cooperative = cooperative;

            EngineInterface.Reset();
            register.Invoke(match, null);
            Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0] == expectedSkirmish,
                "Register(lockstep=" + expectLockstep + ", coop=" + cooperative + ") expected skirmish=" + expectedSkirmish);

            EngineInterface.Reset();
            start.Invoke(match, new object[] { false, false });
            Require(EngineInterface.InitSkirmishCalls.Count == 1 && EngineInterface.InitSkirmishCalls[0] == expectedSkirmish,
                "Start(lockstep=" + expectLockstep + ", coop=" + cooperative + ") expected skirmish=" + expectedSkirmish);
            Require(EngineInterface.StartMultiplayerCalls == expectedStartMp,
                "Start(lockstep=" + expectLockstep + ", coop=" + cooperative + ") unexpected StartMultiplayerGame count=" + EngineInterface.StartMultiplayerCalls);
            Require(EngineInterface.StartSyncedCalls == expectedSynced,
                "Start(lockstep=" + expectLockstep + ", coop=" + cooperative + ") unexpected StartSynced count=" + EngineInterface.StartSyncedCalls);
        }
        return 0;
    }
}
''', encoding="utf-8")
        work = self.root / "wide-work"
        work.mkdir()
        for lockstep in (False, True):
            with self.subTest(lockstep=lockstep):
                exe = self.root / f"WideLockstepHarness-{int(lockstep)}.exe"
                cmd = [
                    str(fw / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
                    "/main:WideLockstepHarness", "/out:" + str(exe),
                    *(["/define:HEADLESS_LOCKSTEP"] if lockstep else []),
                    str(probe.HERE / "NativeMapSession.cs"),
                    str(probe.HERE / "WideMatchProbe.cs"),
                    str(harness),
                ]
                headless.compile_hidden(cmd)
                result = subprocess.run(
                    [str(exe), str(work), str(lockstep)],
                    cwd=self.root, capture_output=True, text=True, timeout=15, creationflags=headless.NO_WINDOW,
                )
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


class GuardTests(unittest.TestCase):
    def test_rejects_non_scratch_drives_before_writing(self):
        for drive in ("C", "F"):
            with self.assertRaises(ValueError):
                headless.on_d(Path(drive + ":/wrong"))

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: extended path guardrails")
    def test_on_d_normalizes_extended_d_paths_and_rejects_unsafe_prefixes(self):
        with tempfile.TemporaryDirectory(prefix="on-d-ext-", dir=headless.scratch()) as tmp:
            existing = Path(tmp).resolve()
            missing = existing / "nested" / "child"
            for raw, expected in (
                (Path("\\\\?\\" + str(existing)), existing),
                (Path("\\\\?\\" + str(missing)), missing),
                (Path("\\\\?\\d:" + str(missing)[2:]), missing),
                (Path("//?/D:/" + str(missing)[3:].replace("\\", "/")), missing),
            ):
                with self.subTest(raw=str(raw)):
                    normalized = headless.on_d(raw)
                    self.assertEqual(normalized, expected)
                    self.assertFalse(str(normalized).startswith("\\\\?\\"))
                    self.assertEqual(normalized.drive.upper(), "D:")
                    self.assertEqual(normalized.root, "\\")

        for bad in (
            r"\\?\C:\wrong",
            r"\\?\F:\wrong",
            r"\\?\UNC\server\share\dir",
            r"\\?\unc\localhost\d$\CrusaderHeadless",
            r"\\?\UNC\D:\wrong",
            r"\\?\UNC\?\D:\wrong",
            r"\\?\Volume{12345678-1234-1234-1234-1234567890ab}\wrong",
            r"\\?\D:",
            r"\\?\D:relative",
            r"\??\D:\wrong",
            r"\\?\C:\a\..\D:\wrong",
            r"\\server\share\dir",
        ):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                headless.on_d(Path(bad))

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: junction escape guardrails")
    def test_on_d_rejects_junction_escape_even_with_extended_prefix(self):
        with tempfile.TemporaryDirectory(prefix="on-d-junc-", dir=headless.scratch()) as tmp:
            junction = Path(tmp) / "escape_to_c"
            subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junction), r"C:\Windows"],
                check=True,
                capture_output=True,
                creationflags=headless.NO_WINDOW,
            )
            try:
                for candidate in (
                    junction,
                    junction / "nonexistent_child",
                    Path("\\\\?\\" + str(junction)),
                    Path("\\\\?\\" + str(junction / "nonexistent_child")),
                ):
                    with self.subTest(candidate=str(candidate)), self.assertRaises(ValueError):
                        headless.on_d(candidate)
            finally:
                if os.path.lexists(junction):
                    os.rmdir(junction)

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: extended namespace path identity")
    def test_on_d_preserves_filesystem_identity_and_rejects_extended_namespace_aliasing(self):
        with tempfile.TemporaryDirectory(prefix="on-d-identity-", dir=headless.scratch()) as tmp:
            base = Path(tmp).resolve()
            plain_dir = base / "slot"
            plain_dir.mkdir()
            space_dir = Path("\\\\?\\" + str(base) + "\\slot ")
            space_child = Path("\\\\?\\" + str(base) + "\\slot \\child")
            dot_dir = Path("\\\\?\\" + str(base) + "\\slot.")
            nul_dir = Path("\\\\?\\" + str(base) + "\\NUL")
            os.mkdir(space_dir)
            os.mkdir(space_child)
            os.mkdir(dot_dir)
            os.mkdir(nul_dir)
            try:
                # Confirm the two-directory fixture creates distinct NTFS objects.
                self.assertFalse(os.path.samefile(plain_dir, space_dir))
                self.assertFalse(os.path.samefile(plain_dir, dot_dir))

                # Ordinary existing and missing \\?\D:\ paths preserve exact destination identity.
                ext_plain = Path("\\\\?\\" + str(plain_dir))
                norm_existing = headless.on_d(ext_plain)
                self.assertEqual(norm_existing, plain_dir)
                self.assertFalse(str(norm_existing).startswith("\\\\?\\"))
                self.assertTrue(os.path.samefile(ext_plain, norm_existing))

                ext_missing = Path("\\\\?\\" + str(plain_dir / "missing" / "child"))
                norm_missing = headless.on_d(ext_missing)
                self.assertEqual(norm_missing, plain_dir / "missing" / "child")
                norm_missing.mkdir(parents=True)
                self.assertTrue(os.path.samefile(ext_missing, norm_missing))

                # Spellings whose Windows destination changes without \\?\ must be rejected.
                for bad in (
                    space_dir,
                    space_child,
                    Path("\\\\?\\" + str(base) + "\\slot \\missing"),
                    dot_dir,
                    Path("\\\\?\\" + str(base) + "\\slot.\\missing"),
                    nul_dir,
                    Path("\\\\?\\" + str(base) + "\\NUL\\missing"),
                    Path(str(base) + "\\missing "),
                    Path(str(base) + "\\missing."),
                    Path(str(base) + "\\NUL"),
                    Path("\\\\?\\" + str(plain_dir) + "\\..\\slot"),
                ):
                    with self.subTest(bad=str(bad)), self.assertRaises(ValueError):
                        headless.on_d(bad)

                # If opening the prefix-free spelling fails (e.g. MAX_PATH restriction), do not strip \\?\.
                real_stat = os.stat
                def reject_plain_stat(target, *args, **kwargs):
                    if str(target) == str(plain_dir):
                        raise FileNotFoundError(2, "simulated plain open failure", str(target))
                    return real_stat(target, *args, **kwargs)
                with patch.object(os, "stat", side_effect=reject_plain_stat), self.assertRaises(ValueError):
                    headless.on_d(ext_plain)
            finally:
                for ext_path in (space_child, space_dir, dot_dir, nul_dir):
                    if os.path.exists(ext_path):
                        os.rmdir(ext_path)

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: concurrent realpath race test")
    def test_on_d_concurrent_resolve_and_mkdir_across_four_threads_zero_of_thirty(self):
        trials = 30
        slots = 4
        failures = []
        with tempfile.TemporaryDirectory(prefix="on-d-race-", dir=headless.scratch()) as tmp:
            base = Path(tmp)
            for trial in range(trials):
                run_root = base / f"run-{trial:02d}"
                run_root.mkdir(parents=True, exist_ok=False)
                barrier = threading.Barrier(slots)

                def worker(idx: int):
                    sid = f"slot_{idx}"
                    barrier.wait(timeout=5)
                    log_path = headless.on_d(run_root / "scenarios" / sid / "runner.log")
                    scenario_dir = headless.on_d(run_root / "scenarios" / sid)
                    scenario_dir.mkdir(parents=True, exist_ok=True)
                    return log_path, scenario_dir

                with ThreadPoolExecutor(max_workers=slots) as pool:
                    futures = [pool.submit(worker, idx) for idx in range(slots)]
                    for fut in futures:
                        try:
                            log_path, scenario_dir = fut.result()
                            self.assertFalse(str(log_path).startswith("\\\\?\\"))
                            self.assertFalse(str(scenario_dir).startswith("\\\\?\\"))
                        except Exception as exc:
                            failures.append((trial, f"{type(exc).__name__}: {exc}"))
        self.assertEqual(failures, [], f"Expected 0/{trials} concurrent on_d() race failures, got: {failures[:5]}")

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


class PosixWineHeadlessTests(unittest.TestCase):
    def setUp(self):
        base = headless.scratch() if os.name == "nt" and Path("D:/").is_dir() else None
        temp = tempfile.TemporaryDirectory(prefix="posix-headless-", dir=base)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.headless_root = self.root / "headless"
        self.headless_root.mkdir()
        self.prefix = self.root / "wineprefix"
        (self.prefix / "dosdevices").mkdir(parents=True)

    def _realpath_for_prefix(self, target="/", prefixes=None):
        prefix_list = [self.prefix] if prefixes is None else list(prefixes)
        expected = {posixpath.join(str(p), "dosdevices", "z:") for p in prefix_list}
        real_realpath = os.path.realpath

        def fake_realpath(path, **kwargs):
            text = os.fspath(path)
            if text in expected:
                return target
            return real_realpath(path, **kwargs)

        return fake_realpath

    def _fake_popen(self, *, pid=43210, returncode=0, stdout="", stderr="",
                    communicate_side_effect=None, wait_side_effect=None):
        proc = MagicMock()
        proc.pid = pid
        proc.stdin = None
        proc.stdout = None
        proc.stderr = None
        if communicate_side_effect is not None:
            proc.communicate.side_effect = communicate_side_effect
            proc.poll.return_value = None
            proc.returncode = None
        else:
            proc.communicate.return_value = (stdout, stderr)
            proc.poll.return_value = returncode
            proc.returncode = returncode
        if wait_side_effect is not None:
            proc.wait.side_effect = wait_side_effect
        else:
            proc.wait.return_value = returncode
        return proc

    def test_posix_root_defaults_override_and_realpath_containment(self):
        default_root = "/home/ubuntu/.local/share/crushader-verification/headless"
        custom_root = "/srv/crushader/headless"

        def fake_realpath(path, **kwargs):
            text = os.fspath(path)
            if text == default_root + "/escape-link" or text.startswith(default_root + "/escape-link/"):
                suffix = text[len(default_root + "/escape-link"):]
                return "/etc" + suffix
            return posixpath.normpath(text)

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"HOME": "/home/ubuntu"}, clear=True), \
                patch.object(headless.os.path, "realpath", side_effect=fake_realpath):
            self.assertEqual(str(headless.headless_root()), default_root)
            contained = headless.on_d(default_root + "/slot-1/sub")
            self.assertEqual(str(contained), default_root + "/slot-1/sub")
            self.assertEqual(
                str(headless.on_d("~/.local/share/crushader-verification/headless/slot-2")),
                default_root + "/slot-2",
            )
            self.assertEqual(str(headless.on_d(default_root + "/a/../b")), default_root + "/b")
            for escaped in (
                "/tmp/outside",
                "/etc/passwd",
                default_root + "/../outside",
                default_root + "2/prefix-collision",
                default_root + "/escape-link",
                default_root + "/escape-link/passwd",
                "",
                default_root + "/bad\x00name",
            ):
                with self.subTest(escaped=escaped), self.assertRaises(ValueError):
                    headless.on_d(escaped)

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"HOME": "/home/ubuntu", "CRUSADER_HEADLESS_ROOT": custom_root}, clear=True), \
                patch.object(headless.os.path, "realpath", side_effect=lambda p, **kw: posixpath.normpath(os.fspath(p))):
            self.assertEqual(str(headless.headless_root()), custom_root)
            self.assertEqual(str(headless.on_d(custom_root + "/match-1")), custom_root + "/match-1")
            with self.assertRaises(ValueError):
                headless.on_d(default_root + "/match-1")

        # Reject filesystem root '/' as CRUSADER_HEADLESS_ROOT.
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"CRUSADER_HEADLESS_ROOT": "/"}, clear=True), \
                patch.object(headless.os.path, "realpath", side_effect=lambda p, **kw: posixpath.normpath(os.fspath(p))):
            with self.assertRaises(ValueError):
                headless.on_d("/etc/passwd")

        # Real filesystem scratch() + containment inside CRUSADER_HEADLESS_ROOT.
        real_root = self.root / "posix-scratch"
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"CRUSADER_HEADLESS_ROOT": str(real_root)}, clear=True):
            created = headless.scratch()
            self.assertEqual(created, real_root)
            self.assertTrue(created.is_dir())
            self.assertEqual(headless.on_d(real_root / "slot-a"), real_root / "slot-a")
            with self.assertRaises(ValueError):
                headless.on_d(self.root / "outside-slot")

    def test_proc_meminfo_ram_calculation_fallback_and_slot_capping(self):
        from Tools import benchmark_suite as bs

        meminfo = self.root / "meminfo"
        # Realistic MSI GE72 (11 GiB RAM, 8 GiB MemAvailable, MemFree listed earlier).
        meminfo.write_text(
            "MemTotal:       11468800 kB\n"
            "MemFree:         2097152 kB\n"
            "MemAvailable:    8388608 kB\n"
            "Buffers:          131072 kB\n",
            encoding="ascii",
        )
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", meminfo):
            self.assertEqual(headless.available_bytes(), 8 * 1024**3)
            self.assertAlmostEqual(headless.free_ram_gib(), 8.0, places=6)
            self.assertEqual(headless.max_concurrent_slots(), 3)
            plan = bs.compute_slot_plan(None, headless.available_bytes(), 6)
            self.assertEqual(plan.ram_cap, 3)
            self.assertEqual(plan.effective, 3)

        # Fallback to MemFree when MemAvailable is absent.
        meminfo.write_text(
            "MemTotal:       11468800 kB\n"
            "MemFree:         5242880 kB\n",
            encoding="ascii",
        )
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", meminfo):
            self.assertEqual(headless.available_bytes(), 5 * 1024**3)
            self.assertAlmostEqual(headless.free_ram_gib(), 5.0, places=6)
            self.assertEqual(headless.max_concurrent_slots(), 2)

        # MemAvailable: 0 kB must NOT fall back to MemFree.
        meminfo.write_text(
            "MemTotal:       11468800 kB\n"
            "MemFree:         6291456 kB\n"
            "MemAvailable:          0 kB\n",
            encoding="ascii",
        )
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", meminfo):
            self.assertEqual(headless.available_bytes(), 0)
            self.assertEqual(headless.max_concurrent_slots(), 0)

        # High RAM caps at max_slots=4.
        meminfo.write_text("MemAvailable:   16777216 kB\n", encoding="ascii")
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", meminfo):
            self.assertEqual(headless.max_concurrent_slots(), 4)

        # Below 2.5 GiB floor prevents Slot.run() from spawning Wine.
        meminfo.write_text("MemAvailable:    2097152 kB\n", encoding="ascii")
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", meminfo), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "WINEPREFIX": str(self.prefix),
                }, clear=True), \
                patch.object(headless.subprocess, "Popen") as popen:
            slot = headless.Slot(self.headless_root / "low-ram")
            with self.assertRaisesRegex(RuntimeError, "2.5 GiB"):
                slot.run(["/opt/prebuilt/Captain.exe"], timeout=5)
            popen.assert_not_called()

        # Missing both MemAvailable and MemFree raises RuntimeError.
        meminfo.write_text("MemTotal:       11468800 kB\n", encoding="ascii")
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", meminfo):
            with self.assertRaisesRegex(RuntimeError, "/proc/meminfo"):
                headless.available_bytes()

    def test_resolve_wineloader_and_wineserver_ubuntu_2604_and_2404(self):
        loader_cases = [
            ("env_override", {"WINELOADER": "/opt/custom/wine64"}, True,
             {"wine64": "/usr/bin/wine64", "wine": "/usr/bin/wine"}, "/opt/custom/wine64"),
            ("ubuntu_2404_usr_lib_wine64", {}, True,
             {"wine64": "/usr/bin/wine64", "wine": "/usr/bin/wine"}, "/usr/lib/wine/wine64"),
            ("ubuntu_2604_ge72_which_wine64", {}, False,
             {"wine64": "/usr/bin/wine64", "wine": "/usr/bin/wine"}, "/usr/bin/wine64"),
            ("fallback_which_wine", {}, False,
             {"wine64": None, "wine": "/usr/bin/wine"}, "/usr/bin/wine"),
            ("fallback_bare_wine", {"WINELOADER": "   "}, False,
             {"wine64": None, "wine": None}, "wine"),
        ]
        for label, env, has_default, which_map, expected in loader_cases:
            with self.subTest(loader=label), \
                    patch.object(headless.os.path, "isfile", side_effect=lambda p: has_default and p == "/usr/lib/wine/wine64"), \
                    patch.object(headless.os, "access", side_effect=lambda p, m: has_default and p == "/usr/lib/wine/wine64"), \
                    patch.object(headless.shutil, "which", side_effect=lambda name: which_map.get(name)):
                self.assertEqual(headless.resolve_wineloader(env), expected)

        server_cases = [
            ("env_override", {"WINESERVER": "/custom/wineserver"},
             {"wineserver64": "/usr/bin/wineserver64", "wineserver": "/usr/bin/wineserver"},
             {"/usr/lib/x86_64-linux-gnu/wine/wineserver", "/usr/lib/wine/wineserver64"},
             "/usr/bin/wine64", "/custom/wineserver"),
            ("which_wineserver64", {},
             {"wineserver64": "/usr/bin/wineserver64", "wineserver": "/usr/bin/wineserver"},
             {"/usr/lib/x86_64-linux-gnu/wine/wineserver"},
             "/usr/bin/wine64", "/usr/bin/wineserver64"),
            ("which_wineserver", {},
             {"wineserver64": None, "wineserver": "/usr/bin/wineserver"},
             {"/usr/lib/x86_64-linux-gnu/wine/wineserver"},
             "/usr/bin/wine64", "/usr/bin/wineserver"),
            ("ubuntu_2604_ge72_wine10", {},
             {"wineserver64": None, "wineserver": None},
             {"/usr/lib/x86_64-linux-gnu/wine/wineserver", "/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
             "/usr/bin/wine64", "/usr/lib/x86_64-linux-gnu/wine/wineserver"),
            ("ubuntu_2404_wineserver64", {},
             {"wineserver64": None, "wineserver": None},
             {"/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
             "/usr/lib/wine/wine64", "/usr/lib/wine/wineserver64"),
            ("ubuntu_2404_wineserver", {},
             {"wineserver64": None, "wineserver": None},
             {"/usr/lib/wine/wineserver"},
             "/usr/lib/wine/wine64", "/usr/lib/wine/wineserver"),
            ("loader_sibling", {},
             {"wineserver64": None, "wineserver": None},
             {"/opt/wine/bin/wineserver"},
             "/opt/wine/bin/wine64", "/opt/wine/bin/wineserver"),
            ("none_available", {},
             {"wineserver64": None, "wineserver": None},
             set(),
             "/usr/bin/wine64", None),
        ]
        for label, env, which_map, exec_paths, loader, expected in server_cases:
            with self.subTest(server=label), \
                    patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                    patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                    patch.object(headless.shutil, "which", side_effect=lambda name: which_map.get(name)):
                self.assertEqual(headless.resolve_wineserver(env, loader), expected)

    def test_verify_wine_prefix_and_to_wine_path(self):
        posix_prefix = "/home/ubuntu/.local/share/crushader-verification/prefix"
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless.os.path, "realpath", side_effect=self._realpath_for_prefix("/", [posix_prefix])):
            self.assertEqual(headless.verify_wine_prefix(posix_prefix), posix_prefix)

        for bad in (None, "", "   ", "/bad\x00prefix"):
            with self.subTest(bad_prefix=bad), self.assertRaisesRegex(ValueError, "WINEPREFIX"):
                headless.verify_wine_prefix(bad)

        for label, effect in (
            ("missing_z", self._realpath_for_prefix(posix_prefix + "/dosdevices/z:", [posix_prefix])),
            ("wrong_target", self._realpath_for_prefix("/home/ubuntu", [posix_prefix])),
            ("oserror", OSError("permission denied")),
        ):
            with self.subTest(z_drive=label), \
                    patch.object(headless.os.path, "realpath", side_effect=effect):
                with self.assertRaisesRegex(ValueError, "dosdevices/z:"):
                    headless.verify_wine_prefix(posix_prefix)

        self.assertEqual(
            headless.to_wine_path("/home/ubuntu/.local/share/crushader-verification/Data"),
            r"Z:\home\ubuntu\.local\share\crushader-verification\Data",
        )
        self.assertEqual(
            headless.to_wine_path(PurePosixPath("/srv/crusader/Maps/Crater Lake.map")),
            r"Z:\srv\crusader\Maps\Crater Lake.map",
        )
        self.assertEqual(headless.to_wine_path("/"), "Z:\\")
        self.assertEqual(headless.to_wine_path("/home/ubuntu/a/../b"), r"Z:\home\ubuntu\b")
        self.assertEqual(headless.to_wine_path(r"Z:\already\mapped"), r"Z:\already\mapped")
        with patch.dict(os.environ, {"HOME": "/home/ubuntu"}, clear=True):
            self.assertEqual(headless.to_wine_path("~/Data"), r"Z:\home\ubuntu\Data")
        for bad_path in (None, "", "   ", "/bad\x00file", PurePosixPath("relative/path")):
            with self.subTest(bad_path=bad_path), self.assertRaises(ValueError):
                headless.to_wine_path(bad_path)

    def test_build_key_normalizes_posix_paths_compiler_lookup_and_prebuilt_exe(self):
        compiler = self.root / "mcs"
        source = self.root / "Match.cs"
        ref = self.root / "Assembly-CSharp.dll"
        prebuilt = self.root / "Captain.exe"
        for p, payload in ((compiler, b"mcs-v1"), (source, b"class A {}"), (ref, b"dll-v1"), (prebuilt, b"MZ-v1")):
            p.write_bytes(payload)

        with patch.object(headless.shutil, "which", side_effect=lambda name: str(compiler) if name == "mcs" else None):
            k1 = headless._build_key(["mcs", "-nologo", "/optimize+", "-out:/slot1/probe.exe",
                                      "-r:" + str(ref), str(source)])
            k2 = headless._build_key(["mcs", "-nologo", "/optimize+", "/out:D:\\slot2\\probe.exe",
                                      "/r:" + str(ref), str(source)])
            self.assertEqual(k1, k2)

            compiler.write_bytes(b"mcs-v2")
            k3 = headless._build_key(["mcs", "-nologo", "/optimize+", "-out:/slot1/probe.exe",
                                      "-r:" + str(ref), str(source)])
            self.assertNotEqual(k1, k3)

        # POSIX /path missing file must raise FileNotFoundError rather than colliding with /switch.
        with self.assertRaises(FileNotFoundError):
            headless._build_key([str(compiler), "/nologo", "/nonexistent/dir/Missing.cs"])

        # Prebuilt .exe key invalidates when binary bytes change.
        p1 = headless._build_key([str(prebuilt)])
        prebuilt.write_bytes(b"MZ-v2")
        p2 = headless._build_key([str(prebuilt)])
        self.assertNotEqual(p1, p2)

        # compile_hidden passes creationflags=0 on POSIX.
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless.subprocess, "run") as run_mock:
            headless.compile_hidden(["mcs", "-out:foo.exe", "foo.cs"])
        self.assertEqual(run_mock.call_args.kwargs["creationflags"], 0)

    def test_posix_slot_run_hardens_wine10_env_translates_paths_and_uses_session(self):
        proc = self._fake_popen(pid=11111, returncode=0, stdout="ok\n", stderr="")
        dirty_env = {
            "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
            "WINEPREFIX": str(self.prefix),
            "DISPLAY": ":99",
            "WAYLAND_DISPLAY": "wayland-0",
            "WINEDEBUG": "warn+all",
            "WINEDLLOVERRIDES": "zlib1=n",
            "LC_ALL": "en_US.ISO-8859-1",
            "FRONTIER_REPLAY_DIR": "shared",
            "CAPTAIN_ADVISER_DIR": "/tmp/inherited-adviser",
            "PATH": "/usr/bin",
        }
        data_arg = PurePosixPath("/home/ubuntu/.local/share/crushader-verification/Data")
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, dirty_env, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(headless.os.path, "isfile", return_value=False), \
                patch.object(headless.os, "access", return_value=False), \
                patch.object(headless.shutil, "which", side_effect=lambda name: "/usr/bin/wine64" if name == "wine64" else None), \
                patch.object(headless.subprocess, "Popen", return_value=proc) as popen, \
                patch.object(headless.subprocess, "run") as ws_run:
            slot = headless.Slot(self.headless_root / "ge72-slot", replays=True)
            exe = slot.work / "Captain.exe"
            result = slot.run(
                [str(exe), data_arg, str(slot.work), "16000", "1234",
                 "/home/ubuntu/.local/share/crushader-verification/headless/out.json",
                 "--report=/home/ubuntu/rep.json", "", "Border Patrol"],
                timeout=30,
            )

        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout, "ok\n")
        ws_run.assert_not_called()  # External configured prefix + clean exit
        popen.assert_called_once()
        cmd = popen.call_args.args[0]
        kwargs = popen.call_args.kwargs
        self.assertTrue(kwargs["start_new_session"])
        self.assertEqual(kwargs["creationflags"], 0)
        self.assertEqual(kwargs["stdin"], subprocess.DEVNULL)
        self.assertEqual(cmd[0], "/usr/bin/wine64")
        self.assertEqual(cmd[1], str(exe))
        self.assertEqual(cmd[2], r"Z:\home\ubuntu\.local\share\crushader-verification\Data")
        self.assertTrue(cmd[3].startswith("Z:\\") and "/" not in cmd[3])
        self.assertEqual(cmd[4], "16000")
        self.assertEqual(cmd[5], "1234")
        self.assertEqual(cmd[6], r"Z:\home\ubuntu\.local\share\crushader-verification\headless\out.json")
        self.assertEqual(cmd[7], r"--report=Z:\home\ubuntu\rep.json")
        self.assertEqual(cmd[8], "")
        self.assertEqual(cmd[9], "Border Patrol")

        env = kwargs["env"]
        self.assertEqual(env["WINEPREFIX"], str(self.prefix))
        self.assertEqual(env["WINELOADER"], "/usr/bin/wine64")
        self.assertEqual(env["DISPLAY"], "")
        self.assertEqual(env["WAYLAND_DISPLAY"], "")
        self.assertEqual(env["WINEDEBUG"], "-all")
        self.assertEqual(env["WINEDLLOVERRIDES"], "zlib1=n,b;mshtml=;winemenubuilder.exe=d")
        self.assertEqual(env["LC_ALL"], "C.UTF-8")
        self.assertEqual(env["TEMP"], env["TMP"])
        self.assertTrue(env["TEMP"].startswith("Z:\\") and "/" not in env["TEMP"])
        self.assertEqual(env["TMPDIR"], str(slot.work / "temp"))
        self.assertTrue(env["CAPTAIN_ADVISER_DIR"].startswith("Z:\\") and "/" not in env["CAPTAIN_ADVISER_DIR"])
        self.assertTrue(env["FRONTIER_REPLAY_DIR"].startswith("Z:\\") and "/" not in env["FRONTIER_REPLAY_DIR"])

        # Native non-.exe command on POSIX runs directly without Wine.
        native_proc = self._fake_popen(pid=22222, returncode=0, stdout="py\n", stderr="")
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"CRUSADER_HEADLESS_ROOT": str(self.headless_root)}, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.subprocess, "Popen", return_value=native_proc) as native_popen:
            native_slot = headless.Slot(self.headless_root / "native-py")
            native_res = native_slot.run(["/usr/bin/python3", "-c", "print('py')"], timeout=5)
        self.assertEqual(native_res.returncode, 0)
        self.assertEqual(native_popen.call_args.args[0], ["/usr/bin/python3", "-c", "print('py')"])
        self.assertTrue(native_popen.call_args.kwargs["start_new_session"])
        self.assertEqual(native_popen.call_args.kwargs["creationflags"], 0)

    def test_posix_slot_run_timeout_interrupt_and_error_killpg_and_scoped_wineserver(self):
        sigterm = getattr(headless.signal, "SIGTERM", 15)
        sigkill = getattr(headless.signal, "SIGKILL", 9)
        exec_paths = {"/usr/lib/x86_64-linux-gnu/wine/wineserver"}

        # 1. Timeout -> SIGTERM -> SIGKILL -> proc.kill() + scoped wineserver -k
        def stubborn_comm(timeout=None):
            raise subprocess.TimeoutExpired(["/usr/bin/wine64"], timeout)

        def stubborn_wait(timeout=None):
            raise subprocess.TimeoutExpired(["/usr/bin/wine64"], timeout)

        timeout_proc = self._fake_popen(
            pid=43210, communicate_side_effect=stubborn_comm, wait_side_effect=stubborn_wait,
        )
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "WINEPREFIX": str(self.prefix),
                    "PATH": "/usr/bin",
                }, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.os, "killpg", create=True) as killpg, \
                patch.object(headless.signal, "SIGKILL", sigkill, create=True), \
                patch.object(headless.subprocess, "Popen", return_value=timeout_proc), \
                patch.object(headless.subprocess, "run") as ws_run:
            slot = headless.Slot(self.headless_root / "timeout-slot")
            with self.assertRaises(subprocess.TimeoutExpired):
                slot.run(["/opt/Captain.exe"], timeout=1)

        sent = [c.args for c in killpg.call_args_list]
        self.assertIn((43210, sigterm), sent)
        self.assertIn((43210, sigkill), sent)
        self.assertLess(sent.index((43210, sigterm)), sent.index((43210, sigkill)))
        timeout_proc.kill.assert_called_once()
        ws_run.assert_called_once()
        self.assertEqual(ws_run.call_args.args[0], ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-k"])
        self.assertEqual(ws_run.call_args.kwargs["env"]["WINEPREFIX"], str(self.prefix))
        self.assertEqual(ws_run.call_args.kwargs["env"]["DISPLAY"], "")
        self.assertEqual(ws_run.call_args.kwargs["env"]["WAYLAND_DISPLAY"], "")
        self.assertEqual(ws_run.call_args.kwargs["creationflags"], 0)
        self.assertFalse(ws_run.call_args.kwargs["check"])

        # 2. KeyboardInterrupt -> killpg + scoped wineserver -k and re-raise
        interrupt_proc = self._fake_popen(
            pid=54321, communicate_side_effect=KeyboardInterrupt,
        )
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "WINEPREFIX": str(self.prefix),
                    "WINESERVER": "/opt/wine/bin/wineserver64",
                }, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(headless.os.path, "isfile", return_value=False), \
                patch.object(headless.os, "access", return_value=False), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.os, "killpg", create=True) as killpg_int, \
                patch.object(headless.signal, "SIGKILL", sigkill, create=True), \
                patch.object(headless.subprocess, "Popen", return_value=interrupt_proc), \
                patch.object(headless.subprocess, "run") as ws_int:
            slot = headless.Slot(self.headless_root / "interrupt-slot")
            with self.assertRaises(KeyboardInterrupt):
                slot.run(["/opt/Captain.exe"], timeout=5)
        self.assertIn((54321, sigterm), [c.args for c in killpg_int.call_args_list])
        ws_int.assert_called_once()
        self.assertEqual(ws_int.call_args.args[0], ["/opt/wine/bin/wineserver64", "-k"])

        # 3. Non-zero exit -> group exits cleanly on SIGTERM (no SIGKILL) + scoped wineserver -k
        err_proc = self._fake_popen(pid=65432, returncode=1, stdout="", stderr="crash\n")

        def exits_on_term(pid, sig):
            if sig == 0:
                raise ProcessLookupError

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "WINEPREFIX": str(self.prefix),
                }, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.os, "killpg", side_effect=exits_on_term, create=True) as killpg_err, \
                patch.object(headless.signal, "SIGKILL", sigkill, create=True), \
                patch.object(headless.subprocess, "Popen", return_value=err_proc), \
                patch.object(headless.subprocess, "run") as ws_err:
            slot = headless.Slot(self.headless_root / "err-slot")
            res = slot.run(["/opt/Captain.exe"], timeout=5)
        self.assertEqual(res.returncode, 1)
        sent_err = [c.args for c in killpg_err.call_args_list]
        self.assertIn((65432, sigterm), sent_err)
        self.assertNotIn((65432, sigkill), sent_err)
        ws_err.assert_called_once()
        self.assertEqual(ws_err.call_args.args[0], ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-k"])

    def test_per_slot_private_wineprefix_isolation_and_clean_wineserver_wait(self):
        template = self.root / "prefix-template"
        (template / "dosdevices").mkdir(parents=True)
        (template / "drive_c").mkdir(parents=True)
        (template / "system.reg").write_text("WINE REGISTRY Version 2\n", encoding="utf-8")

        exec_paths = {"/usr/lib/x86_64-linux-gnu/wine/wineserver"}
        real_realpath = os.path.realpath

        def fake_realpath(path, **kwargs):
            text = os.fspath(path)
            if text.replace("\\", "/").endswith("/dosdevices/z:"):
                return "/"
            return real_realpath(path, **kwargs)

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "CRUSADER_WINEPREFIX_TEMPLATE": str(template),
                }, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.os.path, "realpath", side_effect=fake_realpath), \
                patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.subprocess, "Popen", side_effect=[
                    self._fake_popen(pid=1001, returncode=0),
                    self._fake_popen(pid=1002, returncode=0),
                    self._fake_popen(pid=1003, returncode=0),
                ]) as popen, \
                patch.object(headless.subprocess, "run") as ws_run:
            slot1 = headless.Slot(self.headless_root / "slot-1")
            slot2 = headless.Slot(self.headless_root / "slot-2")
            slot1.run(["/opt/Captain.exe"], timeout=10)
            slot2.run(["/opt/Captain.exe"], timeout=10)
            # Second run in slot1 reuses its already-cloned private prefix.
            slot1.run(["/opt/Captain.exe"], timeout=10)

        p1 = slot1.work / "wineprefix"
        p2 = slot2.work / "wineprefix"
        self.assertNotEqual(p1, p2)
        self.assertTrue((p1 / "system.reg").is_file())
        self.assertTrue((p2 / "system.reg").is_file())
        self.assertTrue(slot1.private_wineprefix)
        self.assertTrue(slot2.private_wineprefix)
        self.assertEqual(popen.call_args_list[0].kwargs["env"]["WINEPREFIX"], str(p1))
        self.assertEqual(popen.call_args_list[1].kwargs["env"]["WINEPREFIX"], str(p2))
        self.assertEqual(popen.call_args_list[2].kwargs["env"]["WINEPREFIX"], str(p1))
        # Clean exit on slot-private prefixes runs scoped wineserver -w (never killing sibling slot).
        self.assertEqual(ws_run.call_count, 3)
        self.assertEqual(ws_run.call_args_list[0].args[0], ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-w"])
        self.assertEqual(ws_run.call_args_list[0].kwargs["env"]["WINEPREFIX"], str(p1))
        self.assertEqual(ws_run.call_args_list[1].kwargs["env"]["WINEPREFIX"], str(p2))

        # If wineserver -w times out on a private prefix, fall back to wineserver -k.
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"CRUSADER_HEADLESS_ROOT": str(self.headless_root)}, clear=True), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.os.path, "realpath", side_effect=fake_realpath), \
                patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.subprocess, "Popen", return_value=self._fake_popen(pid=1004, returncode=0)), \
                patch.object(headless.subprocess, "run", side_effect=[
                    subprocess.TimeoutExpired(["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-w"], 10),
                    MagicMock(),
                ]) as ws_fallback:
            slot1.run(["/opt/Captain.exe"], timeout=10)
        self.assertEqual(
            [c.args[0] for c in ws_fallback.call_args_list],
            [
                ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-w"],
                ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-k"],
            ],
        )

    def test_prepare_wine_prefix_fresh_init_and_containment_guard(self):
        dest = self.headless_root / "fresh-slot" / "wineprefix"
        exec_paths = {"/usr/lib/x86_64-linux-gnu/wine/wineserver"}
        real_realpath = os.path.realpath

        def fake_realpath(path, **kwargs):
            text = os.fspath(path)
            if text.replace("\\", "/").endswith("/dosdevices/z:"):
                return "/"
            return real_realpath(path, **kwargs)

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"CRUSADER_HEADLESS_ROOT": str(self.headless_root)}, clear=True), \
                patch.object(headless.os.path, "realpath", side_effect=fake_realpath), \
                patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.subprocess, "Popen", return_value=self._fake_popen(pid=2001, returncode=0)) as popen, \
                patch.object(headless.subprocess, "run") as ws_run:
            created = headless.prepare_wine_prefix(dest)
            with self.assertRaises(ValueError):
                headless.prepare_wine_prefix(self.root / "outside-prefix")

        self.assertEqual(created, dest)
        self.assertEqual(popen.call_args.args[0], ["/usr/bin/wine64", "wineboot", "--init"])
        env = popen.call_args.kwargs["env"]
        self.assertEqual(env["WINEPREFIX"], str(dest))
        self.assertEqual(env["WINEDLLOVERRIDES"], "zlib1=n,b;mshtml=;winemenubuilder.exe=d")
        self.assertEqual(env["DISPLAY"], "")
        self.assertEqual(env["WAYLAND_DISPLAY"], "")
        self.assertTrue(popen.call_args.kwargs["start_new_session"])
        self.assertEqual(popen.call_args.kwargs["creationflags"], 0)
        ws_run.assert_called_once()
        self.assertEqual(ws_run.call_args.args[0], ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-w"])

    def test_posix_slot_run_rejects_missing_wineprefix_or_invalid_z_drive(self):
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "available_bytes", return_value=8 * 1024**3), \
                patch.object(headless.subprocess, "Popen") as popen:
            for label, bad_env in (
                ("unset", {"CRUSADER_HEADLESS_ROOT": str(self.headless_root)}),
                ("blank", {"CRUSADER_HEADLESS_ROOT": str(self.headless_root), "WINEPREFIX": "   "}),
            ):
                with self.subTest(prefix=label), patch.dict(os.environ, bad_env, clear=True):
                    slot = headless.Slot(self.headless_root / ("no-prefix-" + label))
                    with self.assertRaisesRegex(ValueError, "WINEPREFIX"):
                        slot.run(["/opt/Captain.exe"], timeout=5)

            def oserror_on_z(path, **kwargs):
                if os.fspath(path) == posixpath.join(str(self.prefix), "dosdevices", "z:"):
                    raise OSError("permission denied")
                return os.path.normpath(os.fspath(path))

            for label, realpath_effect in (
                ("missing_z", self._realpath_for_prefix(posixpath.join(str(self.prefix), "dosdevices", "z:"))),
                ("wrong_target", self._realpath_for_prefix("/home/ubuntu")),
                ("oserror", oserror_on_z),
            ):
                with self.subTest(z_drive=label), \
                        patch.dict(os.environ, {
                            "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                            "WINEPREFIX": str(self.prefix),
                        }, clear=True), \
                        patch.object(headless.os.path, "realpath", side_effect=realpath_effect):
                    slot = headless.Slot(self.headless_root / ("bad-z-" + label))
                    with self.assertRaisesRegex(ValueError, "dosdevices/z:"):
                        slot.run(["/opt/Captain.exe"], timeout=5)
            popen.assert_not_called()

    def test_play_prebuilt_exe_sha256_verification_pass_and_tamper_reject(self):
        prebuilt = self.root / "Captain.exe"
        prebuilt.write_bytes(b"MZ-prebuilt-captain-v1")
        good_sha = hashlib.sha256(b"MZ-prebuilt-captain-v1").hexdigest()
        wrong_sha = hashlib.sha256(b"MZ-tampered").hexdigest()

        # Direct helper verification: pass (lowercase, uppercase+whitespace, and optional None).
        self.assertEqual(play.verify_prebuilt_exe(prebuilt, good_sha), prebuilt.resolve())
        self.assertEqual(play.verify_prebuilt_exe(prebuilt, "  " + good_sha.upper() + "\n"), prebuilt.resolve())
        self.assertEqual(play.verify_prebuilt_exe(prebuilt), prebuilt.resolve())

        # Tampered hash, malformed hash, and missing file fail closed.
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            play.verify_prebuilt_exe(prebuilt, wrong_sha)
        for bad_hash in ("", "   ", "deadbeef", "g" * 64, good_sha + "0"):
            with self.subTest(bad_hash=bad_hash), self.assertRaisesRegex(ValueError, "Invalid SHA-256"):
                play.verify_prebuilt_exe(prebuilt, bad_hash)
        with self.assertRaises(FileNotFoundError):
            play.verify_prebuilt_exe(self.root / "missing-Captain.exe", good_sha)

        # CLI --exe-sha256 without --prebuilt-exe fails closed with argparse error (exit 2).
        with patch.object(sys, "argv", ["play", "--headless", "--exe-sha256", good_sha]), \
                contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as sys_err:
            play.main()
        self.assertEqual(sys_err.exception.code, 2)

        # Set up fake direct Linux Data directory (no nested <GAME_NAME>_Data).
        linux_data = self.root / "Data"
        native = linux_data / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True)
        native.write_bytes(b"native-de-282")
        (linux_data / "Managed").mkdir()
        native_sha = hashlib.sha256(b"native-de-282").hexdigest()

        # Tampered SHA-256 via CLI fails closed BEFORE touching Slot.run or temporary_slot.
        with patch.object(play, "NATIVE_SHA256", native_sha), \
                patch.object(headless, "temporary_slot") as temp_slot, \
                patch.object(sys, "argv", [
                    "play", "--headless", "--game", str(linux_data),
                    "--prebuilt-exe", str(prebuilt), "--exe-sha256", wrong_sha,
                ]):
            with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
                play.main()
            temp_slot.assert_not_called()

        # Valid --prebuilt-exe + --exe-sha256 on POSIX skips csc.exe/compile_captain completely.
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "WINEPREFIX": str(self.prefix),
                }, clear=True), \
                patch.object(play, "NATIVE_SHA256", native_sha), \
                patch.object(play, "compile_captain", side_effect=AssertionError("must not compile")) as comp, \
                patch.object(headless.Slot, "run", return_value=subprocess.CompletedProcess([], 0, "", "")) as slot_run, \
                patch.object(sys, "argv", [
                    "play", "--headless", "--build-only", "--game", str(linux_data),
                    "--prebuilt-exe", str(prebuilt), "--exe-sha256", good_sha,
                ]):
            self.assertEqual(play.main(), 0)
            comp.assert_not_called()
            slot_run.assert_not_called()

    def test_play_posix_wine_path_args_translation_and_windows_parity(self):
        sample = dict(
            data="/home/ubuntu/.local/share/crushader-verification/Data",
            work="/home/ubuntu/.local/share/crushader-verification/headless/slot-1",
            log="/home/ubuntu/.local/share/crushader-verification/headless/slot-1/match.json",
            castle="/home/ubuntu/CustomLords/Iron Gate.aivjson",
            lord="/home/ubuntu/CustomLords/The Iron Warden.lordjson",
        )
        with patch.object(play.os, "name", "posix"):
            wine_args = play.translate_wine_path_args(**sample)
            self.assertEqual(wine_args["data"], r"Z:\home\ubuntu\.local\share\crushader-verification\Data")
            self.assertEqual(wine_args["work"], r"Z:\home\ubuntu\.local\share\crushader-verification\headless\slot-1")
            self.assertEqual(wine_args["log"], r"Z:\home\ubuntu\.local\share\crushader-verification\headless\slot-1\match.json")
            self.assertEqual(wine_args["castle"], r"Z:\home\ubuntu\CustomLords\Iron Gate.aivjson")
            self.assertEqual(wine_args["lord"], r"Z:\home\ubuntu\CustomLords\The Iron Warden.lordjson")
            self.assertEqual(play.translate_wine_path_args(data=None, log="")["log"], "")

        win_sample = dict(
            data=r"F:\SteamLibrary\Data",
            work=r"D:\CrusaderHeadless\slot-1",
            log=r"D:\CrusaderHeadless\slot-1\match.json",
            castle=r"D:\CustomLords\Iron Gate.aivjson",
            lord=r"D:\CustomLords\The Iron Warden.lordjson",
        )
        with patch.object(play.os, "name", "nt"):
            nt_args = play.translate_wine_path_args(**win_sample)
            self.assertEqual(nt_args, win_sample)

        # Full play.main() flow under POSIX/Wine: verifies Z:\... command args, LC_ALL=C.UTF-8, and report output.
        linux_data = self.root / "Data"
        native = linux_data / "Plugins/x86_64/CrusaderDE.dll"
        native.parent.mkdir(parents=True)
        native.write_bytes(b"native-de-282")
        (linux_data / "Managed").mkdir()
        native_sha = hashlib.sha256(b"native-de-282").hexdigest()

        prebuilt = self.root / "FrontierMatch.exe"
        prebuilt.write_bytes(b"MZ-frontier-prebuilt")
        prebuilt_sha = hashlib.sha256(b"MZ-frontier-prebuilt").hexdigest()
        report_out = self.headless_root / "posix-report.json"

        captured = {}
        def fake_slot_run(slot, command, *, timeout, cwd=None, stdout=subprocess.PIPE, stderr=subprocess.PIPE):
            captured["command"] = list(command)
            captured["env"] = dict(slot.env)
            captured["work"] = slot.work
            (slot.work / "match.json").write_text('{"tick": 100}\n', encoding="utf-8")
            return subprocess.CompletedProcess(command, 0, "ok\n", "")

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(self.headless_root),
                    "WINEPREFIX": str(self.prefix),
                }, clear=True), \
                patch.object(play, "NATIVE_SHA256", native_sha), \
                patch.object(play, "compile_captain", side_effect=AssertionError("must not compile")), \
                patch.object(headless.Slot, "run", fake_slot_run), \
                patch.object(sys, "argv", [
                    "play", "--lockstep", "--seed", "4321", "--game", str(linux_data),
                    "--prebuilt-exe", str(prebuilt), "--exe-sha256", prebuilt_sha,
                    "--report", str(report_out),
                ]):
            self.assertEqual(play.main(), 0)

        self.assertTrue(captured["command"][0].endswith("FrontierMatch.exe"))
        self.assertTrue(captured["command"][1].startswith("Z:\\") and "/" not in captured["command"][1])
        self.assertTrue(captured["command"][2].startswith("Z:\\") and "/" not in captured["command"][2])
        self.assertEqual(captured["command"][4], "4321")
        self.assertTrue(captured["command"][5].startswith("Z:\\") and captured["command"][5].endswith(r"\match.json"))
        self.assertEqual(captured["command"][-1], "True")
        self.assertEqual(captured["env"]["LC_ALL"], "C.UTF-8")
        self.assertEqual(report_out.read_text(encoding="utf-8"), '{"tick": 100}\n')

        # Non-isolated run_match on POSIX wraps .exe with wineloader, WINEPREFIX, and LC_ALL=C.UTF-8.
        fake_proc = self._fake_popen(pid=8888, returncode=0)
        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(headless.os.path, "isfile", return_value=False), \
                patch.object(headless.os, "access", return_value=False), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.subprocess, "Popen", return_value=fake_proc) as popen:
            rc = play.run_match(
                [str(prebuilt), r"Z:\data", r"Z:\work"],
                cwd=self.root,
                env={"WINEPREFIX": str(self.prefix), "PATH": "/usr/bin"},
                interactive=False,
            )
        self.assertEqual(rc, 0)
        self.assertEqual(popen.call_args.args[0][:2], ["/usr/bin/wine64", str(prebuilt)])
        self.assertEqual(popen.call_args.kwargs["env"]["LC_ALL"], "C.UTF-8")
        self.assertEqual(popen.call_args.kwargs["env"]["WINEPREFIX"], str(self.prefix))
        self.assertEqual(popen.call_args.kwargs["env"]["DISPLAY"], "")
