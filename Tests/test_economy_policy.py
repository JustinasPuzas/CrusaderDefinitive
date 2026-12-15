"""O(1) EconomyPolicy, Policy 4A weapon sourcing, iron-for-gold, leather supply, ranged adaptation, and FrontierEconomy wiring checks."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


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


class EconomyPolicyTest(unittest.TestCase):
    def test_pure_csharp5_zero_game_dependency_compile(self):
        """Shared/Game/EconomyPolicy.cs compiles cleanly as pure C# 5 / .NET 4.x with zero game DLL refs."""
        csc = framework_dir() / "csc.exe"
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        with tempfile.TemporaryDirectory(prefix="economy-policy-pure-") as temp:
            dll = Path(temp) / "EconomyPolicy.dll"
            _run([str(csc), "/nologo", "/utf8output", "/target:library", "/platform:x64",
                  "/out:" + str(dll), str(ROOT / "Shared/Game/EconomyPolicy.cs")])

    def test_economy_policy_checks(self):
        """Runs EconomyPolicyChecks covering Policy 4A EvaluateWeaponOrder, Iron Cash Crop, Leather Supply, Low-Grass Ranged, and FrontierEconomy wiring."""
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="economy-policy-checks-") as temp:
            folder = Path(temp)
            exe = folder / "EconomyPolicyChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("EconomyPolicyChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
                  "/out:" + str(exe), *["/r:" + str(path) for path in refs], *map(str, sources)])
            result = _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)
            self.assertIn("weapon/leather/iron/ranged gates", result.stdout)


if __name__ == "__main__":
    unittest.main()
