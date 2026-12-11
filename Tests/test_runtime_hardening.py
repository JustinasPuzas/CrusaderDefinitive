"""Memory-safety, W^X, relocation-plan integrity, and PrivateLobby TCP hardening tests."""
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, find_game

NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def _csc():
    return Path(os.environ.get("WINDIR", "C:/Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"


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


class RuntimeHardeningTest(unittest.TestCase):
    def test_battlefield_workplace_pointer_bounds(self):
        csc = _csc()
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        with tempfile.TemporaryDirectory(prefix="battlefield-bounds-") as temp:
            exe = Path(temp) / "BattlefieldChecks.exe"
            _run([
                str(csc), "/nologo", "/unsafe", "/platform:x64", "/define:TEST_BATTLEFIELD",
                "/out:" + str(exe),
                str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                str(ROOT / "Shared/Battlefield.cs"),
            ])
            _run([str(exe)], timeout=30)

    def test_wide_runtime_integrity_bounds_and_wx(self):
        source = (ROOT / "Mods/LargeMaps/WideRuntime.cs").read_text(encoding="utf-8")
        # W^X static check: VirtualProtect must never use PAGE_EXECUTE_READWRITE (0x40).
        self.assertIn("PatchProtection = 0x04", source)
        self.assertIsNone(re.search(r"VirtualProtect\s*\([^;]*0x40\b", source))

        csc = _csc()
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")

        with tempfile.TemporaryDirectory(prefix="wide-runtime-hardening-") as temp:
            work = Path(temp)
            plans_1600 = []
            plans_3200 = []

            # Extract shipped 1600 plans from ModLoader/resources/Six Keeps Steam 1600.zip if present.
            shipped_zip = ROOT / "ModLoader/resources/Six Keeps Steam 1600.zip"
            if shipped_zip.is_file():
                with zipfile.ZipFile(shipped_zip) as archive:
                    for index, name in enumerate(sorted(archive.namelist())):
                        if name.endswith("wide-runtime.bin") or name.endswith("wide-runtime-alt.bin"):
                            dest = work / f"shipped-1600-{index}.bin"
                            dest.write_bytes(archive.read(name))
                            plans_1600.append(dest)

            # Generate fresh 1600 and 3200 plans when the pinned native DLL is available.
            native = find_game() / (GAME_NAME + "_Data") / "Plugins/x86_64/CrusaderDE.dll"
            if native.is_file():
                lm_dir = str(ROOT / "Mods/LargeMaps")
                if lm_dir not in sys.path:
                    sys.path.insert(0, lm_dir)
                from wide_runtime import ARENA, build_plan
                from wide_path import build_path_plan

                for label, fn in [
                    ("gen-1600-base", lambda p: build_plan(native, p, 1600, ARENA)),
                    ("gen-1600-base-alt", lambda p: build_plan(native, p, 1600, 0x20000000)),
                    ("gen-1600-walls", lambda p: build_path_plan(native, p, 1600, arena=ARENA, wall_placement=True)),
                    ("gen-1600-walls-alt", lambda p: build_path_plan(native, p, 1600, arena=0x20000000, wall_placement=True)),
                    ("gen-1600-nowalls", lambda p: build_path_plan(native, p, 1600, arena=ARENA, wall_placement=False)),
                    ("gen-1600-nowalls-alt", lambda p: build_path_plan(native, p, 1600, arena=0x20000000, wall_placement=False)),
                ]:
                    dest = work / (label + ".bin")
                    fn(dest)
                    plans_1600.append(dest)

                for label, fn in [
                    ("gen-3200-base", lambda p: build_plan(native, p, 3200, ARENA)),
                    ("gen-3200-base-alt", lambda p: build_plan(native, p, 3200, 0x20000000)),
                    ("gen-3200-path", lambda p: build_path_plan(native, p, 3200, arena=ARENA, wall_placement=True)),
                    ("gen-3200-path-alt", lambda p: build_path_plan(native, p, 3200, arena=0x20000000, wall_placement=True)),
                ]:
                    dest = work / (label + ".bin")
                    fn(dest)
                    plans_3200.append(dest)

            # Build and run both 1600 and 3200 configurations.
            for wide3200 in (False, True):
                exe = work / ("WideRuntimeChecks3200.exe" if wide3200 else "WideRuntimeChecks1600.exe")
                defines = ["/define:TEST_WIDERUNTIME"] + (["/define:WIDE3200"] if wide3200 else [])
                _run([
                    str(csc), "/nologo", "/unsafe", "/platform:x64", *defines,
                    "/out:" + str(exe),
                    str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                    str(ROOT / "Mods/LargeMaps/WideRuntime.cs"),
                ])
                accept_plans = plans_3200 if wide3200 else plans_1600
                reject_plans = plans_1600 if wide3200 else plans_3200
                cli_args = ["accept:" + str(p) for p in accept_plans] + ["reject:" + str(p) for p in reject_plans]
                _run([str(exe), *cli_args], timeout=30)

    def test_private_lobby_hardening_and_authenticated_wire(self):
        source = (ROOT / "Mods/CaptainDuel/PrivateLobby.cs").read_text(encoding="utf-8")
        self.assertNotIn("SequenceEqual", source)
        self.assertNotIn("Guid.NewGuid", source)
        self.assertIn("ConstantTimeEquals", source)

        csc = _csc()
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        with tempfile.TemporaryDirectory(prefix="private-lobby-hardening-") as temp:
            exe = Path(temp) / "PrivateLobbyChecks.exe"
            _run([
                str(csc), "/nologo", "/platform:x64", "/define:TEST_PRIVATELOBBY",
                "/out:" + str(exe),
                str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                str(ROOT / "Mods/CaptainDuel/PrivateLobby.cs"),
                str(ROOT / "Mods/CaptainDuel/DuelWire.cs"),
            ])
            _run([str(exe)], timeout=60)


if __name__ == "__main__":
    unittest.main()
