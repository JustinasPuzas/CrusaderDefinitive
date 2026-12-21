using System;
using System.Collections.Generic;
using System.Linq;
using E=EngineInterface;
namespace Crusader.Game {
public sealed partial class TeamEnclosure {
    public sealed class CapacitySite { public string Purpose; public int X,Y,Size,TopLeftX,TopLeftY; }
    public sealed class Ring1BlueprintInfo {
        public CapacitySite ReservedStockpile2;
        public readonly List<CapacitySite> CorePads = new List<CapacitySite>();
        public readonly HashSet<int> CorePadTiles = new HashSet<int>();
        public readonly HashSet<int> Stockpile2Tiles = new HashSet<int>();
        public readonly HashSet<int> OutwardBeltReserve = new HashSet<int>();
        public readonly HashSet<int> FlushMoatBelt = new HashSet<int>();
        public readonly HashSet<int> GateApronTiles = new HashSet<int>();
        public readonly HashSet<int> StairAisleTiles = new HashSet<int>();
        public int BaseWallTiles;
        public int BaseWallStone;
        public int PriorityTowerStone;
        public int PriorityLookouts;
        public int PrioritySquares;
        public int VerifiedStairs;
        public int VerifiedRoofsP1;
        public int CourtyardSeedX = -1, CourtyardSeedY = -1;
    }
    public sealed class Ring2BlueprintInfo {
        public readonly List<CapacitySite> ManufacturingPads = new List<CapacitySite>();
        public readonly HashSet<int> ManufacturingPadTiles = new HashSet<int>();
        public readonly HashSet<int> DryCorridorTiles = new HashSet<int>();
        public readonly HashSet<int> GateApronTiles = new HashSet<int>();
        public readonly HashSet<int> StairAisleTiles = new HashSet<int>();
        public int BuiltWallTiles;
        public int NaturalBarrierTiles;
        public int GateCount;
        public int TowerCount;
        public int LookoutCount;
        public int SquareCount;
        public int VerifiedStairs;
        public int FordWallCount;
        public int FailedDryRoutes;
        public double PlanElapsedMs;
    }
    public sealed class Ring3BlueprintInfo {
        public readonly List<CapacitySite> OverflowPads = new List<CapacitySite>();
        public readonly HashSet<int> OverflowPadTiles = new HashSet<int>();
        public readonly List<int[]> RejectedChokes = new List<int[]>();
        public readonly HashSet<int> DryCorridorTiles = new HashSet<int>();
        public readonly HashSet<int> GateApronTiles = new HashSet<int>();
        public readonly HashSet<int> StairAisleTiles = new HashSet<int>();
        public int MaxRadiusUsed;
        public int BuiltWallTiles;
        public int NaturalBarrierTiles;
        public int GateCount;
        public int TowerCount;
        public int LookoutCount;
        public int SquareCount;
        public int VerifiedStairs;
        public int FordWallCount;
        public int FailedDryRoutes;
        public int PinchBfsCalls;
        public int LostInteriorFreeTiles;
        public double PlanElapsedMs;
    }
    public sealed class AlliedUnionInfo {
        public string UnionGroup;
        public string DividerTag;
        public int Stage;
        public int KeepDistance;
        public int TerritoryGap;
        public bool FusedRing2;
        public bool FusedRing3;
        public readonly List<Site> DividerWallSites = new List<Site>();
        public readonly List<Site> DividerGateSites = new List<Site>();
        public readonly HashSet<int> DividerWallTiles = new HashSet<int>();
        public readonly HashSet<int> DividerGateApertureTiles = new HashSet<int>();
        public readonly HashSet<int> DividerExclusionTiles = new HashSet<int>();
        public readonly HashSet<int> InterKeepCorridorTiles = new HashSet<int>();
        public int UnionOuterWallTiles;
        public int DividerWallTilesCount;
        public int DividerGateCount;
        public int SoloWallSumEstimate;
        public int WallTilesSaved;
        public int StoneSaved;
        public double WallSavedPct;
        public bool KeepToKeepDryReachable;
        public int KeepToKeepDrySteps;
        public bool DividerClosedIsolated;
        public int DividerFordWallCount;
    }
    public Ring1BlueprintInfo Ring1Info { get; private set; }
    public Ring2BlueprintInfo Ring2Info { get; private set; }
    public Ring3BlueprintInfo Ring3Info { get; private set; }
    public AlliedUnionInfo UnionInfo { get; private set; }
    public bool ContainsInterior(int x,int y,int margin=1) {
        if(interiorDist!=null) {
            if(margin<=0) {
                int lx=x-interiorX0, ly=y-interiorY0;
                if(lx>=0 && lx<interiorW && ly>=0 && ly<interiorH && interiorDist[ly*interiorW+lx]>0)return true;
                if(margin==0)return false;
                int expand=-margin;
                for(int dx=-expand;dx<=expand;dx++)for(int dy=-expand;dy<=expand;dy++) {
                    int nx=lx+dx, ny=ly+dy;
                    if(nx>=0 && nx<interiorW && ny>=0 && ny<interiorH && interiorDist[ny*interiorW+nx]>0)return true;
                }
                return false;
            }
            int ix=x-interiorX0, iy=y-interiorY0;
            return ix>=0 && ix<interiorW && iy>=0 && iy<interiorH && interiorDist[iy*interiorW+ix]>margin;
        }
        return x>=boundary.L+margin && x<=boundary.R-margin && y>=boundary.T+margin && y<=boundary.B-margin;
    }

