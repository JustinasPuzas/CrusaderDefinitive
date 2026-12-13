"""Run the Captain against one to three allied lords with the installed DE engine."""
import argparse
from contextlib import nullcontext
import hashlib
import hmac
import os
from pathlib import Path
import posixpath
import re
import subprocess
import shutil
import sys
import tempfile
import time
import uuid

_HOST_PATH = type(Path())
HERE = _HOST_PATH(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from Shared import headless
from Shared.game import (
    ROOT, GAME_NAME, MANAGED, NATIVE_SHA256, NO_WINDOW,
    api_sources, emit_output, find_game, framework_dir, game_data_dir,
    hidden_stdio, resolve_executable, write_utf8_bootstrap,
)


_SHA256_HEX_RE = re.compile(r"^[0-9a-f]{64}$")


def build_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=_HOST_PATH, help="Game installation folder (auto-detected by default)")
    parser.add_argument("--ticks", type=int, default=160000, help="Simulation time limit (default 160000)")
    parser.add_argument("--seed", type=int, default=1234)
    parser.add_argument("--headless", action="store_true", help="Isolate a concurrent benchmark on D:")
    parser.add_argument("--lockstep", action="store_true", help="Use synchronized start with --seed (implies --headless)")
    parser.add_argument("--build-only", action="store_true", help="Warm the headless build cache without starting a match")
    parser.add_argument("--prebuilt-exe", type=_HOST_PATH, default=None,
                        help="Run a prebuilt Windows x64 executable (e.g. Captain.exe) without compiling via csc.exe")
    parser.add_argument("--exe-sha256", type=str, default=None,
                        help="Expected 64-character SHA-256 hex digest for --prebuilt-exe (fails closed on mismatch)")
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
    parser.add_argument("--report", type=_HOST_PATH, help="Save the match events and final score as JSON")
    parser.add_argument("--replay", type=_HOST_PATH, help="Save a self-contained, playable HTML battle map")
    parser.add_argument("--open-replay", action="store_true", help="Open the saved replay in the default browser")
    parser.add_argument("--interactive", action="store_true", help="Pause the simulation for player commands in the terminal")
    return parser


def _expand_path(raw):
    text = os.fspath(raw).strip() if raw is not None else ""
    if not text:
        raise ValueError("Path argument must not be empty.")
    if os.name != "nt" and (text == "~" or text.startswith("~/")):
        home = os.environ.get("HOME", "").strip()
        if home:
            return _HOST_PATH(home if text == "~" else posixpath.join(home, text[2:]))
    return _HOST_PATH(text).expanduser()


def compute_file_sha256(path):
    """Return the lowercase 64-character SHA-256 hex digest of a file."""
    digest = hashlib.sha256()
    with _HOST_PATH(path).open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def normalize_sha256(hex_digest):
    """Validate and normalize a 64-character SHA-256 hex digest."""
    if not isinstance(hex_digest, str):
        raise ValueError("SHA-256 digest must be a 64-character hex string.")
    normalized = hex_digest.strip().lower()
    if not _SHA256_HEX_RE.fullmatch(normalized):
        raise ValueError(
            f"Invalid SHA-256 digest {hex_digest!r}; expected exactly 64 hexadecimal characters."
        )
    return normalized


def _read_verified_prebuilt_exe(prebuilt_path, expected_sha256=None):
    expected = normalize_sha256(expected_sha256) if expected_sha256 is not None else None
    resolved = _expand_path(prebuilt_path)
    if not resolved.is_file():
        raise FileNotFoundError(f"Prebuilt executable not found: {prebuilt_path}")
    raw_bytes = resolved.read_bytes()
    actual = hashlib.sha256(raw_bytes).hexdigest()
    if expected is not None and not hmac.compare_digest(actual, expected):
        raise ValueError(
            f"SHA-256 mismatch for prebuilt executable {resolved}: expected {expected}, got {actual}."
        )
    return resolved.resolve(), raw_bytes, actual


def verify_prebuilt_exe(prebuilt_path, expected_sha256=None):
    """Verify that a prebuilt executable exists and matches expected_sha256 when provided."""
    resolved, _raw_bytes, _actual = _read_verified_prebuilt_exe(prebuilt_path, expected_sha256)
    return resolved


def _resolve_data_dir(game):
    base = _expand_path(game).resolve()
    nested = base / (GAME_NAME + "_Data")
    if nested.is_dir():
        return nested
    if (base / "Plugins/x86_64/CrusaderDE.dll").is_file() or game_data_dir(base) == base:
        return base
    return nested


