"""Offline C# + Replay Theater end-to-end tests for FrontierTacticalRecording terrain codes."""
import json
import os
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
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir, hidden_stdio
from Tests.test_replay_theater import DOM_HARNESS, VIEWER_SCRIPT


def _temp_root():
    if os.name == "nt" and Path("D:/").is_dir():
        root = Path("D:/tmp")
        root.mkdir(parents=True, exist_ok=True)
        return str(root)
    return None


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, encoding="utf-8", errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result


class ReplayTerrainRecordingTest(unittest.TestCase):
    def test_record_terrain_row_codes_deforestation_and_replay_theater_integration(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="replay-terrain-recording-", dir=_temp_root()) as temp:
            folder = Path(temp)
            exe = folder / "ReplayTerrainRecordingChecks.exe"
            payload_path = folder / "terrain-payload.json"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("ReplayTerrainRecordingChecks.cs"))
            with hidden_stdio(encoding="utf-8") as stdio:
                subprocess.run(
                    [str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
                     "/out:" + str(exe), *["/r:" + str(path) for path in refs], *map(str, sources)],
                    check=True, creationflags=NO_WINDOW, **stdio,
                )
            _run([str(exe), str(data / "Managed"), str(payload_path)], cwd=folder, timeout=30)

            terrain_payload = json.loads(payload_path.read_text(encoding="utf-8"))
            self.assertEqual(terrain_payload["legend"]["5"], "Trees")
            self.assertEqual(terrain_payload["legend"]["9"], "Water")
            self.assertEqual(terrain_payload["legend"]["10"], "Pitch")
            self.assertIn("Fertile", terrain_payload["legend"]["2"])

            if not shutil.which("node"):
                return

            checks = f"""
            const terrain = {json.dumps(terrain_payload)};
            const playable100 = Array.from({{ length: 100 }}, (_, y) => [y, 0, 100]);
            const rec = {{
                schemaVersion: 3, matchId: 'terrain-e2e', map: 'Reedwater', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 301, nativeTick: 400,
                mapInfo: {{ width: 100, height: 100, loadedSize: 100, playableRows: playable100 }},
                scores: [{{ seat: 1, name: 'Copper' }}],
                terrain,
                frames: [
                    {{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 5, 19, 50]], troops: [] }},
                    {{ tick: 201, nativeTick: 300, worldRecorded: true, buildings: [[1, 5, 19, 50]], troops: [] }},
                ],
            }};
            const env = createViewerEnv([rec]);
            const hover = (tx, ty) => {{
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({{ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py }});
            }};

            // Tick 100: trees standing at x=3 and x=6, river/ford/marsh water at x=13..15, pitch at x=16, moat at x=17, cliff at x=21.
            hover(3, 50);
            assert.match(env.tip.textContent, /Trees \\/ forest/);
            hover(6, 50);
            assert.match(env.tip.textContent, /Trees \\/ forest/);
            hover(5, 50);
            assert.match(env.tip.textContent, /Fertile farmland \\(oasis\\)/);
            hover(7, 50);
            assert.match(env.tip.textContent, /Open ground/);
            hover(9, 50);
            assert.match(env.tip.textContent, /Stone deposit/);
            hover(11, 50);
            assert.match(env.tip.textContent, /Iron ore/);
            hover(13, 50);
            assert.match(env.tip.textContent, /Water/);
            hover(16, 50);
            assert.match(env.tip.textContent, /Pitch/);
            hover(17, 50);
            assert.match(env.tip.textContent, /Dug moat/);
            hover(21, 50);
            assert.match(env.tip.textContent, /Blocked ground/);
            assert.ok(env.ensure('terrain-key').children.some(el => el.dataset.terrain === 'pitch'),
                'terrain key should show Pitch swatch when Pitch is in recorded terrain');

            // Scrub to tick 300: chopped desert tree (x=3) -> Open ground; chopped oasis tree (x=6) -> Fertile farmland; x=2 & x=4 stay Trees!
            const scrub = env.ensure('scrub');
            scrub.value = '300';
            scrub.dispatchEvent({{ type: 'input' }});
            hover(2, 50);
            assert.match(env.tip.textContent, /Trees \\/ forest/);
            hover(3, 50);
            assert.match(env.tip.textContent, /Open ground/);
            hover(4, 50);
            assert.match(env.tip.textContent, /Trees \\/ forest/);
            hover(6, 50);
            assert.match(env.tip.textContent, /Fertile farmland \\(oasis\\)/);
            env.dispose();
            """
            result = subprocess.run(
                ["node", "-"], cwd=ROOT / "Mods/PlayerSkirmish",
                capture_output=True, text=True, encoding="utf-8",
                input=VIEWER_SCRIPT + "\nconst assert = require('node:assert/strict');\n" + DOM_HARNESS + "\n" + checks,
                creationflags=NO_WINDOW,
            )
            self.assertEqual(result.returncode, 0, result.stderr)


if __name__ == "__main__":
    unittest.main()
