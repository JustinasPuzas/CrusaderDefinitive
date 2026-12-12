"""Run the Captain against one to three allied lords with the installed DE engine."""
import argparse
from contextlib import contextmanager, nullcontext
import hashlib
import json
import os
from pathlib import Path
import subprocess
import shutil
import sys
import tempfile
import time
import uuid

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from Shared.game import (
    ROOT, GAME_NAME, MANAGED, NATIVE_SHA256, NO_WINDOW,
    api_sources, emit_output, find_game, framework_dir, hidden_stdio, write_utf8_bootstrap,
)


def build_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, help="Game installation folder (auto-detected by default)")
    parser.add_argument("--ticks", type=int, default=160000, help="Simulation time limit (default 160000)")
    parser.add_argument("--seed", type=int, default=1234)
    parser.add_argument("--opponents", type=int, choices=(1,2,3), default=1,
                        help="Face the Iron Warden, then add the Kestrel and the Sapper as his allies")
    parser.add_argument("--frontier", choices=("The Salt Widow", "The Copper Rider", "The Bellfounder", "The Orchard Keeper"),
                        help="Play this Frontier controller in the benchmark")
    parser.add_argument("--terra", action="store_true", help="Wait for live Terra advice at strategic checkpoints")
    parser.add_argument("--allow-fork", action="store_true",
                        help="Allow legacy --terra adviser to fork a locked Codex chat into a separate live thread")
    parser.add_argument("--war-chest",action="store_true",help="Use the equal 10,000-gold starting preset for every seat")
    parser.add_argument("--peace-minutes",type=int,default=0,metavar="0..60",help="Minutes on the native multiplayer peace timer (0 to 60)")
    parser.add_argument("--map",choices=("Border Patrol","Crater Lake"),default="Border Patrol")
    parser.add_argument("--build-from-scratch",action="store_true",help="Have enemy lords construct their castles during the match")
    parser.add_argument("--report", type=Path, help="Save the match events and final score as JSON")
    parser.add_argument("--replay", type=Path, help="Save a self-contained, playable HTML battle map")
    parser.add_argument("--open-replay", action="store_true", help="Open the saved replay in the default browser")
    parser.add_argument("--interactive", action="store_true", help="Pause the simulation for player commands in the terminal")
    return parser


_MAX_DIAGNOSTIC_BYTES = 65536


