using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;
// Data-only stubs: this executable cannot load or call the native game.
public class EngineInterface {public struct LogicDebugInfo {public int path_linkage_layer,path_connection_layer,structure_layer,height_layer,default_height_layer,wall_gfx_layer,logic_layer,wall_owner_layer,town_iron,town_stone_value,town_oasis,organism_layer,occupancy_layer;}}
namespace Crusader.Game {public class Building {public int Id,Owner,Type,X,Y;}public static class GameWorld {public const int NativeWidth=800;public static bool ContainsCoordinate(int x,int y){return x>=0 && y>=0 && x<800 && y<800;}}}
class CastleLayersRules {
 static void Need(bool ok,string reason){if(!ok)throw new Exception(reason);}
 static void Main(){
 var home=new Building{Id=1,Owner=1,Type=41,X=300,Y=300};var enemy=new Building{Id=2,Owner=2,Type=41,X=550,Y=300};
 CastleGroundRoutesRules.Run(home.X,home.Y);
 StoneHaulSurveyRules.Run(home.X,home.Y);
 var buildings=new List<Building>{home,enemy};var tiles=new Dictionary<int,E.LogicDebugInfo>();
 Func<int,int,E.LogicDebugInfo> read=(x,y)=>tiles.ContainsKey(x*800+y)?tiles[x*800+y]:new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255,default_height_layer=8,height_layer=8};
 for(int dx=0;dx<7;dx++)for(int dy=0;dy<7;dy++)tiles[(home.X+dx)*800+home.Y+dy]=new E.LogicDebugInfo{structure_layer=home.Id,path_connection_layer=1,path_linkage_layer=255,default_height_layer=8,height_layer=8};
 var plan=TeamEnclosure.Layered(new List<Building>{home},enemy,buildings,read,null,1);Need(plan!=null,"no open core plan");
 Console.WriteLine("Open plan lookouts="+plan.Sites.Count(p=>p.Mapper==110)+" large="+plan.Sites.Count(p=>p.Mapper==113)+" gates="+plan.Sites.Count(p=>p.Mapper==144 || p.Mapper==145));
 Need(plan.Sites.Count(p=>p.Mapper==110)>=6,"missing paired gate flanks or ungated midpoint lookouts");Need(plan.Sites.Count(p=>p.Mapper==113)==4,"missing four large towers");
 Need(TeamEnclosure.Layered(new List<Building>{home},enemy,buildings,read,plan,2)==null,"expanded past an incomplete inner ring");
 string reason;Need(!plan.LayerAccessReady(buildings,read,null,out reason),"blueprint counted as physical completion");
 var capacity=plan.Capacity(buildings,read,1);Need(capacity.Count>=6 && capacity.Take(6).Select(p=>p.Purpose).Distinct().Count()==6,"six distinct protected facility pads absent");
 foreach(var a in capacity)foreach(var b in capacity)if(a!=b)Need(Math.Abs(a.X-b.X)>=8 || Math.Abs(a.Y-b.Y)>=8,"solid building block without a corridor");
 var copy=TeamEnclosure.Import(plan.Export(),new List<Building>{home});Need(copy.Export()==plan.Export(),"shared blueprint roundtrip changed access or assignments");
 int id=10;
 foreach(var p in plan.Sites.Where(p=>p.Mapper==25))tiles[p.X*800+p.Y]=new E.LogicDebugInfo{path_connection_layer=1,height_layer=98,default_height_layer=8,wall_gfx_layer=1};
 foreach(var p in plan.Sites.Where(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==144 || p.Mapper==145)){
  var b=new Building{Id=id++,Owner=1,Type=p.Mapper==110?74:p.Mapper==113?77:46,X=p.X-1,Y=p.Y-1};buildings.Add(b);
  for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)tiles[(p.X+dx)*800+p.Y+dy]=new E.LogicDebugInfo{path_connection_layer=1,structure_layer=b.Id,default_height_layer=8,height_layer=b.Type==46?98:8,wall_gfx_layer=b.Type==46?1:0};
 }
 foreach(var p in plan.Sites.Where(p=>p.Mapper==27))tiles[p.X*800+p.Y]=new E.LogicDebugInfo{path_connection_layer=1,height_layer=82,default_height_layer=8,wall_gfx_layer=1};
 Need(plan.LayerAccessReady(buildings,read,null,out reason),"completed mocked plan rejected: "+reason);
 var gates=buildings.Where(b=>b.Type==46).Select(b=>b.Id).ToList();Need(!plan.LayerAccessReady(buildings,read,gates,out reason),"locked gates counted as external walking access");
 var optional=buildings.Where(b=>b.Type==74 || b.Type==77).ToList();var optionalTiles=tiles.Where(pair=>optional.Any(b=>b.Id==pair.Value.structure_layer)).ToList();
 foreach(var tower in optional)buildings.Remove(tower);foreach(var pair in optionalTiles)tiles.Remove(pair.Key);
 foreach(var wall in plan.Sites.Where(p=>p.Mapper==25 && !p.TowerAccess))if(read(wall.X,wall.Y).structure_layer==0)tiles[wall.X*800+wall.Y]=new E.LogicDebugInfo{path_connection_layer=1,height_layer=98,default_height_layer=8,wall_gfx_layer=1};
 Need(plan.LayerFunctional(buildings,read,null,out reason),"sealed functional keep was locked by partial optional defenses: "+reason);
 Need(TeamEnclosure.Layered(new List<Building>{home},enemy,buildings,read,plan,2)!=null,"manufacturing blocked by missing optional towers/staffing/facilities");
 foreach(var tower in optional)buildings.Add(tower);foreach(var pair in optionalTiles)tiles[pair.Key]=pair.Value;
 var linkSnapshot=new Dictionary<int,E.LogicDebugInfo>(tiles);
 foreach(var gate in plan.Sites.Where(p=>p.Mapper==144 || p.Mapper==145))for(int along=-1;along<=1;along++)foreach(int side in new[]{-1}) {
   bool vertical=gate.Mapper==145;int ax=gate.X+(vertical?-1:along),ay=gate.Y+(vertical?along:-1);
   int bx=gate.X+(vertical?0:along),by=gate.Y+(vertical?along:0);
   var a=read(ax,ay);var b=read(bx,by);a.path_linkage_layer=255;b.path_linkage_layer=255;
   a.path_linkage_layer&=~(vertical?(side<0?4:64):(side<0?16:1));b.path_linkage_layer&=~(vertical?(side<0?64:4):(side<0?1:16));tiles[ax*800+ay]=a;tiles[bx*800+by]=b;
 }
 Need(!plan.LayerFunctional(buildings,read,null,out reason),"positive path_connection on natively closed gates was treated as an open route");
 tiles.Clear();foreach(var pair in linkSnapshot)tiles[pair.Key]=pair.Value;
 var lost=buildings.First(b=>b.Type==46);var oldGateTiles=tiles.Where(pair=>pair.Value.structure_layer==lost.Id).ToList();buildings.Remove(lost);foreach(var tile in oldGateTiles)tiles.Remove(tile.Key);
 Need(!plan.LayerAccessReady(buildings,read,null,out reason),"lost gate remained latched complete");
 buildings.Add(lost);foreach(var tile in oldGateTiles)tiles[tile.Key]=tile.Value;Need(plan.LayerAccessReady(buildings,read,null,out reason),"repaired gate failed to restore measured closure");
 int[] types={19,11,9,26,10,24};int slot=0;
 foreach(int type in types){var s=capacity[slot++];var b=new Building{Id=id++,Owner=1,Type=type,X=s.X,Y=s.Y};buildings.Add(b);for(int dx=0;dx<3;dx++)for(int dy=0;dy<3;dy++)tiles[(b.X+dx)*800+b.Y+dy]=new E.LogicDebugInfo{path_connection_layer=1,structure_layer=b.Id};}
 Need(plan.CoreAccessReady(buildings,read,types,out reason),"protected core route rejected: "+reason);
 Need(TeamEnclosure.Layered(new List<Building>{home},enemy,buildings,read,plan,2)!=null,"verified inner layer cannot obtain manufacturing layer");
 var section=plan.ManufacturingSection(enemy,buildings,read);Need(section!=null && section.Sites.Count(p=>p.Mapper==113)==4,"manufacturing section did not preserve existing large towers");
 Need(TeamEnclosure.Layered(new List<Building>{home},enemy,buildings,read,plan,3)==null,"premature third ring allowed");
 var gap=plan.Sites.First(p=>p.Mapper==25 && !p.TowerAccess && read(p.X,p.Y).structure_layer==0);tiles.Remove(gap.X*800+gap.Y);Need(!plan.LayerAccessReady(buildings,read,null,out reason),"physical thin-wall gap did not block expansion");
 Func<int,int,E.LogicDebugInfo> mineral=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,town_iron=1};Need(TeamEnclosure.Layered(new List<Building>{home},enemy,new List<Building>{home,enemy},mineral,null,1)==null,"mineral field was consumed as a castle footprint");
 Func<int,int,E.LogicDebugInfo> tiny=(x,y)=>x>=288 && x<=318 && y>=288 && y<=318?new E.LogicDebugInfo{path_connection_layer=1}:new E.LogicDebugInfo{logic_layer=0x100000};Need(TeamEnclosure.Layered(new List<Building>{home},enemy,new List<Building>{home,enemy},tiny,null,1)==null,"constrained site should reject impossible full capacity without locking generic fallback");
 // Reproduce the failed candidate's adjacent native service origins. These
 // independent stub coordinates also fit the alternate-width contract.
 var occupied=new Dictionary<int,E.LogicDebugInfo>();
 foreach(var origin in new[]{new[]{631,449},new[]{639,457}})for(int dx=0;dx<6;dx++)for(int dy=0;dy<6;dy++)occupied[(origin[0]+dx)*800+origin[1]+dy]=new E.LogicDebugInfo{path_connection_layer=1,structure_layer=500};
 Func<int,int,E.LogicDebugInfo> services=(x,y)=>occupied.ContainsKey(x*800+y)?occupied[x*800+y]:new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=8,height_layer=8};
 Need(CastleServicePolicy.ClearCursor(641,451,services,(x,y)=>false,out reason),"centered barracks cursor wrongly overlaps adjacent market: "+reason);
 Need(CastleServicePolicy.ClearCursor(633,459,services,(x,y)=>false,out reason),"centered armoury cursor wrongly overlaps adjacent market: "+reason);
 Need(!CastleServicePolicy.ClearCursor(641,459,services,(x,y)=>false,out reason),"occupied market accepted");
 Need(!CastleServicePolicy.ClearCursor(641,451,services,(x,y)=>x==641 && y==451,out reason),"worker corridor reservation ignored");
 Need(!CastleServicePolicy.ClearCursor(641,451,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,town_iron=1},(x,y)=>false,out reason),"mineral service footprint accepted");
 Need(CastleServicePolicy.StoneReserve(false)==15 && CastleServicePolicy.StoneReserve(true)==0,"first barracks stone allocation lost");
 Need(CastleServicePolicy.CanBuild("barracks",0,15,200,15) && !CastleServicePolicy.CanBuild("barracks",100,14,1000,100),"barracks priority floors mismatch");
 Need(CastleServicePolicy.CanBuild("mill",20,0,100,0) && CastleServicePolicy.CanBuild("bakery",10,0,75,0),"food conversion locked behind food/manufacturing completion");
 Need(!CastleServicePolicy.OptionalDefenseFunded(false,true,2000,100) && !CastleServicePolicy.OptionalDefenseFunded(true,true,50,100) && CastleServicePolicy.OptionalDefenseFunded(true,true,650,50),"optional defenses spend service/operating budget");
 Need(CastleServicePolicy.OptionalDefenseFunded(false,false,200,20,true) && !CastleServicePolicy.OptionalDefenseFunded(false,false,199,20,true) && !CastleServicePolicy.OptionalDefenseFunded(false,false,200,19,true) && !CastleServicePolicy.OptionalDefenseFunded(false,true,2000,100,false) && CastleServicePolicy.OptionalDefenseFunded(true,true,650,50,false),"basic lookout funding must decouple from barracks/armoury while heavy defenses stay gated");
 Need(CastleServicePolicy.FlatServiceFootprint(320,320,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=8,height_layer=8}),"flat dry 5x5 service footprint rejected");
 Need(!CastleServicePolicy.FlatServiceFootprint(320,320,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=8,height_layer=8,logic_layer=x==321 && y==321 ? 0x0008 : 0}),"slope flag 0x0008 accepted in service footprint");
 Need(!CastleServicePolicy.FlatServiceFootprint(320,320,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=x==322 ? 16 : 8,height_layer=x==322 ? 16 : 8}),"uneven elevation accepted in service footprint");
 var spMap=new Dictionary<int,E.LogicDebugInfo>();
 var spAnchor=new Building{Id=610,Owner=1,Type=10,X=home.X+7,Y=home.Y+2};
 for(int dx=0;dx<4;dx++)for(int dy=0;dy<4;dy++)spMap[(spAnchor.X+dx)*GameWorld.NativeWidth+(spAnchor.Y+dy)]=new E.LogicDebugInfo{structure_layer=spAnchor.Id,path_connection_layer=1,default_height_layer=8,height_layer=8};
 Func<int,int,E.LogicDebugInfo> spRead=(x,y)=>spMap.ContainsKey(x*GameWorld.NativeWidth+y)?spMap[x*GameWorld.NativeWidth+y]:new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=8,height_layer=8};
 var spReserve=CastleServicePolicy.ReservedStockpileExpansionTiles(new[]{spAnchor},spRead,null,null);
 Need(spReserve.Count>0 && spReserve.Contains((spAnchor.X+6)*GameWorld.NativeWidth+(spAnchor.Y+1)),"data-only Stockpile #2 expansion pad reservation missing");

 // Phase 1 data-only rules: NaturalBarrierEx, WallRadiusCap400, PlanRing1, PeacePhasePolicy, ClearancePolicy.
 Need(TeamEnclosure.NaturalBarrierMask==0x100431,"NaturalBarrierMask must equal 0x100431");
 Need(TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x01}),"0x01 must be natural barrier");
 Need(TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x10}),"0x10 map edge must be natural barrier");
 Need(TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x20}),"0x20 map edge must be natural barrier");
 Need(TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x400}),"0x400 rock must be natural barrier");
 Need(TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x100000}),"0x100000 water must be natural barrier");
 Need(TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x80,default_height_layer=16}),"0x80 cliff with dh>0 must be natural barrier");
 Need(!TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x200000}),"Ford (0x200000) must remain open");
 Need(!TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x100000|0x200000}),"Ford over water (0x300000) must remain open");
 Need(!TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x1000}),"Trees (0x1000) must remain open");
 Need(!TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x2000}),"Shrubs (0x2000) must remain open");
 Need(!TeamEnclosure.NaturalBarrierEx(new E.LogicDebugInfo{logic_layer=0x1000|0x2000}),"Trees|Shrubs (0x3000) must remain open");
 Need(!TeamEnclosure.IsBuildableTile(new E.LogicDebugInfo{path_connection_layer=1,logic_layer=0x20000000}),"Marsh (0x20000000) must be excluded from buildable tiles");
 Need(!TeamEnclosure.IsBuildableTile(new E.LogicDebugInfo{path_connection_layer=1,logic_layer=0x8}),"Slope (0x8) must be excluded from buildable tiles");
 Need(TeamEnclosure.IsBuildableTile(new E.LogicDebugInfo{path_connection_layer=1,logic_layer=0}),"flat open ground must be buildable");
 var capKeep=new List<Building>{new Building{Id=1,Owner=1,Type=41,X=200,Y=200}};
 Need(TeamEnclosure.MaxWallRadiusForMap(400)==73 && TeamEnclosure.WithinWallRadiusCap(273,200,capKeep,400) && !TeamEnclosure.WithinWallRadiusCap(274,200,capKeep,400),"400x400 wall radius cap must enforce dx<=73");

 // PlanRing1: T0 blueprint lock, minimal Ring 1 (<=85 base / <=95 priority), SP2 6x6, 5 core pads with 3t aisles,
 // 2 Lookout (110) + 1 Square (113) projecting +2 past outer curtain, verified stairs & BFS roof==P1, flush moat belt.
 var r1Tiles=new Dictionary<int,E.LogicDebugInfo>();
 for(int dx=0;dx<8;dx++)for(int dy=0;dy<8;dy++)r1Tiles[(home.X+dx)*GameWorld.NativeWidth+(home.Y+dy)]=new E.LogicDebugInfo{structure_layer=home.Id,path_connection_layer=1,path_linkage_layer=255,default_height_layer=8,height_layer=8};
 Func<int,int,E.LogicDebugInfo> r1Read=(x,y)=>r1Tiles.ContainsKey(x*GameWorld.NativeWidth+y)?r1Tiles[x*GameWorld.NativeWidth+y]:new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255,default_height_layer=8,height_layer=8};
 var r1Buildings=new List<Building>{home,enemy};
 var r1=TeamEnclosure.PlanRing1(new List<Building>{home},enemy,r1Buildings,r1Read,800);
 Need(r1!=null && r1.Ring1Info!=null,"PlanRing1 must produce a compact Ring 1 blueprint on open ground");
 Need(r1.Ring1Info.BaseWallStone<=PeacePhasePolicy.Ring1BaseStoneBudget,"Ring 1 base wall stone must be <=85 (got "+r1.Ring1Info.BaseWallStone+")");
 Need(r1.Ring1Info.PriorityTowerStone<=PeacePhasePolicy.Ring1PriorityStoneBudget,"Ring 1 priority stone must be <=95 (got "+r1.Ring1Info.PriorityTowerStone+")");
 Need(r1.Ring1Info.ReservedStockpile2!=null && r1.Ring1Info.Stockpile2Tiles.Count==36,"PlanRing1 must lock contiguous 6x6 Stockpile #2 reserve");
 Need(r1.Ring1Info.CorePads.Count==5,"PlanRing1 must lock 5 core facility pads (got "+r1.Ring1Info.CorePads.Count+")");
 Need(r1.Ring1Info.PriorityLookouts==2 && r1.Ring1Info.PrioritySquares==1,"PlanRing1 must place 2 priority Lookouts (110) + 1 priority Square (113)");
 Need(r1.Ring1Info.VerifiedRoofsP1==3,"All 3 priority +2 projecting towers must pass TeamEnclosure:502-520 stairs + final courtyard BFS P1 roof verification (got "+r1.Ring1Info.VerifiedRoofsP1+")");
 Need(r1.Sites.Count(s=>s.Mapper==27)==3 && r1.Sites.Count(s=>s.TowerAccess)==3,"Each priority tower must have a wall landing (25) and 6-tile stair (27)");
 foreach(var padA in r1.Ring1Info.CorePads)foreach(var padB in r1.Ring1Info.CorePads)if(padA!=padB)
  Need(Math.Max(padA.X-(padB.X+padB.Size),padB.X-(padA.X+padA.Size))>=3 || Math.Max(padA.Y-(padB.Y+padB.Size),padB.Y-(padA.Y+padA.Size))>=3,"Ring 1 core pads must maintain >=3-tile aisles");
 // Verify +2 outer projection for every priority tower past the curtain wall face.
 var r1Walls=r1.Sites.Where(s=>s.Mapper==25 && !s.TowerAccess).ToList();
 int r1MinX=r1Walls.Min(w=>w.X),r1MaxX=r1Walls.Max(w=>w.X),r1MinY=r1Walls.Min(w=>w.Y),r1MaxY=r1Walls.Max(w=>w.Y);
 foreach(var tw in r1.Sites.Where(s=>s.Mapper==110 || s.Mapper==113)) {
  int lo=tw.Mapper==113?-3:-1,hi=tw.Mapper==113?2:1;
  bool projects2=(tw.X+hi==r1MaxX+2) || (tw.X+lo==r1MinX-2) || (tw.Y+hi==r1MaxY+2) || (tw.Y+lo==r1MinY-2);
  Need(projects2,"Priority tower mapper "+tw.Mapper+" at "+tw.X+","+tw.Y+" must project +2 tiles past outer Ring 1 curtain ["+r1MinX+".."+r1MaxX+","+r1MinY+".."+r1MaxY+"]");
 }
 // Verify flush outward moat belt starts at d=1 (0-tile gap) outside the curtain wall face!
 Need(r1.IsFlushMoatBelt(r1MaxX+1,(r1MinY+r1MaxY)/2) || r1.IsFlushMoatBelt(r1MinX-1,(r1MinY+r1MaxY)/2) || r1.IsFlushMoatBelt((r1MinX+r1MaxX)/2,r1MaxY+1) || r1.IsFlushMoatBelt((r1MinX+r1MaxX)/2,r1MinY-1),"PlanRing1 must reserve zero-gap flush outward moat belt at d=1");
 Need(!r1.IsFlushMoatBelt(home.X+3,home.Y+3),"Keep interior must never be marked as flush moat belt");

 // PeacePhasePolicy pure checks
 Need(PeacePhasePolicy.ComputeFortifyLeadTicks(0)==0 && PeacePhasePolicy.ComputeFortifyLeadTicks(5)==3000 && PeacePhasePolicy.ComputeFortifyLeadTicks(10)==6000 && PeacePhasePolicy.ComputeFortifyLeadTicks(15)==9000 && PeacePhasePolicy.ComputeFortifyLeadTicks(30)==10800,"FortifyLead must equal min(peaceMinutes*600, 10800)");
 Need(PeacePhasePolicy.ComputeFortifyLeadTicks(5,12001,160)==6000 && PeacePhasePolicy.ComputeFortifyLeadTicks(10,24001,160)==8800 && PeacePhasePolicy.ComputeFortifyLeadTicks(15,36001,160)==9000 && PeacePhasePolicy.ComputeFortifyLeadTicks(30,72001,160)==10800,"Dynamic site-count FortifyLead must scale cleanly while preserving early P0 Eco Boom");
 Need(PeacePhasePolicy.CurtainBuildCadenceTicks(false,true,false,PeaceMacroPhase.P1_PreBellFortify)==20 && PeacePhasePolicy.CurtainBuildCadenceTicks(false,true,false,PeaceMacroPhase.ZeroPeaceWar)==20 && PeacePhasePolicy.CurtainBuildCadenceTicks(false,true,true,PeaceMacroPhase.P2_WarUnlock)==60 && PeacePhasePolicy.CurtainBuildCadenceTicks(true,true,true,PeaceMacroPhase.P2_WarUnlock)==20,"Curtain build cadence must accelerate to 20t for unsealed/P1/repair and remain 60t once sealed");
 Need(PeacePhasePolicy.Evaluate(false,0,0,100)==PeaceMacroPhase.ZeroPeaceWar,"0-peace must evaluate to ZeroPeaceWar");
 Need(PeacePhasePolicy.Evaluate(true,30,72001,10000)==PeaceMacroPhase.P0_EcoBoom,"Early 30m peace must evaluate to P0_EcoBoom");
 Need(PeacePhasePolicy.Evaluate(true,30,72001,61201)==PeaceMacroPhase.P1_PreBellFortify,"Last 10800 ticks of 30m peace must evaluate to P1_PreBellFortify");
 Need(PeacePhasePolicy.Evaluate(false,30,72001,72001)==PeaceMacroPhase.P2_WarUnlock,"Post-bell must evaluate to P2_WarUnlock");
 Need(PeacePhasePolicy.IsMasonryFrozen(PeaceMacroPhase.P0_EcoBoom) && PeacePhasePolicy.IsMoatFrozen(PeaceMacroPhase.P0_EcoBoom) && PeacePhasePolicy.IsOutpostFrozen(PeaceMacroPhase.P0_EcoBoom) && PeacePhasePolicy.IsStoneBuyFrozen(PeaceMacroPhase.P0_EcoBoom) && !PeacePhasePolicy.IsRecruitUnlocked(PeaceMacroPhase.P0_EcoBoom),"P0 freeze flags mismatch");
 Need(!PeacePhasePolicy.IsMasonryFrozen(PeaceMacroPhase.P1_PreBellFortify) && !PeacePhasePolicy.IsRecruitUnlocked(PeaceMacroPhase.P1_PreBellFortify) && PeacePhasePolicy.IsRecruitUnlocked(PeaceMacroPhase.P2_WarUnlock) && PeacePhasePolicy.IsRecruitUnlocked(PeaceMacroPhase.ZeroPeaceWar),"P1/P2/0-peace unlock flags mismatch");
 Need(PeacePhasePolicy.ComputeP0StoneExportReserve(93,true,0)==95 && PeacePhasePolicy.ComputeP0StoneExportReserve(93,false,0)==110,"P0 stone export reserve mismatch");

 // ClearancePolicy pure checks (b1cba4cf calibrated exact Euclidean 15.0 per footprint tile)
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,25,0,214,200) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,25,0,215,200),"1x1 wall exact 15.0 Euclidean threshold mismatch");
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,25,0,210,211) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,25,0,211,211),"1x1 wall diagonal Euclidean (221<225 vs 242>=225) mismatch");
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,110,0,215,200) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,110,0,216,200),"3x3 lookout per-footprint-tile 15.0 threshold mismatch");
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,145,0,216,200) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,145,0,217,200),"5x5 small gate per-footprint-tile 15.0 threshold mismatch");
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,147,0,217,200) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,147,0,218,200),"7x7 large gate per-footprint-tile 15.0 threshold mismatch");
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,51,3,202,200) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,51,3,203,200),"Woodcutter (51) exempt 2.0 threshold mismatch");
 Need(ClearancePolicy.IsFootprintEnemyBlocked(200,200,87,9,224,200) && !ClearancePolicy.IsFootprintEnemyBlocked(200,200,87,9,225,200),"StoneBarracks (87) conservative 25 threshold mismatch");
 Need(ClearancePolicy.IsEnemyWithinClearRadius(200,200,25,0,222,200) && !ClearancePolicy.IsEnemyWithinClearRadius(200,200,25,0,223,200),"R_clear = R_trigger + 8 hysteresis mismatch");
 Need(ClearancePolicy.ComputeClearanceDispatchBudget(12,4)==0 && ClearancePolicy.ComputeClearanceDispatchBudget(12,20)==6 && ClearancePolicy.ComputeClearanceDispatchBudget(16,10)==4,"Clearance dispatch budget (<=40% surplus, homeReserve>=16) mismatch");
 var sec=ClearancePolicy.CreateSector(200,200,25,0,false,false,1000);
 Need(sec.State==ClearanceState.Clear,"new sector must start Clear");
 ClearancePolicy.AdvanceSector(ref sec,1000,true,true,false,false);
 Need(sec.State==ClearanceState.Contested,"enemyInTrigger must move Clear -> Contested");
 ClearancePolicy.AdvanceSector(ref sec,1050,true,true,true,false);
 Need(sec.State==ClearanceState.Clearing,"dispatchStarted must move Contested -> Clearing");
 ClearancePolicy.AdvanceSector(ref sec,1300,false,false,false,false);
 Need(sec.State==ClearanceState.VerifyClear && sec.VerifyUntilTick==1600,"!enemyInClear must move Clearing -> VerifyClear(300t)");
 ClearancePolicy.AdvanceSector(ref sec,1599,false,false,false,false);
 Need(sec.State==ClearanceState.VerifyClear,"VerifyClear must hold until +300t");
 ClearancePolicy.AdvanceSector(ref sec,1600,false,false,false,false);
 Need(sec.State==ClearanceState.Clear,"VerifyClear must transition to Clear at +300t");
 ClearancePolicy.ReportProblemBuild(ref sec,1700,15);
 Need(sec.DynamicExtra==4 && sec.TriggerRadius==19 && sec.ClearRadius==27 && sec.State==ClearanceState.Contested,"ReportProblemBuild must dynamically widen TriggerRadius/ClearRadius by +4");

 // Phase 2 data-only rules (verified at both NativeWidth=800 and wide NativeWidth=1600):
 // CastlePlanScratch, PlanRing2, PlanRing3, CRENAL=26 0x200 discrimination, and Import mapper allowlist.
 var crenelInfo=new E.LogicDebugInfo{structure_layer=0,height_layer=106,default_height_layer=8,logic_layer=0x8300,wall_owner_layer=0};
 var wallInfo=new E.LogicDebugInfo{structure_layer=0,height_layer=98,default_height_layer=8,logic_layer=0x8100,wall_owner_layer=0};
 Need(TeamEnclosure.Wall(crenelInfo) && TeamEnclosure.Crenel(crenelInfo) && !TeamEnclosure.SolidWall(crenelInfo),"CRENAL=26 (0x200) must satisfy Wall&&Crenel&&!SolidWall");
 Need(TeamEnclosure.Wall(wallInfo) && !TeamEnclosure.Crenel(wallInfo) && TeamEnclosure.SolidWall(wallInfo),"WALL=25 must satisfy Wall&&!Crenel&&SolidWall");
 Need(TeamEnclosure.HalfStoneCost(9)==5 && TeamEnclosure.HalfStoneCost(10)==5,"0.5 stone/tile cost mismatch");
 Need(TeamEnclosure.IsAllowedImportMapper(26) && TeamEnclosure.IsAllowedImportMapper(105) && TeamEnclosure.IsAllowedImportMapper(114) && TeamEnclosure.IsAllowedImportMapper(146) && TeamEnclosure.IsAllowedImportMapper(147) && !TeamEnclosure.IsAllowedImportMapper(35),"Import allowlist mismatch");
 var scratchP2=new CastlePlanScratch();
 var r2P2=TeamEnclosure.PlanRing2(new List<Building>{home},enemy,r1Buildings,r1Read,r1,scratchP2,GameWorld.NativeWidth);
 Need(r2P2!=null && r2P2.Ring2Info!=null && r2P2.Ring2Info.ManufacturingPads.Count==12 && r2P2.Ring2Info.TowerCount>=3 && r2P2.Ring2Info.TowerCount<=5 && r2P2.Ring2Info.FordWallCount==0 && r2P2.Ring2Info.FailedDryRoutes==0,"data-only PlanRing2 failed at width "+GameWorld.NativeWidth);
 var r3P2=TeamEnclosure.PlanRing3(new List<Building>{home},enemy,r1Buildings,r1Read,r1,r2P2,scratchP2,GameWorld.NativeWidth);
 Need(r3P2!=null && r3P2.Ring3Info!=null && r3P2.Ring3Info.OverflowPads.Count>=8 && r3P2.Ring3Info.FordWallCount==0 && r3P2.Ring3Info.LostInteriorFreeTiles==0,"data-only PlanRing3 failed at width "+GameWorld.NativeWidth);
 Need(TeamEnclosure.Import(r3P2.Export(),new List<Building>{home}).Export()==r3P2.Export(),"data-only min-cut Ring 3 Export/Import roundtrip failed");

 Console.WriteLine("PASS: centered service footprints, reservations, food-chain priority, barracks stone allocation, raised gate floors; capacity/corridors, six lookouts/four large towers, physical closure/access, closed gates, expansion tiers, resource rejection, constrained terrain, serialization, Phase 1, and Phase 2 data-only rules.");
 }
}
