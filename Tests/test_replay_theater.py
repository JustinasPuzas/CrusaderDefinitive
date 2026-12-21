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
  let state = { tx: 0, ty: 0, sx: 1, sy: 1, strokeStyle: '', fillStyle: '', lineDash: [], lineWidth: 1, globalAlpha: 1 };
  const ops = [];
  let path = [], lastArc = null;
  const ctx = {
    ops,
    get strokeStyle() { return state.strokeStyle; },
    set strokeStyle(v) { state.strokeStyle = v; },
    get fillStyle() { return state.fillStyle; },
    set fillStyle(v) { state.fillStyle = v; },
    get lineWidth() { return state.lineWidth; },
    set lineWidth(v) { state.lineWidth = v; },
    get globalAlpha() { return state.globalAlpha; },
    set globalAlpha(v) { state.globalAlpha = v; },
    setTransform() { ops.length = 0; stack.length = 0; state = { tx: 0, ty: 0, sx: 1, sy: 1, strokeStyle: '', fillStyle: '', lineDash: [], lineWidth: 1, globalAlpha: 1 }; path = []; lastArc = null; },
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
    beginPath() { path = []; lastArc = null; },
    moveTo(x, y) { path.push(['M', state.tx + x * state.sx, state.ty + y * state.sy]); },
    lineTo(x, y) { path.push(['L', state.tx + x * state.sx, state.ty + y * state.sy]); },
    closePath() {},
    arc(x, y, r) {
      lastArc = { op: 'arc', x: state.tx + x * state.sx, y: state.ty + y * state.sy, r, strokeStyle: state.strokeStyle, fillStyle: state.fillStyle, lineDash: state.lineDash.slice(), globalAlpha: state.globalAlpha };
      ops.push(lastArc);
    },
    ellipse() {}, bezierCurveTo() {},
    roundRect(x, y, w, h, r) { ops.push({ op: 'roundRect', x: state.tx + x * state.sx, y: state.ty + y * state.sy, w: w * state.sx, h: h * state.sy, r, globalAlpha: state.globalAlpha }); },
    stroke(p) {
      if (p instanceof Path2D) ops.push({ op: 'strokePath', d: p.d, x: state.tx, y: state.ty, strokeStyle: state.strokeStyle, lineDash: state.lineDash.slice(), globalAlpha: state.globalAlpha });
      else if (lastArc) ops.push({ op: 'strokeArc', x: lastArc.x, y: lastArc.y, r: lastArc.r, strokeStyle: state.strokeStyle, lineDash: state.lineDash.slice(), lineWidth: state.lineWidth, globalAlpha: state.globalAlpha });
      else if (path.length) ops.push({ op: 'stroke', path: path.slice(), strokeStyle: state.strokeStyle, lineDash: state.lineDash.slice(), globalAlpha: state.globalAlpha });
    },
    fill(p) {
      if (p instanceof Path2D) ops.push({ op: 'fillPath', d: p.d, x: state.tx, y: state.ty, fillStyle: state.fillStyle, globalAlpha: state.globalAlpha });
      else if (lastArc) ops.push({ op: 'fillArc', x: lastArc.x, y: lastArc.y, r: lastArc.r, fillStyle: state.fillStyle, globalAlpha: state.globalAlpha });
    },
    setLineDash(d) { state.lineDash = Array.isArray(d) ? d.slice() : []; },
    fillText(text, x, y) { ops.push({ op: 'fillText', text: String(text), x: state.tx + x * state.sx, y: state.ty + y * state.sy, fillStyle: state.fillStyle, globalAlpha: state.globalAlpha }); },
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
  for (const id of ['plans', 'built', 'masonry', 'hotspots', 'orders', 'workers', 'combat']) ensure('show-' + id, 'input').checked = true;
  ensure('show-losses', 'input').checked = false;
  ensure('show-ranges', 'input').checked = false;
  ensure('owner', 'select').value = 'all';
  ensure('unit-filter', 'select').value = 'all';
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

    def test_build_hotspots_aggregation_tick_bounds_toggle_and_inspection(self):
        self.run_viewer_js(r"""
            // Build 39 refused Iron Mine service attempts (ticks 200..4000, with 1-tile jitter) + 2 positive entries (must be ignored)
            // + 89 native FrontierEstate/FrontierSettlement Stockpile deferrals (ticks 300..4700) + an unfulfilled planned Bakery + a moat refusal event.
            const serviceChanges = [];
            for (let i = 0; i < 39; i++) {
                serviceChanges.push({
                    tick: 101 + i * 100, // native 200..4000
                    seat: 1, name: 'iron', state: 'refused',
                    reason: i < 28 ? 'no native building after build-tool request' : 'no dry approach toward the stockpile',
                    x: 24 + (i % 2), y: 26,
                });
            }
            // Positive/resolved states must NEVER be counted as failure hotspots.
            serviceChanges.push({ tick: 150, seat: 1, name: 'iron', state: 'requested', reason: 'native build tool requested', x: 24, y: 26 });
            serviceChanges.push({ tick: 180, seat: 1, name: 'iron', state: 'observed', reason: 'native building observed', x: 24, y: 26 });
            // Zero-coordinate waiting diagnostic anchors cleanly to the lord's keep courtyard.
            serviceChanges.push({ tick: 401, seat: 1, name: 'barracks', state: 'waiting', reason: 'service resource floors not met', x: 0, y: 0 });
            serviceChanges.push({ tick: 601, seat: 1, name: 'barracks', state: 'waiting', reason: 'service resource floors not met', x: 0, y: 0 });

            const constructionChanges = [
                [1, 1, 'built', 41, 70, 70],     // Seat 1 Keep (7x7 -> center 73,73)
                [1, 2, 'built', 41, 75, 20],     // Seat 2 Keep
                [1, 1, 'plan', 17, 45, 70],      // Planned Bakery -> unfulfilled after >=600 ticks, built at tick 2500
                [2401, 1, 'built', 17, 45, 70],  // Built at native 2500
                [1, 2, 'plan', 20, 55, 22],      // Seat 2 planned Quarry -> cancelled at native 400 (never built)
                [301, 2, 'cancel', 20, 55, 22],
            ];
            const events = [
                // Castle service echo in events must NOT double-count serviceChanges.
                { tick: 101, seat: 1, message: 'Castle service iron refused: no native building after build-tool request at 24,26;' },
                // Explicit moat refusal event at (30, 55) MUST show up cleanly.
                { tick: 501, seat: 1, message: 'Native moat plan refused at 30,55; steep slope' },
            ];
            for (let i = 0; i < 89; i++) {
                const deferTick = 201 + i * 50; // native 300..4700
                const orderTick = deferTick - 40;
                events.push({
                    tick: orderTick, seat: 1,
                    message: 'Estate seat 1, keep owner 1, native ' + (orderTick + 99) + ', stockpile mapper 10 at 52,48, stockpile expansion, native mapper allowed, raw status -1, population 8/8.',
                });
                events.push({
                    tick: deferTick, seat: 1,
                    message: 'Estate seat 1 deferred stockpile at native ' + (deferTick + 99) + ', native placement unconfirmed after raw status -1, next native review ' + (deferTick + 399) + '.',
                });
            }
            events.sort((a, b) => a.tick - b.tick);
            const rec = {
                schemaVersion: 3, matchId: 'hotspots', map: 'Valley', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 4901, nativeTick: 5000,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                castleServiceChanges: serviceChanges,
                constructionChanges,
                events,
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 70, 70], [2, 41, 75, 20]], troops: [] },
                    { tick: 901, nativeTick: 1000, worldRecorded: true, buildings: [[1, 41, 70, 70], [2, 41, 75, 20]], troops: [] },
                    { tick: 2401, nativeTick: 2500, worldRecorded: true, buildings: [[1, 41, 70, 70], [2, 41, 75, 20], [1, 17, 45, 70]], troops: [] },
                    { tick: 4901, nativeTick: 5000, worldRecorded: true, buildings: [[1, 41, 70, 70], [2, 41, 75, 20], [1, 17, 45, 70]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const allocAfterMount = Path2D.allocations;
            const texts = () => env.ctx.ops.filter(o => o.op === 'fillText').map(o => o.text);
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };

            // At tick 100: zero failures yet!
            assert.ok(!texts().some(t => /\d+×/.test(t)), 'tick 100 must have no hotspot repeat pills yet');

            // At tick 1000: partial cumulative counts (9 Iron mine 200..1000, 15 Stockpile 300..1000, 2 Barracks waiting at keep,
            // 1 unfulfilled Bakery plan >=600 ticks, 1 cancelled Quarry for Widow, 1 refused Moat at 30,55).
            scrubTo(1000);
            const t1000 = texts();
            assert.ok(t1000.some(t => t.startsWith('9×') && /Iron mine/.test(t)), 'expected 9× Iron mine hotspot at tick 1000, got: ' + JSON.stringify(t1000));
            assert.ok(t1000.some(t => t.startsWith('15×') && /Stockpile/.test(t)), 'expected 15× Stockpile hotspot at tick 1000');
            assert.ok(t1000.some(t => t.startsWith('2×') && /Barracks/.test(t)), 'expected keep-anchored 2× Barracks deferred hotspot');
            assert.ok(t1000.some(t => t.startsWith('1×') && /Bakery/.test(t)), 'expected unfulfilled planned Bakery hotspot at tick 1000');
            assert.ok(t1000.some(t => t.startsWith('1×') && /Quarry/.test(t)), 'expected cancelled Quarry hotspot for Widow');
            assert.ok(t1000.some(t => t.startsWith('1×') && /moat/i.test(t)), 'expected moat refusal hotspot from event');

            // At tick 2500: Bakery is now built, so its temporary unfulfilled-plan hotspot disappears cleanly!
            scrubTo(2500);
            assert.ok(!texts().some(t => /Bakery/.test(t)), 'once Bakery is built, its temporary unfulfilled-plan hotspot must clear');

            // At tick 5000: full 39× Iron mine and 89× Stockpile counts!
            scrubTo(5000);
            const t5000 = texts();
            assert.ok(t5000.some(t => t.startsWith('39×') && /Iron mine/.test(t)), 'expected 39× Iron mine hotspot at tick 5000, got: ' + JSON.stringify(t5000));
            assert.ok(t5000.some(t => t.startsWith('89×') && /Stockpile/.test(t)), 'expected 89× Stockpile hotspot at tick 5000, got: ' + JSON.stringify(t5000));

            // Hovering the 39× Iron mine hotspot shows exact count, building name, tick span, and recorded reasons in #tip!
            const ironTextOp = env.ctx.ops.find(o => o.op === 'fillText' && /^39×/.test(o.text));
            assert.ok(ironTextOp, '39× Iron mine pill text op must be recorded');
            env.canvas.dispatchEvent({
                type: 'pointermove', pointerId: 1, pointerType: 'mouse',
                clientX: env.canvas._left + ironTextOp.x, clientY: env.canvas._top + ironTextOp.y,
                offsetX: ironTextOp.x, offsetY: ironTextOp.y,
            });
            assert.equal(env.tip.hidden, false);
            assert.match(env.tip.textContent, /Hotspot · 39× Iron mine refused \(Copper\)/);
            assert.ok(env.tip.textContent.includes('Span · Tick ' + (200).toLocaleString() + '–' + (4000).toLocaleString()),
                'hover tooltip must show exact tick span, got: ' + env.tip.textContent);
            assert.match(env.tip.textContent, /no native building after build-tool request \(28×\)/);
            assert.match(env.tip.textContent, /no dry approach toward the stockpile \(11×\)/);

            // Clicking the 89× Stockpile hotspot pill opens Site & Workforce inspector with full failure breakdown!
            const stockTextOp = env.ctx.ops.find(o => o.op === 'fillText' && /^89×/.test(o.text));
            assert.ok(stockTextOp);
            env.canvas.dispatchEvent({
                type: 'click',
                clientX: env.canvas._left + stockTextOp.x, clientY: env.canvas._top + stockTextOp.y,
            });
            assert.equal(env.ensure('site').hidden, false);
            assert.equal(env.ensure('tile-inspector').hidden, false);
            assert.ok(env.ensure('entity-detail').textContent.includes('Copper · 89× Stockpile failed · Tick ' + (300).toLocaleString() + '–' + (4700).toLocaleString()),
                'inspector must show exact Stockpile hotspot span, got: ' + env.ensure('entity-detail').textContent);
            assert.match(env.ensure('entity-detail').textContent, /native placement unconfirmed after raw status -1 \(89×\)/);

            // Owner filter isolates seat 2 hotspots (Quarry only, hiding Copper's 39× Iron mine & 89× Stockpile).
            const ownerSel = env.ensure('owner');
            ownerSel.value = '2';
            ownerSel.dispatchEvent({ type: 'change' });
            const tOwner2 = texts();
            assert.ok(tOwner2.some(t => /Quarry/.test(t)), 'seat 2 filter should show Widow Quarry hotspot');
            assert.ok(!tOwner2.some(t => /Iron mine|Stockpile/.test(t)), 'seat 2 filter must hide Copper hotspots');
            ownerSel.value = 'all';
            ownerSel.dispatchEvent({ type: 'change' });

            // Toggling #show-hotspots OFF hides all hotspot pills cleanly and disables hotspot hit-testing.
            const hsToggle = env.ensure('show-hotspots');
            hsToggle.checked = false;
            hsToggle.dispatchEvent({ type: 'change' });
            assert.ok(!texts().some(t => /39×|89×/.test(t)), 'unchecking #show-hotspots must hide all hotspot pills');
            hsToggle.checked = true;
            hsToggle.dispatchEvent({ type: 'change' });
            assert.ok(texts().some(t => /39×/.test(t)) && texts().some(t => /89×/.test(t)), 're-checking #show-hotspots must restore hotspot pills');

            assert.equal(Path2D.allocations, allocAfterMount, 'hotspot rendering must allocate zero new Path2D objects');
            env.dispose();
        """)

    def test_unit_stack_count_badges_zoom_splitting_inspection_and_role_filter(self):
        self.run_viewer_js(r"""
            const troops = [];
            let serial = 100;
            // 12 Copper Archers (type 22, ranged) across 4 tightly adjacent tiles (50..51, 50..51)
            for (const [x, y] of [[50,50],[50,50],[50,50],[51,50],[51,50],[51,50],[50,51],[50,51],[50,51],[51,51],[51,51],[51,51]]) {
                troops.push([1, 22, x, y, ++serial, 100, 100]);
            }
            // 5 Widow Horse Archers (type 74, ranged + cavalry) overlapping at (51, 50): different owner, MUST NOT merge!
            for (let i = 0; i < 5; i++) troops.push([2, 74, 51, 50, ++serial, 120, 120]);
            // 4 Copper Crossbowmen (type 23, ranged) stacked on exact same tile (64, 50)
            for (let i = 0; i < 4; i++) troops.push([1, 23, 64, 50, ++serial, 100, 100]);
            // 3 Copper Knights (type 28, heavy + cavalry) at (30, 50)
            for (let i = 0; i < 3; i++) troops.push([1, 28, 30, 50, ++serial, 200, 200]);
            // 2 Copper Catapults (type 39, siege) at (40, 72)
            for (let i = 0; i < 2; i++) troops.push([1, 39, 40, 72, ++serial, 150, 150]);
            // 1 singleton Copper Pikeman (type 25, heavy + infantry) at (78, 50): MUST NOT render a stack badge!
            troops.push([1, 25, 78, 50, ++serial, 160, 160]);

            const rec = {
                schemaVersion: 3, matchId: 'unit-stacks', map: 'Plains', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }, { seat: 2, name: 'Widow' }],
                frames: [{ tick: 1, nativeTick: 100, worldRecorded: true, buildings: [], troops }],
            };
            const env = createViewerEnv([rec]);
            const allocAfterMount = Path2D.allocations;
            const badgeTexts = () => env.ctx.ops.filter(o => o.op === 'fillText' && /^\d+×$/.test(o.text)).map(o => o.text);

            // At zoom 1 (scale ~5.58), tightly overlapping troops render crisp stack count badges (never merging across owners/types, no 1× badge).
            const badgesAll = badgeTexts();
            assert.deepEqual(badgesAll.slice().sort(), ['12×', '2×', '3×', '4×', '5×'],
                'expected exact stack badges 12×, 5×, 4×, 3×, 2× (no 1× badge), got: ' + JSON.stringify(badgesAll));

            // Hovering the 12× Archer stack badge shows stack summary in #tip!
            const archerBadge = env.ctx.ops.find(o => o.op === 'fillText' && o.text === '12×');
            assert.ok(archerBadge);
            env.canvas.dispatchEvent({
                type: 'pointermove', pointerId: 1, pointerType: 'mouse',
                clientX: env.canvas._left + archerBadge.x, clientY: env.canvas._top + archerBadge.y,
                offsetX: archerBadge.x, offsetY: archerBadge.y,
            });
            assert.equal(env.tip.hidden, false);
            assert.match(env.tip.textContent, /Copper · 12× Archer \(4 tiles\)/);

            // Clicking the 12× Archer stack badge exposes all 12 individual units in #entity-picker with serials & Follow unit!
            env.canvas.dispatchEvent({
                type: 'click',
                clientX: env.canvas._left + archerBadge.x, clientY: env.canvas._top + archerBadge.y,
            });
            const picker = env.ensure('entity-picker');
            const archerOptions = [...picker.options].filter(o => /Archer #\d+ · Copper/.test(o.textContent));
            assert.equal(archerOptions.length, 12, 'clicking 12× stack badge must expose all 12 individual units for inspection');
            assert.equal(env.ensure('track-unit').hidden, false, 'individual unit Follow button must remain available');

            // Zooming in 4x (scale ~22.3 >= 12): the 4-tile 12-Archer group splits into four separate 3× tile stacks,
            // while the exact same-tile 4× Crossbowman stack stays 4×!
            env.ensure('zoom-in').click();
            env.ensure('zoom-in').click();
            const zoomedBadges = badgeTexts();
            assert.ok(!zoomedBadges.includes('12×'), 'zooming in past threshold must split multi-tile 12× group into per-tile stacks: ' + JSON.stringify(zoomedBadges));
            assert.equal(zoomedBadges.filter(t => t === '3×').length, 4, 'each of the 4 adjacent tiles with 3 archers should show its own 3× stack');
            assert.ok(zoomedBadges.includes('4×'), 'exact same-tile 4× Crossbowman stack must remain stacked when zoomed in');
            env.ensure('fit-map').click();

            // Unit role filter tests:
            const uf = env.ensure('unit-filter');
            const setFilter = val => { uf.value = val; uf.dispatchEvent({ type: 'change' }); };

            // Ranged -> 12× Archers, 5× Horse Archers, 4× Crossbowmen (hides Knights, Catapults, Pikeman).
            setFilter('ranged');
            assert.deepEqual(badgeTexts().slice().sort(), ['12×', '4×', '5×']);

            // Heavy -> 3× Knights (plus singleton Pikeman, no badge) -> hides Archers, Crossbowmen, Horse Archers, Catapults.
            setFilter('heavy');
            assert.deepEqual(badgeTexts().slice().sort(), ['3×']);

            // Cavalry -> 3× Knights + 5× Horse Archers!
            setFilter('cavalry');
            assert.deepEqual(badgeTexts().slice().sort(), ['3×', '5×']);

            // Siege -> 2× Catapults only!
            setFilter('siege');
            assert.deepEqual(badgeTexts().slice().sort(), ['2×']);

            // Clicking tile (50, 50) while Siege filter is active reports the hidden Archers on that tile cleanly.
            const p50 = env.tilePoint(50, 50);
            env.canvas.dispatchEvent({ type: 'click', clientX: p50.clientX, clientY: p50.clientY });
            assert.match(env.ensure('tile-state').textContent, /3 more units hidden by siege filter/);

            // Reset back to All restores all 5 badges.
            setFilter('all');
            assert.deepEqual(badgeTexts().slice().sort(), ['12×', '2×', '3×', '4×', '5×']);
            assert.equal(Path2D.allocations, allocAfterMount, 'unit stack rendering & filtering must allocate zero new Path2D objects');
            env.dispose();
        """)

    def test_fortification_and_siege_range_rings_hover_select_toggle_and_mounted_ballista(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.25) => Math.abs(a - b) <= tol;
            const rec = {
                schemaVersion: 3, matchId: 'range-rings', map: 'Bastion', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 1, nativeTick: 100,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    [1, 1, 'built', 74, 15, 20],  // Lookout Tower 3x3 -> center (16, 21), range 52t
                    [1, 1, 'built', 75, 35, 20],  // Perimeter Turret 4x4 -> center (36.5, 21.5), range 42t
                    [1, 1, 'built', 76, 55, 20],  // Defense Turret 5x5 -> center (57, 22), range 47t
                    [1, 1, 'built', 77, 15, 55],  // Square Tower 6x6 -> center (17.5, 57.5), 47t + mounted Ballista 65t
                    [1, 1, 'built', 78, 45, 55],  // Round Tower 6x6 -> center (47.5, 57.5), 47t + Ballista cap 65t
                    [1, 1, 'built', 45, 72, 55],  // Large Gatehouse 7x7 -> center (75, 58), range 38t
                    [1, 1, 'built', 80, 72, 20],  // Catapult Tent 3x3 -> center (73, 21), range 58t
                    [1, 1, 'plan', 74, 20, 82],   // Planned Lookout Tower 3x3 -> center (21, 83), preview 52t
                ],
                frames: [{
                    tick: 1, nativeTick: 100, worldRecorded: true,
                    buildings: [[1,74,15,20],[1,75,35,20],[1,76,55,20],[1,77,15,55],[1,78,45,55],[1,45,72,55],[1,80,72,20]],
                    troops: [
                        [1, 61, 18, 58, 501, 100, 100], // Mounted Ballista on Square Tower (15..20, 55..60)
                        [1, 40, 82, 82, 502, 150, 150], // Field Trebuchet at (82, 82), range 78t
                    ],
                }],
            };
            const env = createViewerEnv([rec]);
            const allocAfterMount = Path2D.allocations;
            const scale = Math.min((800 - 26) / 100, (600 - 42) / 100);
            const rangeArcs = () => env.ctx.ops.filter(o => o.op === 'strokeArc' && o.r >= 20 * scale && o.lineDash.length > 0);
            const hasRingAt = (tx, ty, radiusTiles) => {
                const pt = env.tilePoint(tx, ty);
                return rangeArcs().some(a => near(a.x, pt.px, 0.8) && near(a.y, pt.py, 0.8) && near(a.r, radiusTiles * scale, 0.8));
            };
            const hoverTile = (tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const clickTile = (tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };

            // Default (#show-ranges unchecked, nothing hovered or selected): zero fortification range rings drawn.
            assert.equal(rangeArcs().length, 0, 'no tactical range rings should draw by default without hover/selection/toggle');

            // 1. Hover Lookout Tower (74): draws 52t ring centered on (16, 21) and shows Range line in #tip.
            hoverTile(16, 21);
            assert.ok(hasRingAt(16, 21, 52), 'hovering Lookout Tower must draw 52-tile firing range ring');
            assert.match(env.tip.textContent, /Range · Garrison ~52t \(est\.\)/);

            // Leaving canvas clears the hovered range ring cleanly.
            env.canvas.dispatchEvent({ type: 'pointerleave', pointerId: 1, pointerType: 'mouse' });
            assert.equal(rangeArcs().length, 0, 'pointerleave must clear hovered fortification range ring');

            // 2. Hover Square Tower (77) with Mounted Ballista (61) on it: draws BOTH 47t garrison & 65t Mounted Ballista rings!
            hoverTile(18, 58);
            assert.ok(hasRingAt(17.5, 57.5, 47), 'Square Tower must draw 47t garrison range ring');
            assert.ok(hasRingAt(17.5, 57.5, 65), 'Square Tower with Mounted Ballista must draw 65t mounted ballista range ring');
            assert.match(env.tip.textContent, /Mounted Tower Ballista 65t \(AI ref\)/);

            // 3. Hover Round Tower (78) without artillery: draws 47t garrison + 65t ballista capability preview ring!
            hoverTile(47, 57);
            assert.ok(hasRingAt(47.5, 57.5, 47), 'Round Tower must draw 47t garrison range ring');
            assert.ok(hasRingAt(47.5, 57.5, 65), 'hovered Round Tower must draw 65t ballista capability ring');

            // 4. Hover Planned Lookout Tower (74): draws planned 52t preview ring!
            hoverTile(21, 83);
            assert.ok(hasRingAt(21, 83, 52), 'hovering planned Lookout Tower must draw 52t preview ring');
            env.canvas.dispatchEvent({ type: 'pointerleave', pointerId: 1, pointerType: 'mouse' });

            // 5. Clicking Gatehouse (45) persists 38t range ring after hover clears AND adds Tactical range in #site-facts!
            clickTile(75, 58);
            assert.ok(hasRingAt(75, 58, 38), 'selecting Gatehouse must draw 38t parapet range ring');
            const factsText = env.ensure('site-facts').children.map(div => div.children.map(c => c.textContent).join(': ')).join(' | ');
            assert.match(factsText, /Tactical range: Parapet ~38t \(est\.\)/);

            // 6. Clicking Catapult Tent (80) draws 58t artillery site range ring!
            clickTile(73, 21);
            assert.ok(hasRingAt(73, 21, 58), 'selecting Catapult Tent must draw 58t artillery range ring');

            // 7. Clicking field Trebuchet unit (40) draws 78t siege range ring!
            clickTile(82, 82);
            assert.ok(hasRingAt(82, 82, 78), 'selecting field Trebuchet unit must draw 78t siege range ring');

            // 8. Clicking open ground clears selected range ring.
            clickTile(5, 5);
            assert.equal(rangeArcs().length, 0, 'clicking open ground must clear selected range ring');

            // 9. Toggling #show-ranges ON draws all standing fortifications & deployed artillery at once without duplicating the mounted tower ballista!
            const rangeToggle = env.ensure('show-ranges');
            rangeToggle.checked = true;
            rangeToggle.dispatchEvent({ type: 'change' });
            assert.ok(hasRingAt(16, 21, 52), 'global ranges toggle must draw Lookout Tower 52t');
            assert.ok(hasRingAt(36.5, 21.5, 42), 'global ranges toggle must draw Perimeter Turret 42t');
            assert.ok(hasRingAt(57, 22, 47), 'global ranges toggle must draw Defense Turret 47t');
            assert.ok(hasRingAt(17.5, 57.5, 47) && hasRingAt(17.5, 57.5, 65), 'global ranges toggle must draw Square Tower 47t + mounted Ballista 65t');
            assert.ok(hasRingAt(47.5, 57.5, 47), 'global ranges toggle must draw Round Tower 47t');
            assert.ok(hasRingAt(75, 58, 38), 'global ranges toggle must draw Gatehouse 38t');
            assert.ok(hasRingAt(73, 21, 58), 'global ranges toggle must draw Catapult Tent 58t');
            assert.ok(hasRingAt(82, 82, 78), 'global ranges toggle must draw field Trebuchet 78t');
            // Mounted Ballista on Square Tower should produce only ONE 65t ring at the tower (no duplicate unit ring).
            const ballista65Rings = rangeArcs().filter(a => near(a.r, 65 * scale, 0.8));
            assert.equal(ballista65Rings.length, 1, 'mounted tower ballista must not draw duplicate 65t rings in global toggle mode');

            // Toggling #show-ranges OFF clears all ambient rings cleanly.
            rangeToggle.checked = false;
            rangeToggle.dispatchEvent({ type: 'change' });
            assert.equal(rangeArcs().length, 0, 'unchecking #show-ranges must clear ambient range rings');

            assert.equal(Path2D.allocations, allocAfterMount, 'range ring rendering must allocate zero new Path2D objects');
            env.dispose();
        """)

    def test_overlay_pure_helpers_edge_cases(self):
        self.run_js("""
            // classifyHotspotState ignores positive/non-failure states and distinguishes danger vs deferred.
            for (const ok of ['observed', 'requested', 'funding', 'built', 'complete', 'ok', 'ready']) {
                assert.equal(classifyHotspotState(ok, 'anything'), null);
            }
            assert.equal(classifyHotspotState('refused', 'no building'), 'refused');
            assert.equal(classifyHotspotState('blocked', 'overlap'), 'blocked');
            assert.equal(classifyHotspotState('waiting', 'no walkable perimeter access'), 'blocked');
            assert.equal(classifyHotspotState('waiting', 'service resource floors not met'), 'deferred');
            assert.equal(classifyHotspotState('failed', 'timeout'), 'failed');

            // aggregateHotspotRecords respects tick cutoff, owner filter, spatial merge radius, and reason frequency ordering.
            const recs = [
                { tick: 100, owner: 1, kind: 5, buildingKey: 'kind:5', buildingName: 'Iron mine', x: 40, y: 40, state: 'refused', reason: 'reason A', count: 3 },
                { tick: 200, owner: 1, kind: 5, buildingKey: 'kind:5', buildingName: 'Iron mine', x: 42, y: 41, state: 'deferred', reason: 'reason B', count: 1 },
                { tick: 300, owner: 1, kind: 5, buildingKey: 'kind:5', buildingName: 'Iron mine', x: 80, y: 80, state: 'failed', reason: 'far site', count: 2 },
                { tick: 500, owner: 1, kind: 5, buildingKey: 'kind:5', buildingName: 'Iron mine', x: 40, y: 40, state: 'refused', reason: 'future', count: 10 },
            ];
            const agg = aggregateHotspotRecords(recs, 400);
            assert.equal(agg.length, 2, 'nearby records within <=3 tiles merge while distant site stays separate; future tick excluded');
            assert.equal(agg[0].count, 4);
            assert.equal(agg[0].primaryState, 'refused');
            assert.equal(agg[0].topReason, 'reason A');
            assert.deepEqual([agg[0].firstTick, agg[0].lastTick], [100, 200]);
            assert.equal(agg[1].count, 2);

            // clusterTroops never clusters Lords (type 55) or distinct types/owners, and respects scale zoom threshold.
            const rows = [
                [1, 55, 10, 10, 1], [1, 55, 10, 10, 2],
                [1, 22, 20, 20, 3], [1, 22, 21, 20, 4], [1, 22, 20, 20, 5],
                [2, 22, 20, 20, 6], [1, 25, 20, 20, 7],
            ];
            const zoomedOut = clusterTroops(rows, 5);
            assert.equal(zoomedOut.filter(c => c.type === 55).length, 2, 'Lords stay unclustered singletons');
            assert.equal(zoomedOut.find(c => c.owner === 1 && c.type === 22).units.length, 3);
            const zoomedIn = clusterTroops(rows, 16);
            const seat1ArchersZoomed = zoomedIn.filter(c => c.owner === 1 && c.type === 22).map(c => c.units.length).sort();
            assert.deepEqual(seat1ArchersZoomed, [1, 2], 'at scale >= 12 adjacent tiles split while exact same-tile units stay stacked');

            // unitMatchesFilter dual-role classification checks (including Bedouin Ambusher 81 in Ranged).
            assert.equal(unitMatchesFilter(28, 'heavy'), true);
            assert.equal(unitMatchesFilter(28, 'cavalry'), true);
            assert.equal(unitMatchesFilter(28, 'ranged'), false);
            assert.equal(unitMatchesFilter(74, 'ranged'), true);
            assert.equal(unitMatchesFilter(74, 'cavalry'), true);
            assert.equal(unitMatchesFilter(81, 'ranged'), true);
            assert.equal(unitMatchesFilter(61, 'siege'), true);
            assert.equal(unitMatchesFilter(55, 'all'), true);
            assert.equal(unitMatchesFilter(55, 'siege'), false);

            // parseAttemptCount handles word and numeric native refusal counts.
            assert.equal(parseAttemptCount('six'), 6);
            assert.equal(parseAttemptCount('twelve'), 12);
            assert.equal(parseAttemptCount('14'), 14);
            assert.equal(parseAttemptCount(''), 1);

            // Keep-anchored (unlocated) records never merge into coordinate-located hotspots even within <=3 tiles.
            const mixedAnchor = aggregateHotspotRecords([
                { tick: 100, owner: 1, kind: 10, buildingKey: 'kind:10', buildingName: 'Stockpile', x: 23, y: 23, state: 'failed', reason: 'unlocated', count: 2, anchoredToKeep: true, locationNote: 'keep anchor · exact location unrecorded' },
                { tick: 150, owner: 1, kind: 10, buildingKey: 'kind:10', buildingName: 'Stockpile', x: 24, y: 23, state: 'failed', reason: 'exact tile', count: 1, anchoredToKeep: false },
            ], 200);
            assert.equal(mixedAnchor.length, 2, 'keep-anchored unlocated hotspot must stay separate from exact-tile hotspot');
            assert.equal(mixedAnchor.find(h => h.anchoredToKeep).locationNote, 'keep anchor · exact location unrecorded');
            assert.equal(mixedAnchor.find(h => !h.anchoredToKeep).anchoredToKeep, false);
        """)

    def test_native_estate_deferrals_tower_refusals_and_same_tick_build_completion(self):
        self.run_viewer_js(r"""
            const rec = {
                schemaVersion: 3, matchId: 'native-hotspots', map: 'Crag', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 901, nativeTick: 1000,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    [1, 1, 'built', 41, 18, 18],      // Keep 7x7 -> center (21, 21)
                    // Real FrontierCastleLayers tower plan + cancellation paired with six-attempt refusal report:
                    [1, 1, 'plan', 74, 70, 26],       // Lookout Tower planned at (70, 26)
                    [401, 1, 'cancel', 74, 70, 26],   // Cancelled at native 500 when refused 6 times
                    // Same-tick cancel + built checkpoint (FrontierRecording retiring a fulfilled plan on build):
                    [1, 1, 'plan', 74, 76, 74],
                    [301, 1, 'cancel', 74, 76, 74],
                    [301, 1, 'built', 74, 76, 74],
                    // Single cancelled stone wall masonry plan:
                    [1, 1, 'plan', -25, 48, 76],
                    [201, 1, 'cancel', -25, 48, 76],
                ],
                castleLayerChanges: [
                    // Duplicate echo of the tower refusal in castleLayerChanges must NOT double-count 6 -> 12!
                    { tick: 401, seat: 1, reason: 'constrained tower site refused six funded attempts at 70,26; retaining seal/access priority without a fixed tower-count lock' },
                ],
                events: [
                    // 1. Standalone FrontierEstate/FrontierSettlement Stockpile deferral (no prior coordinates -> keep anchor!)
                    { tick: 321, seat: 1, message: 'Estate seat 1 deferred stockpile at native 420, native placement unconfirmed after raw status -1, next native review 720.' },
                    { tick: 481, seat: 1, message: 'Estate seat 1 deferred stockpile at native 580, native placement unconfirmed after raw status -1, next native review 880.' },
                    // 2. Preceding LogEstateOrder + timeout deferral -> uses recorded (38, 44) coordinates!
                    { tick: 401, seat: 1, message: 'Estate seat 1, keep owner 1, native 500, granary mapper 19 at 38,44, keep core, native mapper allowed, raw status -1, population 8/8.' },
                    { tick: 481, seat: 1, message: 'Estate seat 1 deferred granary at native 580, native placement unconfirmed after raw status -1, next native review 880.' },
                    // 3. Observed market clears prior order at (60, 44), so later deferral falls back to keep anchor (not stale 60, 44)!
                    { tick: 501, seat: 1, message: 'Estate seat 1, keep owner 1, native 600, market mapper 26 at 60,44, keep core, native mapper allowed, raw status 0, population 8/8.' },
                    { tick: 541, seat: 1, message: 'Estate seat 1 observed market at native 640 for 60,44 as structure 91 serial 91.' },
                    { tick: 601, seat: 1, message: 'Estate seat 1 deferred market at native 700, no walkable perimeter access, next native review 1000.' },
                    // 4. Native six-attempt constrained tower refusal (subsumes cancelled Lookout Tower plan at 70,26).
                    { tick: 401, seat: 1, message: 'constrained tower site refused six funded attempts at 70,26; retaining seal/access priority without a fixed tower-count lock' },
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 18, 18]], troops: [] },
                    { tick: 901, nativeTick: 1000, worldRecorded: true, buildings: [[1, 41, 18, 18], [1, 74, 76, 74]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            scrubTo(1000);

            const texts = () => env.ctx.ops.filter(o => o.op === 'fillText').map(o => o.text);
            const t1000 = texts();

            // 1. Native Stockpile deferrals render as 2× Stockpile at the keep anchor with explicit location fallback note.
            const stockPill = env.ctx.ops.find(o => o.op === 'fillText' && /^2× Stockpile/.test(o.text));
            assert.ok(stockPill, 'expected 2× Stockpile hotspot from native Estate deferrals, got: ' + JSON.stringify(t1000));
            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + stockPill.x, clientY: env.canvas._top + stockPill.y });
            const stockDetail = env.ensure('entity-detail').textContent;
            assert.match(stockDetail, /2× Stockpile failed/);
            assert.match(stockDetail, /keep anchor · exact location unrecorded/);
            assert.match(stockDetail, /native placement unconfirmed after raw status -1/);
            assert.ok(!/next native review/.test(stockDetail), 'next native review suffix should be stripped from reason');

            // 2. Correlated Granary deferral anchors to recorded tile (38, 44), NOT keep anchor!
            const granaryPill = env.ctx.ops.find(o => o.op === 'fillText' && /^1× Granary/.test(o.text));
            assert.ok(granaryPill, 'expected 1× Granary hotspot, got: ' + JSON.stringify(t1000));
            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + granaryPill.x, clientY: env.canvas._top + granaryPill.y });
            const granaryDetail = env.ensure('entity-detail').textContent;
            assert.match(granaryDetail, /tile 38, 44/);
            assert.ok(!/exact location unrecorded/.test(granaryDetail));

            // 3. Observed market cleared pending (60, 44) order, so later Market deferral falls back to keep anchor as blocked.
            const marketPill = env.ctx.ops.find(o => o.op === 'fillText' && /^1× Market/.test(o.text));
            assert.ok(marketPill, 'expected 1× Market hotspot, got: ' + JSON.stringify(t1000));
            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + marketPill.x, clientY: env.canvas._top + marketPill.y });
            const marketDetail = env.ensure('entity-detail').textContent;
            assert.match(marketDetail, /1× Market blocked/);
            assert.match(marketDetail, /keep anchor · exact location unrecorded/);
            assert.match(marketDetail, /no walkable perimeter access/);

            // 4. Funded tower refusal renders ONE unified 6× Lookout Tower (never 1× Tower + separate 1× Lookout Tower, never 12×).
            const towerPills = t1000.filter(t => /Tower/.test(t));
            assert.deepEqual(towerPills, ['6× Lookout Tower'],
                'expected single unified 6× Lookout Tower hotspot (and zero same-tick built Lookout hotspot), got: ' + JSON.stringify(towerPills));
            const towerPill = env.ctx.ops.find(o => o.op === 'fillText' && o.text === '6× Lookout Tower');
            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + towerPill.x, clientY: env.canvas._top + towerPill.y });
            const towerDetail = env.ensure('entity-detail').textContent;
            assert.match(towerDetail, /6× Lookout Tower refused/);
            assert.match(towerDetail, /constrained tower site refused six funded attempts; retaining seal\/access priority/);

            // 5. Single cancelled masonry plan surfaces cleanly.
            assert.ok(t1000.some(t => /^1× Stone wall/.test(t)), 'single cancelled stone wall plan should render as hotspot, got: ' + JSON.stringify(t1000));
            env.dispose();
        """)

    def test_mounted_artillery_strict_footprint_single_owner_and_serial_less_range_keys(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.25) => Math.abs(a - b) <= tol;
            const rec = {
                schemaVersion: 3, matchId: 'strict-mount', map: 'Rampart', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 501, nativeTick: 600,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    [1, 1, 'built', 77, 40, 40],   // Square Tower A covering tiles 40..45, 40..45 -> center (42.5, 42.5)
                    [1, 1, 'built', 77, 46, 40],   // Adjacent Square Tower B covering tiles 46..51, 40..45 -> center (48.5, 42.5)
                    [1, 1, 'built', 78, 70, 40],   // Round Tower C covering tiles 70..75, 40..45 -> center (72.5, 42.5)
                    [301, 1, 'built', 77, 15, 15], // Square Tower D built later at native 400 -> center (17.5, 17.5)
                ],
                terrain: {
                    legend: { '0': 'Open ground', '6': 'Building footprint' },
                    runs: [
                        // Current terrain survey at native 100 (>= Tower C builtTick 100) proves (72,42) is clear (structureId=0)!
                        [100, 42, 70, 76, 0, 8, 0],
                        // Pre-build clear survey at native 100 (< Tower D builtTick 400) MUST NOT suppress Tower D's mount at tick 500!
                        [100, 18, 15, 21, 0, 8, 0],
                        // Newer clear survey at native 600 (>= Tower D builtTick 400) DOES suppress Tower D's mount at tick 600!
                        [600, 18, 15, 21, 0, 8, 0],
                    ],
                },
                frames: [
                    {
                        tick: 1, nativeTick: 100, worldRecorded: true,
                        buildings: [[1, 77, 40, 40], [1, 77, 46, 40], [1, 78, 70, 40]],
                        troops: [
                            [1, 61, 45, 42, 601, 100, 100], // Ballista strictly inside Tower A (40..45), 1 tile outside Tower B (46..51)
                            [1, 41, 46, 42, 602, 100, 100], // Mangonel strictly inside Tower B (46..51), 1 tile outside Tower A (40..45)
                            [1, 41, 39, 42, 603, 100, 100], // Off-tower Mangonel 1 tile outside Tower A's west edge (39 < 40)!
                            [1, 61, 72, 42, 604, 100, 100], // Ballista on terrain-proved structure_layer=0 tile inside Round Tower C's default box!
                            [1, 39, 18, 76, null, 150, 150], // Serial-less Catapult at (18, 76)
                            [1, 40, 18, 76, null, 150, 150], // Serial-less Trebuchet co-located at (18, 76)
                        ],
                        workerStates: [
                            [1, 2, 18, 76, 901, 0], // Co-located worker on (18, 76)
                        ],
                    },
                    {
                        tick: 401, nativeTick: 500, worldRecorded: true,
                        buildings: [[1, 77, 40, 40], [1, 77, 46, 40], [1, 78, 70, 40], [1, 77, 15, 15]],
                        troops: [
                            [1, 61, 45, 42, 601, 100, 100],
                            [1, 41, 46, 42, 602, 100, 100],
                            [1, 41, 39, 42, 603, 100, 100],
                            [1, 61, 72, 42, 604, 100, 100],
                            [1, 61, 18, 18, 605, 100, 100], // Mounted Ballista on Tower D (older clear survey from tick 100 predates tower!)
                        ],
                    },
                    {
                        tick: 501, nativeTick: 600, worldRecorded: true,
                        buildings: [[1, 77, 40, 40], [1, 77, 46, 40], [1, 78, 70, 40], [1, 77, 15, 15]],
                        troops: [
                            [1, 61, 45, 42, 601, 100, 100],
                            [1, 61, 18, 18, 605, 100, 100],
                        ],
                    },
                ],
            };
            const env = createViewerEnv([rec]);
            const scale = Math.min((800 - 26) / 100, (600 - 42) / 100);
            const rangeArcs = () => env.ctx.ops.filter(o => o.op === 'strokeArc' && o.r >= 20 * scale && o.lineDash.length > 0);
            const hasRingAt = (tx, ty, radiusTiles) => {
                const pt = env.tilePoint(tx, ty);
                return rangeArcs().some(a => near(a.x, pt.px, 0.8) && near(a.y, pt.py, 0.8) && near(a.r, radiusTiles * scale, 0.8));
            };
            const hoverTile = (tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            };
            const clickTile = (tx, ty) => {
                const pt = env.tilePoint(tx, ty);
                env.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            };

            // 1. Hovering Tower A (40..45): claims ONLY Ballista (45,42) — NEVER claims Mangonel at (39,42) or (46,42)!
            hoverTile(42, 42);
            assert.match(env.tip.textContent, /Mounted Tower Ballista 65t \(AI ref\)/);
            assert.ok(!/Mounted Mangonel/.test(env.tip.textContent), 'Tower A must NOT claim outside Mangonels at (39,42) or (46,42): ' + env.tip.textContent);
            assert.ok(hasRingAt(42.5, 42.5, 47) && hasRingAt(42.5, 42.5, 65));
            assert.ok(!hasRingAt(42.5, 42.5, 55), 'Tower A must not draw 55t Mangonel ring');

            // 2. Hovering Tower B (46..51): claims ONLY Mangonel (46,42) — NEVER double-claims Tower A's Ballista at (45,42)!
            hoverTile(49, 42);
            assert.match(env.tip.textContent, /Mounted Mangonel ~55t \(est\.\)/);
            assert.ok(!/Mounted Tower Ballista/.test(env.tip.textContent), 'Tower B must NOT double-claim Tower A ballista: ' + env.tip.textContent);
            assert.ok(hasRingAt(48.5, 42.5, 47) && hasRingAt(48.5, 42.5, 55));

            // 3. Hovering off-tower Mangonel at (39, 42): keeps its 55t ring centered on its recorded position (39, 42)!
            hoverTile(39, 42);
            assert.ok(hasRingAt(39, 42, 55), 'unmounted Mangonel at (39,42) must draw 55t centered on its recorded tile');

            // 4. Round Tower C at (70..75): terrain survey says (72,42) has structure_layer=0, so Ballista (604) is NOT mounted on Tower C!
            hoverTile(74, 42);
            assert.ok(!/Mounted Tower Ballista/.test(env.tip.textContent), 'clear terrain tile must prevent false tower mount claim');
            env.canvas.dispatchEvent({ type: 'pointerleave', pointerId: 1, pointerType: 'mouse' });

            // 5. Clicking mounted Ballista tile (45, 42) inside Tower A draws ONLY ONE 65t ring centered on Tower A (42.5, 42.5).
            //    Choosing that same mounted Ballista in #entity-picker MUST keep the ring centered on Tower A (42.5, 42.5),
            //    and enabling global #show-ranges while it remains selected MUST NOT draw a second 65t ring at (45, 42)!
            clickTile(45, 42);
            let selected65 = rangeArcs().filter(a => near(a.r, 65 * scale, 0.8));
            assert.equal(selected65.length, 1, 'clicking mounted ballista inside its tower must draw exactly one 65t ring');
            assert.ok(hasRingAt(42.5, 42.5, 65), 'mounted ballista ring must center on Tower A (42.5, 42.5)');

            const pickerA = env.ensure('entity-picker');
            const ballistaOpt = [...pickerA.options].find(o => /Ballista #601/.test(o.textContent));
            assert.ok(ballistaOpt, 'mounted Ballista #601 must appear in #entity-picker');
            pickerA.value = ballistaOpt.value;
            pickerA.dispatchEvent({ type: 'change' });
            selected65 = rangeArcs().filter(a => near(a.r, 65 * scale, 0.8));
            assert.equal(selected65.length, 1, 'picking mounted ballista in #entity-picker must keep a single 65t ring');
            assert.ok(hasRingAt(42.5, 42.5, 65) && !hasRingAt(45, 42, 65), 'picking mounted ballista must keep tower-centered origin (42.5, 42.5), not jump to (45, 42)');

            const rangeToggle = env.ensure('show-ranges');
            rangeToggle.checked = true;
            rangeToggle.dispatchEvent({ type: 'change' });
            const towerA65WithToggle = rangeArcs().filter(a => near(a.r, 65 * scale, 0.8) && Math.abs(a.x - env.tilePoint(42.5, 42.5).px) < 40);
            assert.equal(towerA65WithToggle.length, 1, 'enabling #show-ranges while mounted ballista is selected in #entity-picker must draw ONLY ONE 65t ring for Tower A');
            assert.ok(hasRingAt(42.5, 42.5, 65) && !hasRingAt(45, 42, 65), 'Tower A mounted ballista must stay single tower-centered ring with #show-ranges ON');

            // 6. Global #show-ranges ON also checks Tower B, off-tower Mangonel, and terrain-rejected Ballista (72,42).
            assert.ok(hasRingAt(48.5, 42.5, 55), 'Tower B should render its mounted 55t mangonel');
            assert.ok(hasRingAt(39, 42, 55), 'off-tower Mangonel must stay centered on (39,42)');
            assert.ok(hasRingAt(72, 42, 65), 'terrain-unmounted Ballista must stay centered on (72,42)');
            assert.ok(!hasRingAt(72.5, 42.5, 65), 'Round Tower C must NOT mount Ballista on current clear terrain tile');
            rangeToggle.checked = false;
            rangeToggle.dispatchEvent({ type: 'change' });
            clickTile(5, 5);

            // 7. Serial-less co-located Catapult (39) and Trebuchet (40) at (18, 76) have distinct range keys,
            //    and selecting a co-located worker in #entity-picker clears any stale range ring!
            clickTile(18, 76);
            const picker = env.ensure('entity-picker');
            const catOpt = [...picker.options].find(o => /Catapult/.test(o.textContent));
            const trebOpt = [...picker.options].find(o => /Trebuchet/.test(o.textContent));
            const workerOpt = [...picker.options].find(o => o.value.startsWith('worker/'));
            assert.ok(catOpt && trebOpt && workerOpt, 'expected co-located Catapult, Trebuchet, and worker options');
            assert.notEqual(catOpt.value, trebOpt.value, 'serial-less unlike artillery must have distinct entity keys');

            picker.value = catOpt.value;
            picker.dispatchEvent({ type: 'change' });
            assert.ok(hasRingAt(18, 76, 58) && !hasRingAt(18, 76, 78), 'selecting serial-less Catapult must draw only 58t ring');

            picker.value = trebOpt.value;
            picker.dispatchEvent({ type: 'change' });
            assert.ok(hasRingAt(18, 76, 78) && !hasRingAt(18, 76, 58), 'selecting serial-less Trebuchet must draw only 78t ring');

            picker.value = workerOpt.value;
            picker.dispatchEvent({ type: 'change' });
            assert.equal(rangeArcs().length, 0, 'selecting co-located worker must clear any stale artillery range ring');

            // 8. Pre-build clear terrain survey (native 100 < Tower D builtTick 400) MUST NOT suppress Tower D's mounted Ballista at tick 500,
            //    whereas a fresh clear survey at native 600 (>= builtTick 400) DOES suppress it!
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            scrubTo(500);
            hoverTile(17, 17);
            assert.match(env.tip.textContent, /Mounted Tower Ballista 65t \(AI ref\)/, 'pre-build clear survey from tick 100 must NOT suppress Tower D built at tick 400: ' + env.tip.textContent);
            assert.ok(hasRingAt(17.5, 17.5, 65), 'Tower D must draw mounted 65t ring despite older pre-build clear survey');

            scrubTo(600);
            hoverTile(17, 17);
            assert.ok(!/Mounted Tower Ballista/.test(env.tip.textContent), 'fresh clear survey at tick 600 (>= builtTick 400) must suppress Tower D mount: ' + env.tip.textContent);
            assert.match(env.tip.textContent, /Ballista cap 65t \(AI ref\)/);
            env.dispose();
        """)

    def test_hotspot_and_fortification_overlap_preserves_range_discovery_and_site_picker(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.25) => Math.abs(a - b) <= tol;
            const rec = {
                schemaVersion: 3, matchId: 'overlap-coexist', map: 'Watch', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 901, nativeTick: 1000,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    [1, 1, 'built', 41, 14, 14], // Keep
                    [1, 1, 'built', 74, 42, 38], // Built Lookout Tower directly north of Perimeter Turret (underneath its displaced floating pill!)
                    [1, 1, 'plan', 75, 42, 42],  // Planned Perimeter Turret 4x4 -> center (43.5, 43.5), unfulfilled >=600t at tick 1000!
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 14, 14], [1, 74, 42, 38]], troops: [] },
                    { tick: 901, nativeTick: 1000, worldRecorded: true, buildings: [[1, 41, 14, 14], [1, 74, 42, 38]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const scale = Math.min((800 - 26) / 100, (600 - 42) / 100);
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            scrubTo(1000);

            assert.equal(env.ensure('show-hotspots').checked, true, 'hotspots layer should be enabled by default');
            const rangeArcs = () => env.ctx.ops.filter(o => o.op === 'strokeArc' && o.r >= 20 * scale && o.lineDash.length > 0);
            const hasRingAt = (tx, ty, radiusTiles) => {
                const pt = env.tilePoint(tx, ty);
                return rangeArcs().some(a => near(a.x, pt.px, 0.8) && near(a.y, pt.py, 0.8) && near(a.r, radiusTiles * scale, 0.8));
            };

            // Verify unfulfilled Perimeter Turret hotspot is rendered right on the planned turret.
            const pillOp = env.ctx.ops.find(o => o.op === 'fillText' && /1× Perimeter Turret/.test(o.text));
            assert.ok(pillOp, 'expected unfulfilled 1× Perimeter Turret hotspot pill');

            // 1. Hovering the planned turret icon center with hotspots ON still draws the 42t ring AND shows BOTH site + hotspot in #tip!
            const pt = env.tilePoint(43.5, 43.5);
            env.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: pt.clientX, clientY: pt.clientY, offsetX: pt.px, offsetY: pt.py });
            assert.ok(hasRingAt(43.5, 43.5, 42), 'default hotspot layer must NOT suppress Perimeter Turret 42t hover ring');
            assert.match(env.tip.textContent, /Perimeter Turret · Plan/);
            assert.match(env.tip.textContent, /Range · Garrison ~42t \(est\.\)/);
            assert.match(env.tip.textContent, /Hotspot · 1× Perimeter Turret unfulfilled/);

            // 2. Clicking the turret center selects the Perimeter Turret in #site-picker, persists 42t ring, AND lists hotspot in #entity-picker!
            env.canvas.dispatchEvent({ type: 'click', clientX: pt.clientX, clientY: pt.clientY });
            assert.ok(env.ensure('site-picker').value, 'clicking turret under hotspot must NOT leave #site-picker blank');
            assert.ok(hasRingAt(43.5, 43.5, 42), 'clicking turret under hotspot must persist its 42t range ring');
            const picker = env.ensure('entity-picker');
            assert.ok([...picker.options].some(o => /Hotspot · 1× Perimeter Turret/.test(o.textContent)), 'hotspot must stay reachable in #entity-picker');
            assert.ok([...picker.options].some(o => /Perimeter Turret · Copper/.test(o.textContent)), 'site must stay reachable in #entity-picker');

            // 3. Clearing selection, then hovering and clicking the floating hotspot pill STILL preserves the 42t ring & site picker!
            const clearPt = env.tilePoint(5, 5);
            env.canvas.dispatchEvent({ type: 'click', clientX: clearPt.clientX, clientY: clearPt.clientY });
            assert.equal(rangeArcs().length, 0);

            env.canvas.dispatchEvent({ type: 'pointermove', pointerId: 1, pointerType: 'mouse', clientX: env.canvas._left + pillOp.x, clientY: env.canvas._top + pillOp.y, offsetX: pillOp.x, offsetY: pillOp.y });
            assert.ok(hasRingAt(43.5, 43.5, 42), 'hovering displaced Perimeter Turret pill over Lookout Tower must show Perimeter 42t ring');
            assert.ok(!hasRingAt(43, 39, 52), 'displaced Perimeter Turret pill must NOT show underlying Lookout 52t ring');
            assert.match(env.tip.textContent, /Perimeter Turret · Plan/);
            assert.match(env.tip.textContent, /Range · Garrison ~42t \(est\.\)/);
            assert.ok(!/Lookout Tower/.test(env.tip.textContent), 'displaced Perimeter Turret pill must NOT misreport Lookout Tower: ' + env.tip.textContent);

            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + pillOp.x, clientY: env.canvas._top + pillOp.y });
            const selectedSiteOpt = [...env.ensure('site-picker').options].find(o => o.value === env.ensure('site-picker').value);
            assert.ok(selectedSiteOpt && /Perimeter Turret/.test(selectedSiteOpt.textContent),
                'clicking displaced Perimeter Turret pill over Lookout Tower must populate #site-picker with Perimeter Turret, got: ' + (selectedSiteOpt?.textContent || 'empty'));
            assert.ok(hasRingAt(43.5, 43.5, 42), 'clicking hotspot pill linked to Perimeter Turret must persist its 42t ring');
            assert.match(env.ensure('entity-detail').textContent, /Planned site unfulfilled/);
            env.dispose();
        """)

    def test_moat_patch_refusal_correlates_nine_tile_cancellations_across_checkpoints(self):
        self.run_viewer_js(r"""
            // FrontierRecording.cs:232-238 emits 9 per-tile moat plan rows per 3x3 patch,
            // and FrontierMoat.cs:206-210,369-374 logs one refusal and later retires the patch's 9 tiles.
            const constructionChanges = [[1, 1, 'built', 41, 12, 12]];
            // Patch 1 at (40, 40): 3x3 planned at native 100, refused at native 850, all 9 tiles cancelled at native 900.
            for (let dx = -1; dx <= 1; dx++) {
                for (let dy = -1; dy <= 1; dy++) {
                    constructionChanges.push([1, 1, 'plan', -1, 40 + dx, 40 + dy]);
                    constructionChanges.push([801, 1, 'cancel', -1, 40 + dx, 40 + dy]);
                }
            }
            // Patch 2 at (22, 62): 3x3 refused at native 850, retired 1500 ticks later at native 2350 (SurveyFrontierMoat cadence).
            for (let dx = -1; dx <= 1; dx++) {
                for (let dy = -1; dy <= 1; dy++) {
                    constructionChanges.push([1, 1, 'plan', -1, 22 + dx, 62 + dy]);
                    constructionChanges.push([2251, 1, 'cancel', -1, 22 + dx, 62 + dy]);
                }
            }
            // Patch 3 at (78, 78): unrefused 3x3 moat patch cancelled at native 900 -> collapses to ONE 1× patch cancellation (not 9×)!
            for (let dx = -1; dx <= 1; dx++) {
                for (let dy = -1; dy <= 1; dy++) {
                    constructionChanges.push([1, 1, 'plan', -1, 78 + dx, 78 + dy]);
                    constructionChanges.push([801, 1, 'cancel', -1, 78 + dx, 78 + dy]);
                }
            }
            const rec = {
                schemaVersion: 3, matchId: 'moat-patch-cancel', map: 'Moatfield', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 2401, nativeTick: 2500,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges,
                events: [
                    { tick: 751, seat: 1, message: 'Native moat plan refused at 40,40; height 8, ground height 8, logic 0. Cooling down this tile.' },
                    { tick: 751, seat: 1, message: 'Native moat plan refused at 22,62; steep bank. Cooling down this tile.' },
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                    { tick: 751, nativeTick: 850, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                    { tick: 801, nativeTick: 900, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                    { tick: 2401, nativeTick: 2500, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            const moatPills = () => env.ctx.ops.filter(o => o.op === 'fillText' && /moat/i.test(o.text));

            // At native tick 850 (refusal logged, cancellations not yet emitted): 1× at (40,40) and 1× at (22,62).
            scrubTo(850);
            assert.deepEqual(moatPills().map(o => o.text), ['1× Dug moat', '1× Dug moat']);

            // At native tick 900 (after 9-tile cancellation checkpoint): (40,40) MUST stay 1× (NEVER 10×!) with its native refusal reason,
            // and the separate unrefused 3x3 patch at (78,78) MUST count as 1× (NEVER 9×!).
            scrubTo(900);
            const pills900 = moatPills();
            assert.deepEqual(pills900.map(o => o.text), ['1× Dug moat', '1× Dug moat', '1× Dug moat'],
                'expected three 1× Dug moat hotspots (never 10× or 9×), got: ' + JSON.stringify(pills900.map(o => o.text)));

            // Clicking the (40,40) hotspot preserves the native refusal reason without "Plan cancelled before construction".
            const pt40 = env.tilePoint(40, 40);
            const pill40 = pills900.slice().sort((a, b) => Math.hypot(a.x - pt40.px, a.y - pt40.py) - Math.hypot(b.x - pt40.px, b.y - pt40.py))[0];
            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + pill40.x, clientY: env.canvas._top + pill40.y });
            const detail40 = env.ensure('entity-detail').textContent;
            assert.match(detail40, /1× Dug moat refused/);
            assert.match(detail40, /height 8, ground height 8, logic 0\. Cooling down this tile\./);
            assert.ok(!/Plan cancelled before construction/.test(detail40), 'subsumed patch cancellations must not leak into refusal reasons: ' + detail40);

            // At native tick 2500 (after delayed 1500-tick retirement of Patch 2 at 22,62): STILL three 1× hotspots!
            scrubTo(2500);
            assert.deepEqual(moatPills().map(o => o.text), ['1× Dug moat', '1× Dug moat', '1× Dug moat'],
                'delayed 1500-tick moat patch retirement must remain 1×');

            // A future moat refusal (at native 950) must NOT hide an earlier cancellation (at native 900) when scrubbed to 900!
            const futureRec = {
                schemaVersion: 3, matchId: 'moat-no-future-hide', map: 'Moatfield', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 901, nativeTick: 1000,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [
                    [1, 1, 'built', 41, 12, 12],
                    ...[[-1,-1],[-1,0],[-1,1],[0,-1],[0,0],[0,1],[1,-1],[1,0],[1,1]].flatMap(([dx, dy]) => [
                        [1, 1, 'plan', -1, 40 + dx, 40 + dy],
                        [801, 1, 'cancel', -1, 40 + dx, 40 + dy], // native 900
                    ]),
                ],
                events: [
                    { tick: 851, seat: 1, message: 'Native moat plan refused at 40,40; steep slope.' }, // native 950 (50 ticks AFTER cancel!)
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                    { tick: 801, nativeTick: 900, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                    { tick: 901, nativeTick: 1000, worldRecorded: true, buildings: [[1, 41, 12, 12]], troops: [] },
                ],
            };
            const envFuture = createViewerEnv([futureRec]);
            const sF = envFuture.ensure('scrub'); sF.value = '900'; sF.dispatchEvent({ type: 'input' });
            const pillsF900 = envFuture.ctx.ops.filter(o => o.op === 'fillText' && /moat/i.test(o.text));
            assert.deepEqual(pillsF900.map(o => o.text), ['1× Dug moat'],
                'future refusal at tick 950 must NOT hide an earlier 3x3 moat cancellation at tick 900');
            envFuture.dispose();
            env.dispose();
        """)

    def test_castle_service_refusal_and_estate_deferral_correlate_per_submission_and_preserve_both_reasons(self):
        self.run_viewer_js(r"""
            // FrontierCastleLayers.cs:103-109,154-155 and FrontierSettlement.cs:38-57,123-143 both log diagnostics
            // for the SAME castle-service placement submission (Granary, Market, Barracks):
            //   - Variant B (missing building / 80-tick timeout): requested@100 -> service refused@120 -> estate deferred@180
            //   - Variant A (immediate negative response -1): LogEstateOrder@100 + estate deferred@100 + requested@100 -> service refused@120
            // Each submission must count as 1× (and 2× after a later independent retry, NEVER 4×) while retaining BOTH recorded reasons!
            const rec = {
                schemaVersion: 3, matchId: 'paired-service-estate', map: 'Citadel', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 3301, nativeTick: 3400,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [[1, 1, 'built', 41, 14, 14]],
                castleServiceChanges: [
                    // Granary (40,40) Variant B — Submission 1 at native 100 (raw 1), refused at 120 (raw 21)
                    { tick: 1, seat: 1, name: 'granary', state: 'requested', reason: 'native build tool requested', x: 40, y: 40 },
                    { tick: 21, seat: 1, name: 'granary', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 40, y: 40 },
                    // Granary (40,40) Variant B — Independent retry Submission 2 at native 3200 (raw 3101), refused at 3220 (raw 3121)
                    { tick: 3101, seat: 1, name: 'granary', state: 'requested', reason: 'native build tool requested', x: 40, y: 40 },
                    { tick: 3121, seat: 1, name: 'granary', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 40, y: 40 },
                    // Market (64,40) Variant A (immediate -1) — Submission 1 at native 100 (raw 1), refused at 120 (raw 21)
                    { tick: 1, seat: 1, name: 'market', state: 'requested', reason: 'native build tool requested', x: 64, y: 40 },
                    { tick: 21, seat: 1, name: 'market', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 64, y: 40 },
                    // Market (64,40) Variant A — Independent retry Submission 2 at native 3200 (raw 3101), refused at 3220 (raw 3121)
                    { tick: 3101, seat: 1, name: 'market', state: 'requested', reason: 'native build tool requested', x: 64, y: 40 },
                    { tick: 3121, seat: 1, name: 'market', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 64, y: 40 },
                    // Barracks (40,70) partial log (no LogEstateOrder in events, only requested+refused+estate timeout)
                    { tick: 1, seat: 1, name: 'barracks', state: 'requested', reason: 'native build tool requested', x: 40, y: 70 },
                    { tick: 21, seat: 1, name: 'barracks', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 40, y: 70 },
                ],
                events: [
                    // Granary Submission 1: order at 100 + 80-tick timeout deferral at 180 (raw 81)
                    { tick: 1, seat: 1, message: 'Estate seat 1, keep owner 1, native 100, granary mapper 19 at 40,40, keep core, native mapper allowed, raw status 0, population 8/8.' },
                    { tick: 81, seat: 1, message: 'Estate seat 1 deferred granary at native 180, native placement unconfirmed, next native review 480.' },
                    // Granary Submission 2 (retry): order at 3200 + 80-tick timeout deferral at 3280 (raw 3181)
                    { tick: 3101, seat: 1, message: 'Estate seat 1, keep owner 1, native 3200, granary mapper 19 at 40,40, keep core, native mapper allowed, raw status 0, population 8/8.' },
                    { tick: 3181, seat: 1, message: 'Estate seat 1 deferred granary at native 3280, native placement unconfirmed, next native review 3580.' },
                    // Market Submission 1: order at 100 + immediate negative response -1 at 100 (raw 1)
                    { tick: 1, seat: 1, message: 'Estate seat 1, keep owner 1, native 100, market mapper 26 at 64,40, keep core, native mapper allowed, raw status -1, population 8/8.' },
                    { tick: 1, seat: 1, message: 'Estate seat 1 deferred market at native 100, native placement response -1, next native review 400.' },
                    // Market Submission 2 (retry): order at 3200 + immediate negative response -1 at 3200 (raw 3101)
                    { tick: 3101, seat: 1, message: 'Estate seat 1, keep owner 1, native 3200, market mapper 26 at 64,40, keep core, native mapper allowed, raw status -1, population 8/8.' },
                    { tick: 3101, seat: 1, message: 'Estate seat 1 deferred market at native 3200, native placement response -1, next native review 3500.' },
                    // Barracks partial log (no LogEstateOrder): timeout at 180 (raw 81)
                    { tick: 81, seat: 1, message: 'Estate seat 1 deferred barracks at native 180, native placement unconfirmed, next native review 480.' },
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 21, nativeTick: 120, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 81, nativeTick: 180, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 3101, nativeTick: 3200, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 3121, nativeTick: 3220, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 3181, nativeTick: 3280, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            const pills = () => env.ctx.ops.filter(o => o.op === 'fillText' && /^\d+× /.test(o.text));
            const pillFor = re => pills().filter(o => re.test(o.text));
            const inspectPill = op => {
                env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + op.x, clientY: env.canvas._top + op.y });
                return env.ensure('entity-detail').textContent;
            };

            // Tick 100: Market has immediate -1 (1×); Granary & Barracks have only requested (0×).
            scrubTo(100);
            assert.deepEqual(pillFor(/Market/).map(o => o.text), ['1× Market']);
            assert.equal(pillFor(/Granary/).length, 0);
            assert.equal(pillFor(/Barracks/).length, 0);

            // Tick 120: Granary gets service refusal (1×); Market gets service refusal for SAME submission -> MUST stay 1× (NOT 2×!) with BOTH reasons!
            scrubTo(120);
            assert.deepEqual(pillFor(/Granary/).map(o => o.text), ['1× Granary']);
            assert.deepEqual(pillFor(/Market/).map(o => o.text), ['1× Market'], 'Market immediate -1 + 20t service refusal must stay 1×');
            assert.deepEqual(pillFor(/Barracks/).map(o => o.text), ['1× Barracks']);
            const market120 = inspectPill(pillFor(/Market/)[0]);
            assert.match(market120, /1× Market/);
            assert.match(market120, /native placement response -1/);
            assert.match(market120, /no native building after build-tool request/);

            // Tick 180: Granary & Barracks receive 80-tick estate timeout -> BOTH must stay 1× (NOT 2×!) and retain BOTH reasons!
            scrubTo(180);
            assert.deepEqual(pillFor(/Granary/).map(o => o.text), ['1× Granary'], 'Granary 20t refusal + 80t timeout must stay 1×');
            assert.deepEqual(pillFor(/Barracks/).map(o => o.text), ['1× Barracks'], 'Barracks partial log must correlate to 1× at (40,70) without keep duplicate');
            const granary180 = inspectPill(pillFor(/Granary/)[0]);
            assert.match(granary180, /1× Granary refused/);
            assert.match(granary180, /no native building after build-tool request/);
            assert.match(granary180, /native placement unconfirmed/);
            const barracks180 = inspectPill(pillFor(/Barracks/)[0]);
            assert.match(barracks180, /tile 40, 70/);
            assert.match(barracks180, /no native building after build-tool request/);
            assert.match(barracks180, /native placement unconfirmed/);

            // Tick 3200: Market retry gets immediate -1 -> rises to 2×; Granary still 1× until 3220.
            scrubTo(3200);
            assert.deepEqual(pillFor(/Market/).map(o => o.text), ['2× Market']);
            assert.deepEqual(pillFor(/Granary/).map(o => o.text), ['1× Granary']);

            // Tick 3220: Granary retry gets service refusal -> 2×; Market retry gets service refusal -> stays 2× (NEVER 4×!).
            scrubTo(3220);
            assert.deepEqual(pillFor(/Granary/).map(o => o.text), ['2× Granary']);
            assert.deepEqual(pillFor(/Market/).map(o => o.text), ['2× Market'], 'two Market submissions must total 2×, never 4×');

            // Tick 3280: Granary retry gets 80-tick timeout -> stays 2× (NEVER 4×!) with both reasons preserved!
            scrubTo(3280);
            assert.deepEqual(pillFor(/Granary/).map(o => o.text), ['2× Granary'], 'two Granary submissions must total 2×, never 4×');
            assert.deepEqual(pillFor(/Market/).map(o => o.text), ['2× Market']);
            const granary3280 = inspectPill(pillFor(/Granary/)[0]);
            assert.match(granary3280, /2× Granary refused/);
            assert.match(granary3280, /no native building after build-tool request.*\(2×\)/);
            assert.match(granary3280, /native placement unconfirmed \(2×\)/);
            env.dispose();
        """)

    def test_pre_submission_estate_deferrals_keep_unrecorded_anchor_after_observed_or_failed_submission(self):
        self.run_viewer_js(r"""
            // Pre-submission estate misses (Captain.cs:340-438: "no suitable resource or castle service site",
            // "site outside buildable bounds or reserved", etc.) have NO submitted cursor and must NEVER
            // inherit a previously submitted/observed service cursor or merge into a prior placement refusal.
            const rec = {
                schemaVersion: 3, matchId: 'pre-submission-separation', map: 'Keepyard', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 201, nativeTick: 300,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper' }],
                constructionChanges: [[1, 1, 'built', 41, 14, 14]], // Keep 7x7 -> center (17, 17)
                castleServiceChanges: [
                    // Case 1 (Bakery): requested at (40,40) at native 100, service observed at 120.
                    { tick: 1, seat: 1, name: 'bakery', state: 'requested', reason: 'native build tool requested', x: 40, y: 40 },
                    { tick: 21, seat: 1, name: 'bakery', state: 'observed', reason: 'native building observed', x: 40, y: 40 },
                    // Case 2 (Granary): requested at (60,40) at 100, service refused at 120, estate observed at 130, blocked search at 150.
                    { tick: 1, seat: 1, name: 'granary', state: 'requested', reason: 'native build tool requested', x: 60, y: 40 },
                    { tick: 21, seat: 1, name: 'granary', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 60, y: 40 },
                    // Case 3 (Market): requested at (40,65) at 100, immediate -1 at 100, service refused at 120, blocked search at 180.
                    { tick: 1, seat: 1, name: 'market', state: 'requested', reason: 'native build tool requested', x: 40, y: 65 },
                    { tick: 21, seat: 1, name: 'market', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 40, y: 65 },
                    // Case 4 (Armoury partial log): no LogEstateOrder or requested, only immediate -1 at 100 and service refused at 120 at (75,75).
                    { tick: 21, seat: 1, name: 'armoury', state: 'refused', reason: 'no native building after build-tool request; cool down cursor and try another', x: 75, y: 75 },
                ],
                events: [
                    // Case 1 (Bakery): order at 100, estate observed at 110, independent site-search misses at 110 & 150!
                    { tick: 1, seat: 1, message: 'Estate seat 1, keep owner 1, native 100, bakery mapper 17 at 40,40, keep core, native mapper allowed, raw status 0, population 8/8.' },
                    { tick: 11, seat: 1, message: 'Estate seat 1 observed bakery at native 110 for 40,40 as structure 41 serial 41.' },
                    { tick: 11, seat: 1, message: 'Estate seat 1 deferred bakery at native 110, no suitable resource or castle service site, next native review 185.' },
                    { tick: 51, seat: 1, message: 'Estate seat 1 deferred bakery at native 150, site outside buildable bounds or reserved, next native review 300.' },
                    // Case 2 (Granary): order at 100, estate observed at 130 (after service refused at 120), independent blocked search at 150!
                    { tick: 1, seat: 1, message: 'Estate seat 1, keep owner 1, native 100, granary mapper 19 at 60,40, keep core, native mapper allowed, raw status 0, population 8/8.' },
                    { tick: 31, seat: 1, message: 'Estate seat 1 observed granary at native 130 for 60,40 as structure 42 serial 42.' },
                    { tick: 51, seat: 1, message: 'Estate seat 1 deferred granary at native 150, site outside buildable bounds or reserved, next native review 300.' },
                    // Case 3 (Market): order at 100 + immediate -1 at 100, then independent blocked search at 180 (after 75t retry delay)!
                    { tick: 1, seat: 1, message: 'Estate seat 1, keep owner 1, native 100, market mapper 26 at 40,65, keep core, native mapper allowed, raw status -1, population 8/8.' },
                    { tick: 1, seat: 1, message: 'Estate seat 1 deferred market at native 100, native placement response -1, next native review 175.' },
                    { tick: 81, seat: 1, message: 'Estate seat 1 deferred market at native 180, site outside buildable bounds or reserved, next native review 330.' },
                    // Case 4 (Armoury partial log): immediate -1 at 100 with NO LogEstateOrder/requested.
                    { tick: 1, seat: 1, message: 'Estate seat 1 deferred armoury at native 100, native placement response -1, next native review 175.' },
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 21, nativeTick: 120, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                    { tick: 101, nativeTick: 200, worldRecorded: true, buildings: [[1, 41, 14, 14]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            const pills = () => env.ctx.ops.filter(o => o.op === 'fillText' && /^\d+× /.test(o.text));
            const pillFor = re => pills().filter(o => re.test(o.text));
            const inspectPill = op => {
                env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + op.x, clientY: env.canvas._top + op.y });
                return env.ensure('entity-detail').textContent;
            };

            // Case 4 at tick 100: without any request record, tick 100 must NOT leak tick 120's (75,75) cursor backwards in time!
            scrubTo(100);
            const arm100 = pillFor(/Armoury/);
            assert.equal(arm100.length, 1);
            const armDetail100 = inspectPill(arm100[0]);
            assert.match(armDetail100, /keep anchor · exact location unrecorded/, 'partial log at tick 100 must not leak future tick 120 cursor: ' + armDetail100);

            // Scrub to tick 200 and verify Cases 1, 2, and 3!
            scrubTo(200);

            // Case 1 (Bakery): BOTH pre-submission misses stay at keep anchor (2× Bakery blocked, exact location unrecorded) — NEVER at (40,40)!
            const bakeryPills = pillFor(/Bakery/);
            assert.deepEqual(bakeryPills.map(o => o.text), ['2× Bakery'], 'expected single keep-anchored 2× Bakery hotspot, got: ' + JSON.stringify(bakeryPills.map(o => o.text)));
            const bakeryDetail = inspectPill(bakeryPills[0]);
            assert.match(bakeryDetail, /keep anchor · exact location unrecorded/, 'Bakery pre-submission misses must NOT inherit observed (40,40) cursor: ' + bakeryDetail);
            assert.ok(!/tile 40, 40/.test(bakeryDetail));
            assert.match(bakeryDetail, /no suitable resource or castle service site/);
            assert.match(bakeryDetail, /site outside buildable bounds or reserved/);

            // Case 2 (Granary): TWO separate hotspots — 1× refused at (60,40) AND 1× keep-anchored blocked (never merged into 1×)!
            const granaryPills = pillFor(/Granary/);
            assert.deepEqual(granaryPills.map(o => o.text), ['1× Granary', '1× Granary'],
                'Granary service refusal at (60,40) and post-observed blocked search must remain TWO separate 1× hotspots, got: ' + JSON.stringify(granaryPills.map(o => o.text)));
            const granaryDetails = granaryPills.map(inspectPill);
            assert.ok(granaryDetails.some(d => /1× Granary refused/.test(d) && /tile 60, 40/.test(d)), 'missing (60,40) Granary service refusal: ' + JSON.stringify(granaryDetails));
            assert.ok(granaryDetails.some(d => /1× Granary blocked/.test(d) && /keep anchor · exact location unrecorded/.test(d)), 'missing keep-anchored Granary blocked search: ' + JSON.stringify(granaryDetails));

            // Case 3 (Market): TWO separate hotspots — 1× correlated failure at (40,65) AND 1× keep-anchored blocked retry at tick 180 (never 2× at (40,65))!
            const marketPills = pillFor(/Market/);
            assert.deepEqual(marketPills.map(o => o.text), ['1× Market', '1× Market'],
                'Market correlated failure at (40,65) and later blocked search at tick 180 must remain TWO separate 1× hotspots, got: ' + JSON.stringify(marketPills.map(o => o.text)));
            const marketDetails = marketPills.map(inspectPill);
            assert.ok(marketDetails.some(d => /tile 40, 65/.test(d) && /native placement response -1/.test(d) && /no native building after build-tool request/.test(d)),
                'Market (40,65) hotspot must keep correlated 1× with both placement reasons: ' + JSON.stringify(marketDetails));
            assert.ok(marketDetails.some(d => /1× Market blocked/.test(d) && /keep anchor · exact location unrecorded/.test(d) && /site outside buildable bounds or reserved/.test(d)),
                'Market tick-180 blocked search must stay separate at keep anchor: ' + JSON.stringify(marketDetails));
            env.dispose();
        """)

    def test_hotspot_fade_and_resolved_pure_helpers(self):
        self.run_js("""
            const near = (a, b, tol = 1e-6) => Math.abs(a - b) <= tol;

            // 1. Recent 1x hotspot stays at full opacity 1.0 up to 1200 ticks after lastTick.
            const oneOff = { id: '1/kind:34/40,40', owner: 1, kind: 34, tileX: 40, tileY: 40, x: 40, y: 40, count: 1, firstTick: 1000, lastTick: 1000, anchoredToKeep: false };
            assert.equal(hotspotOpacity(oneOff, 999), 0, 'future hotspot before lastTick must have alpha 0');
            assert.equal(hotspotOpacity(oneOff, 1000), 1);
            assert.equal(hotspotOpacity(oneOff, 1600), 1);
            assert.equal(hotspotOpacity(oneOff, 2200), 1);

            // 2. Smooth fade over 1200..4800 ticks after lastTick, hiding cleanly at >= 4800.
            const a2800 = hotspotOpacity(oneOff, 2800); // age 1800 -> 3000/3600 = 5/6
            const a4000 = hotspotOpacity(oneOff, 4000); // age 3000 -> 0.5
            const a5200 = hotspotOpacity(oneOff, 5200); // age 4200 -> 1/6
            assert.ok(near(a2800, 5 / 6), 'expected 5/6 at age 1800, got ' + a2800);
            assert.ok(near(a4000, 0.5), 'expected 0.5 at age 3000, got ' + a4000);
            assert.ok(near(a5200, 1 / 6), 'expected 1/6 at age 4200, got ' + a5200);
            assert.ok(a2800 > a4000 && a4000 > a5200 && a5200 > 0);
            assert.equal(hotspotOpacity(oneOff, 5800), 0, 'age 4800 must hide cleanly');
            assert.equal(hotspotOpacity(oneOff, 12000), 0, 'stale > fade window must stay 0');

            // 3. Repeated unresolved hotspot (count >= 3) stays legible longer before fading and hides once stale.
            const repeated = { ...oneOff, count: 5 };
            assert.equal(hotspotOpacity(repeated, 2200), 1);
            assert.equal(hotspotOpacity(repeated, 4600), 1, 'repeated hotspot should stay 1.0 at age 3600');
            const rep4800 = hotspotOpacity(repeated, 5800); // age 4800 -> 0.8
            assert.ok(rep4800 >= 0.75 && rep4800 < 1, 'repeated hotspot at age 4800 must remain clearly legible, got ' + rep4800);
            assert.ok(near(hotspotOpacity(repeated, 7600), 0.5), 'repeated hotspot at age 6600 should be 0.5');
            assert.equal(hotspotOpacity(repeated, 10600), 0, 'repeated hotspot past extended fade window must hide cleanly');

            // 4. Resolved hotspot fades rapidly (<= 400 ticks) and clears cleanly without upward jump.
            assert.ok(near(hotspotOpacity(oneOff, 1200, { resolvedTick: 1200 }), 0.65), 'resolved hotspot should soften immediately on build tick');
            assert.ok(near(hotspotOpacity(oneOff, 1400, { resolvedTick: 1200 }), 0.325), 'resolved hotspot should fade rapidly at +200 ticks');
            assert.equal(hotspotOpacity(oneOff, 1600, { resolvedTick: 1200 }), 0, 'resolved hotspot must clear cleanly by +400 ticks');
            assert.equal(hotspotOpacity(oneOff, 2000, { resolvedTick: 1200 }), 0);
            // Already faded to 0.5 at tick 4000 before resolution: resolving at 4000 must NOT jump upward to 0.65.
            assert.ok(near(hotspotOpacity(oneOff, 4000, { resolvedTick: 4000 }), 0.5));
            assert.ok(near(hotspotOpacity(oneOff, 4200, { resolvedTick: 4000 }), 0.325));
            assert.equal(hotspotOpacity(oneOff, 4400, { resolvedTick: 4000 }), 0);

            // 5. Selected hotspot ALWAYS stays at 1.0 (stale or resolved); hovered boosts visible fading hotspot only.
            assert.equal(hotspotOpacity(oneOff, 20000, { selected: true }), 1, 'selected stale hotspot must stay 1.0');
            assert.equal(hotspotOpacity(oneOff, 5000, { resolvedTick: 1200, selected: true }), 1, 'selected resolved hotspot must stay 1.0');
            assert.equal(hotspotOpacity(oneOff, 999, { selected: true }), 0, 'future hotspot must still be 0 even if selected');
            assert.ok(hotspotOpacity(oneOff, 5200, { hovered: true }) >= 0.9, 'hovering faintly visible hotspot must boost legibility');
            assert.equal(hotspotOpacity(oneOff, 5800, { hovered: true }), 0, 'hovered flag must not revive already-hidden hotspot');

            // 6. hotspotResolvedTick checks footprint overlap, friendly ownership/allies, build timeline, keep-anchor, and masonry.
            const standingMillOverlap = [{ owner: 1, kind: 34, minX: 38, maxX: 40, minY: 38, maxY: 40, builtTick: 1200 }];
            assert.equal(hotspotResolvedTick(oneOff, standingMillOverlap), 1200, 'multi-tile friendly building overlapping hotspot tile resolves it');
            const adjacentNotOverlapping = [{ owner: 1, kind: 34, minX: 41, maxX: 43, minY: 40, maxY: 42, builtTick: 1200 }];
            assert.equal(hotspotResolvedTick(oneOff, adjacentNotOverlapping), null, 'adjacent non-overlapping building must not resolve');
            const preExistingBuilding = [{ owner: 1, kind: 17, minX: 38, maxX: 41, minY: 38, maxY: 41, builtTick: 500 }];
            assert.equal(hotspotResolvedTick(oneOff, preExistingBuilding), null, 'building built BEFORE failure must not resolve newer failure');
            const sameTickSameKind = [{ owner: 1, kind: 34, minX: 40, maxX: 42, minY: 40, maxY: 42, builtTick: 1000 }];
            assert.equal(hotspotResolvedTick(oneOff, sameTickSameKind), 1000, 'same-tick matching kind resolves');
            const sameTickKeep = [{ owner: 1, kind: 41, minX: 37, maxX: 43, minY: 37, maxY: 43, builtTick: 1000 }];
            assert.equal(hotspotResolvedTick(oneOff, sameTickKeep), null, 'same-tick pre-existing different kind must not falsely resolve');
            const keepAnchored = { ...oneOff, anchoredToKeep: true };
            assert.equal(hotspotResolvedTick(keepAnchored, standingMillOverlap), null, 'keep-anchored hotspot must never resolve via keep overlap');
            const enemyBuilding = [{ owner: 2, kind: 34, minX: 39, maxX: 41, minY: 39, maxY: 41, builtTick: 1200 }];
            assert.equal(hotspotResolvedTick(oneOff, enemyBuilding), null, 'enemy building must not resolve friendly hotspot');
            assert.equal(hotspotResolvedTick(oneOff, enemyBuilding, { isFriendly: (a, b) => a === b || (a === 2 && b === 1) }), 1200, 'allied friendly building resolves hotspot');
            const standingWall = [{ owner: 1, kind: -25, minX: 40, maxX: 40, minY: 40, maxY: 40, builtTick: 1200 }];
            assert.equal(hotspotResolvedTick(oneOff, standingWall), null, 'masonry must not resolve structure hotspot');
            const wallHotspot = { ...oneOff, kind: -25 };
            assert.equal(hotspotResolvedTick(wallHotspot, standingWall), 1200, 'standing matching masonry resolves masonry hotspot');
        """)

    def test_hotspot_fade_and_resolved_standing_building_in_viewer(self):
        self.run_viewer_js(r"""
            const near = (a, b, tol = 0.02) => Math.abs(a - b) <= tol;
            const rec = {
                schemaVersion: 3, matchId: 'hotspot-fade-viewer', map: 'Meadow', recordingSeat: 1, battlefieldSeat: 1,
                clockMap: [[1, 100]], tick: 10001, nativeTick: 10100,
                mapInfo: { width: 100, height: 100, loadedSize: 100 },
                scores: [{ seat: 1, name: 'Copper', team: 1 }, { seat: 2, name: 'Widow', team: 2 }],
                castleServiceChanges: [
                    // 1. 1x Mill refused at (40, 40) at native 200 -> standing Mill built at (39, 39) (3x3 covers 39..41) at native 500!
                    { tick: 101, seat: 1, name: 'mill', state: 'refused', reason: 'no native building after build-tool request', x: 40, y: 40 },
                    // 2. 1x Hovel refused at (65, 65) at native 200, Bakery built at (65, 65) at native 500, THEN newer Hovel refusal at native 700!
                    { tick: 101, seat: 1, name: 'hovel', state: 'refused', reason: 'temporary obstacle', x: 65, y: 65 },
                    { tick: 601, seat: 1, name: 'hovel', state: 'refused', reason: 'still blocked after bakery stood', x: 65, y: 65 },
                    // 3. Repeated 4x Iron mine refused at (75, 30) at native 200, 300, 400, 500 (never built).
                    { tick: 101, seat: 1, name: 'iron', state: 'refused', reason: 'no iron patch', x: 75, y: 30 },
                    { tick: 201, seat: 1, name: 'iron', state: 'refused', reason: 'no iron patch', x: 75, y: 30 },
                    { tick: 301, seat: 1, name: 'iron', state: 'refused', reason: 'no iron patch', x: 75, y: 30 },
                    { tick: 401, seat: 1, name: 'iron', state: 'refused', reason: 'no iron patch', x: 75, y: 30 },
                    // 4. Keep-anchored 2x Barracks waiting at native 200..300 (must NOT be cleared by standing Keep!).
                    { tick: 101, seat: 1, name: 'barracks', state: 'waiting', reason: 'service resource floors not met', x: 0, y: 0 },
                    { tick: 201, seat: 1, name: 'barracks', state: 'waiting', reason: 'service resource floors not met', x: 0, y: 0 },
                    // 5. 1x Bakery refused for Copper at (30, 30) at native 200, then ENEMY (Widow) builds on (30, 30) at native 500!
                    { tick: 101, seat: 1, name: 'bakery', state: 'refused', reason: 'contested ground', x: 30, y: 30 },
                ],
                constructionChanges: [
                    [1, 1, 'built', 41, 14, 14],      // Copper Keep (7x7 -> 14..20, 14..20)
                    [1, 2, 'built', 41, 80, 80],      // Widow Keep
                    [401, 1, 'built', 34, 39, 39],    // Copper Mill built at native 500 (3x3 -> 39..41, overlaps (40,40))
                    [401, 1, 'built', 17, 65, 65],    // Copper Bakery built at native 500 at (65,65)
                    [401, 2, 'built', 17, 30, 30],    // Enemy Widow Bakery built at native 500 at (30,30)
                    [1, 1, 'plan', 20, 25, 75],       // Unresolved 1x Quarry cancelled at native 200
                    [101, 1, 'cancel', 20, 25, 75],
                ],
                frames: [
                    { tick: 1, nativeTick: 100, worldRecorded: true, buildings: [[1, 41, 14, 14], [2, 41, 80, 80]], troops: [] },
                    { tick: 301, nativeTick: 400, worldRecorded: true, buildings: [[1, 41, 14, 14], [2, 41, 80, 80]], troops: [] },
                    { tick: 401, nativeTick: 500, worldRecorded: true, buildings: [[1, 41, 14, 14], [2, 41, 80, 80], [1, 34, 39, 39], [1, 17, 65, 65], [2, 17, 30, 30]], troops: [] },
                    { tick: 10001, nativeTick: 10100, worldRecorded: true, buildings: [[1, 41, 14, 14], [2, 41, 80, 80], [1, 34, 39, 39], [1, 17, 65, 65], [2, 17, 30, 30]], troops: [] },
                ],
            };
            const env = createViewerEnv([rec]);
            const allocAfterMount = Path2D.allocations;
            const scrubTo = tick => { const s = env.ensure('scrub'); s.value = String(tick); s.dispatchEvent({ type: 'input' }); };
            const pillOp = re => env.ctx.ops.find(o => o.op === 'fillText' && re.test(o.text));

            // At tick 400 (before Mill is built): Mill hotspot is full opacity 1.0, Barracks keep-anchored is 1.0.
            scrubTo(400);
            assert.ok(near(pillOp(/^1× Mill/).globalAlpha, 1.0), 'recent unresolved Mill hotspot must render at alpha 1.0');
            assert.ok(near(pillOp(/^2× Barracks/).globalAlpha, 1.0), 'keep-anchored Barracks must not be falsely cleared by Keep');

            // At tick 500 (Mill stands on 39..41 overlapping 40,40): Mill hotspot immediately softens to 0.65.
            scrubTo(500);
            const mill500 = pillOp(/^1× Mill/);
            assert.ok(mill500 && near(mill500.globalAlpha, 0.65), 'Mill hotspot should soften to ~0.65 when standing Mill appears, got ' + mill500?.globalAlpha);

            // At tick 700 (+200 ticks after Mill stood): rapidly fading (~0.325).
            scrubTo(700);
            const mill700 = pillOp(/^1× Mill/);
            assert.ok(mill700 && near(mill700.globalAlpha, 0.325), 'Mill hotspot should fade rapidly to ~0.325 at +200 ticks, got ' + mill700?.globalAlpha);

            // At tick 900 (+400 ticks after Mill stood): Mill hotspot is completely cleared from canvas!
            // Meanwhile Hovel at (65,65) had a NEWER failure at tick 700 (> builtTick 500) so it stays 1.0!
            // And Bakery at (30,30) was only overlapped by ENEMY Widow's building so it stays 1.0!
            scrubTo(900);
            assert.equal(pillOp(/Mill/), undefined, 'resolved 1x Mill hotspot must clear completely by +400 ticks');
            assert.ok(near(pillOp(/^2× Hovel/).globalAlpha, 1.0), 'newer failure after building stood must NOT be cleared');
            assert.ok(near(pillOp(/^1× Bakery/).globalAlpha, 1.0), 'enemy building must NOT clear friendly hotspot');

            // Clicking tile (40, 40) hits the standing Mill directly (zero ghost hotspot pill) while allowing sidebar inspection!
            const pt40 = env.tilePoint(40, 40);
            env.canvas.dispatchEvent({ type: 'click', clientX: pt40.clientX, clientY: pt40.clientY });
            const picker = env.ensure('entity-picker');
            const selectedOpt = [...picker.options].find(o => o.value === picker.value);
            assert.ok(selectedOpt && /Mill · Copper/.test(selectedOpt.textContent), 'clicking built Mill tile must select Mill, got ' + selectedOpt?.textContent);
            const millHotspotOpt = [...picker.options].find(o => o.value.startsWith('hotspot/') && /Mill/.test(o.textContent));
            assert.ok(millHotspotOpt, 'resolved Mill hotspot should still be inspectable from sidebar #entity-picker');
            picker.value = millHotspotOpt.value;
            picker.dispatchEvent({ type: 'change' });
            const selectedMillPill = pillOp(/^1× Mill/);
            assert.ok(selectedMillPill && near(selectedMillPill.globalAlpha, 1.0), 'selecting resolved hotspot from sidebar must render it at 1.0 opacity');

            // Clicking open ground deselects the hotspot and hides it cleanly again.
            const openPt = env.tilePoint(5, 5);
            env.canvas.dispatchEvent({ type: 'click', clientX: openPt.clientX, clientY: openPt.clientY });
            assert.equal(pillOp(/Mill/), undefined, 'deselecting resolved hotspot must hide it again');

            // Time-based fade on unresolved 1x Quarry (lastTick = 200):
            // At tick 1400 (age 1200): 1.0; at tick 3200 (age 3000): 0.5; hovering boosts opacity >= 0.92!
            scrubTo(1400);
            assert.ok(near(pillOp(/^1× Quarry/).globalAlpha, 1.0), 'Quarry at age 1200 must stay 1.0');
            scrubTo(3200);
            const quarry3200 = pillOp(/^1× Quarry/);
            assert.ok(quarry3200 && near(quarry3200.globalAlpha, 0.5), 'Quarry at age 3000 should fade to 0.5, got ' + quarry3200?.globalAlpha);
            env.canvas.dispatchEvent({
                type: 'pointermove', pointerId: 1, pointerType: 'mouse',
                clientX: env.canvas._left + quarry3200.x, clientY: env.canvas._top + quarry3200.y,
                offsetX: quarry3200.x, offsetY: quarry3200.y,
            });
            const quarryHovered = pillOp(/^1× Quarry/);
            assert.ok(quarryHovered && quarryHovered.globalAlpha >= 0.9, 'hovering faded Quarry pill must boost opacity >= 0.9, got ' + quarryHovered?.globalAlpha);
            env.canvas.dispatchEvent({ type: 'pointerleave', pointerId: 1, pointerType: 'mouse' });
            assert.ok(near(pillOp(/^1× Quarry/).globalAlpha, 0.5), 'leaving faded Quarry pill must restore 0.5 opacity');

            // Select Quarry at tick 3200, then scrub past stale window (tick 5500, age 5300 > 4800):
            // Selected Quarry stays crisp 1.0 while unselected Bakery (lastTick 200, age 5300) is hidden!
            env.canvas.dispatchEvent({ type: 'click', clientX: env.canvas._left + quarry3200.x, clientY: env.canvas._top + quarry3200.y });
            scrubTo(5500);
            assert.ok(near(pillOp(/^1× Quarry/).globalAlpha, 1.0), 'selected stale Quarry must remain 1.0');
            assert.equal(pillOp(/Bakery/), undefined, 'unselected stale 1x Bakery past 4800 ticks must hide cleanly');

            // Repeated 4x Iron mine (lastTick = 500) is STILL clearly legible at tick 5300 (age 4800 -> alpha 0.8),
            // and hides cleanly at tick 10100 (age 9600)!
            scrubTo(5300);
            const iron5300 = pillOp(/^4× Iron mine/);
            assert.ok(iron5300 && near(iron5300.globalAlpha, 0.8), 'repeated 4x Iron mine at age 4800 should stay legible at ~0.8, got ' + iron5300?.globalAlpha);
            scrubTo(10100);
            assert.equal(pillOp(/Iron mine/), undefined, 'repeated 4x Iron mine past extended fade window must hide cleanly');

            // Layer toggle OFF hides even a currently selected hotspot cleanly; toggling ON restores it!
            const hsToggle = env.ensure('show-hotspots');
            hsToggle.checked = false;
            hsToggle.dispatchEvent({ type: 'change' });
            assert.equal(pillOp(/Quarry/), undefined, 'toggling #show-hotspots OFF must hide selected hotspot too');
            hsToggle.checked = true;
            hsToggle.dispatchEvent({ type: 'change' });
            assert.ok(near(pillOp(/^1× Quarry/).globalAlpha, 1.0), 'toggling #show-hotspots ON must restore selected hotspot at 1.0');

            assert.equal(Path2D.allocations, allocAfterMount, 'hotspot fade/resolution rendering must allocate zero new Path2D objects');
            env.dispose();
        """)