def format_wine_path_arg(value):
    """Route a path argument through Shared/headless.py:to_wine_path() on POSIX; preserve Windows verbatim."""
    if value is None:
        return ""
    text = os.fspath(value)
    if not text:
        return ""
    if os.name == "nt":
        return str(value)
    return headless.to_wine_path(value)


def translate_wine_path_args(*, data=None, work=None, log=None, castle=None, lord=None):
    """Translate engine path arguments (data, work, log, castle, lord) for Wine on POSIX."""
    return {
        "data": format_wine_path_arg(data),
        "work": format_wine_path_arg(work),
        "log": format_wine_path_arg(log),
        "castle": format_wine_path_arg(castle),
        "lord": format_wine_path_arg(lord),
    }


def read_adviser_error(adviser_root, parent_pid, launch_id):
    if adviser_root is None or not launch_id:
        return None
    try:
        if not adviser_root.is_dir():
            return None
    except OSError:
        return None
    from Mods.PlayerSkirmish.adviser import _format_foreground_locked_chat, _read_json_dict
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
                        payload = dict(payload, error=_format_foreground_locked_chat(error, allow_fork_requested=True))
            if type(parent) is int and parent == parent_pid and launch == launch_id:
                return payload
    return None


def compile_captain(data, work, *, slot=None):
    framework = framework_dir()
    exe = work / "Captain.exe"
    refs = [framework / "System.Web.Extensions.dll"]
    refs += [data / "Managed" / (name + ".dll") for name in MANAGED]
    shim, main_flag = write_utf8_bootstrap(work, "Program")
    cmd = [
        str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64", "/optimize+",
        main_flag, "/out:" + str(exe),
    ]
    cmd.extend("/r:" + str(p) for p in refs)
    cmd.extend(str(p) for p in api_sources(offline=True))
    cmd.extend(str(p) for p in sorted(HERE.glob("*.cs")))
    cmd.append(str(shim))
    if slot is not None:
        slot.compile(cmd)
    else:
        with hidden_stdio(encoding="utf-8") as stdio:
            subprocess.run(cmd, check=True, creationflags=NO_WINDOW, **stdio)
    return exe


