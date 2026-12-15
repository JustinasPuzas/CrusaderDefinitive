"""Pure C# 5 EconomyPolicy.Manufacturing lot-5 models (3-way Fear, Manhattan<=40 Religion, 4-way Ale, all 9 chains, 10k zero-GC)."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
sys.path.insert(0, str(ROOT))
from Shared.game import framework_dir, has_windows_compiler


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


class ManufacturingPolicyTest(unittest.TestCase):
    def test_pure_csharp5_zero_game_dependency_compile(self):
        """Shared/Game/EconomyPolicy.cs + EconomyPolicy.Manufacturing.cs compile cleanly as pure C# 5 with zero game DLL refs."""
        if not has_windows_compiler():
            self.skipTest(".NET Framework compiler unavailable")
        csc = framework_dir() / "csc.exe"
        with tempfile.TemporaryDirectory(prefix="mfg-policy-pure-") as temp:
            dll = Path(temp) / "EconomyPolicyManufacturing.dll"
            _run([
                str(csc), "/nologo", "/utf8output", "/warnaserror", "/target:library", "/platform:x64",
                "/out:" + str(dll),
                str(ROOT / "Shared/Game/EconomyPolicy.cs"),
                str(ROOT / "Shared/Game/EconomyPolicy.Manufacturing.cs"),
            ])

    def test_manufacturing_policy_checks(self):
        """Runs all 5 ManufacturingPolicyChecks suites (Fear3Way+DoubleRations, AleLot5 F1a..F5, All9ChainsLot5, ReligionReachColdStart, ZeroGc10k)."""
        if not has_windows_compiler():
            self.skipTest(".NET Framework compiler unavailable")
        csc = framework_dir() / "csc.exe"
        with tempfile.TemporaryDirectory(prefix="mfg-policy-checks-") as temp:
            folder = Path(temp)
            exe = folder / "ManufacturingPolicyChecks.exe"
            _run([
                str(csc), "/nologo", "/utf8output", "/warnaserror", "/optimize+", "/platform:x64",
                "/out:" + str(exe),
                str(ROOT / "Shared/Game/EconomyPolicy.cs"),
                str(ROOT / "Shared/Game/EconomyPolicy.Manufacturing.cs"),
                str(Path(__file__).with_name("ManufacturingPolicyChecks.cs")),
            ])
            result = _run([str(exe)], cwd=folder, timeout=30)
            self.assertIn("PASS: ManufacturingPolicyChecks", result.stdout)
            self.assertIn("ZeroGc10k", result.stdout)


if __name__ == "__main__":
    unittest.main()
