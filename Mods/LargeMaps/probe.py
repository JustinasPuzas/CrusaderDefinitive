"""Run the isolated Crusader DE editor and large-map geometry probes."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import shutil

HERE = Path(__file__).resolve().parent
if __name__ == "__main__":
    sys.path.insert(0, str(HERE))  # Embedded Python can omit the script directory.
sys.path.insert(0, str(HERE.parents[1]))
from Shared import headless
from Shared.game import (
    GAME_NAME, MANAGED, NATIVE_SHA256, NO_WINDOW,
    api_sources, emit_output, find_game, framework_dir, hidden_stdio, write_utf8_bootstrap,
)


def wide_environment():
    # The precompiled .NET Framework System.Drawing image can load inside the
    # wide engine's terrain address range. JIT this child process's assemblies.
    return {**os.environ, "COMPLUS_ZapDisable": "1", "CRUSADER_CONSOLE_UTF8": "1"}


def compile_engine(data, work, expanded=False, navigation=False, window=False, width=1600, cache=None,
                   *, slot=None, lockstep=False):
    here = HERE
    sources = ["EditorProbe.cs", "EditorRoundTrip.cs", "TerrainDocument.cs", "NativeMapSession.cs",
               "NativeWidthProbe.cs", "WideSaveProbe.cs", "WideMapSections.cs", "WideMatchProbe.cs",
               "PlacementFootprintProbe.cs"]
    exe = work / "EditorProbe.exe"
    shim, main_flag = write_utf8_bootstrap(work, "EditorProbe", sta=True)
    args = [str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
            main_flag, "/out:" + str(exe)]
    if expanded:
        if navigation:
            from wide_path import build_path_plan as build_plan
        else:
            from wide_runtime import build_plan
        build_plan(data / "Plugins/x86_64/CrusaderDE.dll", work / "wide-runtime.bin", width)
        args.append("/define:WIDE_RUNTIME")
        if width == 3200:
            args.append("/define:WIDE3200")
        sources.extend(["WideRuntime.cs", "WideWallSprites.cs", "WidePathProbe.cs", "GroundOrderProbe.cs", "ResourceBrushProbe.cs"])
    if window:
        args.extend(["/define:WIDE_PLAY", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll",
                     "/r:System.Web.Extensions.dll"])
        sources.extend(["WidePlay.cs", "WideCoop.cs", "CoopCheckpoint.cs",
                        "../CaptainDuel/DuelWire.cs", "../../Shared/Online/AuthenticatedLobby.cs"])
        sources.extend("../FrontierDefences/" + n + ".cs" for n in ("Blueprint", "Courtyard", "CastlePlans", "MatchPlan"))
    args.extend("/r:" + str(data / "Managed" / (name + ".dll")) for name in MANAGED)
    args.extend(str(here / name) for name in sources)
    shared_sources = api_sources(offline=window, online=window)
    args.extend(str(p) for p in shared_sources)
    args.append(str(shim))
    if slot is not None:
        if window or cache is not None:
            raise ValueError("Headless probes cannot share the live Six Keeps build cache.")
        if lockstep:
            args.append("/define:HEADLESS_LOCKSTEP")
        slot.compile(args)
        return exe
    if cache is not None:
        # Give Windows a reusable executable path for each build that hosts LAN games.
        key = hashlib.sha256(f"{width}/{expanded}/{navigation}/{window}".encode())
        for file in [Path(__file__), shim, *(here / name for name in sources), *shared_sources,
                     *(data / "Managed" / (name + ".dll") for name in MANAGED)]:
            key.update(hashlib.sha256(file.read_bytes()).digest())
        cached = cache / key.hexdigest()[:24] / "SixKeeps.exe"
        if cached.is_file():
            return cached
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(args, check=True, creationflags=NO_WINDOW, **stdio)
    if cache is not None:
        cached.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=cached.parent) as stage:
            candidate = Path(stage) / cached.name
            shutil.copyfile(exe, candidate)
            try:
                candidate.rename(cached)
            except FileExistsError:
                pass  # Another player on this PC published the same build first.
        return cached
    return exe


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--build-only", action="store_true", help="Warm the probe cache without loading the engine")
    parser.add_argument("--lockstep", action="store_true", help="Use synchronized start for --match or --native-match")
    parser.add_argument("--seed", type=int, help="Lockstep seed (default 42)")
    parser.add_argument("--fixture-output", type=Path, help="Keep the map and match save in a new research folder after a passing match or keep check.")
    parser.add_argument("--size", type=int, choices=[800, 1600, 3200], action="append", help="Repeat to probe multiple widths.")
    parser.add_argument("--timeout", type=int, default=30, help="Maximum seconds per isolated native call.")
    kinds = parser.add_mutually_exclusive_group()
    kinds.add_argument("--resources", action="store_true", help="Compare native brush footprints and AI resource counts before and after reload.")
    kinds.add_argument("--ground-order", action="store_true", help="Verify each soldier reaches its exact formation tile in the stock and 1600 maps.")
    kinds.add_argument("--relocated", action="store_true", help="Check distant paint, keeps and archers in an isolated expanded editor.")
    kinds.add_argument("--native-match", action="store_true", help="Run the AI skirmish, move four real soldiers using the native ground order, save and reopen the match.")
    kinds.add_argument("--keeps", action="store_true", help="Round-trip six occupied 1600 keeps in a started match, across three processes.")
    kinds.add_argument("--orders", action="store_true", help="Reopen the wide map and verify native move orders for four real archers.")
    kinds.add_argument("--path", action="store_true", help="Verify a native route and every packed direction across x=800, with a blocked control.")
    kinds.add_argument("--combined", action="store_true", help="Bind native terrain lookup and the serializer to the same 1600-wide tiles.")
    kinds.add_argument("--match", action="store_true", help="Require a 2v4 map and match save, six keeps and a real squad crossing; defaults to stock control then 1600.")
    kinds.add_argument("--wide-save", action="store_true", help="Round-trip 1600-wide native tile sections in two isolated processes.")
    kinds.add_argument("--geometry", action="store_true", help="Run the expanded native tile and rotation routines on private storage.")
    kinds.add_argument("--terrain", action="store_true", help="Paint, save and reopen the terrain project and a native editor viewport in separate processes.")
    kinds.add_argument("--native-width", action="store_true", help="Measure stock single-map indexing, save/load and six native skirmish keep positions.")
    args = parser.parse_args()
    if args.lockstep and not (args.match or args.native_match):
        parser.error("--lockstep requires --match or --native-match.")
    if args.seed is not None and (not args.lockstep or not -2147483648 <= args.seed <= 2147483647):
        parser.error("--seed requires --lockstep and a signed 32-bit value.")
    if args.fixture_output:
        headless.on_d(args.fixture_output)
    if args.native_match and args.size and args.size not in ([1600], [3200]):
        parser.error("--native-match accepts one expanded width at a time.")
    if args.fixture_output and (not (args.keeps or args.match or args.native_match) or args.fixture_output.exists()):
        parser.error("--fixture-output needs a new folder and either --keeps or --match.")
    if (args.resources or args.ground_order) and 3200 in (args.size or []):
        parser.error("This stock comparison uses the 800 and 1600 fixtures.")
    if args.match and 3200 in (args.size or []) and args.size != [3200]:
        parser.error("Run the 3200 fixture separately so it uses the matching runtime.")
    if args.wide_save and 800 in (args.size or []):
        parser.error("Choose 1600 or 3200 for expanded save sections.")
    if (args.combined or args.path or args.orders or args.keeps) and args.size:
        parser.error("This runtime check uses 1600.")
    if os.name != "nt":
        parser.error("This probe requires 64-bit Windows and the installed game.")
    if not 1 <= args.timeout <= 120:
        parser.error("Use a timeout between 1 and 120 seconds.")
    if args.terrain and 800 in (args.size or []):
        parser.error("Terrain projects have width 1600 or 3200.")
    data = (args.game or find_game()).resolve() / (GAME_NAME + "_Data")
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        parser.error("Native DLL differs from the supported DE 2.8.2 build.")
    source = Path(__file__).with_name("EditorProbe.cs")
    failed = False
    with headless.temporary_slot() as slot:
        work = slot.work
        slot.env["COMPLUS_ZapDisable"] = "1"
        if args.geometry:
            slot.env.update(PYTHONUTF8="1", PYTHONIOENCODING="utf-8")
        if args.seed is not None:
            (work / "seed.txt").write_text(str(args.seed), encoding="ascii")
        exe = work / "EditorProbe.exe"
        if not args.geometry:
            navigation = args.path or args.match or args.orders or args.keeps or args.native_match or args.ground_order or args.resources
            width = 3200 if (args.native_match or args.match) and args.size==[3200] else 1600
            exe = compile_engine(data, work, args.relocated or args.combined or navigation, navigation,
                                 width=width, slot=slot, lockstep=args.lockstep)
        if args.build_only:
            return 0
        cases = args.size or [800, 1600, 3200]
        if args.relocated:
            cases = ["relocated"]
        if args.match:
            cases = [f"match-{width}-{phase}" for width in (args.size or [800, 1600])
                     for phase in ("write", "march", "resume")]
        if args.ground_order:
            cases = [f"ground-order-{width}-{phase}" for width in (args.size or [800,1600])
                     for phase in ("write","march","reload")]
        if args.resources:
            cases = [f"resource-brush-{width}-{phase}" for width in (args.size or [800,1600])
                     for phase in ("paint","editor","play","saved")]
        if args.wide_save:
            cases = [f"sections-{width}-{phase}" for width in (args.size or [1600]) for phase in ("write","read")]
        if args.combined:
            cases = ["combined-write", "combined-read"]
        if args.path:
            cases = ["path"]
        if args.orders:
            cases = ["match-1600-write","match-1600-order"]
        if args.keeps:
            cases = ["match-1600-write","match-1600-keeps","match-1600-reload-keeps"]
        if args.native_match:
            cases = [f"match-{width}-{phase}" for phase in ("write","native","resume")]
        if args.native_width:
            cases = [f"width-{width}" for width in cases]
        if args.terrain:
            cases = [f"terrain-{phase}-{width}" for width in (args.size or [1600,3200])
                     for phase in ("write", "project", "native-load")]
        for size in cases:
            if args.geometry:
                command = [sys.executable, "-X", "utf8", "-B", str(source.with_name("geometry.py").resolve()), str(native), str(size)]
                print(f"\nNative tile geometry, requested size {size}", flush=True)
            else:
                command = [str(exe), str(data), str(work), str(size)]
                print(f"\nEditor probe: {size}", flush=True)
            try:
                result = slot.run(command, timeout=args.timeout)
                emit_output(result.stdout, sys.stdout)
                emit_output(result.stderr, sys.stderr)
                print(f"Process exit code {result.returncode} (0x{result.returncode & 0xffffffff:08X})")
                failed |= result.returncode != 0
            except subprocess.TimeoutExpired:
                print(f"Probe exceeded {args.timeout} seconds. Child process terminated.")
                failed = True
            if (args.terrain or args.wide_save or args.match or args.combined or args.orders or args.keeps or args.native_match or args.ground_order or args.resources) and failed:
                break
        if args.fixture_output and not failed:
            args.fixture_output.mkdir(parents=True)
            for name in ("six-keeps.map","six-keeps.sav"):
                shutil.copyfile(work / name,args.fixture_output / name)
    return int(failed)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        sys.exit(str(error))
