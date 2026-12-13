"""Exercise the actual offline replay script with Node, without a DOM or a game."""
import re
import shutil
import subprocess
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1] / "Mods" / "PlayerSkirmish"
HTML = (ROOT / "replay.html").read_text(encoding="utf-8")
SCRIPT = re.search(r"<script>(.*?)</script>", HTML, re.S)[1]
MODEL = SCRIPT.split("function mountReplay(")[0]


@unittest.skipUnless(shutil.which("node"), "Replay script tests require Node.js")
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
            assert.equal(clash.teamsKnown,true);
            assert.equal(contactAt(rows,[{seat:1},{seat:2}]).teamsKnown,false);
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

    def test_steam_duel_keeps_terminal_results_by_seat(self):
        self.run_js("""
            const base = {schemaVersion:3, matchId:'duel', map:'Lake', frames:[],
                scores:[{seat:1,name:'West'},{seat:2,name:'East'}]};
            const a = {...base, recordingSeat:1, outcome:'Frontier lord eliminated'};
            const b = {...base, recordingSeat:2, outcome:'Frontier lord victorious'};
            for(const pair of [[a,b],[b,a]]){
                const {match} = prepareReplay(recordsIn({schemaVersion:3,recordings:pair}));
                assert.equal(match.outcome,'Won by East');
                assert.deepEqual(match.scores.map(p=>p.outcome),[a.outcome,b.outcome]);
            }
            const partial = prepareReplay([a,{...b,outcome:'Recording stopped'}]);
            assert.equal(partial.match.outcome,'West eliminated');
            assert.equal(prepareReplay([b]).match.outcome,b.outcome);
        """)

    def test_staggered_building_observers_preserve_plans_and_rebuilds(self):
        self.run_js("""
            const base = {schemaVersion:3, matchId:'duel', battlefieldSeat:1,
                map:'Lake', frames:[], tick:501};
            const changes = [[1,2,'built',41,10,10], [101,2,'built',3,20,20],
                [201,2,'lost',3,20,20], [301,2,'built',3,20,20],
                [401,2,'lost',3,20,20], [401,2,'built',3,20,20]];
            const world = {...base, recordingSeat:1, clockMap:[[1,500]],
                constructionChanges:changes};
            const owner = {...base, recordingSeat:2, clockMap:[[1,501]],
                constructionChanges:[...changes.map(r=>[...r,r[4],r[5]]),
                    [11,2,'plan',3,20,20],[21,2,'cancel',3,20,20],[51,2,'built',3,30,30]]};
            for(const pair of [[owner,world],[world,owner]]){
                const rows=prepareReplay(pair).match.constructionChanges;
                assert.deepEqual(rows.filter(r=>r[2]==='built').map(r=>r[0]),[500,551,600,800,900]);
                assert.deepEqual(rows.filter(r=>r[2]==='lost').map(r=>r[0]),[700,900]);
                assert.deepEqual(rows.filter(r=>r[2]==='plan'||r[2]==='cancel').map(r=>r[0]),[511,521]);
            }
            assert.equal(prepareReplay([owner]).match.constructionChanges.length,9);
        """)

    def test_partial_helper_lifecycle_does_not_hide_final_publisher_rebuild(self):
        self.run_js("""
            const base={schemaVersion:3,matchId:'lake',map:'Lake',battlefieldSeat:1,
                clockMap:[[1,500]],nativeTick:1000};
            const site=(tick,action)=>[tick-499,2,action,3,20,20];
            const world={...base,recordingSeat:1,
                frames:[{tick:501,nativeTick:1000,buildings:[[2,3,20,20]]}],
                constructionChanges:[site(501,'built'),site(600,'lost'),site(900,'built')]};
            const helper={...base,recordingSeat:2,frames:[],nativeTick:850,
                constructionChanges:[site(502,'built'),site(601,'lost'),
                    site(750,'built'),site(850,'lost')]};
            for(const pair of [[world,helper],[helper,world]]){
                const rows=prepareReplay(pair).match.constructionChanges;
                assert.deepEqual(rows.map(r=>[r[0],r[2]]),[
                    [501,'built'],[600,'lost'],[750,'built'],[850,'lost'],[900,'built']]);
            }
        """)

    def test_tactical_gaps_split_army_observations(self):
        self.run_js("""
            const m = prepareReplay([{schemaVersion:3, recordingSeat:1,
                frames:[{tick:120,buildings:[]}], tactical:{
                    gaps:[{start:110,end:130,reason:'Unavailable'}],
                    chunks:[{tick:100,units:[[1,22,10,10,7]],samples:[]},
                            {tick:140,units:[],samples:[]}]}}]);
            const rows=armyHistory(m,[1]).get(1);
            assert.deepEqual(rows.map(r=>r.tick),[100,140]);
            assert.equal(rows[1].breakBefore,true);
            assert.equal(armyObservation(m,rows,109).v,1);
            assert.equal(armyObservation(m,rows,120),null);
            assert.equal(armyObservation(m,rows,135),null);
            assert.equal(armyObservation(m,rows,140).v,0);
        """)

    def test_exact_world_censuses_survive_tactical_thinning(self):
        self.run_js("""
            const troops=n=>Array.from({length:n},(_,i)=>[1,22,10+i,10,i+1]);
            const m=prepareReplay([{schemaVersion:3, recordingSeat:1, battlefieldSeat:1,
                clockMap:[[1,500]], nativeTick:1800, frames:[
                    {tick:600,nativeTick:1099,worldRecorded:true,troops:troops(2)},
                    {tick:1200,nativeTick:1699,worldRecorded:true,troops:troops(4)}],
                tactical:{gaps:[{start:501,end:1799,reason:'Thinned'}],
                    chunks:[{tick:500,units:troops(1)},{tick:1800,units:troops(1)}]}}]);
            const series=armyHistory(m,[1,2]),rows=series.get(1);
            assert.deepEqual(rows.map(p=>[p.tick,p.v]),[[500,1],[1099,2],[1699,4],[1800,1]]);
            assert.ok(rows.slice(1).every(p=>p.breakBefore));
            assert.equal(Math.max(...rows.map(p=>p.v)),4);
            assert.equal(armyObservation(m,rows,1099).v,2);
            assert.equal(armyObservation(m,rows,1699).v,4);
            assert.equal(armyObservation(m,series.get(2),1099).v,0);
            for(const tick of [501,1098,1100,1500,1698,1700,1799]){
                assert.equal(armyObservation(m,rows,tick),null);
            }
        """)
