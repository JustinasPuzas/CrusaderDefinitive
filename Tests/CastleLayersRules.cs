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
 Console.WriteLine("PASS: centered service footprints, reservations, food-chain priority, barracks stone allocation, raised gate floors; capacity/corridors, six lookouts/four large towers, physical closure/access, closed gates, expansion tiers, resource rejection, constrained terrain and serialization.");
 }
}
