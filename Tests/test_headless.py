"""Headless slot checks. No installed game or native match is needed."""
from concurrent.futures import ThreadPoolExecutor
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
