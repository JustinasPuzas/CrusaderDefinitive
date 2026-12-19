"""Offline checks for deterministic local WarRoom strategic posture/focus director and FrontierSiege/FrontierSupport wiring."""
import json
from pathlib import Path
import re
import shutil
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


class WarRoomLocalStrategyTest(unittest.TestCase):
    def test_war_room_local_strategy_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="war-room-local-strategy-") as temp:
            folder = Path(temp)
            exe = folder / "WarRoomLocalStrategyChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("WarRoomLocalStrategyChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)

    def test_local_advice_plans_parse_cleanly_in_replay_theater_model(self):
        if shutil.which("node") is None:
            self.skipTest("node is unavailable")
        html = (ROOT / "Mods/PlayerSkirmish/replay.html").read_text(encoding="utf-8")
        script = re.search(r"<script>(.*?)</script>", html, re.S).group(1)
        model_js = script.split("function mountReplay(")[0]
        replay = {
            "schemaVersion": 3,
            "matchId": "local-warroom-replay-check",
            "clock": "steps",
            "nativeTick": 33000,
            "clockMap": [[1000, 1000], [33000, 33000]],
            "map": "Border Patrol",
            "tick": 33000,
            "recordingSeat": 1,
            "outcome": "The Copper Rider victorious",
            "scores": [
                {"seat": 1, "name": "The Copper Rider", "team": 1, "alive": True},
                {"seat": 2, "name": "The Salt Widow", "team": 2, "alive": False},
            ],
            "events": [],
            "frames": [
                {"tick": 1000, "nativeTick": 1000, "gold": 250, "food": 30, "buildings": [], "troops": []},
                {"tick": 33000, "nativeTick": 33000, "gold": 600, "food": 65, "buildings": [], "troops": []},
            ],
            "advicePlans": [
                {"tick": 1000, "posture": "boom", "focus": "economy", "milestone": "economy", "source": "local",
                 "reason": "Peacetime economy build-up (food 25, gold 220)"},
                {"tick": 25000, "posture": "boom", "focus": "fortify", "milestone": "outer_wall", "source": "local",
                 "reason": "Peacetime fortify build-up (food 75, gold 750)"},
                {"tick": 30150, "posture": "defend", "focus": "fortify", "milestone": "automatic", "source": "local",
                 "reason": "Home keep threatened (9 hostiles); holding defense"},
                {"tick": 31500, "posture": "counterpush", "focus": "siege", "milestone": "automatic", "source": "local",
                 "reason": "Siege repelled with advantage (38 vs 10, 6.50x); counterpushing"},
            ],
        }
        probe = (
            model_js
            + "\nconst model = prepareReplay(["
            + json.dumps(replay)
            + "]);\n"
            + "const adviserName = p => p.source ? p.source[0].toUpperCase() + p.source.slice(1) : 'Adviser';\n"
            + "const plans = model.match.advicePlans;\n"
            + "if (plans.length !== 4) throw new Error('expected 4 advicePlans, got ' + plans.length);\n"
            + "for (const p of plans) {\n"
            + "  if (p.seat !== 1) throw new Error('missing stamped seat: ' + JSON.stringify(p));\n"
            + "  if (adviserName(p) !== 'Local') throw new Error('unexpected adviserName: ' + adviserName(p));\n"
            + "  if (!p.reason || !p.posture || !p.focus) throw new Error('incomplete advicePlan: ' + JSON.stringify(p));\n"
            + "}\n"
            + "console.log('REPLAY_LOCAL_ADVICE_OK:' + plans.map(p => p.posture + '/' + p.focus).join(','));\n"
        )
        result = _run(["node", "-e", probe])
        self.assertIn(
            "REPLAY_LOCAL_ADVICE_OK:boom/economy,boom/fortify,defend/fortify,counterpush/siege",
            result.stdout,
        )


if __name__ == "__main__":
    unittest.main()
