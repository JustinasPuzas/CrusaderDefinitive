using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    // The native player tool lays plans; troops perform every excavation.
    // Installed Help/chimp24_spearman.html explicitly recommends spearmen.
    private const int PlannedMoatFlag=0x4000;
    private static readonly int[][] MoatDirections={new[]{1,0},new[]{-1,0},new[]{0,1},new[]{0,-1}};
    private sealed class MoatCell {public int X,Y,Attempts,MarkAttempts,Next;public bool Completed;}
    private sealed class MoatFrontage
    {
        public int X,Y,AlongX,AlongY,OutX,OutY;
        public bool Wet;
    }
    private readonly List<MoatCell> frontierMoat=new List<MoatCell>();
    private readonly HashSet<uint> frontierDiggers=new HashSet<uint>();
    private readonly Dictionary<int,int> moatRejectedUntil=new Dictionary<int,int>();
    private Func<int,int,E.LogicDebugInfo> moatTerrain=Terrain;
    private MoatCell markingMoat;
    private int moatMarkPhase,nextMoatSurvey,nextMoatOrder,moatCompleted,nextMoatDiagnostic,moatWetTiles;

    private bool FrontierMoatReserved(Soldier unit) {return frontierDiggers.Contains(unit.Serial);}
    private bool FrontierMoatGroundReserved(int x,int y)
    {return frontierMoat.Any(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4 && Math.Max(Math.Abs(p.X-x),Math.Abs(p.Y-y))<=3);}

    private IEnumerable<Site> MoatMasonry()
    {
        return (curtain ?? new List<Site>()).Concat(frontierEarlyPost ?? new List<Site>())
            .Concat(shared==null ? Enumerable.Empty<Site>() : shared.Sites.Select(LocalSite))
            .Concat(reservedOuter==null ? Enumerable.Empty<Site>() : reservedOuter.Sites.Select(LocalSite))
            .Concat(resourceCurtain ?? new List<Site>()).Concat(previousPerimeters.SelectMany(p=>p.Sites).Select(LocalSite));
    }

    // A dry corridor connects every known friendly workplace/keep to home. Gates
    // retain a broad outward lane as well. A separate flood check tests the
    // completed chain, rather than assuming each individually safe pool is safe.
    private bool MoatLane(int x,int y,int ax,int ay,int bx,int by,int width)
    {
        int dx=bx-ax,dy=by-ay,length=Math.Max(Math.Abs(dx),Math.Abs(dy));
        if(length==0)return Math.Max(Math.Abs(x-ax),Math.Abs(y-ay))<=width;
        long projection=(long)(x-ax)*dx+(long)(y-ay)*dy;
        return projection>=-width*length && projection<=(long)dx*dx+(long)dy*dy+width*length &&
            Math.Abs((long)(x-ax)*dy-(long)(y-ay)*dx)<=width*length;
    }

    private static bool InTowerFootprint(int x,int y,int tx,int ty,int mapper)
    {
        int lo=mapper==SquareTowerMapper || mapper==RoundTowerMapper ? -3 : -1;
        int hi=mapper==SquareTowerMapper || mapper==RoundTowerMapper ? 2 : 1;
        return x>=tx+lo && x<=tx+hi && y>=ty+lo && y<=ty+hi;
    }

    private bool SafeMoatCell(int x,int y,List<Building> buildings,List<Site> masonry)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || FrontierResourceReserved(x,y) || SupportDistance(x,y,home.X,home.Y)<12)return false;
        var tile=moatTerrain(x,y);
        // Native Crater Lake plateau height130 refuses the player moat tool;
        // Border Patrol height8 is verified. Lower, unverified ground may try it.
        if(tile.default_height_layer>=130)return false;
        if(tile.structure_layer!=0 || TeamEnclosure.Wall(tile) || (tile.logic_layer&MoatFlag)!=0 ||
            tile.path_connection_layer<=0 || tile.town_oasis>0 || tile.town_iron>0 || tile.town_stone_value>0)return false;
        // Never dig inside the castle interior or over planned single-owner belt masonry (C1-C3/CRENAL=26/Towers),
        // and allow zero-gap flush moats in each ring's exterior flush belt!
        if(InnerLayer!=null && InnerLayer.ContainsInterior(x,y,0))return false;
        if(shared!=null && (shared.IsWallBeltMasonry(x,y) || shared.IsDividerExclusion(x,y) || (shared.Reserved(x,y) && !shared.IsFlushMoatBelt(x,y))))return false;
        if(reservedOuter!=null && reservedOuter.Reserved(x,y))return false;
        if(previousPerimeters!=null && previousPerimeters.Any(p=>p.IsWallBeltMasonry(x,y) || p.IsDividerExclusion(x,y) || (p.Reserved(x,y) && !p.IsFlushMoatBelt(x,y))))return false;
        foreach(var site in masonry) {
            if(CastleTowerMapper(site.Mapper)) {
                // Zero-gap flush moat: only exclude the tower's actual masonry footprint.
                if(InTowerFootprint(x,y,site.X,site.Y,site.Mapper))return false;
                continue;
            }
            if(IsStoneGateMapper(site.Mapper)) {
                int guard=GateFootprintHalf(site.Mapper)+3;
                if(SupportDistance(x,y,site.X,site.Y)<=guard)return false;
                if(site.DividerSite)continue;
                int dx=site.X-home.X,dy=site.Y-home.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
                if(MoatLane(x,y,home.X,home.Y,site.X+dx*28/span,site.Y+dy*28/span,5))return false;
                continue;
            }
            if(site.Mapper==StairMapper) {
                if(MoatLane(x,y,site.X,site.Y,site.EndX,site.EndY,2))return false;
                continue;
            }
            if(site.TowerAccess) {
                if(SupportDistance(x,y,site.X,site.Y)<=1)return false;
                continue;
            }
            // Regular wall tile: allow flush moat directly adjacent (0-tile gap!), excluding only the wall itself.
            if(x==site.X && y==site.Y)return false;
        }
        foreach(var building in buildings.Where(b=>b.Owner==seat || alliedLords.Contains(b.Owner))) {
            if(TeamEnclosure.Tower(building.Type)) {
                int span=building.Type==LookoutTower ? 2 : 5;
                if(x>=building.X && x<=building.X+span && y>=building.Y && y<=building.Y+span)return false;
                continue;
            }
            if(TeamEnclosure.Gate(building.Type)) {
                if(SupportDistance(x,y,building.X+2,building.Y+2)<=6)return false;
                int dx=building.X-home.X,dy=building.Y-home.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
                if(MoatLane(x,y,home.X,home.Y,building.X+dx*28/span,building.Y+dy*28/span,5))return false;
                continue;
            }
            // Do not reject an exterior flush-moat tile solely because a non-gate/non-tower building stands
            // inside the walled enclosure on the opposite side of the curtain (e.g. West/North Ring 1 core pads).
            bool buildingInsideShared=shared!=null && shared.ContainsInterior(building.X,building.Y,0);
            bool buildingInsideInner=InnerLayer!=null && InnerLayer.ContainsInterior(building.X,building.Y,0);
            bool tileOutsideShared=shared!=null && !shared.ContainsInterior(x,y,0) && shared.IsFlushMoatBelt(x,y);
            bool tileOutsideInner=InnerLayer!=null && !InnerLayer.ContainsInterior(x,y,0) && InnerLayer.IsFlushMoatBelt(x,y);
            if((buildingInsideShared && tileOutsideShared) || (buildingInsideInner && tileOutsideInner))continue;
            if(SupportDistance(x,y,building.X,building.Y)<=8)return false;
            if(MoatLane(x,y,home.X+3,home.Y+3,building.X+3,building.Y+3,4))return false;
        }
        // Do not replace a narrow land crossing with a moat.
        for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++) {
            var near=moatTerrain(x+dx,y+dy);
            if(!GameWorld.ContainsCoordinate(x+dx,y+dy) || near.path_connection_layer<=0 &&
                !TeamEnclosure.Wall(near) && !TeamEnclosure.NaturalBarrier(near) && (near.logic_layer&MoatFlag)==0)return false;
        }
        return true;
    }

    // The native zero-size player brush still marks a three-by-three square.
    private bool SafeMoatPatch(int x,int y,List<Building> buildings,List<Site> masonry,bool resuming=false)
    {
        for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
            var tile=moatTerrain(x+dx,y+dy);
            if(!resuming && (tile.logic_layer&(MoatFlag|PlannedMoatFlag))!=0)return false;
            if((tile.logic_layer&MoatFlag)!=0)continue;
            if(!SafeMoatCell(x+dx,y+dy,buildings,masonry))return false;
        }
        return true;
    }

    private int MoatPatchWater(MoatCell patch)
    {
        int wet=0;
        for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
            if((moatTerrain(patch.X+dx,patch.Y+dy).logic_layer&MoatFlag)!=0)wet++;
        return wet;
    }

    private bool MoatStandingWall(int x,int y)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=moatTerrain(x,y);
        return TeamEnclosure.Wall(tile) && (tile.wall_owner_layer+1==seat || alliedLords.Contains(tile.wall_owner_layer+1));
    }

    private MoatFrontage MoatWallFrontage(int x,int y)
    {
        // Zero-gap flush moat (b1cba4cf verified 0-tile adjacency): with LayerMoatDistance == 2,
        // the 3x3 moat brush [x-1..x+1] sits directly flush against the outermost wall face at wx = x - 2*ox.
        foreach(var outward in MoatDirections) {
            int ox=outward[0],oy=outward[1],wx=x-LayerMoatDistance*ox,wy=y-LayerMoatDistance*oy;
            if(ox!=0 && Math.Sign(wx-home.X-3)!=ox || oy!=0 && Math.Sign(wy-home.Y-3)!=oy)continue;
            // Only anchor to the outermost masonry face (never overlap an exterior wall/crenellation course
            // or dig ahead of an unbuilt planned single-owner belt course!).
            if(MoatStandingWall(wx+ox,wy+oy))continue;
            if(shared!=null && shared.HasPlannedWallBelt && shared.IsWallBeltMasonry(wx+ox,wy+oy))continue;
            if(previousPerimeters!=null && previousPerimeters.Any(p=>p.HasPlannedWallBelt && p.IsWallBeltMasonry(wx+ox,wy+oy)))continue;
            bool run=true;
            for(int d=-2;d<=2;d++)if(!MoatStandingWall(wx+d*Math.Abs(oy),wy+d*Math.Abs(ox))) {run=false;break;}
            if(run)return new MoatFrontage{X=x,Y=y,AlongX=Math.Abs(oy),AlongY=Math.Abs(ox),OutX=ox,OutY=oy};
        }
        return null;
    }

    private HashSet<int> MoatDryGround(List<Building> buildings,IEnumerable<MoatFrontage> proposed)
    {
        var blocked=new HashSet<int>();
        foreach(var patch in frontierMoat.Where(p=>!p.Completed).Select(p=>new[]{p.X,p.Y})
            .Concat(proposed.Select(p=>new[]{p.X,p.Y})))
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)blocked.Add((patch[0]+dx)*800+patch[1]+dy);
        var forts=new HashSet<int>(buildings.Where(b=>(b.Owner==seat || alliedLords.Contains(b.Owner)) &&
            (TeamEnclosure.Gate(b.Type) || IsKeep(b.Type))).Select(b=>b.Id));
        int left=Math.Max(1,home.X-112),right=Math.Min(798,home.X+112),top=Math.Max(1,home.Y-112),bottom=Math.Min(798,home.Y+112);
        var checkedGround=new Dictionary<int,bool>();
        Func<int,int,bool> dry=(x,y)=>{
            if(x<left || x>right || y<top || y>bottom || blocked.Contains(x*800+y))return false;
            int key=x*800+y;bool value;
            if(checkedGround.TryGetValue(key,out value))return value;
            var tile=moatTerrain(x,y);
            value=tile.path_connection_layer>0 && !TeamEnclosure.Wall(tile) &&
                (tile.logic_layer&(MoatFlag|PlannedMoatFlag))==0 && (tile.structure_layer==0 || forts.Contains(tile.structure_layer));
            checkedGround[key]=value;return value;
        };
        int start=-1;
        for(int radius=0;radius<=9 && start<0;radius++)for(int dx=-radius;dx<=radius && start<0;dx++)for(int dy=-radius;dy<=radius;dy++)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==radius && dry(home.X+3+dx,home.Y+3+dy)) {start=(home.X+3+dx)*800+home.Y+3+dy;break;}
        var reached=new HashSet<int>();if(start<0)return reached;
        var queue=new Queue<int>();queue.Enqueue(start);reached.Add(start);
        while(queue.Count>0 && reached.Count<=51000) {
            int cell=queue.Dequeue(),x=cell/800,y=cell%800;
            foreach(var step in MoatDirections) {
                int nx=x+step[0],ny=y+step[1],next=nx*800+ny;
                if(!reached.Contains(next) && dry(nx,ny)) {reached.Add(next);queue.Enqueue(next);}
            }
        }
        return reached;
    }

    private static bool MoatReaches(HashSet<int> ground,Building building)
    {
        for(int dx=-4;dx<=10;dx++)for(int dy=-4;dy<=10;dy++)if(ground.Contains((building.X+dx)*800+building.Y+dy))return true;
        return false;
    }

    private bool MoatDryAccess(List<MoatFrontage> chain,List<Building> buildings,HashSet<int> before)
    {
        var after=MoatDryGround(buildings,chain);
        // Flush moat diggers stand immediately outside the 3x3 brush (+2*Out) — zero dry bank between moat and wall.
        if(chain.Any(p=>!after.Contains((p.X+2*p.OutX)*800+p.Y+2*p.OutY)))return false;
        return buildings.Where(b=>(b.Owner==seat || alliedLords.Contains(b.Owner)) && SupportDistance(b.X,b.Y,home.X,home.Y)<=100 &&
            (TeamEnclosure.Gate(b.Type) || new[]{Woodcutter,IronMine,Quarry,WheatFarm,Orchard,Mill}.Contains(b.Type)))
            .All(b=>!MoatReaches(before,b) || MoatReaches(after,b));
    }

    private static bool MoatJoins(MoatCell a,MoatFrontage b)
    {return a.X==b.X && Math.Abs(a.Y-b.Y)==3 || a.Y==b.Y && Math.Abs(a.X-b.X)==3;}

    private static List<MoatCell> MoatComponent(MoatCell start,List<MoatCell> cells)
    {
        var connected=new List<MoatCell>{start};
        for(int i=0;i<connected.Count;i++)foreach(var next in cells)
            if(!connected.Contains(next) && (next.X==connected[i].X && Math.Abs(next.Y-connected[i].Y)==3 ||
                next.Y==connected[i].Y && Math.Abs(next.X-connected[i].X)==3))connected.Add(next);
        return connected;
    }

    private int MoatChainValue(List<MoatFrontage> chain)
    {
        var first=chain[0];var last=chain[chain.Count-1];
        int anchors=0;
        foreach(var end in new[]{new[]{first.X-2*first.AlongX,first.Y-2*first.AlongY},new[]{last.X+2*last.AlongX,last.Y+2*last.AlongY}})
            if(TeamEnclosure.NaturalBarrier(moatTerrain(end[0],end[1])))anchors++;
        return (InnerLayer!=null && InnerLayer.ContainsInterior(first.X-LayerMoatDistance*first.OutX,first.Y-LayerMoatDistance*first.OutY,-1)?1000000:0)+anchors*10000+chain.Count*100-SupportDistance(first.X,first.Y,home.X,home.Y)-
            (enemy==null?0:Math.Min(200,SupportDistance(first.X,first.Y,enemy.X,enemy.Y)));
    }

    private void SurveyFrontierMoat(int tick,List<Building> buildings,bool extend=false)
    {
        if(tick<nextMoatSurvey)return;
        nextMoatSurvey=tick+1500;
        var masonry=MoatMasonry().ToList();
        foreach(var failed in frontierMoat.Where(p=>!p.Completed && (p.Attempts>=4 || p.MarkAttempts>=4 ||
            MoatWallFrontage(p.X,p.Y)==null || !SafeMoatPatch(p.X,p.Y,buildings,masonry,true))).ToArray()) {
            foreach(var cell in MoatComponent(failed,frontierMoat).Where(p=>!p.Completed).ToArray()) {
                for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++)moatRejectedUntil[(cell.X+dx)*800+cell.Y+dy]=tick+24000;
                frontierMoat.Remove(cell);
            }
        }
        int initial=frontierMoat.Count;
        var frontages=new Dictionary<int,MoatFrontage>();
        // Read real walls, including walls from a loaded save whose old controller
        // ledger is absent. A plan's Confirmed flag is not physical evidence.
        for(int wx=Math.Max(3,home.X-95);wx<=Math.Min(796,home.X+95);wx++)
            for(int wy=Math.Max(3,home.Y-95);wy<=Math.Min(796,home.Y+95);wy++) {
                if(!MoatStandingWall(wx,wy))continue;
                foreach(var outward in MoatDirections) {
                    int x=wx+LayerMoatDistance*outward[0],y=wy+LayerMoatDistance*outward[1],key=x*800+y,retry;
                    if(SupportDistance(x,y,home.X,home.Y)>95 || frontages.ContainsKey(key) ||
                        moatRejectedUntil.TryGetValue(key,out retry) && tick<retry)continue;
                    var frontage=MoatWallFrontage(x,y);if(frontage==null)continue;
                    frontage.Wet=MoatPatchWater(new MoatCell{X=x,Y=y})==9;
                    if(!frontage.Wet && !SafeMoatPatch(x,y,buildings,masonry))continue;
                    frontages[key]=frontage;
                }
            }
        // A saved continuous moat can be recognized from real water. An isolated
        // old pool is left alone and never becomes an extension anchor.
        foreach(var first in frontages.Values.Where(p=>p.Wet).OrderBy(p=>p.X).ThenBy(p=>p.Y).ToArray()) {
            var chain=new List<MoatFrontage>();
            for(int i=0;i<4;i++) {
                MoatFrontage next;
                if(!frontages.TryGetValue((first.X+3*i*first.AlongX)*800+first.Y+3*i*first.AlongY,out next) ||
                    !next.Wet || next.OutX!=first.OutX || next.OutY!=first.OutY ||
                    frontierMoat.Any(p=>SupportDistance(p.X,p.Y,next.X,next.Y)<3))break;
                chain.Add(next);
            }
            if(chain.Count==0)continue;
            if(chain.Count<3) {
                var known=frontierMoat.Where(p=>p.Completed && MoatWallFrontage(p.X,p.Y)!=null).ToList();
                if(!known.Any(p=>MoatJoins(p,chain[0]) && MoatComponent(p,known).Count>=3))continue;
            }
            foreach(var cell in chain) {frontierMoat.Add(new MoatCell{X=cell.X,Y=cell.Y,Completed=true});moatCompleted++;}
        }
        int pending=frontierMoat.Count(p=>!p.Completed);
        var usable=frontages.Values.Where(p=>!p.Wet && !frontierMoat.Any(m=>SupportDistance(m.X,m.Y,p.X,p.Y)<3)).ToList();
        List<MoatFrontage> selected=null;
        HashSet<int> dry=null;
        if(pending<2 && extend) {
            var supported=frontierMoat.Where(p=>MoatWallFrontage(p.X,p.Y)!=null).ToList();
            var connected=supported.Where(p=>MoatComponent(p,supported).Count>=3).ToList();
            foreach(var candidate in usable.Where(p=>connected.Any(m=>MoatJoins(m,p)))
                .OrderByDescending(p=>connected.Count(m=>m.Completed && MoatJoins(m,p))).ThenBy(p=>SupportDistance(p.X,p.Y,enemy.X,enemy.Y)).ThenBy(p=>p.X).ThenBy(p=>p.Y)) {
                var chain=new List<MoatFrontage>{candidate};
                if(dry==null)dry=MoatDryGround(buildings,Enumerable.Empty<MoatFrontage>());
                if(MoatDryAccess(chain,buildings,dry)) {selected=chain;break;}
            }
        }
        if(selected==null && pending==0 && (extend || !frontierMoat.Any(p=>MoatComponent(p,frontierMoat).Count>=3))) {
            var chains=new List<List<MoatFrontage>>();
            foreach(var first in usable) {
                var chain=new List<MoatFrontage>();
                for(int i=0;i<4;i++) {
                    MoatFrontage next;
                    if(!frontages.TryGetValue((first.X+3*i*first.AlongX)*800+first.Y+3*i*first.AlongY,out next) || next.Wet ||
                        next.OutX!=first.OutX || next.OutY!=first.OutY || frontierMoat.Any(p=>SupportDistance(p.X,p.Y,next.X,next.Y)<3))break;
                    chain.Add(next);
                }
                if(chain.Count>=3)chains.Add(chain);
            }
            foreach(var chain in chains.OrderByDescending(MoatChainValue).ThenBy(c=>c[0].X).ThenBy(c=>c[0].Y)) {
                if(dry==null)dry=MoatDryGround(buildings,Enumerable.Empty<MoatFrontage>());
                if(MoatDryAccess(chain,buildings,dry)) {selected=chain;break;}
            }
        }
        if(selected!=null)foreach(var cell in selected)frontierMoat.Add(new MoatCell{X=cell.X,Y=cell.Y});
        if(frontierMoat.Count>initial)Log(tick,"Defensive moat frontage: "+(frontierMoat.Count-initial)+" connected patches beside standing walls, retaining dry banks, gates and work routes.");
        else if(frontierMoat.Count==0 && tick>=nextMoatDiagnostic) {
            nextMoatDiagnostic=tick+12000;
            Log(tick,"Moat survey: no useful continuous frontage with standing walls and dry access; preserving roads, fertile land and masonry.");
        }
    }

    // Call before other per-tick map gestures. Return true while owning input.
    private bool AdvanceFrontierMoat(int tick)
    {
        if(markingMoat==null || OnlineBuildUp)return false;
        MouseX=markingMoat.X;MouseY=markingMoat.Y;
        playerOrders.StepMapTool(Enums.eMappers.MAPPER_MOAT,MouseX,MouseY,moatMarkPhase);
        if(++moatMarkPhase==4) {
            markingMoat=null;moatMarkPhase=0;MouseX=MouseY=-1;
        }
        return true;
    }

    // Call after surveying the home guard, before discretionary recruitment.
    private bool RecruitFrontierMoat(int tick,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || peaceActive || tick%100!=0 || frontierThreat>0 ||
            !frontierMoat.Any(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4) ||
            frontierHomeGuard.Count<12 ||
            hud->peasants_available_for_troops<3 || hud->total_food<40 || hud->gold<350)return false;
        int engineers=Count(frontierRoster,Engineer),crewReserve=(Count(frontierRoster,MountedBallista)+Count(frontierRoster,Mangonel))*2;
        if(Count(frontierRoster,Spearman)+Math.Max(0,engineers-crewReserve)>=3)return false;
        // Engineers also dig in the supported native build. Keep two engineers
        // for each mounted ballista; those crews never join the excavation party.
        if(Count(counts,EngineersGuild)>0 && engineers<crewReserve+3) {
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ENGINEER);
        }
        if(Count(counts,StoneBarracks)==0 || Count(counts,Armoury)==0)return false;
        if(hud->resources[GoodSpears]==0) {
            if(Count(counts,Market)==0)return false;
            return TryBuyFrontierGoods(hud,Enums.Goods.STORED_SPEARS);
        }
        return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_SPEARMAN);
    }

    // Call before ordinary tactics, even during a truce: existing troops may dig,
    // while recruitment remains forbidden until the native peace timer expires.
    private bool RunFrontierMoat(int tick,E.PlayStateReturnData* hud,List<Soldier> troops,List<Building> buildings)
    {
        if(frontierName==null || home==null || tick<500 || OnlineBuildUp || IsPeaceEcoBoom(hud))return false;
        int wet=frontierMoat.Sum(p=>MoatPatchWater(p));
        if(wet>moatWetTiles) {moatWetTiles=wet;Log(tick,"Moat excavation confirmed: "+wet+" water tiles across "+frontierMoat.Count+" planned patches.");}
        foreach(var cell in frontierMoat.Where(p=>!p.Completed))if(MoatPatchWater(cell)==9) {
            cell.Completed=true;moatCompleted++;
            Log(tick,"Moat patch completed at "+cell.X+","+cell.Y+" ("+moatCompleted+" patches excavated).");
        }
        bool danger=troops.Any(u=>Opposes(u.Owner) && (FieldSoldier(u)||Siege(u.Type)) && u.Distance(home.X,home.Y)<65);
        bool stable=!danger && hud->gold>=350 && hud->total_food>=40 && (peaceActive || frontierHomeGuard.Count>=12);
        SurveyFrontierMoat(tick,buildings,stable);
        var ours=troops.Where(u=>u.Owner==seat).ToList();
        frontierDiggers.IntersectWith(ours.Select(u=>u.Serial));
        if(danger) {
            var recall=ours.Where(FrontierMoatReserved).ToList();frontierDiggers.Clear();
            if(recall.Count>0 && activeOrder==null && drawing==null) {
                Order(tick,"Recall moat diggers",recall,home.X+3,home.Y+3,new int[0]);return true;
            }
            return false;
        }
        if(!frontierMoat.Any(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4)) {frontierDiggers.Clear();return false;}
        if(tick<nextMoatOrder || activeOrder!=null || drawing!=null || closeKeep>0 || markingMoat!=null || placementTick>0 || workshopOpened>0)return false;
        var masonry=MoatMasonry().ToList();
        var target=frontierMoat.FirstOrDefault(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4 && tick>=p.Next &&
            SafeMoatPatch(p.X,p.Y,buildings,masonry,true) &&
            !IsMoatSiteContestedByClearance(tick,p.X,p.Y,troops) &&
            !troops.Any(u=>u.Owner!=seat && !Opposes(u.Owner) && u.Distance(p.X,p.Y)<=8));
        if(target==null){frontierDiggers.Clear();return false;}
        var engineerReserve=new HashSet<uint>();
        foreach(var gun in ours.Where(u=>IsDefensiveTowerMount(u.Type)))
            engineerReserve.UnionWith(ours.Where(u=>u.Type==Engineer && !engineerReserve.Contains(u.Serial))
                .OrderBy(u=>u.Distance(gun.X,gun.Y)).ThenBy(u=>u.Serial).Take(2).Select(u=>u.Serial));
        var diggers=ours.Where(u=>(u.Type==Spearman || u.Type==Engineer && !engineerReserve.Contains(u.Serial) && !assignedTowerCrew.ContainsKey(u.Serial) && EngineerAvailable(u,tick)) && u.Distance(home.X,home.Y)<100 && !frontierHomeGuard.Contains(u.Serial) &&
            !frontierColumn.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !FrontierSupportReserved(u) && !castleFlank.Contains(u.Serial) && !ClearancePartyReserved(u))
            .OrderBy(u=>u.Type==Spearman?0:1).ThenBy(u=>u.Distance(target.X,target.Y)).ThenBy(u=>u.Serial).Take(4).ToList();
        if(diggers.Count==0)return false;
        frontierDiggers.Clear();frontierDiggers.UnionWith(diggers.Select(u=>u.Serial));
        int digX=target.X,digY=target.Y;
        var targetGround=moatTerrain(digX,digY);
        if((targetGround.logic_layer&PlannedMoatFlag)==0) {
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
                var remainder=moatTerrain(target.X+dx,target.Y+dy);
                if((remainder.logic_layer&PlannedMoatFlag)==0)continue;
                digX=target.X+dx;digY=target.Y+dy;targetGround=remainder;
            }
        }
        if((targetGround.logic_layer&PlannedMoatFlag)==0) {
            if(target.MarkAttempts>0 && MoatPatchWater(target)==0) {
                moatRejectedUntil[target.X*800+target.Y]=tick+24000;
                target.MarkAttempts=4;
                Log(tick,"Native moat plan refused at "+target.X+","+target.Y+"; height "+targetGround.height_layer+
                    ", ground height "+targetGround.default_height_layer+", logic "+targetGround.logic_layer+". Cooling down this tile.");
                return false;
            }
            target.MarkAttempts++;target.Next=tick+100;
            LogEstateOrder(tick,hud,"moat",(int)Enums.eMappers.MAPPER_MOAT,target.X,target.Y,"approved defensive frontage");
            playerOrders.BeginMapTool(Enums.eMappers.MAPPER_MOAT);
            markingMoat=target;moatMarkPhase=0;MouseX=target.X;MouseY=target.Y;return true;
        }
        target.Attempts++;target.Next=tick+1800;nextMoatOrder=tick+1800;
        Order(tick,"Dig defensive moat",diggers,digX,digY,new int[0]);
        return true;
    }
}
