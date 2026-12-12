"""Memory-safety, W^X, relocation-plan integrity, and PrivateLobby TCP hardening tests."""
import argparse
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
        source = (ROOT / "Shared/Battlefield.cs").read_text(encoding="utf-8")
        # Single-capture guard: unsafe pointer arithmetic must use the captured validated local slot.
        self.assertIn("int slot=site.Id;", source)
        self.assertIn("buildings+slot*BuildingStride", source)
        self.assertNotIn("buildings+site.Id*", source)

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

    def test_wide_runtime_bounds_wx_and_shipped_1600_plans(self):
        source = (ROOT / "Mods/LargeMaps/WideMapSections.cs").read_text(encoding="utf-8")
        self.assertIn("PatchProtection = 0x04", source)
        self.assertIsNone(re.search(r"VirtualProtect\s*\([^;]*0x40\b", source))

        csc = _csc()
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")

        shipped_zip = ROOT / "ModLoader/resources/Six Keeps Steam 1600.zip"
        self.assertTrue(shipped_zip.is_file(), "Shipped Six Keeps Steam 1600 archive is missing")

        with tempfile.TemporaryDirectory(prefix="wide-runtime-shipped-") as temp:
            work = Path(temp)
            shipped_1600 = []
            with zipfile.ZipFile(shipped_zip) as archive:
                for index, name in enumerate(sorted(archive.namelist())):
                    if name.endswith("wide-runtime.bin") or name.endswith("wide-runtime-alt.bin"):
                        dest = work / f"shipped-1600-{index}.bin"
                        dest.write_bytes(archive.read(name))
                        shipped_1600.append(dest)
            self.assertEqual(len(shipped_1600), 4)

            # 1600 build: W^X restore/flush seam, ParsePlan bounds, and all 4 shipped 1600 plans accepted.
            exe1600 = work / "WideRuntimeChecks1600.exe"
            _run([
                str(csc), "/nologo", "/unsafe", "/platform:x64", "/define:TEST_WIDERUNTIME",
                "/out:" + str(exe1600),
                str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                str(ROOT / "Mods/LargeMaps/WideRuntime.cs"),
                str(ROOT / "Mods/LargeMaps/WideMapSections.cs"),
            ])
            _run([
                str(exe1600), "require-accepted:4",
                *("accept:" + str(p) for p in shipped_1600),
            ], timeout=30)

            # 3200 build: W^X restore/flush seam, ParsePlan bounds, and all 4 shipped 1600 plans rejected cross-width.
            exe3200 = work / "WideRuntimeChecks3200.exe"
            _run([
                str(csc), "/nologo", "/unsafe", "/platform:x64", "/define:TEST_WIDERUNTIME", "/define:WIDE3200",
                "/out:" + str(exe3200),
                str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                str(ROOT / "Mods/LargeMaps/WideRuntime.cs"),
                str(ROOT / "Mods/LargeMaps/WideMapSections.cs"),
            ])
            _run([
                str(exe3200), "require-rejected:4",
                *("reject:" + str(p) for p in shipped_1600),
            ], timeout=30)

    def test_wide_runtime_generated_1600_and_3200_plans_against_native_dll(self):
        csc = _csc()
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        native = find_game() / (GAME_NAME + "_Data") / "Plugins/x86_64/CrusaderDE.dll"
        if not native.is_file():
            self.skipTest("Crusader DE native DLL unavailable for generated 1600/3200 plan verification")

        lm_dir = str(ROOT / "Mods/LargeMaps")
        if lm_dir not in sys.path:
            sys.path.insert(0, lm_dir)
        from wide_runtime import ARENA, build_plan
        from wide_path import build_path_plan

        with tempfile.TemporaryDirectory(prefix="wide-runtime-generated-") as temp:
            work = Path(temp)
            plans_1600 = []
            plans_3200 = []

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

            for wide3200 in (False, True):
                exe = work / ("WideRuntimeGen3200.exe" if wide3200 else "WideRuntimeGen1600.exe")
                defines = ["/define:TEST_WIDERUNTIME"] + (["/define:WIDE3200"] if wide3200 else [])
                _run([
                    str(csc), "/nologo", "/unsafe", "/platform:x64", *defines,
                    "/out:" + str(exe),
                    str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                    str(ROOT / "Mods/LargeMaps/WideRuntime.cs"),
                    str(ROOT / "Mods/LargeMaps/WideMapSections.cs"),
                ])
                accept_plans = plans_3200 if wide3200 else plans_1600
                reject_plans = plans_1600 if wide3200 else plans_3200
                _run([
                    str(exe),
                    f"require-accepted:{len(accept_plans)}",
                    f"require-rejected:{len(reject_plans)}",
                    *("accept:" + str(p) for p in accept_plans),
                    *("reject:" + str(p) for p in reject_plans),
                ], timeout=30)

    def test_wide_invite_and_bind(self):
        sys.path.insert(0, str(ROOT / "Mods/LargeMaps"))
        try:
            from play_wide import connection
        finally:
            sys.path.pop(0)
        host = argparse.Namespace(host=True, join=None, port=37842, bind="127.0.0.1")
        seat, address, port, key = connection(host)
        self.assertEqual((seat, address, port), (1, "127.0.0.1", 37842))
        self.assertRegex(key, r"^[0-9a-f]{32}$")
        self.assertNotEqual(connection(host)[3], key)
        guest = argparse.Namespace(join=f"{address}/{port}/1600/42/twinwall/{key}")
        self.assertEqual(connection(guest), (2, address, port, key))
        self.assertEqual(guest.landscape, "twinwall")
        for invalid in ("::1", "127.0.0.1\n1234", "example.invalid"):
            guest.join = f"{invalid}/{port}/1600/42/{key}"
            with self.assertRaises(ValueError):
                connection(guest)
        host.bind = "::1"
        with self.assertRaises(ValueError):
            connection(host)

    def test_wide_coop_authenticated_exchange(self):
        csc = _csc()
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        with tempfile.TemporaryDirectory(prefix="wide-coop-") as temp:
            exe = Path(temp) / "WideCoopChecks.exe"
            _run([
                str(csc), "/nologo", "/platform:x64", "/define:TEST_PRIVATELOBBY",
                "/main:WideCoopChecks", "/nowarn:0649", "/out:" + str(exe),
                str(ROOT / "Tests/WideCoopChecks.cs"),
                str(ROOT / "Tests/RuntimeHardeningChecks.cs"),
                str(ROOT / "Mods/LargeMaps/WideCoop.cs"),
                str(ROOT / "Mods/CaptainDuel/PrivateLobby.cs"),
                str(ROOT / "Shared/Online/AuthenticatedLobby.cs"),
                str(ROOT / "Mods/CaptainDuel/DuelWire.cs"),
                str(ROOT / "Shared/Online/OrderBatch.cs"),
            ])
            _run([str(exe), temp], timeout=30)

    def test_private_lobby_hardening_and_authenticated_wire(self):
        source = (ROOT / "Shared/Online/AuthenticatedLobby.cs").read_text(encoding="utf-8")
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
                str(ROOT / "Shared/Online/AuthenticatedLobby.cs"),
                str(ROOT / "Mods/CaptainDuel/DuelWire.cs"),
                str(ROOT / "Shared/Online/OrderBatch.cs"),
            ])
            _run([str(exe)], timeout=60)


if __name__ == "__main__":
    unittest.main()
