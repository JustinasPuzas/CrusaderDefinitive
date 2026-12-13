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
VIEWER_SCRIPT = SCRIPT.split("const importInput=")[0]


DOM_HARNESS = r"""
class Path2D {
  constructor(d) {
    this.d = d;
    Path2D.allocations = (Path2D.allocations || 0) + 1;
  }
}
Path2D.allocations = 0;
const resizeObservers = [];
class ResizeObserver {
  constructor(cb) { this.cb = cb; resizeObservers.push(this); }
  observe() {}
  disconnect() { this.disconnected = true; }
}
function createMockCtx() {
  const stack = [];
  let state = { tx: 0, ty: 0, sx: 1, sy: 1, strokeStyle: '', fillStyle: '', lineDash: [] };
  const ops = [];
  let path = [];
  const ctx = {
    ops,
    get strokeStyle() { return state.strokeStyle; },
    set strokeStyle(v) { state.strokeStyle = v; },
    get fillStyle() { return state.fillStyle; },
    set fillStyle(v) { state.fillStyle = v; },
    setTransform() { ops.length = 0; stack.length = 0; state = { tx: 0, ty: 0, sx: 1, sy: 1, strokeStyle: '', fillStyle: '', lineDash: [] }; path = []; },
    clearRect() { ops.length = 0; },
    fillRect(x, y, w, h) { ops.push({ op: 'fillRect', x: state.tx + x * state.sx, y: state.ty + y * state.sy, w: w * state.sx, h: h * state.sy, fillStyle: state.fillStyle }); },
    strokeRect(x, y, w, h) { ops.push({ op: 'strokeRect', x: state.tx + x * state.sx, y: state.ty + y * state.sy, w: w * state.sx, h: h * state.sy, strokeStyle: state.strokeStyle, lineDash: state.lineDash.slice() }); },
    createRadialGradient() { return { addColorStop() {} }; },
    createPattern(source, repeat) {
      const pat = { __pattern: true, source, repeat, matrix: null, setTransform(m) { this.matrix = { ...m }; } };
      return pat;
    },
    save() { stack.push({ ...state, lineDash: state.lineDash.slice() }); },
    restore() { if (stack.length) state = stack.pop(); },
    translate(x, y) { state.tx += x * state.sx; state.ty += y * state.sy; ops.push({ op: 'translate', x: state.tx, y: state.ty }); },
    scale(x, y) { state.sx *= x; state.sy *= y; },
    rotate() {},
    beginPath() { path = []; },
    moveTo(x, y) { path.push(['M', state.tx + x * state.sx, state.ty + y * state.sy]); },
    lineTo(x, y) { path.push(['L', state.tx + x * state.sx, state.ty + y * state.sy]); },
    closePath() {},
    arc(x, y, r) { ops.push({ op: 'arc', x: state.tx + x * state.sx, y: state.ty + y * state.sy, r }); },
    ellipse() {}, bezierCurveTo() {}, roundRect() {},
    stroke(p) {
      if (p instanceof Path2D) ops.push({ op: 'strokePath', d: p.d, x: state.tx, y: state.ty, strokeStyle: state.strokeStyle, lineDash: state.lineDash.slice() });
      else if (path.length) ops.push({ op: 'stroke', path: path.slice(), strokeStyle: state.strokeStyle, lineDash: state.lineDash.slice() });
    },
    fill(p) {
      if (p instanceof Path2D) ops.push({ op: 'fillPath', d: p.d, x: state.tx, y: state.ty, fillStyle: state.fillStyle });
    },
    setLineDash(d) { state.lineDash = Array.isArray(d) ? d.slice() : []; },
    fillText() {},
    measureText(text) { return { width: String(text).length * 7 }; },
  };
  return ctx;
}
class MockClassList {
  constructor() { this.set = new Set(); }
  toggle(name, force) {
    if (force === undefined) {
      if (this.set.has(name)) { this.set.delete(name); return false; }
      this.set.add(name); return true;
    }
    if (force) this.set.add(name); else this.set.delete(name);
    return !!force;
  }
  add(name) { this.set.add(name); }
  remove(name) { this.set.delete(name); }
  contains(name) { return this.set.has(name); }
}
class MockElement {
  constructor(tag = 'div', id = '') {
    this.tagName = tag.toUpperCase();
    this.id = id;
    this.hidden = false;
    this.disabled = false;
    this.checked = false;
    this.value = '';
    this.textContent = '';
    this.title = '';
    this.min = '';
    this.max = '';
    this.type = '';
    this.colSpan = 1;
    this.scrollTop = 0;
    this.clientWidth = 0;
    this.clientHeight = 0;
    this._offsetWidth = 0;
    this._offsetHeight = 0;
    this._left = 0;
    this._top = 0;
    this.width = 0;
    this.height = 0;
    this.style = { setProperty(k, v) { this[k] = v; } };
    this.dataset = {};
    this.attributes = {};
    this.children = [];
    this.parentNode = { style: {} };
    this.classList = new MockClassList();
    this._listeners = new Map();
  }
  get offsetWidth() { return this.hidden ? 0 : this._offsetWidth; }
  get offsetHeight() { return this.hidden ? 0 : this._offsetHeight; }
  get childElementCount() { return this.children.length; }
  get options() { return this.children; }
  append(...nodes) {
    for (const n of nodes) {
      if (n && typeof n === 'object') {
        n.parentNode = this;
        this.children.push(n);
        if (this.tagName === 'SELECT' && n.tagName === 'OPTION' && this.value === '') this.value = n.value;
      }
    }
  }
  replaceChildren(...nodes) {
    this.children = [];
    if (this.tagName === 'SELECT') this.value = '';
    this.append(...nodes);
  }
  setAttribute(k, v) { this.attributes[k] = String(v); }
  getBoundingClientRect() {
    return {
      left: this._left, top: this._top,
      width: this.clientWidth, height: this.clientHeight,
      right: this._left + this.clientWidth, bottom: this._top + this.clientHeight,
    };
  }
  getContext() { if (!this._ctx) this._ctx = createMockCtx(); return this._ctx; }
  setPointerCapture(id) { this._capturedPointer = id; }
  addEventListener(type, fn) {
    if (!this._listeners.has(type)) this._listeners.set(type, new Set());
    this._listeners.get(type).add(fn);
  }
  removeEventListener(type, fn) { this._listeners.get(type)?.delete(fn); }
  dispatchEvent(event) {
    const ev = { target: this, currentTarget: this, preventDefault() {}, ...event };
    const prop = this['on' + ev.type];
    if (typeof prop === 'function') prop.call(this, ev);
    for (const fn of [...(this._listeners.get(ev.type) || [])]) fn.call(this, ev);
  }
  click() { this.dispatchEvent({ type: 'click' }); }
  contains() { return false; }
  matches() { return false; }
}
function createViewerEnv(records) {
  const byId = new Map();
  const byTag = new Map();
  const ensure = (id, tag = 'div') => {
    if (!byId.has(id)) byId.set(id, new MockElement(tag, id));
    return byId.get(id);
  };
  const canvas = ensure('map', 'canvas');
  canvas.clientWidth = 800; canvas.clientHeight = 600;
  canvas._left = 20; canvas._top = 50;
  const tip = ensure('tip', 'div');
  tip.hidden = true; tip._offsetWidth = 140; tip._offsetHeight = 40;
  const mini = ensure('mini', 'canvas');
  mini.clientWidth = 112; mini.clientHeight = 112;
  const graph = ensure('economy-graph', 'canvas');
  graph.clientWidth = 360; graph.clientHeight = 200;
  graph._left = 860; graph._top = 120;
  ensure('pins', 'div').clientWidth = 400;
  for (const id of ['plans', 'built', 'masonry', 'orders', 'workers', 'combat']) ensure('show-' + id, 'input').checked = true;
  ensure('show-losses', 'input').checked = false;
  ensure('owner', 'select').value = 'all';
  ensure('rate', 'select').value = '1';
  ensure('econ-seat', 'select').value = 'all';
  ensure('econ-metric', 'select');
  ensure('ledger-seat', 'select');
  ensure('decision-seat', 'select').value = 'all';
  ensure('site-picker', 'select');
  ensure('entity-picker', 'select');
  ensure('jumps', 'select');
  ensure('worker-scope', 'select').value = 'free';
  ensure('interval-start', 'input').value = '';
  ensure('worker-search', 'input').value = '';
  const tabButtons = ['story', 'charts', 'adviser', 'site'].map(panel => {
    const btn = new MockElement('button');
    btn.dataset.panel = panel;
    ensure(panel, 'section').hidden = panel !== 'story';
    return btn;
  });
  const winListeners = new Map();
  const docListeners = new Map();
  global.Path2D = Path2D;
  global.ResizeObserver = ResizeObserver;
  global.window = {
    devicePixelRatio: 1,
    addEventListener(type, fn) {
      if (!winListeners.has(type)) winListeners.set(type, new Set());
      winListeners.get(type).add(fn);
    },
    removeEventListener(type, fn) { winListeners.get(type)?.delete(fn); },
    dispatchEvent(event) {
      const ev = { target: new MockElement('div'), preventDefault() {}, ...event };
      for (const fn of [...(winListeners.get(ev.type) || [])]) fn(ev);
    },
    listenerCount(type) { return winListeners.get(type)?.size || 0; },
  };
  global.document = {
    title: '',
    querySelector(sel) {
      if (sel.startsWith('#')) return ensure(sel.slice(1));
      if (!byTag.has(sel)) byTag.set(sel, new MockElement(sel));
      return byTag.get(sel);
    },
    querySelectorAll(sel) {
      if (sel === '.tabs button') return tabButtons;
      return [];
    },
    createElement(tag) { return new MockElement(tag); },
    createElementNS(ns, tag) { return new MockElement(tag); },
    createTextNode(text) { return { textContent: String(text) }; },
    addEventListener(type, fn) {
      if (!docListeners.has(type)) docListeners.set(type, new Set());
      docListeners.get(type).add(fn);
    },
    removeEventListener(type, fn) { docListeners.get(type)?.delete(fn); },
  };
  const model = prepareReplay(Array.isArray(records) ? records : recordsIn(records));
  const dispose = mountReplay(model);
  const scale = Math.min((800 - 26) / 100, (600 - 42) / 100);
  const tilePoint = (tx, ty) => ({
    px: 400 + (tx - 49.5) * scale,
    py: 300 + (ty - 49.5) * scale,
    clientX: canvas._left + 400 + (tx - 49.5) * scale,
    clientY: canvas._top + 300 + (ty - 49.5) * scale,
  });
  return { model, dispose, canvas, ctx: canvas.getContext('2d'), tip, graph, ensure, tabButtons, tilePoint };
}
"""


