"""Replay timeline state and historical recording compatibility in the JavaScript viewer."""
from pathlib import Path
import json
import re
import shutil
import subprocess
import unittest

ROOT = Path(__file__).resolve().parents[1]
VIEWER = ROOT / 'Mods/PlayerSkirmish/replay.html'


class ReplayViewerTest(unittest.TestCase):
    def run_viewer(self, match, assertions):
        if not shutil.which('node'):
            self.skipTest('Node.js is unavailable')
        script = re.findall(r'<script>(.*?)</script>', VIEWER.read_text(encoding='utf-8'), re.S)[0]
        harness = r'''
const vm=require('vm');
const assert=require('assert');
class Element {
  constructor(){this.children=[];this.style={};this.dataset={};this.attributes={};this.listeners={};this.hidden=false;this.textContent='';this.value='';this.checked=true;this.clientWidth=700;this.clientHeight=430;}
  append(...items){this.children.push(...items);}
  prepend(item){this.children.unshift(item);}
  replaceChildren(...items){this.children=items;}
  querySelectorAll(){return [];}
  addEventListener(event,callback){this.listeners[event]=callback;}
  cloneNode(){return new Element();}
  setAttribute(name,value){this.attributes[name]=value;}
  getAttribute(name){return this.attributes[name];}
  get childElementCount(){return this.children.length;}
  getContext(){return context;}
  getBoundingClientRect(){return {left:0,top:0};}
}
const operations=[];
const context=new Proxy({}, {get(target,key){return target[key] || ((...args)=>operations.push([key,...args]));},set(target,key,value){operations.push(['set',key,value]);target[key]=value;return true;}});
const elements=new Map();
const document={
  querySelector(selector){if(!elements.has(selector))elements.set(selector,new Element());return elements.get(selector);},
  createElement(){return new Element();},createTextNode(text){return {textContent:text};}
};
document.querySelector('#owner').value='all';
document.querySelector('#rate').value='350';
document.querySelector('#show-losses').checked=false;
document.querySelector('#data').textContent=JSON.stringify(MATCH);
const sandbox={document,window:{devicePixelRatio:1,addEventListener(){}},setInterval,clearInterval,console,assert,operations,context};
vm.runInNewContext(SCRIPT.replace('return function stopViewer()',()=>'{\n'+ASSERTIONS+'\n}\nreturn function stopViewer()')+'\nif(!stopMounted)throw Error(importStatus.textContent);',sandbox);
'''
        harness = ('const MATCH=' + json.dumps(match) + ';\nconst SCRIPT=' + json.dumps(script) +
                   ';\nconst ASSERTIONS=' + json.dumps(assertions) + ';\n' + harness)
        result = subprocess.run(['node', '-'], input=harness, text=True, capture_output=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    @staticmethod
    def frame(tick, buildings=None):
        return dict(tick=tick, population=20, food=50, gold=300,
                    buildings=buildings or [[1, 41, 10, 10]], troops=[[1, 25, 15, 15, 101]])

    def test_plans_observation_losses_rebuild_and_order_identity(self):
        match = dict(tick=400, scores=[dict(seat=1, name='Copper')], events=[],
                     frames=[self.frame(tick) for tick in (100, 200, 300, 400)],
                     constructionChanges=[[50, 1, 'plan', 77, 20, 20, 20, 20],
                                          [150, 1, 'built', 77, 20, 20, 20, 20],
                                          [250, 1, 'lost', 77, 20, 20, 20, 20],
                                          [350, 1, 'built', 77, 20, 20, 20, 20],
                                          [360, 1, 'cancel', 77, 20, 20, 20, 20]],
                     productionGoals=[[50, 1, 77, 1], [300, 1, 77, 2]],
                     formationOrders=[dict(tick=180, seat=1, name='Shield wall', x=30, y=30,
                                           units=[[101, 25, 15, 15]])])
        self.run_viewer(match, r'''
const site=sites.values().next().value;
assert.equal(constructionAt(site,100).planned,true);
assert.equal(constructionAt(site,100).built,false);
assert.equal(constructionAt(site,100).history.length,1);
assert.equal(constructionAt(site,200).built,true);
assert.equal(constructionAt(site,300).built,false);
assert.equal(constructionAt(site,400).built,true);
assert.equal(constructionAt(site,400).planned,false);
assert.equal(ordersAt(100).length,0);
go(1);assert.equal(ordersAt(200).length,1);
assert.equal(ordersAt(200)[0].units[0][0],frames[1].troops[0][4]);
selectedSite=site.key;go(0);
assert.equal(document.querySelector('#site-history').children.length,1);
assert.equal(document.querySelector('#goals').children[0].children[2].textContent,1);
go(3);assert.equal(document.querySelector('#site-history').children.length,5);
assert.equal(document.querySelector('#goals').children[0].children[2].textContent,2);
go(0);assert.equal(document.querySelector('#site-history').children.length,1);
ownerFilter.value='8';draw();assert.equal(hitSites.length,0);
''')

    def test_historical_buildings_use_observation_intervals(self):
        match = dict(tick=300, scores=[], events=[], frames=[self.frame(100, [[8, 77, 20, 20]]),
                     self.frame(200), self.frame(300, [[8, 77, 20, 20]])])
        self.run_viewer(match, r'''
assert.equal(hasConstruction,false);
const site=Array.from(sites.values()).find(site=>site.owner===8);
assert.deepEqual(site.changes.map(change=>change.what),['built','lost','built']);
assert(site.changes.every(change=>change.sampled));
assert.equal(constructionAt(site,100).planned,false);
assert.equal(constructionAt(site,200).built,false);
assert(players.some(player=>player.seat===8));
goTick(999);assert.equal(position,2);
assert(document.querySelector('#recording-note').textContent.includes('sampled frames'));
''')

    def test_per_seat_hud_belongs_to_recording_lord(self):
        match = dict(tick=100, recordingSeat=8, scores=[dict(seat=1, name='Human'),
                     dict(seat=8, name='Copper')], events=[], frames=[self.frame(100)],
                     reviews=[dict(tick=100, ironMines=3)])
        self.run_viewer(match, r'''
assert(document.querySelector('#stats').textContent.startsWith('Copper'));
assert(document.querySelector('#stats').textContent.includes('Gold 300'));
assert(document.querySelector('#stats').textContent.includes('Iron mines 3'));
ownerFilter.value='1';ownerFilter.onchange();
assert(!document.querySelector('#stats').textContent.includes('Gold 300'));
assert(!document.querySelector('#stats').textContent.includes('Iron mines 3'));
assert(!document.querySelector('header p').textContent.includes('undefined'));
''')

    def test_recording_without_frames(self):
        self.run_viewer(dict(scores=[], events=[], frames=[]), r'''
assert.equal(play.disabled,true);assert.equal(scrub.disabled,true);
assert(document.querySelector('#clock').textContent.includes('No sampled frames'));
assert.equal(document.querySelector('#site-scrub').disabled,true);
''')

    def test_workplace_workers_verified_activity_and_historical_freshness(self):
        frames = [self.frame(tick, [[1, 34, 20, 20]]) for tick in (100, 200, 300)]
        frames[0]['buildingStates'] = [[1, 34, 20, 20, 17, 9000, 0, 2, 3]]
        frames[0]['workerStates'] = [[1, 15, 21, 20, 501, 17, 32], [1, 15, 19, 20, 502, 17, 17],
                                    [2, 15, 20, 20, 503, 17, 32], [1, 15, 22, 20, 504, 999, 32]]
        frames[1]['buildingStates'] = [[1, 34, 20, 20, 17, 7200, 1, -1, None]]
        frames[1]['workerStates'] = [[1, 15, 20, 21, 501, 17, 0], [1, 15, 20, 20, 502, 17, -1]]
        match = dict(frames=frames, events=[], workerLabels={'32': 'Working', '17': 'Walking', '0': 'Idle'},
                     workerTypes={'15': 'Miller'})
        self.run_viewer(match, r'''
const text=node=>[node.textContent,...(node.children || []).map(text)].join(' ');
const mill=Array.from(sites.values()).find(site=>site.kind===34);selectedSite=mill.key;draw();
assert.equal(document.querySelector('#site-name').textContent,'Mill');
assert.equal(siteSnapshot(mill,frames[0]).workers.length,2);
assert(document.querySelector('#worker-summary').textContent.startsWith('2 linked workers'));
assert(document.querySelector('#worker-activity').textContent.includes('Working: 1'));
assert(document.querySelector('#worker-activity').textContent.includes('Walking: 1'));
assert(text(document.querySelector('#worker-list')).includes('Miller'));
assert(text(document.querySelector('#site-facts')).includes('2 / 3'));
assert(text(document.querySelector('#site-facts')).includes('Industry awake'));
document.querySelector('#site-scrub').oninput({target:{value:'1'}});
assert.equal(position,1);assert.equal(scrub.value,200);assert.equal(selectedSite,mill.key);
assert(text(document.querySelector('#site-facts')).includes('Industry sleeping'));
assert(text(document.querySelector('#site-facts')).includes('Unknown / Unknown'));
assert(document.querySelector('#worker-activity').textContent.includes('Raw state 0 · unverified'));
assert(!document.querySelector('#worker-activity').textContent.includes('Idle'));
assert(document.querySelector('#worker-activity').textContent.includes('State unavailable'));
document.querySelector('#site-next').onclick();
assert.equal(position,2);assert.equal(siteSnapshot(mill,frames[2]).workers,null);
assert(document.querySelector('#site-freshness').textContent.includes('100 ticks old'));
assert(document.querySelector('#site-freshness').textContent.includes('current workplace state unavailable'));
assert(document.querySelector('#worker-summary').textContent.includes('unavailable'));
document.querySelector('#site-previous').onclick();assert.equal(position,1);
go(0);assert(document.querySelector('#worker-activity').textContent.includes('Walking: 1'));
''')

    def test_masonry_delta_subtypes_stair_direction_and_clear(self):
        match = dict(frames=[self.frame(tick) for tick in (100, 200, 300, 400)], events=[],
                     masonryChanges=[[100, 1, -25, 30, 30, 90, -1], [100, 1, -28, 31, 30, 60, -1],
                                     [100, 1, -26, 32, 30, 98, -1], [100, 1, -27, 33, 30, 42, 1],
                                     [200, 1, -26, 30, 30, 98, -1], [200, 1, -27, 33, 30, 58, 3],
                                     [300, 1, 0, 31, 30, 0, -1], [400, 1, -25, 31, 30, 90, -1]])
        self.run_viewer(match, r'''
const text=node=>[node.textContent,...(node.children || []).map(text)].join(' ');
const wall=masonrySites.get(masonryAddress(1,30,30));
assert.equal(siteNameAt(wall,100),'High stone wall');assert.equal(siteNameAt(wall,200),'Crenellated wall');
const stairs=masonrySites.get(masonryAddress(1,33,30));selectedSite=stairs.key;go(0);
assert(text(document.querySelector('#site-facts')).includes('East →'));
assert(text(document.querySelector('#site-facts')).includes('42 native height units'));
go(1);assert(text(document.querySelector('#site-facts')).includes('West ←'));
const low=masonrySites.get(masonryAddress(1,31,30));selectedSite=low.key;go(2);
assert.equal(constructionAt(low,300).built,false);
assert.equal(masonryAt(low,300),null);
assert(document.querySelector('#site-status').textContent.includes('Absent'));
assert(document.querySelector('#site-name').textContent.includes('last observed subtype'));
assert(document.querySelector('#site-freshness').textContent.includes('Tile cleared'));
assert(text(document.querySelector('#site-history')).includes('Tile cleared'));
assert.equal(hitSites.some(hit=>hit.key===low.key),false);
document.querySelector('#show-losses').checked=true;draw();assert(hitSites.some(hit=>hit.key===low.key));
go(0);assert.equal(constructionAt(low,100).built,true);
assert.equal(document.querySelector('#site-name').textContent,'Low stone wall');
assert(!text(document.querySelector('#site-history')).includes('Tile cleared'));
go(3);assert.equal(constructionAt(low,400).built,true);assert.equal(masonryAt(low,400).kind,-25);
assert.equal(document.querySelector('#site-name').textContent,'High stone wall');
assert(text(document.querySelector('#site-facts')).includes('90 native height units'));
go(2);assert.equal(masonryAt(low,300),null);assert(document.querySelector('#site-name').textContent.includes('Low stone wall'));
go(0);assert.equal(document.querySelector('#site-name').textContent,'Low stone wall');
''')

    def test_legacy_masonry_and_unsupported_workplace_data(self):
        frame = self.frame(100, [[8, 34, 20, 20]])
        frame['masonry'] = [[8, -25, 25, 20], [8, -27, 26, 20]]
        self.run_viewer(dict(frames=[frame], events=[]), r'''
const text=node=>[node.textContent,...(node.children || []).map(text)].join(' ');
assert(players.some(player=>player.seat===8));
const wall=masonrySites.get(masonryAddress(8,25,20));selectedSite=wall.key;draw();
assert(document.querySelector('#site-name').textContent.includes('subtype unrecorded'));
assert(text(document.querySelector('#site-facts')).includes('Unavailable · not recorded'));
const stairs=masonrySites.get(masonryAddress(8,26,20));selectedSite=stairs.key;draw();
assert(text(document.querySelector('#site-facts')).includes('Uphill direction Unavailable'));
const mill=Array.from(sites.values()).find(site=>site.kind===34);selectedSite=mill.key;draw();
assert(document.querySelector('#site-freshness').textContent.includes('unavailable'));
assert(document.querySelector('#worker-summary').textContent.includes('unavailable'));
assert(!document.querySelector('#worker-summary').textContent.includes('0 linked'));
''')

    def test_fortification_key_distinct_drawings_safe_art_and_moat(self):
        png = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Zl1sAAAAASUVORK5CYII='
        self.run_viewer(dict(frames=[self.frame(100)], events=[], fortificationArt={'74': png, '75': 'https://example.com/image.png', '-1': png}), r'''
assert.equal(document.querySelector('#fort-grid').children.length,12);
const silhouettes=[];
for(const kind of [74,75,76,77,78]){operations.length=0;drawFortification(context,kind,0,0,100);silhouettes.push(JSON.stringify(operations));}
assert.equal(new Set(silhouettes).size,5);
const tile=document.createElement('div');illustrate(tile,74,'Lookout Tower');
assert.equal(tile.children.length,3);assert.equal(tile.children[1].src,match.fortificationArt['74']);
illustrate(tile,75,'Perimeter Turret');assert.equal(tile.children.length,2);
assert.equal(validPng('data:image/svg+xml;base64,iVBORw0KGgo'),false);
assert.equal(validPng('javascript:alert(1)'),false);
illustrate(tile,-1,'Planned moat',{planned:true});assert.equal(tile.children.length,2);
operations.length=0;drawFortification(context,-1,0,0,100);
assert(operations.some(op=>op[0]==='set' && op[1]==='fillStyle' && op[2]==='#348dbc'));
operations.length=0;drawFortification(context,-1,0,0,100,{planned:true});
assert(!operations.some(op=>op[0]==='fillRect'));
''')

    def test_tower_footprint_click_and_site_picker_preserve_milestones(self):
        match = dict(frames=[self.frame(100, [[1, 78, 20, 20]]), self.frame(200, [[1, 78, 20, 20]])],
                     events=[dict(tick=150, message='Peace ended with defenders in place.')])
        self.run_viewer(match, r'''
const tower=Array.from(sites.values()).find(site=>site.kind===78),hit=hitSites.find(hit=>hit.key===tower.key);
assert(hit.right>hit.left && hit.bottom>hit.top);
canvas.listeners.click({clientX:hit.right-.1,clientY:hit.bottom-.1});
assert.equal(selectedSite,tower.key);assert.equal(document.querySelector('#site-name').textContent,'Round Tower');
document.querySelector('#site-picker').onchange({target:{value:tower.key}});assert.equal(selectedSite,tower.key);
assert(milestones.some(item=>item.message.startsWith('Peace ended')));
jumps.value='150';jumps.onchange();assert.equal(clockTick(),150);assert.equal(position,0);assert.equal(selectedSite,tower.key);
document.querySelector('#zoom-in').onclick();assert.equal(zoom,2);
document.querySelector('#fit-map').onclick();assert.equal(zoom,1);
ownerFilter.value='2';ownerFilter.onchange();assert.equal(selectedSite,null);assert.equal(document.querySelector('#site-inspector').hidden,true);
''')

    def test_health_identity_shortage_carried_amount_and_peasant_browser(self):
        frame = self.frame(100, [[1, 34, 20, 20], [1, 17, 30, 20]])
        frame['buildingStates'] = [[1, 34, 20, 20, 17, 7200, 1, 2, 3, 9000, 345, 1],
                                   [1, 17, 30, 20, 18, 5000, 0, 1, 2, 10000, 346, 0]]
        frame['workerStates'] = [[1, 15, 20, 21, 501, 17, 6, 41, 8], [1, 1, 18, 18, 502, 0, 2, -1, -1],
                                 [1, 3, 19, 18, 503, -1, 0, -1, 0], [1, 16, 30, 20, 504, 18, 3, -1, 0]]
        self.run_viewer(dict(frames=[frame], events=[], workerLabels={'2': 'Waiting at campfire', '3': 'Stationary between observations', '6': 'Returning with timber'}), r'''
const text=node=>[node.textContent,...(node.children || []).map(text)].join(' ');
const mill=Array.from(sites.values()).find(s=>s.kind===34);selectedSite=mill.key;draw();
assert(text(document.querySelector('#site-facts')).includes((7200).toLocaleString()+' / '+(9000).toLocaleString()+' (80%)'));
assert(text(document.querySelector('#site-facts')).includes('Building serial #345'));
assert(text(document.querySelector('#site-facts')).includes('Waiting for resources'));
assert(text(document.querySelector('#worker-list')).includes('carrying 8'));
assert(text(document.querySelector('#worker-list')).includes('action 41 (raw)'));
assert.equal(document.querySelector('#workforce-list').children.length,2);
assert(text(document.querySelector('#workforce-list')).includes('Peasant · Waiting at campfire'));
assert(document.querySelector('#workforce-summary').textContent.includes('do not establish unemployment'));
document.querySelector('#worker-scope').value='all';document.querySelector('#worker-scope').onchange();
assert.equal(document.querySelector('#workforce-list').children.length,4);
assert(text(document.querySelector('#workforce-list')).includes('Stationary between observations'));
assert(!text(document.querySelector('#workforce-list')).includes('Idle'));
document.querySelector('#worker-search').value='Miller';document.querySelector('#worker-search').oninput();
assert.equal(document.querySelector('#workforce-list').children.length,1);
document.querySelector('#worker-search').value='';document.querySelector('#worker-scope').value='selected';document.querySelector('#worker-scope').onchange();
assert.equal(document.querySelector('#workforce-list').children.length,1);
const bakery=Array.from(sites.values()).find(s=>s.kind===17);selectedSite=bakery.key;draw();
assert(!text(document.querySelector('#site-facts')).includes('Waiting for resources'));
assert(!text(document.querySelector('#site-facts')).includes('producing'));
''')

    def test_guard_muster_tracks_the_same_people_at_later_frames(self):
        first=self.frame(100)
        last=self.frame(900)
        last['troops']=[[1,23,14,10,101],[1,23,80,80,102],[2,23,10,10,103],[1,23,10,10,999]]
        muster=dict(tick=150,seat=1,x=10,y=10,units=[[101,23,10,10],[102,23,11,10],[103,23,11,11]])
        self.run_viewer(dict(frames=[first,last],events=[],guardMusters=[muster]), r'''
position=0;draw();assert(document.querySelector('#guard-note').textContent.includes('No recorded siege muster'));
position=1;draw();const text=document.querySelector('#guard-note').textContent;
assert(text.includes('reserved 3'));assert(text.includes('1 within 30 tiles'));assert(text.includes('1 farther away'));assert(text.includes('1 no longer observed'));
''')

    def test_zero_or_unknown_workplace_ids_never_join_workers(self):
        frame = self.frame(100, [[1, 34, 20, 20], [1, 17, 30, 20]])
        frame['buildingStates'] = [[1, 34, 20, 20, 0, -1, -1, -1, -1], [1, 17, 30, 20, 18, 5000, 0, 0, 2]]
        frame['workerStates'] = [[1, 15, 20, 20, 501, 0, 0], [1, 16, 30, 20, 502, -1, 0], [2, 16, 30, 20, 503, 18, 0]]
        self.run_viewer(dict(frames=[frame], events=[]), r'''
const mill=Array.from(sites.values()).find(s=>s.kind===34),bakery=Array.from(sites.values()).find(s=>s.kind===17);
assert.equal(siteSnapshot(mill,frames[0]).workers,null);
assert.equal(siteSnapshot(bakery,frames[0]).workers.length,0);
selectedSite=mill.key;draw();assert(document.querySelector('#worker-summary').textContent.includes('unavailable'));
document.querySelector('#worker-scope').value='selected';document.querySelector('#worker-scope').onchange();
assert(document.querySelector('#workforce-summary').textContent.includes('unavailable'));
selectedSite=bakery.key;draw();assert(document.querySelector('#worker-summary').textContent.startsWith('0 linked workers'));
''')

    @staticmethod
    def modern_seat(seat, end=301):
        return dict(schemaVersion=3, matchId='demo', map='Example', nativeTick=end,
                    recordingSeat=seat, battlefieldSeat=1, clockMap=[[1, 101], [150, 251]],
                    scores=[dict(seat=1, name='Copper'), dict(seat=2, name='Orchard')],
                    frames=[dict(tick=1, troops=[], buildings=[])] if seat == 1 else [],
                    mapInfo=dict(width=800, height=800, loadedSize=8,
                                 playableRows=[[y, 396, 404] for y in range(396, 404)]))

    def test_group_native_clock_decisions_public_counters_and_partial_coverage(self):
        a, b = self.modern_seat(1), self.modern_seat(2, 160)
        a['events'] = [dict(tick=150, message='Peace ended.')]
        a['economy'] = dict(publicSamples=[dict(tick=t, seat=2, year=3, month=5,
                            counters=dict(foodProduced=t)) for t in [101, 301]])
        b['economy'] = dict(samples=[dict(tick=t, seat=2, gold=g, upcomingPopularity=-2)
                                    for t, g in [(101, 90), (160, 100)]])
        self.run_viewer(dict(schemaVersion=3, recordings=[a, b]), r'''
assert.equal(match.events[0].tick,251);assert.equal(model.privateRanges.get(2)[1],160);
assert.equal(points(2,'gold').at(-1).tick,160);
assert.equal(currentPoint(points(2,'gold'),201),null);assert.equal(points(2,'foodProduced').at(-1).v,301);
goTick(251);assert.equal(clockTick(),251);assert.equal(displayedFrame().sampledTick,101);
assert.throws(()=>prepareReplay([model.records[0],{...model.records[1],matchId:'wrong'}]),/match IDs/);
assert.throws(()=>prepareReplay([model.records[0],model.records[0]]),/per seat/);
const encoded='<scr'+'ipt>alert(1)</scr'+'ipt><scr'+'ipt type="application/json" id="data">{"frames":[]}</scr'+'ipt>';
assert.deepEqual(readPayload(encoded).frames,[]);assert.throws(()=>readPayload('<html>empty</html>'));
''')

    def test_exact_footprints_unknown_tile_tactical_rewind_and_gap(self):
        a = self.modern_seat(1)
        a['frames'][0].update(buildings=[[1,34,397,398],[1,17,400,398]],
                             buildingStates=[[1,34,397,398,3,120,0,1,2,150,12],
                                             [1,17,400,398,4,180,0,1,3,200,15]])
        a['terrain'] = dict(legend={'2':'Oasis'},runs=[[101,398,396,400,2,9,3],
                            [101,398,400,402,2,9,4],[101,398,402,403,0,9,0],
                            [201,398,402,403,-1,-1,-1]], coverage=[[101,398,396,403]])
        a['tactical'] = dict(chunks=[dict(tick=101,units=[[1,22,397,398,81,100,100,0]],
                              samples=[dict(tick=121,upsert=[[1,22,398,398,81,60,100,1]],removed=[]),
                                       dict(tick=141,upsert=[],removed=[81])])],
                             gaps=[dict(start=200,end=230,reason='budget')])
        self.run_viewer(a, r'''
assert.equal(footprintAt(399,398,101).site.kind,34);assert.equal(footprintAt(401,398,101).site.kind,17);
tile={x:399,y:398};draw();assert($('tile-state').textContent.includes('building footprint'));
assert(entityChoices[0].text.includes('structure #3'));assert(entityChoices[0].text.includes('identity verified'));
tile={x:402,y:398};draw();assert($('tile-state').textContent.includes('wall-free'));
goTick(201);assert($('tile-state').textContent.includes('could not read'));assert($('cursor-meta').textContent.includes('budget'));
tile={x:403,y:398};draw();assert($('tile-state').textContent.includes('unknown'));
goTick(121);assert.equal(displayedFrame().troops[0][5],60);goTick(141);assert.equal(displayedFrame().troops.length,0);
goTick(110);assert.equal(displayedFrame().troops[0][2],397);
''')

    def test_secondary_only_recording_and_castle_layer_service_history(self):
        r = self.modern_seat(2)
        r['economy'] = dict(samples=[dict(tick=101,seat=2,gold=80),dict(tick=301,seat=2,gold=100)])
        r['castleLayerChanges'] = [dict(tick=5,seat=2,tier=2,purpose='Manufacturing',planned=4,standing=3,gap=True,reason='Unfinished')]
        r['castleServiceChanges'] = [dict(tick=6,seat=2,name='Road',state='waiting',reason='Construction')]
        self.run_viewer(r, r'''
goTick(150);assert.equal(model.hasWorld,false);
assert($('map-coverage').textContent.includes('battlefield recording unavailable'));
assert($('cursor-meta').textContent.includes('no world sample'));assert(!$('stats').textContent.includes('Sampled units'));
assert($('castle-layer-note').textContent.includes('3/4'));assert($('castle-service-note').textContent.includes('Road'));
assert.equal(currentPoint(points(2,'gold'),150).v,80);
''')

    def test_calendar_month_stock_and_transaction_reconciliation(self):
        a, b=self.modern_seat(1,410),self.modern_seat(2,410)
        def sample(t, month, gold, food, produced):
            return dict(tick=t,seat=1,year=2,month=month,gold=gold,food=food,stocks=[0]*25,
                        observedGoldIn=0,observedGoldOut=100-gold,observedFoodIn=food+2,observedFoodOut=2,
                        counters=dict(foodProduced=produced),upcomingPopularity=-3,taxAmount=70)
        a['economy']=dict(goods={'10':'Bread'},samples=[sample(101,1,100,20,0),sample(130,2,100,20,1),
                          sample(251,3,90,22,9),sample(410,4,90,22,10)],ledger=[
            dict(tick=210,issuedTick=207,seat=1,kind='buy',good=10,quantity=2,goldDelta=-10,status='observed'),
            dict(tick=218,issuedTick=217,seat=1,kind='sell',good=10,quantity=None,requestedQuantity=10,quotedGoldDelta=40,status='requested'),
            dict(tick=230,issuedTick=220,seat=1,otherSeat=2,kind='transfer',good=10,quantity=1,status='dispatched')])
        self.run_viewer(dict(recordings=[a,b]),r'''
const text=node=>[node.textContent,...(node.children || []).map(text)].join(' ');
assert.equal(points(1,'foodProducedMonth')[0].v,8);
goTick(251);assert($('ledger-summary').textContent.includes('8/last complete game month'));
const labels=$('balances').children.map(row=>row.children.map(cell=>cell.textContent));
assert.deepEqual(labels.find(r=>r[0]==='Food stock').slice(1),['20','22','+2','+1 · trade / transfers','+1']);
assert.deepEqual(labels.find(r=>r[0]==='Gold balance').slice(1),['100','90',signed(-10),signed(-10)+' · sales 0, purchases '+signed(-10),'0']);assert(text($('transactions')).includes('requested sell'));
const dispatched=model.ledger[2];assert.equal(netFlow(dispatched,1,10),-1);assert.equal(netFlow(dispatched,2,10),0);
assert.equal(points(1,'foodConsumed').length,0);assert($('ledger-summary').textContent.includes('tax actually received'));
''')

    def test_each_lords_combat_episodes_and_clickable_economic_events(self):
        a,b=self.modern_seat(1,900),self.modern_seat(2,900)
        raid='Raid targeting enemy seat 6 structure 7 with 8 raiders.'
        a['events']=[dict(tick=t,message=m) for t,m in [
            (10,raid),(12,raid),(20,'Raid losses too high; ending raid on seat 6 after 10 ticks.'),
            (23,raid),(25,'Breach infantry reached the inner landing.'),
            (27,'Warden siege detected: 20 approaching.'),(29,'Warden siege detected: 23 approaching.')]]
        b['events']=[dict(tick=t,message=m) for t,m in [(30,raid),(35,'Breach infantry reached the inner landing.'),
                                                        (39,'Warden siege detected: 12 approaching.')]]
        a['frames'][0]['buildingStates']=[[1,34,398,398,4,150,0,2,2,150,94,1]]
        a['frames'].extend([dict(tick=71,buildingStates=[[1,34,398,398,4,150,0,2,2,150,94,-1]]),
                            dict(tick=81,buildingStates=[[1,34,398,398,4,150,0,2,2,150,94,0]])])
        a['castleServiceChanges']=[dict(tick=t,seat=1,name='Mill',state=status,reason=reason) for t,status,reason in [
            (10,'waiting','service resource floors not met'),(20,'waiting','service resource floors not met'),(28,'observed','native building observed')]]
        def account(tick,food,stone):
            stocks=[0]*25;stocks[4]=stone;stocks[6]=2
            return dict(tick=tick,seat=1,food=food,stocks=stocks)
        a['economy']=dict(goods={'4':'Stone','6':'Iron'},samples=[account(101,7,5),account(200,0,0),
            account(220,0,0),account(300,8,8),account(410,18,8)],ledger=[
            dict(tick=t,issuedTick=t-1,seat=1,kind=k,good=g,quantity=q,goldDelta=price,status=status,quotedGoldDelta=999)
            for t,k,g,q,price,status in [(310,'buy',4,1,-10,'observed'),(330,'buy',4,5,-50,'observed'),
            (345,'sell',6,1,20,'observed'),(390,'buy',6,99,None,'requested')]])
        self.run_viewer(dict(recordings=[a,b]),r'''
const raids=decisions.filter(d=>d.label.startsWith('Raid targeting'));
assert.deepEqual(raids.map(d=>[d.seat,d.tick]),[[1,110],[1,123],[2,130]]);assert(raids[0].detail.includes('2 reports'));
for(const prefix of ['Breach infantry','Warden siege detected'])assert.deepEqual(decisions.filter(d=>d.label.startsWith(prefix)).map(d=>d.seat),[1,2]);
const fills=decisions.filter(d=>d.category==='market');assert.deepEqual(fills.map(d=>d.tick),[330,345]);
assert(fills[0].detail.includes('group quantity 6, gold '+signed(-60)));assert(!fills[0].detail.includes('999'));
const stocks=decisions.filter(d=>d.category==='shortage').map(d=>[d.tick,d.label]);
assert(stocks.some(([t,label])=>t===200 && label==='Food stock depleted'));assert(stocks.some(([t,label])=>t===300 && label==='Stone replenished'));
assert(!stocks.some(([t])=>t===220));assert(stocks.some(([t,label])=>t===101 && label.includes('resource shortage')));
assert(stocks.some(([t,label])=>t===181 && label.includes('shortage flag cleared')));assert(!stocks.some(([t])=>t===171));
assert.equal(stocks.filter(([,label])=>label==='Mill awaiting resources').length,1);
graph.listeners.click({clientX:graphLayout.X(330),clientY:15});assert.equal(clockTick(),330);assert($('decision-detail').textContent.includes('Market purchase'));assert($('graph-event-detail').textContent.includes('realized gold'));
graph.listeners.click({clientX:graphLayout.X(200),clientY:23});assert.equal(clockTick(),200);assert($('decision-detail').textContent.includes('depleted'));
$('interval-start').value='300';goTick(410);
const rows=$('balances').children.map(tr=>tr.children.map(td=>td.textContent));
assert.deepEqual(rows.find(r=>r[0]==='Stone'),['Stone','8','8','0','+6 · bought +6',signed(-6)]);
assert.deepEqual(rows.find(r=>r[0]==='Iron'),['Iron','2','2','0',signed(-1)+' · sold '+signed(-1),'+1']);
''')

if __name__ == '__main__':
    unittest.main()