def run_match(command, cwd, env, interactive, adviser_root=None):
    launch_id = uuid.uuid4().hex
    launch_env = dict(os.environ if env is None else env)
    launch_env["CAPTAIN_LAUNCH_ID"] = launch_id
    if adviser_root is not None:
        adviser_root = _HOST_PATH(adviser_root).resolve()
        launch_env["CAPTAIN_ADVISER_DIR"] = str(adviser_root)
    if interactive:
        launch_env.pop("CRUSADER_CONSOLE_UTF8", None)
    else:
        launch_env["CRUSADER_CONSOLE_UTF8"] = "1"
    wine_prefix = None
    wineloader = None
    if os.name != "nt" and headless._is_wine_command(command):
        wine_prefix = headless.verify_wine_prefix(launch_env.get("WINEPREFIX"))
        wineloader = headless.resolve_wineloader(launch_env)
        launch_env["WINEPREFIX"] = wine_prefix
        if launch_env.get("WINELOADER", "").strip() or "/" in wineloader or os.path.sep in wineloader:
            launch_env["WINELOADER"] = wineloader
        else:
            launch_env.pop("WINELOADER", None)
        launch_env.update(
            DISPLAY="",
            WAYLAND_DISPLAY="",
            WINEDEBUG="-all",
            WINEDLLOVERRIDES=headless.WINE_DLL_OVERRIDES,
            LC_ALL="C.UTF-8",
        )
        for temp_key in ("TEMP", "TMP"):
            temp_val = launch_env.get(temp_key, "").strip()
            if temp_val:
                launch_env[temp_key] = headless.to_wine_path(temp_val)
        if adviser_root is not None:
            launch_env["CAPTAIN_ADVISER_DIR"] = headless.to_wine_path(adviser_root)
        exe = os.fspath(command[0]) if isinstance(command[0], os.PathLike) else str(command[0])
        command = [wineloader, exe, *(headless._translate_wine_arg(arg, cwd) for arg in command[1:])]
    with (nullcontext({}) if interactive else hidden_stdio(encoding="utf-8")) as stdio:
        if adviser_root is None:
            if not interactive:
                with headless.hidden_process(
                    command, cwd=cwd, env=launch_env,
                    wine_prefix=wine_prefix, wineloader=wineloader, **stdio
                ) as child:
                    return child.wait()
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
    isolated = args.headless or args.lockstep or args.build_only
    if isolated and (args.interactive or args.terra or args.open_replay):
        parser.error("Headless runs cannot use interactive input, live advice or a browser.")
    if isolated:
        for path in (args.report, args.replay):
            if path:
                headless.on_d(path)
    if not 0<=args.peace_minutes<=60:
        parser.error("Peacetime must be between 0 and 60 game minutes.")
    if args.ticks < 1 or not -2147483648 <= args.seed <= 2147483647 or args.ticks > 2147483646:
        parser.error("Use a positive 32-bit tick limit and a signed 32-bit seed.")
    if args.open_replay and not args.replay:
        parser.error("--open-replay requires --replay")
    if args.exe_sha256 is not None and args.prebuilt_exe is None:
        parser.error("--exe-sha256 requires --prebuilt-exe.")
    if args.report and args.replay and args.report.resolve() == args.replay.resolve():
        parser.error("Use separate files for the JSON report and the HTML replay.")
    prebuilt_verified = (
        _read_verified_prebuilt_exe(args.prebuilt_exe, args.exe_sha256)
        if args.prebuilt_exe is not None
        else None
    )
    data = _resolve_data_dir(args.game or find_game())
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if not native.is_file():
        parser.error("Game files not found. Pass --game with the installation folder.")
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        parser.error("This game build has different native data layouts. This controller supports DE 2.8.2.")
    context = headless.temporary_slot() if isolated else tempfile.TemporaryDirectory(prefix="warden-skirmish-")
    with context as tmp:
        work = tmp.work if isolated else _HOST_PATH(tmp)
        if prebuilt_verified is not None:
            prebuilt_src, prebuilt_bytes, _prebuilt_sha = prebuilt_verified
            exe = work / prebuilt_src.name
            exe.write_bytes(prebuilt_bytes)
        else:
            exe = resolve_executable(
                prebuilt=None,
                compile_fn=lambda: compile_captain(data, work, slot=tmp) if isolated else compile_captain(data, work),
            )
        if args.build_only:
            return 0
        opponents = [("The Iron Warden", "Iron Gate"), ("The Kestrel", "Falcon Roost"), ("The Sapper", "Breach Yard")]
        for lord, castle in opponents[:args.opponents]:
            source = ROOT / "CustomLords/Hard Lords" / lord
            for name in [lord + ".lordjson", castle + ".aivjson"]:
                shutil.copyfile(source / name, work / name)
        environment = tmp.env if isolated else os.environ.copy()
        environment.pop("CAPTAIN_ADVISER_ALLOW_FORK", None)
        if os.name != "nt":
            environment["LC_ALL"] = "C.UTF-8"
        if args.allow_fork:
            environment["CAPTAIN_ADVISER_ALLOW_FORK"] = "1"
        if args.frontier:
            environment["FRONTIER_TEAM_RULES"] = "default=terra" if args.terra else "default=local"
        adviser_root = None
        if args.terra:
            from Mods.PlayerSkirmish.adviser import _default_adviser_root
            adviser_root = _default_adviser_root().resolve()
            environment["CAPTAIN_ADVISER_DIR"] = str(adviser_root)
            if not args.frontier and not (adviser_root/"terra-thread.txt").is_file():
                parser.error("Configure the Terra strategy chat before using --terra.")
            shutil.copy2(HERE/"adviser.py",work/"adviser.py")
        log = work / "match.json"
        path_args = translate_wine_path_args(
            data=data,
            work=work,
            log=log if args.report or args.replay else "",
        )
        command = [str(exe), path_args["data"], path_args["work"], str(args.ticks), str(args.seed),
                   path_args["log"], str(bool(args.replay)), str(args.interactive),
                   str(args.opponents), str(args.terra), str(args.war_chest), str(args.peace_minutes),
                   args.map, str(not args.build_from_scratch), args.frontier or "", str(args.lockstep)]
        if isolated:
            run = tmp.run(command, timeout=900)
            emit_output(run.stdout or "", sys.stdout)
            emit_output(run.stderr or "", sys.stderr)
            returncode = run.returncode
        else:
            returncode = run_match(command, cwd=work, env=environment, interactive=args.interactive,
                                   adviser_root=adviser_root)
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
        code = main()
        # CPython expects a signed int even when Windows returns an unsigned DWORD.
        sys.exit(code if code < 2**31 else code - 2**32)
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        sys.exit(str(error))