@unittest.skipUnless(shutil.which("node"), "Replay script tests require Node.js")
class ReplayTheaterTests(unittest.TestCase):
    def run_js(self, checks):
        result = subprocess.run(
            ["node", "-"], cwd=ROOT, capture_output=True, encoding="utf-8",
            input=MODEL + "\nconst assert = require('node:assert/strict');\n" + checks,
        )
        self.assertEqual(result.returncode, 0, result.stderr)

    def run_viewer_js(self, checks):
        result = subprocess.run(
            ["node", "-"], cwd=ROOT, capture_output=True, encoding="utf-8",
            input=VIEWER_SCRIPT + "\nconst assert = require('node:assert/strict');\n" + DOM_HARNESS + "\n" + checks,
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

    def test_hover_tooltip_persists_and_live_updates_across_ticks_without_pointermove(self):
        self.run_viewer_js("""
            const worldSeat = {
                schemaVersion: 3, matchId: 'hover-live', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 201, nativeTick: 300,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                constructionChanges: [
                    [1, 1, 'plan', 3, 50, 50],
                    [101, 1, 'built', 3, 50, 50],
                    [201, 1, 'lost', 3, 50, 50],
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [[1, 22, 65, 50, 7]], workerStates: [[1, 3, 50, 50, 101, 0, 0]] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [[1, 22, 50, 50, 7]], workerStates: [] },
                    { tick: 201, nativeTick: 300, worldRecorded: true, buildings: [], troops: [], workerStates: [] },
                ],
                economy: { samples: [{ seat: 1, tick: 100, gold: 100 }, { seat: 1, tick: 200, gold: 120 }, { seat: 1, tick: 300, gold: 140 }] },
            };
            const longerHelper = {
                schemaVersion: 3, matchId: 'hover-live', map: 'Valley', recordingSeat: 2,
                clockMap: [[1, 100]], tick: 301, nativeTick: 400, frames: [],
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                economy: { samples: [{ seat: 2, tick: 100, gold: 100 }, { seat: 2, tick: 400, gold: 160 }] },
            };
            const { canvas, tip, ensure, tilePoint, dispose } = createViewerEnv({ schemaVersion: 3, recordings: [worldSeat, longerHelper] });
            const pt = tilePoint(50, 50);
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, false);
            assert.match(tip.textContent, /Tile 50, 50/);
            assert.match(tip.textContent, /Copper · Woodcutter · Plan/);
            assert.match(tip.textContent, /Woodcutter · Copper/);
            assert.doesNotMatch(tip.textContent, /Archer #7/);
            assert.equal(tip.style.left, (pt.px + 14) + 'px');
            assert.equal(tip.style.top, (pt.py + 14) + 'px');

            // Advance to tick 200 without any pointermove: #tip stays visible and live-updates.
            const scrub = ensure('scrub');
            scrub.value = '200';
            scrub.dispatchEvent({ type: 'input' });
            assert.equal(tip.hidden, false, 'tooltip must remain visible across playback tick redraws');
            assert.match(tip.textContent, /Tile 50, 50/);
            assert.match(tip.textContent, /Copper · Woodcutter · Built/);
            assert.match(tip.textContent, /Copper · Archer #7/);

            // Advance past worldEnd (tick 400): ended battlefield frame hides #tip cleanly.
            scrub.value = '400';
            scrub.dispatchEvent({ type: 'input' });
            assert.equal(tip.hidden, true, 'ended battlefield frame must hide tooltip');

            // Scrub back into valid battlefield frame without moving mouse: #tip restores cleanly.
            scrub.value = '200';
            scrub.dispatchEvent({ type: 'input' });
            assert.equal(tip.hidden, false, 'returning to valid battlefield frame should restore hover tooltip');
            assert.match(tip.textContent, /Copper · Woodcutter · Built/);
            dispose();

            // Helper-only replay (hasWorld === false) must never show a bogus battlefield tooltip.
            const noWorld = createViewerEnv([longerHelper]);
            noWorld.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: 420, clientY: 350, offsetX: 400, offsetY: 300 });
            assert.equal(noWorld.tip.hidden, true);
            noWorld.dispose();
        """)

    def test_hover_tooltip_hides_on_leave_cancel_blur_and_stays_hidden_across_ticks(self):
        self.run_viewer_js("""
            const rec = {
                schemaVersion: 3, matchId: 'hover-hide', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [] },
                ],
            };
            const { canvas, tip, ensure, tilePoint, dispose } = createViewerEnv([rec]);
            const pt = tilePoint(50, 50);
            const hover = () => canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            const stepTick = tick => { const scrub = ensure('scrub'); scrub.value = String(tick); scrub.dispatchEvent({ type: 'input' }); };

            hover();
            assert.equal(tip.hidden, false);
            canvas.dispatchEvent({ type: 'pointerleave', pointerId: 1, pointerType: 'mouse' });
            assert.equal(tip.hidden, true);
            stepTick(200);
            assert.equal(tip.hidden, true, 'pointerleave must stay hidden across subsequent draw() ticks');

            hover();
            assert.equal(tip.hidden, false);
            canvas.dispatchEvent({ type: 'pointercancel', pointerId: 1, pointerType: 'mouse' });
            assert.equal(tip.hidden, true);
            stepTick(100);
            assert.equal(tip.hidden, true, 'pointercancel must stay hidden across subsequent draw() ticks');

            hover();
            assert.equal(tip.hidden, false);
            assert.ok(window.listenerCount('blur') >= 1);
            window.dispatchEvent({ type: 'blur' });
            assert.equal(tip.hidden, true);
            stepTick(200);
            assert.equal(tip.hidden, true, 'window blur must stay hidden across subsequent draw() ticks');

            hover();
            assert.equal(tip.hidden, false);
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: 5, clientY: 5, offsetX: -15, offsetY: -45 });
            assert.equal(tip.hidden, true);
            stepTick(100);
            assert.equal(tip.hidden, true, 'out-of-bounds pointer must stay hidden across ticks');

            dispose();
            assert.equal(window.listenerCount('blur'), 0, 'stopViewer must remove window blur listener');
        """)

    def test_hover_tooltip_drag_suppression_release_and_tile_click(self):
        self.run_viewer_js("""
            const rec = {
                schemaVersion: 3, matchId: 'hover-drag', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [] },
                ],
            };
            const { canvas, tip, ensure, tilePoint, dispose } = createViewerEnv([rec]);
            const pt = tilePoint(50, 50);
            const scrub = ensure('scrub');

            // Hover -> pointerdown hides #tip and keeps it hidden across ticks and drag pan redraws.
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, false);
            canvas.dispatchEvent({ type: 'pointerdown', button: 0, pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, true);
            scrub.value = '200';
            scrub.dispatchEvent({ type: 'input' });
            assert.equal(tip.hidden, true, 'tooltip must not reappear during draw() while dragging');
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX + 24, clientY: pt.clientY + 10, offsetX: pt.px + 24, offsetY: pt.py + 10 });
            assert.equal(tip.hidden, true, 'tooltip must stay hidden during mapOnly drag redraw');

            // Release after drag inside canvas restores #tip cleanly without requiring extra pointermove,
            // and trailing browser click + lostpointercapture do not flicker or hide it.
            canvas.dispatchEvent({ type: 'pointerup', button: 0, pointerId: 1, pointerType: 'mouse', clientX: pt.clientX + 24, clientY: pt.clientY + 10, offsetX: pt.px + 24, offsetY: pt.py + 10 });
            canvas.dispatchEvent({ type: 'lostpointercapture', pointerId: 1, pointerType: 'mouse' });
            assert.equal(tip.hidden, false, 'releasing drag inside canvas should restore hover cleanly');
            canvas.dispatchEvent({ type: 'click', clientX: pt.clientX + 24, clientY: pt.clientY + 10 });
            assert.equal(tip.hidden, false, 'trailing click after drag must not hide restored hover tooltip');

            // Clicking a tile without dragging: no flicker on pointerup, and click keeps inspected tile unobstructed.
            canvas.dispatchEvent({ type: 'pointerdown', button: 0, pointerId: 2, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, true);
            canvas.dispatchEvent({ type: 'pointerup', button: 0, pointerId: 2, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, true, 'pointerup before click must not flicker tooltip visible');
            canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            assert.equal(tip.hidden, true, 'clicking a tile to inspect should keep tooltip hidden');
            assert.equal(ensure('tile-inspector').hidden, false);

            // Moving pointer afterward restores hover cleanly; releasing drag outside canvas keeps it hidden.
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 2, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, false);
            canvas.dispatchEvent({ type: 'pointerdown', button: 0, pointerId: 3, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 3, pointerType: 'mouse', clientX: 5, clientY: 5, offsetX: -15, offsetY: -45 });
            canvas.dispatchEvent({ type: 'pointerup', button: 0, pointerId: 3, pointerType: 'mouse', clientX: 5, clientY: 5, offsetX: -15, offsetY: -45 });
            assert.equal(tip.hidden, true);
            scrub.value = '100';
            scrub.dispatchEvent({ type: 'input' });
            assert.equal(tip.hidden, true);
            dispose();
        """)

    def test_hover_tooltip_refreshes_on_zoom_and_keyboard_pan_map_only(self):
        self.run_viewer_js("""
            const rec = {
                schemaVersion: 3, matchId: 'hover-zoom', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [] },
                ],
            };
            const { canvas, tip, tilePoint, dispose } = createViewerEnv([rec]);
            const pt = tilePoint(50, 50);
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(tip.hidden, false);
            assert.match(tip.textContent, /^Tile 50, 50/);

            // Shift+ArrowRight triggers draw(true) (mapOnly pan) while pointer stays still: tile updates live.
            window.dispatchEvent({ type: 'keydown', key: 'ArrowRight', shiftKey: true });
            assert.equal(tip.hidden, false);
            assert.doesNotMatch(tip.textContent, /^Tile 50, 50/, 'keyboard pan mapOnly redraw must update hovered tile');

            // Move to an off-center point and press '+' (zoomAt(2) -> draw(true)): hovered tile updates for new zoom.
            canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: canvas._left + 650, clientY: canvas._top + 300, offsetX: 650, offsetY: 300 });
            const beforeZoom = tip.textContent;
            assert.equal(tip.hidden, false);
            window.dispatchEvent({ type: 'keydown', key: '+' });
            assert.equal(tip.hidden, false);
            assert.notEqual(tip.textContent, beforeZoom, 'zoom mapOnly redraw must refresh tooltip for hovered point');

            // Wheel zoom at cursor updates hover cleanly too.
            canvas.dispatchEvent({ type: 'wheel', deltaY: -120, clientX: pt.clientX, clientY: pt.clientY });
            assert.equal(tip.hidden, false);
            dispose();
        """)

    def test_economy_graph_hover_tooltip_persists_refreshes_and_clears(self):
        self.run_viewer_js("""
            const rec = {
                schemaVersion: 3, matchId: 'graph-hover', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 201, nativeTick: 300,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                majorDecisions: [{ tick: 101, seat: 1, name: 'Build bakery', reason: 'Food low' }],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] },
                    { tick: 201, nativeTick: 300, worldRecorded: true, buildings: [], troops: [] },
                ],
                economy: {
                    samples: [
                        { seat: 1, tick: 100, gold: 100 }, { seat: 1, tick: 300, gold: 200 },
                        { seat: 2, tick: 100, gold: 120 }, { seat: 2, tick: 300, gold: 180 },
                    ],
                },
            };
            const { graph, ensure, tabButtons, dispose } = createViewerEnv([rec]);
            // Open Charts tab so renderGraph populates graphLayout.
            tabButtons.find(b => b.dataset.panel === 'charts').click();
            const markerX = 48 + (200 - 100) * (360 - 12 - 48) / (300 - 100);
            graph.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: graph._left + markerX, clientY: graph._top + 7 });
            assert.match(graph.title, /Build bakery/);

            // Advancing playback preserves graph.title while still hovering the marker.
            const scrub = ensure('scrub');
            scrub.value = '300';
            scrub.dispatchEvent({ type: 'input' });
            assert.match(graph.title, /Build bakery/);

            // Scrolling the Charts panel 30 CSS px shifts graph upward under the stationary pointer
            // (moving the pointer out of the top event marker band): graph.title refreshes cleanly.
            const charts = ensure('charts');
            graph._top -= 30;
            charts.dispatchEvent({ type: 'scroll' });
            assert.doesNotMatch(graph.title, /Build bakery/, 'scrolling chart panel must not leave stale event marker tooltip');
            assert.match(graph.title, /Tick 200/);

            // Scroll back to the marker band, then switch seat filter to seat 2: marker disappears cleanly.
            graph._top += 30;
            charts.dispatchEvent({ type: 'scroll' });
            assert.match(graph.title, /Build bakery/);
            const econSeat = ensure('econ-seat');
            econSeat.value = '2';
            econSeat.dispatchEvent({ type: 'change' });
            assert.doesNotMatch(graph.title, /Build bakery/);
            assert.match(graph.title, /Tick 200/);

            // Leaving the graph clears graph.title.
            graph.dispatchEvent({ type: 'pointerleave', pointerId: 1, pointerType: 'mouse' });
            assert.equal(graph.title, '');
            dispose();
        """)

    def test_hover_tooltip_hides_before_first_world_or_tactical_observation_and_restores_on_coverage(self):
        self.run_viewer_js("""
            // 1. Two-seat replay where helper economy starts at tick 100 and battlefield frames start at tick 300.
            const helperEarly = {
                schemaVersion: 3, matchId: 'pre-world', map: 'Valley', recordingSeat: 2,
                clockMap: [[1, 100]], tick: 601, nativeTick: 700, frames: [],
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                economy: { samples: [{ seat: 2, tick: 100, gold: 100 }, { seat: 2, tick: 700, gold: 220 }] },
            };
            const worldLater = {
                schemaVersion: 3, matchId: 'pre-world', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 300]], tick: 201, nativeTick: 500,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                frames: [
                    { tick: 1, nativeTick: 300, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [[1, 22, 50, 50, 7]] },
                    { tick: 201, nativeTick: 500, worldRecorded: true, buildings: [[1, 3, 50, 50]], troops: [[2, 25, 50, 50, 9]] },
                ],
                economy: { samples: [{ seat: 1, tick: 300, gold: 150 }, { seat: 1, tick: 500, gold: 180 }] },
            };
            const env1 = createViewerEnv({ schemaVersion: 3, recordings: [helperEarly, worldLater] });
            const pt = env1.tilePoint(50, 50);
            const step1 = tick => { const s = env1.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };

            // Hover at tick 100 (before first battlefield sample at tick 300): tooltip must stay hidden.
            env1.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.equal(env1.tip.hidden, true, 'tooltip must stay hidden before first world sample (tick 100)');
            step1(200);
            assert.equal(env1.tip.hidden, true, 'tooltip must remain hidden at tick 200 before world coverage');

            // Advance to tick 300 (first valid battlefield observation) with stationary pointer: tooltip appears cleanly.
            step1(300);
            assert.equal(env1.tip.hidden, false, 'tooltip must appear once valid battlefield frame begins at tick 300');
            assert.match(env1.tip.textContent, /Tile 50, 50/);
            assert.match(env1.tip.textContent, /Copper · Archer #7/);

            // Advance to tick 500: live-updates without moving mouse.
            step1(500);
            assert.equal(env1.tip.hidden, false);
            assert.match(env1.tip.textContent, /Widow · Pikeman #9/);

            // Seek back before first observation (tick 200): hides cleanly again.
            step1(200);
            assert.equal(env1.tip.hidden, true, 'seeking back before first world sample must hide tooltip');

            // Seek back onto valid coverage (tick 300) and then past worldEnd (tick 700).
            step1(300);
            assert.equal(env1.tip.hidden, false);
            step1(700);
            assert.equal(env1.tip.hidden, true, 'seeking past worldEnd must hide tooltip');
            env1.dispose();

            // 2. Tactical-only replay with synthetic clock frame at tick 100, zero-unit tactical chunk at tick 300,
            //    unit upsert at tick 400, tactical gap 450..490, and chunk at tick 500.
            const helperTactical = {
                schemaVersion: 3, matchId: 'tactical-only', map: 'Valley', recordingSeat: 2,
                clockMap: [[1, 100]], tick: 501, nativeTick: 600, frames: [],
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                economy: { samples: [{ seat: 2, tick: 100, gold: 100 }, { seat: 2, tick: 600, gold: 200 }] },
            };
            const tacticalOnly = {
                schemaVersion: 3, matchId: 'tactical-only', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 300]], tick: 201, nativeTick: 500, frames: [],
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                tactical: {
                    gaps: [{ start: 450, end: 490, reason: 'Thinned' }],
                    chunks: [
                        { tick: 300, units: [], samples: [{ tick: 400, upsert: [[1, 22, 50, 50, 7]] }] },
                        { tick: 500, units: [], samples: [] },
                    ],
                },
            };
            const env2 = createViewerEnv({ schemaVersion: 3, recordings: [helperTactical, tacticalOnly] });
            const pt2 = env2.tilePoint(50, 50);
            const step2 = tick => { const s = env2.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };

            env2.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt2.clientX, clientY: pt2.clientY, offsetX: pt2.px, offsetY: pt2.py });
            assert.equal(env2.tip.hidden, true, 'synthetic clock frame at tick 100 must not enable hover before first tactical chunk');
            step2(200);
            assert.equal(env2.tip.hidden, true);
            step2(300);
            assert.equal(env2.tip.hidden, false, 'valid tactical-only observation with zero units must show hover tooltip');
            assert.match(env2.tip.textContent, /Tile 50, 50/);
            step2(400);
            assert.equal(env2.tip.hidden, false);
            assert.match(env2.tip.textContent, /Copper · Archer #7/);
            step2(470);
            assert.equal(env2.tip.hidden, true, 'tactical-only gap with no world frame must hide tooltip');
            step2(500);
            assert.equal(env2.tip.hidden, false);
            step2(200);
            assert.equal(env2.tip.hidden, true, 'seeking back before first tactical chunk must hide tooltip');
            env2.dispose();
        """)

    def test_built_multitile_buildings_center_icons_and_hitboxes_on_observed_footprints(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.05) => Math.abs(a - b) <= tol;
            const rectRuns = (tick, id, x0, y0, w, h, kind = 6) =>
                Array.from({ length: h }, (_, dy) => [tick, y0 + dy, x0, x0 + w, kind, 8, id]);
            const playableRows = Array.from({ length: 100 }, (_, y) => [y, 0, 100]);
            const rec = {
                schemaVersion: 3, matchId: 'footprint-obs', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 201, nativeTick: 300,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        // 4x4 Hovel (kind 1) at (20,20) -> 20..23, 20..23 (center 21.5, 21.5)
                        ...rectRuns(100, 101, 20, 20, 4, 4),
                        // Non-square 5x3 Granary (kind 19) at (50,20) -> 50..54, 20..22 (center 52, 21),
                        // with row 23 east of the Hovel explicitly surveyed clear as open ground at tick 100.
                        ...rectRuns(100, 102, 50, 20, 5, 3),
                        [100, 23, 24, 100, 0, 8, 0],
                        // Unlinked 4x4 Barracks (kind 9, static 5x5) at (20,50) -> 20..23, 50..53 (center 21.5, 51.5),
                        // deliberately omitted from buildingStates so footprintAt().site is null, with surrounding
                        // column 24 and row 54 explicitly surveyed clear as open ground at tick 100.
                        ...rectRuns(100, 103, 20, 50, 4, 4),
                        [100, 50, 24, 100, 0, 8, 0], [100, 51, 24, 100, 0, 8, 0],
                        [100, 52, 24, 100, 0, 8, 0], [100, 53, 24, 100, 0, 8, 0],
                        [100, 54, 0, 100, 0, 8, 0],
                        // Slot reuse test: id=200 starts at (70,70) 4x4 at tick 100; at tick 200 it is lost
                        // (without clearing rows 70..73!) and slot 200 is reused at (70,80) 4x4.
                        ...rectRuns(100, 200, 70, 70, 4, 4),
                        ...rectRuns(200, 200, 70, 80, 4, 4),
                    ],
                },
                constructionChanges: [
                    [1, 1, 'built', 1, 20, 20],
                    [1, 1, 'built', 19, 50, 20],
                    [1, 1, 'built', 9, 20, 50],
                    [1, 1, 'built', 1, 70, 70],
                    [101, 1, 'lost', 1, 70, 70],
                    [101, 1, 'built', 1, 70, 80],
                ],
                frames: [
                    {
                        tick: 1, nativeTick: 100, worldRecorded: true,
                        buildings: [[1, 1, 20, 20], [1, 19, 50, 20], [1, 9, 20, 50], [1, 1, 70, 70]],
                        buildingStates: [
                            [1, 1, 20, 20, 101, 100, 0, 0, 0, 100, 9001, -1],
                            [1, 19, 50, 20, 102, 100, 0, 0, 0, 100, 9002, -1],
                            [1, 1, 70, 70, 200, 100, 0, 0, 0, 100, 9004, -1],
                        ],
                        troops: [],
                    },
                    {
                        tick: 101, nativeTick: 200, worldRecorded: true,
                        buildings: [[1, 1, 20, 20], [1, 19, 50, 20], [1, 9, 20, 50], [1, 1, 70, 80]],
                        buildingStates: [
                            [1, 1, 20, 20, 101, 100, 0, 0, 0, 100, 9001, -1],
                            [1, 19, 50, 20, 102, 100, 0, 0, 0, 100, 9002, -1],
                            [1, 1, 70, 80, 200, 100, 0, 0, 0, 100, 9005, -1],
                        ],
                        troops: [],
                    },
                ],
            };
            const { canvas, ctx, tip, ensure, tilePoint, dispose } = createViewerEnv([rec]);
            const pathDraws = () => ctx.ops.filter(o => o.op === 'fillPath');
            const hover = (tx, ty) => {
                const pt = tilePoint(tx, ty);
                canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const clickTile = (tx, ty) => {
                const pt = tilePoint(tx, ty);
                canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };

            // 1. 4x4 Hovel at (20,20): icon centered at (21.5, 21.5), NOT pinned to top-left (20, 20).
            const hovelCenter = tilePoint(21.5, 21.5), hovelCorner = tilePoint(20, 20);
            const draws = pathDraws();
            assert.ok(draws.some(o => near(o.x, hovelCenter.px) && near(o.y, hovelCenter.py)),
                '4x4 Hovel icon must be drawn at footprint center (21.5, 21.5)');
            assert.ok(!draws.some(o => near(o.x, hovelCorner.px) && near(o.y, hovelCorner.py)),
                '4x4 Hovel icon must NOT be pinned to top-left corner (20, 20)');

            // Hovering center (21,21) and bottom-right (23,23) identifies Hovel with the hovered tile coordinates.
            hover(21, 21);
            assert.equal(tip.hidden, false);
            assert.match(tip.textContent, /^Tile 21, 21 · Building footprint\nCopper · Hovel · Built/);
            hover(23, 23);
            assert.match(tip.textContent, /^Tile 23, 23 · Building footprint\nCopper · Hovel · Built/);

            // Clicking bottom-right corner selects the Hovel and centers the gold selection box on (21.5, 21.5).
            clickTile(23, 23);
            assert.equal(ensure('tile-name').textContent, 'Tile 23, 23');
            assert.match(ensure('site-name').textContent, /^Hovel/);
            const selRect = ctx.ops.find(o => o.op === 'strokeRect' && o.strokeStyle === '#ffdc87');
            assert.ok(selRect, 'selection highlight rectangle should be drawn');
            assert.ok(near(selRect.x + selRect.w / 2, hovelCenter.px) && near(selRect.y + selRect.h / 2, hovelCenter.py),
                'selection outline must be centered on (21.5, 21.5)');

            // 2. Non-square 5x3 Granary at (50,20): icon centered at (52, 21) from observed terrainRows, not static 4x4.
            const granaryCenter = tilePoint(52, 21), granaryStatic = tilePoint(51.5, 21.5);
            const drawsAfter = pathDraws();
            assert.ok(drawsAfter.some(o => near(o.x, granaryCenter.px) && near(o.y, granaryCenter.py)),
                '5x3 observed Granary icon must be centered on (52, 21)');
            assert.ok(!drawsAfter.some(o => near(o.x, granaryStatic.px) && near(o.y, granaryStatic.py)),
                'observed 5x3 Granary must prefer observed terrainRows bounds over static 4x4 fallback');
            hover(54, 22);
            assert.match(tip.textContent, /^Tile 54, 22 · Building footprint\nCopper · Granary · Built/);
            hover(54, 23);
            assert.doesNotMatch(tip.textContent, /Granary/);

            // 3. Unlinked 4x4 Barracks at (20,50) (no buildingStates row): icon centered on (21.5, 51.5),
            //    and hovering/clicking non-corner tile (22, 51) still identifies Copper · Barracks!
            const barracksCenter = tilePoint(21.5, 51.5);
            assert.ok(drawsAfter.some(o => near(o.x, barracksCenter.px) && near(o.y, barracksCenter.py)),
                'unlinked 4x4 Barracks icon must be centered on (21.5, 51.5)');
            hover(22, 51);
            assert.match(tip.textContent, /^Tile 22, 51 · Building footprint\nCopper · Barracks · Built/);
            clickTile(22, 51);
            assert.equal(ensure('tile-name').textContent, 'Tile 22, 51');
            assert.ok([...ensure('entity-picker').options].some(o => /Barracks · Copper/.test(o.textContent)),
                'inspectTile must include Barracks for non-corner tile click even when footprint ID is unlinked');
            assert.doesNotMatch(ensure('entity-detail').textContent, /footprint extent unrecorded/);

            // 4. Native slot reuse at tick 200: stale runs at (70..73, 70..73) must NOT stretch/teleport new Hovel at (70,80).
            const scrub = ensure('scrub');
            scrub.value = '200';
            scrub.dispatchEvent({ type: 'input' });
            const reusedCenter = tilePoint(71.5, 81.5);
            const draws200 = pathDraws();
            assert.ok(draws200.some(o => near(o.x, reusedCenter.px) && near(o.y, reusedCenter.py)),
                'reused native buildingId must cluster only runs attached to (70, 80) -> center (71.5, 81.5)');
            hover(73, 83);
            assert.match(tip.textContent, /^Tile 73, 83 · Building footprint\nCopper · Hovel · Built/);
            // Scrub back to tick 100: footprint cache refreshes cleanly to the original (70,70) Hovel.
            scrub.value = '100';
            scrub.dispatchEvent({ type: 'input' });
            const origReusedCenter = tilePoint(71.5, 71.5);
            assert.ok(pathDraws().some(o => near(o.x, origReusedCenter.px) && near(o.y, origReusedCenter.py)),
                'scrubbing back to tick 100 must restore original (70,70) Hovel footprint center');
            dispose();

            // 5. Partial-row overwrite without playableRows: newer run with structureId=0 supersedes older footprint rows.
            const partialRec = {
                schemaVersion: 3, matchId: 'partial-overwrite', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        ...rectRuns(100, 301, 40, 40, 4, 4),
                        // At tick 200, partial rows clear y=42 and y=43 back to open ground (structureId 0).
                        [200, 42, 40, 44, 0, 8, 0],
                        [200, 43, 40, 44, 0, 8, 0],
                    ],
                },
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 1, 40, 40]], buildingStates: [[1, 1, 40, 40, 301, 100, 0, 0, 0, 100, 9101, -1]], troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 1, 40, 40]], buildingStates: [[1, 1, 40, 40, 301, 100, 0, 0, 0, 100, 9101, -1]], troops: [] },
                ],
            };
            const envP = createViewerEnv([partialRec]);
            const pScrub = envP.ensure('scrub');
            pScrub.value = '200';
            pScrub.dispatchEvent({ type: 'input' });
            const shrunkCenter = envP.tilePoint(41.5, 40.5);
            assert.ok(envP.ctx.ops.filter(o => o.op === 'fillPath').some(o => near(o.x, shrunkCenter.px) && near(o.y, shrunkCenter.py)),
                'partial terrain overwrite clearing bottom rows must shrink observed footprint to active rows (40..41)');
            envP.dispose();
        """)

    def test_planned_lost_and_fortification_footprints_fallback_and_non_regression(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.05) => Math.abs(a - b) <= tol;
            const rec = {
                schemaVersion: 3, matchId: 'footprint-fallback', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    [1, 1, 'plan', 19, 20, 20],              // Planned 4x4 Granary -> center (21.5, 21.5)
                    [1, 1, 'built', 8, 40, 20],              // Built then lost 5x5 Mercenary post -> center (42, 22)
                    [101, 1, 'lost', 8, 40, 20],
                    [1, 1, 'built', 41, 60, 20],             // 7x7 Keep -> center (63, 23)
                    [1, 1, 'built', 73, 63, 27],             // 1x1 Keep doorway directly south of Keep -> exact (63, 27)
                    [1, 1, 'built', 77, 20, 60],             // 6x6 Square Tower -> center (22.5, 62.5)
                    [1, 1, 'built', 10, 40, 60],             // 2x2 Stockpile quad -> center (40.5, 60.5)
                    [1, 1, 'built', 10, 43, 60],             // Adjacent 2x2 Stockpile quad -> center (43.5, 60.5)
                    [1, 1, 'built', -25, 60, 60],            // 1x1 Stone wall -> exact (60, 60)
                    [1, 1, 'plan', -27, 65, 60, 70, 60],     // Multi-tile planned stairs line (65,60)->(70,60)
                    [1, 1, 'built', 999, 80, 60],            // Unknown kind -> fallback 1x1 at (80, 60)
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 8, 40, 20], [1, 41, 60, 20], [1, 73, 63, 27], [1, 77, 20, 60], [1, 10, 40, 60], [1, 10, 43, 60], [1, 999, 80, 60]], troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 41, 60, 20], [1, 73, 63, 27], [1, 77, 20, 60], [1, 10, 40, 60], [1, 10, 43, 60], [1, 999, 80, 60]], troops: [] },
                ],
            };
            const { canvas, ctx, tip, ensure, tilePoint, dispose } = createViewerEnv([rec]);
            const hover = (tx, ty) => {
                const pt = tilePoint(tx, ty);
                canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const clickTile = (tx, ty) => {
                const pt = tilePoint(tx, ty);
                canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };

            // Show lost sites and advance to tick 200.
            ensure('show-losses').checked = true;
            const scrub = ensure('scrub');
            scrub.value = '200';
            scrub.dispatchEvent({ type: 'input' });

            // 1. Planned 4x4 Granary (no terrainRows) uses known [4,4] fallback -> center (21.5, 21.5).
            const granaryCenter = tilePoint(21.5, 21.5);
            assert.ok(ctx.ops.some(o => o.op === 'strokePath' && near(o.x, granaryCenter.px) && near(o.y, granaryCenter.py)),
                'planned 4x4 Granary icon must be centered on (21.5, 21.5)');
            hover(23, 23);
            assert.match(tip.textContent, /^Tile 23, 23\nCopper · Granary · Plan/);
            clickTile(23, 23);
            assert.ok([...ensure('entity-picker').options].some(o => /Granary · Copper/.test(o.textContent)),
                'inspectTile must match planned Granary on bottom-right tile (23, 23)');
            assert.doesNotMatch(ensure('entity-detail').textContent, /footprint extent unrecorded/);

            // 2. Lost 5x5 Mercenary post at (40,20): icon, drawConstruction X, and highlightCombat X all centered at (42, 22).
            const postCenter = tilePoint(42, 22);
            assert.ok(ctx.ops.some(o => o.op === 'strokePath' && near(o.x, postCenter.px) && near(o.y, postCenter.py)),
                'lost 5x5 Mercenary post icon must be centered on (42, 22)');
            const hasCrossAt = (pt, half) => ctx.ops.some(o => o.op === 'stroke' && o.path.length === 4 &&
                near(o.path[0][1], pt.px - half) && near(o.path[0][2], pt.py - half) &&
                near(o.path[1][1], pt.px + half) && near(o.path[1][2], pt.py + half));
            assert.ok(hasCrossAt(postCenter, 3), 'drawConstruction lost X marker must be centered on (42, 22)');
            assert.ok(hasCrossAt(postCenter, 4), 'highlightCombat site-loss X marker must be centered on (42, 22)');
            hover(44, 24);
            assert.match(tip.textContent, /^Tile 44, 24\nCopper · Mercenary post · Lost/);

            // 3. 7x7 Keep at (60,20): centered at (63, 23) with NO duplicate castle icon left at top-left (60, 20).
            const keepCenter = tilePoint(63, 23), keepCorner = tilePoint(60, 20);
            const castleDraws = ctx.ops.filter(o => o.op === 'fillPath' && o.d.startsWith('M-12 9'));
            assert.ok(castleDraws.length >= 2, 'drawConstruction and labelKeeps should both draw the keep castle icon');
            assert.ok(castleDraws.every(o => near(o.x, keepCenter.px) && near(o.y, keepCenter.py)),
                'every keep castle icon must sit at keep footprint center (63, 23), never top-left (60, 20)');
            assert.ok(!castleDraws.some(o => near(o.x, keepCorner.px) && near(o.y, keepCorner.py)));
            hover(66, 26);
            assert.match(tip.textContent, /^Tile 66, 26\nCopper · Keep · Built/);
            hover(63, 27);
            assert.match(tip.textContent, /^Tile 63, 27\nCopper · Keep doorway · Built/);

            // 4. 6x6 Square Tower at (20,60): centered at (22.5, 62.5), no regression.
            const towerCenter = tilePoint(22.5, 62.5);
            assert.ok(ctx.ops.some(o => o.op === 'translate' && near(o.x, towerCenter.px) && near(o.y, towerCenter.py)),
                '6x6 Square Tower must remain centered at (22.5, 62.5)');
            hover(25, 65);
            assert.match(tip.textContent, /^Tile 25, 65\nCopper · Square Tower · Built/);

            // 5. Adjacent 2x2 Stockpile quads at (40,60) and (43,60): centered at (40.5, 60.5) and (43.5, 60.5).
            const sp1 = tilePoint(40.5, 60.5), sp2 = tilePoint(43.5, 60.5);
            const fills = ctx.ops.filter(o => o.op === 'fillPath');
            assert.ok(fills.some(o => near(o.x, sp1.px) && near(o.y, sp1.py)), 'first 2x2 stockpile quad centered at (40.5, 60.5)');
            assert.ok(fills.some(o => near(o.x, sp2.px) && near(o.y, sp2.py)), 'second 2x2 stockpile quad centered at (43.5, 60.5)');
            hover(41, 61);
            assert.match(tip.textContent, /^Tile 41, 61\nCopper · Stockpile · Built/);

            // 6. 1x1 Wall at (60,60) and multi-tile planned stairs line (65,60)->(70,60): no regression.
            const wallPt = tilePoint(60, 60), stairStart = tilePoint(65, 60), stairEnd = tilePoint(70, 60);
            assert.ok(ctx.ops.some(o => o.op === 'translate' && near(o.x, wallPt.px) && near(o.y, wallPt.py)),
                '1x1 masonry tile must stay anchored at exact tile (60, 60)');
            assert.ok(ctx.ops.some(o => o.op === 'stroke' && o.path.length === 2 &&
                near(o.path[0][1], stairStart.px) && near(o.path[0][2], stairStart.py) &&
                near(o.path[1][1], stairEnd.px) && near(o.path[1][2], stairEnd.py)),
                'multi-tile planned stairs line segment must still draw from (65,60) to (70,60)');

            // 7. Unknown kind (999) falls back cleanly to 1x1 at (80,60) and reports footprint extent unrecorded in inspectTile.
            const unkPt = tilePoint(80, 60);
            assert.ok(fills.some(o => near(o.x, unkPt.px) && near(o.y, unkPt.py)),
                'unknown structure kind must fall back to 1x1 at (80, 60)');
            clickTile(80, 60);
            assert.match(ensure('entity-detail').textContent, /footprint extent unrecorded/);
            dispose();
        """)

    def test_partial_survey_adjacent_slot_reuse_and_same_origin_replacement(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.05) => Math.abs(a - b) <= tol;
            const fullRowRuns = (tick, y, id, x0, w) => [
                ...(x0 > 0 ? [[tick, y, 0, x0, 0, 8, 0]] : []),
                [tick, y, x0, x0 + w, 6, 8, id],
                ...(x0 + w < 100 ? [[tick, y, x0 + w, 100, 0, 8, 0]] : []),
            ];
            const rectRuns = (tick, id, x0, y0, w, h) =>
                Array.from({ length: h }, (_, dy) => [tick, y0 + dy, x0, x0 + w, 6, 8, id]);
            const playableRows = Array.from({ length: 100 }, (_, y) => [y, 0, 100]);

            // 1A. Full-width 16-row survey band straddling: 4x4 Copper Hovel at (20,31) (rows 31..34).
            // Tick 100 surveys open ground on rows 31..34; tick 200 builds Hovel (unsurveyed yet);
            // tick 300 band 16..31 refreshes ONLY row 31; tick 400 band 32..47 refreshes rows 32..34.
            // Also tests deduplicated coverage-only explicit clear for a 5x3 Granary at (50,20):
            // row 23 stays open ground from tick 100, and at tick 400 coverage re-confirms row 23 clear.
            const bandRec = {
                schemaVersion: 3, matchId: 'band-straddle', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 301, nativeTick: 400,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        [100, 20, 0, 100, 0, 8, 0], [100, 21, 0, 100, 0, 8, 0],
                        [100, 22, 0, 100, 0, 8, 0], [100, 23, 0, 100, 0, 8, 0],
                        [100, 31, 0, 100, 0, 8, 0], [100, 32, 0, 100, 0, 8, 0],
                        [100, 33, 0, 100, 0, 8, 0], [100, 34, 0, 100, 0, 8, 0],
                        ...fullRowRuns(300, 31, 101, 20, 4),
                        ...fullRowRuns(300, 20, 102, 50, 5),
                        ...fullRowRuns(300, 21, 102, 50, 5),
                        ...fullRowRuns(300, 22, 102, 50, 5),
                        ...fullRowRuns(400, 32, 101, 20, 4),
                        ...fullRowRuns(400, 33, 101, 20, 4),
                        ...fullRowRuns(400, 34, 101, 20, 4),
                    ],
                    coverage: [
                        [100, 20, 0, 100], [100, 21, 0, 100], [100, 22, 0, 100], [100, 23, 0, 100],
                        [100, 31, 0, 100], [100, 32, 0, 100], [100, 33, 0, 100], [100, 34, 0, 100],
                        [300, 20, 0, 100], [300, 21, 0, 100], [300, 22, 0, 100], [300, 31, 0, 100],
                        // Row 23 signature is unchanged open ground at tick 400 -> coverage-only confirmation.
                        [400, 23, 0, 100],
                        [400, 32, 0, 100], [400, 33, 0, 100], [400, 34, 0, 100],
                    ],
                },
                constructionChanges: [
                    [101, 1, 'built', 1, 20, 31],
                    [101, 1, 'built', 19, 50, 20],
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], buildingStates: [], troops: [] },
                    {
                        tick: 101, nativeTick: 200, worldRecorded: true,
                        buildings: [[1, 1, 20, 31], [1, 19, 50, 20]],
                        buildingStates: [
                            [1, 1, 20, 31, 101, 100, 0, 0, 0, 100, 9001, -1],
                            [1, 19, 50, 20, 102, 100, 0, 0, 0, 100, 9002, -1],
                        ],
                        troops: [],
                    },
                    {
                        tick: 201, nativeTick: 300, worldRecorded: true,
                        buildings: [[1, 1, 20, 31], [1, 19, 50, 20]],
                        buildingStates: [
                            [1, 1, 20, 31, 101, 100, 0, 0, 0, 100, 9001, -1],
                            [1, 19, 50, 20, 102, 100, 0, 0, 0, 100, 9002, -1],
                        ],
                        troops: [],
                    },
                    {
                        tick: 301, nativeTick: 400, worldRecorded: true,
                        buildings: [[1, 1, 20, 31], [1, 19, 50, 20]],
                        buildingStates: [
                            [1, 1, 20, 31, 101, 100, 0, 0, 0, 100, 9001, -1],
                            [1, 19, 50, 20, 102, 100, 0, 0, 0, 100, 9002, -1],
                        ],
                        troops: [],
                    },
                ],
            };
            const envBand = createViewerEnv([bandRec]);
            const stepBand = tick => { const s = envBand.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            const hoverBand = (tx, ty) => {
                const pt = envBand.tilePoint(tx, ty);
                envBand.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const clickBand = (tx, ty) => {
                const pt = envBand.tilePoint(tx, ty);
                envBand.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };
            const hovelBandCenter = envBand.tilePoint(21.5, 32.5);
            const hovelRow31Center = envBand.tilePoint(21.5, 31);
            for (const tick of [200, 300, 400]) {
                stepBand(tick);
                const draws = envBand.ctx.ops.filter(o => o.op === 'fillPath');
                assert.ok(draws.some(o => near(o.x, hovelBandCenter.px) && near(o.y, hovelBandCenter.py)),
                    'Hovel straddling 16-row survey band must stay centered on (21.5, 32.5) at tick ' + tick);
                assert.ok(!draws.some(o => near(o.x, hovelRow31Center.px) && near(o.y, hovelRow31Center.py)),
                    'Hovel must NOT collapse to row 31 center (21.5, 31) at tick ' + tick);
                hoverBand(23, 34);
                assert.match(envBand.tip.textContent, /Copper · Hovel · Built/,
                    'bottom-right tile (23, 34) must hover-match Copper Hovel at tick ' + tick);
                clickBand(23, 34);
                assert.match(envBand.ensure('site-name').textContent, /^Hovel/,
                    'clicking (23, 34) must select Copper Hovel at tick ' + tick);
                assert.ok([...envBand.ensure('entity-picker').options].some(o => /Hovel · Copper/.test(o.textContent)),
                    'inspectTile at (23, 34) must list Copper Hovel at tick ' + tick);
            }
            // Granary at (50,20): at tick 300 row 23 is still unsurveyed since builtTick 200 -> preserved (52, 21.5);
            // at tick 400 coverage confirms row 23 clear -> shrinks cleanly to observed 5x3 (52, 21).
            stepBand(300);
            const granPartial = envBand.tilePoint(52, 21.5);
            assert.ok(envBand.ctx.ops.filter(o => o.op === 'fillPath').some(o => near(o.x, granPartial.px) && near(o.y, granPartial.py)),
                'Granary with unsurveyed row 23 must preserve expected y=23 until surveyed');
            hoverBand(52, 23);
            assert.match(envBand.tip.textContent, /Copper · Granary · Built/);
            stepBand(400);
            const granCleared = envBand.tilePoint(52, 21);
            assert.ok(envBand.ctx.ops.filter(o => o.op === 'fillPath').some(o => near(o.x, granCleared.px) && near(o.y, granCleared.py)),
                'Granary must honor deduplicated coverage-only clear on row 23 -> observed 5x3 center (52, 21)');
            hoverBand(52, 23);
            assert.doesNotMatch(envBand.tip.textContent, /Granary/,
                'explicitly cleared row 23 must no longer hit Granary');
            envBand.dispose();

            // 1B. Partial survey without prior rows: 4x4 Copper Hovel at (20,31) has only row 31 surveyed at tick 100,
            // and rows 32..34 arrive in the next band at tick 200.
            const partialBandRec = {
                schemaVersion: 3, matchId: 'partial-band-only', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        [100, 31, 20, 24, 6, 8, 101],
                        ...rectRuns(200, 101, 20, 32, 4, 3),
                    ],
                },
                constructionChanges: [[1, 1, 'built', 1, 20, 31]],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 1, 20, 31]], buildingStates: [[1, 1, 20, 31, 101, 100, 0, 0, 0, 100, 9011, -1]], troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 1, 20, 31]], buildingStates: [[1, 1, 20, 31, 101, 100, 0, 0, 0, 100, 9011, -1]], troops: [] },
                ],
            };
            const envPB = createViewerEnv([partialBandRec]);
            const pbCenter = envPB.tilePoint(21.5, 32.5);
            for (const tick of [100, 200]) {
                const s = envPB.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' });
                assert.ok(envPB.ctx.ops.filter(o => o.op === 'fillPath').some(o => near(o.x, pbCenter.px) && near(o.y, pbCenter.py)),
                    '4x4 Hovel with only row 31 surveyed must remain centered at (21.5, 32.5) at tick ' + tick);
                const pt = envPB.tilePoint(23, 34);
                envPB.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
                assert.match(envPB.tip.textContent, /Copper · Hovel · Built/);
                envPB.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
                assert.match(envPB.ensure('site-name').textContent, /^Hovel/);
            }
            envPB.dispose();

            // 2. Adjacent native-slot reuse across adjoining survey bands AND directly touching reuse:
            //    - Slot 301 at (30,28) (y=28..31) surveyed at tick 100, lost at tick 200; replacement
            //      with different serial built at (30,32) (y=32..35) at tick 200; band 32..47 refreshes
            //      y=32..35 at tick 300 while y=28..31 stays stale tick-100 slot 301.
            //    - Slot 200 at (70,70) (y=70..73) surveyed at tick 100, lost at tick 200; replacement
            //      built directly adjacent at (70,74) (y=74..77) and surveyed at tick 200.
            const adjRec = {
                schemaVersion: 3, matchId: 'adjacent-slot-reuse', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 201, nativeTick: 300,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        ...rectRuns(100, 301, 30, 28, 4, 4),
                        ...rectRuns(300, 301, 30, 32, 4, 4),
                        ...rectRuns(100, 200, 70, 70, 4, 4),
                        ...rectRuns(200, 200, 70, 74, 4, 4),
                    ],
                },
                constructionChanges: [
                    [1, 1, 'built', 1, 30, 28],
                    [101, 1, 'lost', 1, 30, 28],
                    [101, 1, 'built', 1, 30, 32],
                    [1, 1, 'built', 1, 70, 70],
                    [101, 1, 'lost', 1, 70, 70],
                    [101, 1, 'built', 1, 70, 74],
                ],
                frames: [
                    {
                        tick: 1, nativeTick: 100, worldRecorded: true,
                        buildings: [[1, 1, 30, 28], [1, 1, 70, 70]],
                        buildingStates: [
                            [1, 1, 30, 28, 301, 100, 0, 0, 0, 100, 9101, -1],
                            [1, 1, 70, 70, 200, 100, 0, 0, 0, 100, 9201, -1],
                        ],
                        troops: [],
                    },
                    {
                        tick: 101, nativeTick: 200, worldRecorded: true,
                        buildings: [[1, 1, 30, 32], [1, 1, 70, 74]],
                        buildingStates: [
                            [1, 1, 30, 32, 301, 100, 0, 0, 0, 100, 9102, -1],
                            [1, 1, 70, 74, 200, 100, 0, 0, 0, 100, 9202, -1],
                        ],
                        troops: [],
                    },
                    {
                        tick: 201, nativeTick: 300, worldRecorded: true,
                        buildings: [[1, 1, 30, 32], [1, 1, 70, 74]],
                        buildingStates: [
                            [1, 1, 30, 32, 301, 100, 0, 0, 0, 100, 9102, -1],
                            [1, 1, 70, 74, 200, 100, 0, 0, 0, 100, 9202, -1],
                        ],
                        troops: [],
                    },
                ],
            };
            const envAdj = createViewerEnv([adjRec]);
            const stepAdj = tick => { const s = envAdj.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            const hoverAdj = (tx, ty) => {
                const pt = envAdj.tilePoint(tx, ty);
                envAdj.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const repl301Center = envAdj.tilePoint(31.5, 33.5);
            const merged301Bad = envAdj.tilePoint(31.5, 31.5);
            const old301Center = envAdj.tilePoint(31.5, 29.5);
            const repl200Center = envAdj.tilePoint(71.5, 75.5);
            const merged200Bad = envAdj.tilePoint(71.5, 73.5);
            for (const tick of [200, 300]) {
                stepAdj(tick);
                const draws = envAdj.ctx.ops.filter(o => o.op === 'fillPath');
                assert.ok(draws.some(o => near(o.x, repl301Center.px) && near(o.y, repl301Center.py)),
                    'adjacent slot-301 replacement must center at (31.5, 33.5) at tick ' + tick);
                assert.ok(!draws.some(o => near(o.x, merged301Bad.px) && near(o.y, merged301Bad.py)),
                    'adjacent slot-301 replacement must NOT merge with stale y=28..31 into 4x8 center (31.5, 31.5) at tick ' + tick);
                assert.ok(!draws.some(o => near(o.x, old301Center.px) && near(o.y, old301Center.py)),
                    'adjacent slot-301 replacement must NOT attach to old y=28..31 center (31.5, 29.5) at tick ' + tick);
                assert.ok(draws.some(o => near(o.x, repl200Center.px) && near(o.y, repl200Center.py)),
                    'adjacent slot-200 replacement at (70,74) must center at (71.5, 75.5) at tick ' + tick);
                assert.ok(!draws.some(o => near(o.x, merged200Bad.px) && near(o.y, merged200Bad.py)),
                    'adjacent slot-200 replacement must NOT merge with stale y=70..73 at tick ' + tick);
                hoverAdj(33, 35);
                assert.match(envAdj.tip.textContent, /Copper · Hovel · Built/,
                    'replacement tile (33, 35) must identify Copper Hovel at tick ' + tick);
                hoverAdj(33, 28);
                assert.doesNotMatch(envAdj.tip.textContent, /Hovel/,
                    'stale old tile (33, 28) must NOT identify replacement or lost Hovel with losses off at tick ' + tick);
            }
            envAdj.dispose();

            // 3. Same-origin replacement with deferred terrain refresh:
            //    - (20,20): Copper 4x4 Hovel (id=101, serial=9001) at tick 100 -> lost at tick 200,
            //      replaced by Terra 4x4 Granary (id=102, serial=9002) at (20,20) with no terrain refresh.
            //    - (50,50): Copper 4x4 Hovel (id=105, serial=9051) at tick 100 -> lost & rebuilt at (50,50)
            //      as Copper 4x4 Hovel (id=106, serial=9052) at tick 200 with no terrain refresh.
            const replRec = {
                schemaVersion: 3, matchId: 'same-origin-replace', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Terra' }],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        ...rectRuns(100, 101, 20, 20, 4, 4),
                        ...rectRuns(100, 105, 50, 50, 4, 4),
                    ],
                },
                constructionChanges: [
                    [1, 1, 'built', 1, 20, 20],
                    [101, 1, 'lost', 1, 20, 20],
                    [101, 2, 'built', 19, 20, 20],
                    [1, 1, 'built', 1, 50, 50],
                    [101, 1, 'lost', 1, 50, 50],
                    [101, 1, 'built', 1, 50, 50],
                ],
                frames: [
                    {
                        tick: 1, nativeTick: 100, worldRecorded: true,
                        buildings: [[1, 1, 20, 20], [1, 1, 50, 50]],
                        buildingStates: [
                            [1, 1, 20, 20, 101, 100, 0, 0, 0, 100, 9001, -1],
                            [1, 1, 50, 50, 105, 100, 0, 0, 0, 100, 9051, -1],
                        ],
                        troops: [],
                    },
                    {
                        tick: 101, nativeTick: 200, worldRecorded: true,
                        buildings: [[2, 19, 20, 20], [1, 1, 50, 50]],
                        buildingStates: [
                            [2, 19, 20, 20, 102, 100, 0, 0, 0, 100, 9002, -1],
                            [1, 1, 50, 50, 106, 100, 0, 0, 0, 100, 9052, -1],
                        ],
                        troops: [],
                    },
                ],
            };
            const envRepl = createViewerEnv([replRec]);
            const hoverRepl = (tx, ty) => {
                const pt = envRepl.tilePoint(tx, ty);
                envRepl.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const clickRepl = (tx, ty) => {
                const pt = envRepl.tilePoint(tx, ty);
                envRepl.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };
            envRepl.ensure('show-losses').checked = false;
            const rScrub = envRepl.ensure('scrub');
            rScrub.value = '200';
            rScrub.dispatchEvent({ type: 'input' });

            // With losses disabled: hovering and clicking (23, 23) must resolve to Terra's Granary, NOT Copper's lost Hovel.
            hoverRepl(23, 23);
            assert.match(envRepl.tip.textContent, /^Tile 23, 23 · Building footprint\nTerra · Granary · Built/);
            assert.doesNotMatch(envRepl.tip.textContent, /Copper · Hovel/);
            clickRepl(23, 23);
            assert.match(envRepl.ensure('site-name').textContent, /^Granary/,
                'clicking (23, 23) must select Terra Granary, not stale Copper Hovel');
            const picker = envRepl.ensure('entity-picker');
            assert.match(picker.options.find(o => o.value === picker.value)?.textContent || '', /Granary · Terra/,
                'entity-picker must default to current occupant Granary · Terra');
            const priorOpt = picker.options.find(o => /Hovel · Copper.*prior survey/.test(o.textContent));
            assert.ok(priorOpt, 'historical terrain survey evidence for Copper Hovel must remain available in entity-picker');
            picker.value = priorOpt.value;
            picker.dispatchEvent({ type: 'change' });
            assert.match(envRepl.ensure('entity-detail').textContent, /Native structure #101.*no longer standing/);

            // With losses enabled: Terra's built Granary still beats Copper's lost Hovel on hover & click.
            envRepl.ensure('show-losses').checked = true;
            envRepl.ensure('show-losses').dispatchEvent({ type: 'change' });
            hoverRepl(23, 23);
            assert.match(envRepl.tip.textContent, /^Tile 23, 23 · Building footprint\nTerra · Granary · Built/);
            clickRepl(23, 23);
            assert.match(envRepl.ensure('site-name').textContent, /^Granary/);

            // Same-owner same-kind rebuild at (50, 50) with deferred terrain: selects current rebuilt Hovel
            // and retains prior survey evidence for superseded instance #105.
            envRepl.ensure('show-losses').checked = false;
            envRepl.ensure('show-losses').dispatchEvent({ type: 'change' });
            hoverRepl(53, 53);
            assert.match(envRepl.tip.textContent, /^Tile 53, 53 · Building footprint\nCopper · Hovel · Built/);
            clickRepl(53, 53);
            assert.match(envRepl.ensure('site-name').textContent, /^Hovel/);
            assert.equal(picker.value, '1/1/50/50/50/50');
            const supersededOpt = picker.options.find(o => /Hovel · Copper.*prior survey/.test(o.textContent));
            assert.ok(supersededOpt, 'prior survey evidence must remain available when same-origin site was rebuilt');
            picker.value = supersededOpt.value;
            picker.dispatchEvent({ type: 'change' });
            assert.match(envRepl.ensure('entity-detail').textContent, /Native structure #105.*superseded/);
            envRepl.dispose();
        """)

    def test_terrain_high_contrast_colors_elevation_patterns_and_labels_legacy_and_new(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.2) => Math.abs(a - b) <= tol;
            const playable100 = Array.from({ length: 100 }, (_, y) => [y, 0, 100]);

            // 1. Legacy replay WITHOUT code 5 (Trees) and with classic legend ('2': 'Oasis', '8': 'Moat').
            const legacyRec = {
                schemaVersion: 3, matchId: 'terrain-legacy', map: 'Reedwater', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows: playable100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: {
                        '-1': 'Unobserved', '0': 'Open ground', '1': 'Blocked ground',
                        '2': 'Oasis', '3': 'Stone', '4': 'Iron',
                        '6': 'Building footprint', '7': 'Masonry', '8': 'Moat',
                    },
                    runs: [
                        [100, 10, 0, 100, 0, 8, 0],  // Open ground
                        [100, 20, 0, 100, 1, 8, 0],  // Blocked ground (cliffs)
                        [100, 30, 0, 100, 2, 8, 0],  // Oasis -> Fertile farmland (oasis)
                        [100, 40, 0, 100, 3, 8, 0],  // Stone
                        [100, 50, 0, 100, 4, 8, 0],  // Iron
                        [100, 60, 0, 100, 8, 8, 0],  // Moat
                    ],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envLeg = createViewerEnv([legacyRec]);
            const baseFillAtRow = (env, y) => {
                const pt = env.tilePoint(0, y);
                const matches = env.ctx.ops.filter(o => o.op === 'fillRect' && typeof o.fillStyle === 'string' &&
                    o.fillStyle.startsWith('#') && near(o.y + o.h / 2, pt.py, 1.5) && o.w > 200);
                return matches.length ? matches.at(-1).fillStyle : null;
            };
            const legacyColors = {
                open: baseFillAtRow(envLeg, 10),
                cliff: baseFillAtRow(envLeg, 20),
                fertile: baseFillAtRow(envLeg, 30),
                stone: baseFillAtRow(envLeg, 40),
                iron: baseFillAtRow(envLeg, 50),
                moat: baseFillAtRow(envLeg, 60),
            };
            for (const [k, v] of Object.entries(legacyColors)) {
                assert.ok(v, 'legacy terrain row must paint a hex color for ' + k);
            }
            assert.equal(new Set(Object.values(legacyColors)).size, 6,
                'open, cliff, fertile, stone, iron, and moat must all have distinct colors: ' + JSON.stringify(legacyColors));

            // Tooltips and tile inspector must clearly label Fertile farmland (oasis), Stone, Iron, Dug moat, Cliffs.
            const hover = (env, tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const click = (env, tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };
            hover(envLeg, 50, 30);
            assert.match(envLeg.tip.textContent, /Fertile farmland \(oasis\)/);
            click(envLeg, 50, 30);
            assert.match(envLeg.ensure('tile-state').textContent, /Fertile farmland \(oasis\)/);

            hover(envLeg, 50, 40);
            assert.match(envLeg.tip.textContent, /Stone/i);
            hover(envLeg, 50, 50);
            assert.match(envLeg.tip.textContent, /Iron/i);
            hover(envLeg, 50, 60);
            assert.match(envLeg.tip.textContent, /Dug moat/i);
            click(envLeg, 50, 60);
            assert.match(envLeg.ensure('tile-state').textContent, /Observed moat/);
            hover(envLeg, 50, 20);
            assert.match(envLeg.tip.textContent, /cliffs/i);

            // Terrain key renders expected items (without Pitch) and toggles cleanly via #toggle-terrain-key.
            const terrainKey = envLeg.ensure('terrain-key');
            const swatchKinds = terrainKey.children.map(el => el.dataset.terrain);
            assert.deepEqual(swatchKinds, ['fertile', 'stone', 'iron', 'trees', 'water', 'moat', 'cliff']);
            const fertileSwatchText = terrainKey.children[0].children.map(c => c.textContent).join('');
            assert.match(fertileSwatchText, /Fertile farmland \(oasis\)/);
            const toggleBtn = envLeg.ensure('toggle-terrain-key');
            assert.equal(terrainKey.hidden, false);
            toggleBtn.click();
            assert.equal(terrainKey.hidden, true);
            assert.equal(toggleBtn.attributes['aria-pressed'], 'false');
            toggleBtn.click();
            assert.equal(terrainKey.hidden, false);
            assert.equal(toggleBtn.attributes['aria-pressed'], 'true');
            envLeg.dispose();

            // 2. New replay WITH code 5 (Trees/Forest), Natural Water vs Dug Moat, Pitch, and multi-elevation cliffs.
            const newRec = {
                schemaVersion: 3, matchId: 'terrain-new', map: 'Highlands', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows: playable100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: {
                        '-1': 'Unobserved', '0': 'Open ground', '1': 'Blocked ground',
                        '2': 'Oasis', '3': 'Stone', '4': 'Iron', '5': 'Trees',
                        '6': 'Building footprint', '7': 'Masonry', '8': 'Moat',
                        '9': 'River water', '10': 'Pitch',
                    },
                    runs: [
                        [100, 10, 0, 100, 0, 8, 0],    // Open lowland
                        [100, 15, 0, 100, 1, 8, 0],    // Low cliff
                        [100, 20, 0, 100, 1, 128, 0],  // High plateau cliff
                        [100, 30, 0, 100, 2, 8, 0],    // Fertile farmland (oasis)
                        [100, 40, 0, 100, 3, 24, 0],   // Stone
                        [100, 50, 0, 100, 4, 24, 0],   // Iron
                        [100, 60, 0, 100, 5, 8, 0],    // Trees / forest
                        [100, 70, 0, 100, 9, 0, 0],    // Natural river water
                        [100, 80, 0, 100, 8, 8, 0],    // Dug moat
                        [100, 90, 0, 100, 10, 8, 0],   // Pitch
                    ],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envNew = createViewerEnv([newRec]);
            const newColors = {
                open: baseFillAtRow(envNew, 10),
                cliffLow: baseFillAtRow(envNew, 15),
                cliffHigh: baseFillAtRow(envNew, 20),
                fertile: baseFillAtRow(envNew, 30),
                stone: baseFillAtRow(envNew, 40),
                iron: baseFillAtRow(envNew, 50),
                trees: baseFillAtRow(envNew, 60),
                water: baseFillAtRow(envNew, 70),
                moat: baseFillAtRow(envNew, 80),
                pitch: baseFillAtRow(envNew, 90),
            };
            assert.equal(new Set(Object.values(newColors)).size, 10,
                'all 10 terrain/elevation states (including low vs high cliffs, trees, natural water vs dug moat, pitch) must render distinct colors: ' + JSON.stringify(newColors));
            assert.notEqual(newColors.water, newColors.moat, 'natural water and dug moat must have distinct colors');
            assert.notEqual(newColors.fertile, newColors.trees, 'fertile farmland and trees/forest must have distinct colors');
            assert.notEqual(newColors.cliffLow, newColors.cliffHigh, 'cliff height r[5] must modulate cliff elevation shading');

            // Zoomed-in scale (~5.58 >= 2.5) must overlay world-locked CanvasPattern textures on resource/terrain rows.
            const patternOps = envNew.ctx.ops.filter(o => o.op === 'fillRect' && o.fillStyle && o.fillStyle.__pattern);
            assert.ok(patternOps.length >= 8, 'zoomed-in view should overlay canvas textures on terrain/resource runs');
            const distinctPatterns = new Set(patternOps.map(o => o.fillStyle));
            assert.ok(distinctPatterns.size >= 8, 'each patterned terrain kind should bind its own pre-allocated CanvasPattern');
            assert.ok(patternOps.every(o => o.fillStyle.matrix && o.fillStyle.matrix.a > 0),
                'patterns should update world-locked transform matrix');

            // Hover & click labels for Trees, River water, Dug moat, Pitch.
            hover(envNew, 50, 60);
            assert.match(envNew.tip.textContent, /Trees \/ forest/);
            hover(envNew, 50, 70);
            assert.match(envNew.tip.textContent, /River water/);
            click(envNew, 50, 70);
            assert.match(envNew.ensure('tile-state').textContent, /Observed water/);
            hover(envNew, 50, 80);
            assert.match(envNew.tip.textContent, /Dug moat/);
            click(envNew, 50, 80);
            assert.match(envNew.ensure('tile-state').textContent, /Observed moat/);
            hover(envNew, 50, 90);
            assert.match(envNew.tip.textContent, /Pitch/);
            click(envNew, 50, 90);
            assert.match(envNew.ensure('tile-state').textContent, /Observed pitch/);

            // Terrain key dynamically includes Pitch when present in replay.
            assert.ok(envNew.ensure('terrain-key').children.some(el => el.dataset.terrain === 'pitch'),
                'terrain key should include Pitch when replay contains pitch terrain');
            envNew.dispose();

            // 2B. Custom terrain codes classified purely by legend regex (/fertile|farm/i, /stone/i, /iron/i, /forest|timber/i, /ford|lake/i, /pitch/i).
            const customRec = {
                schemaVersion: 3, matchId: 'terrain-custom', map: 'Custom', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows: playable100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: {
                        '11': 'Fertile valley', '12': 'Limestone outcrop', '13': 'Iron vein',
                        '14': 'Pine timber', '15': 'River ford', '16': 'Tar pitch',
                    },
                    runs: [
                        [100, 15, 0, 100, 11, 8, 0],
                        [100, 25, 0, 100, 12, 8, 0],
                        [100, 35, 0, 100, 13, 8, 0],
                        [100, 45, 0, 100, 14, 8, 0],
                        [100, 55, 0, 100, 15, 8, 0],
                        [100, 65, 0, 100, 16, 8, 0],
                    ],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envCustom = createViewerEnv([customRec]);
            const customColors = [15, 25, 35, 45, 55, 65].map(y => baseFillAtRow(envCustom, y));
            assert.equal(new Set(customColors).size, 6,
                'custom terrain codes matched by legend regex must render 6 distinct colors: ' + JSON.stringify(customColors));
            assert.equal(customColors[0], newColors.fertile);
            assert.equal(customColors[1], newColors.stone);
            assert.equal(customColors[2], newColors.iron);
            assert.equal(customColors[3], newColors.trees);
            assert.equal(customColors[4], newColors.water);
            assert.equal(customColors[5], newColors.pitch);
            envCustom.dispose();

            // 2C. Regression against substring collisions ('Forest'/'Pine forest' vs 'ore',
            //     'Fertile soil' vs 'oil', 'Iron seam' vs 'sea', 'Stone wall' vs 'stone', 'Water moat' vs 'water')
            //     and fertile label normalization ('Fertile ground' / 'Fertile soil' -> 'Fertile farmland (oasis)').
            const collisionRec = {
                schemaVersion: 3, matchId: 'terrain-collision', map: 'Woodlands', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows: playable100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: {
                        '2': 'Fertile ground',
                        '5': 'Forest',
                        '11': 'Pine forest',
                        '12': 'pine_forest',
                        '13': 'Fertile soil',
                        '14': 'Iron seam',
                        '15': 'Water moat',
                        '16': 'Stone wall',
                    },
                    runs: [
                        [100, 10, 0, 100, 2, 8, 0],   // Fertile ground -> fertile + 'Fertile farmland (oasis)'
                        [100, 20, 0, 100, 5, 8, 0],   // Forest -> trees (NOT iron via 'ore')
                        [100, 30, 0, 100, 11, 8, 0],  // Pine forest -> trees (NOT iron via 'ore')
                        [100, 40, 0, 100, 12, 8, 0],  // pine_forest -> trees
                        [100, 50, 0, 100, 13, 8, 0],  // Fertile soil -> fertile (NOT pitch via 'oil')
                        [100, 60, 0, 100, 14, 8, 0],  // Iron seam -> iron (NOT water via 'sea')
                        [100, 70, 0, 100, 15, 8, 0],  // Water moat -> moat (NOT natural water)
                        [100, 80, 0, 100, 16, 8, 0],  // Stone wall -> masonry (NOT stone deposit)
                    ],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envCol = createViewerEnv([collisionRec]);
            assert.equal(baseFillAtRow(envCol, 10), newColors.fertile, 'Fertile ground must paint fertile color');
            assert.equal(baseFillAtRow(envCol, 20), newColors.trees, 'Forest on code 5 must paint trees green, not iron rust');
            assert.equal(baseFillAtRow(envCol, 30), newColors.trees, 'Pine forest must paint trees green, not iron rust');
            assert.equal(baseFillAtRow(envCol, 40), newColors.trees, 'snake_case pine_forest must paint trees green');
            assert.equal(baseFillAtRow(envCol, 50), newColors.fertile, 'Fertile soil must paint fertile green, not pitch via oil');
            assert.equal(baseFillAtRow(envCol, 60), newColors.iron, 'Iron seam must paint iron rust, not water via sea');
            assert.equal(baseFillAtRow(envCol, 70), newColors.moat, 'Water moat must paint dug moat, distinct from natural water');
            assert.notEqual(baseFillAtRow(envCol, 80), newColors.stone, 'Stone wall must paint masonry, not stone deposit');
            // Fertile soil must NOT trigger Pitch in the Terrain Key!
            assert.ok(!envCol.ensure('terrain-key').children.some(el => el.dataset.terrain === 'pitch'),
                'Fertile soil must not be misclassified as Pitch in the terrain key');

            // Both 'Fertile ground' and 'Fertile soil' must normalize to 'Fertile farmland (oasis)' in tooltip & inspector!
            for (const rowY of [10, 50]) {
                hover(envCol, 50, rowY);
                assert.match(envCol.tip.textContent, /Fertile farmland \(oasis\)/,
                    'hover tooltip on fertile row ' + rowY + ' must include Fertile farmland (oasis)');
                click(envCol, 50, rowY);
                assert.match(envCol.ensure('tile-state').textContent, /Fertile farmland \(oasis\)/,
                    'tile inspector on fertile row ' + rowY + ' must include Fertile farmland (oasis)');
            }
            hover(envCol, 50, 20);
            assert.match(envCol.tip.textContent, /Forest/);
            hover(envCol, 50, 60);
            assert.match(envCol.tip.textContent, /Iron seam/);
            envCol.dispose();

            // 2D. Compound water/woodland aliases and non-override of numeric defaults by generic 'ground':
            //     Code 8 'Seawater' -> natural water (NOT dug moat), custom 'Freshwater' -> natural water,
            //     Code 5 'Wooded ground' -> trees (NOT open ground), custom 'Lakeshore' -> natural water (NOT iron),
            //     custom 'Rainforest' -> trees, and Code 5 with unfamiliar 'Brushy ground' -> falls back to trees.
            const compoundRec = {
                schemaVersion: 3, matchId: 'terrain-compound', map: 'Coast', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows: playable100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: {
                        '5': 'Wooded ground',
                        '8': 'Seawater',
                        '9': 'Freshwater',
                        '10': 'Dug moat',
                        '11': 'Lakeshore',
                        '12': 'Rainforest',
                        '13': 'Saltwater',
                    },
                    runs: [
                        [100, 15, 0, 100, 5, 8, 0],   // Wooded ground -> trees
                        [100, 25, 0, 100, 8, 8, 0],   // Seawater on code 8 -> natural water (NOT dug moat)
                        [100, 35, 0, 100, 9, 8, 0],   // Freshwater -> natural water
                        [100, 45, 0, 100, 10, 8, 0],  // Dug moat -> dug moat (distinct from Seawater/Freshwater)
                        [100, 55, 0, 100, 11, 8, 0],  // Lakeshore -> natural water (NOT iron via 'ore')
                        [100, 65, 0, 100, 12, 8, 0],  // Rainforest -> trees
                        [100, 75, 0, 100, 13, 8, 0],  // Saltwater -> natural water
                    ],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envCmp = createViewerEnv([compoundRec]);
            const patternAtRow = (env, y) => {
                const pt = env.tilePoint(0, y);
                const m = env.ctx.ops.find(o => o.op === 'fillRect' && o.fillStyle && o.fillStyle.__pattern &&
                    near(o.y + o.h / 2, pt.py, 1.5) && o.w > 200);
                return m ? m.fillStyle : null;
            };
            assert.equal(baseFillAtRow(envCmp, 15), newColors.trees, 'Code 5 Wooded ground must paint trees green');
            assert.equal(baseFillAtRow(envCmp, 25), newColors.water, 'Code 8 Seawater must paint natural water blue, not moat');
            assert.equal(baseFillAtRow(envCmp, 35), newColors.water, 'Custom Freshwater must paint natural water blue');
            assert.equal(baseFillAtRow(envCmp, 45), newColors.moat, 'Dug moat must remain distinct from Seawater and Freshwater');
            assert.equal(baseFillAtRow(envCmp, 55), newColors.water, 'Lakeshore must paint natural water blue, not iron');
            assert.equal(baseFillAtRow(envCmp, 65), newColors.trees, 'Rainforest must paint trees green');
            assert.equal(baseFillAtRow(envCmp, 75), newColors.water, 'Saltwater must paint natural water blue');
            // Zoomed-in pattern for Seawater matches Freshwater (natural water) and differs from Dug moat!
            const seaPat = patternAtRow(envCmp, 25), freshPat = patternAtRow(envCmp, 35), moatPat = patternAtRow(envCmp, 45);
            const woodPat = patternAtRow(envCmp, 15), rainPat = patternAtRow(envCmp, 65);
            assert.ok(seaPat && seaPat === freshPat && seaPat !== moatPat,
                'Seawater and Freshwater must share natural water texture and differ from dug moat hatching');
            assert.ok(woodPat && woodPat === rainPat,
                'Wooded ground must draw forest canopy pattern matching Rainforest');
            // Inspector and hover tooltip verify Seawater & Freshwater -> Observed water (NOT Observed moat).
            click(envCmp, 50, 25);
            assert.match(envCmp.ensure('tile-state').textContent, /Observed water · Seawater/);
            hover(envCmp, 50, 25);
            assert.match(envCmp.tip.textContent, /Seawater/);
            click(envCmp, 50, 35);
            assert.match(envCmp.ensure('tile-state').textContent, /Observed water · Freshwater/);
            click(envCmp, 50, 45);
            assert.match(envCmp.ensure('tile-state').textContent, /Observed moat · Dug moat/);
            hover(envCmp, 50, 15);
            assert.match(envCmp.tip.textContent, /Wooded ground/);
            envCmp.dispose();

            // Generic '* ground' phrase with no explicit open keyword must NOT override code 5 tree default.
            const fallbackTreeRec = {
                schemaVersion: 3, matchId: 'terrain-tree-default', map: 'Grove', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100, playableRows: playable100 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '5': 'Brushy ground' },
                    runs: [[100, 20, 0, 100, 5, 8, 0]],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envFb = createViewerEnv([fallbackTreeRec]);
            assert.equal(baseFillAtRow(envFb, 20), newColors.trees,
                'Code 5 with unrecognized "... ground" legend must keep numeric default trees rather than open');
            envFb.dispose();

            // 3. Large zoomed-out map (800x800, scale < 2.5) skips heavy pattern overlay for 60 FPS performance.
            const largeRec = {
                schemaVersion: 3, matchId: 'terrain-large', map: 'Huge', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 800, height: 800, loadedSize: 800 },
                scores: [{ seat: 1, name: 'Copper' }],
                terrain: {
                    legend: { '2': 'Oasis', '3': 'Stone', '4': 'Iron', '5': 'Trees' },
                    runs: [
                        [100, 380, 300, 500, 2, 8, 0],
                        [100, 390, 300, 500, 3, 8, 0],
                        [100, 400, 300, 500, 4, 8, 0],
                        [100, 410, 300, 500, 5, 8, 0],
                    ],
                },
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops: [] }],
            };
            const envLarge = createViewerEnv([largeRec]);
            const zoomedOutPatterns = envLarge.ctx.ops.filter(o => o.op === 'fillRect' && o.fillStyle && o.fillStyle.__pattern);
            assert.equal(zoomedOutPatterns.length, 0, 'zoomed-out full map (scale < 2.5) should skip pattern pass for 60 FPS');
            // Zoom in 4x (scale ~2.8 >= 2.5) activates patterns seamlessly.
            envLarge.ensure('zoom-in').click();
            envLarge.ensure('zoom-in').click();
            const zoomedInPatterns = envLarge.ctx.ops.filter(o => o.op === 'fillRect' && o.fillStyle && o.fillStyle.__pattern);
            assert.ok(zoomedInPatterns.length >= 4, 'zooming in above threshold should enable terrain patterns');
            envLarge.dispose();
        """)

    def test_distinct_building_icons_across_categories_and_building_key(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.08) => Math.abs(a - b) <= tol;
            // Major building categories across Core/Storage, Housing/Civic, Resource Extraction,
            // Food/Farming, Workshops, Military/Siege, plus fallback unknown kind.
            const specs = [
                // [kind, name, w, h, x, y]
                [41, 'Keep', 7, 7, 4, 4],
                [10, 'Stockpile', 2, 2, 16, 4],
                [19, 'Granary', 4, 4, 24, 4],
                [11, 'Armoury', 4, 4, 34, 4],
                [26, 'Market', 5, 5, 44, 4],
                [1,  'Hovel', 4, 4, 54, 4],
                [22, 'Inn', 5, 5, 64, 4],
                [36, 'Church', 6, 6, 74, 4],
                [23, 'Healer', 6, 6, 86, 4],
                [27, 'Well', 3, 3, 4, 20],
                [20, 'Quarry', 6, 6, 14, 20],
                [4,  'Ox tether', 2, 2, 26, 20],
                [5,  'Iron mine', 4, 4, 34, 20],
                [3,  'Woodcutter', 3, 3, 44, 20],
                [6,  'Pitch digger', 4, 4, 54, 20],
                [7,  'Hunter', 3, 3, 64, 20],
                [32, 'Orchard', 3, 3, 74, 20],
                [30, 'Wheat farm', 3, 3, 84, 20],
                [33, 'Dairy farm', 3, 3, 4, 36],
                [31, 'Hops farm', 3, 3, 14, 36],
                [34, 'Mill', 3, 3, 24, 36],
                [17, 'Bakery', 4, 4, 34, 36],
                [12, 'Fletcher', 4, 4, 44, 36],
                [13, 'Blacksmith', 4, 4, 54, 36],
                [15, 'Armourer', 4, 4, 64, 36],
                [14, 'Poleturner', 4, 4, 74, 36],
                [16, 'Tanner', 4, 4, 84, 36],
                [18, 'Brewer', 4, 4, 4, 52],
                [9,  'Barracks', 5, 5, 14, 52],
                [8,  'Mercenary post', 5, 5, 24, 52],
                [24, 'Engineers guild', 5, 5, 34, 52],
                [25, 'Tunnellers guild', 5, 5, 44, 52],
                [80, 'Catapult tent', 3, 3, 54, 52],
                [35, 'Stables', 6, 6, 64, 52],
                [45, 'Gatehouse', 7, 7, 76, 52],
                [49, 'Drawbridge', 5, 5, 88, 52],
                [999, 'Unknown structure', 1, 1, 4, 70],
            ];
            // Also include Bedouin stockade (108) which should share Mercenary post's crescent pavilion icon,
            // and a planned Quarry at (20, 70).
            const bedouin = [108, 'Bedouin stockade', 5, 5, 14, 70];
            const rec = {
                schemaVersion: 3, matchId: 'building-icons', map: 'Citadel', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 101, nativeTick: 200,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    ...specs.map(([kind, , , , x, y]) => [1, 1, 'built', kind, x, y]),
                    [1, 1, 'built', bedouin[0], bedouin[4], bedouin[5]],
                    [1, 1, 'plan', 20, 30, 70],
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [...specs, bedouin].map(([kind, , , , x, y]) => [1, kind, x, y]), troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [...specs, bedouin].map(([kind, , , , x, y]) => [1, kind, x, y]), troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const allocAfterMount = Path2D.allocations;
            assert.ok(allocAfterMount >= 35, 'distinct Path2D icons must be pre-allocated at mount');

            // Verify every building drew a fillPath centered on its full footprint, and all 37 archetypes are pairwise distinct!
            const fills = env.ctx.ops.filter(o => o.op === 'fillPath');
            const pathByKind = new Map();
            const oldHousePath = 'M-5 0L0 -5L5 0H4V4H1V1H-1V4H-4V0Z';
            const oldMilitaryPath = 'M-4 5V-6L6 -3L-2 0V5Z';
            for (const [kind, name, w, h, x, y] of specs) {
                const center = env.tilePoint(x + (w - 1) / 2, y + (h - 1) / 2);
                const drawOp = fills.find(o => near(o.x, center.px) && near(o.y, center.py));
                assert.ok(drawOp, name + ' (kind ' + kind + ') must draw a fillPath centered on its footprint');
                assert.notEqual(drawOp.d, oldHousePath, name + ' must not collapse onto legacy generic housePath');
                assert.notEqual(drawOp.d, oldMilitaryPath, name + ' must not collapse onto legacy generic militaryPath');
                pathByKind.set(kind, drawOp.d);
            }
            const uniquePaths = new Set(pathByKind.values());
            assert.equal(uniquePaths.size, specs.length,
                'every major building category archetype must map to its own distinct Path2D vector silhouette');

            // Bedouin stockade (108) uses the same crescent-pavilion silhouette as Mercenary post (8).
            const bedCenter = env.tilePoint(bedouin[4] + 2, bedouin[5] + 2);
            const bedOp = fills.find(o => near(o.x, bedCenter.px) && near(o.y, bedCenter.py));
            assert.ok(bedOp && bedOp.d === pathByKind.get(8), 'Bedouin stockade should use the Mercenary/Bedouin pavilion icon');

            // Planned Quarry at (30, 70) (6x6 -> center 32.5, 72.5) strokes the Quarry Path2D dashed!
            const planQuarryCenter = env.tilePoint(32.5, 72.5);
            const planOp = env.ctx.ops.find(o => o.op === 'strokePath' && near(o.x, planQuarryCenter.px) && near(o.y, planQuarryCenter.py));
            assert.ok(planOp && planOp.d === pathByKind.get(20) && planOp.lineDash.length > 0,
                'planned Quarry must draw a dashed stroke of the Quarry Path2D');

            // Zero per-frame Path2D allocations across scrub/zoom/pan redraws!
            const scrub = env.ensure('scrub');
            scrub.value = '200';
            scrub.dispatchEvent({ type: 'input' });
            env.ensure('zoom-in').click();
            env.ensure('zoom-out').click();
            env.ensure('fit-map').click();
            assert.equal(Path2D.allocations, allocAfterMount,
                'drawing/scrubbing/zooming frames must allocate zero new Path2D objects');

            // Building Icon Key renders organized categories and opens via #open-building-key.
            const bKeyBody = env.ensure('building-key-body');
            assert.equal(bKeyBody.children.length, 6, 'Building Icon Key should have 6 organized category groups');
            const chips = bKeyBody.children.flatMap(group => group.children[1].children);
            assert.ok(chips.length >= 34, 'Building Icon Key should list all major building icons (got ' + chips.length + ')');
            assert.ok(chips.some(c => c.dataset.icon === 'granary'));
            assert.ok(chips.some(c => c.dataset.icon === 'quarry'));
            assert.ok(chips.some(c => c.dataset.icon === 'orchard'));
            assert.ok(chips.some(c => c.dataset.icon === 'fletcher'));
            assert.ok(chips.some(c => c.dataset.icon === 'barracks'));
            env.ensure('open-building-key').click();
            assert.equal(env.ensure('site').hidden, false);
            assert.equal(env.ensure('building-key').open, true);

            // Selecting different non-fortification buildings updates #site-art with distinct icon paths!
            const clickTile = (tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };
            clickTile(35, 37); // Bakery (kind 17)
            const bakeryCanvas = env.ensure('site-art').children.find(c => c.tagName === 'CANVAS');
            const bakeryArtPath = bakeryCanvas.getContext('2d').ops.find(o => o.op === 'fillPath')?.d;
            assert.equal(bakeryArtPath, pathByKind.get(17), 'Site inspector schematic for Bakery must draw the Bakery vector icon');
            clickTile(25, 37); // Mill (kind 34)
            const millCanvas = env.ensure('site-art').children.find(c => c.tagName === 'CANVAS');
            const millArtPath = millCanvas.getContext('2d').ops.find(o => o.op === 'fillPath')?.d;
            assert.equal(millArtPath, pathByKind.get(34), 'Site inspector schematic for Mill must draw the Mill vector icon');
            assert.notEqual(bakeryArtPath, millArtPath);
            env.dispose();
        """)