@contextmanager
def _open_shared_read(path):
    if os.name == "nt":
        import ctypes
        import msvcrt
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.CreateFileW.argtypes = [
            ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
            ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
        ]
        kernel32.CreateFileW.restype = ctypes.c_void_p
        kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
        kernel32.CloseHandle.restype = ctypes.c_int
        handle = kernel32.CreateFileW(
            os.fspath(path), 0x80000000, 0x00000007, None, 3, 0x00000080, None,
        )
        if not handle or handle == ctypes.c_void_p(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            fd = msvcrt.open_osfhandle(handle, os.O_RDONLY)
        except OSError:
            kernel32.CloseHandle(handle)
            raise
        try:
            stream = os.fdopen(fd, "rb")
        except OSError:
            os.close(fd)
            raise
        with stream:
            yield stream
        return
    with path.open("rb") as stream:
        yield stream


def _read_json_dict(path):
    try:
        with _open_shared_read(path) as handle:
            raw = handle.read(_MAX_DIAGNOSTIC_BYTES + 1)
        if len(raw) > _MAX_DIAGNOSTIC_BYTES:
            return None
        payload = json.loads(raw.decode("utf-8-sig"))
    except (OSError, UnicodeError, ValueError, RecursionError):
        return None
    return payload if isinstance(payload, dict) else None


_FG_GENERIC_HEADER = (
    "An already-running foreground Terra adviser (Start Terra Adviser.cmd) owns the adviser lock "
    "and uses its own startup flags."
)
_FG_OVERRIDE_HEADER = (
    "An already-running foreground Terra adviser (Start Terra Adviser.cmd) owns the adviser lock "
    "and was started without --allow-fork, so this match's --allow-fork flag cannot override it."
)
_FG_RESTART_CMD = '& ".\\Start Terra Adviser.cmd" --allow-fork'
_FG_PLAY_CMD = "py -3 -B .\\Mods\\PlayerSkirmish\\play.py --terra --allow-fork"


def _note_foreground_allow_fork_override(message):
    if "cannot override" in message:
        return message
    if _FG_GENERIC_HEADER in message:
        return message.replace(_FG_GENERIC_HEADER, _FG_OVERRIDE_HEADER, 1)
    if _FG_RESTART_CMD in message and _FG_PLAY_CMD in message:
        return message + "\n" + _FG_OVERRIDE_HEADER
    return (
        message
        + "\n" + _FG_OVERRIDE_HEADER
        + "\nRestart the foreground adviser in PowerShell:\n"
        + _FG_RESTART_CMD
        + "\nOr close it and launch this match in PowerShell:\n"
        + _FG_PLAY_CMD
    )


def read_adviser_error(adviser_root, parent_pid, launch_id):
    if adviser_root is None or not launch_id:
        return None
    try:
        if not adviser_root.is_dir():
            return None
    except OSError:
        return None
    for pattern in ("*/error.json", "*/team-*/error.json"):
        for path in adviser_root.glob(pattern):
            payload = _read_json_dict(path)
            if payload is None:
                continue
            error = payload.get("error")
            kind = payload.get("kind")
            if not (isinstance(error, str) and error.strip() and isinstance(kind, str)):
                continue
            parent = payload.get("parent")
            launch = payload.get("launch")
            if parent is None and launch is None:
                err_match = payload.get("match")
                meta = _read_json_dict(path.parent / "launch.json") if isinstance(err_match, str) and err_match.strip() else None
                if meta is not None and meta.get("match") == err_match:
                    parent = meta.get("parent")
                    launch = meta.get("launch")
                    if kind == "locked_chat" and payload.get("foreground") is True and meta.get("allowFork") is True:
                        payload = dict(payload, error=_note_foreground_allow_fork_override(error))
            if type(parent) is int and parent == parent_pid and launch == launch_id:
                return payload
    return None


def compile_captain(data, work):
    framework = framework_dir()
    exe = work / "Captain.exe"
    refs = [framework / "System.Web.Extensions.dll"]
    refs += [data / "Managed" / (name + ".dll") for name in MANAGED]
    shim, main_flag = write_utf8_bootstrap(work, "Program")
    cmd = [
        str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64", "/optimize+",
        main_flag, "/out:" + str(exe),
    ]
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(
            cmd + ["/r:" + str(p) for p in refs]
            + [str(p) for p in api_sources(offline=True)]
            + [str(p) for p in sorted(HERE.glob("*.cs"))]
            + [str(shim)],
            check=True, creationflags=NO_WINDOW, **stdio,
        )
    return exe


def run_match(command, cwd, env, interactive, adviser_root=None):
    launch_id = uuid.uuid4().hex
    launch_env = dict(os.environ if env is None else env)
    launch_env["CAPTAIN_LAUNCH_ID"] = launch_id
    if interactive:
        launch_env.pop("CRUSADER_CONSOLE_UTF8", None)
    else:
        launch_env["CRUSADER_CONSOLE_UTF8"] = "1"
    with (nullcontext({}) if interactive else hidden_stdio(encoding="utf-8")) as stdio:
        if adviser_root is None:
            return subprocess.run(
                command, cwd=cwd, env=launch_env,
                creationflags=0 if interactive else NO_WINDOW,
                **stdio,
            ).returncode
        proc = subprocess.Popen(
            command, cwd=cwd, env=launch_env,
            creationflags=0 if interactive else NO_WINDOW,
            **stdio,
        )
        reported = None
        try:
            while proc.poll() is None:
                err = read_adviser_error(adviser_root, proc.pid, launch_id)
                if err and err.get("kind") == "locked_chat":
                    reported = err["error"]
                    proc.terminate()
                    try:
                        proc.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        proc.kill()
                        proc.wait()
                    break
                time.sleep(0.2)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait()
    if reported is None:
        err = read_adviser_error(adviser_root, proc.pid, launch_id)
        if err and proc.returncode:
            reported = err["error"]
    if reported:
        emit_output(reported, sys.stderr, end="\n", flush=True)
        return proc.returncode or 1
    return proc.returncode


def main():
    parser = build_parser()
    args = parser.parse_args()
    if not 0<=args.peace_minutes<=60:
        parser.error("Peacetime must be between 0 and 60 game minutes.")
    if args.ticks < 1 or not -2147483648 <= args.seed <= 2147483647 or args.ticks > 2147483646:
        parser.error("Use a positive 32-bit tick limit and a signed 32-bit seed.")
    if args.open_replay and not args.replay:
        parser.error("--open-replay requires --replay")
    if args.report and args.replay and args.report.resolve() == args.replay.resolve():
        parser.error("Use separate files for the JSON report and the HTML replay.")
    data = (args.game or find_game()).resolve() / (GAME_NAME + "_Data")
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if not native.is_file():
        parser.error("Game files not found. Pass --game with the installation folder.")
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        parser.error("This game build has different native data layouts. This controller supports DE 2.8.2.")
    with tempfile.TemporaryDirectory(prefix="warden-skirmish-") as tmp:
        work = Path(tmp)
        exe = compile_captain(data, work)
        opponents = [("The Iron Warden", "Iron Gate"), ("The Kestrel", "Falcon Roost"), ("The Sapper", "Breach Yard")]
        for lord, castle in opponents[:args.opponents]:
            source = ROOT / "CustomLords/Hard Lords" / lord
            for name in [lord + ".lordjson", castle + ".aivjson"]:
                shutil.copyfile(source / name, work / name)
        environment = os.environ.copy()
        environment.pop("CAPTAIN_ADVISER_ALLOW_FORK", None)
        if args.allow_fork:
            environment["CAPTAIN_ADVISER_ALLOW_FORK"] = "1"
        if args.frontier:
            environment["FRONTIER_TEAM_RULES"] = "default=terra" if args.terra else "default=local"
        adviser_root = None
        if args.terra:
            adviser_root = Path(os.environ.get("CAPTAIN_ADVISER_DIR") or Path(os.environ["LOCALAPPDATA"])/"CrusaderCaptain/adviser")
            if not args.frontier and not (adviser_root/"terra-thread.txt").is_file():
                parser.error("Configure the Terra strategy chat before using --terra.")
            shutil.copy2(HERE/"adviser.py",work/"adviser.py")
        log = work / "match.json"
        returncode = run_match(
            [str(exe), str(data), str(work), str(args.ticks), str(args.seed),
             str(log) if args.report or args.replay else "", str(bool(args.replay)), str(args.interactive),
             str(args.opponents),str(args.terra),str(args.war_chest),str(args.peace_minutes),
             args.map,str(not args.build_from_scratch),args.frontier or ""],
            cwd=work, env=environment, interactive=args.interactive, adviser_root=adviser_root,
        )
        if returncode:
            return returncode
        if args.report:
            args.report.write_bytes(log.read_bytes())
        if args.replay:
            template = (HERE / "replay.html").read_text(encoding="utf-8")
            payload = log.read_text(encoding="utf-8-sig").replace("<", "\\u003c")
            args.replay.write_text(template.replace("__MATCH_DATA__", payload), encoding="utf-8")
            print("Replay saved to", args.replay.resolve())
            if args.open_replay:
                os.startfile(args.replay.resolve())
        return 0

if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
