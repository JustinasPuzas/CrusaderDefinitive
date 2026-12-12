"""Bounded team advice, isolated sessions and replies from asynchronous inference."""
from concurrent.futures import ThreadPoolExecutor
from copy import deepcopy
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock
import uuid


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import NO_WINDOW
spec = importlib.util.spec_from_file_location("frontier_adviser", ROOT / "Mods/PlayerSkirmish/adviser.py")
adviser = importlib.util.module_from_spec(spec)
spec.loader.exec_module(adviser)


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result


def observation(team=1, mode="both", tick=100):
    return dict(match=uuid.uuid4().hex, team=team, seat=team+2, leader=True, adviser=mode,
                frontier="The Salt Widow", tick=tick, appliedTick=-1, posture="balanced", focus="balanced",
                milestone="automatic", growthStage=0, threatenedKeeps=[], peaceTicksRemaining=20000,
                terrain=["."*64]*64, mapLeft=0, mapTop=0, tileStep=8,
                buildings=[[team+2, 40, 100, 100], [1, 40, 300, 300]], units=[], walls=[])


class FrontierAdviserTest(unittest.TestCase):
    def test_both_routes_events_to_terra_and_routine_to_luna(self):
        state = observation()
        schedule = adviser.FrontierSchedule("both")
        self.assertEqual(schedule.choose(state, 0), "luna")
        schedule.record("luna", state, 0, True)
        state.update(tick=1500, threatenedKeeps=[3])
        self.assertIsNone(schedule.choose(state, 44))
        self.assertEqual(schedule.choose(state, 45), "terra")
        schedule.record("terra", state, 45, True)
        state.update(tick=3000, peaceTicksRemaining=0)
        self.assertIsNone(schedule.choose(state, 134))
        self.assertEqual(schedule.choose(state, 135), "terra")
        schedule.record("terra", state, 135, True)
        state.update(tick=4500, growthStage=1)
        self.assertEqual(schedule.choose(state, 225), "terra")
        schedule.record("terra", state, 225, True)
        state.update(tick=11700)
        self.assertIsNone(schedule.choose(state, 404))
        self.assertEqual(schedule.choose(state, 405), "luna")
        # A paused match cannot keep generating decisions from the same observation.
        schedule.record("luna", state, 405, True)
        self.assertIsNone(schedule.choose(state, 1000))

    def test_modes_and_offline_backoff(self):
        for mode in ("local", "luna", "terra", "both"):
            with self.subTest(mode=mode):
                state = observation(mode=mode)
                schedule = adviser.FrontierSchedule(mode)
                expected = None if mode == "local" else "terra" if mode == "terra" else "luna"
                self.assertEqual(schedule.choose(state, 0), expected)
                state["leader"] = False
                self.assertIsNone(schedule.choose(state, 1000))
        state = observation(mode="terra")
        schedule = adviser.FrontierSchedule("terra")
        schedule.record("terra", state, 0, False)
        state.update(tick=8500, threatenedKeeps=[3])
        self.assertIsNone(schedule.choose(state, 119))
        self.assertEqual(schedule.choose(state, 120), "terra")

    def test_replies_need_current_match_team_seat_mode_and_phase(self):
        original = observation()
        current = deepcopy(original)
        self.assertTrue(adviser.current_frontier_reply(original, current, time.time()))
        mutations = [dict(match=uuid.uuid4().hex), dict(team=2), dict(seat=4), dict(adviser="local"),
                     dict(leader=False), dict(tick=99), dict(tick=24101), dict(appliedTick=100),
                     dict(peaceTicksRemaining=0)]
        for mutation in mutations:
            with self.subTest(mutation=mutation):
                current = dict(original, **mutation)
                self.assertFalse(adviser.current_frontier_reply(original, current, time.time()))
        self.assertFalse(adviser.current_frontier_reply(original, original, time.time()-61))

    def test_parallel_team_relays_and_model_sessions_are_isolated(self):
        barrier = threading.Barrier(2)
        commands = []
        commands_lock = threading.Lock()

        def inference(command, message, folder, stop):
            barrier.wait(timeout=5)
            with commands_lock:
                commands.append((command, message, folder))
            plan = dict(posture="fortify", focus="ranged", milestone="outer_wall", reason="Quarries can fund expansion")
            Path(command[command.index("-o")+1]).write_text(json.dumps(plan), encoding="utf-8")
            session = str(uuid.uuid4())
            event = json.dumps(dict(type="thread.started", thread_id=session))
            return subprocess.CompletedProcess(command, 0, event, "")

        clean_models = {k: v for k, v in os.environ.items()
                        if k not in ("CRUSADER_ADVISER_MODEL_LUNA", "CRUSADER_ADVISER_MODEL_TERRA")}
        with tempfile.TemporaryDirectory() as temp, mock.patch.object(adviser, "run_codex", inference), \
                mock.patch.dict(os.environ, clean_models, clear=True):
            folder1, folder2 = Path(temp)/"team-1", Path(temp)/"team-2"
            folder1.mkdir()
            folder2.mkdir()
            state1, state2 = observation(1, "luna"), observation(2, "terra")
            for folder, state in ((folder1, state1), (folder2, state2)):
                (folder/"state.json").write_text(json.dumps(state))
            with ThreadPoolExecutor(max_workers=2) as pool:
                pending = [pool.submit(adviser.relay_frontier, "codex.exe", source, state, folder, threading.Event())
                           for source, state, folder in (("luna", state1, folder1), ("terra", state2, folder2))]
                self.assertTrue(all(result.result(timeout=10) for result in pending))
            plan1 = json.loads((folder1/"plan.json").read_text())
            plan2 = json.loads((folder2/"plan.json").read_text())
            self.assertEqual((plan1["team"], plan1["source"], plan1["match"]), (1, "luna", state1["match"]))
            self.assertEqual((plan2["team"], plan2["source"], plan2["match"]), (2, "terra", state2["match"]))
            luna_session = (folder1/"luna-session.txt").read_text()
            terra_session = (folder2/"terra-session.txt").read_text()
            self.assertNotEqual(luna_session, terra_session)
            self.assertFalse((folder1/"terra-session.txt").exists())
            self.assertFalse((folder2/"luna-session.txt").exists())
            barrier = threading.Barrier(1)
            state1["tick"] = 1000
            (folder1/"state.json").write_text(json.dumps(state1))
            adviser.relay_frontier("codex.exe", "luna", state1, folder1, threading.Event())
            self.assertIn("resume", commands[-1][0])
            self.assertLess(commands[-1][0].index("resume"), commands[-1][0].index("-i"))
            self.assertIn(luna_session, commands[-1][0])
            self.assertIn("gpt-6-luna", commands[-1][0])
            self.assertNotIn(terra_session, commands[-1][0])

    def test_parallel_workers_do_not_use_a_global_lock(self):
        barrier = threading.Barrier(2)

        def relay(exe, source, state, folder, stop):
            barrier.wait(timeout=5)
            self.assertTrue((folder/"listening").is_file())
            return True

        with tempfile.TemporaryDirectory() as temp, mock.patch.object(adviser, "ROOT", Path(temp)), \
                mock.patch.object(adviser, "watch_parent"), mock.patch.object(adviser, "relay_frontier", relay):
            states = [observation(1, "luna"), observation(2, "terra")]
            for state in states:
                folder = Path(temp)/state["match"]/("team-"+str(state["team"]))
                folder.mkdir(parents=True)
                (folder/"state.json").write_text(json.dumps(state))
            with ThreadPoolExecutor(max_workers=2) as pool:
                pending = [pool.submit(adviser.run_frontier, "codex.exe", state["match"], state["team"],
                                       state["adviser"], 123, True) for state in states]
                for result in pending:
                    result.result(timeout=10)
            self.assertEqual(len(list(Path(temp).glob("*/team-*/wrapper.lock"))), 2)
            self.assertFalse(list(Path(temp).rglob("listening")))
            adviser.run_frontier("codex.exe", uuid.uuid4().hex, 3, "local", 123)
            self.assertFalse((Path(temp)/"wrapper.lock").exists())

    def test_follower_invalid_or_outdated_decisions_do_not_publish(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            state = observation(mode="luna")
            (folder/"state.json").write_text(json.dumps(state))
            state["leader"] = False
            with self.assertRaises(ValueError), mock.patch.object(adviser, "run_codex") as inference:
                adviser.relay_frontier("codex.exe", "luna", state, folder, threading.Event())
            inference.assert_not_called()
            state["leader"] = True

            def inference(command, message, folder, stop):
                # The engine progresses into war during the model request.
                current = dict(state, tick=5000, peaceTicksRemaining=0)
                (folder/"state.json").write_text(json.dumps(current))
                answer = dict(posture="balanced", focus="balanced", milestone="economy", reason="Build farms")
                Path(command[command.index("-o")+1]).write_text(json.dumps(answer))
                return subprocess.CompletedProcess(command, 0, "", "")
            with mock.patch.object(adviser, "run_codex", inference):
                self.assertFalse(adviser.relay_frontier("codex.exe", "luna", state, folder, threading.Event()))
            self.assertFalse((folder/"plan.json").exists())

    def test_match_shutdown_cancels_inflight_cli(self):
        stop = threading.Event()
        timer = threading.Timer(.1, stop.set)
        timer.start()
        try:
            started = time.monotonic()
            with tempfile.TemporaryDirectory() as temp, self.assertRaises(RuntimeError):
                adviser.run_codex([sys.executable, "-c", "import time; time.sleep(20)"], "", Path(temp), stop)
            self.assertLess(time.monotonic()-started, 5)
        finally:
            timer.cancel()

    def test_model_slugs_honor_environment_overrides_and_fallbacks(self):
        commands = []

        def fake_codex(command, message, folder, stop, timeout=90):
            commands.append(command)
            plan = dict(posture="fortify", focus="ranged", milestone="economy", reason="Env override check")
            Path(command[command.index("-o")+1]).write_text(json.dumps(plan), encoding="utf-8")
            event = json.dumps(dict(type="thread.started", thread_id=str(uuid.uuid4())))
            return subprocess.CompletedProcess(command, 0, event, "")

        with tempfile.TemporaryDirectory() as temp, mock.patch.object(adviser, "run_codex", fake_codex):
            folder = Path(temp)
            luna_state = observation(1, "luna")
            terra_state = observation(2, "terra")
            with mock.patch.dict(os.environ, {
                "CRUSADER_ADVISER_MODEL_LUNA": "qa-initial-luna-override",
                "CRUSADER_ADVISER_MODEL_TERRA": "qa-initial-terra-override",
            }):
                fresh_spec = importlib.util.spec_from_file_location("frontier_adviser_env", ROOT / "Mods/PlayerSkirmish/adviser.py")
                fresh_mod = importlib.util.module_from_spec(fresh_spec)
                fresh_spec.loader.exec_module(fresh_mod)
                self.assertEqual(fresh_mod.MODELS["luna"], "qa-initial-luna-override")
                self.assertEqual(fresh_mod.MODELS["terra"], "qa-initial-terra-override")

                with mock.patch.object(fresh_mod, "run_codex", fake_codex):
                    (folder/"state.json").write_text(json.dumps(luna_state))
                    self.assertTrue(fresh_mod.relay_frontier("codex.exe", "luna", luna_state, folder, threading.Event()))
                    self.assertEqual(commands[-1][commands[-1].index("-m")+1], "qa-initial-luna-override")

                    (folder/"state.json").write_text(json.dumps(terra_state))
                    self.assertTrue(fresh_mod.relay_frontier("codex.exe", "terra", terra_state, folder, threading.Event()))
                    self.assertEqual(commands[-1][commands[-1].index("-m")+1], "qa-initial-terra-override")

                # Blanking or removing overrides after import must fall back to declared built-ins, not cached import-time env.
                with mock.patch.dict(os.environ, {
                    "CRUSADER_ADVISER_MODEL_LUNA": "   ",
                    "CRUSADER_ADVISER_MODEL_TERRA": "",
                }), mock.patch.object(fresh_mod, "run_codex", fake_codex):
                    self.assertEqual(fresh_mod.MODELS["luna"], "gpt-6-luna")
                    self.assertEqual(fresh_mod.MODELS["terra"], "gpt-6.1-terra")
                    (folder/"state.json").write_text(json.dumps(luna_state))
                    self.assertTrue(fresh_mod.relay_frontier("codex.exe", "luna", luna_state, folder, threading.Event()))
                    self.assertEqual(commands[-1][commands[-1].index("-m")+1], "gpt-6-luna")
                    (folder/"state.json").write_text(json.dumps(terra_state))
                    self.assertTrue(fresh_mod.relay_frontier("codex.exe", "terra", terra_state, folder, threading.Event()))
                    self.assertEqual(commands[-1][commands[-1].index("-m")+1], "gpt-6.1-terra")

                clean_env = {k: v for k, v in os.environ.items()
                             if k not in ("CRUSADER_ADVISER_MODEL_LUNA", "CRUSADER_ADVISER_MODEL_TERRA")}
                with mock.patch.dict(os.environ, clean_env, clear=True):
                    self.assertEqual(fresh_mod.MODELS["luna"], "gpt-6-luna")
                    self.assertEqual(fresh_mod.MODELS["terra"], "gpt-6.1-terra")

    def test_play_terra_surfaces_locked_chat_guidance_from_hidden_adviser(self):
        from Shared.game import framework_dir
        if os.name != "nt" or not (framework_dir() / "csc.exe").is_file():
            self.skipTest("Windows .NET compiler unavailable for fake codex.exe harness")

        play_spec = importlib.util.spec_from_file_location("skirmish_play", ROOT / "Mods/PlayerSkirmish/play.py")
        play_mod = importlib.util.module_from_spec(play_spec)
        play_spec.loader.exec_module(play_mod)

        play_parser = play_mod.build_parser()
        self.assertFalse(play_parser.parse_args([]).allow_fork)
        self.assertTrue(play_parser.parse_args(["--allow-fork"]).allow_fork)

        chat_id = str(uuid.uuid4())
        match_id = uuid.uuid4().hex
        with tempfile.TemporaryDirectory(prefix="locked-terra-auto-") as temp:
            root = Path(temp)
            adviser_dir = root / "adviser"
            adviser_dir.mkdir()
            (adviser_dir / "terra-thread.txt").write_text(chat_id, encoding="ascii")
            bin_dir = root / "bin"
            bin_dir.mkdir()
            log_file = bin_dir / "codex-invocations.txt"
            fake_src = bin_dir / "codex.cs"
            fake_exe = bin_dir / "codex.exe"
            fake_src.write_text(
                'using System; using System.IO; class P { static int Main(string[] a) { '
                'File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "codex-invocations.txt"), '
                'string.Join(" ", a) + "\\n"); '
                'Console.Error.WriteLine("Error: thread already has an active writer"); '
                'return 1; } }\n',
                encoding="utf-8",
            )
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/out:" + str(fake_exe), str(fake_src)])

            # Simulate Captain.exe / WarRoom.cs:43-46 spawning hidden adviser.py with unrouted stdout/stderr.
            fake_captain = root / "fake_captain.py"
            state = dict(
                match=match_id, tick=400, seat=1, checkpoint=True, phase="opening",
                posture="balanced", focus="balanced", gold=500, food=40, wood=30, stone=20,
                population=24, housing=32, nearKeep=0, terrain=["." * 64] * 64,
                mapLeft=0, mapTop=0, tileStep=8, buildings=[[1, 40, 100, 100], [2, 40, 300, 300]],
                units=[], walls=[],
            )
            fake_captain.write_text(
                "import json, os, subprocess, sys, time\n"
                "from pathlib import Path\n"
                f"adviser_dir = Path({str(adviser_dir)!r})\n"
                f"folder = adviser_dir / {match_id!r}\n"
                "folder.mkdir(parents=True, exist_ok=True)\n"
                f"subprocess.Popen([sys.executable, '-B', {str(ROOT / 'Mods/PlayerSkirmish/adviser.py')!r}, "
                f"'--match', {match_id!r}, '--parent', str(os.getpid())], cwd=folder, "
                "creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))\n"
                "deadline = time.monotonic() + 10\n"
                "while not (folder / 'listening').exists() and time.monotonic() < deadline:\n"
                "    time.sleep(0.05)\n"
                f"(folder / 'state.json').write_text({json.dumps(state)!r}, encoding='utf-8')\n"
                "time.sleep(20)\n",
                encoding="utf-8",
            )

            env = os.environ.copy()
            env["CAPTAIN_ADVISER_DIR"] = str(adviser_dir)
            env["PATH"] = str(bin_dir) + os.pathsep + env.get("PATH", "")
            env.pop("CAPTAIN_ADVISER_ALLOW_FORK", None)

            err_capture = io.StringIO()
            started = time.monotonic()
            with mock.patch.object(sys, "stderr", err_capture):
                rc = play_mod.run_match(
                    [sys.executable, "-B", str(fake_captain)],
                    cwd=root,
                    env=env,
                    interactive=False,
                    adviser_root=adviser_dir,
                )
            elapsed = time.monotonic() - started
            self.assertNotEqual(rc, 0)
            self.assertLess(elapsed, 15, "play.py should fail fast on locked chat instead of waiting 145s")
            surfaced = err_capture.getvalue()
            self.assertIn("already has an active writer", surfaced)
            self.assertIn("--allow-fork", surfaced)
            invocations = log_file.read_text(encoding="utf-8").splitlines()
            self.assertEqual(len(invocations), 1)
            self.assertIn("resume", invocations[0])
            self.assertNotIn("fork", invocations[0])
            self.assertFalse((adviser_dir / ("controller-" + chat_id + ".txt")).exists())

            # Wait for the auto-started adviser process to release its cwd/lock before temp cleanup.
            deadline = time.monotonic() + 5
            while time.monotonic() < deadline:
                if not (adviser_dir / match_id / "listening").exists():
                    try:
                        for name in ("state.json", "error.json", "launch.json"):
                            (adviser_dir / match_id / name).unlink(missing_ok=True)
                        (adviser_dir / match_id).rmdir()
                        break
                    except OSError:
                        pass
                time.sleep(0.05)

    def test_play_terra_surfaces_locked_chat_guidance_from_foreground_adviser(self):
        from Shared.game import framework_dir
        if os.name != "nt" or not (framework_dir() / "csc.exe").is_file():
            self.skipTest("Windows .NET compiler unavailable for fake codex.exe harness")

        play_spec = importlib.util.spec_from_file_location("skirmish_play_fg", ROOT / "Mods/PlayerSkirmish/play.py")
        play_mod = importlib.util.module_from_spec(play_spec)
        play_spec.loader.exec_module(play_mod)

        chat_id = str(uuid.uuid4())
        live_id = str(uuid.uuid4())
        with tempfile.TemporaryDirectory(prefix="locked-terra-fg-") as temp:
            root = Path(temp)
            adviser_dir = root / "adviser"
            adviser_dir.mkdir()
            (adviser_dir / "terra-thread.txt").write_text(chat_id, encoding="ascii")
            bin_dir = root / "bin"
            bin_dir.mkdir()
            log_file = bin_dir / "codex-invocations.txt"
            fake_src = bin_dir / "codex.cs"
            fake_exe = bin_dir / "codex.exe"
            fake_src.write_text(
                'using System; using System.IO; class P { static int Main(string[] a) { '
                'string joined = string.Join(" ", a); '
                'File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "codex-invocations.txt"), joined + "\\n"); '
                'if (Array.IndexOf(a, "fork") >= 0) { '
                '  int o = Array.IndexOf(a, "-o"); '
                '  if (o >= 0 && o + 1 < a.Length) File.WriteAllText(a[o + 1], "{\\"posture\\":\\"raid\\",\\"focus\\":\\"mobile\\",\\"reason\\":\\"Forked\\"}"); '
                f'  Console.WriteLine("{{\\"type\\":\\"thread.started\\",\\"thread_id\\":\\"{live_id}\\"}}"); '
                '  return 0; '
                '} '
                'Console.Error.WriteLine("Error: thread already has an active writer"); '
                'return 1; } }\n',
                encoding="utf-8",
            )
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/out:" + str(fake_exe), str(fake_src)])

            base_env = os.environ.copy()
            base_env["CAPTAIN_ADVISER_DIR"] = str(adviser_dir)
            base_env["PATH"] = str(bin_dir) + os.pathsep + base_env.get("PATH", "")
            base_env.pop("CAPTAIN_ADVISER_ALLOW_FORK", None)

            # Start foreground adviser (matching Start Terra Adviser.cmd:3) holding wrapper.lock.
            with subprocess.Popen(
                [sys.executable, "-B", str(ROOT / "Mods/PlayerSkirmish/adviser.py")],
                cwd=root, env=base_env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                creationflags=NO_WINDOW,
            ) as fg:
                def assert_powershell_recovery_lines(output):
                    self.assertNotIn("`", output)
                    lines = [line.strip() for line in output.splitlines() if line.strip()]
                    restart_prompts = [i for i, line in enumerate(lines) if line == "Restart the foreground adviser in PowerShell:"]
                    play_prompts = [i for i, line in enumerate(lines) if line == "Or close it and launch this match in PowerShell:"]
                    self.assertEqual(len(restart_prompts), 1, f"Expected one restart prompt in:\n{output}")
                    self.assertEqual(len(play_prompts), 1, f"Expected one play.py prompt in:\n{output}")
                    restart_cmd = lines[restart_prompts[0] + 1]
                    play_cmd = lines[play_prompts[0] + 1]
                    self.assertEqual(lines.count(restart_cmd), 1, f"Duplicate restart command in:\n{output}")
                    self.assertEqual(lines.count(play_cmd), 1, f"Duplicate play.py command in:\n{output}")
                    self.assertEqual(restart_cmd, '& ".\\Start Terra Adviser.cmd" --allow-fork')
                    self.assertEqual(play_cmd, "py -3 -B .\\Mods\\PlayerSkirmish\\play.py --terra --allow-fork")
                    # Parse the ACTUAL captured diagnostic lines with PowerShell's AST parser and verify structure.
                    ps_script = (
                        "$lines = $env:PS_CAPTURED_LINES | ConvertFrom-Json; "
                        "$parsed = @(); "
                        "foreach ($line in $lines) { "
                        "  $errs = $null; "
                        "  $ast = [System.Management.Automation.Language.Parser]::ParseInput($line, [ref]$null, [ref]$errs); "
                        "  if ($errs.Count -ne 0) { Write-Error ('Parse errors: ' + ($errs -join '; ')); exit 2 }; "
                        "  $cmds = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)); "
                        "  if ($cmds.Count -ne 1) { Write-Error ('Expected 1 command, got ' + $cmds.Count + ' for: ' + $line); exit 3 }; "
                        "  $parsed += [pscustomobject]@{ op = $cmds[0].InvocationOperator.ToString(); "
                        "    elems = @($cmds[0].CommandElements | ForEach-Object { $_.Extent.Text }) } "
                        "}; "
                        "$parsed | ConvertTo-Json -Compress -Depth 4"
                    )
                    res = subprocess.run(
                        ["powershell.exe", "-NoProfile", "-Command", ps_script],
                        capture_output=True, text=True, check=True, creationflags=NO_WINDOW,
                        env=dict(os.environ, PS_CAPTURED_LINES=json.dumps([restart_cmd, play_cmd])),
                    )
                    parsed = json.loads(res.stdout)
                    self.assertEqual(parsed[0], {"op": "Ampersand", "elems": ['".\\Start Terra Adviser.cmd"', "--allow-fork"]})
                    self.assertEqual(parsed[1], {"op": "Unknown", "elems": ["py", "-3", "-B", ".\\Mods\\PlayerSkirmish\\play.py", "--terra", "--allow-fork"]})

                try:
                    deadline = time.monotonic() + 10
                    while not (adviser_dir / "listening").exists() and time.monotonic() < deadline:
                        self.assertIsNone(fg.poll(), "Foreground adviser exited unexpectedly")
                        time.sleep(0.05)
                    self.assertTrue((adviser_dir / "listening").exists(), "Foreground adviser did not create lease")

                    for allow_fork_env in (False, True):
                        match_id = uuid.uuid4().hex
                        log_file.unlink(missing_ok=True)
                        state = dict(
                            match=match_id, tick=400, seat=1, checkpoint=True, phase="opening",
                            posture="balanced", focus="balanced", gold=500, food=40, wood=30, stone=20,
                            population=24, housing=32, nearKeep=0, terrain=["." * 64] * 64,
                            mapLeft=0, mapTop=0, tileStep=8, buildings=[[1, 40, 100, 100], [2, 40, 300, 300]],
                            units=[], walls=[],
                        )
                        fake_captain = root / f"fake_captain_{match_id}.py"
                        # Mirrors WarRoom.cs:43-47 + 144-145: spawns hidden match-bound wrapper and writes state.json immediately
                        # because the foreground adviser's root listening lease is already present.
                        fake_captain.write_text(
                            "import json, os, subprocess, sys, time\n"
                            "from pathlib import Path\n"
                            f"adviser_dir = Path({str(adviser_dir)!r})\n"
                            f"folder = adviser_dir / {match_id!r}\n"
                            "folder.mkdir(parents=True, exist_ok=True)\n"
                            f"subprocess.Popen([sys.executable, '-B', {str(ROOT / 'Mods/PlayerSkirmish/adviser.py')!r}, "
                            f"'--match', {match_id!r}, '--parent', str(os.getpid())], cwd=folder, "
                            "creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))\n"
                            f"(folder / 'state.json').write_text({json.dumps(state)!r}, encoding='utf-8')\n"
                            "time.sleep(20)\n",
                            encoding="utf-8",
                        )
                        run_env = dict(base_env)
                        if allow_fork_env:
                            run_env["CAPTAIN_ADVISER_ALLOW_FORK"] = "1"
                        else:
                            run_env.pop("CAPTAIN_ADVISER_ALLOW_FORK", None)
                        err_capture = io.StringIO()
                        started = time.monotonic()
                        with mock.patch.object(sys, "stderr", err_capture):
                            rc = play_mod.run_match(
                                [sys.executable, "-B", str(fake_captain)],
                                cwd=root,
                                env=run_env,
                                interactive=False,
                                adviser_root=adviser_dir,
                            )
                        elapsed = time.monotonic() - started
                        self.assertNotEqual(rc, 0, f"allow_fork_env={allow_fork_env} should fail fast")
                        self.assertLess(elapsed, 15, "Foreground adviser locked chat must not wait for 145s timeout")
                        surfaced = err_capture.getvalue()
                        self.assertIn("already has an active writer", surfaced)
                        assert_powershell_recovery_lines(surfaced)
                        invocations = log_file.read_text(encoding="utf-8").splitlines()
                        self.assertEqual(len(invocations), 1)
                        self.assertIn("resume", invocations[0])
                        self.assertNotIn("fork", invocations[0])
                        self.assertFalse((adviser_dir / ("controller-" + chat_id + ".txt")).exists())

                    # Opposite publication order: foreground writes unbound error.json BEFORE automatic wrapper launches
                    # (and verify play.py resolves unbound error.json + launch.json durably in either order).
                    race_match = uuid.uuid4().hex
                    log_file.unlink(missing_ok=True)
                    race_state = dict(
                        match=race_match, tick=400, seat=1, checkpoint=True, phase="opening",
                        posture="balanced", focus="balanced", gold=500, food=40, wood=30, stone=20,
                        population=24, housing=32, nearKeep=0, terrain=["." * 64] * 64,
                        mapLeft=0, mapTop=0, tileStep=8, buildings=[[1, 40, 100, 100], [2, 40, 300, 300]],
                        units=[], walls=[],
                    )
                    race_captain = root / f"race_captain_{race_match}.py"
                    race_captain.write_text(
                        "import json, os, subprocess, sys, time\n"
                        "from pathlib import Path\n"
                        f"adviser_dir = Path({str(adviser_dir)!r})\n"
                        f"folder = adviser_dir / {race_match!r}\n"
                        "folder.mkdir(parents=True, exist_ok=True)\n"
                        f"(folder / 'state.json').write_text({json.dumps(race_state)!r}, encoding='utf-8')\n"
                        "deadline = time.monotonic() + 10\n"
                        "while not (folder / 'error.json').exists() and time.monotonic() < deadline:\n"
                        "    time.sleep(0.05)\n"
                        "payload = json.loads((folder / 'error.json').read_text(encoding='utf-8-sig'))\n"
                        "assert 'parent' not in payload and 'launch' not in payload, payload\n"
                        f"subprocess.Popen([sys.executable, '-B', {str(ROOT / 'Mods/PlayerSkirmish/adviser.py')!r}, "
                        f"'--match', {race_match!r}, '--parent', str(os.getpid())], cwd=folder, "
                        "creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))\n"
                        "time.sleep(20)\n",
                        encoding="utf-8",
                    )
                    race_env = dict(base_env, CAPTAIN_ADVISER_ALLOW_FORK="1")
                    race_err = io.StringIO()
                    started = time.monotonic()
                    with mock.patch.object(sys, "stderr", race_err):
                        rc = play_mod.run_match(
                            [sys.executable, "-B", str(race_captain)],
                            cwd=root,
                            env=race_env,
                            interactive=False,
                            adviser_root=adviser_dir,
                        )
                    self.assertNotEqual(rc, 0)
                    self.assertLess(time.monotonic() - started, 15)
                    race_msg = race_err.getvalue()
                    self.assertIn("already has an active writer", race_msg)
                    self.assertIn("cannot override", race_msg)
                    assert_powershell_recovery_lines(race_msg)

                    # Also verify the exact TOCTOU order where launch.json is published before an unbound error.json
                    # lands after the automatic wrapper has already exited.
                    toctou_match = uuid.uuid4().hex
                    toctou_dir = adviser_dir / toctou_match
                    toctou_dir.mkdir(parents=True, exist_ok=True)
                    adviser.write_launch_metadata(toctou_dir, toctou_match, 7777, launch="toctou-launch", allow_fork=True)
                    adviser.write_error(
                        toctou_dir, "locked_chat",
                        adviser._format_foreground_locked_chat("Codex chat locked", allow_fork_requested=False),
                        match=toctou_match, parent=None, launch=None, foreground=True,
                    )
                    resolved = play_mod.read_adviser_error(adviser_dir, 7777, "toctou-launch")
                    self.assertIsNotNone(resolved)
                    self.assertEqual(resolved["kind"], "locked_chat")
                    self.assertIn("cannot override", resolved["error"])
                    assert_powershell_recovery_lines(resolved["error"])
                    self.assertIsNone(play_mod.read_adviser_error(adviser_dir, 7777, "different-launch"))
                    self.assertIsNone(play_mod.read_adviser_error(adviser_dir, 8888, "toctou-launch"))
                finally:
                    fg.terminate()
                    try:
                        fg.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        fg.kill()
                        fg.wait()

            # Explicitly starting the foreground adviser with --allow-fork allows forking cleanly.
            (adviser_dir / "listening").unlink(missing_ok=True)
            log_file.unlink(missing_ok=True)
            with subprocess.Popen(
                [sys.executable, "-B", str(ROOT / "Mods/PlayerSkirmish/adviser.py"), "--allow-fork"],
                cwd=root, env=base_env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                creationflags=NO_WINDOW,
            ) as fg_fork:
                try:
                    deadline = time.monotonic() + 10
                    while not (adviser_dir / "listening").exists() and time.monotonic() < deadline:
                        self.assertIsNone(fg_fork.poll(), "Foreground --allow-fork adviser exited unexpectedly")
                        time.sleep(0.05)
                    match_id = uuid.uuid4().hex
                    folder = adviser_dir / match_id
                    folder.mkdir(parents=True, exist_ok=True)
                    state = dict(
                        match=match_id, tick=400, seat=1, checkpoint=True, phase="opening",
                        posture="balanced", focus="balanced", gold=500, food=40, wood=30, stone=20,
                        population=24, housing=32, nearKeep=0, terrain=["." * 64] * 64,
                        mapLeft=0, mapTop=0, tileStep=8, buildings=[[1, 40, 100, 100], [2, 40, 300, 300]],
                        units=[], walls=[],
                    )
                    (folder / "state.json").write_text(json.dumps(state), encoding="utf-8")
                    deadline = time.monotonic() + 10
                    while not (folder / "plan.json").exists() and time.monotonic() < deadline:
                        time.sleep(0.05)
                    self.assertTrue((folder / "plan.json").exists(), "Foreground --allow-fork adviser did not publish plan.json")
                    self.assertEqual((adviser_dir / ("controller-" + chat_id + ".txt")).read_text(encoding="ascii"), live_id)
                finally:
                    fg_fork.terminate()
                    try:
                        fg_fork.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        fg_fork.kill()
                        fg_fork.wait()

    def test_play_run_match_ignores_stale_pid_reuse_and_malformed_error_json(self):
        play_spec = importlib.util.spec_from_file_location("skirmish_play_bind", ROOT / "Mods/PlayerSkirmish/play.py")
        play_mod = importlib.util.module_from_spec(play_spec)
        play_spec.loader.exec_module(play_mod)

        with tempfile.TemporaryDirectory(prefix="stale-error-bind-") as temp:
            root = Path(temp)
            adviser_dir = root / "adviser"
            stale_dir = adviser_dir / "oldmatch"
            array_dir = adviser_dir / "badarray"
            bad_utf8_dir = adviser_dir / "badutf8"
            nested_dir = adviser_dir / "overnested"
            oversized_dir = adviser_dir / "oversized"
            for folder in (stale_dir, array_dir, bad_utf8_dir, nested_dir, oversized_dir):
                folder.mkdir(parents=True)

            # Retained non-dict JSON array, corrupt UTF-8, over-nested JSON (RecursionError), and huge files must be skipped.
            (array_dir / "error.json").write_text('["not", "a", "dict"]', encoding="utf-8")
            (bad_utf8_dir / "error.json").write_bytes(b"\xff\xfe\x80")
            (nested_dir / "error.json").write_text("[" * 5000 + "]" * 5000, encoding="utf-8")
            (oversized_dir / "error.json").write_text('{"error":"' + ("x" * 70000) + '"}', encoding="utf-8")

            # Child writes a stale error.json reusing its own PID with an old launch ID, then exits 0 cleanly.
            child_script = root / "fresh_match.py"
            child_script.write_text(
                "import json, os, time\n"
                "from pathlib import Path\n"
                f"stale = Path({str(stale_dir / 'error.json')!r})\n"
                "stale.write_text(json.dumps({'kind': 'locked_chat', 'parent': os.getpid(), "
                "'launch': 'stale-previous-launch', 'error': 'stale error'}), encoding='utf-8')\n"
                "time.sleep(0.6)\n",
                encoding="utf-8",
            )
            err_capture = io.StringIO()
            with mock.patch.object(sys, "stderr", err_capture):
                rc = play_mod.run_match(
                    [sys.executable, "-B", str(child_script)],
                    cwd=root,
                    env=os.environ.copy(),
                    interactive=False,
                    adviser_root=adviser_dir,
                )
            self.assertEqual(rc, 0, "Stale PID-reused or malformed error.json must not terminate a fresh match")
            self.assertEqual(err_capture.getvalue(), "")

            # Direct shape/launch binding checks.
            self.assertIsNone(play_mod.read_adviser_error(adviser_dir, 4242, "current-launch"))
            (stale_dir / "error.json").write_text(
                json.dumps({"kind": "locked_chat", "parent": 4242, "launch": "current-launch", "error": 999}),
                encoding="utf-8",
            )
            self.assertIsNone(play_mod.read_adviser_error(adviser_dir, 4242, "current-launch"))
            (stale_dir / "error.json").write_text(
                json.dumps({"kind": "locked_chat", "parent": 4242, "launch": "current-launch", "error": "use --allow-fork"}),
                encoding="utf-8",
            )
            matched = play_mod.read_adviser_error(adviser_dir, 4242, "current-launch")
            self.assertIsNotNone(matched)
            self.assertEqual(matched["error"], "use --allow-fork")

    def test_error_json_replacement_succeeds_while_reader_is_active(self):
        play_spec = importlib.util.spec_from_file_location("skirmish_play_sync", ROOT / "Mods/PlayerSkirmish/play.py")
        play_mod = importlib.util.module_from_spec(play_spec)
        play_spec.loader.exec_module(play_mod)

        with tempfile.TemporaryDirectory(prefix="error-json-sync-") as temp:
            adviser_dir = Path(temp) / "adviser"
            match_id = uuid.uuid4().hex
            match_dir = adviser_dir / match_id
            match_dir.mkdir(parents=True)
            error_path = match_dir / "error.json"

            # 1. Ordinary Python open("rb") reader (lacking FILE_SHARE_DELETE on Windows) held across
            #    an existing transient adviser_error being replaced by locked_chat: writer must retry cleanly.
            adviser.write_error(
                match_dir, "adviser_error", "transient failure",
                match=match_id, parent=4242, launch="launch-retry",
            )
            reader_ready = threading.Event()
            writer_started = threading.Event()
            reader_bytes = []

            def ordinary_reader():
                with error_path.open("rb") as handle:
                    reader_ready.set()
                    writer_started.wait(timeout=5)
                    time.sleep(0.15)
                    reader_bytes.append(handle.read())

            thread = threading.Thread(target=ordinary_reader, daemon=True)
            thread.start()
            try:
                self.assertTrue(reader_ready.wait(timeout=5))
                writer_started.set()
                adviser.write_error(
                    match_dir, "locked_chat", "retry replaced locked chat --allow-fork",
                    match=match_id, parent=4242, launch="launch-retry",
                )
            finally:
                writer_started.set()
                thread.join(timeout=5)
            self.assertFalse(thread.is_alive())
            self.assertIn(b"transient failure", reader_bytes[0])
            self.assertEqual(list(match_dir.glob("*.pending")), [])
            resolved = play_mod.read_adviser_error(adviser_dir, 4242, "launch-retry")
            self.assertIsNotNone(resolved)
            self.assertEqual(resolved["kind"], "locked_chat")
            self.assertIn("retry replaced locked chat", resolved["error"])

            # 2. Production play.py reader (FILE_SHARE_DELETE on Windows) held open WITHOUT releasing
            #    while adviser.write_error replaces the existing error.json atomically.
            adviser.write_error(
                match_dir, "adviser_error", "transient before shared read",
                match=match_id, parent=4242, launch="launch-shared",
            )
            with adviser._open_shared_read(error_path) as shared_reader:
                adviser.write_error(
                    match_dir, "locked_chat", "replaced while play.py reader held open",
                    match=match_id, parent=4242, launch="launch-shared",
                )
                old_raw = shared_reader.read(65536)
            self.assertIn(b"transient before shared read", old_raw)
            self.assertEqual(list(match_dir.glob("*.pending")), [])
            resolved_shared = play_mod.read_adviser_error(adviser_dir, 4242, "launch-shared")
            self.assertIsNotNone(resolved_shared)
            self.assertEqual(resolved_shared["kind"], "locked_chat")
            self.assertIn("replaced while play.py reader held open", resolved_shared["error"])

            # 3. clear_error also succeeds while play.py's shared reader handle is held open.
            with adviser._open_shared_read(error_path) as shared_reader:
                adviser.clear_error(match_dir)
                still_readable = shared_reader.read(65536)
            self.assertIn(b"replaced while play.py reader held open", still_readable)
            self.assertIsNone(play_mod.read_adviser_error(adviser_dir, 4242, "launch-shared"))

    def test_legacy_relay_blocks_silent_fork_by_default_and_allows_explicit_opt_in(self):
        chat_id = str(uuid.uuid4())
        live_id = str(uuid.uuid4())
        state = dict(
            match=uuid.uuid4().hex, tick=400, seat=1, phase="opening", posture="balanced", focus="balanced",
            gold=500, food=40, wood=30, stone=20, population=24, housing=32, nearKeep=0,
            terrain=["."*64]*64, mapLeft=0, mapTop=0, tileStep=8,
            buildings=[[1, 40, 100, 100], [2, 40, 300, 300]], units=[], walls=[]
        )
        seen_modes = []
        seen_models = []

        def locked_codex(command, message, folder, stop, timeout=90):
            mode = "fork" if "fork" in command else "resume"
            seen_modes.append(mode)
            seen_models.append(command[command.index("-m")+1])
            if mode == "resume":
                return subprocess.CompletedProcess(command, 1, "", "Error: thread already has an active writer")
            plan = dict(posture="raid", focus="mobile", reason="Explicit opt-in fork succeeded")
            Path(command[command.index("-o")+1]).write_text(json.dumps(plan), encoding="utf-8")
            event = json.dumps(dict(type="thread.started", thread_id=live_id))
            return subprocess.CompletedProcess(command, 0, event, "")

        parser = adviser.build_parser()
        self.assertFalse(parser.parse_args([]).allow_fork)
        self.assertTrue(parser.parse_args(["--allow-fork"]).allow_fork)

        with tempfile.TemporaryDirectory() as temp, mock.patch.object(adviser, "ROOT", Path(temp)), \
                mock.patch.object(adviser, "run_codex", locked_codex), \
                mock.patch.dict(os.environ, {"CRUSADER_ADVISER_MODEL_TERRA": "custom-terra-legacy"}):
            folder = Path(temp) / state["match"]
            folder.mkdir()
            (folder/"state.json").write_text(json.dumps(state), encoding="utf-8")
            session_file = Path(temp) / ("controller-" + chat_id + ".txt")

            with self.assertRaises(RuntimeError) as ctx:
                adviser.relay("codex.exe", chat_id, state, folder, threading.Event())
            self.assertIn("--allow-fork", str(ctx.exception))
            self.assertEqual(seen_modes, ["resume"])
            self.assertEqual(seen_models, ["custom-terra-legacy"])
            self.assertFalse(session_file.exists())
            self.assertFalse((folder/"plan.json").exists())

            seen_modes.clear()
            seen_models.clear()
            self.assertTrue(adviser.relay("codex.exe", chat_id, state, folder, threading.Event(), allow_fork=True))
            self.assertEqual(seen_modes, ["resume", "fork"])
            self.assertEqual(seen_models, ["custom-terra-legacy", "custom-terra-legacy"])
            self.assertEqual(session_file.read_text(encoding="ascii"), live_id)
            plan = json.loads((folder/"plan.json").read_text(encoding="utf-8"))
            self.assertEqual((plan["posture"], plan["focus"]), ("raid", "mobile"))

    def test_controller_validates_and_replays_team_advice(self):
        from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir
        data = find_game(extra_managed=("UnityEngine.IMGUIModule", "com.rlabrecque.steamworks.net")) / (GAME_NAME+"_Data")
        if not (data/"Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        refs = [framework/"System.Web.Extensions.dll"] + [
            data/"Managed"/(name+".dll") for name in MANAGED + ["UnityEngine.IMGUIModule", "com.rlabrecque.steamworks.net"]
        ]
        sources = api_sources(online=True)
        sources += [path for path in (ROOT/"Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs"]
        sources += [ROOT/"Mods/CaptainDuel"/name for name in ("Host.cs", "DuelWire.cs", "DuelState.cs", "SkirmishRoster.cs", "TeamMatch.cs", "LobbyFrames.cs")]
        sources.append(Path(__file__).with_name("FrontierAdviceProbe.cs"))
        with tempfile.TemporaryDirectory(prefix="frontier-advice-probe-") as temp:
            folder = Path(temp)
            exe = folder/"FrontierAdviceProbe.exe"
            # Exercise the real C# process launch without spending inference on a regression test.
            (folder/"adviser.py").write_text('''import argparse, os
from pathlib import Path
p=argparse.ArgumentParser()
p.add_argument('--match'); p.add_argument('--parent'); p.add_argument('--frontier',action='store_true')
p.add_argument('--team'); p.add_argument('--mode')
a=p.parse_args()
folder=Path(os.environ['CAPTAIN_ADVISER_DIR'])/a.match/('team-'+a.team)
folder.mkdir(parents=True,exist_ok=True)
with (folder/'started.txt').open('a') as marker:
    marker.write(a.mode+'\\n')
''', encoding="utf-8")
            _run([str(framework/"csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/define:MARSHAL_PICKER", "/out:"+str(exe)]
                 + ["/r:"+str(ref) for ref in refs] + [str(source) for source in sources])
            _run([str(exe), str(data)], cwd=folder, timeout=20,
                 env=dict(os.environ, CAPTAIN_ADVISER_DIR=str(folder/"advice")))

    def test_mod_loader_upgrades_complete_2_4_4_install_to_local_default(self):
        if os.name != "nt":
            self.skipTest("Windows Mod Loader upgrade test")
        import shutil
        from Shared.bepinex import get_loader
        from Shared.game import GAME_NAME, MANAGED, find_game, framework_dir
        from Mods.CaptainDuel import setup as captain_setup
        framework = framework_dir()
        if not (framework / "csc.exe").is_file():
            self.skipTest("Windows .NET compiler unavailable")
        real_game = find_game(extra_managed=captain_setup.EXTRA_MANAGED)
        real_data = real_game / (GAME_NAME + "_Data")
        if not (real_data / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")

        modloader_dir = str(ROOT / "ModLoader")
        added_path = modloader_dir not in sys.path
        if added_path:
            sys.path.insert(0, modloader_dir)
        try:
            import manager
            from packages import frontier_lords

            expected_ver = tuple(map(int, captain_setup.PLUGIN_VERSION.split(".")))
            self.assertGreater(expected_ver, (2, 4, 4, 0), "PackageVersion must advance past 2.4.4 to deliver the update")

            with tempfile.TemporaryDirectory(prefix="frontier-upgrade-244-") as temp:
                root = Path(temp)
                game = root / "game"
                profile = root / "profile"
                managed = game / (GAME_NAME + "_Data/Managed")
                managed.mkdir(parents=True)
                (game / (GAME_NAME + ".exe")).write_bytes(b"exe")
                for dll_name in (*MANAGED, *captain_setup.EXTRA_MANAGED):
                    shutil.copyfile(real_data / "Managed" / (dll_name + ".dll"), managed / (dll_name + ".dll"))
                native_dest = game / (GAME_NAME + "_Data/Plugins/x86_64/CrusaderDE.dll")
                native_dest.parent.mkdir(parents=True)
                shutil.copyfile(real_data / "Plugins/x86_64/CrusaderDE.dll", native_dest)

                # Seed a complete 2.4.4.0 installation: BepInEx runtime, all 4 Frontier lords,
                # real 2.4.4.0 PE versioned binaries, and legacy adviser.py / replay.html.
                for (_, rel), payload in get_loader().items():
                    dest = game / rel
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    dest.write_bytes(payload)
                mod = frontier_lords(ROOT / "CustomLords")
                for index, unit in enumerate(mod.units):
                    if unit.area != "lords":
                        continue
                    lord_dir = profile / "CustomLords" / unit.name
                    lord_dir.mkdir(parents=True, exist_ok=True)
                    for name in unit.files:
                        shutil.copyfile(mod.roster[index] / name, lord_dir / name)

                plugin_dir = game / "BepInEx/plugins/CaptainDuel"
                plugin_dir.mkdir(parents=True, exist_ok=True)
                old_dll_src = root / "Old244Dll.cs"
                old_dll_src.write_text(
                    'using System.Reflection;\n'
                    '[assembly: AssemblyFileVersion("2.4.4.0")]\n'
                    'public static class Old244Stub {}\n',
                    encoding="utf-8",
                )
                old_exe_src = root / "Old244Peer.cs"
                old_exe_src.write_text(
                    'using System.Reflection;\n'
                    '[assembly: AssemblyFileVersion("2.4.4.0")]\n'
                    'public static class Old244Peer { public static int Main() { return 0; } }\n',
                    encoding="utf-8",
                )
                _run([str(framework / "csc.exe"), "/nologo", "/utf8output", "/target:library",
                      "/out:" + str(plugin_dir / "CaptainDuel.dll"), str(old_dll_src)])
                _run([str(framework / "csc.exe"), "/nologo", "/utf8output", "/target:exe",
                      "/out:" + str(plugin_dir / "CaptainPeer.exe"), str(old_exe_src)])
                old_adviser = b"# legacy 2.4.4 adviser\n"
                (plugin_dir / "adviser.py").write_bytes(old_adviser)
                (plugin_dir / "replay.html").write_bytes(b"<html>legacy 2.4.4</html>")

                self.assertEqual(manager.file_version(plugin_dir / "CaptainDuel.dll"), (2, 4, 4, 0))
                self.assertEqual(manager.file_version(plugin_dir / "CaptainPeer.exe"), (2, 4, 4, 0))

                install = manager.Installation(game, profile)
                self.assertEqual(install.status(mod), "Update available")
                with mock.patch.object(manager, "require_closed"):
                    install.change(mod, True)

                self.assertEqual(install.status(mod), "Enabled")
                self.assertEqual(manager.file_version(plugin_dir / "CaptainDuel.dll"), expected_ver)
                self.assertEqual(manager.file_version(plugin_dir / "CaptainPeer.exe"), expected_ver)
                self.assertEqual(
                    (plugin_dir / "adviser.py").read_bytes(),
                    (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes(),
                )
                backups = game / ".crusader-mod-loader/frontier-migrations"
                archived_advisers = list(backups.rglob("adviser.py"))
                self.assertEqual(len(archived_advisers), 1)
                self.assertEqual(archived_advisers[0].read_bytes(), old_adviser)
                self.assertEqual(len(list(backups.rglob("CaptainDuel.dll"))), 1)
                self.assertEqual(len(list(backups.rglob("CaptainPeer.exe"))), 1)

                # Load BOTH newly upgraded CaptainPeer.exe and CaptainDuel.dll assemblies and verify
                # their compiled FrontierLords.Rules defaults to "local" when unconfigured and honors "default=both".
                checker_src = root / "CheckUpgradedPeer.cs"
                checker_exe = root / "CheckUpgradedPeer.exe"
                checker_src.write_text(
                    'using System; using System.IO; using System.Reflection;\n'
                    'internal static class CheckUpgradedPeer {\n'
                    '  public static int Main(string[] args) {\n'
                    '    string managedDir = args[0];\n'
                    '    AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {\n'
                    '      string p = Path.Combine(managedDir, new AssemblyName(e.Name).Name + ".dll");\n'
                    '      return File.Exists(p) ? Assembly.LoadFrom(p) : null;\n'
                    '    };\n'
                    '    for (int i = 1; i < args.Length; i++) {\n'
                    '      var asm = Assembly.LoadFrom(args[i]);\n'
                    '      var rulesType = asm.GetType("Crusader.Game.FrontierLords+Rules", true);\n'
                    '      var adviser = rulesType.GetMethod("Adviser", BindingFlags.Public | BindingFlags.Instance);\n'
                    '      string defMode = (string)adviser.Invoke(Activator.CreateInstance(rulesType, new object[] { "" }), new object[] { 1, 2 });\n'
                    '      string optMode = (string)adviser.Invoke(Activator.CreateInstance(rulesType, new object[] { "default=both" }), new object[] { 1, 2 });\n'
                    '      Console.WriteLine(Path.GetFileName(args[i]) + "=" + defMode + "|" + optMode);\n'
                    '      if (defMode != "local" || optMode != "both") return 2;\n'
                    '    }\n'
                    '    return 0;\n'
                    '  }\n'
                    '}\n',
                    encoding="utf-8",
                )
                _run([str(framework / "csc.exe"), "/nologo", "/utf8output", "/platform:x64",
                      "/out:" + str(checker_exe), str(checker_src)])
                checked = subprocess.run(
                    [str(checker_exe), str(managed), str(plugin_dir / "CaptainPeer.exe"), str(plugin_dir / "CaptainDuel.dll")],
                    capture_output=True, text=True, encoding="utf-8", check=True,
                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                )
                self.assertEqual(
                    checked.stdout.strip().splitlines(),
                    ["CaptainPeer.exe=local|both", "CaptainDuel.dll=local|both"],
                )
        finally:
            if added_path and modloader_dir in sys.path:
                sys.path.remove(modloader_dir)

    def test_play_py_defers_adviser_import_when_localappdata_missing(self):
        env = {k: v for k, v in os.environ.items() if k.upper() not in ("LOCALAPPDATA", "CAPTAIN_ADVISER_DIR")}
        help_res = subprocess.run(
            [sys.executable, "-B", str(ROOT / "Mods/PlayerSkirmish/play.py"), "--help"],
            env=env, capture_output=True, text=True, encoding="utf-8", errors="replace",
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        self.assertEqual(help_res.returncode, 0, help_res.stderr)
        self.assertIn("--terra", help_res.stdout)

        probe = subprocess.run(
            [
                sys.executable, "-B", "-c",
                f"import sys; sys.path.insert(0, {str(ROOT)!r}); "
                "from Mods.PlayerSkirmish import play; "
                "assert 'Mods.PlayerSkirmish.adviser' not in sys.modules; "
                "assert play.read_adviser_error(None, 123, 'launch') is None; "
                "assert 'Mods.PlayerSkirmish.adviser' not in sys.modules; "
                "from Mods.PlayerSkirmish import adviser; "
                "assert adviser.ROOT is not None; print('DEFERRED_OK')",
            ],
            env=env, capture_output=True, text=True, encoding="utf-8", errors="replace",
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        self.assertEqual(probe.returncode, 0, probe.stderr)
        self.assertIn("DEFERRED_OK", probe.stdout)

        # Opt-in --terra path propagates the resolved absolute adviser folder across all three processes
        # (play.py -> compiled .NET WarRoom.cs-expression Captain -> real adviser.py) even when LOCALAPPDATA
        # is absent + USERPROFILE is redirected or CAPTAIN_ADVISER_DIR is relative, AND adviser.py handles
        # missing LOCALAPPDATA in find_codex() cleanly when codex.exe is absent from PATH.
        with tempfile.TemporaryDirectory(prefix="play-terra-nolocal-") as tmp:
            from Shared.game import framework_dir
            root = Path(tmp)
            fake_game = root / "game"
            native = fake_game / "Stronghold Crusader Definitive Edition_Data/Plugins/x86_64/CrusaderDE.dll"
            native.parent.mkdir(parents=True, exist_ok=True)
            native.write_bytes(b"fake-native")
            import hashlib
            fake_hash = hashlib.sha256(b"fake-native").hexdigest()

            bin_dir = root / "bin"
            bin_dir.mkdir()
            codex_src = bin_dir / "codex.cs"
            codex_exe = bin_dir / "codex.exe"
            codex_src.write_text(
                'using System; class P { static int Main(string[] a) { '
                'Console.Error.WriteLine("Error: thread already has an active writer"); '
                'return 1; } }\n',
                encoding="utf-8",
            )
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/out:" + str(codex_exe), str(codex_src)])

            state_payload = json.dumps(dict(
                match="PLACEHOLDER", tick=400, seat=1, checkpoint=True, phase="opening",
                posture="balanced", focus="balanced", gold=500, food=40, wood=30, stone=20,
                population=24, housing=32, nearKeep=0, terrain=["." * 64] * 64,
                mapLeft=0, mapTop=0, tileStep=8, buildings=[[1, 40, 100, 100], [2, 40, 300, 300]],
                units=[], walls=[],
            ))
            # Compiled .NET helper reproducing WarRoom.cs:12-13 & 38-47 process handoff verbatim.
            cap_src = root / "FakeCaptain.cs"
            cap_exe = root / "FakeCaptain.exe"
            cap_src.write_text(
                'using System; using System.Diagnostics; using System.IO; using System.Threading;\n'
                'class FakeCaptain {\n'
                '  static int Main(string[] args) {\n'
                '    string matchId = Guid.NewGuid().ToString("N");\n'
                '    string adviserRoot = Environment.GetEnvironmentVariable("CAPTAIN_ADVISER_DIR") ??\n'
                '      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrusaderCaptain", "adviser");\n'
                '    Console.WriteLine("CAPTAIN_ROOT=" + adviserRoot);\n'
                '    Console.Out.Flush();\n'
                '    string folder = Path.Combine(adviserRoot, matchId);\n'
                '    Directory.CreateDirectory(folder);\n'
                '    string script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "adviser.py");\n'
                '    using (var self = Process.GetCurrentProcess())\n'
                '    using (Process.Start(new ProcessStartInfo {\n'
                '      FileName = "py.exe",\n'
                '      Arguments = "-3 -B \\"" + script + "\\" --match " + matchId + " --parent " + self.Id,\n'
                '      WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true\n'
                '    })) {}\n'
                '    long deadline = Environment.TickCount + 10000;\n'
                '    while (!File.Exists(Path.Combine(folder, "listening")) && Environment.TickCount < deadline) Thread.Sleep(50);\n'
                '    string st = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.tpl")).Replace("PLACEHOLDER", matchId);\n'
                '    File.WriteAllText(Path.Combine(folder, "state.json"), st);\n'
                '    Thread.Sleep(15000);\n'
                '    return 0;\n'
                '  }\n'
                '}\n',
                encoding="utf-8",
            )
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/out:" + str(cap_exe), str(cap_src)])

            chat_id = str(uuid.uuid4())
            caller_cwd = root / "caller_dir"
            caller_cwd.mkdir()
            rel_adviser_dir = caller_cwd / "rel_sub/terra_adviser"
            rel_adviser_dir.mkdir(parents=True)
            (rel_adviser_dir / "terra-thread.txt").write_text(chat_id, encoding="ascii")

            fake_home = root / "fake_home"
            fallback_dir = fake_home / "AppData/Local/CrusaderCaptain/adviser"
            fallback_dir.mkdir(parents=True, exist_ok=True)
            (fallback_dir / "terra-thread.txt").write_text(chat_id, encoding="ascii")

            base_env = dict(env, PATH=str(bin_dir) + os.pathsep + env.get("PATH", ""))
            cases = (
                ("home-fallback", dict(base_env, USERPROFILE=str(fake_home), HOME=str(fake_home)), fallback_dir),
                ("relative-override", dict(base_env, CAPTAIN_ADVISER_DIR=r"rel_sub\terra_adviser"), rel_adviser_dir),
            )
            driver = (
                "import shutil, sys\n"
                "from pathlib import Path\n"
                "from unittest import mock\n"
                f"sys.path.insert(0, {str(ROOT)!r})\n"
                "from Mods.PlayerSkirmish import play\n"
                "def fake_compile(data, work):\n"
                f"    dst = work / 'FakeCaptain.exe'\n"
                f"    shutil.copyfile({str(cap_exe)!r}, dst)\n"
                f"    (work / 'state.tpl').write_text({state_payload!r}, encoding='utf-8')\n"
                "    return dst\n"
                f"with mock.patch.object(play, 'NATIVE_SHA256', {fake_hash!r}), \\\n"
                "     mock.patch.object(play, 'compile_captain', side_effect=fake_compile), \\\n"
                f"     mock.patch.object(sys, 'argv', ['play.py', '--game', {str(fake_game)!r}, '--terra']):\n"
                "    rc = play.main()\n"
                "sys.exit(rc)\n"
            )
            for label, case_env, expected_dir in cases:
                res = subprocess.run(
                    [sys.executable, "-B", "-c", driver],
                    cwd=caller_cwd, env=case_env, capture_output=True, text=True, encoding="utf-8", errors="replace",
                    timeout=30, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                )
                self.assertNotEqual(res.returncode, 0, f"{label}: expected fast locked-chat failure, stdout={res.stdout!r}")
                self.assertIn("CAPTAIN_ROOT=" + str(expected_dir.resolve()), res.stdout, label)
                self.assertIn("already has an active writer", res.stderr, f"{label}: {res.stderr}")
                self.assertIn("--allow-fork", res.stderr, f"{label}: {res.stderr}")
                launches = list(expected_dir.glob("*/launch.json"))
                self.assertEqual(len(launches), 1, f"{label}: adviser.py did not use {expected_dir}")

            # When LOCALAPPDATA is unset AND codex.exe is absent from PATH, adviser.py MUST print its normal
            # availability error rather than crashing with KeyError('LOCALAPPDATA') in find_codex().
            no_codex_env = dict(env, CAPTAIN_ADVISER_DIR=str(rel_adviser_dir), USERPROFILE=str(fake_home), HOME=str(fake_home), PATH="")
            no_codex = subprocess.run(
                [sys.executable, "-B", str(ROOT / "Mods/PlayerSkirmish/adviser.py")],
                env=no_codex_env, capture_output=True, text=True, encoding="utf-8", errors="replace",
                timeout=15, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertNotEqual(no_codex.returncode, 0)
            self.assertNotIn("KeyError", no_codex.stderr)
            self.assertIn("Sign in to Codex and add its CLI to PATH", no_codex.stderr)


if __name__ == "__main__":
    unittest.main()
