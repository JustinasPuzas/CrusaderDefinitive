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
    private sealed class MoatCell {public int X,Y,Attempts,MarkAttempts,Next,RingTier,OutX,OutY;public bool Completed;}
    private sealed class MoatFrontage
    {
        public int X,Y,AlongX,AlongY,OutX,OutY,RingTier;
        public bool Wet;
    }
    private sealed class RingDrawbridgeTarget
    {
        public TeamEnclosure Ring;
        public TeamEnclosure.Site GateSite;
        public Building StandingGate,StandingBridge;
        public int RingTier,GateX,GateY,OutX,OutY,BridgeX,BridgeY;
        public bool Failed;
    }
    private readonly List<MoatCell> frontierMoat=new List<MoatCell>();
    private readonly HashSet<uint> frontierDiggers=new HashSet<uint>();
    private readonly Dictionary<int,int> moatRejectedUntil=new Dictionary<int,int>();
    private Dictionary<int,int> drawbridgeAttempts;
    private Dictionary<int,int> drawbridgeRetryUntil;
    private HashSet<int> drawbridgeFailedSites;
    private bool frontierLushSurveyValid;
    private bool frontierLushSurveyIsLush;
    private int frontierLushSurveyKeepKey;
    private Func<int,int,E.LogicDebugInfo> frontierLushSurveyReader;
    private HashSet<int> frontierFallbackLushFarms;
    private Func<int,int,E.LogicDebugInfo> moatTerrain=Terrain;
    private MoatCell markingMoat;
    private int moatMarkPhase,nextMoatSurvey,nextMoatOrder,moatCompleted,nextMoatDiagnostic,moatWetTiles;

    private Dictionary<int,int> DrawbridgeAttempts {get {return drawbridgeAttempts ?? (drawbridgeAttempts=new Dictionary<int,int>());}}
    private Dictionary<int,int> DrawbridgeRetryUntil {get {return drawbridgeRetryUntil ?? (drawbridgeRetryUntil=new Dictionary<int,int>());}}
    private HashSet<int> DrawbridgeFailedSites {get {return drawbridgeFailedSites ?? (drawbridgeFailedSites=new HashSet<int>());}}

    private bool FrontierMoatReserved(Soldier unit) {return frontierDiggers.Contains(unit.Serial);}
    private bool FrontierMoatGroundReserved(int x,int y)
    {return frontierMoat.Any(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4 && Math.Max(Math.Abs(p.X-x),Math.Abs(p.Y-y))<=3);}

    private List<TeamEnclosure> MoatAllRings()
    {
        var rings=new List<TeamEnclosure>();
        if(previousPerimeters!=null) {
            for(int i=0;i<previousPerimeters.Count;i++) {
                var r=previousPerimeters[i];
                if(r!=null && !rings.Contains(r))rings.Add(r);
            }
        }
        if(shared!=null && !rings.Contains(shared))rings.Add(shared);
        return rings;
    }

    private int MoatRingTier(TeamEnclosure ring)
    {
        if(ring==null)return ringStage>0 ? ringStage : 1;
        if(ring.PlanStage>=1)return ring.PlanStage;
        if(ring==Ring3Layer)return 3;
        if(ring==Ring2Layer)return 2;
        if(ring==InnerLayer)return 1;
        return ringStage>0 ? ringStage : 1;
    }

    private bool MoatFriendlyOwner(int owner)
    {
        return owner==seat || (alliedLords!=null && alliedLords.Contains(owner));
    }

    private void EnsureLushFallbackSurvey(Func<int,int,E.LogicDebugInfo> read)
    {
        var reader=read ?? moatTerrain ?? layerTerrain ?? Terrain;
        if(home==null || reader==null)return;
        int keepKey=home.X*GameWorld.NativeWidth+home.Y;
        if(frontierLushSurveyValid && frontierLushSurveyKeepKey==keepKey && ReferenceEquals(frontierLushSurveyReader,reader))
            return;
        var keeps=new List<Building>{home};
        if(shared!=null && shared.Keeps!=null && shared.Keeps.Count>1)keeps=shared.Keeps;
        frontierLushSurveyKeepKey=keepKey;
        frontierLushSurveyReader=reader;
        frontierLushSurveyIsLush=TeamEnclosure.SurveyLushEstate(keeps,reader,95,2);
        if(frontierLushSurveyIsLush) {
            var forbid=new HashSet<int>();
            int w=GameWorld.NativeWidth;
            for(int dx=-1;dx<=8;dx++)for(int dy=-1;dy<=8;dy++)
                if(GameWorld.ContainsCoordinate(home.X+dx,home.Y+dy))forbid.Add((home.X+dx)*w+(home.Y+dy));
            foreach(var ring in MoatAllRings()) {
                if(ring.Ring1Info!=null) {
                    forbid.UnionWith(ring.Ring1Info.CorePadTiles);
                    forbid.UnionWith(ring.Ring1Info.GateApronTiles);
                    forbid.UnionWith(ring.Ring1Info.StairAisleTiles);
                }
                if(ring.Ring2Info!=null) {
                    forbid.UnionWith(ring.Ring2Info.ManufacturingPadTiles);
                    forbid.UnionWith(ring.Ring2Info.DryCorridorTiles);
                    forbid.UnionWith(ring.Ring2Info.GateApronTiles);
                    forbid.UnionWith(ring.Ring2Info.StairAisleTiles);
                }
                if(ring.Ring3Info!=null) {
                    forbid.UnionWith(ring.Ring3Info.OverflowPadTiles);
                    forbid.UnionWith(ring.Ring3Info.DryCorridorTiles);
                    forbid.UnionWith(ring.Ring3Info.GateApronTiles);
                    forbid.UnionWith(ring.Ring3Info.StairAisleTiles);
                }
                if(ring.BeltInfo!=null)forbid.UnionWith(ring.BeltInfo.MasonryTiles);
                foreach(var s in ring.Sites)
                    for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
                        if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))forbid.Add((s.X+dx)*w+(s.Y+dy));
            }
            if(InnerLayer!=null) {
                for(int ix=Math.Max(0,home.X-45);ix<=Math.Min(w-1,home.X+45);ix++)
                    for(int iy=Math.Max(0,home.Y-45);iy<=Math.Min(w-1,home.Y+45);iy++)
                        if(InnerLayer.ContainsInterior(ix,iy,0))forbid.Add(ix*w+iy);
            }
            frontierFallbackLushFarms=TeamEnclosure.ReserveLushFarmTilesFromSurvey(keeps,reader,forbid,null,85,TeamEnclosure.LushInnerFarmReserveTarget);
        } else {
            frontierFallbackLushFarms=null;
        }
        frontierLushSurveyValid=true;
    }

    // Adaptive Lush-Map Protection (Owner Decision 5A):
    //   - Dry maps (< 35% oasis): preserve ALL rare oasis grass tiles from moats and wall widening.
    //   - Lush maps (>= 35% oasis): reserve 240 fertile farm tiles (InnerFarmReserve) disjoint from pads,
    //     lanes, stairs, walls, minerals, and moats, while allowing grass masonry and moats elsewhere!
    private bool IsFrontierLushMap(Func<int,int,E.LogicDebugInfo> read=null,List<Building> buildings=null)
    {
        var rings=MoatAllRings();
        bool hasSurveyedBlueprint=false;
        for(int i=rings.Count-1;i>=0;i--) {
            var r=rings[i];
            if(r.IsLushMap)return true;
            if(r.Ring1Info!=null || r.Ring2Info!=null || r.Ring3Info!=null)hasSurveyedBlueprint=true;
        }
        if(hasSurveyedBlueprint)return false;
        EnsureLushFallbackSurvey(read);
        return frontierLushSurveyIsLush;
    }

    private HashSet<int> ActiveLushFarmReserve(Func<int,int,E.LogicDebugInfo> read=null,List<Building> buildings=null)
    {
        var rings=MoatAllRings();
        for(int i=rings.Count-1;i>=0;i--) {
            var r=rings[i];
            if(r.IsLushMap && r.InnerFarmReserve.Count>0)return r.InnerFarmReserve;
        }
        if(!IsFrontierLushMap(read,buildings))return null;
        EnsureLushFallbackSurvey(read);
        return frontierFallbackLushFarms;
    }

    private bool IsLushFarmReserved(int x,int y,Func<int,int,E.LogicDebugInfo> read=null,List<Building> buildings=null)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var reserve=ActiveLushFarmReserve(read,buildings);
        return reserve!=null && reserve.Contains(x*GameWorld.NativeWidth+y);
    }

    private bool IsOasisTileAllowedForDefense(int x,int y,E.LogicDebugInfo tile,Func<int,int,E.LogicDebugInfo> read=null,List<Building> buildings=null)
    {
        if((tile.logic_layer & TeamEnclosure.FarmPlotFlag)!=0)return false;
        if(buildings!=null && TeamEnclosure.OnStandingFarmFootprint(buildings,x,y))return false;
        if(tile.town_oasis<=0)return true;
        if(!IsFrontierLushMap(read,buildings))return false;
        return !IsLushFarmReserved(x,y,read,buildings);
    }

    private bool TryGetRingGateDrawbridgeCursor(TeamEnclosure ring,TeamEnclosure.Site gateSite,
        out int bridgeX,out int bridgeY,out int outX,out int outY)
    {
        bridgeX=0; bridgeY=0; outX=0; outY=0;
        if(ring==null || gateSite==null || !IsStoneGateMapper(gateSite.Mapper) || gateSite.DividerSite)return false;
        // Ring 1 crossings ALWAYS stay dry; Ring 2/3 outer non-divider gates attach DRAWBRIDGE=105.
        if(MoatRingTier(ring)<=1)return false;
        ring.GateDirection(gateSite,out outX,out outY);
        return TeamEnclosure.TryComputeDrawbridgeCursor(gateSite.X,gateSite.Y,gateSite.Mapper,outX,outY,out bridgeX,out bridgeY);
    }

    private Building FindStandingDrawbridgeAt(int bridgeX,int bridgeY,List<Building> buildings)
    {
        if(buildings==null)return null;
        for(int i=0;i<buildings.Count;i++) {
            var b=buildings[i];
            if(b==null || b.Type!=Drawbridge || !MoatFriendlyOwner(b.Owner))continue;
            if(SupportDistance(b.X+TeamEnclosure.DrawbridgeFootprintHalf,b.Y+TeamEnclosure.DrawbridgeFootprintHalf,bridgeX,bridgeY)<=2 ||
                SupportDistance(b.X,b.Y,bridgeX,bridgeY)<=TeamEnclosure.DrawbridgeFootprintHalf+1)
                return b;
        }
        return null;
    }

    private List<RingDrawbridgeTarget> CollectRingDrawbridgeTargets(List<Building> buildings)
    {
        var result=new List<RingDrawbridgeTarget>();
        var rings=MoatAllRings();
        var seen=new HashSet<int>();
        int w=GameWorld.NativeWidth;
        for(int ri=rings.Count-1;ri>=0;ri--) {
            var ring=rings[ri];
            int tier=MoatRingTier(ring);
            if(tier<=1 || ring.Sites==null)continue;
            for(int si=0;si<ring.Sites.Count;si++) {
                var gs=ring.Sites[si];
                int dbX,dbY,ox,oy;
                if(!TryGetRingGateDrawbridgeCursor(ring,gs,out dbX,out dbY,out ox,out oy))continue;
                int key=dbX*w+dbY;
                if(!seen.Add(key))continue;
                var standingGate=FindStandingGateForSite(gs,buildings);
                var standingBridge=FindStandingDrawbridgeAt(dbX,dbY,buildings);
                result.Add(new RingDrawbridgeTarget {
                    Ring=ring, GateSite=gs, StandingGate=standingGate, StandingBridge=standingBridge,
                    RingTier=tier, GateX=gs.X, GateY=gs.Y, OutX=ox, OutY=oy, BridgeX=dbX, BridgeY=dbY,
                    Failed=standingBridge==null && DrawbridgeFailedSites.Contains(key)
                });
            }
        }
        result.Sort((a,b)=>{
            int c=b.RingTier.CompareTo(a.RingTier);
            if(c!=0)return c;
            int da=enemy!=null ? SupportDistance(a.BridgeX,a.BridgeY,enemy.X,enemy.Y) : 0;
            int db=enemy!=null ? SupportDistance(b.BridgeX,b.BridgeY,enemy.X,enemy.Y) : 0;
            return CastlePlanScratch.DeterministicCompare(da,a.BridgeX,a.BridgeY,0,db,b.BridgeX,b.BridgeY,0);
        });
        return result;
    }

    private bool CanPlaceDrawbridgeAt(int bridgeX,int bridgeY,List<Building> buildings,HashSet<int> activeFarmReserve)
    {
        var read=moatTerrain ?? Terrain;
        int half=TeamEnclosure.DrawbridgeFootprintHalf;
        int w=GameWorld.NativeWidth;
        for(int dx=-half;dx<=half;dx++)for(int dy=-half;dy<=half;dy++) {
            int px=bridgeX+dx,py=bridgeY+dy;
            if(!GameWorld.ContainsCoordinate(px,py))return false;
            var t=read(px,py);
            if(t.path_connection_layer<=0 || t.structure_layer!=0 || TeamEnclosure.Wall(t) ||
                TeamEnclosure.NaturalBarrier(t) || t.town_iron>0 || t.town_stone_value>0 ||
                (t.logic_layer & (MoatFlag | PlannedMoatFlag | TeamEnclosure.FarmPlotFlag | TeamEnclosure.MarshFlag | TeamEnclosure.SlopeFlag))!=0)
                return false;
            if(buildings!=null && TeamEnclosure.OnStandingFarmFootprint(buildings,px,py))return false;
            if(activeFarmReserve!=null && activeFarmReserve.Contains(px*w+py))return false;
        }
        return true;
    }

    private bool TryPlacePendingDrawbridge(int tick,E.PlayStateReturnData* hud,List<Soldier> troops,
        List<Building> buildings,List<RingDrawbridgeTarget> targets,HashSet<int> activeFarmReserve)
    {
        if(hud==null || targets==null || targets.Count==0 || IsPeaceEcoBoom(hud) || OnlineBuildUp)return false;
        if(activeOrder!=null || drawing!=null || closeKeep>0 || markingMoat!=null || placementTick>0 || workshopOpened>0)return false;
        if(hud->resources[GoodWood]<TeamEnclosure.DrawbridgeWoodCost)return false;
        int w=GameWorld.NativeWidth;
        var attempts=DrawbridgeAttempts;
        var retries=DrawbridgeRetryUntil;
        var failed=DrawbridgeFailedSites;
        for(int i=0;i<targets.Count;i++) {
            var t=targets[i];
            if(t.StandingGate==null || t.StandingGate.Owner!=seat || t.StandingBridge!=null || t.Failed)continue;
            int key=t.BridgeX*w+t.BridgeY;
            int retryUntil;
            if(retries.TryGetValue(key,out retryUntil) && tick<retryUntil)continue;
            int prevAttempts;
            attempts.TryGetValue(key,out prevAttempts);
            if(prevAttempts>=3) {
                failed.Add(key);
                t.Failed=true;
                Log(tick,"Ring "+t.RingTier+" drawbridge refused "+prevAttempts+" times at "+t.BridgeX+","+t.BridgeY+"; retaining dry gate crossing.");
                continue;
            }
            if(!CanPlaceDrawbridgeAt(t.BridgeX,t.BridgeY,buildings,activeFarmReserve)) {
                if(prevAttempts>=1) {
                    failed.Add(key);
                    t.Failed=true;
                } else {
                    attempts[key]=prevAttempts+1;
                    retries[key]=tick+600;
                }
                continue;
            }
            if(IsBuildSiteContestedByClearance(tick,t.BridgeX,t.BridgeY,DrawbridgeMapper,Drawbridge,troops))continue;
            attempts[key]=prevAttempts+1;
            retries[key]=tick+240;
            LogEstateOrder(tick,hud,"drawbridge",DrawbridgeMapper,t.BridgeX,t.BridgeY,"Ring "+t.RingTier+" pre-dig gate crossing");
            playerOrders.PlaceMapTool(Enums.eMappers.MAPPER_DRAWBRIDGE,t.BridgeX,t.BridgeY);
            return true;
        }
        return false;
    }

    private static bool MoatBlockedByPendingDrawbridge(int mx,int my,List<RingDrawbridgeTarget> targets)
    {
        if(targets==null || targets.Count==0)return false;
        for(int i=0;i<targets.Count;i++) {
            var t=targets[i];
            if(t.StandingBridge!=null || t.Failed)continue;
            int gateGuard=TeamEnclosure.GateHalfExtent(t.GateSite.Mapper)+8;
            if(SupportDistance(mx,my,t.BridgeX,t.BridgeY)<=6 || SupportDistance(mx,my,t.GateX,t.GateY)<=gateGuard)
                return true;
        }
        return false;
    }

    private static bool IsOnStandingDrawbridgeFlank(int x,int y,List<RingDrawbridgeTarget> targets)
    {
        if(targets==null || targets.Count==0)return false;
        for(int i=0;i<targets.Count;i++) {
            var t=targets[i];
            if(t.StandingBridge==null)continue;
            int px=-t.OutY,py=t.OutX;
            int fwd=(x-t.GateX)*t.OutX+(y-t.GateY)*t.OutY;
            int lat=Math.Abs((x-t.GateX)*px+(y-t.GateY)*py);
            int half=TeamEnclosure.GateHalfExtent(t.GateSite.Mapper);
            // Drawbridge 5x5 occupies fwd in [half+1 .. half+5], lat in [-2..+2].
            // Flank strip lat == 3 (outside the 5x5 bridge footprint) may hold flush 3x3 moats (0-tile gap to bridge sides).
            if(fwd>=1 && fwd<=half+5 && lat==TeamEnclosure.DrawbridgeFootprintHalf+1)
                return true;
        }
        return false;
    }

    private static bool IsInStandingDrawbridgeProtectedZone(int x,int y,List<RingDrawbridgeTarget> targets)
    {
        if(targets==null || targets.Count==0)return false;
        for(int i=0;i<targets.Count;i++) {
            var t=targets[i];
            if(t.StandingBridge==null)continue;
            int half=TeamEnclosure.DrawbridgeFootprintHalf;
            if(Math.Abs(x-t.BridgeX)<=half && Math.Abs(y-t.BridgeY)<=half)return true;
            // Keep the 3-tile-wide outer landing directly past the lowered drawbridge dry!
            int px=-t.OutY,py=t.OutX;
            int fwd=(x-t.BridgeX)*t.OutX+(y-t.BridgeY)*t.OutY;
            int lat=Math.Abs((x-t.BridgeX)*px+(y-t.BridgeY)*py);
            if(fwd>=half+1 && fwd<=half+5 && lat<=half)return true;
        }
        return false;
    }

    private IEnumerable<Site> MoatMasonry()
    {
        return (curtain ?? new List<Site>()).Concat(frontierEarlyPost ?? new List<Site>())
            .Concat(shared==null ? Enumerable.Empty<Site>() : shared.Sites.Select(LocalSite))
            .Concat(reservedOuter==null ? Enumerable.Empty<Site>() : reservedOuter.Sites.Select(LocalSite))
            .Concat(resourceCurtain ?? new List<Site>()).Concat((previousPerimeters ?? Enumerable.Empty<TeamEnclosure>()).SelectMany(p=>p.Sites).Select(LocalSite));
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

    private bool MoatTileInAnyFlushBelt(int x,int y,List<TeamEnclosure> rings)
    {
        for(int i=0;i<rings.Count;i++)
            if(rings[i].IsFlushMoatBelt(x,y))return true;
        return false;
    }

    private bool SafeMoatCell(int x,int y,List<Building> buildings,List<Site> masonry)
    {
        var rings=MoatAllRings();
        var activeFarmReserve=ActiveLushFarmReserve(moatTerrain,buildings);
        var drawbridgeTargets=CollectRingDrawbridgeTargets(buildings);
        return SafeMoatCellCore(x,y,buildings,masonry,rings,activeFarmReserve,drawbridgeTargets);
    }

    private bool SafeMoatCellCore(int x,int y,List<Building> buildings,List<Site> masonry,
        List<TeamEnclosure> rings,HashSet<int> activeFarmReserve,List<RingDrawbridgeTarget> drawbridgeTargets)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || FrontierResourceReserved(x,y) || home==null || SupportDistance(x,y,home.X,home.Y)<12)return false;
        var read=moatTerrain ?? Terrain;
        var tile=read(x,y);
        // Native Crater Lake plateau height 130 refuses the player moat tool;
        // lower ground (dh < 130) is eligible and probed per-site at mark time.
        if(tile.default_height_layer>=130)return false;
        if(tile.structure_layer!=0 || TeamEnclosure.Wall(tile) || (tile.logic_layer&MoatFlag)!=0 ||
            tile.path_connection_layer<=0 || tile.town_iron>0 || tile.town_stone_value>0 ||
            (tile.logic_layer & (TeamEnclosure.NaturalBarrierMask | TeamEnclosure.SlopeFlag | TeamEnclosure.MarshFlag | TeamEnclosure.FordFlag | TeamEnclosure.FarmPlotFlag))!=0)
            return false;
        if(buildings!=null && TeamEnclosure.OnStandingFarmFootprint(buildings,x,y))return false;
        if(!IsOasisTileAllowedForDefense(x,y,tile,read,buildings))return false;
        int key=x*GameWorld.NativeWidth+y;
        if(activeFarmReserve!=null && activeFarmReserve.Contains(key))return false;
        if(IsInStandingDrawbridgeProtectedZone(x,y,drawbridgeTargets))return false;

        // Never dig inside Ring 1 interior or over any ring's single-owner masonry, pads, stairs,
        // divider exclusions, inter-keep corridors, or dry lanes; allow zero-gap flush moats outside any ring!
        if(InnerLayer!=null && InnerLayer.ContainsInterior(x,y,0))return false;
        if(reservedOuter!=null && reservedOuter.Reserved(x,y))return false;
        bool inAnyFlushBelt=MoatTileInAnyFlushBelt(x,y,rings);
        bool onBridgeFlank=IsOnStandingDrawbridgeFlank(x,y,drawbridgeTargets);
        for(int ri=0;ri<rings.Count;ri++) {
            var r=rings[ri];
            if(r.Keeps!=null) {
                for(int ki=0;ki<r.Keeps.Count;ki++)
                    if(SupportDistance(x,y,r.Keeps[ki].X,r.Keeps[ki].Y)<12)return false;
            }
            if(r.IsWallBeltMasonry(x,y) || r.IsDividerExclusion(x,y))return false;
            if(r.Ring1Info!=null) {
                if(r.Ring1Info.CorePadTiles.Contains(key) || r.Ring1Info.Stockpile2Tiles.Contains(key) ||
                    r.Ring1Info.GateApronTiles.Contains(key) || r.Ring1Info.StairAisleTiles.Contains(key))
                    return false;
            }
            if(r.Ring2Info!=null) {
                if(r.Ring2Info.ManufacturingPadTiles.Contains(key) || r.Ring2Info.StairAisleTiles.Contains(key))
                    return false;
                if(!onBridgeFlank && (r.Ring2Info.DryCorridorTiles.Contains(key) || r.Ring2Info.GateApronTiles.Contains(key)))
                    return false;
            }
            if(r.Ring3Info!=null) {
                if(r.Ring3Info.OverflowPadTiles.Contains(key) || r.Ring3Info.StairAisleTiles.Contains(key))
                    return false;
                if(!onBridgeFlank && (r.Ring3Info.DryCorridorTiles.Contains(key) || r.Ring3Info.GateApronTiles.Contains(key)))
                    return false;
            }
            if(r.UnionInfo!=null) {
                if(r.UnionInfo.InterKeepCorridorTiles.Contains(key) || r.UnionInfo.DividerExclusionTiles.Contains(key) ||
                    r.UnionInfo.DividerWallTiles.Contains(key) || r.UnionInfo.DividerGateApertureTiles.Contains(key))
                    return false;
            }
            if(r.Reserved(x,y) && !inAnyFlushBelt && !onBridgeFlank)return false;
        }

        foreach(var site in masonry) {
            if(CastleTowerMapper(site.Mapper)) {
                // Zero-gap flush moat: only exclude the tower's actual masonry footprint.
                if(InTowerFootprint(x,y,site.X,site.Y,site.Mapper))return false;
                continue;
            }
            if(IsStoneGateMapper(site.Mapper)) {
                var bridgeTarget=drawbridgeTargets.FirstOrDefault(t=>t.GateX==site.X && t.GateY==site.Y);
                if(bridgeTarget!=null && bridgeTarget.StandingBridge!=null) {
                    int half=GateFootprintHalf(site.Mapper);
                    if(Math.Abs(x-site.X)<=half && Math.Abs(y-site.Y)<=half)return false;
                    // Inside gate approach: protect interior apron behind gate; drawbridge handles exterior crossing.
                    int fwd=(x-site.X)*bridgeTarget.OutX+(y-site.Y)*bridgeTarget.OutY;
                    int lat=Math.Abs((x-site.X)*(-bridgeTarget.OutY)+(y-site.Y)*bridgeTarget.OutX);
                    if(fwd<=0 && fwd>=-5 && lat<=half)return false;
                    continue;
                }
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
            // Regular wall / crenel tile: allow flush moat directly adjacent (0-tile gap!), excluding only the wall itself.
            if(x==site.X && y==site.Y)return false;
        }

        if(buildings!=null) {
            foreach(var building in buildings) {
                if(building==null || !MoatFriendlyOwner(building.Owner))continue;
                if(TeamEnclosure.Tower(building.Type)) {
                    int span=building.Type==LookoutTower ? 2 : 5;
                    if(x>=building.X && x<=building.X+span && y>=building.Y && y<=building.Y+span)return false;
                    continue;
                }
                if(building.Type==Drawbridge) {
                    // Pre-dug drawbridge blocks moat on 5x5 bridge footprint (0/25 tiles touched).
                    if(x>=building.X && x<=building.X+4 && y>=building.Y && y<=building.Y+4)return false;
                    continue;
                }
                if(TeamEnclosure.Gate(building.Type)) {
                    int half=GateStructureHalf(building.Type);
                    int gcx=building.X+half,gcy=building.Y+half;
                    var bridgeTarget=drawbridgeTargets.FirstOrDefault(t=>t.StandingBridge!=null &&
                        (t.StandingGate!=null && t.StandingGate.Id==building.Id || SupportDistance(t.GateX,t.GateY,gcx,gcy)<=2));
                    if(bridgeTarget!=null) {
                        if(Math.Abs(x-gcx)<=half && Math.Abs(y-gcy)<=half)return false;
                        int fwd=(x-gcx)*bridgeTarget.OutX+(y-gcy)*bridgeTarget.OutY;
                        int lat=Math.Abs((x-gcx)*(-bridgeTarget.OutY)+(y-gcy)*bridgeTarget.OutX);
                        if(fwd<=0 && fwd>=-5 && lat<=half)return false;
                        continue;
                    }
                    if(SupportDistance(x,y,gcx,gcy)<=half+4)return false;
                    int dx=building.X-home.X,dy=building.Y-home.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
                    if(MoatLane(x,y,home.X,home.Y,building.X+dx*28/span,building.Y+dy*28/span,5))return false;
                    continue;
                }
                // Do not reject an exterior flush-moat tile solely because a non-gate/non-tower building stands
                // inside ANY walled enclosure on the opposite side of that ring's curtain (Ring 1, Ring 2, or Ring 3!).
                bool separatedByCurtain=false;
                for(int ri=0;ri<rings.Count;ri++) {
                    var r=rings[ri];
                    if(r.ContainsInterior(building.X,building.Y,0) && !r.ContainsInterior(x,y,0)) {
                        separatedByCurtain=true;
                        break;
                    }
                }
                if(separatedByCurtain)continue;
                if(SupportDistance(x,y,building.X,building.Y)<=8)return false;
                // Only apply direct home->building ray on open unenclosed ground; walled rings route
                // workers through gates, DryCorridorTiles, and MoatDryAccess BFS verification.
                if(rings.Count==0 && MoatLane(x,y,home.X+3,home.Y+3,building.X+3,building.Y+3,4))return false;
            }
        }

        // Do not replace a narrow land crossing next to an unmapped void, while allowing
        // 0-tile flush adjacency right beside standing friendly Towers, Gates, Walls, and Drawbridges!
        for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++) {
            int nx=x+dx,ny=y+dy;
            if(!GameWorld.ContainsCoordinate(nx,ny))return false;
            var near=read(nx,ny);
            if(near.path_connection_layer>0 || TeamEnclosure.Wall(near) ||
                TeamEnclosure.NaturalBarrier(near) || (near.logic_layer&MoatFlag)!=0)continue;
            if(near.structure_layer!=0 && buildings!=null &&
                buildings.Any(b=>b.Id==near.structure_layer && MoatFriendlyOwner(b.Owner) &&
                    (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type) || b.Type==Drawbridge)))
                continue;
            return false;
        }
        return true;
    }

    // The native zero-size player brush still marks an atomic three-by-three square (9/9 or nothing).
    private bool SafeMoatPatch(int x,int y,List<Building> buildings,List<Site> masonry,bool resuming=false)
    {
        var rings=MoatAllRings();
        var activeFarmReserve=ActiveLushFarmReserve(moatTerrain,buildings);
        var drawbridgeTargets=CollectRingDrawbridgeTargets(buildings);
        return SafeMoatPatchCore(x,y,buildings,masonry,rings,activeFarmReserve,drawbridgeTargets,resuming);
    }

    private bool SafeMoatPatchCore(int x,int y,List<Building> buildings,List<Site> masonry,
        List<TeamEnclosure> rings,HashSet<int> activeFarmReserve,List<RingDrawbridgeTarget> drawbridgeTargets,bool resuming=false)
    {
        var read=moatTerrain ?? Terrain;
        for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
            int tx=x+dx,ty=y+dy;
            if(!GameWorld.ContainsCoordinate(tx,ty))return false;
            var tile=read(tx,ty);
            if(!resuming && (tile.logic_layer&(MoatFlag|PlannedMoatFlag))!=0)return false;
            if((tile.logic_layer&MoatFlag)!=0)continue;
            if(!SafeMoatCellCore(tx,ty,buildings,masonry,rings,activeFarmReserve,drawbridgeTargets))return false;
        }
        return true;
    }

    private int MoatPatchWater(MoatCell patch)
    {
        var read=moatTerrain ?? Terrain;
        int wet=0;
        for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
            if(GameWorld.ContainsCoordinate(patch.X+dx,patch.Y+dy) && (read(patch.X+dx,patch.Y+dy).logic_layer&MoatFlag)!=0)wet++;
        return wet;
    }

    private bool MoatStandingWall(int x,int y)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=(moatTerrain ?? Terrain)(x,y);
        return TeamEnclosure.Wall(tile) && MoatFriendlyOwner(tile.wall_owner_layer+1);
    }

    private bool MoatStandingMasonry(int x,int y,List<Building> buildings)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        if(MoatStandingWall(x,y))return true;
        if(buildings==null)return false;
        var tile=(moatTerrain ?? Terrain)(x,y);
        if(tile.structure_layer!=0) {
            for(int i=0;i<buildings.Count;i++) {
                var b=buildings[i];
                if(b.Id==tile.structure_layer && MoatFriendlyOwner(b.Owner) && TeamEnclosure.Tower(b.Type))
                    return true;
            }
        }
        for(int i=0;i<buildings.Count;i++) {
            var b=buildings[i];
            if(!MoatFriendlyOwner(b.Owner) || !TeamEnclosure.Tower(b.Type))continue;
            int span=b.Type==LookoutTower ? 2 : 5;
            if(x>=b.X && x<=b.X+span && y>=b.Y && y<=b.Y+span)return true;
        }
        return false;
    }

    private TeamEnclosure MoatOwningRingForFace(int wallX,int wallY,int moatX,int moatY,List<TeamEnclosure> rings)
    {
        // Prefer the outermost ring whose outer face is at (wallX, wallY) with (moatX, moatY) strictly outside it!
        TeamEnclosure best=null;
        int bestTier=-1;
        for(int i=0;i<rings.Count;i++) {
            var r=rings[i];
            if(r.ContainsInterior(moatX,moatY,0))continue;
            bool onRing=r.ContainsInterior(wallX,wallY,-2) || r.IsWallBeltMasonry(wallX,wallY) ||
                r.IsOnBoundaryOutline(wallX,wallY) || r.IsFlushMoatBelt(moatX,moatY);
            if(!onRing)continue;
            int tier=MoatRingTier(r);
            if(tier>bestTier) { bestTier=tier; best=r; }
        }
        return best;
    }

    private MoatFrontage MoatWallFrontage(int x,int y)
    {
        return MoatWallFrontage(x,y,null);
    }

    private MoatFrontage MoatWallFrontage(int x,int y,List<Building> buildings)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || home==null)return null;
        if(InnerLayer!=null && InnerLayer.ContainsInterior(x,y,0))return null;
        var rings=MoatAllRings();
        // Zero-gap flush moat (b1cba4cf verified 0-tile adjacency): with LayerMoatDistance == 2,
        // the 3x3 moat brush [x-1..x+1, y-1..y+1] sits directly flush against the outermost
        // wall / crenel / projecting tower face at (wx, wy) = (x - 2*ox, y - 2*oy).
        MoatFrontage best=null;
        int bestScore=int.MinValue;
        foreach(var outward in MoatDirections) {
            int ox=outward[0],oy=outward[1],wx=x-LayerMoatDistance*ox,wy=y-LayerMoatDistance*oy;
            int ax=Math.Abs(oy),ay=Math.Abs(ox);
            var ownerRing=MoatOwningRingForFace(wx,wy,x,y,rings);
            if(ownerRing==null) {
                if(ox!=0 && Math.Sign(wx-home.X-3)!=ox || oy!=0 && Math.Sign(wy-home.Y-3)!=oy)continue;
            }
            // Only anchor to the outermost masonry face (never overlap an exterior wall/crenel/tower
            // or dig ahead of an unbuilt planned single-owner belt course!).
            if(MoatStandingMasonry(wx+ox,wy+oy,buildings))continue;
            bool unbuiltAhead=false;
            for(int ri=0;ri<rings.Count && !unbuiltAhead;ri++) {
                var r=rings[ri];
                if(!r.HasPlannedWallBelt)continue;
                if(r.IsWallBeltMasonry(wx+ox,wy+oy)) { unbuiltAhead=true; break; }
                for(int d=-1;d<=1;d++) {
                    int px=wx+ox+d*ax,py=wy+oy+d*ay;
                    if(r.IsWallBeltMasonry(px,py) && !MoatStandingMasonry(px,py,buildings)) { unbuiltAhead=true; break; }
                }
            }
            if(unbuiltAhead)continue;
            // Segmented flush frontage (a88e69d8 fix): accept straight walls, short 3-tile segments
            // between gates/towers, +2 projecting Lookout (110) / Square (113) outer faces, and corners
            // whenever >= 2 of the 3 face tiles directly abut standing friendly masonry!
            int hits=0;
            for(int d=-1;d<=1;d++)
                if(MoatStandingMasonry(wx+d*ax,wy+d*ay,buildings))hits++;
            if(hits<2)continue;
            int tier=ownerRing!=null ? MoatRingTier(ownerRing) : (ringStage>0 ? ringStage : 1);
            int score=tier*100+hits*10+(MoatStandingMasonry(wx,wy,buildings)?5:0);
            if(score>bestScore) {
                bestScore=score;
                best=new MoatFrontage{X=x,Y=y,AlongX=ax,AlongY=ay,OutX=ox,OutY=oy,RingTier=tier};
            }
        }
        return best;
    }

    private bool IsDrawbridgeCurrentlyRaised(Building bridge,Func<int,int,E.LogicDebugInfo> read)
    {
        if(bridge==null)return false;
        if(raisedDrawbridges!=null && raisedDrawbridges.ContainsKey(bridge.Id))return true;
        int cx=bridge.X+TeamEnclosure.DrawbridgeFootprintHalf,cy=bridge.Y+TeamEnclosure.DrawbridgeFootprintHalf;
        if(GameWorld.ContainsCoordinate(cx,cy)) {
            var t=read(cx,cy);
            if((t.logic_layer & TeamEnclosure.DrawbridgeRaisedLogicFlag)!=0 || t.path_connection_layer<=0)return true;
        }
        return false;
    }

    private HashSet<int> MoatDryGround(List<Building> buildings,IEnumerable<MoatFrontage> proposed)
    {
        var read=moatTerrain ?? Terrain;
        var blocked=new HashSet<int>();
        foreach(var patch in frontierMoat.Where(p=>!p.Completed).Select(p=>new[]{p.X,p.Y})
            .Concat(proposed.Select(p=>new[]{p.X,p.Y})))
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)blocked.Add((patch[0]+dx)*800+patch[1]+dy);
        var forts=new HashSet<int>();
        var gateOrBridgeIds=new HashSet<int>();
        if(buildings!=null) {
            foreach(var b in buildings) {
                if(b==null || !MoatFriendlyOwner(b.Owner))continue;
                if(IsKeep(b.Type) || IsKeepDoor(b.Type) || b.Type==Campground) { forts.Add(b.Id); continue; }
                if(TeamEnclosure.Gate(b.Type) && (closedWorkerGates==null || !closedWorkerGates.ContainsKey(b.Id))) {
                    forts.Add(b.Id); gateOrBridgeIds.Add(b.Id); continue;
                }
                if(b.Type==Drawbridge && !IsDrawbridgeCurrentlyRaised(b,read)) {
                    forts.Add(b.Id); gateOrBridgeIds.Add(b.Id);
                }
            }
        }
        int span=124;
        int left=Math.Max(1,home.X-span),right=Math.Min(798,home.X+span),top=Math.Max(1,home.Y-span),bottom=Math.Min(798,home.Y+span);
        var checkedGround=new Dictionary<int,bool>();
        Func<int,int,bool> dry=(x,y)=>{
            if(x<left || x>right || y<top || y>bottom || blocked.Contains(x*800+y))return false;
            int key=x*800+y;bool value;
            if(checkedGround.TryGetValue(key,out value))return value;
            var tile=read(x,y);
            bool onFort=tile.structure_layer!=0 && forts.Contains(tile.structure_layer);
            value=tile.path_connection_layer>0 && (!TeamEnclosure.Wall(tile) || onFort) &&
                (tile.logic_layer&(MoatFlag|PlannedMoatFlag|TeamEnclosure.DrawbridgeRaisedLogicFlag))==0 &&
                (tile.structure_layer==0 || onFort);
            checkedGround[key]=value;return value;
        };
        int start=-1;
        for(int radius=0;radius<=10 && start<0;radius++)for(int dx=-radius;dx<=radius && start<0;dx++)for(int dy=-radius;dy<=radius;dy++)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==radius && dry(home.X+3+dx,home.Y+3+dy)) {start=(home.X+3+dx)*800+home.Y+3+dy;break;}
        var reached=new HashSet<int>();if(start<0)return reached;
        var queue=new Queue<int>();queue.Enqueue(start);reached.Add(start);
        while(queue.Count>0 && reached.Count<=120000) {
            int cell=queue.Dequeue(),x=cell/800,y=cell%800;
            var fromTile=read(x,y);
            bool fromStrict=fromTile.path_linkage_layer!=0 ||
                (fromTile.structure_layer!=0 && gateOrBridgeIds.Contains(fromTile.structure_layer));
            foreach(var step in MoatDirections) {
                int nx=x+step[0],ny=y+step[1],next=nx*800+ny;
                if(!reached.Contains(next) && dry(nx,ny)) {
                    var toTile=read(nx,ny);
                    bool toStrict=toTile.path_linkage_layer!=0 ||
                        (toTile.structure_layer!=0 && gateOrBridgeIds.Contains(toTile.structure_layer));
                    int outBit=step[0]>0 ? 4 : step[0]<0 ? 64 : step[1]>0 ? 16 : 1;
                    int inBit=step[0]>0 ? 64 : step[0]<0 ? 4 : step[1]>0 ? 1 : 16;
                    if((fromStrict && (fromTile.path_linkage_layer & outBit)==0) ||
                        (toStrict && (toTile.path_linkage_layer & inBit)==0))continue;
                    reached.Add(next);queue.Enqueue(next);
                }
            }
        }
        return reached;
    }

    private static bool MoatReaches(HashSet<int> ground,Building building)
    {
        for(int dx=-4;dx<=10;dx++)for(int dy=-4;dy<=10;dy++)if(ground.Contains((building.X+dx)*800+building.Y+dy))return true;
        return false;
    }

    private static bool MoatPatchOuterRimReachable(HashSet<int> ground,MoatFrontage p)
    {
        // Verified DE 2.8.2 (b1cba4cf): outer-rim Spearmen/Engineers excavate 100% of all 3 rows incl. flush row.
        if(ground.Contains((p.X+2*p.OutX)*800+p.Y+2*p.OutY))return true;
        for(int d=-1;d<=1;d++) {
            int rx=p.X+2*p.OutX+d*p.AlongX,ry=p.Y+2*p.OutY+d*p.AlongY;
            if(GameWorld.ContainsCoordinate(rx,ry) && ground.Contains(rx*800+ry))return true;
        }
        return false;
    }

    private bool MoatDryAccess(List<MoatFrontage> chain,List<Building> buildings,HashSet<int> before)
    {
        var after=MoatDryGround(buildings,chain);
        if(after.Count==0)return false;
        // Flush moat diggers stand immediately outside the 3x3 brush (+2*Out rim) — zero dry bank between moat and wall.
        if(chain.Any(p=>!MoatPatchOuterRimReachable(after,p)))return false;
        if(buildings==null)return true;
        return buildings.Where(b=>b!=null && MoatFriendlyOwner(b.Owner) && SupportDistance(b.X,b.Y,home.X,home.Y)<=115 &&
            (IsKeep(b.Type) || TeamEnclosure.Gate(b.Type) || b.Type==Drawbridge ||
             b.Type==Woodcutter || b.Type==IronMine || b.Type==Quarry || b.Type==WheatFarm ||
             b.Type==HopsFarm || b.Type==Orchard || b.Type==DairyFarm || b.Type==Mill || b.Type==Hunter))
            .All(b=>!MoatReaches(before,b) || MoatReaches(after,b));
    }

    // Connects both straight collinear flush patches (|dx|=0,|dy|=3) AND +2 projecting-tower wraps (|dx|=2,|dy|=3)!
    private static bool MoatPatchesJoin(int ax,int ay,int bx,int by)
    {
        int dx=Math.Abs(ax-bx),dy=Math.Abs(ay-by);
        return (dx==3 && dy<=2) || (dy==3 && dx<=2);
    }

    private static bool MoatJoins(MoatCell a,MoatFrontage b)
    {return MoatPatchesJoin(a.X,a.Y,b.X,b.Y);}

    private static List<MoatCell> MoatComponent(MoatCell start,List<MoatCell> cells)
    {
        var connected=new List<MoatCell>{start};
        for(int i=0;i<connected.Count;i++)foreach(var next in cells)
            if(!connected.Contains(next) && MoatPatchesJoin(connected[i].X,connected[i].Y,next.X,next.Y))
                connected.Add(next);
        return connected;
    }

    private int MoatFacingScore(int outX,int outY)
    {
        if(enemy==null || home==null || (outX==0 && outY==0))return 0;
        int edx=enemy.X-home.X,edy=enemy.Y-home.Y;
        int dot=outX*edx+outY*edy;
        int dom=Math.Max(Math.Abs(edx),Math.Abs(edy));
        if(dom==0)return 50000;
        if(dot>0 && dot*2>=dom)return 100000;   // Enemy-facing frontage
        if(dot>=0 || Math.Abs(dot)*2<dom)return 50000; // Flanks
        return 0;                                // Rear
    }

    private int MoatCellPriority(MoatCell cell)
    {
        int tier=cell.RingTier>0 ? cell.RingTier : 1;
        int facing=MoatFacingScore(cell.OutX,cell.OutY);
        int foeDist=enemy==null ? 0 : Math.Min(500,SupportDistance(cell.X,cell.Y,enemy.X,enemy.Y));
        return tier*1000000+facing-foeDist;
    }

    // Dig priority: outer enemy-facing Ring 3/frontage -> flanks -> Ring 2 -> Ring 1.
    private int MoatChainValue(List<MoatFrontage> chain)
    {
        var read=moatTerrain ?? Terrain;
        var first=chain[0];var last=chain[chain.Count-1];
        int anchors=0;
        foreach(var end in new[]{new[]{first.X-2*first.AlongX,first.Y-2*first.AlongY},new[]{last.X+2*last.AlongX,last.Y+2*last.AlongY}})
            if(GameWorld.ContainsCoordinate(end[0],end[1]) && TeamEnclosure.NaturalBarrier(read(end[0],end[1])))anchors++;
        int tier=chain.Max(c=>c.RingTier>0 ? c.RingTier : 1);
        int facing=chain.Max(c=>MoatFacingScore(c.OutX,c.OutY));
        int foeDist=enemy==null ? 0 : Math.Min(500,chain.Min(c=>SupportDistance(c.X,c.Y,enemy.X,enemy.Y)));
        return tier*1000000+facing+anchors*10000+chain.Count*1000-foeDist;
    }

    private void SurveyFrontierMoat(int tick,List<Building> buildings,bool extend=false)
    {
        if(tick<nextMoatSurvey || home==null)return;
        nextMoatSurvey=tick+1500;
        var rings=MoatAllRings();
        var activeFarmReserve=ActiveLushFarmReserve(moatTerrain,buildings);
        var drawbridgeTargets=CollectRingDrawbridgeTargets(buildings);
        var masonry=MoatMasonry().ToList();
        // Per-site failure isolation: cool down ONLY the individual failed patch, never poisoning valid neighbors.
        foreach(var failed in frontierMoat.Where(p=>!p.Completed && (p.Attempts>=4 || p.MarkAttempts>=4 ||
            MoatWallFrontage(p.X,p.Y,buildings)==null ||
            !SafeMoatPatchCore(p.X,p.Y,buildings,masonry,rings,activeFarmReserve,drawbridgeTargets,true))).ToArray()) {
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)moatRejectedUntil[(failed.X+dx)*800+failed.Y+dy]=tick+24000;
            frontierMoat.Remove(failed);
        }
        int initial=frontierMoat.Count;
        var frontages=new Dictionary<int,MoatFrontage>();
        int scanR=115;
        int minWx=Math.Max(3,home.X-scanR),maxWx=Math.Min(796,home.X+scanR);
        int minWy=Math.Max(3,home.Y-scanR),maxWy=Math.Min(796,home.Y+scanR);
        Action<int,int> considerCenter=(x,y)=>{
            if(!GameWorld.ContainsCoordinate(x,y) || SupportDistance(x,y,home.X,home.Y)>scanR)return;
            int key=x*800+y,retry;
            if(frontages.ContainsKey(key) || (moatRejectedUntil.TryGetValue(key,out retry) && tick<retry))return;
            if(MoatBlockedByPendingDrawbridge(x,y,drawbridgeTargets))return;
            var frontage=MoatWallFrontage(x,y,buildings);
            if(frontage==null)return;
            frontage.Wet=MoatPatchWater(new MoatCell{X=x,Y=y})==9;
            if(!frontage.Wet && !SafeMoatPatchCore(x,y,buildings,masonry,rings,activeFarmReserve,drawbridgeTargets))return;
            frontages[key]=frontage;
        };
        // 1. Read real standing walls, crenels, AND projecting towers across all 3 rings.
        for(int wx=minWx;wx<=maxWx;wx++) {
            for(int wy=minWy;wy<=maxWy;wy++) {
                if(!MoatStandingWall(wx,wy))continue;
                foreach(var outward in MoatDirections)
                    considerCenter(wx+LayerMoatDistance*outward[0],wy+LayerMoatDistance*outward[1]);
            }
        }
        if(buildings!=null) {
            for(int i=0;i<buildings.Count;i++) {
                var b=buildings[i];
                if(b==null || !MoatFriendlyOwner(b.Owner) || !TeamEnclosure.Tower(b.Type))continue;
                int span=b.Type==LookoutTower ? 2 : 5;
                if(SupportDistance(b.X,b.Y,home.X,home.Y)>scanR)continue;
                for(int dx=0;dx<=span;dx++) {
                    considerCenter(b.X+dx,b.Y-LayerMoatDistance);
                    considerCenter(b.X+dx,b.Y+span+LayerMoatDistance);
                }
                for(int dy=0;dy<=span;dy++) {
                    considerCenter(b.X-LayerMoatDistance,b.Y+dy);
                    considerCenter(b.X+span+LayerMoatDistance,b.Y+dy);
                }
            }
        }
        // 2. Also include planned BeltInfo flush moat centers on Ring 2 / Ring 3 once outer belt stands.
        for(int ri=0;ri<rings.Count;ri++) {
            var belt=rings[ri].BeltInfo;
            if(belt==null || belt.FlushMoatCenters.Count==0)continue;
            foreach(int ck in belt.FlushMoatCenters)
                considerCenter(ck/GameWorld.NativeWidth,ck%GameWorld.NativeWidth);
        }

        // Recognize already-excavated saved water patches.
        foreach(var first in frontages.Values.Where(p=>p.Wet).OrderBy(p=>p.X).ThenBy(p=>p.Y).ToArray()) {
            if(frontierMoat.Any(p=>SupportDistance(p.X,p.Y,first.X,first.Y)<3))continue;
            frontierMoat.Add(new MoatCell{X=first.X,Y=first.Y,RingTier=first.RingTier,OutX=first.OutX,OutY=first.OutY,Completed=true});
            moatCompleted++;
        }

        int pending=frontierMoat.Count(p=>!p.Completed);
        int maxPendingTier=frontierMoat.Where(p=>!p.Completed).Select(p=>p.RingTier).DefaultIfEmpty(0).Max();
        var usable=frontages.Values.Where(p=>!p.Wet && !frontierMoat.Any(m=>SupportDistance(m.X,m.Y,p.X,p.Y)<3)).ToList();
        int bestUsableTier=usable.Count>0 ? usable.Max(u=>u.RingTier) : 0;
        List<MoatFrontage> selected=null;
        HashSet<int> dry=null;
        if(pending<2 && extend && frontierMoat.Count>0) {
            var supported=frontierMoat.Where(p=>MoatWallFrontage(p.X,p.Y,buildings)!=null).ToList();
            var extCandidates=usable.Where(p=>supported.Any(m=>MoatJoins(m,p)))
                .OrderByDescending(p=>p.RingTier)
                .ThenByDescending(p=>MoatFacingScore(p.OutX,p.OutY))
                .ThenByDescending(p=>supported.Count(m=>m.Completed && MoatJoins(m,p)))
                .ThenBy(p=>enemy==null ? 0 : SupportDistance(p.X,p.Y,enemy.X,enemy.Y))
                .ThenBy(p=>p.X).ThenBy(p=>p.Y).ToList();
            // Do not extend an inner ring while a higher-tier outer ring still has diggable frontage!
            foreach(var candidate in extCandidates) {
                if(candidate.RingTier<bestUsableTier)continue;
                var chain=new List<MoatFrontage>{candidate};
                if(dry==null)dry=MoatDryGround(buildings,Enumerable.Empty<MoatFrontage>());
                if(MoatDryAccess(chain,buildings,dry)) {selected=chain;break;}
            }
        }
        if(selected==null && (pending==0 || bestUsableTier>maxPendingTier) && (extend || frontierMoat.Count==0 || bestUsableTier>maxPendingTier)) {
            var chains=new List<List<MoatFrontage>>();
            // Build connected non-overlapping 3x3 chains (length 1..4) including segmented frontages
            // that wrap cleanly around +2 projecting Lookout/Square towers and Ring 2/3 corners!
            foreach(var first in usable) {
                var chain=new List<MoatFrontage>{first};
                var cur=first;
                for(int step=1;step<4;step++) {
                    // Prefer straight continuation first, then +2 projecting-tower/corner wrap step on same ring.
                    MoatFrontage next=null;
                    int straightKey=(cur.X+3*cur.AlongX)*800+cur.Y+3*cur.AlongY;
                    MoatFrontage straight;
                    if(frontages.TryGetValue(straightKey,out straight) && !straight.Wet &&
                        straight.RingTier==first.RingTier &&
                        !frontierMoat.Any(p=>SupportDistance(p.X,p.Y,straight.X,straight.Y)<3) &&
                        !chain.Any(c=>SupportDistance(c.X,c.Y,straight.X,straight.Y)<3)) {
                        next=straight;
                    } else {
                        next=usable.Where(u=>u.RingTier==first.RingTier &&
                                MoatPatchesJoin(cur.X,cur.Y,u.X,u.Y) &&
                                !chain.Any(c=>SupportDistance(c.X,c.Y,u.X,u.Y)<3))
                            .OrderByDescending(u=>MoatFacingScore(u.OutX,u.OutY))
                            .ThenBy(u=>enemy==null ? 0 : SupportDistance(u.X,u.Y,enemy.X,enemy.Y))
                            .ThenBy(u=>u.X).ThenBy(u=>u.Y)
                            .FirstOrDefault();
                    }
                    if(next==null)break;
                    chain.Add(next);
                    cur=next;
                }
                chains.Add(chain);
            }
            foreach(var chain in chains.OrderByDescending(MoatChainValue).ThenBy(c=>c[0].X).ThenBy(c=>c[0].Y)) {
                if(dry==null)dry=MoatDryGround(buildings,Enumerable.Empty<MoatFrontage>());
                if(MoatDryAccess(chain,buildings,dry)) {selected=chain;break;}
            }
        }
        if(selected!=null)
            foreach(var cell in selected)
                frontierMoat.Add(new MoatCell{X=cell.X,Y=cell.Y,RingTier=cell.RingTier,OutX=cell.OutX,OutY=cell.OutY});
        if(frontierMoat.Count>initial)Log(tick,"Defensive flush moat frontage: "+(frontierMoat.Count-initial)+" atomic 3x3 patches beside Ring "+frontierMoat[initial].RingTier+" masonry, preserving dry lanes, drawbridges and farms.");
        else if(frontierMoat.Count==0 && tick>=nextMoatDiagnostic) {
            nextMoatDiagnostic=tick+12000;
            Log(tick,"Moat survey: no diggable 3x3 flush frontage available yet; awaiting outer walls, drawbridges or dry access.");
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
    // Preserves FrontierMoat:299-318 spearman + spare-engineer sourcing & 2-engineer-per-mount reserve.
    private bool RecruitFrontierMoat(int tick,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || peaceActive || tick%100!=0 || frontierThreat>0 ||
            !frontierMoat.Any(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4) ||
            frontierHomeGuard.Count<12 ||
            hud->peasants_available_for_troops<3 || hud->total_food<40 || hud->gold<350)return false;
        int engineers=Count(frontierRoster,Engineer),crewReserve=(Count(frontierRoster,MountedBallista)+Count(frontierRoster,Mangonel))*2;
        if(Count(frontierRoster,Spearman)+Math.Max(0,engineers-crewReserve)>=3)return false;
        // Engineers also dig in the supported native build. Keep two engineers
        // for each mounted ballista/mangonel; those crews never join the excavation party.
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
        var read=moatTerrain ?? Terrain;
        int wet=frontierMoat.Sum(p=>MoatPatchWater(p));
        if(wet>moatWetTiles) {moatWetTiles=wet;Log(tick,"Moat excavation confirmed: "+wet+" water tiles across "+frontierMoat.Count+" planned patches.");}
        foreach(var cell in frontierMoat.Where(p=>!p.Completed))if(MoatPatchWater(cell)==9) {
            cell.Completed=true;moatCompleted++;
            Log(tick,"Moat patch completed at "+cell.X+","+cell.Y+" ("+moatCompleted+" patches excavated).");
        }
        bool danger=troops.Any(u=>Opposes(u.Owner) && (FieldSoldier(u)||Siege(u.Type)) && u.Distance(home.X,home.Y)<65);
        bool stable=!danger && hud->gold>=350 && hud->total_food>=40 && (peaceActive || frontierHomeGuard.Count>=12);
        var ours=troops.Where(u=>u.Owner==seat).ToList();
        frontierDiggers.IntersectWith(ours.Select(u=>u.Serial));
        if(danger) {
            var recall=ours.Where(FrontierMoatReserved).ToList();frontierDiggers.Clear();
            if(recall.Count>0 && activeOrder==null && drawing==null) {
                Order(tick,"Recall moat diggers",recall,home.X+3,home.Y+3,new int[0]);return true;
            }
            return false;
        }
        var rings=MoatAllRings();
        var activeFarmReserve=ActiveLushFarmReserve(read,buildings);
        var drawbridgeTargets=CollectRingDrawbridgeTargets(buildings);
        // Pre-dig sequencing (b1cba4cf / Owner Decision 1A): place DRAWBRIDGE=105 (10 wood) at calibrated
        // offset on Ring 2/3 gates BEFORE marking or digging adjacent moat patches! Ring 1 crossings stay dry.
        if(TryPlacePendingDrawbridge(tick,hud,troops,buildings,drawbridgeTargets,activeFarmReserve))
            return true;
        SurveyFrontierMoat(tick,buildings,stable);
        if(!frontierMoat.Any(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4)) {frontierDiggers.Clear();return false;}
        if(tick<nextMoatOrder || activeOrder!=null || drawing!=null || closeKeep>0 || markingMoat!=null || placementTick>0 || workshopOpened>0)return false;
        var masonry=MoatMasonry().ToList();
        var target=frontierMoat
            .Where(p=>!p.Completed && p.Attempts<4 && p.MarkAttempts<4 && tick>=p.Next &&
                !MoatBlockedByPendingDrawbridge(p.X,p.Y,drawbridgeTargets) &&
                SafeMoatPatchCore(p.X,p.Y,buildings,masonry,rings,activeFarmReserve,drawbridgeTargets,true) &&
                !IsMoatSiteContestedByClearance(tick,p.X,p.Y,troops) &&
                !troops.Any(u=>u.Owner!=seat && !Opposes(u.Owner) && u.Distance(p.X,p.Y)<=8))
            .OrderByDescending(MoatCellPriority)
            .ThenBy(p=>p.X).ThenBy(p=>p.Y)
            .FirstOrDefault();
        if(target==null){frontierDiggers.Clear();return false;}
        // Preserve FrontierMoat:350-356 digger sourcing & engineer reserves (Spearmen/spare Engineers;
        // never pulling tower/ballista/mangonel crews, keep guards, columns, relief, support, flanks, or clearance).
        var engineerReserve=new HashSet<uint>();
        foreach(var gun in ours.Where(u=>IsDefensiveTowerMount(u.Type)))
            engineerReserve.UnionWith(ours.Where(u=>u.Type==Engineer && !engineerReserve.Contains(u.Serial))
                .OrderBy(u=>u.Distance(gun.X,gun.Y)).ThenBy(u=>u.Serial).Take(2).Select(u=>u.Serial));
        var diggers=ours.Where(u=>(u.Type==Spearman || u.Type==Engineer && !engineerReserve.Contains(u.Serial) && !assignedTowerCrew.ContainsKey(u.Serial) && EngineerAvailable(u,tick)) && u.Distance(home.X,home.Y)<115 && !frontierHomeGuard.Contains(u.Serial) &&
            !frontierColumn.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !FrontierSupportReserved(u) && !castleFlank.Contains(u.Serial) && !ClearancePartyReserved(u))
            .OrderBy(u=>u.Type==Spearman?0:1).ThenBy(u=>u.Distance(target.X,target.Y)).ThenBy(u=>u.Serial).Take(4).ToList();
        if(diggers.Count==0)return false;
        frontierDiggers.Clear();frontierDiggers.UnionWith(diggers.Select(u=>u.Serial));
        int digX=target.X,digY=target.Y;
        var targetGround=read(digX,digY);
        if((targetGround.logic_layer&PlannedMoatFlag)==0) {
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
                var remainder=read(target.X+dx,target.Y+dy);
                if((remainder.logic_layer&PlannedMoatFlag)==0)continue;
                digX=target.X+dx;digY=target.Y+dy;targetGround=remainder;
            }
        }
        if((targetGround.logic_layer&PlannedMoatFlag)==0) {
            if(target.MarkAttempts>0 && MoatPatchWater(target)==0) {
                for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
                    moatRejectedUntil[(target.X+dx)*800+target.Y+dy]=tick+24000;
                target.MarkAttempts=4;
                Log(tick,"Native moat plan refused at "+target.X+","+target.Y+"; height "+targetGround.height_layer+
                    ", ground height "+targetGround.default_height_layer+", logic "+targetGround.logic_layer+". Cooling down this site.");
                return false;
            }
            target.MarkAttempts++;target.Next=tick+100;
            LogEstateOrder(tick,hud,"moat",(int)Enums.eMappers.MAPPER_MOAT,target.X,target.Y,"approved Ring "+(target.RingTier>0?target.RingTier:1)+" flush frontage");
            playerOrders.BeginMapTool(Enums.eMappers.MAPPER_MOAT);
            markingMoat=target;moatMarkPhase=0;MouseX=target.X;MouseY=target.Y;return true;
        }
        target.Attempts++;target.Next=tick+1800;nextMoatOrder=tick+1800;
        Order(tick,"Dig defensive moat",diggers,digX,digY,new int[0]);
        return true;
    }
}
