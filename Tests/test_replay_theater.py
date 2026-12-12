"""Exercise the actual offline replay script with Node, without a DOM or a game."""
import re
import subprocess
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1] / "Mods" / "PlayerSkirmish"
HTML = (ROOT / "replay.html").read_text(encoding="utf-8")
SCRIPT = re.search(r"<script>(.*?)</script>", HTML, re.S)[1]
MODEL = SCRIPT.split("function mountReplay(")[0]


class ReplayTheaterTests(unittest.TestCase):
    def run_js(self, checks):
        result = subprocess.run(
            ["node", "-"], cwd=ROOT, capture_output=True, encoding="utf-8",
            input=MODEL + "\nconst assert = require('node:assert/strict');\n" + checks,
        )
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_single_slot_and_script_syntax(self):
        self.assertEqual(HTML.count("__MATCH_DATA__"), 1)
        self.assertIn('<script id="data" type="application/json">__MATCH_DATA__</script>', HTML)
        subprocess.run(["node", "--check"], input=SCRIPT, encoding="utf-8", check=True)

    def test_empty_template_and_inert_html(self):
        self.run_js("""
            assert.throws(() => readPayload(require('fs').readFileSync('replay.html','utf8')));
            assert.throws(() => recordsIn({recordings:[]}));
            const data = '{"map":"<b>Lake</b>","frames":[]}';
            const html = '<script>throw Error("executed")</script><script type="application/json" id="data">'
                + data + '</script><img src="bad">';
            assert.deepEqual(readPayload(html), readPayload(data));
            assert.throws(() => readPayload('<script id="data">' + data + '</script>'));
        """)

    def test_legacy_armies_and_coverage(self):
        self.run_js("""
            const raw = require('fs').readFileSync('Battles/Crater Lake after peace.html','utf8');
            const m = prepareReplay(recordsIn(readPayload(raw)));
            assert.equal(m.native, false);
            assert.equal(m.lastTick, 70730);
            assert.equal(m.samples.get(1).find(r=>r.tick===70010)?.popularity, 66);
            assert.equal(m.samples.has(2), false);
            const armies = armyHistory(m, [1,2]);
            assert.equal(armies.get(1).at(-1).v, 49);
            assert.equal(armies.get(2).at(-1).v, 31);
            assert.equal(m.match.scores[1].eliminationTick, 70730);
        """)

    def test_native_clock_merge_and_tactical_deltas(self):
        self.run_js("""
            const a = {schemaVersion:3, matchId:'duel', recordingSeat:1, battlefieldSeat:1,
                clockMap:[[1,500]], tick:21, nativeTick:520, map:'River',
                frames:[{tick:1,troops:[]}], events:[{tick:4,message:'Opening'}],
                tactical:{chunks:[{tick:500,units:[[1,55,1,1,6],[1,22,4,5,7]],
                    samples:[{tick:520,removed:[7],upsert:[[2,25,4,6,9]]}]}]},
                economy:{samples:[{seat:1,tick:500,gold:20}],publicSamples:[{seat:2,tick:520,counters:{foodProduced:4}}]}};
            const b = {schemaVersion:3,matchId:'duel',recordingSeat:2,map:'River',
                tick:30,nativeTick:530,clockMap:[[1,501]],frames:[],
                scores:[{seat:2,name:'Red',eliminationTick:30}],
                economy:{samples:[{seat:2,tick:520,gold:15}]}};
            const m = prepareReplay(recordsIn({schemaVersion:3, recordings:[b,a]}));
            assert.equal(m.worldEnd,520);
            assert.equal(m.lastTick,530);
            assert.equal(m.match.events[0].tick,503);
            assert.equal(m.match.scores[0].eliminationTick,530);
            assert.equal(m.samples.get(2)[0].gold,15);
            assert.equal(m.samples.get(2)[0].counters.foodProduced,4);
            const series = armyHistory(m,[1,2]);
            assert.deepEqual(series.get(1),[{tick:500,v:1},{tick:520,v:0}]);
            assert.deepEqual(series.get(2).map(p=>p.v),[0,1]);
            assert.equal(prepareReplay([b]).hasWorld,false);
            assert.throws(()=>prepareReplay([a,a]), /per seat/);
            assert.throws(()=>prepareReplay([a,{...b,matchId:'other'}]), /match IDs/);
        """)

    def test_contact_ignores_allied_neighbours_and_lords(self):
        self.run_js("""
            const players=[{seat:1,team:1},{seat:2,team:1},{seat:3,team:2}];
            const rows=[[1,22,10,10],[2,25,11,11],[3,55,10,11],[3,22,40,40]];
            assert.equal(contactAt(rows,players),null);
            const clash=contactAt([...rows,[3,25,12,12]],players);
            assert.deepEqual([clash.seat,clash.other],[3,1]);
        """)

    def test_native_world_with_only_tactical_samples(self):
        self.run_js("""
            const m = prepareReplay([{schemaVersion:3, recordingSeat:1, frames:[],
                tactical:{chunks:[{tick:120,units:[[1,22,10,10,7]],
                    samples:[{tick:160,removed:[7]}]}]}}]);
            assert.equal(m.firstTick,120);
            assert.equal(m.lastTick,160);
            assert.equal(m.worldEnd,160);
            assert.deepEqual(armyHistory(m,[1]).get(1),[{tick:120,v:1},{tick:160,v:0}]);
        """)