    private static bool Ring1PadClear(Survey survey, int ox, int oy, int size, HashSet<int> forbid, List<Building> keeps, int mapSize) {
        for(int dx=0;dx<size;dx++)for(int dy=0;dy<size;dy++) {
            int px=ox+dx,py=oy+dy;
            if(!GameWorld.ContainsCoordinate(px,py) || !WithinWallRadiusCap(px,py,keeps,mapSize))return false;
            int k=Key(px,py);
            if(forbid.Contains(k) || !survey.Open(px,py))return false;
        }
        return true;
    }
    private static void MarkBox(HashSet<int> set, int ox, int oy, int size, int margin) {
        for(int dx=-margin;dx<size+margin;dx++)for(int dy=-margin;dy<size+margin;dy++) {
            int px=ox+dx,py=oy+dy;
            if(GameWorld.ContainsCoordinate(px,py))set.Add(Key(px,py));
        }
    }
    private static bool FindSpiralPad(Survey survey, int cx, int cy, int size, HashSet<int> forbid, int minR, int maxR,
        List<Building> keeps, int mapSize, out int foundX, out int foundY) {
        foundX=foundY=0;
        for(int r=minR;r<=maxR;r++) {
            for(int dx=-r;dx<=r;dx++) {
                int stepY=Math.Abs(dx)<r ? 2*r : 1;
                for(int dy=-r;dy<=r;dy+=stepY) {
                    int px=cx+dx,py=cy+dy;
                    if(Ring1PadClear(survey,px,py,size,forbid,keeps,mapSize)) {foundX=px;foundY=py;return true;}
                    if(stepY==0)break;
                }
            }
        }
        return false;
    }
    private static bool FindContiguousStockpile2(Survey survey, IList<Building> buildings, Building keep,
        int sp1X, int sp1Y, int sp1W, int sp1H, HashSet<int> spForbid, List<Building> keeps, int mapSize,
        out int sp2X, out int sp2Y) {
        sp2X=sp2Y=0;
        var ownPiles=buildings.Where(b=>b.Owner==keep.Owner && b.Type==CastleServicePolicy.StockpileType).ToList();
        if(ownPiles.Count>0) {
            var cands=CastleServicePolicy.StockpileExpansionCandidates(ownPiles,survey.Tile,
                (px,py)=>spForbid.Contains(Key(px,py)),
                (px,py)=>WithinWallRadiusCap(px,py,keeps,mapSize));
            foreach(var c in cands) {
                int ox=c.X-3,oy=c.Y-3;
                if(Ring1PadClear(survey,ox,oy,6,spForbid,keeps,mapSize)) {sp2X=ox;sp2Y=oy;return true;}
            }
        }
        int[] shifts={0,1,-1,2,-2,3,-3};
        var fallbackCands=new List<int[]>();
        for(int face=0;face<4;face++) {
            foreach(int off in shifts) {
                int ox=face==0 ? sp1X+sp1W : face==1 ? sp1X-6 : sp1X+off;
                int oy=face==2 ? sp1Y+sp1H : face==3 ? sp1Y-6 : sp1Y+off;
                if(Ring1PadClear(survey,ox,oy,6,spForbid,keeps,mapSize))
                    fallbackCands.Add(new[]{ox,oy,Distance(ox+3,oy+3,keep.X+4,keep.Y+4)});
            }
        }
        if(fallbackCands.Count>0) {
            fallbackCands.Sort((a,b)=>{
                int cmp=a[2].CompareTo(b[2]);
                if(cmp!=0)return cmp;
                cmp=a[0].CompareTo(b[0]);
                return cmp!=0 ? cmp : a[1].CompareTo(b[1]);
            });
            sp2X=fallbackCands[0][0]; sp2Y=fallbackCands[0][1];
            return true;
        }
        return FindSpiralPad(survey,sp1X,sp1Y,6,spForbid,6,12,keeps,mapSize,out sp2X,out sp2Y);
    }
    private static void ProjectingTowerFootprintBounds(int mapper, out int lo, out int hi) {
        if(mapper==113 || mapper==114) {lo=-3;hi=2;}
        else {lo=-1;hi=1;}
    }
    private static void ComputeProjectingTowerCursor(int wx, int wy, int nx, int ny, int mapper, out int cx, out int cy) {
        if(mapper==110) {
            cx=wx+nx; cy=wy+ny;
        } else {
            cx=wx+(nx<0 ? 1 : 0);
            cy=wy+(ny<0 ? 1 : 0);
        }
    }
    private static bool TryPlaceRing1VerifiedStair(TeamEnclosure plan, Site post, Bounds box, Survey survey,
        int nx, int ny, HashSet<int> forbidden, HashSet<int> ownTowerFootprint, out Site accessWall, out Site stair,
        out int footX, out int footY, out HashSet<int> stairReserve, out HashSet<int> stairMasonry) {
        accessWall=null; stair=null; footX=footY=0;
        stairReserve=null; stairMasonry=null;
        int inDx=-nx,inDy=-ny;
        int edge=post.Mapper==113 ? ((inDx<0 || inDy<0) ? 4 : 3) : 2;
        int wlX=post.X+inDx*edge,wlY=post.Y+inDy*edge;
        if(wlX<=box.L || wlX>=box.R || wlY<=box.T || wlY>=box.B)return false;
        int wlk=Key(wlX,wlY);
        if(forbidden.Contains(wlk) || !survey.Open(wlX,wlY))return false;
        int[][] dirs={ new[]{inDx,inDy}, new[]{-inDy,inDx}, new[]{inDy,-inDx} };
        for(int d=0;d<dirs.Length;d++) {
            int sdx=dirs[d][0],sdy=dirs[d][1];
            var reserve=new HashSet<int>{wlk};
            var masonry=new HashSet<int>{wlk};
            bool ok=true;
            for(int step=1;step<=7 && ok;step++) {
                int sx=wlX+sdx*step,sy=wlY+sdy*step;
                if(sx<=box.L || sx>=box.R || sy<=box.T || sy>=box.B) {ok=false;break;}
                int sk=Key(sx,sy);
                if(forbidden.Contains(sk) || !survey.Open(sx,sy)) {ok=false;break;}
                if(step<=6)masonry.Add(sk);
                // Reserve 3-tile stair aisle around steps 2..7 and clear 3x3 ground landing at step 7.
                for(int rx=-1;rx<=1 && ok;rx++)for(int ry=-1;ry<=1;ry++) {
                    int ax=sx+rx,ay=sy+ry;
                    if(!GameWorld.ContainsCoordinate(ax,ay)) {ok=false;break;}
                    int ak=Key(ax,ay);
                    if(step==7) {
                        if(ax<=box.L || ax>=box.R || ay<=box.T || ay>=box.B || forbidden.Contains(ak)) {ok=false;break;}
                        var at=survey.Tile(ax,ay);
                        if(at.path_connection_layer<=0 || at.structure_layer!=0 || Wall(at) || NaturalBarrier(at) ||
                            (at.logic_layer&(PlannedMoatFlag|WetMoatFlag))!=0) {ok=false;break;}
                    } else if(step>=2 && forbidden.Contains(ak) && (ownTowerFootprint==null || !ownTowerFootprint.Contains(ak))) {
                        ok=false;break;
                    }
                    if(ownTowerFootprint==null || !ownTowerFootprint.Contains(ak))reserve.Add(ak);
                }
            }
            if(!ok)continue;
            accessWall=new Site{X=wlX,Y=wlY,Mapper=25,TowerAccess=true,ForTower=post};
            stair=new Site{X=wlX+sdx,Y=wlY+sdy,EndX=wlX+6*sdx,EndY=wlY+6*sdy,Mapper=27,ForTower=post};
            footX=wlX+7*sdx; footY=wlY+7*sdy;
            stairReserve=reserve; stairMasonry=masonry;
            return true;
        }
        return false;
    }
    private static HashSet<int> ComputeRing1CourtyardComponent(Bounds box, Survey survey, Building keep,
        HashSet<int> solidObstacles, out int seedX, out int seedY) {
        seedX=-1; seedY=-1;
        var seeds=new List<int>();
        for(int dx=-1;dx<=8;dx++)for(int dy=-1;dy<=8;dy++) {
            if(dx>=0 && dx<=7 && dy>=0 && dy<=7)continue;
            if((dx==-1 || dx==8) && (dy==-1 || dy==8))continue;
            int px=keep.X+dx,py=keep.Y+dy;
            if(px<=box.L || px>=box.R || py<=box.T || py>=box.B)continue;
            int k=Key(px,py);
            if(solidObstacles.Contains(k))continue;
            var t=survey.Tile(px,py);
            if(t.path_connection_layer>0 && !Wall(t) && !NaturalBarrier(t) &&
                (t.logic_layer&(PlannedMoatFlag|WetMoatFlag))==0 &&
                (t.structure_layer==0 || t.structure_layer==keep.Id || t.height_layer==t.default_height_layer))
                seeds.Add(k);
        }
        var best=new HashSet<int>();
        var examined=new HashSet<int>();
        foreach(int start in seeds) {
            if(examined.Contains(start))continue;
            var comp=new HashSet<int>{start};
            var q=new Queue<int>(); q.Enqueue(start);
            while(q.Count>0 && comp.Count<25000) {
                int cell=q.Dequeue(),cx=cell/Width,cy=cell%Width;
                var cur=survey.Tile(cx,cy);
                foreach(int step in Neighbours) {
                    int next=cell+step,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-cx)+Math.Abs(ny-cy)!=1 || nx<=box.L || nx>=box.R || ny<=box.T || ny>=box.B)continue;
                    if(comp.Contains(next) || solidObstacles.Contains(next))continue;
                    var to=survey.Tile(nx,ny);
                    if(to.path_connection_layer<=0 || Wall(to) || NaturalBarrier(to) ||
                        (to.logic_layer&(PlannedMoatFlag|WetMoatFlag))!=0)continue;
                    if(to.structure_layer!=0 && to.height_layer!=to.default_height_layer)continue;
                    if(!StepLinked(cx,cy,nx,ny,cur,to))continue;
                    comp.Add(next); q.Enqueue(next);
                }
            }
            examined.UnionWith(comp);
            if(comp.Count>best.Count) {best=comp; seedX=start/Width; seedY=start%Width;}
        }
        return best;
    }
    private static bool VerifyTowerStairReachesCourtyardP1(Site post, Site accessWall, Site stair, HashSet<int> p1Component) {
        if(post==null || accessWall==null || stair==null || p1Component==null || p1Component.Count==0)return false;
        int sdx=Math.Sign(stair.EndX-stair.X),sdy=Math.Sign(stair.EndY-stair.Y);
        int len=Math.Max(Math.Abs(stair.EndX-stair.X),Math.Abs(stair.EndY-stair.Y));
        if(len!=5 || Math.Abs(sdx)+Math.Abs(sdy)!=1)return false;
        // High-wall landing must directly abut the tower footprint and the stair top.
        int lo,hi; ProjectingTowerFootprintBounds(post.Mapper,out lo,out hi);
        bool touchesTower=false;
        foreach(int step in Neighbours) {
            int tx=accessWall.X+(Math.Abs(step)==Width ? Math.Sign(step) : 0);
            int ty=accessWall.Y+(Math.Abs(step)==Width ? 0 : step);
            if(tx>=post.X+lo && tx<=post.X+hi && ty>=post.Y+lo && ty<=post.Y+hi) {touchesTower=true;break;}
        }
        if(!touchesTower)return false;
        if(Math.Abs(stair.X-accessWall.X)+Math.Abs(stair.Y-accessWall.Y)!=1)return false;
        // Ground landing immediately past stair bottom (EndX+sdx, EndY+sdy) must belong to Keep courtyard P1.
        int footX=stair.EndX+sdx,footY=stair.EndY+sdy;
        return GameWorld.ContainsCoordinate(footX,footY) && p1Component.Contains(Key(footX,footY));
    }

    // Preferred roomy ally halo (10) tried first on open maps, relaxing to narrow keep-body + door clearance
    // (Ring1AllyKeepHalo = 4 outside 8x8 keep = 7.5 tiles from ally keep center) on close allied pairs
    // (<= 72 tiles, e.g. MP-Two Falls dist=44.6) so solo Ring 1 never over-trims to null.
    internal const int PreferredRing1AllyKeepHalo = 10;
    internal const int Ring1AllyKeepHalo = 4;

    // Phase 1 Minimal Ring 1 T0 Blueprint:
    //   - Locks Keep (8x8) + SP1 + contiguous Stockpile #2 (6x6) + 5 core pads with 3-tile aisles.
    //   - Minimal tight Ring 1 curtain (<= 85 stone base C1, <= 95 stone priority gates + 2 Lookouts + 1 Square + stairs).
    //   - Priority +2 projecting towers with verified TeamEnclosure:502-520 stairs (25 + 6t 27 + 3x3 landing + 3t aisle)
    //     and final-layout courtyard BFS confirming roof == P1.
    //   - Zero-gap flush outward belt reserve (d = 1..3 immediately outside outer wall/tower face; 0 dry bank).
    public static TeamEnclosure PlanRing1(List<Building> keeps, Building enemy, IList<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read, int mapSize = 800, IList<Building> alliedKeeps = null) {
        if(keeps==null || keeps.Count==0 || enemy==null || buildings==null || read==null)return null;
        var keep=keeps[0];
        var survey=new Survey(read,buildings,keeps);
        var info=new Ring1BlueprintInfo();
        var padForbid=new HashSet<int>();
        // Keep (8x8) with 3-tile perimeter aisle.
        MarkBox(padForbid,keep.X,keep.Y,8,3);
        MarkBox(info.CorePadTiles,keep.X,keep.Y,8,0);

        // Identify nearby allied/neighbor keeps (<= 72 tiles, e.g. MP-Two Falls dist=44.6) so solo Ring 1
        // core pads, SP2, bounding outline, and gates NEVER collide with an allied teammate's keep footprint.
        var nearbyAllies=new List<Building>();
        if(alliedKeeps!=null) {
            foreach(var ak in alliedKeeps)
                if(ak!=null && ak.Owner!=keep.Owner && Distance(keep.X,keep.Y,ak.X,ak.Y)<=AlliedUnionMaxKeepDistance)
                    nearbyAllies.Add(ak);
        } else {
            foreach(var b in buildings)
                if(b!=null && b.Type>=40 && b.Type<=44 && b.Owner!=keep.Owner && b.Owner!=enemy.Owner &&
                    Distance(keep.X,keep.Y,b.X,b.Y)<=AlliedUnionMaxKeepDistance)
                    nearbyAllies.Add(b);
        }
        var allyVoronoiForbid=new HashSet<int>();
        foreach(var ak in nearbyAllies) {
            MarkBox(padForbid,ak.X,ak.Y,8,10);
            // Also prefer placing solo Ring 1 core pads on our own side of the midpoint with the close ally.
            int minPx=Math.Max(0,keep.X-30), maxPx=Math.Min(Width-1,keep.X+38);
            int minPy=Math.Max(0,keep.Y-30), maxPy=Math.Min(Width-1,keep.Y+38);
            for(int px=minPx;px<=maxPx;px++)for(int py=minPy;py<=maxPy;py++) {
                int dOwn=Distance(px,py,keep.X+3,keep.Y+3);
                int dAlly=Distance(px,py,ak.X+3,ak.Y+3);
                if(dAlly<dOwn+4) {
                    int k=Key(px,py);
                    padForbid.Add(k);
                    allyVoronoiForbid.Add(k);
                }
            }
        }

        // Locate existing SP1 or reserve a spiral 6x6 SP1, then lock contiguous 6x6 SP2.
        var ownPiles=buildings.Where(b=>b.Owner==keep.Owner && b.Type==CastleServicePolicy.StockpileType &&
            Distance(b.X,b.Y,keep.X,keep.Y)<=24).ToList();
        int sp1X,sp1Y,sp1W=6,sp1H=6;
        if(ownPiles.Count>0) {
            sp1X=ownPiles.Min(b=>b.X); sp1Y=ownPiles.Min(b=>b.Y);
            sp1W=Math.Max(6,ownPiles.Max(b=>b.X)-sp1X+2);
            sp1H=Math.Max(6,ownPiles.Max(b=>b.Y)-sp1Y+2);
        } else {
            if(!FindSpiralPad(survey,keep.X+4,keep.Y+4,6,padForbid,8,18,keeps,mapSize,out sp1X,out sp1Y)) {
                sp1X=keep.X+11; sp1Y=keep.Y;
            }
        }
        var spForbid=new HashSet<int>();
        MarkBox(spForbid,keep.X,keep.Y,8,3);
        MarkBox(spForbid,sp1X,sp1Y,Math.Max(sp1W,sp1H),0);
        foreach(var ak in nearbyAllies)MarkBox(spForbid,ak.X,ak.Y,8,Ring1AllyKeepHalo+2);
        var spForbidVoronoi=new HashSet<int>(spForbid);
        spForbidVoronoi.UnionWith(allyVoronoiForbid);
        int sp2X,sp2Y;
        bool hasSp2=FindContiguousStockpile2(survey,buildings,keep,sp1X,sp1Y,sp1W,sp1H,spForbidVoronoi,keeps,mapSize,out sp2X,out sp2Y) ||
            (allyVoronoiForbid.Count>0 && FindContiguousStockpile2(survey,buildings,keep,sp1X,sp1Y,sp1W,sp1H,spForbid,keeps,mapSize,out sp2X,out sp2Y));
        MarkBox(padForbid,sp1X,sp1Y,Math.Max(sp1W,sp1H),3);
        MarkBox(info.CorePadTiles,sp1X,sp1Y,Math.Max(sp1W,sp1H),0);
        if(hasSp2) {
            MarkBox(padForbid,sp2X,sp2Y,6,3);
            MarkBox(info.Stockpile2Tiles,sp2X,sp2Y,6,0);
            MarkBox(info.CorePadTiles,sp2X,sp2Y,6,0);
            info.ReservedStockpile2=new CapacitySite{Purpose="stockpile",X=sp2X+3,Y=sp2Y+3,Size=6};
        }

        // Lock 5 core service pads with 3-tile internal circulation aisles.
        string[] coreNames={"granary","market","barracks","armoury","engineers"};
        int[] coreStructTypes={19,26,9,11,24};
        int[] coreSizes={5,5,6,6,6};
        for(int i=0;i<coreNames.Length;i++) {
            var existing=buildings.FirstOrDefault(b=>b.Owner==keep.Owner && b.Type==coreStructTypes[i] &&
                Distance(b.X,b.Y,keep.X,keep.Y)<=24);
            int px,py,sz=coreSizes[i];
            if(existing!=null) {
                px=existing.X; py=existing.Y;
                info.CorePads.Add(new CapacitySite{Purpose=coreNames[i],X=px+sz/2,Y=py+sz/2,Size=sz});
                MarkBox(padForbid,px,py,sz,3);
                MarkBox(info.CorePadTiles,px,py,sz,0);
            } else if(FindSpiralPad(survey,keep.X+3,keep.Y+3,sz,padForbid,8,26,keeps,mapSize,out px,out py)) {
                info.CorePads.Add(new CapacitySite{Purpose=coreNames[i],X=px+sz/2,Y=py+sz/2,Size=sz});
                MarkBox(padForbid,px,py,sz,3);
                MarkBox(info.CorePadTiles,px,py,sz,0);
            }
        }

        // Tight Ring 1 bounding box around core pads:
        //   Pass 0 prefers the roomy ally halo (10) with +7 margin so open 2v2 pairs stay generously separated;
        //   Passes 1..4 relax to narrow keep+door clearance (Ring1AllyKeepHalo = 4) and tighter margins/core subsets
        //   on cramped terrain (e.g. MP-Two Falls S1) so solo Ring 1 never over-trims to null.
        int keepMinL=Math.Max(5,keep.X-4), keepMaxR=Math.Min(Width-6,keep.X+11);
        int keepMinT=Math.Max(5,keep.Y-4), keepMaxB=Math.Min(Width-6,keep.Y+11);

        var tightCoreTiles=new HashSet<int>();
        MarkBox(tightCoreTiles,keep.X,keep.Y,8,0);
        if(Distance(sp1X+sp1W/2,sp1Y+sp1H/2,keep.X+3,keep.Y+3)<=18)
            MarkBox(tightCoreTiles,sp1X,sp1Y,Math.Max(sp1W,sp1H),0);
        if(hasSp2 && Distance(sp2X+3,sp2Y+3,keep.X+3,keep.Y+3)<=16)
            MarkBox(tightCoreTiles,sp2X,sp2Y,6,0);
        foreach(var cp in info.CorePads) {
            if(Distance(cp.X,cp.Y,keep.X+3,keep.Y+3)<=16)
                MarkBox(tightCoreTiles,cp.X-cp.Size/2,cp.Y-cp.Size/2,cp.Size,0);
        }
        var minimalKeepTiles=new HashSet<int>();
        MarkBox(minimalKeepTiles,keep.X,keep.Y,8,0);
        if(Distance(sp1X+sp1W/2,sp1Y+sp1H/2,keep.X+3,keep.Y+3)<=18)
            MarkBox(minimalKeepTiles,sp1X,sp1Y,Math.Max(sp1W,sp1H),0);

        HashSet<int>[] passTileSets={ info.CorePadTiles, info.CorePadTiles, info.CorePadTiles, tightCoreTiles, minimalKeepTiles };
        int[] passMargins={ 7, 7, 5, 5, 4 };
        int[] passAllyHalos={ PreferredRing1AllyKeepHalo, Ring1AllyKeepHalo, Ring1AllyKeepHalo, Ring1AllyKeepHalo, Ring1AllyKeepHalo };
        Bounds box=new Bounds();
        int convergedPass=-1;
        int convergedAllyHalo=Ring1AllyKeepHalo;

        for(int pass=0;pass<passTileSets.Length;pass++) {
            int allyBoxHalo=passAllyHalos[pass];
            if(pass==1 && nearbyAllies.Count==0)continue; // Same margin/tiles as Pass 0 when no close allies exist.
            Func<Bounds,bool> hitsAllyHalo=cand=>{
                for(int ai=0;ai<nearbyAllies.Count;ai++) {
                    var ak=nearbyAllies[ai];
                    if(cand.R>=ak.X-allyBoxHalo && cand.L<=ak.X+7+allyBoxHalo &&
                        cand.B>=ak.Y-allyBoxHalo && cand.T<=ak.Y+7+allyBoxHalo)
                        return true;
                }
                return false;
            };
            Func<Bounds,int,bool> sideHitsAllyHalo=(cand,side)=>{
                for(int ai=0;ai<nearbyAllies.Count;ai++) {
                    var ak=nearbyAllies[ai];
                    if(cand.R<ak.X-allyBoxHalo || cand.L>ak.X+7+allyBoxHalo ||
                        cand.B<ak.Y-allyBoxHalo || cand.T>ak.Y+7+allyBoxHalo)continue;
                    if(side==0 && ak.X+7<keep.X && cand.L<=ak.X+7+allyBoxHalo)return true;
                    if(side==1 && ak.X>keep.X+7 && cand.R>=ak.X-allyBoxHalo)return true;
                    if(side==2 && ak.Y+7<keep.Y && cand.T<=ak.Y+7+allyBoxHalo)return true;
                    if(side==3 && ak.Y>keep.Y+7 && cand.B>=ak.Y-allyBoxHalo)return true;
                }
                return false;
            };

            int coreMinX=keep.X,coreMaxX=keep.X+7,coreMinY=keep.Y,coreMaxY=keep.Y+7;
            foreach(int cell in passTileSets[pass]) {
                int cx=cell/Width,cy=cell%Width;
                if(cx<coreMinX)coreMinX=cx; if(cx>coreMaxX)coreMaxX=cx;
                if(cy<coreMinY)coreMinY=cy; if(cy>coreMaxY)coreMaxY=cy;
            }
            int padMargin=passMargins[pass];
            var candBox=new Bounds{
                L=Math.Max(5,coreMinX-padMargin), R=Math.Min(Width-6,coreMaxX+padMargin),
                T=Math.Max(5,coreMinY-padMargin), B=Math.Min(Width-6,coreMaxY+padMargin)
            };
            foreach(var ak in nearbyAllies) {
                int safeL=ak.X+7+allyBoxHalo+1, safeR=ak.X-allyBoxHalo-1;
                int safeT=ak.Y+7+allyBoxHalo+1, safeB=ak.Y-allyBoxHalo-1;
                int minAllowedL=Math.Min(keep.X-4,coreMinX-4);
                int maxAllowedR=Math.Max(keep.X+11,coreMaxX+4);
                int minAllowedT=Math.Min(keep.Y-4,coreMinY-4);
                int maxAllowedB=Math.Max(keep.Y+11,coreMaxY+4);
                bool overlapX=candBox.R>=ak.X-allyBoxHalo && candBox.L<=ak.X+7+allyBoxHalo;
                bool overlapY=candBox.B>=ak.Y-allyBoxHalo && candBox.T<=ak.Y+7+allyBoxHalo;
                if(overlapX && overlapY) {
                    if(pass==0) {
                        if(ak.X>keep.X+7 && candBox.R>safeR) candBox.R=Math.Max(maxAllowedR,safeR);
                        else if(ak.X+7<keep.X && candBox.L<safeL) candBox.L=Math.Min(minAllowedL,safeL);
                        if(ak.Y>keep.Y+7 && candBox.B>safeB) candBox.B=Math.Max(maxAllowedB,safeB);
                        else if(ak.Y+7<keep.Y && candBox.T<safeT) candBox.T=Math.Min(minAllowedT,safeT);
                    } else {
                        // Relaxed passes: trim the less-pinched axis first and only trim the second if still overlapping.
                        bool canEast=ak.X>keep.X+7 && candBox.R>safeR;
                        bool canWest=ak.X+7<keep.X && candBox.L<safeL;
                        bool canSouth=ak.Y>keep.Y+7 && candBox.B>safeB;
                        bool canNorth=ak.Y+7<keep.Y && candBox.T<safeT;
                        bool canX=canEast || canWest;
                        bool canY=canSouth || canNorth;
                        int costX=canEast ? candBox.R-safeR : canWest ? safeL-candBox.L : int.MaxValue;
                        int costY=canSouth ? candBox.B-safeB : canNorth ? safeT-candBox.T : int.MaxValue;
                        Action trimAxisX=()=>{
                            if(canEast) candBox.R=Math.Max(maxAllowedR,safeR);
                            else if(canWest) candBox.L=Math.Min(minAllowedL,safeL);
                        };
                        Action trimAxisY=()=>{
                            if(canSouth) candBox.B=Math.Max(maxAllowedB,safeB);
                            else if(canNorth) candBox.T=Math.Min(minAllowedT,safeT);
                        };
                        if(canX && (!canY || costX<=costY)) {
                            trimAxisX();
                            if(canY && candBox.R>=ak.X-allyBoxHalo && candBox.L<=ak.X+7+allyBoxHalo &&
                                candBox.B>=ak.Y-allyBoxHalo && candBox.T<=ak.Y+7+allyBoxHalo)
                                trimAxisY();
                        } else if(canY) {
                            trimAxisY();
                            if(canX && candBox.R>=ak.X-allyBoxHalo && candBox.L<=ak.X+7+allyBoxHalo &&
                                candBox.B>=ak.Y-allyBoxHalo && candBox.T<=ak.Y+7+allyBoxHalo)
                                trimAxisX();
                        }
                    }
                }
            }
            if(mapSize>0 && mapSize<=400) {
                candBox.L=Math.Max(candBox.L,keep.X-WallRadiusCap400);
                candBox.R=Math.Min(candBox.R,keep.X+WallRadiusCap400);
                candBox.T=Math.Max(candBox.T,keep.Y-WallRadiusCap400);
                candBox.B=Math.Min(candBox.B,keep.Y+WallRadiusCap400);
            }
            // Clear any unbuildable non-barrier edge tile with bounded 48-iteration latch termination
            // while preserving keep-core clearance and ally keep-halo separation.
            var minBox=candBox;
            bool trimL=false,trimR=false,trimT=false,trimB=false;
            bool converged=false;
            for(int iter=0;iter<48;iter++) {
                if(candBox.L<5 || candBox.T<5 || candBox.R>=Width-5 || candBox.B>=Width-5 ||
                    minBox.L-candBox.L>12 || candBox.R-minBox.R>12 || minBox.T-candBox.T>12 || candBox.B-minBox.B>12 ||
                    candBox.R-candBox.L<16 || candBox.B-candBox.T<16 ||
                    candBox.L>keepMinL || candBox.R<keepMaxR || candBox.T>keepMinT || candBox.B<keepMaxB) {
                    converged=false;
                    break;
                }
                if(mapSize>0 && mapSize<=400 && (!WithinWallRadiusCap(candBox.L,candBox.T,keeps,mapSize) ||
                    !WithinWallRadiusCap(candBox.R,candBox.B,keeps,mapSize))) {
                    converged=false;
                    break;
                }
                bool west=candBox.ClearSide(survey,0,candBox.L),east=candBox.ClearSide(survey,1,candBox.R);
                bool north=candBox.ClearSide(survey,2,candBox.T),south=candBox.ClearSide(survey,3,candBox.B);
                if(west && east && north && south) {converged=true;break;}
                var nextBox=candBox;
                if(!west) {
                    if(trimL) nextBox.L=candBox.L+1;
                    else if(nearbyAllies.Count>0 && sideHitsAllyHalo(new Bounds{L=candBox.L-1,R=candBox.R,T=candBox.T,B=candBox.B},0)) {
                        trimL=true; nextBox.L=candBox.L+1;
                    } else nextBox.L=candBox.L-1;
                }
                if(!east) {
                    if(trimR) nextBox.R=candBox.R-1;
                    else if(nearbyAllies.Count>0 && sideHitsAllyHalo(new Bounds{L=candBox.L,R=candBox.R+1,T=candBox.T,B=candBox.B},1)) {
                        trimR=true; nextBox.R=candBox.R-1;
                    } else nextBox.R=candBox.R+1;
                }
                if(!north) {
                    if(trimT) nextBox.T=candBox.T+1;
                    else if(nearbyAllies.Count>0 && sideHitsAllyHalo(new Bounds{L=candBox.L,R=candBox.R,T=candBox.T-1,B=candBox.B},2)) {
                        trimT=true; nextBox.T=candBox.T+1;
                    } else nextBox.T=candBox.T-1;
                }
                if(!south) {
                    if(trimB) nextBox.B=candBox.B-1;
                    else if(nearbyAllies.Count>0 && sideHitsAllyHalo(new Bounds{L=candBox.L,R=candBox.R,T=candBox.T,B=candBox.B+1},3)) {
                        trimB=true; nextBox.B=candBox.B-1;
                    } else nextBox.B=candBox.B+1;
                }
                candBox=nextBox;
            }
            if(!converged)continue;
            // Snap any side onto a nearby NaturalBarrierEx edge if it strictly reduces paid wall tiles without hitting an ally halo.
            for(int side=0;side<4;side++) {
                var bestBox=candBox; int bestCost=Cost(candBox,survey);
                for(int shift=1;shift<=6;shift++) {
                    var cand=candBox;
                    if(side==0)cand.L-=shift; else if(side==1)cand.R+=shift; else if(side==2)cand.T-=shift; else cand.B+=shift;
                    if(cand.L<5 || cand.T<5 || cand.R>=Width-5 || cand.B>=Width-5)break;
                    if(mapSize>0 && mapSize<=400 && (!WithinWallRadiusCap(cand.L,cand.T,keeps,mapSize) ||
                        !WithinWallRadiusCap(cand.R,cand.B,keeps,mapSize)))break;
                    if(nearbyAllies.Count>0 && hitsAllyHalo(cand))break;
                    int c=Cost(cand,survey);
                    if(c<bestCost) {bestBox=cand;bestCost=c;}
                }
                candBox=bestBox;
            }
            bool overlapsOtherKeep=false;
            for(int bi=0;bi<buildings.Count;bi++) {
                var k=buildings[bi];
                if(k==null || k.Type<40 || k.Type>44 || survey.Owners.Contains(k.Owner))continue;
                bool isCloseAlly=nearbyAllies.Any(a=>a.Owner==k.Owner);
                if(isCloseAlly) {
                    if(candBox.R>=k.X-3 && candBox.L<=k.X+10 && candBox.B>=k.Y-3 && candBox.T<=k.Y+10) {
                        overlapsOtherKeep=true; break;
                    }
                } else if(k.X>=candBox.L-5 && k.X<=candBox.R+5 && k.Y>=candBox.T-5 && k.Y<=candBox.B+5) {
                    overlapsOtherKeep=true; break;
                }
            }
            if(overlapsOtherKeep)continue;
            box=candBox;
            convergedPass=pass;
            convergedAllyHalo=allyBoxHalo;
            break;
        }
        if(convergedPass<0)return null;
        if(convergedPass>=3) {
            info.CorePads.RemoveAll(p=>p.X<box.L+3 || p.X>box.R-3 || p.Y<box.T+3 || p.Y>box.B-3);
            if(info.ReservedStockpile2!=null &&
                (info.ReservedStockpile2.X<box.L+3 || info.ReservedStockpile2.X>box.R-3 ||
                 info.ReservedStockpile2.Y<box.T+3 || info.ReservedStockpile2.Y>box.B-3)) {
                info.ReservedStockpile2=null;
                info.Stockpile2Tiles.Clear();
            }
            info.CorePadTiles.Clear();
            MarkBox(info.CorePadTiles,keep.X,keep.Y,8,0);
            if(sp1X>=box.L+1 && sp1X+sp1W<=box.R && sp1Y>=box.T+1 && sp1Y+sp1H<=box.B)
                MarkBox(info.CorePadTiles,sp1X,sp1Y,Math.Max(sp1W,sp1H),0);
            if(info.ReservedStockpile2!=null)
                info.CorePadTiles.UnionWith(info.Stockpile2Tiles);
            foreach(var cp in info.CorePads)
                MarkBox(info.CorePadTiles,cp.X-cp.Size/2,cp.Y-cp.Size/2,cp.Size,0);
        }

        var plan=new TeamEnclosure(keeps);
        plan.boundary=box;
        var line=box.Outline().ToArray();

        // Place 2 Ring 1 gates: enemy-facing primary gate + opposite/economy worker gate (avoiding nearby ally keep halos).
        var gateCands=new List<int>();
        var gateCandsFallback=new List<int>();
        var gateCandsTight=new List<int>();
        foreach(int p in line) {
            int gx=p/Width,gy=p%Width;
            if(!GateSiteValid(box,survey,gx,gy,true))continue;
            int nx=gx==box.L?-1:gx==box.R?1:0,ny=gy==box.T?-1:gy==box.B?1:0;
            int px=-ny,py=nx;
            bool hitsCore=false, hitsTightKeep=false, hitsAlly=false;
            for(int fwd=-5;fwd<=10;fwd++)for(int lat=-2;lat<=2;lat++) {
                int ax=gx+nx*fwd+px*lat,ay=gy+ny*fwd+py*lat;
                if(GameWorld.ContainsCoordinate(ax,ay) && info.CorePadTiles.Contains(Key(ax,ay))) hitsCore=true;
                if(fwd>=-3 && fwd<=6 && ax>=keep.X && ax<=keep.X+7 && ay>=keep.Y && ay<=keep.Y+7) hitsTightKeep=true;
                if(fwd>=0 && nearbyAllies.Any(ak=>ax>=ak.X-convergedAllyHalo && ax<=ak.X+7+convergedAllyHalo && ay>=ak.Y-convergedAllyHalo && ay<=ak.Y+7+convergedAllyHalo)) hitsAlly=true;
            }
            if(!hitsCore) {
                gateCandsFallback.Add(p);
                if(!hitsAlly) gateCands.Add(p);
            } else if(!hitsTightKeep) {
                gateCandsTight.Add(p);
            }
        }
        if(gateCands.Count==0) gateCands=gateCandsFallback.Count>0 ? gateCandsFallback : gateCandsTight;
        int ecoX=keep.X-(enemy.X-keep.X),ecoY=keep.Y-(enemy.Y-keep.Y);
        int[][] gateTargets={ new[]{enemy.X,enemy.Y}, new[]{ecoX,ecoY} };
        var placedGates=new List<Site>();
        for(int gIdx=0;gIdx<gateTargets.Length;gIdx++) {
            int tx=gateTargets[gIdx][0],ty=gateTargets[gIdx][1];
            int firstSide=placedGates.Count>0 ? GateSide(box,placedGates[0].X,placedGates[0].Y) : -1;
            var ordered=gateCands.Where(p=>{
                int gx=p/Width,gy=p%Width;
                if(placedGates.Any(g=>Distance(gx,gy,g.X,g.Y)<12))return false;
                return gIdx==0 || GateSide(box,gx,gy)!=firstSide;
            }).OrderBy(p=>Distance(p/Width,p%Width,tx,ty))
              .ThenBy(p=>p/Width).ThenBy(p=>p%Width).ToList();
            if(ordered.Count==0 && gIdx==1) {
                ordered=gateCands.Where(p=>placedGates.All(g=>Distance(p/Width,p%Width,g.X,g.Y)>=12))
                    .OrderByDescending(p=>Distance(p/Width,p%Width,enemy.X,enemy.Y))
                    .ThenBy(p=>p/Width).ThenBy(p=>p%Width).ToList();
            }
            var disconnected=new HashSet<int>();
            foreach(int p in ordered) {
                int gx=p/Width,gy=p%Width;
                int nx=gx==box.L?-1:gx==box.R?1:0,ny=gy==box.T?-1:gy==box.B?1:0;
                int inside=Key(gx-3*nx,gy-3*ny);
                if(disconnected.Contains(inside))continue;
                var savedRes=new HashSet<int>(plan.reserved);
                if(!plan.Approaches(box,survey,inside,disconnected,true)) {
                    plan.reserved.Clear(); plan.reserved.UnionWith(savedRes);
                    continue;
                }
                var gs=new Site{X=gx,Y=gy,Mapper=nx!=0?145:144,OutX=nx,OutY=ny};
                plan.Sites.Add(gs);
                placedGates.Add(gs);
                int px=-ny,py=nx;
                // Lock 5-tile-wide gate apron (-5..+10) so no tower, stair, or flush moat blocks the gate.
                for(int fwd=-5;fwd<=10;fwd++)for(int lat=-2;lat<=2;lat++) {
                    int ax=gx+nx*fwd+px*lat,ay=gy+ny*fwd+py*lat;
                    if(GameWorld.ContainsCoordinate(ax,ay)) {
                        int ak=Key(ax,ay);
                        info.GateApronTiles.Add(ak);
                        plan.reserved.Add(ak);
                    }
                }
                break;
            }
        }
        if(placedGates.Count==0)return null;

        // Place priority +2 projecting towers (1 Square 113 + 2 Lookout 110) with verified TeamEnclosure:502-520 stairs.
        var towerAndStairForbid=new HashSet<int>(info.CorePadTiles);
        towerAndStairForbid.UnionWith(info.GateApronTiles);
        var wallPoints=line.Where(p=>{
            int wx=p/Width,wy=p%Width;
            bool onCorner=(wx==box.L || wx==box.R) && (wy==box.T || wy==box.B);
            return !onCorner && !NaturalBarrier(survey.Tile(wx,wy));
        }).OrderBy(p=>Distance(p/Width,p%Width,enemy.X,enemy.Y)).ThenBy(p=>p/Width).ThenBy(p=>p%Width).ToList();

        var placedTowers=new List<Tuple<Site,Site,Site,HashSet<int>,HashSet<int>,HashSet<int>>>();
        int[] wantedTowers={113,110,110};
        for(int ti=0;ti<wantedTowers.Length;ti++) {
            int mapper=wantedTowers[ti];
            int lo,hi; ProjectingTowerFootprintBounds(mapper,out lo,out hi);
            foreach(int p in wallPoints) {
                int wx=p/Width,wy=p%Width;
                if(placedGates.Any(g=>Distance(wx,wy,g.X,g.Y)<8))continue;
                int nx=wx==box.L?-1:wx==box.R?1:0,ny=wy==box.T?-1:wy==box.B?1:0;
                int cx,cy; ComputeProjectingTowerCursor(wx,wy,nx,ny,mapper,out cx,out cy);
                if(placedTowers.Any(t=>Distance(cx,cy,t.Item1.X,t.Item1.Y)<10))continue;
                var footprint=new HashSet<int>();
                bool fpOk=true;
                for(int dx=lo;dx<=hi && fpOk;dx++)for(int dy=lo;dy<=hi;dy++) {
                    int px=cx+dx,py=cy+dy;
                    if(!GameWorld.ContainsCoordinate(px,py) || !WithinWallRadiusCap(px,py,keeps,mapSize)) {fpOk=false;break;}
                    int fk=Key(px,py);
                    if(towerAndStairForbid.Contains(fk) || !survey.Open(px,py) || ResourceFootprintNear(survey.Tile,px,py,3)) {fpOk=false;break;}
                    footprint.Add(fk);
                }
                if(!fpOk)continue;
                var post=new Site{X=cx,Y=cy,Mapper=mapper};
                var stairForbid=new HashSet<int>(towerAndStairForbid);
                stairForbid.UnionWith(footprint);
                Site accessWall,stair; int footX,footY;
                HashSet<int> stairReserve,stairMasonry;
                if(!TryPlaceRing1VerifiedStair(plan,post,box,survey,nx,ny,stairForbid,footprint,
                    out accessWall,out stair,out footX,out footY,out stairReserve,out stairMasonry))continue;
                placedTowers.Add(Tuple.Create(post,accessWall,stair,footprint,stairReserve,stairMasonry));
                towerAndStairForbid.UnionWith(footprint);
                towerAndStairForbid.UnionWith(stairReserve);
                break;
            }
        }

        // Build C1 curtain wall sites along box.Outline(), skipping natural barriers and gate 5x5 apertures.
        var c1Walls=new List<Site>();
        var gateAperture=new HashSet<int>();
        foreach(var g in placedGates) {
            for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++)
                if(GameWorld.ContainsCoordinate(g.X+dx,g.Y+dy))gateAperture.Add(Key(g.X+dx,g.Y+dy));
        }
        foreach(int p in line) {
            int wx=p/Width,wy=p%Width;
            var t=survey.Tile(wx,wy);
            if(NaturalBarrier(t)) {plan.NaturalTiles++; continue;}
            if(survey.Friendly(t)) plan.ExistingWallTiles++;
            if(gateAperture.Contains(p))continue;
            c1Walls.Add(new Site{X=wx,Y=wy,Mapper=25});
        }

        // Final-layout courtyard BFS confirmation: roof == P1 for EVERY placed tower + stair!
        for(int pass=0;pass<4;pass++) {
            var solids=new HashSet<int>(info.CorePadTiles);
            foreach(var w in c1Walls)solids.Add(Key(w.X,w.Y));
            foreach(var pt in placedTowers) {solids.UnionWith(pt.Item4); solids.UnionWith(pt.Item6);}
            int seedX,seedY;
            var p1=ComputeRing1CourtyardComponent(box,survey,keep,solids,out seedX,out seedY);
            info.CourtyardSeedX=seedX; info.CourtyardSeedY=seedY;
            int badIdx=-1;
            for(int i=placedTowers.Count-1;i>=0;i--) {
                if(!VerifyTowerStairReachesCourtyardP1(placedTowers[i].Item1,placedTowers[i].Item2,placedTowers[i].Item3,p1)) {
                    badIdx=i; break;
                }
            }
            if(badIdx<0)break;
            placedTowers.RemoveAt(badIdx);
        }

        // Commit verified priority towers + stairs + C1 curtain walls.
        foreach(var pt in placedTowers) {
            pt.Item2.ForTower=pt.Item1;
            pt.Item3.ForTower=pt.Item1;
            plan.Sites.Add(pt.Item1);
            plan.Sites.Add(pt.Item2);
            plan.Sites.Add(pt.Item3);
            foreach(int k in pt.Item4)plan.reserved.Add(k);
            foreach(int k in pt.Item5) {plan.reserved.Add(k); info.StairAisleTiles.Add(k);}
        }
        foreach(var w in c1Walls) {
            if(!plan.Sites.Any(s=>s.X==w.X && s.Y==w.Y))
                plan.Sites.Add(w);
        }
        plan.DeduplicateSites();

        // Reserve C1 walls + zero-gap flush outward belt (d = 1..3 immediately outside outer wall/tower face, 0 dry bank).
        var flushBelt=new HashSet<int>();
        foreach(var w in c1Walls) {
            plan.reserved.Add(Key(w.X,w.Y));
            int nx=w.X==box.L?-1:w.X==box.R?1:0,ny=w.Y==box.T?-1:w.Y==box.B?1:0;
            if(Math.Abs(nx)+Math.Abs(ny)==1) {
                int inX=w.X-nx,inY=w.Y-ny;
                if(GameWorld.ContainsCoordinate(inX,inY) && !info.CorePadTiles.Contains(Key(inX,inY)))
                    plan.reserved.Add(Key(inX,inY));
                for(int d=1;d<=3;d++) {
                    int ox=w.X+d*nx,oy=w.Y+d*ny;
                    if(!GameWorld.ContainsCoordinate(ox,oy))continue;
                    int ok=Key(ox,oy);
                    if(info.GateApronTiles.Contains(ok) || NaturalBarrier(survey.Tile(ox,oy)))continue;
                    if(placedTowers.Any(t=>t.Item4.Contains(ok)))continue;
                    flushBelt.Add(ok);
                    info.OutwardBeltReserve.Add(ok);
                    plan.reserved.Add(ok);
                }
            }
        }
        foreach(var pt in placedTowers) {
            int lo,hi; ProjectingTowerFootprintBounds(pt.Item1.Mapper,out lo,out hi);
            for(int dx=lo-3;dx<=hi+3;dx++)for(int dy=lo-3;dy<=hi+3;dy++) {
                if(dx>=lo && dx<=hi && dy>=lo && dy<=hi)continue;
                int ox=pt.Item1.X+dx,oy=pt.Item1.Y+dy;
                if(!GameWorld.ContainsCoordinate(ox,oy))continue;
                if(ox>=box.L && ox<=box.R && oy>=box.T && oy<=box.B)continue; // exterior flush belt only
                int ok=Key(ox,oy);
                if(info.GateApronTiles.Contains(ok) || NaturalBarrier(survey.Tile(ox,oy)))continue;
                if(placedTowers.Any(t=>t.Item4.Contains(ok)))continue;
                flushBelt.Add(ok);
                info.OutwardBeltReserve.Add(ok);
                plan.reserved.Add(ok);
            }
        }
        // Keep core pads and SP2 unblocked in plan.reserved so core buildings & SP2 can build on their locked pads.
        plan.reserved.ExceptWith(info.CorePadTiles);
        info.FlushMoatBelt.UnionWith(flushBelt);
        plan.flushMoatBelt=flushBelt;
        plan.roadReserved=new HashSet<int>(plan.reserved);

        // Record exact Ring 1 stone budget & verification counters.
        int lkCount=placedTowers.Count(t=>t.Item1.Mapper==110);
        int sqCount=placedTowers.Count(t=>t.Item1.Mapper==113);
        int towerCount=placedTowers.Count;
        info.BaseWallTiles=c1Walls.Count;
        info.BaseWallStone=(c1Walls.Count+1)/2;
        info.PriorityLookouts=lkCount;
        info.PrioritySquares=sqCount;
        info.PriorityTowerStone=placedGates.Count*10 + lkCount*10 + sqCount*35 + towerCount*6 + (towerCount+1)/2;
        info.VerifiedStairs=towerCount;
        info.VerifiedRoofsP1=towerCount;
        plan.Ring1Info=info;
        plan.PlanStage=1;
        if(alliedKeeps!=null) plan.SetAlliedOwners(alliedKeeps.Where(k=>k!=null).Select(k=>k.Owner));
        // Phase 4 (Owner Decision 5A): Adaptive Lush-Map Protection (>= 35% oasis reserves 240 fertile farm tiles
        // disjoint from R1 interior, pads, walls, stairs, gate aprons, minerals, and moats).
        plan.IsLushMap=SurveyLushEstate(keeps,survey.Tile,95,2);
        if(plan.IsLushMap) {
            var farmForbid=new HashSet<int>(info.CorePadTiles);
            farmForbid.UnionWith(info.GateApronTiles);
            farmForbid.UnionWith(info.StairAisleTiles);
            for(int ix=box.L-1;ix<=box.R+1;ix++)for(int iy=box.T-1;iy<=box.B+1;iy++)
                if(GameWorld.ContainsCoordinate(ix,iy))farmForbid.Add(Key(ix,iy));
            foreach(var pt in placedTowers) {
                int lo,hi; ProjectingTowerFootprintBounds(pt.Item1.Mapper,out lo,out hi);
                for(int dx=lo-1;dx<=hi+1;dx++)for(int dy=lo-1;dy<=hi+1;dy++)
                    if(GameWorld.ContainsCoordinate(pt.Item1.X+dx,pt.Item1.Y+dy))
                        farmForbid.Add(Key(pt.Item1.X+dx,pt.Item1.Y+dy));
            }
            var farmReserve=ReserveLushFarmTilesFromSurvey(keeps,survey.Tile,farmForbid,flushBelt,85,LushInnerFarmReserveTarget);
            plan.InnerFarmReserve.UnionWith(farmReserve);
            if(farmReserve.Count>0)plan.ExcludeFlushMoatTiles(farmReserve);
        }
        return plan;
    }
    public static TeamEnclosure Layered(List<Building> keeps,Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,TeamEnclosure previous,int tier) {
        // Two protected tiers. Further capacity belongs to sections of tier two.
        if(tier<1 || tier>2)return null;
        string priorReason;
        if(previous!=null && !previous.LayerFunctional(buildings,read,null,out priorReason))return null;
        var baseline=previous!=null ? CaptureOuterBaseline(previous,buildings,read) : null;
        TeamEnclosure fallback=null;
        foreach(int radius in tier==1?new[]{24,28,32,36}:new[]{42,48,54,60}) {
            var plan=OuterFiltered(keeps,enemy,FutureResourceSites(keeps,buildings,read),read,previous,radius,true,true,candidate=>{
                if(candidate.Sites.Any(p=>ResourceFootprintNear(read,p.X,p.Y)))return false;
                candidate.LayerTowers(buildings,read,previous);
                if(previous!=null && !ValidateOuterTierPlan(candidate,previous,buildings,read,baseline))return false;
                if(previous==null && !ValidatePlannedGateOutlets(candidate,buildings,read))return false;
                return true;
            });
            if(plan==null)continue;
            int room=plan.Capacity(buildings,read,tier).Count+(tier==1?buildings.Where(b=>new[]{19,11,9,26,10,24}.Contains(b.Type) && plan.ContainsInterior(b.X,b.Y,6)).Select(b=>b.Type).Distinct().Count():0);
            if(room<1)continue;
            fallback=plan;
            if(room>=(tier==1?7:6) && plan.Sites.Count(p=>p.Mapper==113)>=4 && plan.Sites.Count(p=>p.Mapper==110)>=6)return plan;
        }
        return fallback;
    }
    private static bool ResourceFootprintNear(Func<int,int,E.LogicDebugInfo> read,int x,int y,int radius=6) {
        for(int dx=-radius;dx<=radius;dx++)for(int dy=-radius;dy<=radius;dy++)if(GameWorld.ContainsCoordinate(x+dx,y+dy)) {var t=read(x+dx,y+dy);if(t.town_iron>0 || t.town_stone_value>0)return true;}
        return false;
    }
    private static IList<Building> FutureResourceSites(List<Building> keeps,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var result=new List<Building>(buildings);var deposits=new List<Building>();
        foreach(var keep in keeps)for(int x=Math.Max(6,keep.X-95);x<Math.Min(Width-6,keep.X+95) && deposits.Count<16;x+=3)for(int y=Math.Max(6,keep.Y-95);y<Math.Min(Width-6,keep.Y+95) && deposits.Count<16;y+=3) {
            var t=read(x,y);if(t.town_iron<=0 && t.town_stone_value<=0 || deposits.Any(b=>Distance(x,y,b.X,b.Y)<14))continue;
            // Survey-only quarry/mine footprints and ox/worker road destinations.
            // Negative identities cannot be mistaken for a native standing site.
            deposits.Add(new Building{Id=-2000-deposits.Count,Owner=keep.Owner,Type=t.town_iron>0?5:20,X=x-3,Y=y-3});
            if(deposits.Count>=16)break;
        }
        result.AddRange(deposits);return result;
    }
    public TeamEnclosure ManufacturingSection(Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        string reason;if(!LayerFunctional(buildings,read,null,out reason))return null;
        var baseline=CaptureOuterBaseline(this,buildings,read);
        var surveyBuildings=FutureResourceSites(Keeps,buildings,read);
        for(int distance=12;distance<=36;distance+=6)for(int side=0;side<4;side++) {
            var box=boundary;if(side==0)box.L-=distance;else if(side==1)box.R+=distance;else if(side==2)box.T-=distance;else box.B+=distance;
            var next=Around(Keeps,enemy,surveyBuildings,read,box,true,true,true,this);
            if(next==null || next.Sites.Any(p=>ResourceFootprintNear(read,p.X,p.Y)))continue;
            if(next.roadReserved!=null) {next.reserved.Clear();next.reserved.UnionWith(next.roadReserved);}
            next.Sites.RemoveAll(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==RoundTowerMapper || p.Mapper==27 || p.TowerAccess);
            next.Sites.AddRange(Sites.Where(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==RoundTowerMapper || p.Mapper==27 || p.TowerAccess));
            next.DeduplicateSites();
            foreach(var site in next.Sites)next.Reserve(site.X,site.Y,3);
            next.PopulateFlushMoatBelt();
            if(!ValidateOuterTierPlan(next,this,buildings,read,baseline))continue;
            var newSlots=next.Capacity(buildings,read,2).Where(p=>!ContainsInterior(p.X,p.Y)).ToList();
            if(newSlots.Count>=2)return next;
        }
        return null;
    }
    private sealed class OuterTierBaseline {
        internal bool HasObservedIngress;
        internal List<Tuple<Site,bool,bool>> InnerGateOutlets=new List<Tuple<Site,bool,bool>>();
        internal Dictionary<int,int> FoodStepsBefore=new Dictionary<int,int>();
        internal Dictionary<int,int> ResourceStepsBefore=new Dictionary<int,int>();
    }
    private static readonly int[] FoodWorkplaceTypes = { 30, 32, 33, 34 };
    private static readonly int[] ResourceWorkplaceTypes = { 3, 4, 5, 20 };
    private static readonly int[] AllWorkplaceTypes = { 3, 4, 5, 20, 30, 32, 33, 34 };
    private static bool WorkplaceGroundWalkable(E.LogicDebugInfo tile,HashSet<int> openGates,HashSet<int> camps) {
        if(tile.path_connection_layer<=0 || (tile.logic_layer&(River|Sea|Cliff|0x4000|0x40000000))!=0)return false;
        if(openGates.Contains(tile.structure_layer))return true;
        return (tile.structure_layer==0 || camps.Contains(tile.structure_layer)) &&
            tile.height_layer==tile.default_height_layer && !Wall(tile);
    }
    private static HashSet<int> CollectBuildingAccessTiles(Building b,int minX,int maxX,int minY,int maxY,
        Func<int,int,E.LogicDebugInfo> tile,HashSet<int> openGates,HashSet<int> camps) {
        var access=new HashSet<int>();
        int span=b.Type==20 ? 7 : 8;
        var observedCells=new List<int>();
        bool hasObservedLinkage=false;
        for(int px=Math.Max(minX,b.X-1);px<=Math.Min(maxX,b.X+span);px++) {
            for(int py=Math.Max(minY,b.Y-1);py<=Math.Min(maxY,b.Y+span);py++) {
                var bt=tile(px,py);
                if(bt.structure_layer!=b.Id)continue;
                observedCells.Add(Key(px,py));
                if(bt.path_linkage_layer!=0)hasObservedLinkage=true;
            }
        }
        if(observedCells.Count>0) {
            foreach(int cell in observedCells) {
                int px=cell/Width,py=cell%Width;
                var bt=tile(px,py);
                foreach(int offset in Neighbours) {
                    int next=cell+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-px)+Math.Abs(ny-py)!=1 || nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                    var nt=tile(nx,ny);
                    if(!WorkplaceGroundWalkable(nt,openGates,camps))continue;
                    if(Math.Abs(bt.default_height_layer-nt.default_height_layer)>16)continue;
                    // When directional doorway linkage is observed on a building footprint,
                    // require reciprocal doorway linkage rather than counting unlinked facade ground.
                    if(hasObservedLinkage) {
                        if(!GroundLink(px,py,nx,ny,bt,nt,true))continue;
                    } else if(nt.path_linkage_layer!=0) {
                        int inward=nx>px?64:nx<px?4:ny>py?1:16;
                        if((nt.path_linkage_layer&inward)==0)continue;
                    }
                    access.Add(next);
                }
            }
            return access;
        }
        int nom=b.Type==20 ? 6 : b.Type==10 ? 2 : b.Type==19 ? 4 : 3;
        int x0=b.X,x1=b.X+nom-1,y0=b.Y,y1=b.Y+nom-1;
        for(int px=Math.Max(minX,x0);px<=Math.Min(maxX,x1);px++) {
            for(int py=Math.Max(minY,y0);py<=Math.Min(maxY,y1);py++) {
                var bt=tile(px,py);
                foreach(int offset in Neighbours) {
                    int next=Key(px,py)+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-px)+Math.Abs(ny-py)!=1 || nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                    if(nx>=x0 && nx<=x1 && ny>=y0 && ny<=y1)continue;
                    var nt=tile(nx,ny);
                    if(!WorkplaceGroundWalkable(nt,openGates,camps))continue;
                    if(Math.Abs(bt.default_height_layer-nt.default_height_layer)>16)continue;
                    access.Add(next);
                }
            }
        }
        return access;
    }
    private static Dictionary<int,int> MeasureWorkplaceSteps(List<Building> keeps,IList<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,int hubType,int[] workplaceTypes,Bounds scope) {
        var result=new Dictionary<int,int>();
        var owners=new HashSet<int>(keeps.Select(k=>k.Owner));
        var allHubs=buildings.Where(b=>owners.Contains(b.Owner) && b.Type==hubType).ToList();
        var allWorkplaces=buildings.Where(b=>owners.Contains(b.Owner) && workplaceTypes.Contains(b.Type) && b.Id>0).ToList();
        if(allHubs.Count==0 || allWorkplaces.Count==0)return result;
        int minX=Math.Max(1,Math.Min(scope.L,Math.Min(allHubs.Min(b=>b.X),allWorkplaces.Min(b=>b.X)))-40);
        int maxX=Math.Min(Width-2,Math.Max(scope.R,Math.Max(allHubs.Max(b=>b.X),allWorkplaces.Max(b=>b.X)))+40);
        int minY=Math.Max(1,Math.Min(scope.T,Math.Min(allHubs.Min(b=>b.Y),allWorkplaces.Min(b=>b.Y)))-40);
        int maxY=Math.Min(Width-2,Math.Max(scope.B,Math.Max(allHubs.Max(b=>b.Y),allWorkplaces.Max(b=>b.Y)))+40);
        var openGates=new HashSet<int>(buildings.Where(b=>owners.Contains(b.Owner) && Gate(b.Type)).Select(b=>b.Id));
        var camps=new HashSet<int>(buildings.Where(b=>owners.Contains(b.Owner) && b.Type==55).Select(b=>b.Id));
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> tile=(x,y)=>{
            int k=Key(x,y);E.LogicDebugInfo v;
            if(!cache.TryGetValue(k,out v)) {v=read(x,y);cache.Add(k,v);}
            return v;
        };
        // Workers deliver only to their own seat's granaries/stockpiles, never an ally's hub.
        foreach(int owner in owners.OrderBy(o=>o)) {
            var hubs=allHubs.Where(b=>b.Owner==owner).ToList();
            var workplaces=allWorkplaces.Where(b=>b.Owner==owner).ToList();
            if(hubs.Count==0 || workplaces.Count==0)continue;
            var dist=new Dictionary<int,int>();
            var queue=new Queue<int>();
            foreach(var hub in hubs) {
                foreach(int cell in CollectBuildingAccessTiles(hub,minX,maxX,minY,maxY,tile,openGates,camps)) {
                    if(!dist.ContainsKey(cell)) {dist.Add(cell,0);queue.Enqueue(cell);}
                }
            }
            while(queue.Count>0 && dist.Count<120000) {
                int cell=queue.Dequeue(),steps=dist[cell],cx=cell/Width,cy=cell%Width;
                var cur=tile(cx,cy);
                foreach(int offset in Neighbours) {
                    int next=cell+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-cx)+Math.Abs(ny-cy)!=1 || nx<minX || nx>maxX || ny<minY || ny>maxY || dist.ContainsKey(next))continue;
                    var to=tile(nx,ny);
                    if(!WorkplaceGroundWalkable(to,openGates,camps) || !StepLinked(cx,cy,nx,ny,cur,to))continue;
                    dist.Add(next,steps+1);queue.Enqueue(next);
                }
            }
            foreach(var wp in workplaces) {
                int best=int.MaxValue;
                foreach(int cell in CollectBuildingAccessTiles(wp,minX,maxX,minY,maxY,tile,openGates,camps)) {
                    int d;
                    if(dist.TryGetValue(cell,out d) && d<best)best=d;
                }
                if(best<int.MaxValue)result[wp.Id]=best;
            }
        }
        return result;
    }
    private static OuterTierBaseline CaptureOuterBaseline(TeamEnclosure previous,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var baseline=new OuterTierBaseline();
        var preSurvey=previous.SurveyGroundRoutes(buildings,read);
        baseline.HasObservedIngress=preSurvey.AllKeepsConnected;
        foreach(var ig in previous.Sites.Where(p=>GateMapper(p.Mapper))) {
            int dx,dy;previous.GateDirection(ig,out dx,out dy);
            bool neg=preSurvey.Cells.Contains(Key(ig.X-7*dx,ig.Y-7*dy));
            bool pos=preSurvey.Cells.Contains(Key(ig.X+7*dx,ig.Y+7*dy));
            baseline.InnerGateOutlets.Add(Tuple.Create(ig,neg,pos));
        }
        baseline.FoodStepsBefore=MeasureWorkplaceSteps(previous.Keeps,buildings,read,19,FoodWorkplaceTypes,previous.boundary);
        baseline.ResourceStepsBefore=MeasureWorkplaceSteps(previous.Keeps,buildings,read,10,ResourceWorkplaceTypes,previous.boundary);
        return baseline;
    }
    private static void BuildVirtualPlanOverlay(TeamEnclosure plan,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,
        out List<Building> virtualBuildings,out Func<int,int,E.LogicDebugInfo> virtualRead) {
        virtualBuildings=new List<Building>(buildings);
        var wallCells=new HashSet<int>();
        var gateCells=new Dictionary<int,Tuple<int,bool,bool>>();
        var existingGates=buildings.Where(b=>plan.Keeps.Any(k=>k.Owner==b.Owner) && Gate(b.Type)).ToList();
        int owner=plan.Keeps[0].Owner;
        int nextVirtualId=-5000;
        foreach(var gs in plan.Sites.Where(p=>GateMapper(p.Mapper))) {
            bool large=gs.Mapper==LargeGateNSMapper || gs.Mapper==LargeGateEWMapper;
            int half=large ? 3 : 2;
            var standing=existingGates.FirstOrDefault(b=>Distance(b.X+half,b.Y+half,gs.X,gs.Y)<=3 || Distance(b.X,b.Y,gs.X,gs.Y)<=half+1);
            if(standing!=null)continue;
            int id=nextVirtualId--;
            virtualBuildings.Add(new Building{Id=id,Owner=owner,Type=large ? 45 : 46,X=gs.X-half,Y=gs.Y-half});
            bool ew=gs.Mapper==145 || gs.Mapper==LargeGateEWMapper;
            for(int dx=-half;dx<=half;dx++)for(int dy=-half;dy<=half;dy++) {
                bool passage=ew ? (large ? Math.Abs(dy)<=1 : dy==0) : (large ? Math.Abs(dx)<=1 : dx==0);
                gateCells[Key(gs.X+dx,gs.Y+dy)]=Tuple.Create(id,passage,ew);
            }
        }
        foreach(var ws in plan.Sites.Where(p=>p.Mapper==25)) {
            int k=Key(ws.X,ws.Y);
            if(!gateCells.ContainsKey(k))wallCells.Add(k);
        }
        foreach(var st in plan.Sites.Where(p=>p.Mapper==27)) {
            int sx=Math.Sign(st.EndX-st.X),sy=Math.Sign(st.EndY-st.Y);
            int len=Math.Max(Math.Abs(st.EndX-st.X),Math.Abs(st.EndY-st.Y));
            for(int i=0;i<=len;i++) {
                int px=st.X+i*sx,py=st.Y+i*sy;
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                int k=Key(px,py);
                if(!gateCells.ContainsKey(k))wallCells.Add(k);
            }
        }
        foreach(var ts in plan.Sites.Where(p=>p.Mapper==110 || p.Mapper==113)) {
            int r=ts.Mapper==113 ? 3 : 2;
            for(int dx=-r;dx<=r;dx++)for(int dy=-r;dy<=r;dy++) {
                int px=ts.X+dx,py=ts.Y+dy;
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                int k=Key(px,py);
                if(!gateCells.ContainsKey(k))wallCells.Add(k);
            }
        }
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        virtualRead=(x,y)=>{
            int k=Key(x,y);E.LogicDebugInfo v;
            if(cache.TryGetValue(k,out v))return v;
            var raw=read(x,y);
            Tuple<int,bool,bool> vg;
            if(gateCells.TryGetValue(k,out vg)) {
                var t=raw;
                t.height_layer=raw.default_height_layer+90;
                t.wall_gfx_layer=1;
                if(vg.Item2) {
                    // Model only the gate's actual centerline passage as traversable along its pass-through axis.
                    t.structure_layer=vg.Item1;
                    if(t.path_linkage_layer!=0)t.path_linkage_layer&=vg.Item3 ? (4 | 64) : (1 | 16);
                } else {
                    // Solid gate flanks are impassable masonry; never expose them as open gate structure tiles.
                    t.structure_layer=0;
                    t.path_connection_layer=0;
                    t.path_linkage_layer=0;
                    t.wall_owner_layer=owner-1;
                }
                cache[k]=t;return t;
            }
            if(wallCells.Contains(k) && raw.structure_layer==0 && !NaturalBarrier(raw)) {
                var t=raw;
                t.height_layer=raw.default_height_layer+90;
                t.wall_gfx_layer=1;
                t.wall_owner_layer=owner-1;
                t.path_connection_layer=0;
                t.path_linkage_layer=0;
                cache[k]=t;return t;
            }
            cache[k]=raw;return raw;
        };
    }
    private static bool ValidatePlannedGateOutlets(TeamEnclosure plan,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var preSurvey=plan.SurveyGroundRoutes(buildings,read);
        if(!preSurvey.AllKeepsConnected)return true;
        List<Building> virtualBuildings;Func<int,int,E.LogicDebugInfo> virtualRead;
        BuildVirtualPlanOverlay(plan,buildings,read,out virtualBuildings,out virtualRead);
        var postSurvey=plan.SurveyGroundRoutes(virtualBuildings,virtualRead);
        if(!postSurvey.AllKeepsConnected)return false;
        foreach(var og in plan.Sites.Where(p=>GateMapper(p.Mapper))) {
            int dx,dy;plan.GateDirection(og,out dx,out dy);
            if(!postSurvey.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy)) || !postSurvey.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy)))
                return false;
        }
        return true;
    }
    private sealed class BypassBaseline {
        internal bool HasObservedIngress;
        internal bool PreVirtualIngress;
        internal bool VirtualContourSealed;
        internal List<Tuple<Site,bool,bool>> OwnGateOutlets=new List<Tuple<Site,bool,bool>>();
        internal List<Tuple<TeamEnclosure,OuterTierBaseline>> InnerBaselines=new List<Tuple<TeamEnclosure,OuterTierBaseline>>();
        internal Dictionary<int,int> FoodStepsBefore=new Dictionary<int,int>();
        internal Dictionary<int,int> ResourceStepsBefore=new Dictionary<int,int>();
        internal HashSet<string> PreExistingInnerOutletBlockers=new HashSet<string>();
    }
    private BypassBaseline CaptureBypassBaseline(List<TeamEnclosure> innerRings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var b=new BypassBaseline();
        var preSurvey=SurveyGroundRoutes(buildings,read);
        b.HasObservedIngress=preSurvey.AllKeepsConnected;
        List<Building> preVirtualBuildings;Func<int,int,E.LogicDebugInfo> preVirtualRead;
        BuildVirtualPlanOverlay(this,buildings,read,out preVirtualBuildings,out preVirtualRead);
        b.VirtualContourSealed=PhysicalContour(preVirtualBuildings,preVirtualRead);
        var preVirtualSurvey=SurveyGroundRoutes(preVirtualBuildings,preVirtualRead);
        b.PreVirtualIngress=preVirtualSurvey.AllKeepsConnected;
        foreach(var og in Sites.Where(p=>GateMapper(p.Mapper))) {
            int dx,dy;GateDirection(og,out dx,out dy);
            bool neg=preVirtualSurvey.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy));
            bool pos=preVirtualSurvey.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy));
            b.OwnGateOutlets.Add(Tuple.Create(og,neg,pos));
        }
        for(int ri=0;ri<innerRings.Count;ri++) {
            var ring=innerRings[ri];
            if(ring==null)continue;
            b.InnerBaselines.Add(Tuple.Create(ring,CaptureOuterBaseline(ring,preVirtualBuildings,preVirtualRead)));
            foreach(var site in Sites.Where(p=>p.Mapper==25 || p.Mapper==110 || p.Mapper==113 || p.Mapper==27))
                if(SiteBlocksInnerOutlet(ring,site))
                    b.PreExistingInnerOutletBlockers.Add(ri+":"+site.Mapper+":"+site.X+":"+site.Y);
        }
        // Measure pre-bypass workplace step baselines on the pre-bypass virtual overlay so
        // sealing an unbuilt breach/rubble gap is compared apples-to-apples against the
        // planned enclosed perimeter rather than against raw shortcut paths through the breach.
        b.FoodStepsBefore=MeasureWorkplaceSteps(Keeps,preVirtualBuildings,preVirtualRead,19,FoodWorkplaceTypes,boundary);
        b.ResourceStepsBefore=MeasureWorkplaceSteps(Keeps,preVirtualBuildings,preVirtualRead,10,ResourceWorkplaceTypes,boundary);
        return b;
    }
    private static bool SiteBlocksInnerOutlet(TeamEnclosure ring,Site site) {
        if(ring==null)return false;
        if(site.Mapper==27) {
            int sx=Math.Sign(site.EndX-site.X),sy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            for(int i=0;i<=len;i++)if(ring.BlocksGateOutlet(site.X+i*sx,site.Y+i*sy,true))return true;
            return false;
        }
        return ring.BlocksGateOutlet(site.X,site.Y,site.TowerAccess);
    }
    private static bool SiteOverlapsStandingFarm(Site site,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        if(site.Mapper==27) {
            int sx=Math.Sign(site.EndX-site.X),sy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            for(int i=0;i<=len;i++) {
                int px=site.X+i*sx,py=site.Y+i*sy;
                if(GameWorld.ContainsCoordinate(px,py) &&
                    ((read(px,py).logic_layer&FarmPlotFlag)!=0 || OnStandingFarmFootprint(buildings,px,py)))
                    return true;
            }
            return false;
        }
        int r=(site.Mapper==113 || site.Mapper==RoundTowerMapper || site.Mapper==LargeGateNSMapper || site.Mapper==LargeGateEWMapper) ? 3 : (site.Mapper==110 || GateMapper(site.Mapper)) ? 2 : 0;
        for(int dx=-r;dx<=r;dx++)for(int dy=-r;dy<=r;dy++) {
            int px=site.X+dx,py=site.Y+dy;
            if(GameWorld.ContainsCoordinate(px,py) &&
                ((read(px,py).logic_layer&FarmPlotFlag)!=0 || OnStandingFarmFootprint(buildings,px,py)))
                return true;
        }
        return false;
    }
    private bool ValidateBypassResult(List<TeamEnclosure> innerRings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,BypassBaseline baseline,bool requirePhysicalContour=false) {
        int remainingPreExisting=0;
        for(int ri=0;ri<innerRings.Count;ri++) {
            var ring=innerRings[ri];
            if(ring==null)continue;
            foreach(var site in Sites.Where(p=>p.Mapper==25 || p.Mapper==110 || p.Mapper==113 || p.Mapper==27)) {
                if(!SiteBlocksInnerOutlet(ring,site))continue;
                string key=ri+":"+site.Mapper+":"+site.X+":"+site.Y;
                if(!baseline.PreExistingInnerOutletBlockers.Contains(key))return false;
                remainingPreExisting++;
            }
        }
        if(baseline.PreExistingInnerOutletBlockers.Count>0 && remainingPreExisting>baseline.PreExistingInnerOutletBlockers.Count)
            return false;
        List<Building> virtualBuildings;Func<int,int,E.LogicDebugInfo> virtualRead;
        BuildVirtualPlanOverlay(this,buildings,read,out virtualBuildings,out virtualRead);
        if((baseline.VirtualContourSealed || requirePhysicalContour) && !PhysicalContour(virtualBuildings,virtualRead))
            return false;
        if(!baseline.HasObservedIngress && baseline.FoodStepsBefore.Count==0 && baseline.ResourceStepsBefore.Count==0 &&
            baseline.InnerBaselines.All(ib=>!ib.Item2.HasObservedIngress))
            return true;
        if(baseline.PreVirtualIngress || baseline.HasObservedIngress) {
            var postOuter=SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postOuter.AllKeepsConnected)return false;
            // Enforce every own gate outlet that was reachable in the pre-bypass virtual overlay;
            // pre-existing defensively closed wartime gates or cliff-adjacent +7 tiles must not
            // deadlock rubble/building bypasses when they were already unreachable before bypass.
            foreach(var entry in baseline.OwnGateOutlets) {
                var og=entry.Item1;int dx,dy;GateDirection(og,out dx,out dy);
                if(entry.Item2 && !postOuter.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy)))return false;
                if(entry.Item3 && !postOuter.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy)))return false;
            }
        }
        foreach(var ib in baseline.InnerBaselines) {
            if(!ib.Item2.HasObservedIngress)continue;
            var postInner=ib.Item1.SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postInner.AllKeepsConnected)return false;
            foreach(var entry in ib.Item2.InnerGateOutlets) {
                var ig=entry.Item1;int dx,dy;ib.Item1.GateDirection(ig,out dx,out dy);
                if(entry.Item2 && !postInner.Cells.Contains(Key(ig.X-7*dx,ig.Y-7*dy)))return false;
                if(entry.Item3 && !postInner.Cells.Contains(Key(ig.X+7*dx,ig.Y+7*dy)))return false;
            }
        }
        if(baseline.FoodStepsBefore.Count>0) {
            var afterFood=MeasureWorkplaceSteps(Keeps,virtualBuildings,virtualRead,19,FoodWorkplaceTypes,boundary);
            foreach(var kv in baseline.FoodStepsBefore) {
                int after;
                if(!afterFood.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                int maxSteps=before<180 ? Math.Min(240,before+Math.Max(48,before/2)) : before+48;
                if(after>maxSteps)return false;
            }
        }
        if(baseline.ResourceStepsBefore.Count>0) {
            var afterRes=MeasureWorkplaceSteps(Keeps,virtualBuildings,virtualRead,10,ResourceWorkplaceTypes,boundary);
            foreach(var kv in baseline.ResourceStepsBefore) {
                int after;
                if(!afterRes.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                if(after>before+Math.Max(64,before/2))return false;
            }
        }
        return true;
    }
    private static bool ValidateOuterTierPlan(TeamEnclosure plan,TeamEnclosure previous,IList<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,OuterTierBaseline baseline) {
        foreach(var site in plan.Sites.Where(p=>p.Mapper==25 || p.Mapper==110 || p.Mapper==113 || p.Mapper==27)) {
            if(SiteBlocksInnerOutlet(previous,site))return false;
        }
        foreach(var site in plan.Sites) {
            if(SiteOverlapsStandingFarm(site,buildings,read))return false;
        }
        List<Building> virtualBuildings;Func<int,int,E.LogicDebugInfo> virtualRead;
        BuildVirtualPlanOverlay(plan,buildings,read,out virtualBuildings,out virtualRead);
        if(baseline!=null && baseline.HasObservedIngress) {
            var postOuter=plan.SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postOuter.AllKeepsConnected)return false;
            foreach(var og in plan.Sites.Where(p=>GateMapper(p.Mapper))) {
                int dx,dy;plan.GateDirection(og,out dx,out dy);
                if(!postOuter.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy)) || !postOuter.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy)))
                    return false;
            }
            var postInner=previous.SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postInner.AllKeepsConnected)return false;
            foreach(var entry in baseline.InnerGateOutlets) {
                var ig=entry.Item1;int dx,dy;previous.GateDirection(ig,out dx,out dy);
                if(entry.Item2 && !postInner.Cells.Contains(Key(ig.X-7*dx,ig.Y-7*dy)))return false;
                if(entry.Item3 && !postInner.Cells.Contains(Key(ig.X+7*dx,ig.Y+7*dy)))return false;
            }
        }
        if(baseline!=null && baseline.FoodStepsBefore.Count>0) {
            var afterFood=MeasureWorkplaceSteps(plan.Keeps,virtualBuildings,virtualRead,19,FoodWorkplaceTypes,plan.boundary);
            foreach(var kv in baseline.FoodStepsBefore) {
                int after;
                if(!afterFood.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                int maxSteps=before<180 ? Math.Min(240,before+Math.Max(48,before/2)) : before+48;
                if(after>maxSteps)return false;
            }
        }
        if(baseline!=null && baseline.ResourceStepsBefore.Count>0) {
            var afterRes=MeasureWorkplaceSteps(plan.Keeps,virtualBuildings,virtualRead,10,ResourceWorkplaceTypes,plan.boundary);
            foreach(var kv in baseline.ResourceStepsBefore) {
                int after;
                if(!afterRes.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                if(after>before+Math.Max(64,before/2))return false;
            }
        }
        return true;
    }
    private void LayerTowers(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,TeamEnclosure previous=null) {
        if(roadReserved!=null) {reserved.Clear();reserved.UnionWith(roadReserved);}
        Sites.RemoveAll(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess);
        var survey=new Survey(read,buildings,Keeps);var b=boundary;
        var walls=Sites.Where(p=>p.Mapper==25).ToList();Sites.RemoveAll(p=>p.Mapper==25);
        var workplaces=buildings.Where(p=>survey.Owners.Contains(p.Owner) && AllWorkplaceTypes.Contains(p.Type)).ToList();
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper)).ToArray()) {
            int oldX=gate.X,oldY=gate.Y;
            int nx=gate.X==b.L?-1:gate.X==b.R?1:0,ny=gate.Y==b.T?-1:gate.Y==b.B?1:0;
            // Outer-tier gates are positioned for inner-gate pass-through alignment and verified
            // plateau/orchard routes; never yank them to wall midpoints or valley traps.
            if(previous==null && !survey.Forts.Values.Any(f=>Gate(f.Type) && Distance(f.X+2,f.Y+2,gate.X,gate.Y)<=3)) {
                int x=gate.Mapper==145?gate.X:(b.L+b.R)/2,y=gate.Mapper==145?(b.T+b.B)/2:gate.Y;
                int side=GateSide(b,x,y);
                bool hasSideWorkplaces=workplaces.Any(p=>side==0?p.X<b.L:side==1?p.X>b.R:side==2?p.Y<b.T:p.Y>b.B);
                bool clear=!hasSideWorkplaces && Sites.All(g=>g==gate || !GateMapper(g.Mapper) || Distance(g.X,g.Y,x,y)>=16) &&
                    GateSiteValid(b,survey,x,y,true);
                for(int n=4;clear && n<=10;n++)if(!survey.Open(x+n*nx,y+n*ny))clear=false;
                if(clear && Approaches(b,survey,Key(x-3*nx,y-3*ny),new HashSet<int>(),true)) {
                    gate.X=x;gate.Y=y;
                    if(oldX!=x || oldY!=y) {
                        walls.RemoveAll(w=>w.X==x && w.Y==y);
                        if(!NaturalBarrier(survey.Tile(oldX,oldY)))walls.Add(new Site{X=oldX,Y=oldY,Mapper=25});
                    }
                }
            }
            for(int n=-12;n<=12;n++) {
                int rx=gate.X+n*nx,ry=gate.Y+n*ny;
                if(n<-7) {
                    if(Keeps.Any(k=>Distance(rx,ry,k.X+3,k.Y+3)<=12))continue;
                    Reserve(rx,ry,1);
                    continue;
                }
                Reserve(rx,ry,3);
            }
        }
        // Gate exits remain independent roads; small sites may retain one useful exit.
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper)).ToArray()) {
            bool vertical=gate.Mapper==145;
            foreach(int side in new[]{-1,1})foreach(int distance in new[]{10,13,16}) {
                int x=gate.X+(vertical?0:side*distance),y=gate.Y+(vertical?side*distance:0);
                if(AddLayerTower(x,y,110,survey,previous))break;
            }
        }
        for(int side=0;side<4;side++) {
            if(Sites.Any(p=>GateMapper(p.Mapper) && GateSide(b,p.X,p.Y)==side))continue;
            int x=side==0?b.L:side==1?b.R:(b.L+b.R)/2;
            int y=side==2?b.T:side==3?b.B:(b.T+b.B)/2;
            foreach(int offset in new[]{0,-4,4,-8,8})if(AddLayerTower(x+(side<2?0:offset),y+(side<2?offset:0),110,survey,previous))break;
        }
        foreach(int sx in new[]{-1,1})foreach(int sy in new[]{-1,1})foreach(int inset in new[]{6,10,14}) {
            int x=sx<0?b.L+inset:b.R-inset,y=sy<0?b.T+inset:b.B-inset;
            if(AddLayerTower(x,y,113,survey,previous))break;
        }
        Sites.AddRange(walls.Where(w=>!Sites.Any(p=>p.X==w.X && p.Y==w.Y && (p.Mapper==25 || GateMapper(p.Mapper)))));
        DeduplicateSites();
        foreach(var site in Sites)Reserve(site.X,site.Y,3);
        PopulateFlushMoatBelt();
    }
    public bool AddSurplusLookout(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,
        IEnumerable<CapacitySite> reservedCapacity=null,IEnumerable<TeamEnclosure> innerRings=null) {
        var survey=new Survey(read,buildings,Keeps);var routes=GroundRoutes(buildings,read);
        var rings=innerRings==null ? new List<TeamEnclosure>() : innerRings.Where(r=>r!=null).ToList();
        var baseline=CaptureBypassBaseline(rings,buildings,read);
        var walls=Sites.Where(p=>p.Mapper==25 && !p.TowerAccess).ToList();
        var wallSet=new HashSet<Site>(walls);
        Func<bool> validate=()=>ValidateBypassResult(rings,buildings,read,baseline);
        foreach(var wall in walls.OrderByDescending(w=>Sites.Where(p=>p.Mapper==110 || p.Mapper==113).Select(p=>Distance(p.X,p.Y,w.X,w.Y)).DefaultIfEmpty(999).Min())) {
            int dx=wall.X==boundary.L?1:wall.X==boundary.R?-1:0,dy=wall.Y==boundary.T?1:wall.Y==boundary.B?-1:0;
            if(Math.Abs(dx)+Math.Abs(dy)!=1)continue;
            int x=wall.X+6*dx,y=wall.Y+6*dy;
            if((reservedCapacity ?? Enumerable.Empty<CapacitySite>()).Any(p=>Distance(p.X+2,p.Y+2,x,y)<9) || Sites.Any(p=>(p.Mapper==110 || p.Mapper==113) && Distance(p.X,p.Y,x,y)<18) || !routes.Contains(Key(x,y)))continue;
            Sites.RemoveAll(p=>wallSet.Contains(p));
            bool added=AddLayerTower(x,y,110,survey,null,rings,validate,walls);
            Sites.AddRange(walls);
            DeduplicateSites();
            if(added)return true;
        }
        return false;
    }
    private static bool GateMapper(int mapper) {return mapper==144 || mapper==145 || mapper==LargeGateNSMapper || mapper==LargeGateEWMapper;}
    private bool AddLayerTower(int x,int y,int mapper,Survey survey,TeamEnclosure previous=null,
        IEnumerable<TeamEnclosure> innerRings=null,Func<bool> validate=null,List<Site> deferredWalls=null) {
        if(mapper==110) {x+=x==boundary.L?-3:x==boundary.R?3:0;y+=y==boundary.T?-3:y==boundary.B?3:0;}
        int radius=mapper==113?3:2;
        if(ResourceFootprintNear(survey.Tile,x,y) || !survey.Footprint(x,y,radius) || Sites.Any(p=>Distance(p.X,p.Y,x,y)<(GateMapper(p.Mapper)?9:8)))return false;
        Func<int,int,bool> blocksInner=(px,py)=>
            previous!=null && previous.BlocksGateOutlet(px,py,true) ||
            innerRings!=null && innerRings.Any(r=>r!=null && r.BlocksGateOutlet(px,py,true));
        if(previous!=null || innerRings!=null) {
            for(int dx=-radius;dx<=radius;dx++)for(int dy=-radius;dy<=radius;dy++)
                if(blocksInner(x+dx,y+dy))return false;
        }
        var deferredSet=deferredWalls==null ? null : new HashSet<Site>(deferredWalls);
        var post=new Site{X=x,Y=y,Mapper=mapper};Sites.Add(post);
        foreach(int direction in Neighbours) {
            int dx=Math.Abs(direction)==Width?Math.Sign(direction):0,dy=dx==0?direction:0;
            int edge=mapper==113?(dx<0 || dy<0?4:3):2;
            bool clear=true;
            for(int i=edge;i<=edge+7;i++) {
                int px=x+i*dx,py=y+i*dy;
                if(!ContainsInterior(px,py,-1) || !survey.Open(px,py) || Sites.Any(p=>p!=post && Distance(p.X,p.Y,px,py)<4) ||
                    blocksInner(px,py)) {clear=false;break;}
            }
            if(!clear)continue;
            var accessWall=new Site{X=x+edge*dx,Y=y+edge*dy,Mapper=25,TowerAccess=true,ForTower=post};
            var stair=new Site{X=x+(edge+1)*dx,Y=y+(edge+1)*dy,EndX=x+(edge+6)*dx,EndY=y+(edge+6)*dy,Mapper=27,ForTower=post};
            Sites.Add(accessWall);
            Sites.Add(stair);
            if(validate!=null) {
                if(deferredWalls!=null)Sites.AddRange(deferredWalls);
                bool ok=validate();
                if(deferredSet!=null)Sites.RemoveAll(p=>deferredSet.Contains(p));
                if(!ok) {
                    Sites.Remove(accessWall);
                    Sites.Remove(stair);
                    continue;
                }
            }
            Reserve(x,y,radius);
            for(int i=edge;i<=edge+7;i++)Reserve(x+i*dx,y+i*dy,1);
            return true;
        }
        Sites.Remove(post);return false;
    }
    public List<CapacitySite> Capacity(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,int tier) {
        var result=new List<CapacitySite>();
        if(tier==1 && Ring1Info!=null && Ring1Info.CorePads.Count>0) {
            foreach(var pad in Ring1Info.CorePads)
                result.Add(new CapacitySite{Purpose=pad.Purpose,X=pad.X,Y=pad.Y,Size=pad.Size,TopLeftX=pad.TopLeftX,TopLeftY=pad.TopLeftY});
            if(Ring1Info.ReservedStockpile2!=null)
                result.Add(new CapacitySite{Purpose="stockpile",X=Ring1Info.ReservedStockpile2.X,Y=Ring1Info.ReservedStockpile2.Y,Size=Ring1Info.ReservedStockpile2.Size,TopLeftX=Ring1Info.ReservedStockpile2.TopLeftX,TopLeftY=Ring1Info.ReservedStockpile2.TopLeftY});
            return result;
        }
        if(tier==2 && Ring2Info!=null && Ring2Info.ManufacturingPads.Count>0) {
            foreach(var pad in Ring2Info.ManufacturingPads)
                result.Add(new CapacitySite{Purpose=pad.Purpose,X=pad.X,Y=pad.Y,Size=pad.Size,TopLeftX=pad.TopLeftX,TopLeftY=pad.TopLeftY});
            return result;
        }
        if(tier==3 && Ring3Info!=null && Ring3Info.OverflowPads.Count>0) {
            foreach(var pad in Ring3Info.OverflowPads)
                result.Add(new CapacitySite{Purpose=pad.Purpose,X=pad.X,Y=pad.Y,Size=pad.Size,TopLeftX=pad.TopLeftX,TopLeftY=pad.TopLeftY});
            return result;
        }
        HashSet<int> stockpileReserve=null;
        if(tier==1) {
            stockpileReserve=new HashSet<int>();
            foreach(int owner in Keeps.Select(k=>k.Owner).Distinct().OrderBy(o=>o)) {
                var ownerPiles=buildings.Where(b=>b.Owner==owner && b.Type==CastleServicePolicy.StockpileType).ToList();
                if(ownerPiles.Count==0)continue;
                var ownerKeep=Keeps.FirstOrDefault(k=>k.Owner==owner);
                Func<int,int,bool> regionOk=(px,py)=>ContainsInterior(px,py,3) &&
                    (ownerKeep==null || !buildings.Any(other=>other.Owner!=owner && other.Type>=40 && other.Type<=44 &&
                        Distance(other.X,other.Y,px,py)<Distance(ownerKeep.X,ownerKeep.Y,px,py)));
                stockpileReserve.UnionWith(CastleServicePolicy.ReservedStockpileExpansionTiles(
                    ownerPiles,read,(px,py)=>Reserved(px,py),regionOk));
            }
        }
        var standingFarms=buildings.Where(b=>b.Id>0 && FarmPlotWidth(b.Type)>0).ToList();
        // Six-tile footprints, a full traversable tile between footprints, and
        // an extra aisle between each pair of columns / three rows.
        string[] core={"granary","armoury","barracks","market","stockpile","engineers"};
        for(int x=boundary.L+7;x+6<boundary.R-5;x+=8)for(int y=boundary.T+7;y+6<boundary.B-5;y+=8) {
            if(tier==2 && Keeps.Any(k=>Distance(x,y,k.X,k.Y)<25))continue;
            if(ResourceFootprintNear(read,x,y,9))continue;
            bool clear=true;
            for(int dx=-3;dx<=3 && clear;dx++)for(int dy=-3;dy<=3;dy++) {
                var t=read(x+dx,y+dy);
                if(Reserved(x+dx,y+dy) || stockpileReserve!=null && stockpileReserve.Contains(Key(x+dx,y+dy)) || t.path_connection_layer<=0 || t.structure_layer!=0 || Wall(t) || t.town_iron>0 || t.town_stone_value>0 || t.town_oasis>0 || (t.logic_layer&(0x1000|FarmPlotFlag|SlopeFlag|MarshFlag|MapEdgeFlag|RockFlag|PlannedMoatFlag|WetMoatFlag))!=0 || standingFarms.Count>0 && OnStandingFarmFootprint(standingFarms,x+dx,y+dy)) {clear=false;break;}
            }
            if(clear && Keeps.All(k=>Distance(x,y,k.X+3,k.Y+3)>9))result.Add(new CapacitySite{X=x,Y=y,Size=6,Purpose=tier==1?(result.Count<core.Length?core[result.Count]:"core reserve"):"manufacturing"});
        }
        return result;
    }
    public sealed class GroundSeed {
        public int KeepId,Owner,X,Y,ViaId,ViaType,ViaX,ViaY;
        public bool Reached;
    }
    public sealed class GroundRouteSurvey {
        public HashSet<int> Cells=new HashSet<int>();
        public List<GroundSeed> Seeds=new List<GroundSeed>();
        public int SeedX=-1,SeedY=-1,Components;
        public bool AllKeepsConnected;
        public string Reason;
    }
    private static bool GroundLink(int x,int y,int nx,int ny,E.LogicDebugInfo from,E.LogicDebugInfo to,bool requireObserved=false) {
        int outward=nx>x?4:nx<x?64:ny>y?16:1,inward=nx>x?64:nx<x?4:ny>y?1:16;
        return (from.path_linkage_layer==0 && !requireObserved || (from.path_linkage_layer&outward)!=0) &&
            (to.path_linkage_layer==0 && !requireObserved || (to.path_linkage_layer&inward)!=0);
    }
    public GroundRouteSurvey SurveyGroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates=null) {
        return SurveyGroundRoutes(buildings,read,closedGates,12,0);
    }
    public GroundRouteSurvey SurveyGroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,int margin) {
        return SurveyGroundRoutes(buildings,read,closedGates,margin,0);
    }
    public GroundRouteSurvey SurveyGroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,int margin,int requiredKeepId) {
        int pad=Math.Max(12,margin);
        var result=new GroundRouteSurvey();
        var closed=new HashSet<int>(closedGates ?? Enumerable.Empty<int>());
        // Gate passages and lowered friendly drawbridges bridge native components. A keep roof is a separate
        // surface, so neither its identity nor a positive connection is a seed.
        var gates=new HashSet<int>(buildings.Where(b=>Keeps.Any(k=>k.Owner==b.Owner) && Gate(b.Type) && !closed.Contains(b.Id)).Select(b=>b.Id));
        var drawbridges=new HashSet<int>(buildings.Where(b=>Keeps.Any(k=>k.Owner==b.Owner) && b.Type==DrawbridgeStructureType && !closed.Contains(b.Id)).Select(b=>b.Id));
        // The native peasant campground (55) can occupy the ground doorstep.
        // Its observed ground/path fields are required, not a generic building whitelist.
        var camps=new HashSet<int>(buildings.Where(b=>b.Type==55 && Keeps.Any(k=>k.Owner==b.Owner && Distance(b.X,b.Y,k.X+3,k.Y+3)<=12)).Select(b=>b.Id));
        Func<int,int,bool> walk=(x,y)=>{
            if(x<boundary.L-pad || x>boundary.R+pad || y<boundary.T-pad || y>boundary.B+pad || !GameWorld.ContainsCoordinate(x,y))return false;
            var t=read(x,y);return t.path_connection_layer>0 && (!Wall(t) || gates.Contains(t.structure_layer)) && (t.logic_layer&(0x4000|0x40000000))==0 && (t.structure_layer==0 || gates.Contains(t.structure_layer) || drawbridges.Contains(t.structure_layer) || camps.Contains(t.structure_layer) && t.height_layer==t.default_height_layer);
        };
        foreach(var keep in Keeps) {
            var actual=buildings.FirstOrDefault(b=>b.Id==keep.Id && b.Owner==keep.Owner && b.Type>=40 && b.Type<=44);
            if(actual==null)continue;
            var body=new HashSet<int>();
            for(int x=actual.X-2;x<=actual.X+12;x++)for(int y=actual.Y-2;y<=actual.Y+12;y++)
                if(GameWorld.ContainsCoordinate(x,y) && read(x,y).structure_layer==actual.Id)body.Add(Key(x,y));
            // Installed SDK: 71 KEEPDOOR_LEFT, 72 KEEPDOOR_RIGHT, 73 KEEPDOOR.
            // Require an observed footprint attached to this keep, and an actual
            // linked ground doorstep; the type/name alone proves no passability.
            var entries=new Dictionary<int,Building>();
            foreach(var b in buildings) {
                if(b.Owner==keep.Owner && b.Type>=71 && b.Type<=73 && Distance(b.X,b.Y,actual.X+3,actual.Y+3)<=10)
                    entries[b.Id]=b;
            }
            var attachedEntries=new HashSet<int>();
            foreach(int cell in body)foreach(int step in Neighbours) {
                int next=cell+step,nx=next/Width,ny=next%Width;
                if(Math.Abs(nx-cell/Width)+Math.Abs(ny-cell%Width)==1 && GameWorld.ContainsCoordinate(nx,ny)) {
                    int id=read(nx,ny).structure_layer;if(entries.ContainsKey(id))attachedEntries.Add(id);
                }
            }
            var seen=new HashSet<int>();
            for(int x=actual.X-3;x<=actual.X+13;x++)for(int y=actual.Y-3;y<=actual.Y+13;y++) {
                if(!GameWorld.ContainsCoordinate(x,y))continue;
                var via=read(x,y);Building entry;
                bool floor=body.Contains(Key(x,y)) && via.height_layer==via.default_height_layer;
                bool door=entries.TryGetValue(via.structure_layer,out entry) && attachedEntries.Contains(via.structure_layer);
                if((!floor && !door) || via.path_connection_layer<=0 || (via.logic_layer&(0x4000|0x40000000))!=0)continue;
                foreach(int step in Neighbours) {
                    int next=Key(x,y)+step,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || !ContainsInterior(nx,ny) || !walk(nx,ny))continue;
                    var ground=read(nx,ny);
                    if(ground.structure_layer!=0 && !camps.Contains(ground.structure_layer) || ground.height_layer!=ground.default_height_layer || !GroundLink(x,y,nx,ny,via,ground,true) || !seen.Add(next))continue;
                    result.Seeds.Add(new GroundSeed{KeepId=keep.Id,Owner=keep.Owner,X=nx,Y=ny,ViaId=via.structure_layer,ViaType=floor?actual.Type:entry.Type,ViaX=x,ViaY=y});
                }
            }
        }
        // Never union disconnected courtyards. Select a single component rooted
        // at physical keep ingress; when requiredKeepId > 0, restrict selection
        // to components rooted at that acting keep instead of an ally-only component.
        var examined=new HashSet<int>();int bestKeeps=-1,bestInterior=-1;
        foreach(var seed in result.Seeds) {
            if(requiredKeepId>0 && seed.KeepId!=requiredKeepId)continue;
            int start=Key(seed.X,seed.Y);if(examined.Contains(start))continue;
            var reached=new HashSet<int>{start};var queue=new Queue<int>();queue.Enqueue(start);
            while(queue.Count>0 && reached.Count<180000) {
                int cell=queue.Dequeue(),x=cell/Width,y=cell%Width;
                foreach(int step in Neighbours) {int next=cell+step,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || reached.Contains(next) || !walk(nx,ny))continue;
                    if(!GroundLink(x,y,nx,ny,read(x,y),read(nx,ny)))continue;
                    reached.Add(next);queue.Enqueue(next);
                }
            }
            examined.UnionWith(reached);result.Components++;
            if(requiredKeepId>0 && !result.Seeds.Any(s=>s.KeepId==requiredKeepId && reached.Contains(Key(s.X,s.Y))))continue;
            int keepCount=result.Seeds.Where(s=>reached.Contains(Key(s.X,s.Y))).Select(s=>s.KeepId).Distinct().Count();
            int interior=reached.Count(c=>ContainsInterior(c/Width,c%Width));
            if(keepCount>bestKeeps || keepCount==bestKeeps && interior>bestInterior) {result.Cells=reached;result.SeedX=seed.X;result.SeedY=seed.Y;bestKeeps=keepCount;bestInterior=interior;}
        }
        foreach(var seed in result.Seeds)seed.Reached=result.Cells.Contains(Key(seed.X,seed.Y));
        result.AllKeepsConnected=Keeps.Count>0 && Keeps.All(k=>result.Seeds.Any(s=>s.KeepId==k.Id && s.Reached));
        result.Reason=result.Seeds.Count==0?"no observed linked ground ingress at keep/KeepDoor footprints":!result.AllKeepsConnected?"participating keeps lack a shared observed ground ingress component":"observed keep ground ingress in one connected service component";
        return result;
    }
    public HashSet<int> GroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates=null) {
        return SurveyGroundRoutes(buildings,read,closedGates).Cells;
    }
    public bool CoreAccessReady(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> types,out string reason,int owner=0) {
        var survey=SurveyGroundRoutes(buildings,read);
        if(!survey.AllKeepsConnected) {reason=survey.Reason;return false;}
        return CoreAccessReady(buildings,read,survey.Cells,types,out reason,owner);
    }
    private bool CoreAccessReady(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,HashSet<int> routes,IEnumerable<int> types,out string reason,int owner=0) {
        bool outerRing=PlanStage>=2 || Ring2Info!=null || Ring3Info!=null || interiorDist!=null;
        foreach(int type in types) {
            bool found=false;
            foreach(var b in buildings.Where(b=>(owner==0?Keeps.Any(k=>k.Owner==b.Owner):b.Owner==owner) && b.Type==type &&
                (ContainsInterior(b.X,b.Y,2) || (outerRing && ContainsInterior(b.X,b.Y,-2))))) {
                bool insideStrict=true,anyInsideOrEdge=false,anyNearPerimeter=false,door=false,observed=false;
                for(int x=b.X-2;x<=b.X+12;x++)for(int y=b.Y-2;y<=b.Y+12;y++) {
                    if(!GameWorld.ContainsCoordinate(x,y) || read(x,y).structure_layer!=b.Id)continue;
                    observed=true;
                    if(!ContainsInterior(x,y))insideStrict=false;
                    if(ContainsInterior(x,y,0))anyInsideOrEdge=true;
                    if(ContainsInterior(x,y,-3))anyNearPerimeter=true;
                    foreach(int step in Neighbours)if(routes.Contains(Key(x,y)+step))door=true;
                }
                // Pre-existing protected facilities (e.g. Ring 1/pre-Ring-2 Engineers Guild type 24)
                // whose footprint straddles Ring 2's strict margin=1 border or sits immediately adjacent
                // to the perimeter while remaining reachable from keep via open routes must NOT mark a
                // sealed Ring 2 non-functional and deadlock Ring 3 progression.
                bool footprintOk=outerRing ? (insideStrict || anyInsideOrEdge || anyNearPerimeter) : insideStrict;
                if(footprintOk && observed && door) {found=true;break;}
            }
            if(!found) {reason="protected facility type "+type+" footprint or observed route missing";return false;}
        }
        reason="protected facilities have observed adjacent walking routes";return true;
    }
    private bool PhysicalContour(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var survey=new Survey(read,buildings,Keeps,alliedOwners);
        int seedCount=HasDivider ? Keeps.Count : Math.Min(1,Keeps.Count);
        for(int ki=0;ki<seedCount;ki++) {
            var visited=new HashSet<int>();var q=new Queue<int>();
            int start=Key(Keeps[ki].X+3,Keeps[ki].Y+3);visited.Add(start);q.Enqueue(start);
            while(q.Count>0 && visited.Count<180000) {
                int cell=q.Dequeue(),x=cell/Width,y=cell%Width;
                if(x<boundary.L-36 || x>boundary.R+36 || y<boundary.T-36 || y>boundary.B+36)return false;
                foreach(int step in Neighbours) {
                    int next=cell+step,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || !GameWorld.ContainsCoordinate(nx,ny) || visited.Contains(next))continue;
                    var t=read(nx,ny);if(NaturalBarrier(t) || survey.Friendly(t))continue;
                    visited.Add(next);q.Enqueue(next);
                }
            }
            if(q.Count!=0)return false;
        }
        return true;
    }
    public bool LayerSealed(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {return IsClosed(buildings,read) && PhysicalContour(buildings,read);}
    public bool LayerFunctional(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,out string reason) {
        if(!LayerSealed(buildings,read)) {reason="continuous first course has a physical breach";return false;}
        var survey=SurveyGroundRoutes(buildings,read,closedGates);var routes=survey.Cells;
        if(!survey.AllKeepsConnected) {reason=survey.Reason;return false;}
        bool exit=false;
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper) && !p.DividerSite)) {int dx,dy;GateDirection(gate,out dx,out dy);if(routes.Contains(Key(gate.X+7*dx,gate.Y+7*dy)))exit=true;}
        if(!exit) {reason="no usable gate/service route outside";return false;}
        foreach(var type in new[]{19,11,9,26,10,24})if(buildings.Any(b=>Keeps.Any(k=>k.Owner==b.Owner) && b.Type==type && ContainsInterior(b.X,b.Y,2))) {
            string detail;if(!CoreAccessReady(buildings,read,routes,new[]{type},out detail)) {reason=detail;return false;}
        }
        reason="first course sealed and service routes usable; optional defenses may remain partial";return true;
    }
    public bool LayerAccessReady(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,out string reason) {
        if(!LayerSealed(buildings,read)) {reason="continuous enclosure has a physical gap";return false;}
        var survey=SurveyGroundRoutes(buildings,read,closedGates);var routes=survey.Cells;
        if(!survey.AllKeepsConnected) {reason=survey.Reason;return false;}
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper) && !p.DividerSite)) {
            int dx,dy;GateDirection(gate,out dx,out dy);
            if(!routes.Contains(Key(gate.X+dx*7,gate.Y+dy*7))) {reason="gate has no observed dry route outside";return false;}
        }
        foreach(var stair in Sites.Where(p=>p.Mapper==27)) {
            var post=stair.ForTower;
            if(post==null)continue;
            var tower=buildings.FirstOrDefault(b=>Keeps.Any(k=>k.Owner==b.Owner) && b.Type==74+post.Mapper-110 && Distance(b.X,b.Y,post.X,post.Y)<=3);
            if(tower==null || !Stair(read(stair.X,stair.Y)) || !routes.Contains(Key(stair.EndX,stair.EndY))) {reason="tower or physical stair/landing missing";return false;}
        }
        reason="sealed with observed ground access";return true;
    }

    public bool TryShiftBlockedGate(int gateX,int gateY,int mapper,IList<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> tileBlocked,out int newX,out int newY) {
        newX=gateX; newY=gateY;
        if(!GateMapper(mapper) || buildings==null || read==null)return false;
        var gate=Sites.FirstOrDefault(s=>s.Mapper==mapper && s.X==gateX && s.Y==gateY);
        if(gate==null || gate.DividerSite || interiorDist!=null || !IsOnBoundaryOutline(gateX,gateY))return false;
        var b=boundary;
        int side=GateSide(b,gateX,gateY);
        if(side<0)return false;
        var survey=new Survey(read,buildings,Keeps);
        var line=b.Outline().ToArray();
        var cands=new List<int>();
        foreach(int p in line) {
            int cx=p/Width,cy=p%Width;
            if(cx==gateX && cy==gateY)continue;
            int candSide=GateSide(b,cx,cy);
            if(candSide<0)continue;
            if(tileBlocked!=null && tileBlocked(cx,cy))continue;
            if(!GateSiteValid(b,survey,cx,cy,true))continue;
            if(Sites.Any(s=>s!=gate && GateMapper(s.Mapper) && Distance(cx,cy,s.X,s.Y)<12))continue;
            if(Sites.Any(s=>(s.Mapper==110 || s.Mapper==113 || s.Mapper==RoundTowerMapper) && Distance(cx,cy,s.X,s.Y)<8))continue;
            int nx=cx==b.L?-1:cx==b.R?1:0,ny=cy==b.T?-1:cy==b.B?1:0;
            int px=-ny,py=nx;
            bool hitsCore=false;
            if(Ring1Info!=null) {
                for(int fwd=-5;fwd<=10 && !hitsCore;fwd++)for(int lat=-2;lat<=2;lat++) {
                    int ax=cx+nx*fwd+px*lat,ay=cy+ny*fwd+py*lat;
                    if(GameWorld.ContainsCoordinate(ax,ay) && Ring1Info.CorePadTiles.Contains(Key(ax,ay))) {hitsCore=true;break;}
                }
            }
            if(hitsCore)continue;
            cands.Add(p);
        }
        var ordered=cands
            .OrderBy(p=>GateSide(b,p/Width,p%Width)==side ? 0 : 1)
            .ThenBy(p=>Distance(p/Width,p%Width,gateX,gateY))
            .ThenBy(p=>p/Width).ThenBy(p=>p%Width).ToList();
        var disconnected=new HashSet<int>();
        foreach(int p in ordered) {
            int cx=p/Width,cy=p%Width;
            int nx=cx==b.L?-1:cx==b.R?1:0,ny=cy==b.T?-1:cy==b.B?1:0;
            int inside=Key(cx-3*nx,cy-3*ny);
            if(disconnected.Contains(inside))continue;
            var savedRes=new HashSet<int>(reserved);
            if(!Approaches(b,survey,inside,disconnected,true)) {
                reserved.Clear(); reserved.UnionWith(savedRes);
                continue;
            }
            int oldX=gate.X,oldY=gate.Y;
            int oldNx=oldX==b.L?-1:oldX==b.R?1:0,oldNy=oldY==b.T?-1:oldY==b.B?1:0;
            int oldPx=-oldNy,oldPy=oldNx;
            int newMapper=(nx!=0) ? 145 : 144;
            gate.X=cx; gate.Y=cy; gate.Mapper=newMapper;
            if(gate.OutX!=0 || gate.OutY!=0) { gate.OutX=nx; gate.OutY=ny; }
            // Remove plain walls overlapping the new 5x5 gate aperture.
            Sites.RemoveAll(s=>s.Mapper==25 && !s.TowerAccess && Math.Abs(s.X-cx)<=2 && Math.Abs(s.Y-cy)<=2);
            // Restore plain outline walls across the vacated old gate aperture.
            for(int lat=-2;lat<=2;lat++) {
                int wx=oldX+oldPx*lat,wy=oldY+oldPy*lat;
                if(!IsOnBoundaryOutline(wx,wy))continue;
                if(NaturalBarrier(survey.Tile(wx,wy)))continue;
                var existingWall=Sites.FirstOrDefault(s=>s.Mapper==25 && s.X==wx && s.Y==wy);
                if(existingWall!=null) {
                    existingWall.TowerAccess=false;
                    existingWall.ForTower=null;
                    existingWall.DividerSite=false;
                } else if(!Sites.Any(s=>s.X==wx && s.Y==wy)) {
                    Sites.Add(new Site{X=wx,Y=wy,Mapper=25});
                }
            }
            DeduplicateSites();
            int px=-ny,py=nx;
            for(int fwd=-5;fwd<=10;fwd++)for(int lat=-2;lat<=2;lat++) {
                int ax=cx+nx*fwd+px*lat,ay=cy+ny*fwd+py*lat;
                if(GameWorld.ContainsCoordinate(ax,ay)) {
                    int ak=Key(ax,ay);
                    if(Ring1Info!=null)Ring1Info.GateApronTiles.Add(ak);
                    reserved.Add(ak);
                }
            }
            PopulateFlushMoatBelt();
            newX=cx; newY=cy;
            return true;
        }
        return false;
    }
}
}
