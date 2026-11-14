"""Run the isolated Crusader DE editor and large-map geometry probes."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, find_game, framework_dir


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--size", type=int, choices=[800, 1600, 3200], action="append", help="Repeat to probe multiple widths.")
    parser.add_argument("--timeout", type=int, default=30, help="Maximum seconds per isolated native call.")
    kinds = parser.add_mutually_exclusive_group()
    kinds.add_argument("--geometry", action="store_true", help="Run the expanded native tile and rotation routines on private storage.")
    kinds.add_argument("--terrain", action="store_true", help="Paint, save and reopen the terrain project and a native editor viewport in separate processes.")
    kinds.add_argument("--native-width", action="store_true", help="Measure stock single-map indexing, save/load and six native skirmish keep positions.")
    kinds.add_argument("--relocated", action="store_true", help="Run the experimental 1600 relocation in a disposable engine process.")
    kinds.add_argument("--ground-order", action="store_true", help="Right-click four selected archers across the center and reload their exact formation. Defaults to stock 800 and experimental 1600.")
    kinds.add_argument("--resources", action="store_true", help="Paint, inspect and reload native tree, quarry and iron brushes at six keeps and two distant sites.")
    args = parser.parse_args()
    if args.relocated and args.size not in (None, [1600]):
        parser.error("The relocation experiment currently targets 1600.")
    if (args.ground_order or args.resources) and 3200 in (args.size or []):
        parser.error("The skirmish probe supports widths 800 and 1600.")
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
    compiler = framework_dir() / "csc.exe"
    source = Path(__file__).with_name("EditorProbe.cs")
    failed = False
    with tempfile.TemporaryDirectory(prefix="crusader-large-map-probe-") as temporary:
        work = Path(temporary)
        exe = work / "EditorProbe.exe"
        refs = [data / "Managed" / (name + ".dll") for name in MANAGED]
        if not args.geometry:
            ground_support = []
            if args.ground_order or args.resources:
                ground_support = ["/define:WIDE_RUNTIME", str(source.with_name("GroundOrderProbe.cs")),
                                  str(source.with_name("WideMapSections.cs")), str(source.with_name("ResourceBrushProbe.cs"))]
            subprocess.run([str(compiler), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)] +
                           ground_support +
                           ["/r:" + str(ref) for ref in refs] +
                           [str(source.with_name(n)) for n in ("EditorProbe.cs", "EditorRoundTrip.cs", "TerrainDocument.cs", "NativeMapSession.cs", "NativeWidthProbe.cs", "WideRuntime.cs")] +
                           [str(p) for p in api_sources()], check=True)
        cases = args.size or [800, 1600, 3200]
        if args.ground_order or args.resources:
            widths = args.size or [800, 1600]
            if 1600 in widths:
                from wide_path import build_path_plan
                build_path_plan(native, work / "wide-runtime.bin")
            phases = ("paint", "editor", "play", "saved") if args.resources else ("write", "march", "reload")
            scenario = "resource-brush" if args.resources else "ground-order"
            cases = [f"{scenario}-{width}-{phase}" for width in widths for phase in phases]
        if args.relocated:
            from wide_runtime import build_plan
            build_plan(native, work / "wide-runtime.bin")
            cases = ["relocated-1600"]
        if args.native_width:
            cases = [f"width-{width}" for width in cases]
        if args.terrain:
            cases = [f"terrain-{phase}-{width}" for width in (args.size or [1600,3200])
                     for phase in ("write", "project", "native-load")]
        for size in cases:
            if args.geometry:
                command = [sys.executable, "-B", str(source.with_name("geometry.py").resolve()), str(native), str(size)]
                print(f"\nNative tile geometry, requested size {size}", flush=True)
            else:
                command = [str(exe), str(data), str(work), str(size)]
                print(f"\nEditor probe: {size}", flush=True)
            try:
                result = subprocess.run(command, cwd=work,
                                        capture_output=True, text=True, timeout=args.timeout)
                print(result.stdout, end="")
                print(result.stderr, end="", file=sys.stderr)
                print(f"Process exit code {result.returncode} (0x{result.returncode & 0xffffffff:08X})")
                failed |= result.returncode != 0
            except subprocess.TimeoutExpired:
                print(f"Probe exceeded {args.timeout} seconds. Child process terminated.")
                failed = True
            if (args.terrain or args.ground_order or args.resources) and failed:
                break
    return int(failed)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
