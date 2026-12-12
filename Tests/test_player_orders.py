"""PlayerOrders routing, validation, and architectural bypass-guard checks."""
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir

NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
DIRECT_NATIVE_ACTIONS = re.compile(
    r"\b(?:EngineInterface|E)\.DLL_(?:GameAction|MapAction|StartMapAction|SetAppMode)\b"
)
ANY_DLL_CALL = re.compile(r"\b(?:EngineInterface|E)\.(DLL_[A-Za-z0-9_]+)\s*\(")
RAW_ID_PATTERNS = (
    ("raw HUD resource index", re.compile(r"hud->resources\[\s*\d+\s*\]")),
    ("raw building/unit Type literal", re.compile(r"\b(?:b|u|unit|building|tower|gate|keep)\.Type\s*[=!<>]=?\s*\d+\b")),
    ("raw Mapper literal", re.compile(r"\.Mapper\s*[=!<>]=?\s*\d+\b")),
    ("raw Count() entity ID literal", re.compile(r"\bCount\([^,]+,\s*\d+\s*\)")),
    ("raw cast to engine enum", re.compile(r"\(Enums\.(?:eStructs|eChimps|eMappers|Goods)\)\s*\d+\b")),
)


def _strip_comments(source: str) -> str:
    source = re.sub(r"/\*.*?\*/", "", source, flags=re.DOTALL)
    return re.sub(r"//[^\n]*", "", source)


class PlayerOrdersTest(unittest.TestCase):
    def test_no_direct_native_action_bypasses_in_player_skirmish(self):
        skirmish_dir = ROOT / "Mods/PlayerSkirmish"
        bypasses = []
        other_dll_calls = {}
        for path in sorted(skirmish_dir.glob("*.cs")):
            code = _strip_comments(path.read_text(encoding="utf-8-sig"))
            for match in DIRECT_NATIVE_ACTIONS.finditer(code):
                bypasses.append(f"{path.name}: {match.group(0)}")
            for match in ANY_DLL_CALL.finditer(code):
                other_dll_calls.setdefault(path.name, set()).add(match.group(1))
        self.assertEqual(
            bypasses,
            [],
            "Direct EngineInterface native action calls must route through PlayerOrders: " + ", ".join(bypasses),
        )
        # Only read-only mapper sizing and the documented DLL_TroopSelection cursor-selection
        # hooks (parallel to Shared/Game/TroopOrder.cs) may remain in Mods/PlayerSkirmish/.
        self.assertEqual(
            other_dll_calls,
            {
                "CopperRecruitPlacementTrace.cs": {"DLL_GetMapperSize"},
                "FrontierSiege.cs": {"DLL_TroopSelection"},
            },
        )

    def test_no_raw_magic_engine_ids_in_player_skirmish(self):
        skirmish_dir = ROOT / "Mods/PlayerSkirmish"
        violations = []
        for path in sorted(skirmish_dir.glob("*.cs")):
            code = _strip_comments(path.read_text(encoding="utf-8-sig"))
            for label, pattern in RAW_ID_PATTERNS:
                for match in pattern.finditer(code):
                    violations.append(f"{path.name} ({label}): {match.group(0)}")
        self.assertEqual(
            violations,
            [],
            "Raw magic engine IDs found in Mods/PlayerSkirmish/: " + "; ".join(violations),
        )

    def test_player_orders_routing_and_validation(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="player-orders-checks-") as temp:
            folder = Path(temp)
            exe = folder / "PlayerOrdersChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in sorted((ROOT / "Mods/PlayerSkirmish").glob("*.cs")) if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("PlayerOrdersChecks.cs"))
            compile_res = subprocess.run(
                [str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64", "/out:" + str(exe),
                 *["/r:" + str(path) for path in refs], *map(str, sources)],
                capture_output=True, text=True, encoding="utf-8", errors="replace", creationflags=NO_WINDOW,
            )
            if compile_res.stdout:
                sys.stdout.write(compile_res.stdout)
            if compile_res.stderr:
                sys.stderr.write(compile_res.stderr)
            compile_res.check_returncode()

            run_res = subprocess.run(
                [str(exe), str(data / "Managed")],
                cwd=folder, capture_output=True, text=True, encoding="utf-8", errors="replace",
                creationflags=NO_WINDOW, timeout=30,
            )
            if run_res.stdout:
                sys.stdout.write(run_res.stdout)
            if run_res.stderr:
                sys.stderr.write(run_res.stderr)
            run_res.check_returncode()
