using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;
// Deliberately data-only. Native-shaped observations reproduce a roof component
// whose positive path values never connect to the working courtyard.
static class CastleGroundRoutesRules {
    static void Need(bool ok,string reason) {if(!ok)throw new Exception(reason);}
    sealed class Fixture {
        public List<Building> Buildings=new List<Building>();
        public Dictionary<int,E.LogicDebugInfo> Tiles=new Dictionary<int,E.LogicDebugInfo>();
        public Building Home,Enemy;public TeamEnclosure Plan;
        public int Key(int x,int y) {return x*GameWorld.NativeWidth+y;}
        public E.LogicDebugInfo Read(int x,int y) {E.LogicDebugInfo t;return Tiles.TryGetValue(Key(x,y),out t)?t:new E.LogicDebugInfo{path_connection_layer=198,path_linkage_layer=255,height_layer=130,default_height_layer=130};}
        public void Keep(Building keep) {
            Buildings.Add(keep);
            for(int dx=0;dx<=6;dx++)for(int dy=0;dy<=6;dy++) {
                int links=255;if(dx==0)links&=~64;if(dx==6)links&=~4;if(dy==0)links&=~1;if(dy==6)links&=~16;
                Tiles[Key(keep.X+dx,keep.Y+dy)]=new E.LogicDebugInfo{structure_layer=keep.Id,path_connection_layer=185,path_linkage_layer=links,height_layer=220,default_height_layer=130};
            }
            for(int d=0;d<3;d++) {
                var door=new Building{Id=keep.Id+100+d,Owner=keep.Owner,Type=d==0?71:d==1?73:72,X=keep.X+2+d,Y=keep.Y+7};Buildings.Add(door);
                Tiles[Key(door.X,door.Y)]=new E.LogicDebugInfo{structure_layer=door.Id,path_connection_layer=198,path_linkage_layer=255,height_layer=130,default_height_layer=130};
            }
        }
        public Fixture(int x,int y,bool allied=false) {
            Home=new Building{Id=1,Owner=1,Type=41,X=x,Y=y};Enemy=new Building{Id=2,Owner=2,Type=41,X=x+200,Y=y};Keep(Home);Buildings.Add(Enemy);
            var keeps=new List<Building>{Home};
            if(allied) {var ally=new Building{Id=10,Owner=3,Type=41,X=x+20,Y=y};Keep(ally);keeps.Add(ally);}
            Plan=TeamEnclosure.Layered(keeps,Enemy,Buildings,Read,null,1);Need(Plan!=null,"ingress fixture plan absent");
            int id=300;
            foreach(var p in Plan.Sites.Where(p=>p.Mapper==25 && !p.TowerAccess))Tiles[Key(p.X,p.Y)]=new E.LogicDebugInfo{height_layer=220,default_height_layer=130,wall_gfx_layer=1,wall_owner_layer=0,path_connection_layer=198,path_linkage_layer=255};
            foreach(var p in Plan.Sites.Where(p=>p.Mapper==144 || p.Mapper==145)) {
                var gate=new Building{Id=id++,Owner=1,Type=46,X=p.X-2,Y=p.Y-2};Buildings.Add(gate);
                for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++)Tiles[Key(p.X+dx,p.Y+dy)]=new E.LogicDebugInfo{structure_layer=gate.Id,height_layer=220,default_height_layer=130,path_connection_layer=185,path_linkage_layer=255};
            }
        }
    }
    public static void Run(int x,int y) {
        var f=new Fixture(x,y);string reason;
        var survey=f.Plan.SurveyGroundRoutes(f.Buildings,f.Read);
        Need(survey.AllKeepsConnected && survey.Cells.Count>200,"observed KeepDoor failed to seed a working courtyard: "+survey.Reason);
        Need(f.Read(survey.SeedX,survey.SeedY).structure_layer==0 && f.Read(survey.SeedX,survey.SeedY).height_layer==130,"seed was not actual ground");
        Need(!survey.Cells.Contains(f.Key(x+3,y+3)),"isolated elevated keep roof merged into ground routes");
        Need(survey.Seeds.Any(s=>s.ViaType==73 && s.Reached),"central observed KeepDoor ingress was not recorded");
        Need(f.Plan.LayerFunctional(f.Buildings,f.Read,null,out reason),"working ingress and gates rejected: "+reason);
        Need(TeamEnclosure.Layered(new List<Building>{f.Home},f.Enemy,f.Buildings,f.Read,f.Plan,2)!=null,"roof isolation blocked functional manufacturing transition");
        var gates=f.Buildings.Where(b=>TeamEnclosure.Gate(b.Type)).Select(b=>b.Id).ToArray();
        Need(!f.Plan.LayerFunctional(f.Buildings,f.Read,gates,out reason),"ground seed bypassed known closed gates");
        foreach(var d in f.Buildings.Where(b=>b.Type>=71 && b.Type<=73)) {var t=f.Read(d.X,d.Y);t.path_linkage_layer=128;f.Tiles[f.Key(d.X,d.Y)]=t;}
        Need(f.Plan.SurveyGroundRoutes(f.Buildings,f.Read).Cells.Count==0,"unlinked KeepDoor fell back to arbitrary nearby courtyard/outside ground");
        // A real keep also has STRUCT_CAMPGROUND directly in front of its door.
        // Only observed same-owner, ground-height campground floor is walkable;
        // generic buildings and roofs must remain obstacles.
        var camp=new Fixture(x,y);var campground=new Building{Id=500,Owner=1,Type=55,X=x,Y=y+8};camp.Buildings.Add(campground);
        for(int px=x;px<=x+6;px++)for(int py=y+8;py<=y+13;py++)camp.Tiles[camp.Key(px,py)]=new E.LogicDebugInfo{structure_layer=500,path_connection_layer=198,path_linkage_layer=255,height_layer=130,default_height_layer=130};
        foreach(var d in camp.Buildings.Where(b=>b.Type>=71 && b.Type<=73)) {var t=camp.Read(d.X,d.Y);t.path_linkage_layer=d.Type==73?16:128;camp.Tiles[camp.Key(d.X,d.Y)]=t;}
        var campSurvey=camp.Plan.SurveyGroundRoutes(camp.Buildings,camp.Read);Need(campSurvey.AllKeepsConnected && camp.Read(campSurvey.SeedX,campSurvey.SeedY).structure_layer==500,"native campground ground ingress was excluded");
        campground.Owner=2;Need(camp.Plan.GroundRoutes(camp.Buildings,camp.Read).Count==0,"foreign campground seeded own keep ingress");
        campground.Owner=1;campground.Type=19;Need(camp.Plan.GroundRoutes(camp.Buildings,camp.Read).Count==0,"ordinary economic building became a ground shortcut");
        campground.Type=55;foreach(int cell in camp.Tiles.Where(p=>p.Value.structure_layer==500).Select(p=>p.Key).ToArray()) {var t=camp.Tiles[cell];t.height_layer=220;camp.Tiles[cell]=t;}
        Need(camp.Plan.GroundRoutes(camp.Buildings,camp.Read).Count==0,"elevated campground floor became a ground seed");
        var deepDoor=new Fixture(x,y);var center=deepDoor.Buildings.First(b=>b.Type==73);
        foreach(var d in deepDoor.Buildings.Where(b=>b.Type>=71 && b.Type<=73)) {var t=deepDoor.Read(d.X,d.Y);t.path_linkage_layer=128;deepDoor.Tiles[deepDoor.Key(d.X,d.Y)]=t;}
        for(int py=y+7;py<=y+9;py++)deepDoor.Tiles[deepDoor.Key(x+3,py)]=new E.LogicDebugInfo{structure_layer=center.Id,path_connection_layer=198,path_linkage_layer=17,height_layer=130,default_height_layer=130};
        var deepSurvey=deepDoor.Plan.SurveyGroundRoutes(deepDoor.Buildings,deepDoor.Read);Need(deepSurvey.AllKeepsConnected && deepSurvey.Seeds.Any(s=>s.ViaY==y+9 && s.Reached),"multi-tile door endpoint required direct roof adjacency instead of attached component provenance");
        var enemyDoor=new Fixture(x,y);foreach(var d in enemyDoor.Buildings.Where(b=>b.Type>=71 && b.Type<=73))d.Owner=2;
        Need(enemyDoor.Plan.GroundRoutes(enemyDoor.Buildings,enemyDoor.Read).Count==0,"foreign door identity seeded keep service routes");
        var absent=new Fixture(x,y);foreach(int cell in absent.Tiles.Where(p=>p.Value.structure_layer==absent.Home.Id).Select(p=>p.Key).ToArray())absent.Tiles.Remove(cell);
        Need(absent.Plan.GroundRoutes(absent.Buildings,absent.Read).Count==0,"planned keep origin or unattached doors counted as physical ingress");
        var floor=new Fixture(x,y);floor.Buildings.RemoveAll(b=>b.Type>=71 && b.Type<=73);
        foreach(int cell in floor.Tiles.Where(p=>p.Value.structure_layer==floor.Home.Id).Select(p=>p.Key).ToArray()) {var t=floor.Tiles[cell];t.height_layer=t.default_height_layer;t.path_linkage_layer=255;floor.Tiles[cell]=t;}
        Need(floor.Plan.SurveyGroundRoutes(floor.Buildings,floor.Read).AllKeepsConnected,"observed linked ground-level keep floor fallback rejected");
        var shared=new Fixture(x,y,true);var together=shared.Plan.SurveyGroundRoutes(shared.Buildings,shared.Read);
        Need(together.AllKeepsConnected && together.Seeds.Where(s=>s.Reached).Select(s=>s.Owner).Distinct().Count()==2,"allied observed keep ingress rejected");
        Need(shared.Plan.LayerFunctional(shared.Buildings,shared.Read,null,out reason),"shared functional courtyard rejected: "+reason);
        for(int py=y-100;py<=y+100;py++)shared.Tiles[shared.Key(x+12,py)]=new E.LogicDebugInfo{height_layer=220,default_height_layer=130,wall_gfx_layer=1,wall_owner_layer=0,path_connection_layer=198,path_linkage_layer=255};
        Need(!shared.Plan.SurveyGroundRoutes(shared.Buildings,shared.Read).AllKeepsConnected,"disconnected allied courtyards were unioned into false readiness");
        Need(!shared.Plan.LayerFunctional(shared.Buildings,shared.Read,null,out reason),"allied keep disconnection counted as functional");
        var breached=new Fixture(x,y);var gap=breached.Plan.Sites.First(p=>p.Mapper==25 && !p.TowerAccess && breached.Read(p.X,p.Y).structure_layer==0);breached.Tiles.Remove(breached.Key(gap.X,gap.Y));
        Need(!breached.Plan.LayerFunctional(breached.Buildings,breached.Read,null,out reason),"new seed weakened physical seal requirement");
        Console.WriteLine("PASS: observed KeepDoor/ground-floor/campground ingress, isolated roof, missing/foreign/unlinked doors, shared allied component, closed gates, physical breach and manufacturing transition.");
    }
}
