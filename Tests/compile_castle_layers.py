"""Compile ordinary offline and Steam controller entrypoints; never execute them."""
from pathlib import Path
import ast
import re
import subprocess
import sys
import tempfile
ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import MANAGED, GAME_NAME, NO_WINDOW, find_game, framework_dir, hidden_stdio

def check(out):
    data = find_game() / (GAME_NAME + "_Data")
    refs = [framework_dir() / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
    common = list((ROOT / "Shared").glob("*.cs")) + list((ROOT / "Shared/Game").glob("*.cs")) + [ROOT / "Shared/Online/OrderBatch.cs"]
    cmd = [str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64"] + ["/r:" + str(p) for p in refs]
    offline = common + list((ROOT / "Shared/Offline").glob("*.cs")) + list((ROOT / "Mods/PlayerSkirmish").glob("*.cs"))
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(cmd + ["/out:" + str(out / "PlayerMatch.exe")] + list(map(str, offline)),
                       check=True, creationflags=NO_WINDOW, **stdio)
    names = next(ast.literal_eval(n) for n in ast.walk(ast.parse((ROOT / "Mods/CaptainDuel/setup.py").read_text())) if isinstance(n, ast.List) and n.elts and isinstance(n.elts[0], ast.Constant) and n.elts[0].value == "Captain")
    assert "FrontierCastleLayers" in names
    steam = common + [ROOT / "Mods/PlayerSkirmish" / (n + ".cs") for n in names] + [ROOT / "Mods/CaptainDuel" / n for n in ("Peer.cs", "DuelWire.cs", "DuelState.cs", "TeamMatch.cs", "SkirmishRoster.cs", "LobbyFrames.cs")] + [ROOT / "Mods/MarchMarshal" / n for n in ("Marshal.cs", "PeaceClock.cs")]
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(cmd + ["/out:" + str(out / "CaptainPeer.exe")] + list(map(str, steam)),
                       check=True, creationflags=NO_WINDOW, **stdio)
    scripts = re.findall(r'<script(?![^>]*application/json)[^>]*>(.*?)</script>', (ROOT / "Mods/PlayerSkirmish/replay.html").read_text(encoding="utf-8"), re.S)
    js = out / "viewer-check.js"
    js.write_text("\n".join(scripts), encoding="utf-8")
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(["node", "--check", str(js)], check=True, creationflags=NO_WINDOW, **stdio)
    print("PASS: offline entrypoint, manual Steam entrypoint and viewer syntax; no native game launched")
if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="castle-layer-compiles-") as tmp:
        check(Path(tmp))
