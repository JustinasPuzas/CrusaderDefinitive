using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    // A contour consists of paid structures, existing allied defenses and permanent
    // terrain. A ford is walkable even though the mapper will not build a wall on it.
    public sealed partial class TeamEnclosure
    {
        public sealed class Site
        {
            public int X, Y, Mapper;
            public bool KeepPost, TowerAccess;
            public int EndX,EndY;
            public int OutX, OutY;
            public byte BeltRole;
            public bool DividerSite;
            public int AssignedOwner;
            internal Site ForTower;
        }

        public sealed class WallBeltInfo
        {
            public readonly Dictionary<int, byte> RoleByKey = new Dictionary<int, byte>();
            public readonly List<Site> Course1Sites = new List<Site>();
            public readonly List<Site> Course2Sites = new List<Site>();
            public readonly List<Site> Course3Sites = new List<Site>();
            public readonly List<Site> CrenelSites = new List<Site>();
            public readonly HashSet<int> TowerTiles = new HashSet<int>();
            public readonly HashSet<int> Course1Tiles = new HashSet<int>();
            public readonly HashSet<int> Course2Tiles = new HashSet<int>();
            public readonly HashSet<int> Course3Tiles = new HashSet<int>();
            public readonly HashSet<int> CrenelTiles = new HashSet<int>();
            public readonly HashSet<int> MasonryTiles = new HashSet<int>();
            public readonly HashSet<int> FlushMoatTiles = new HashSet<int>();
            public readonly HashSet<int> FlushMoatCenters = new HashSet<int>();
            public readonly HashSet<int> LookoutAdjacentTiles = new HashSet<int>();

            public byte RoleAt(int key)
            {
                byte role;
                return RoleByKey.TryGetValue(key, out role) ? role : CastlePlanScratch.RoleNone;
            }
        }

        public readonly List<Site> Sites = new List<Site>();
        public readonly List<Building> Keeps;
        public int NaturalTiles, ExistingWallTiles;
        public int PlanStage { get; internal set; }
        public string UnionGroup { get; internal set; }
        public string DividerTag { get; internal set; }
        public bool IsAlliedUnion { get { return Keeps != null && Keeps.Count >= 2 && !String.IsNullOrEmpty(UnionGroup); } }
        public bool HasDivider { get { return !String.IsNullOrEmpty(DividerTag) || Sites.Any(s => s.DividerSite); } }
        public bool IsLushMap { get; internal set; }
        public WallBeltInfo BeltInfo { get; private set; }
        public bool HasPlannedWallBelt
        {
            get { return BeltInfo != null && (BeltInfo.Course2Sites.Count > 0 || BeltInfo.Course3Sites.Count > 0 || BeltInfo.CrenelSites.Count > 0); }
        }
        private readonly HashSet<int> reserved = new HashSet<int>();
        private HashSet<int> roadReserved;
        private HashSet<int> flushMoatBelt;
        private HashSet<int> dividerExclusion;
        private HashSet<int> innerFarmReserve;
        private HashSet<int> alliedOwners;
        public HashSet<int> InnerFarmReserve
        {
            get { return innerFarmReserve ?? (innerFarmReserve = new HashSet<int>()); }
        }
        public void SetAlliedOwners(IEnumerable<int> owners)
        {
            if (owners == null) { alliedOwners = null; return; }
            var set = new HashSet<int>();
            foreach (int owner in owners)
                if (owner >= 1 && owner <= 8) set.Add(owner);
            alliedOwners = set.Count > 0 ? set : null;
        }
        private Bounds boundary;
        private byte[] interiorDist;
        private int interiorX0, interiorY0, interiorW, interiorH;
        private const int Width = GameWorld.NativeWidth;
        private const int River = 0x100000, Ford = 0x200000, Sea = 1, Cliff = 0x80;
        public const int WallLogicFlag = 0x0100;
        public const int CrenelFlag = 0x0200;
        public const int FordFlag = Ford;
        public const int CrenelMapper = 26;
        public const int DrawbridgeMapper = 105;
        public const int DrawbridgeStructureType = 49;
        public const int DrawbridgeWoodCost = 10;
        public const int DrawbridgeFootprintHalf = 2;
        public const int DrawbridgeRaisedLogicFlag = 0x40000000;
        public const int LushOasisThresholdPercent = 35;
        public const int LushInnerFarmReserveTarget = 240;
        public const int RoundTowerMapper = 114;
        public const int LargeGateNSMapper = 146;
        public const int LargeGateEWMapper = 147;
        public const int SmallGateStoneCost = 10;
        public const int LargeGateStoneCost = 20;
        public const int AlliedUnionMaxKeepDistance = 72;
        public const int AlliedUnionMaxTerritoryGap = 16;
        public const int MapEdgeFlag = 0x0010 | 0x0020;
        public const int RockFlag = 0x0400;
        public const int NaturalBarrierMask = River | Sea | MapEdgeFlag | RockFlag; // 0x100431
        public const int SlopeFlag = 0x0008;
        public const int MarshFlag = 0x20000000;
        public const int TreeFlag = 0x1000;
        public const int ShrubFlag = 0x2000;
        public const int FarmPlotFlag = 0x0004;
        public const int PlannedMoatFlag = 0x4000;
        public const int WetMoatFlag = 0x40000000;
        public const int UnbuildableTerrainMask =
            River | Ford | Sea | Cliff | MapEdgeFlag | RockFlag | SlopeFlag | MarshFlag | TreeFlag | FarmPlotFlag | PlannedMoatFlag | WetMoatFlag;
        public const int WallRadiusCap400 = 73;
        private static readonly int[] AllowedImportMappers = { 25, 26, 27, 105, 110, 113, 114, 144, 145, 146, 147 };
        private static readonly int[] Neighbours = {-Width, Width, -1, 1};
        private struct SiteKey : IEquatable<SiteKey>
        {
            internal readonly int X, Y, Mapper;
            internal SiteKey(int x, int y, int mapper) { X = x; Y = y; Mapper = mapper; }
            public bool Equals(SiteKey other) { return X == other.X && Y == other.Y && Mapper == other.Mapper; }
            public override bool Equals(object obj) { return obj is SiteKey && Equals((SiteKey)obj); }
            public override int GetHashCode()
            {
                unchecked {
                    int h = X * 397 ^ Y;
                    return h * 397 ^ Mapper;
                }
            }
        }
        private static void MergeEnclosureSite(Site kept, Site incoming)
        {
            if(kept==null || incoming==null || ReferenceEquals(kept,incoming))return;
            if(kept.Mapper==25) {
                if(kept.TowerAccess && !incoming.TowerAccess) {
                    // Plain contour wall (!TowerAccess) wins over TowerAccess landing wall so
                    // castle sealing & tower demotion never lose or duplicate a contour tile.
                    kept.TowerAccess=false;
                    kept.ForTower=null;
                    if(incoming.OutX!=0 || incoming.OutY!=0) { kept.OutX=incoming.OutX; kept.OutY=incoming.OutY; }
                    if(incoming.BeltRole!=0) kept.BeltRole=incoming.BeltRole;
                    if(incoming.AssignedOwner!=0) kept.AssignedOwner=incoming.AssignedOwner;
                } else if(!kept.TowerAccess) {
                    kept.ForTower=null;
                    if(kept.OutX==0 && kept.OutY==0 && (incoming.OutX!=0 || incoming.OutY!=0)) { kept.OutX=incoming.OutX; kept.OutY=incoming.OutY; }
                    if(kept.BeltRole==0 && incoming.BeltRole!=0) kept.BeltRole=incoming.BeltRole;
                    if(kept.AssignedOwner==0 && incoming.AssignedOwner!=0) kept.AssignedOwner=incoming.AssignedOwner;
                } else {
                    if(kept.ForTower==null) kept.ForTower=incoming.ForTower;
                    if(kept.OutX==0 && kept.OutY==0 && (incoming.OutX!=0 || incoming.OutY!=0)) { kept.OutX=incoming.OutX; kept.OutY=incoming.OutY; }
                    if(kept.BeltRole==0 && incoming.BeltRole!=0) kept.BeltRole=incoming.BeltRole;
                    if(kept.AssignedOwner==0 && incoming.AssignedOwner!=0) kept.AssignedOwner=incoming.AssignedOwner;
                }
                kept.DividerSite=kept.DividerSite && incoming.DividerSite;
                kept.KeepPost=kept.KeepPost || incoming.KeepPost;
                return;
            }
            if(kept.EndX==0 && kept.EndY==0 && (incoming.EndX!=0 || incoming.EndY!=0)) { kept.EndX=incoming.EndX; kept.EndY=incoming.EndY; }
            if(kept.OutX==0 && kept.OutY==0 && (incoming.OutX!=0 || incoming.OutY!=0)) { kept.OutX=incoming.OutX; kept.OutY=incoming.OutY; }
            if(kept.BeltRole==0 && incoming.BeltRole!=0) kept.BeltRole=incoming.BeltRole;
            if(kept.ForTower==null && incoming.ForTower!=null) kept.ForTower=incoming.ForTower;
            if(kept.AssignedOwner==0 && incoming.AssignedOwner!=0) kept.AssignedOwner=incoming.AssignedOwner;
            kept.TowerAccess=kept.TowerAccess && incoming.TowerAccess;
            kept.DividerSite=kept.DividerSite && incoming.DividerSite;
            kept.KeepPost=kept.KeepPost || incoming.KeepPost;
        }
        public int DeduplicateSites()
        {
            if(Sites==null || Sites.Count<=1)return 0;
            var indexByKey=new Dictionary<SiteKey,int>(Sites.Count);
            Dictionary<Site,Site> remapped=null;
            int write=0, removed=0;
            for(int i=0;i<Sites.Count;i++) {
                var s=Sites[i];
                if(s==null) { removed++; continue; }
                var key=new SiteKey(s.X,s.Y,s.Mapper);
                int existingIdx;
                if(indexByKey.TryGetValue(key,out existingIdx)) {
                    var kept=Sites[existingIdx];
                    MergeEnclosureSite(kept,s);
                    if(remapped==null) remapped=new Dictionary<Site,Site>();
                    remapped[s]=kept;
                    removed++;
                } else {
                    indexByKey[key]=write;
                    Sites[write++]=s;
                }
            }
            if(removed==0)return 0;
            Sites.RemoveRange(write,Sites.Count-write);
            if(remapped!=null && remapped.Count>0) {
                for(int i=0;i<Sites.Count;i++) {
                    var ft=Sites[i].ForTower;
                    Site target;
                    if(ft!=null && remapped.TryGetValue(ft,out target))
                        Sites[i].ForTower=target;
                }
                if(BeltInfo!=null && BeltInfo.Course1Sites.Count>0) {
                    var seenBelt=new HashSet<SiteKey>();
                    int bw=0;
                    for(int i=0;i<BeltInfo.Course1Sites.Count;i++) {
                        var bs=BeltInfo.Course1Sites[i];
                        Site target;
                        if(bs!=null && remapped.TryGetValue(bs,out target)) bs=target;
                        if(bs!=null && seenBelt.Add(new SiteKey(bs.X,bs.Y,bs.Mapper)))
                            BeltInfo.Course1Sites[bw++]=bs;
                    }
                    if(bw<BeltInfo.Course1Sites.Count)
                        BeltInfo.Course1Sites.RemoveRange(bw,BeltInfo.Course1Sites.Count-bw);
                }
            }
            return removed;
        }
        private static List<Site> BuildExportSiteList(List<Site> source, out Dictionary<Site, int> indexBySite)
        {
            indexBySite=new Dictionary<Site,int>();
            var list=new List<Site>(source.Count);
            var indexByKey=new Dictionary<SiteKey,int>(source.Count);
            for(int i=0;i<source.Count;i++) {
                var s=source[i];
                if(s==null)continue;
                var key=new SiteKey(s.X,s.Y,s.Mapper);
                int existingIdx;
                if(indexByKey.TryGetValue(key,out existingIdx)) {
                    MergeEnclosureSite(list[existingIdx],s);
                    indexBySite[s]=existingIdx;
                } else {
                    var clone=new Site {
                        X=s.X, Y=s.Y, Mapper=s.Mapper,
                        KeepPost=s.KeepPost, TowerAccess=s.TowerAccess,
                        EndX=s.EndX, EndY=s.EndY,
                        OutX=s.OutX, OutY=s.OutY,
                        BeltRole=s.BeltRole, DividerSite=s.DividerSite,
                        AssignedOwner=s.AssignedOwner, ForTower=s.ForTower
                    };
                    int idx=list.Count;
                    indexByKey[key]=idx;
                    indexBySite[s]=idx;
                    list.Add(clone);
                }
            }
            return list;
        }
        private static int Key(int x,int y) {return x*Width+y;}
        private static int Distance(int x,int y,int a,int b) {return Math.Max(Math.Abs(x-a),Math.Abs(y-b));}
        private TeamEnclosure(List<Building> keeps) {Keeps=keeps;}
        public bool Reserved(int x,int y) {return reserved!=null && reserved.Contains(Key(x,y));}
        public static bool StairSiteCoversTile(Site site,int x,int y,int pad=1)
        {
            if(site==null || site.Mapper!=27)return false;
            int sdx=Math.Sign(site.EndX-site.X),sdy=Math.Sign(site.EndY-site.Y);
            int endX=site.EndX+sdx,endY=site.EndY+sdy;
            int minX=Math.Min(site.X,endX)-pad,maxX=Math.Max(site.X,endX)+pad;
            int minY=Math.Min(site.Y,endY)-pad,maxY=Math.Max(site.Y,endY)+pad;
            return x>=minX && x<=maxX && y>=minY && y<=maxY;
        }
        public bool IsStairPadTile(int x,int y,int pad=1)
        {
            if(!GameWorld.ContainsCoordinate(x,y))return false;
            int key=Key(x,y);
            if(Ring1Info!=null && Ring1Info.StairAisleTiles.Contains(key))return true;
            if(Ring2Info!=null && Ring2Info.StairAisleTiles.Contains(key))return true;
            if(Ring3Info!=null && Ring3Info.StairAisleTiles.Contains(key))return true;
            for(int i=0;i<Sites.Count;i++)
                if(StairSiteCoversTile(Sites[i],x,y,pad))return true;
            return false;
        }
        public void ReserveStairAccess(Site accessWall,Site stair)
        {
            if(accessWall!=null)Reserve(accessWall.X,accessWall.Y,1);
            if(stair==null || stair.Mapper!=27)return;
            int sdx=Math.Sign(stair.EndX-stair.X),sdy=Math.Sign(stair.EndY-stair.Y);
            int len=Math.Max(Math.Abs(stair.EndX-stair.X),Math.Abs(stair.EndY-stair.Y));
            for(int i=0;i<=len+1;i++) {
                int sx=stair.X+i*sdx,sy=stair.Y+i*sdy;
                Reserve(sx,sy,1);
                if(Ring1Info!=null)
                    for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
                        if(GameWorld.ContainsCoordinate(sx+dx,sy+dy))Ring1Info.StairAisleTiles.Add(Key(sx+dx,sy+dy));
                if(Ring2Info!=null)
                    for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
                        if(GameWorld.ContainsCoordinate(sx+dx,sy+dy))Ring2Info.StairAisleTiles.Add(Key(sx+dx,sy+dy));
            }
        }
        public bool IsFlushMoatBelt(int x,int y) {return flushMoatBelt!=null && flushMoatBelt.Contains(Key(x,y));}
        public bool IsInnerFarmReserved(int x,int y) {return innerFarmReserve!=null && GameWorld.ContainsCoordinate(x,y) && innerFarmReserve.Contains(Key(x,y));}
        public static bool IsLushOasisFraction(int oasisWalkableTiles,int totalWalkableTiles)
        {
            return totalWalkableTiles>0 && (long)oasisWalkableTiles*100L>=(long)totalWalkableTiles*LushOasisThresholdPercent;
        }
        public static bool IsLargeGateMapper(int mapper) {return mapper==LargeGateNSMapper || mapper==LargeGateEWMapper;}
        public static int GateHalfExtent(int mapper) {return IsLargeGateMapper(mapper) ? 3 : 2;}
        public static int GateStructureHalfExtent(int structType) {return (structType==45 || structType==133 || structType==134) ? 3 : 2;}

        // Verified DE 2.8.2 (b1cba4cf) DRAWBRIDGE=105 (STRUCT=49, 5x5, 10 wood) cursor offset:
        //   cur = gateCenter +/- (halfGate + 3) on gate axis:
        //   - Small 5x5 Gates 144 (N/S) / 145 (E/W): (0, +/-5) / (+/-5, 0)
        //   - Large 7x7 Gates 146 (N/S) / 147 (E/W): (0, +/-6) / (+/-6, 0)
        public static bool TryComputeDrawbridgeCursor(int gateCenterX,int gateCenterY,int gateMapper,
            int outX,int outY,out int bridgeX,out int bridgeY)
        {
            bridgeX=gateCenterX; bridgeY=gateCenterY;
            if(!GateMapper(gateMapper) || Math.Abs(outX)+Math.Abs(outY)!=1)return false;
            bool ew=gateMapper==145 || gateMapper==LargeGateEWMapper;
            if(ew ? (outX==0 || outY!=0) : (outY==0 || outX!=0))return false;
            int offset=GateHalfExtent(gateMapper)+3;
            bridgeX=gateCenterX+outX*offset;
            bridgeY=gateCenterY+outY*offset;
            return GameWorld.ContainsCoordinate(bridgeX,bridgeY);
        }

        // Ring 1 (PlanStage <= 1) crossings stay dry; outer non-divider Ring 2/3 gates attach DRAWBRIDGE=105.
        public bool TryGetGateDrawbridgeCursor(Site gateSite,out int bridgeX,out int bridgeY,out int outX,out int outY)
        {
            bridgeX=0; bridgeY=0; outX=0; outY=0;
            if(gateSite==null || !GateMapper(gateSite.Mapper) || gateSite.DividerSite || PlanStage<=1)return false;
            GateDirection(gateSite,out outX,out outY);
            return TryComputeDrawbridgeCursor(gateSite.X,gateSite.Y,gateSite.Mapper,outX,outY,out bridgeX,out bridgeY);
        }

        public static bool SurveyLushEstate(IList<Building> keeps,Func<int,int,E.LogicDebugInfo> read,int radius=95,int stride=2)
        {
            if(keeps==null || keeps.Count==0 || read==null)return false;
            int step=stride<1 ? 1 : stride;
            int minX=Math.Max(2,keeps.Min(k=>k.X)-radius), maxX=Math.Min(Width-3,keeps.Max(k=>k.X)+radius);
            int minY=Math.Max(2,keeps.Min(k=>k.Y)-radius), maxY=Math.Min(Width-3,keeps.Max(k=>k.Y)+radius);
            int walkTot=0, oasisTot=0;
            for(int wy=minY;wy<=maxY;wy+=step) {
                for(int wx=minX;wx<=maxX;wx+=step) {
                    var t=read(wx,wy);
                    if(!IsBuildableTile(t))continue;
                    walkTot++;
                    if(t.town_oasis>0)oasisTot++;
                }
            }
            return IsLushOasisFraction(oasisTot,walkTot);
        }

        public static HashSet<int> ReserveLushFarmTilesFromSurvey(IList<Building> keeps,Func<int,int,E.LogicDebugInfo> read,
            HashSet<int> forbidKeys,HashSet<int> preferExcludeKeys=null,int radius=85,int target=LushInnerFarmReserveTarget)
        {
            var result=new HashSet<int>();
            if(keeps==null || keeps.Count==0 || read==null || target<=0)return result;
            int minX=Math.Max(2,keeps.Min(k=>k.X)-radius), maxX=Math.Min(Width-3,keeps.Max(k=>k.X)+radius);
            int minY=Math.Max(2,keeps.Min(k=>k.Y)-radius), maxY=Math.Min(Width-3,keeps.Max(k=>k.Y)+radius);
            var cands=new List<long>();
            for(int wy=minY;wy<=maxY;wy++) {
                for(int wx=minX;wx<=maxX;wx++) {
                    int k=Key(wx,wy);
                    if(forbidKeys!=null && forbidKeys.Contains(k))continue;
                    var t=read(wx,wy);
                    if(t.town_oasis<=0 || !IsBuildableTile(t))continue;
                    int minDist=int.MaxValue;
                    for(int ki=0;ki<keeps.Count;ki++) {
                        int d=Distance(wx,wy,keeps[ki].X,keeps[ki].Y);
                        if(d<minDist)minDist=d;
                    }
                    if(minDist<12)continue;
                    long tier=(preferExcludeKeys!=null && preferExcludeKeys.Contains(k)) ? 1L : 0L;
                    // Pack deterministic sort key: (tier, minDist, wx, wy)
                    long packed=(tier<<44) | ((long)(uint)(minDist & 0x3FFF)<<28) | ((long)(uint)(wx & 0x3FFF)<<14) | (long)(uint)(wy & 0x3FFF);
                    cands.Add(packed);
                }
            }
            cands.Sort();
            int take=Math.Min(target,cands.Count);
            for(int i=0;i<take;i++) {
                long p=cands[i];
                int wx=(int)((p>>14) & 0x3FFF), wy=(int)(p & 0x3FFF);
                result.Add(Key(wx,wy));
            }
            return result;
        }
        public bool IsDividerExclusion(int x,int y)
        {
            if(!GameWorld.ContainsCoordinate(x,y))return false;
            int k=Key(x,y);
            if(dividerExclusion!=null && dividerExclusion.Contains(k))return true;
            if(UnionInfo!=null && UnionInfo.DividerExclusionTiles.Contains(k))return true;
            return false;
        }
        internal void PopulateDividerExclusion()
        {
            var excl=new HashSet<int>();
            foreach(var s in Sites) {
                if(!s.DividerSite)continue;
                int pad=GateMapper(s.Mapper) ? 4 : 1;
                for(int dx=-pad;dx<=pad;dx++)for(int dy=-pad;dy<=pad;dy++)
                    if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))excl.Add(Key(s.X+dx,s.Y+dy));
            }
            if(UnionInfo!=null)excl.UnionWith(UnionInfo.DividerExclusionTiles);
            dividerExclusion=excl.Count>0 ? excl : null;
        }
        public void ExcludeFlushMoatTiles(HashSet<int> forbidden)
        {
            if(forbidden==null || forbidden.Count==0)return;
            if(BeltInfo!=null && BeltInfo.FlushMoatCenters.Count>0) {
                // Atomic whole-3x3 drop: if ANY of a center's 9 tiles touches forbidden, drop ALL 9 tiles!
                var droppedCenters=new List<int>();
                foreach(int ck in BeltInfo.FlushMoatCenters) {
                    int cx=ck/Width, cy=ck%Width;
                    bool hit=false;
                    for(int dx=-1;dx<=1 && !hit;dx++)for(int dy=-1;dy<=1;dy++) {
                        int tx=cx+dx, ty=cy+dy;
                        if(!GameWorld.ContainsCoordinate(tx,ty) || forbidden.Contains(Key(tx,ty))) {hit=true;break;}
                    }
                    if(hit)droppedCenters.Add(ck);
                }
                if(droppedCenters.Count>0) {
                    for(int i=0;i<droppedCenters.Count;i++) BeltInfo.FlushMoatCenters.Remove(droppedCenters[i]);
                    var rebuilt=new HashSet<int>();
                    foreach(int ck in BeltInfo.FlushMoatCenters) {
                        int cx=ck/Width, cy=ck%Width;
                        for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
                            if(GameWorld.ContainsCoordinate(cx+dx,cy+dy)) rebuilt.Add(Key(cx+dx,cy+dy));
                    }
                    foreach(int oldTile in BeltInfo.FlushMoatTiles) {
                        if(!rebuilt.Contains(oldTile)) {
                            byte role;
                            if(BeltInfo.RoleByKey.TryGetValue(oldTile,out role) && role==CastlePlanScratch.RoleFlushMoat)
                                BeltInfo.RoleByKey.Remove(oldTile);
                        }
                    }
                    BeltInfo.FlushMoatTiles.Clear();
                    BeltInfo.FlushMoatTiles.UnionWith(rebuilt);
                    if(flushMoatBelt!=null) {
                        flushMoatBelt.Clear();
                        flushMoatBelt.UnionWith(rebuilt);
                    }
                }
                BeltInfo.FlushMoatTiles.ExceptWith(forbidden);
                foreach(int fk in forbidden) {
                    byte role;
                    if(BeltInfo.RoleByKey.TryGetValue(fk,out role) && role==CastlePlanScratch.RoleFlushMoat)
                        BeltInfo.RoleByKey.Remove(fk);
                }
            }
            if(flushMoatBelt!=null)flushMoatBelt.ExceptWith(forbidden);
            if(Ring1Info!=null)Ring1Info.FlushMoatBelt.ExceptWith(forbidden);
        }
        public static string FormatUnionGroup(IEnumerable<Building> keeps)
        {
            if(keeps==null)return "";
            var seats=keeps.Select(k=>k.Owner).Distinct().OrderBy(o=>o).ToArray();
            return seats.Length<2 ? "" : "union-"+String.Join("-",seats);
        }
        public static string FormatDividerTag(IEnumerable<Building> keeps,int stage,bool hasDivider)
        {
            if(!hasDivider || keeps==null)return "";
            var seats=keeps.Select(k=>k.Owner).Distinct().OrderBy(o=>o).ToArray();
            return seats.Length<2 ? "" : "div-s"+stage+"-"+String.Join("-",seats);
        }
        public byte WallBeltRoleAt(int x,int y) {return BeltInfo==null || !GameWorld.ContainsCoordinate(x,y) ? CastlePlanScratch.RoleNone : BeltInfo.RoleAt(Key(x,y));}
        public bool IsWallBeltMasonry(int x,int y)
        {
            byte role=WallBeltRoleAt(x,y);
            return role==CastlePlanScratch.RoleTower || role==CastlePlanScratch.RoleCourse1 ||
                role==CastlePlanScratch.RoleCourse2 || role==CastlePlanScratch.RoleCourse3 || role==CastlePlanScratch.RoleCrenel;
        }
        public static bool IsAllowedImportMapper(int mapper)
        {
            for(int i=0;i<AllowedImportMappers.Length;i++) if(AllowedImportMappers[i]==mapper) return true;
            return false;
        }
        public static int HalfStoneCost(int tiles) { return tiles<=0 ? 0 : (tiles+1)/2; }
        internal bool IsOnBoundaryOutline(int x,int y)
        {
            if(interiorDist!=null) {
                int lx=x-interiorX0, ly=y-interiorY0;
                return lx>=0 && lx<interiorW && ly>=0 && ly<interiorH && interiorDist[ly*interiorW+lx]==1;
            }
            return (x==boundary.L || x==boundary.R) && y>=boundary.T && y<=boundary.B ||
                   (y==boundary.T || y==boundary.B) && x>=boundary.L && x<=boundary.R;
        }
        internal void PopulateFlushMoatBelt()
        {
            var belt=new HashSet<int>();
            var towerFootprints=new HashSet<int>();
            var blocked=new HashSet<int>();
            if(dividerExclusion!=null)blocked.UnionWith(dividerExclusion);
            foreach(var s in Sites) {
                if(s.DividerSite) {
                    int pad=GateMapper(s.Mapper) ? 4 : 2;
                    for(int dx=-pad;dx<=pad;dx++)for(int dy=-pad;dy<=pad;dy++)
                        if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))blocked.Add(Key(s.X+dx,s.Y+dy));
                    continue;
                }
                if(s.Mapper==110 || s.Mapper==113 || s.Mapper==RoundTowerMapper) {
                    int lo=(s.Mapper==113 || s.Mapper==RoundTowerMapper)?-3:-1,hi=(s.Mapper==113 || s.Mapper==RoundTowerMapper)?2:1;
                    for(int dx=lo;dx<=hi;dx++)for(int dy=lo;dy<=hi;dy++)
                        if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))towerFootprints.Add(Key(s.X+dx,s.Y+dy));
                } else if(GateMapper(s.Mapper)) {
                    int nx=s.X<=boundary.L?-1:s.X>=boundary.R?1:0,ny=s.Y<=boundary.T?-1:s.Y>=boundary.B?1:0;
                    if(nx==0 && ny==0) {
                        for(int dx=-5;dx<=5;dx++)for(int dy=-5;dy<=5;dy++)
                            if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))blocked.Add(Key(s.X+dx,s.Y+dy));
                    } else {
                        int px=-ny,py=nx;
                        for(int fwd=-5;fwd<=10;fwd++)for(int lat=-2;lat<=2;lat++) {
                            int ax=s.X+nx*fwd+px*lat,ay=s.Y+ny*fwd+py*lat;
                            if(GameWorld.ContainsCoordinate(ax,ay))blocked.Add(Key(ax,ay));
                        }
                    }
                } else if(s.Mapper==27) {
                    int sx=Math.Sign(s.EndX-s.X),sy=Math.Sign(s.EndY-s.Y);
                    int len=Math.Max(Math.Abs(s.EndX-s.X),Math.Abs(s.EndY-s.Y));
                    for(int i=0;i<=len;i++)for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++) {
                        int ax=s.X+i*sx+dx,ay=s.Y+i*sy+dy;
                        if(GameWorld.ContainsCoordinate(ax,ay))blocked.Add(Key(ax,ay));
                    }
                }
            }
            foreach(var w in Sites) {
                if(w.Mapper!=25 || w.TowerAccess || w.DividerSite)continue;
                int nx=w.X<=boundary.L?-1:w.X>=boundary.R?1:0;
                int ny=w.Y<=boundary.T?-1:w.Y>=boundary.B?1:0;
                if(nx==0 && ny==0)continue;
                if(nx!=0) {
                    for(int d=1;d<=3;d++) {
                        int ox=w.X+d*nx,oy=w.Y;
                        if(!GameWorld.ContainsCoordinate(ox,oy))continue;
                        if(ox>=boundary.L && ox<=boundary.R && oy>=boundary.T && oy<=boundary.B)continue;
                        int ok=Key(ox,oy);
                        if(!towerFootprints.Contains(ok) && !blocked.Contains(ok))belt.Add(ok);
                    }
                }
                if(ny!=0) {
                    for(int d=1;d<=3;d++) {
                        int ox=w.X,oy=w.Y+d*ny;
                        if(!GameWorld.ContainsCoordinate(ox,oy))continue;
                        if(ox>=boundary.L && ox<=boundary.R && oy>=boundary.T && oy<=boundary.B)continue;
                        int ok=Key(ox,oy);
                        if(!towerFootprints.Contains(ok) && !blocked.Contains(ok))belt.Add(ok);
                    }
                }
            }
            foreach(var t in Sites) {
                if(t.Mapper!=110 && t.Mapper!=113)continue;
                int lo=t.Mapper==113?-3:-1,hi=t.Mapper==113?2:1;
                for(int dx=lo-3;dx<=hi+3;dx++)for(int dy=lo-3;dy<=hi+3;dy++) {
                    if(dx>=lo && dx<=hi && dy>=lo && dy<=hi)continue;
                    int ox=t.X+dx,oy=t.Y+dy;
                    if(!GameWorld.ContainsCoordinate(ox,oy))continue;
                    if(ox>=boundary.L && ox<=boundary.R && oy>=boundary.T && oy<=boundary.B)continue;
                    int ok=Key(ox,oy);
                    if(!towerFootprints.Contains(ok) && !blocked.Contains(ok))belt.Add(ok);
                }
            }
            flushMoatBelt=belt;
        }
        public static int MaxWallRadiusForMap(int mapSize) {return mapSize>0 && mapSize<=400 ? WallRadiusCap400 : 105;}
        public static bool WithinWallRadiusCap(int x,int y,IList<Building> keeps,int mapSize)
        {
            if(mapSize<=0 || mapSize>400 || keeps==null || keeps.Count==0)return true;
            for(int i=0;i<keeps.Count;i++)
                if(Math.Abs(x-keeps[i].X)<=WallRadiusCap400 && Math.Abs(y-keeps[i].Y)<=WallRadiusCap400)return true;
            return false;
        }

        // Preserve the surveyed roads and the tower's assigned builder when another
        // helper adopts a plan. Re-surveying after construction can change both.
        public string Export()
        {
            Dictionary<Site, int> exportIndex;
            var exportSites = BuildExportSiteList(Sites, out exportIndex);
            bool useV4 = IsLushMap || (innerFarmReserve != null && innerFarmReserve.Count > 0);
            bool useV3 = !useV4 && (PlanStage > 0 || !String.IsNullOrEmpty(UnionGroup) || !String.IsNullOrEmpty(DividerTag) ||
                exportSites.Any(s => s.DividerSite || s.AssignedOwner != 0));
            bool useV2 = !useV4 && !useV3 && (interiorDist != null || exportSites.Any(s => s.OutX != 0 || s.OutY != 0 || s.BeltRole != 0));
            int version = useV4 ? 4 : (useV3 ? 3 : (useV2 ? 2 : 1));
            using(var stream=new MemoryStream()) {
                using(var output=new BinaryWriter(stream)) {
                    output.Write(version);
                    output.Write(boundary.L); output.Write(boundary.R);
                    output.Write(boundary.T); output.Write(boundary.B);
                    output.Write(NaturalTiles); output.Write(ExistingWallTiles);
                    output.Write(Keeps.Count);
                    foreach(var keep in Keeps.OrderBy(k=>k.Owner)) {
                        output.Write(keep.Owner); output.Write(keep.X); output.Write(keep.Y);
                    }
                    output.Write(exportSites.Count);
                    foreach(var site in exportSites) {
                        output.Write(site.X); output.Write(site.Y); output.Write(site.Mapper);
                        output.Write(site.EndX); output.Write(site.EndY);
                        output.Write(site.KeepPost); output.Write(site.TowerAccess);
                        int towerIdx=-1;
                        if(site.ForTower!=null) {
                            int mapped;
                            if(exportIndex.TryGetValue(site.ForTower,out mapped)) towerIdx=mapped;
                        }
                        output.Write(towerIdx);
                        if(version>=2) {
                            output.Write((sbyte)site.OutX);
                            output.Write((sbyte)site.OutY);
                            output.Write(site.BeltRole);
                        }
                        if(version>=3) {
                            output.Write(site.DividerSite);
                            output.Write(site.AssignedOwner);
                        }
                    }
                    output.Write(reserved.Count);
                    foreach(int cell in reserved.OrderBy(p=>p)) output.Write(cell);
                    if(version>=2) {
                        bool hasInterior = interiorDist != null;
                        output.Write(hasInterior);
                        if(hasInterior) {
                            output.Write(interiorX0); output.Write(interiorY0);
                            output.Write(interiorW); output.Write(interiorH);
                            output.Write(interiorDist.Length);
                            output.Write(interiorDist);
                        }
                    }
                    if(version>=3) {
                        output.Write(PlanStage);
                        output.Write(UnionGroup ?? "");
                        output.Write(DividerTag ?? "");
                    }
                    if(version>=4) {
                        output.Write(IsLushMap);
                        int farmCount = innerFarmReserve != null ? innerFarmReserve.Count : 0;
                        output.Write(farmCount);
                        if(farmCount > 0)
                            foreach(int cell in innerFarmReserve.OrderBy(p=>p)) output.Write(cell);
                    }
                    output.Flush();
                    return Convert.ToBase64String(stream.ToArray());
                }
            }
        }

        public static TeamEnclosure Import(string text,List<Building> keeps)
        {
            if(text==null || text.Length>4000000) throw new InvalidDataException("Invalid enclosure data.");
            using(var stream=new MemoryStream(Convert.FromBase64String(text)))
            using(var input=new BinaryReader(stream)) {
                int version=input.ReadInt32();
                if(version!=1 && version!=2 && version!=3 && version!=4) throw new InvalidDataException("Unknown enclosure format.");
                var result=new TeamEnclosure(keeps.OrderBy(k=>k.Owner).ToList());
                result.boundary=new Bounds{L=input.ReadInt32(),R=input.ReadInt32(),T=input.ReadInt32(),B=input.ReadInt32()};
                var b=result.boundary;
                if(b.L<0 || b.T<0 || b.R>=Width || b.B>=Width || b.L>=b.R || b.T>=b.B)
                    throw new InvalidDataException("Invalid enclosure bounds.");
                result.NaturalTiles=input.ReadInt32(); result.ExistingWallTiles=input.ReadInt32();
                if(input.ReadInt32()!=result.Keeps.Count) throw new InvalidDataException("Enclosure members changed.");
                foreach(var keep in result.Keeps)
                    if(input.ReadInt32()!=keep.Owner || input.ReadInt32()!=keep.X || input.ReadInt32()!=keep.Y)
                        throw new InvalidDataException("Enclosure keep changed.");
                int count=input.ReadInt32();
                if(count<1 || count>20000) throw new InvalidDataException("Invalid enclosure sites.");
                var anchors=new int[count];
                for(int i=0;i<count;i++) {
                    var site=new Site{X=input.ReadInt32(),Y=input.ReadInt32(),Mapper=input.ReadInt32(),
                        EndX=input.ReadInt32(),EndY=input.ReadInt32(),KeepPost=input.ReadBoolean(),TowerAccess=input.ReadBoolean()};
                    anchors[i]=input.ReadInt32();
                    if(version>=2) {
                        site.OutX=input.ReadSByte();
                        site.OutY=input.ReadSByte();
                        site.BeltRole=input.ReadByte();
                    }
                    if(version>=3) {
                        site.DividerSite=input.ReadBoolean();
                        site.AssignedOwner=input.ReadInt32();
                        if(site.AssignedOwner<0 || site.AssignedOwner>8)
                            throw new InvalidDataException("Invalid enclosure site owner.");
                    }
                    if(!GameWorld.ContainsCoordinate(site.X,site.Y) || anchors[i]<-1 || anchors[i]>=count ||
                        !IsAllowedImportMapper(site.Mapper))
                        throw new InvalidDataException("Invalid enclosure site.");
                    result.Sites.Add(site);
                }
                for(int i=0;i<count;i++) if(anchors[i]>=0) result.Sites[i].ForTower=result.Sites[anchors[i]];
                result.DeduplicateSites();
                int reservations=input.ReadInt32();
                if(reservations<0 || reservations>Width*Width) throw new InvalidDataException("Invalid enclosure roads.");
                for(int i=0;i<reservations;i++) {
                    int cell=input.ReadInt32();
                    if(cell<0 || cell>=Width*Width) throw new InvalidDataException("Invalid enclosure road.");
                    result.reserved.Add(cell);
                }
                if(version>=2) {
                    bool hasInterior=input.ReadBoolean();
                    if(hasInterior) {
                        result.interiorX0=input.ReadInt32();
                        result.interiorY0=input.ReadInt32();
                        result.interiorW=input.ReadInt32();
                        result.interiorH=input.ReadInt32();
                        int len=input.ReadInt32();
                        if(result.interiorW<=0 || result.interiorH<=0 || result.interiorW>CastlePlanScratch.MaxW ||
                            result.interiorH>CastlePlanScratch.MaxW || len!=result.interiorW*result.interiorH)
                            throw new InvalidDataException("Invalid enclosure interior mask.");
                        result.interiorDist=input.ReadBytes(len);
                        if(result.interiorDist.Length!=len)
                            throw new InvalidDataException("Truncated enclosure interior mask.");
                    }
                }
                if(version>=3) {
                    int stage=input.ReadInt32();
                    if(stage<0 || stage>3) throw new InvalidDataException("Invalid enclosure stage.");
                    string uGroup=input.ReadString();
                    string dTag=input.ReadString();
                    if(uGroup.Length>64 || dTag.Length>64) throw new InvalidDataException("Invalid enclosure metadata.");
                    result.PlanStage=stage;
                    result.UnionGroup=uGroup;
                    result.DividerTag=dTag;
                }
                if(version>=4) {
                    result.IsLushMap=input.ReadBoolean();
                    int farmCount=input.ReadInt32();
                    if(farmCount<0 || farmCount>2000) throw new InvalidDataException("Invalid enclosure farm reserve.");
                    for(int i=0;i<farmCount;i++) {
                        int cell=input.ReadInt32();
                        if(cell<0 || cell>=Width*Width) throw new InvalidDataException("Invalid enclosure farm tile.");
                        result.InnerFarmReserve.Add(cell);
                    }
                }
                if(stream.Position!=stream.Length) throw new InvalidDataException("Trailing enclosure data.");
                result.PopulateDividerExclusion();
                result.PopulateFlushMoatBelt();
                if(result.innerFarmReserve!=null && result.innerFarmReserve.Count>0)
                    result.ExcludeFlushMoatTiles(result.innerFarmReserve);
                return result;
            }
        }

        public bool IsContourTile(int x,int y)
        {
            if(!GameWorld.ContainsCoordinate(x,y))return false;
            if(interiorDist!=null) {
                int lx=x-interiorX0, ly=y-interiorY0;
                if(lx<0 || lx>=interiorW || ly<0 || ly>=interiorH)return false;
                if(interiorDist[ly*interiorW+lx]!=1)return false;
                return lx==0 || lx==interiorW-1 || ly==0 || ly==interiorH-1 ||
                    interiorDist[ly*interiorW+lx-1]==0 || interiorDist[ly*interiorW+lx+1]==0 ||
                    interiorDist[(ly-1)*interiorW+lx]==0 || interiorDist[(ly+1)*interiorW+lx]==0;
            }
            return IsOnBoundaryOutline(x,y);
        }

        public bool TowerCoversContourGap(int cx,int cy,int mapper,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            if(mapper!=110 && mapper!=113 && mapper!=RoundTowerMapper)return false;
            int lo,hi; ProjectingTowerFootprintBounds(mapper,out lo,out hi);
            var survey=buildings!=null && read!=null ? new Survey(read,buildings,Keeps,alliedOwners) : null;
            for(int dx=lo;dx<=hi;dx++)for(int dy=lo;dy<=hi;dy++) {
                int tx=cx+dx, ty=cy+dy;
                if(!IsContourTile(tx,ty))continue;
                if(Sites.Any(s=>(s.Mapper==25 && !s.TowerAccess && s.X==tx && s.Y==ty) ||
                    (GateMapper(s.Mapper) && Distance(s.X,s.Y,tx,ty)<=GateHalfExtent(s.Mapper))))continue;
                if(read!=null) {
                    var t=read(tx,ty);
                    if(NaturalBarrier(t) || (survey!=null && survey.Friendly(t)))continue;
                }
                return true;
            }
            return false;
        }

        public int RestoreContourWallsForRemovedTower(Site post,Func<int,int,E.LogicDebugInfo> read)
        {
            if(post==null || (post.Mapper!=110 && post.Mapper!=113 && post.Mapper!=RoundTowerMapper))return 0;
            int lo,hi; ProjectingTowerFootprintBounds(post.Mapper,out lo,out hi);
            int restored=0;
            for(int dx=lo;dx<=hi;dx++)for(int dy=lo;dy<=hi;dy++) {
                int tx=post.X+dx, ty=post.Y+dy;
                if(!GameWorld.ContainsCoordinate(tx,ty))continue;
                bool onContour=IsContourTile(tx,ty) || (tx==post.X && ty==post.Y && IsOnBoundaryOutline(tx,ty));
                if(!onContour)continue;
                if(Sites.Any(s=>GateMapper(s.Mapper) && Distance(s.X,s.Y,tx,ty)<=GateHalfExtent(s.Mapper)))continue;
                if(Sites.Any(s=>s.Mapper==25 && !s.TowerAccess && s.X==tx && s.Y==ty))continue;
                if(read!=null && NaturalBarrier(read(tx,ty)))continue;
                var existingWall=Sites.FirstOrDefault(s=>s.Mapper==25 && s.X==tx && s.Y==ty);
                Site wallSite;
                if(existingWall!=null) {
                    // Promote overlapping TowerAccess wall in-place to a plain contour wall instead of duplicating (tx, ty, 25).
                    existingWall.TowerAccess=false;
                    existingWall.ForTower=null;
                    existingWall.DividerSite=false;
                    if(BeltInfo!=null) existingWall.BeltRole=CastlePlanScratch.RoleCourse1;
                    wallSite=existingWall;
                } else {
                    wallSite=new Site{X=tx,Y=ty,Mapper=25,BeltRole=BeltInfo!=null ? CastlePlanScratch.RoleCourse1 : (byte)0};
                    Sites.Add(wallSite);
                }
                if(BeltInfo!=null) {
                    int k=Key(tx,ty);
                    BeltInfo.TowerTiles.Remove(k);
                    if(BeltInfo.Course1Tiles.Add(k)) BeltInfo.Course1Sites.Add(wallSite);
                    BeltInfo.MasonryTiles.Add(k);
                    BeltInfo.RoleByKey[k]=CastlePlanScratch.RoleCourse1;
                }
                restored++;
            }
            DeduplicateSites();
            return restored;
        }

        public bool IsClosed(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            return SitesClosed(Sites.Where(p=>!p.TowerAccess && (p.Mapper==25 || GateMapper(p.Mapper))),buildings,read);
        }
        public bool IsOuterClosed(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            return SitesClosed(Sites.Where(p=>!p.TowerAccess && !p.DividerSite && (p.Mapper==25 || GateMapper(p.Mapper))),buildings,read);
        }
        public bool IsDividerClosed(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var divSites=Sites.Where(p=>p.DividerSite && !p.TowerAccess && (p.Mapper==25 || GateMapper(p.Mapper))).ToList();
            return divSites.Count>0 && SitesClosed(divSites,buildings,read);
        }
        private bool SitesClosed(IEnumerable<Site> targetSites,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var survey=new Survey(read,buildings,Keeps,alliedOwners);
            bool sawGate=false;
            foreach(var site in targetSites) {
                if(site.Mapper==25) {
                    var tile=survey.Tile(site.X,site.Y);
                    if(!NaturalBarrier(tile) && !survey.Friendly(tile)) return false;
                } else {
                    sawGate=true;
                    int maxDist=(site.Mapper==LargeGateNSMapper || site.Mapper==LargeGateEWMapper) ? 4 : 3;
                    if(!survey.Forts.Values.Any(f=>Gate(f.Type) && Distance(f.X,f.Y,site.X,site.Y)<=maxDist)) return false;
                }
            }
            return sawGate;
        }
        // Only pass seats which actually run a wall-building controller. A native CPU
        // contributes its existing castle but cannot consume a player build order.
        public IEnumerable<Site> WorkFor(int seat, IEnumerable<int> activeBuilders)
        {
            var active=new HashSet<int>(activeBuilders);
            var builders=Keeps.Where(k=>active.Contains(k.Owner)).OrderBy(k=>k.Owner).ToList();
            if(!builders.Any(k=>k.Owner==seat)) yield break;
            var emitted=new List<Site>();
            var indexByKey=new Dictionary<SiteKey,int>();
            foreach(var site in Sites) {
                if(site==null)continue;
                bool assigned;
                if(site.AssignedOwner>0 && active.Contains(site.AssignedOwner) &&
                    builders.Any(k=>k.Owner==site.AssignedOwner)) {
                    assigned=site.AssignedOwner==seat;
                } else {
                    var anchor=site.ForTower ?? site;
                    var builder=builders.OrderBy(k=>Distance(k.X,k.Y,anchor.X,anchor.Y)).First();
                    assigned=builder.Owner==seat;
                }
                if(!assigned)continue;
                var key=new SiteKey(site.X,site.Y,site.Mapper);
                int idx;
                if(indexByKey.TryGetValue(key,out idx)) {
                    var prev=emitted[idx];
                    bool preferIncoming=(prev.Mapper==25 && prev.TowerAccess && !site.TowerAccess) ||
                        (prev.DividerSite && !site.DividerSite && prev.TowerAccess==site.TowerAccess);
                    if(preferIncoming) emitted[idx]=site;
                } else {
                    indexByKey[key]=emitted.Count;
                    emitted.Add(site);
                }
            }
            for(int i=0;i<emitted.Count;i++) yield return emitted[i];
        }
        public static bool Wall(E.LogicDebugInfo t)
        {
            // Headless wide matches can have a physical curtain wall before a sprite is available.
            // Note: DE 2.8.2 calibrated CRENAL=26 sets logic_layer & 0x200 and & 0x100 with height == dh + 98,
            // so Wall(t) returns true for crenels too; use Crenel(t) / SolidWall(t) to discriminate!
            return t.height_layer>t.default_height_layer &&
                (t.wall_gfx_layer!=0 || (t.structure_layer==0 && (t.logic_layer&WallLogicFlag)!=0));
        }
        public static bool Crenel(E.LogicDebugInfo t)
        {
            return t.structure_layer==0 && (t.logic_layer&CrenelFlag)!=0 && Wall(t);
        }
        public static bool SolidWall(E.LogicDebugInfo t)
        {
            return Wall(t) && !Crenel(t);
        }
        public static bool Gate(int type) {return type>=45 && type<=48 || type>=127 && type<=134;}
        public static bool Tower(int type) {return type>=74 && type<=78;}
        public static int FarmPlotWidth(int type)
        {
            if (type == 32 || type == 33) return 10; // Orchard (Apple Farm), Dairy Farm
            if (type == 30 || type == 31) return 9;  // Wheat Farm, Hops Farm
            return 0;
        }
        public static bool OnStandingFarmFootprint(IList<Building> buildings, int x, int y)
        {
            if (buildings == null) return false;
            for (int i = 0; i < buildings.Count; i++) {
                var b = buildings[i];
                if (b.Id <= 0) continue;
                int width = FarmPlotWidth(b.Type);
                if (width <= 0) continue;
                if (x >= b.X && x < b.X + width && y >= b.Y && y < b.Y + width)
                    return true;
            }
            return false;
        }
        public static bool Stair(E.LogicDebugInfo tile)
        {return tile.height_layer>tile.default_height_layer && tile.wall_gfx_layer!=0;}
        public static bool NaturalBarrier(E.LogicDebugInfo t)
        {
            if(t.structure_layer!=0 || t.path_connection_layer!=0 || Wall(t) || (t.logic_layer&Ford)!=0) return false;
            return (t.logic_layer&NaturalBarrierMask)!=0 || ((t.logic_layer&Cliff)!=0 && t.default_height_layer>0);
        }
        public static bool NaturalBarrierEx(E.LogicDebugInfo t) { return NaturalBarrier(t); }
        public static bool IsBuildableTile(E.LogicDebugInfo t)
        {
            return t.path_connection_layer>0 && t.structure_layer==0 && !Wall(t) &&
                (t.logic_layer&UnbuildableTerrainMask)==0 &&
                t.town_stone_value==0 && t.town_iron==0;
        }

        private sealed class Survey
        {
            private readonly Func<int,int,E.LogicDebugInfo> read;
            private readonly Dictionary<int,E.LogicDebugInfo> tiles=new Dictionary<int,E.LogicDebugInfo>();
            internal readonly Dictionary<int,Building> Forts;
            internal readonly HashSet<int> Owners;
            private readonly List<Bounds> farmFootprints;
            internal Survey(Func<int,int,E.LogicDebugInfo> read,IList<Building> buildings,List<Building> keeps,IEnumerable<int> extraFriendlyOwners=null)
            {
                this.read=read; Owners=new HashSet<int>(keeps.Select(b=>b.Owner));
                if(extraFriendlyOwners!=null)
                    foreach(int owner in extraFriendlyOwners)
                        if(owner>=1 && owner<=8) Owners.Add(owner);
                Forts=new Dictionary<int,Building>();
                foreach(var b in buildings) {
                    if(Owners.Contains(b.Owner) && (Gate(b.Type)||Tower(b.Type)))
                        Forts[b.Id]=b;
                }
                farmFootprints=new List<Bounds>();
                foreach(var b in buildings) {
                    if(b.Id<=0) continue;
                    int width=FarmPlotWidth(b.Type);
                    if(width<=0) continue;
                    farmFootprints.Add(new Bounds{L=b.X,R=b.X+width-1,T=b.Y,B=b.Y+width-1});
                }
            }
            internal bool FarmFootprint(int x,int y)
            {
                for(int i=0;i<farmFootprints.Count;i++) {
                    var f=farmFootprints[i];
                    if(x>=f.L && x<=f.R && y>=f.T && y<=f.B) return true;
                }
                return false;
            }
            internal E.LogicDebugInfo Tile(int x,int y)
            {
                if(!GameWorld.ContainsCoordinate(x,y)) return new E.LogicDebugInfo();
                int k=Key(x,y); E.LogicDebugInfo t;
                if(!tiles.TryGetValue(k,out t)) {t=read(x,y);tiles.Add(k,t);}
                return t;
            }
            internal bool Friendly(E.LogicDebugInfo t)
            {
                return Forts.ContainsKey(t.structure_layer) || Wall(t) && Owners.Contains(t.wall_owner_layer+1);
            }
            internal bool Open(int x,int y)
            {
                var t=Tile(x,y);
                return IsBuildableTile(t) && !FarmFootprint(x,y);
            }
            internal bool Edge(int x,int y) {var t=Tile(x,y);return NaturalBarrier(t)||Friendly(t)||Open(x,y);}
            internal bool Footprint(int x,int y,int radius)
            {
                for(int i=-radius;i<=radius;i++) for(int j=-radius;j<=radius;j++) if(!Open(x+i,y+j)) return false;
                return true;
            }
        }

        public static TeamEnclosure Plan(Building home,IEnumerable<Building> alliedKeeps,Building enemy,
            IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var nearby=alliedKeeps.Where(b=>b.Owner!=home.Owner && Distance(home.X,home.Y,b.X,b.Y)<=64)
                .OrderBy(b=>Distance(home.X,home.Y,b.X,b.Y)).ThenBy(b=>b.Owner);
            var keeps=new List<Building>{home};
            foreach(var keep in nearby)
                if(keeps.All(k=>Distance(k.X,k.Y,keep.X,keep.Y)<=96)) keeps.Add(keep);
            while(keeps.Count>=2) {
                var result=ForGroup(keeps.OrderBy(k=>k.Owner).ToList(),enemy,buildings,read);
                if(result!=null) return result;
                keeps.RemoveAt(keeps.Count-1);
            }
            return null;
        }

        public static List<Building> Cluster(Building home,IEnumerable<Building> alliedKeeps,int radius)
        {
            // Partition in stable seat order so two helpers agree on overlapping pairs.
            var remaining=alliedKeeps.Where(k=>k.Owner!=home.Owner).Concat(new[]{home}).OrderBy(k=>k.Owner).ToList();
            while(remaining.Count>0) {
                var group=new List<Building>{remaining[0]};
                foreach(var k in remaining.Skip(1))
                    if(group.All(a=>Distance(a.X,a.Y,k.X,k.Y)<=radius)) group.Add(k);
                if(group.Any(k=>k.Owner==home.Owner)) return group;
                remaining.RemoveAll(k=>group.Contains(k));
            }
            throw new ArgumentException("Home keep missing");
        }

        private struct InnerGateCorridor
        {
            internal int X, Y, Dx, Dy, Mapper;
        }

        private List<InnerGateCorridor> CollectInnerGates()
        {
            var result = new List<InnerGateCorridor>();
            foreach (var gate in Sites.Where(p => GateMapper(p.Mapper))) {
                int dx, dy;
                GateDirection(gate, out dx, out dy);
                if (dx == 0 && dy == 0) continue;
                result.Add(new InnerGateCorridor { X = gate.X, Y = gate.Y, Dx = dx, Dy = dy, Mapper = gate.Mapper });
            }
            return result;
        }

        public bool BlocksGateOutlet(int x, int y, bool includeGateBody = false)
        {
            foreach (var gate in Sites.Where(p => GateMapper(p.Mapper))) {
                int dx, dy;
                GateDirection(gate, out dx, out dy);
                if (dx == 0 && dy == 0) continue;
                int along = (x - gate.X) * dx + (y - gate.Y) * dy;
                int across = Math.Abs((x - gate.X) * dy - (y - gate.Y) * dx);
                if (across <= 4 && along >= -11 && along <= 11 && (includeGateBody || along != 0))
                    return true;
            }
            return false;
        }

        public bool BlocksImmediateGateDoorway(int x, int y, bool includeGateBody = false)
        {
            foreach (var gate in Sites.Where(p => GateMapper(p.Mapper))) {
                int dx, dy;
                GateDirection(gate, out dx, out dy);
                if (dx == 0 && dy == 0) continue;
                int along = (x - gate.X) * dx + (y - gate.Y) * dy;
                int across = Math.Abs((x - gate.X) * dy - (y - gate.Y) * dx);
                if (across <= 3 && along >= -5 && along <= 5 && (includeGateBody || along != 0))
                    return true;
            }
            return false;
        }

        private static bool BlocksInnerGateOutlet(int x, int y, List<InnerGateCorridor> innerGates, bool allowReusedAxis)
        {
            if (innerGates == null || innerGates.Count == 0) return false;
            for (int i = 0; i < innerGates.Count; i++) {
                var ig = innerGates[i];
                int along = (x - ig.X) * ig.Dx + (y - ig.Y) * ig.Dy;
                int across = Math.Abs((x - ig.X) * ig.Dy - (y - ig.Y) * ig.Dx);
                if (across > 4) continue;
                if (along >= 1 && along <= 11 || along >= -11 && along <= -1) return true;
                if (!allowReusedAxis && along == 0 && across <= 3) return true;
            }
            return false;
        }

        private static bool EdgeClear(Survey s, int x, int y, List<InnerGateCorridor> innerGates)
        {
            return s.Edge(x, y) && !BlocksInnerGateOutlet(x, y, innerGates, true);
        }

        private static bool StepLinked(int x, int y, int nx, int ny, E.LogicDebugInfo from, E.LogicDebugInfo to)
        {
            if (!GroundLink(x, y, nx, ny, from, to)) return false;
            if (from.path_linkage_layer != 0 && to.structure_layer == 0 && to.path_linkage_layer == 0) return false;
            if (to.path_linkage_layer != 0 && from.structure_layer == 0 && from.path_linkage_layer == 0) return false;
            if (Math.Abs(from.default_height_layer - to.default_height_layer) > 16) return false;
            return true;
        }

        private struct Bounds
        {
            internal int L,R,T,B;
            internal bool ClearSide(Survey survey,int side,int at,List<InnerGateCorridor> innerGates=null)
            {
                if(side<2) {for(int y=T;y<=B;y++) if(!EdgeClear(survey,at,y,innerGates)) return false;}
                else {for(int x=L;x<=R;x++) if(!EdgeClear(survey,x,at,innerGates)) return false;}
                return true;
            }
            internal IEnumerable<int> Outline()
            {
                for(int x=L;x<=R;x++){yield return Key(x,T);yield return Key(x,B);}
                for(int y=T+1;y<B;y++){yield return Key(L,y);yield return Key(R,y);}
            }
        }

        private static Bounds CurtainBounds(TeamEnclosure previous)
        {
            var old = previous.boundary;
            var curtainSites = previous.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess || GateMapper(p.Mapper)).ToList();
            if (curtainSites.Count > 0) {
                old.L = Math.Min(old.L, curtainSites.Min(p => p.X));
                old.R = Math.Max(old.R, curtainSites.Max(p => p.X));
                old.T = Math.Min(old.T, curtainSites.Min(p => p.Y));
                old.B = Math.Max(old.B, curtainSites.Max(p => p.Y));
            }
            return old;
        }

        private static TeamEnclosure ForGroup(List<Building> keeps,Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var min=new Bounds{L=keeps.Min(b=>b.X)-12,R=keeps.Max(b=>b.X)+12,T=keeps.Min(b=>b.Y)-12,B=keeps.Max(b=>b.Y)+12};
            return Around(keeps,enemy,buildings,read,min,false);
        }

        // Grow beyond the last curtain on all sides. Refuse a site that would put
        // another settlement inside the perimeter or block the route to our gate.
        public static TeamEnclosure Outer(List<Building> keeps,Building enemy,IList<Building> buildings,
            Func<int,int,E.LogicDebugInfo> read,TeamEnclosure previous,int radius,bool artillery=false,bool workerGates=false)
        {
            return OuterFiltered(keeps,enemy,buildings,read,previous,radius,artillery,workerGates,null);
        }

        private static TeamEnclosure OuterFiltered(List<Building> keeps,Building enemy,IList<Building> buildings,
            Func<int,int,E.LogicDebugInfo> read,TeamEnclosure previous,int radius,bool artillery,bool workerGates,
            Func<TeamEnclosure,bool> accept)
        {
            if(keeps.Count==0 || enemy==null) return null;
            var min=new Bounds{L=keeps.Min(k=>k.X)-radius,R=keeps.Max(k=>k.X)+radius,
                T=keeps.Min(k=>k.Y)-radius,B=keeps.Max(k=>k.Y)+radius};
            if(previous!=null) {
                var old=CurtainBounds(previous);
                int pad=previous.Sites.Any(p=>GateMapper(p.Mapper)) ? 12 : 7;
                min.L=Math.Min(min.L,old.L-pad); min.R=Math.Max(min.R,old.R+pad);
                min.T=Math.Min(min.T,old.T-pad); min.B=Math.Max(min.B,old.B+pad);
            }
            var ring=Around(keeps,enemy,buildings,read,min,true,artillery,workerGates,previous);
            if(ring!=null && (accept==null || accept(ring))) return ring;
            // A whole square may run into farms, fords or the build boundary. Try growing
            // one district at a time, keeping the earlier curtain inside the new outline
            // without offsetting unexpanded sides onto projecting lookouts across inner gates.
            var core=previous!=null ? CurtainBounds(previous) : new Bounds{L=keeps.Min(k=>k.X)-13,
                R=keeps.Max(k=>k.X)+13,T=keeps.Min(k=>k.Y)-13,B=keeps.Max(k=>k.Y)+13};
            TeamEnclosure best=null;
            int grow=Math.Max(12,radius-10);
            for(int side=0;side<4;side++) {
                var district=core;
                if(side==0)district.L-=grow; else if(side==1)district.R+=grow;
                else if(side==2)district.T-=grow; else district.B+=grow;
                var candidate=Around(keeps,enemy,buildings,read,district,true,artillery,workerGates,previous);
                if(candidate!=null && (accept==null || accept(candidate)) &&
                    (best==null || candidate.Sites.Count-candidate.ExistingWallTiles <
                    best.Sites.Count-best.ExistingWallTiles)) best=candidate;
            }
            return best;
        }

        private static TeamEnclosure Around(List<Building> keeps,Building enemy,IList<Building> buildings,
            Func<int,int,E.LogicDebugInfo> read,Bounds min,bool outer,bool artillery=false,bool workerGates=false,
            TeamEnclosure previous=null)
        {
            var s=new Survey(read,buildings,keeps);
            var innerGates=previous!=null ? previous.CollectInnerGates() : null;
            // A future courtyard needs a little room around the keep even with no prebuilt castle.
            var box=min;
            for(;;) {
                if(box.L<5 || box.T<5 || box.R>=Width-5 || box.B>=Width-5 ||
                    min.L-box.L>36 || box.R-min.R>36 || min.T-box.T>36 || box.B-min.B>36) return null;
                bool west=box.ClearSide(s,0,box.L,innerGates),east=box.ClearSide(s,1,box.R,innerGates);
                bool north=box.ClearSide(s,2,box.T,innerGates),south=box.ClearSide(s,3,box.B,innerGates);
                if(west&&east&&north&&south) break;
                if(!west)box.L--; if(!east)box.R++; if(!north)box.T--; if(!south)box.B++;
            }
            // Move a clear side onto a nearby bank or stretch of an allied curtain.
            // Compare the entire outline, so extra stone at both ends counts too.
            for(int side=0;side<4;side++) {
                var best=box; int bestCost=Cost(box,s,innerGates);
                for(int shift=1;shift<=18;shift++) {
                    var b=box;
                    switch(side){case 0:b.L-=shift;break;case 1:b.R+=shift;break;case 2:b.T-=shift;break;default:b.B+=shift;break;}
                    if(b.L<5||b.T<5||b.R>=Width-5||b.B>=Width-5) break;
                    int cost=Cost(b,s,innerGates);
                    if(cost<bestCost) {best=b;bestCost=cost;}
                }
                box=best;
            }
            if(outer && buildings.Any(k=>k.Type>=40 && k.Type<=44 && !s.Owners.Contains(k.Owner) &&
                k.X>=box.L-5 && k.X<=box.R+5 && k.Y>=box.T-5 && k.Y<=box.B+5)) return null;
            var plan=new TeamEnclosure(keeps);
            return plan.CompletePlan(box,s,enemy,artillery,workerGates,buildings,previous) ? plan : null;
        }
        private static int Cost(Bounds b,Survey s,List<InnerGateCorridor> innerGates=null)
        {
            int cost=0;
            foreach(int p in b.Outline()) {
                int x=p/Width,y=p%Width;
                if(!EdgeClear(s,x,y,innerGates)) return int.MaxValue;
                if(!NaturalBarrier(s.Tile(x,y)) && !s.Friendly(s.Tile(x,y))) cost++;
            }
            return cost;
        }

        // Refresh an unbuilt survey after farms and mines reveal their work routes.
        // Keep the existing boundary so the reserved castle area remains stable.
        public TeamEnclosure WithWorkerGates(Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var survey=new Survey(read,buildings,Keeps);
            if(boundary.Outline().Any(p=>!survey.Edge(p/Width,p%Width)))return this;
            var result=new TeamEnclosure(Keeps);
            // A constrained Frontier survey may fit only small lookouts. Keep
            // its projecting candidate when worker roads trigger a re-survey.
            bool artillery=Sites.Any(site=>site.Mapper==113 || site.Mapper==110 && !site.KeepPost &&
                (site.X<boundary.L || site.X>boundary.R || site.Y<boundary.T || site.Y>boundary.B));
            return result.CompletePlan(boundary,survey,enemy,artillery,true,buildings) ? result : this;
        }

        private static int GateSide(Bounds b,int x,int y)
        {return x==b.L ? 0 : x==b.R ? 1 : y==b.T ? 2 : 3;}

        public void GateDirection(Site gate,out int dx,out int dy)
        {
            if(gate.OutX!=0 || gate.OutY!=0) { dx=gate.OutX; dy=gate.OutY; return; }
            bool ew = gate.Mapper==145 || gate.Mapper==LargeGateEWMapper;
            bool ns = gate.Mapper==144 || gate.Mapper==LargeGateNSMapper;
            if(interiorDist!=null && (ew || ns)) {
                if(ew) {
                    bool posIn = ContainsInterior(gate.X+2, gate.Y, 0);
                    bool negIn = ContainsInterior(gate.X-2, gate.Y, 0);
                    dx = posIn && !negIn ? -1 : negIn && !posIn ? 1 : (gate.X-boundary.L < boundary.R-gate.X ? -1 : 1);
                    dy = 0;
                    return;
                }
                bool botIn = ContainsInterior(gate.X, gate.Y+2, 0);
                bool topIn = ContainsInterior(gate.X, gate.Y-2, 0);
                dx = 0;
                dy = botIn && !topIn ? -1 : topIn && !botIn ? 1 : (gate.Y-boundary.T < boundary.B-gate.Y ? -1 : 1);
                return;
            }
            dx=ew ? (gate.X==boundary.L?-1:1) : 0;
            dy=ns ? (gate.Y==boundary.T?-1:1) : 0;
        }

        private static bool GateFootprintWalkable(E.LogicDebugInfo tile, Survey survey, bool allowOpenGate)
        {
            if (tile.path_connection_layer <= 0 || (tile.logic_layer & (River | Sea | Cliff | 0x4000 | 0x40000000)) != 0)
                return false;
            Building fort;
            bool openGate = allowOpenGate && tile.structure_layer != 0 &&
                survey.Forts.TryGetValue(tile.structure_layer, out fort) && Gate(fort.Type);
            if (openGate) return true;
            return tile.structure_layer == 0 && !Wall(tile) && tile.height_layer == tile.default_height_layer;
        }

        private static bool GateExteriorReachable(Bounds b, Survey s, int gx, int gy, int nx, int ny)
        {
            int startX = gx + 4 * nx, startY = gy + 4 * ny;
            int outletX = gx + 7 * nx, outletY = gy + 7 * ny;
            if (!GameWorld.ContainsCoordinate(startX, startY) || !GameWorld.ContainsCoordinate(outletX, outletY))
                return false;
            int start = Key(startX, startY), outlet = Key(outletX, outletY);
            if (!GateFootprintWalkable(s.Tile(startX, startY), s, false)) return false;
            var visited = new HashSet<int> { start };
            var queue = new Queue<int>();
            queue.Enqueue(start);
            bool sawOutlet = start == outlet, far = false;
            while (queue.Count > 0 && visited.Count < 64) {
                int cell = queue.Dequeue(), cx = cell / Width, cy = cell % Width;
                if (cell == outlet) sawOutlet = true;
                if (Distance(cx, cy, gx, gy) >= 10) far = true;
                if (sawOutlet && (far || visited.Count >= 24)) return true;
                var cur = s.Tile(cx, cy);
                foreach (int offset in Neighbours) {
                    int next = cell + offset, px = next / Width, py = next % Width;
                    if (Math.Abs(px - cx) + Math.Abs(py - cy) != 1 || !GameWorld.ContainsCoordinate(px, py)) continue;
                    if (px >= b.L && px <= b.R && py >= b.T && py <= b.B) continue;
                    if (Distance(px, py, gx, gy) > 24 || visited.Contains(next)) continue;
                    var to = s.Tile(px, py);
                    if (!GateFootprintWalkable(to, s, true) || !StepLinked(cx, cy, px, py, cur, to)) continue;
                    visited.Add(next);
                    queue.Enqueue(next);
                }
            }
            return sawOutlet && (far || visited.Count >= 20);
        }

        private static bool GateSiteValid(Bounds b, Survey s, int x, int y, bool checkExterior)
        {
            bool vertical = x == b.L || x == b.R;
            if ((vertical ? Math.Min(y - b.T, b.B - y) : Math.Min(x - b.L, b.R - x)) < 6) return false;
            if (!s.Footprint(x, y, 3)) return false;
            int nx = x == b.L ? -1 : x == b.R ? 1 : 0, ny = y == b.T ? -1 : y == b.B ? 1 : 0;
            if (nx == 0 && ny == 0) return false;
            int gateHeight = s.Tile(x, y).default_height_layer;
            for (int dx = -2; dx <= 2; dx++) {
                for (int dy = -2; dy <= 2; dy++) {
                    var t = s.Tile(x + dx, y + dy);
                    if (t.default_height_layer != gateHeight || t.height_layer != t.default_height_layer ||
                        (t.logic_layer & (0x08 | 0x4000 | 0x20000000 | 0x40000000)) != 0) return false;
                }
            }
            for (int n = 4; n <= 8; n++) {
                int px = x + n * nx, py = y + n * ny;
                if (!GameWorld.ContainsCoordinate(px, py) || !GateFootprintWalkable(s.Tile(px, py), s, false)) return false;
            }
            int minD = -7;
            for (int n = -3; n >= -7; n--) {
                int px = x + n * nx, py = y + n * ny;
                if (!GameWorld.ContainsCoordinate(px, py) || px <= b.L || px >= b.R || py <= b.T || py >= b.B) {
                    if (n >= -3) return false;
                    minD = n + 1;
                    break;
                }
                if (!GateFootprintWalkable(s.Tile(px, py), s, n <= -5)) return false;
            }
            for (int d = minD; d < 8; d++) {
                int ax = x + d * nx, ay = y + d * ny, bx = ax + nx, by = ay + ny;
                if (!StepLinked(ax, ay, bx, by, s.Tile(ax, ay), s.Tile(bx, by))) return false;
            }
            return !checkExterior || GateExteriorReachable(b, s, x, y, nx, ny);
        }

        private List<int> ActiveWorkplaceCrossings(Bounds b, Survey survey, IList<Building> buildings, IList<Building> workplaces)
        {
            var crossings = new List<int>();
            if (workplaces == null || workplaces.Count == 0) return crossings;
            var realWorkplaces = workplaces.Where(w => w.Id > 0).ToList();
            if (realWorkplaces.Count == 0) return crossings;
            var openGates = new HashSet<int>(buildings.Where(p => survey.Owners.Contains(p.Owner) && Gate(p.Type)).Select(p => p.Id));
            var camps = new HashSet<int>(buildings.Where(p => p.Type == 55 && survey.Owners.Contains(p.Owner)).Select(p => p.Id));
            int[] foodTypes = FoodWorkplaceTypes;
            int[] resourceTypes = ResourceWorkplaceTypes;
            foreach (int owner in survey.Owners.OrderBy(o => o)) {
                var ownerKeep = Keeps.Where(k => k.Owner == owner).ToList();
                var pairs = new[] {
                    Tuple.Create(
                        buildings.Where(p => p.Owner == owner && p.Type == 19).ToList(),
                        realWorkplaces.Where(w => w.Owner == owner && foodTypes.Contains(w.Type)).ToList()),
                    Tuple.Create(
                        buildings.Where(p => p.Owner == owner && p.Type == 10).ToList(),
                        realWorkplaces.Where(w => w.Owner == owner && resourceTypes.Contains(w.Type)).ToList())
                };
                foreach (var pair in pairs) {
                    var groupWorkplaces = pair.Item2;
                    if (groupWorkplaces.Count == 0) continue;
                    var destinations = pair.Item1.Count > 0 ? pair.Item1 : ownerKeep;
                    if (destinations.Count == 0) continue;
                    int minX = Math.Max(1, Math.Min(b.L, Math.Min(destinations.Min(d => d.X), groupWorkplaces.Min(w => w.X))) - 32);
                    int maxX = Math.Min(Width - 2, Math.Max(b.R, Math.Max(destinations.Max(d => d.X), groupWorkplaces.Max(w => w.X))) + 32);
                    int minY = Math.Max(1, Math.Min(b.T, Math.Min(destinations.Min(d => d.Y), groupWorkplaces.Min(w => w.Y))) - 32);
                    int maxY = Math.Min(Width - 2, Math.Max(b.B, Math.Max(destinations.Max(d => d.Y), groupWorkplaces.Max(w => w.Y))) + 32);
                    var prev = new Dictionary<int, int>();
                    var queue = new Queue<int>();
                    foreach (var dest in destinations) {
                        foreach (int cell in CollectBuildingAccessTiles(dest, minX, maxX, minY, maxY, survey.Tile, openGates, camps)) {
                            if (!prev.ContainsKey(cell)) { prev.Add(cell, -1); queue.Enqueue(cell); }
                        }
                    }
                    while (queue.Count > 0 && prev.Count < 80000) {
                        int cell = queue.Dequeue(), cx = cell / Width, cy = cell % Width;
                        var cur = survey.Tile(cx, cy);
                        foreach (int offset in Neighbours) {
                            int next = cell + offset, nx = next / Width, ny = next % Width;
                            if (Math.Abs(nx - cx) + Math.Abs(ny - cy) != 1 || nx < minX || nx > maxX || ny < minY || ny > maxY || prev.ContainsKey(next))
                                continue;
                            var to = survey.Tile(nx, ny);
                            if (!WorkplaceGroundWalkable(to, openGates, camps) || !StepLinked(cx, cy, nx, ny, cur, to)) continue;
                            prev.Add(next, cell);
                            queue.Enqueue(next);
                        }
                    }
                    foreach (var wp in groupWorkplaces) {
                        int bestCell = -1, bestDist = int.MaxValue;
                        foreach (int cell in CollectBuildingAccessTiles(wp, minX, maxX, minY, maxY, survey.Tile, openGates, camps)) {
                            if (!prev.ContainsKey(cell)) continue;
                            int d = Distance(cell / Width, cell % Width, wp.X + 1, wp.Y + 1);
                            if (d < bestDist) { bestDist = d; bestCell = cell; }
                        }
                        for (int cur = bestCell; cur != -1 && prev.ContainsKey(cur); cur = prev[cur]) {
                            int cx = cur / Width, cy = cur % Width;
                            if (cx >= b.L && cx <= b.R && cy >= b.T && cy <= b.B && (cx == b.L || cx == b.R || cy == b.T || cy == b.B)) {
                                if (!crossings.Contains(cur)) crossings.Add(cur);
                            }
                        }
                    }
                }
            }
            return crossings;
        }

        private void AddWorkerGates(Bounds b,Survey survey,Building enemy,IList<Building> buildings,
            List<KeyValuePair<int,int>> candidates,List<InnerGateCorridor> innerGates)
        {
            // Align verified pass-through outer gates with enclosed inner gates before general worker gates.
            if (innerGates != null && innerGates.Count > 0) {
                foreach (var ig in innerGates) {
                    int side = ig.Dx < 0 ? 0 : ig.Dx > 0 ? 1 : ig.Dy < 0 ? 2 : 3;
                    bool enclosed = side == 0 ? b.L < ig.X : side == 1 ? b.R > ig.X : side == 2 ? b.T < ig.Y : b.B > ig.Y;
                    if (!enclosed) continue;
                    var aligned = candidates.Where(c => GateSide(b, c.Key / Width, c.Key % Width) == side)
                        .OrderBy(c => side < 2 ? Math.Abs(c.Key % Width - ig.Y) : Math.Abs(c.Key / Width - ig.X))
                        .ThenBy(c => c.Key).Take(16);
                    foreach (var choice in aligned)
                        if (AddWorkerGate(b, survey, choice.Key, null)) break;
                }
            }
            var workplaces=buildings.Where(p=>survey.Owners.Contains(p.Owner) &&
                AllWorkplaceTypes.Contains(p.Type)).OrderBy(p=>p.Owner).ThenBy(p=>p.Id).ToList();
            var crossings = ActiveWorkplaceCrossings(b, survey, buildings, workplaces);
            for(int side=0;side<4;side++) {
                var sideCrossings = crossings.Where(c => GateSide(b, c / Width, c % Width) == side).ToList();
                var destinations=workplaces.Where(p=>side==0?p.X<b.L:side==1?p.X>b.R:side==2?p.Y<b.T:p.Y>b.B).ToList();
                if (sideCrossings.Count > 0) {
                    foreach (int cross in sideCrossings) {
                        int cx = cross / Width, cy = cross % Width;
                        if (Sites.Any(g => GateSide(b, g.X, g.Y) == side && Distance(g.X, g.Y, cx, cy) <= 14)) continue;
                        var nearCrossing = candidates.Where(c => GateSide(b, c.Key / Width, c.Key % Width) == side)
                            .OrderBy(c => Math.Abs(c.Key / Width - cx) + Math.Abs(c.Key % Width - cy))
                            .ThenBy(c => c.Key).Take(16);
                        foreach (var choice in nearCrossing)
                            if (AddWorkerGate(b, survey, choice.Key, null)) break;
                    }
                }
                if(Sites.Any(g=>GateSide(b,g.X,g.Y)==side))continue;
                if(destinations.Count==0)continue;
                var choices=candidates.Where(c=>GateSide(b,c.Key/Width,c.Key%Width)==side)
                    .OrderBy(c=>destinations.Min(p=>Math.Abs(c.Key/Width-p.X)+Math.Abs(c.Key%Width-p.Y)))
                    .ThenByDescending(c=>Distance(c.Key/Width,c.Key%Width,enemy.X,enemy.Y)).ThenBy(c=>c.Key).Take(16);
                foreach(var choice in choices)
                    if(AddWorkerGate(b,survey,choice.Key,destinations))break;
            }
            if(Sites.Count>=2)return;
            // A second usable way out protects a settlement whose workplaces are
            // still inside the first ring. Prefer the side away from the enemy.
            foreach(var choice in candidates.Where(c=>GateSide(b,c.Key/Width,c.Key%Width)!=GateSide(b,Sites[0].X,Sites[0].Y))
                .OrderByDescending(c=>Distance(c.Key/Width,c.Key%Width,enemy.X,enemy.Y)).ThenBy(c=>c.Key).Take(16))
                if(AddWorkerGate(b,survey,choice.Key,null))break;
        }

        private bool AddWorkerGate(Bounds b,Survey survey,int cell,List<Building> destinations)
        {
            int x=cell/Width,y=cell%Width;
            if(Sites.Any(g=>Distance(x,y,g.X,g.Y)<16))return false;
            int nx=x==b.L?-1:x==b.R?1:0,ny=y==b.T?-1:y==b.B?1:0;
            var saved=new HashSet<int>(reserved);
            if(!Approaches(b,survey,Key(x-3*nx,y-3*ny),new HashSet<int>(),true) ||
                destinations!=null && !WorkplaceApproach(b,survey,x+8*nx,y+8*ny,destinations)) {
                reserved.Clear();reserved.UnionWith(saved);return false;
            }
            Sites.Add(new Site{X=x,Y=y,Mapper=nx!=0?145:144});
            for(int i=-10;i<=10;i++) {
                int rx=x+i*nx,ry=y+i*ny;
                if(i<-7) {
                    if(Keeps.Any(k=>Distance(rx,ry,k.X+3,k.Y+3)<=12))continue;
                    Reserve(rx,ry,1);
                    continue;
                }
                Reserve(rx,ry,3);
            }
            return true;
        }

        private bool WorkplaceApproach(Bounds b,Survey survey,int x,int y,List<Building> destinations)
        {
            int start=Key(x,y),left=Math.Max(1,b.L-100),right=Math.Min(Width-2,b.R+100),
                top=Math.Max(1,b.T-100),bottom=Math.Min(Width-2,b.B+100);
            var previous=new Dictionary<int,int>{{start,-1}};var queue=new Queue<int>();queue.Enqueue(start);
            while(queue.Count>0 && previous.Count<=45000) {
                int cell=queue.Dequeue(),cx=cell/Width,cy=cell%Width;
                if(cx<left || cx>right || cy<top || cy>bottom || cx>=b.L && cx<=b.R && cy>=b.T && cy<=b.B)continue;
                var tile=survey.Tile(cx,cy);
                if(tile.path_connection_layer<=0 || Wall(tile) || (tile.logic_layer&(0x1000|River|Sea|Cliff|0x4000|0x40000000))!=0)continue;
                Building fort;
                bool gate=tile.structure_layer!=0 && survey.Forts.TryGetValue(tile.structure_layer,out fort) && Gate(fort.Type);
                if(tile.structure_layer!=0 && !gate || !gate && tile.height_layer!=tile.default_height_layer)continue;
                if(destinations.Any(p=>Distance(cx,cy,p.X,p.Y)<=7)) {
                    for(int point=cell;point!=-1;point=previous[point])Reserve(point/Width,point%Width,2);
                    return true;
                }
                foreach(int offset in Neighbours) {
                    int next=cell+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-cx)+Math.Abs(ny-cy)!=1 || !GameWorld.ContainsCoordinate(nx,ny) || previous.ContainsKey(next))continue;
                    if(!StepLinked(cx,cy,nx,ny,tile,survey.Tile(nx,ny)))continue;
                    previous.Add(next,cell);queue.Enqueue(next);
                }
            }
            return false;
        }
        private bool CompletePlan(Bounds b,Survey s,Building enemy,bool artillery,bool workerGates,IList<Building> buildings,TeamEnclosure previous=null)
        {
            boundary=b;
            var innerGates=previous!=null ? previous.CollectInnerGates() : null;
            var line=b.Outline().ToArray();
            var gates=new List<KeyValuePair<int,int>>();
            foreach(int p in line) {
                int x=p/Width,y=p%Width;
                bool vertical=x==b.L||x==b.R;
                int score=Distance(x,y,enemy.X,enemy.Y)*2+
                    Math.Abs(vertical?2*y-b.T-b.B:2*x-b.L-b.R);
                if(GateSiteValid(b,s,x,y,workerGates)) gates.Add(new KeyValuePair<int,int>(p,score));
            }
            // Reuse any existing inner gate that lies directly on a shared outer boundary side.
            if(innerGates!=null) {
                foreach(var ig in innerGates) {
                    bool onSide=(ig.Dx<0 && ig.X==b.L || ig.Dx>0 && ig.X==b.R) && ig.Y>b.T && ig.Y<b.B ||
                        (ig.Dy<0 && ig.Y==b.T || ig.Dy>0 && ig.Y==b.B) && ig.X>b.L && ig.X<b.R;
                    if(!onSide)continue;
                    Sites.Add(new Site{X=ig.X,Y=ig.Y,Mapper=ig.Mapper});
                    for(int i=-10;i<=10;i++) {
                        int rx=ig.X+i*ig.Dx,ry=ig.Y+i*ig.Dy;
                        if(i<-7) {
                            if(Keeps.Any(k=>Distance(rx,ry,k.X+3,k.Y+3)<=12))continue;
                            Reserve(rx,ry,1);
                            continue;
                        }
                        Reserve(rx,ry,3);
                    }
                }
            }
            var baseReserved=new HashSet<int>(reserved);
            int gate=-1;var disconnected=new HashSet<int>();
            foreach(var candidate in gates.OrderBy(g=>g.Value)) {
                int x=candidate.Key/Width,y=candidate.Key%Width;
                if(Sites.Any(g=>Distance(x,y,g.X,g.Y)<16)) continue;
                int nx=x==b.L?-1:x==b.R?1:0,ny=y==b.T?-1:y==b.B?1:0;
                int inside=Key(x-3*nx,y-3*ny);
                if(disconnected.Contains(inside)) continue;
                if(Approaches(b,s,inside,disconnected,workerGates)) {gate=candidate.Key;break;}
                reserved.Clear();
                reserved.UnionWith(baseReserved);
            }
            if(gate>=0) {
                int gx=gate/Width,gy=gate%Width,dx=gx==b.L?1:gx==b.R?-1:0,dy=gy==b.T?1:gy==b.B?-1:0;
                Sites.Add(new Site{X=gx,Y=gy,Mapper=dx!=0?145:144});
                for(int i=-6;i<=6;i++) Reserve(gx+i*dx,gy+i*dy,3);
            } else if(Sites.Count==0) {
                return false;
            }
            if(workerGates) AddWorkerGates(b,s,enemy,buildings,gates,innerGates);
            var anchors=new List<int>();var walls=new List<Site>();
            foreach(int p in line) {
                int x=p/Width,y=p%Width;var t=s.Tile(x,y);
                if(NaturalBarrier(t)){NaturalTiles++;anchors.Add(p);continue;}
                if(s.Friendly(t)) ExistingWallTiles++;
                // Keep existing friendly structures in the work list so a breach can be repaired,
                // except planned/reused gates and tiles physically occupied by a reused standing gatehouse.
                Building existingGate;
                bool onReusedGate = previous != null && t.structure_layer != 0 &&
                    s.Forts.TryGetValue(t.structure_layer, out existingGate) && Gate(existingGate.Type) &&
                    Sites.Any(site => GateMapper(site.Mapper) && Distance(site.X, site.Y, x, y) <= 3);
                if(!onReusedGate && !Sites.Any(site=>GateMapper(site.Mapper) && site.X==x && site.Y==y))
                    walls.Add(new Site{X=x,Y=y,Mapper=25});
            }
            roadReserved = new HashSet<int>(reserved);
            PlaceTowers(b,s,enemy,anchors,artillery,artillery && workerGates);
            foreach(var keep in Keeps) {
                if(s.Forts.Values.Any(f=>f.Owner==keep.Owner && Tower(f.Type) && Distance(f.X,f.Y,keep.X,keep.Y)<=24))continue;
                // Leave the first ring of build space around the keep for food, storage and housing.
                var candidates=from ax in new[]{-9,0,9} from ay in new[]{-9,0,9}
                    let x=keep.X+ax let y=keep.Y+ay
                    where (ax!=0 || ay!=0) && x>b.L+3 && x<b.R-3 && y>b.T+3 && y<b.B-3 &&
                        !Reserved(x,y) && s.Footprint(x,y,2) && Sites.All(p=>Distance(x,y,p.X,p.Y)>7)
                    orderby Distance(x,y,enemy.X,enemy.Y),x,y select new Site{X=x,Y=y,Mapper=110,KeepPost=true};
                var post=candidates.FirstOrDefault();
                if(post!=null) Sites.Add(post);
            }
            foreach(var post in Sites.Where(p=>p.Mapper==110 || p.Mapper==113).ToArray())
                if(!AddTowerAccess(post,b,s)) Sites.Remove(post);
            Sites.AddRange(walls.Where(w=>!Sites.Any(p=>p.X==w.X && p.Y==w.Y)));
            DeduplicateSites();
            foreach(var site in Sites) Reserve(site.X,site.Y,3);
            PopulateFlushMoatBelt();
            return true;
        }

        private bool Approaches(Bounds b,Survey s,int start,HashSet<int> disconnected,bool reachKeep=false)
        {
            var prev=new Dictionary<int,int>{{start,-1}};var q=new Queue<int>();q.Enqueue(start);
            var unreached=new HashSet<int>(Keeps.Select(k=>k.Owner));
            var keepHeights=new Dictionary<int,int>();
            foreach(var k in Keeps) keepHeights[k.Owner]=s.Tile(k.X,k.Y).default_height_layer;
            while(q.Count!=0) {
                int p=q.Dequeue(),x=p/Width,y=p%Width;
                if(x<=b.L||x>=b.R||y<=b.T||y>=b.B) continue;
                var t=s.Tile(x,y);
                if(t.path_connection_layer<=0 || (t.logic_layer&(River|Sea|Cliff|0x4000|0x40000000))!=0) continue;
                Building fort; s.Forts.TryGetValue(t.structure_layer,out fort);
                bool openGate=fort!=null && Gate(fort.Type);
                if(!openGate && t.structure_layer==0 && t.height_layer!=t.default_height_layer) continue;
                foreach(var k in Keeps) {
                    if(!unreached.Contains(k.Owner))continue;
                    bool sameLevel=Math.Abs(t.default_height_layer-keepHeights[k.Owner])<=16;
                    bool arrived=sameLevel && (t.structure_layer==k.Id || !reachKeep && openGate && fort.Owner==k.Owner ||
                        t.structure_layer==0 && !Wall(t) && (Distance(x,y,k.X,k.Y)<=5 ||
                        !reachKeep && s.Forts.Values.Any(g=>Gate(g.Type)&&g.Owner==k.Owner && Distance(x,y,g.X+3,g.Y+3)<=5)));
                    if(!arrived) continue;
                    unreached.Remove(k.Owner);
                    for(int cell=p;cell!=-1;cell=prev[cell]) {
                        int rx=cell/Width,ry=cell%Width;
                        int keepDist=Keeps.Min(h=>Distance(rx,ry,h.X+3,h.Y+3));
                        if(keepDist>12) Reserve(rx,ry,keepDist<=16 ? 1 : 2);
                    }
                }
                if(unreached.Count==0) return true;
                if(Wall(t) && !openGate) continue;
                if(reachKeep && t.structure_layer!=0 && !openGate)continue;
                foreach(int offset in Neighbours) {
                    int next=p+offset;
                    if(prev.ContainsKey(next))continue;
                    int nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || !GameWorld.ContainsCoordinate(nx,ny))continue;
                    var to=s.Tile(nx,ny);
                    if(!StepLinked(x,y,nx,ny,t,to))continue;
                    prev.Add(next,p);q.Enqueue(next);
                }
            }
            disconnected.UnionWith(prev.Keys);
            return false;
        }
        private void Reserve(int x,int y,int r)
        {
            for(int i=-r;i<=r;i++)for(int j=-r;j<=r;j++)
                if(GameWorld.ContainsCoordinate(x+i,y+j))reserved.Add(Key(x+i,y+j));
        }

        private bool AddTowerAccess(Site post,Bounds b,Survey survey)
        {
            foreach(int direction in Neighbours) {
                int dx=Math.Abs(direction)==Width?Math.Sign(direction):0,dy=dx==0?direction:0;
                int edge=post.Mapper==113 ? dx<0 || dy<0 ? 4 : 3 : 2;
                bool clear=true;
                for(int i=edge;i<=edge+7 && clear;i++) {
                    int x=post.X+dx*i,y=post.Y+dy*i;
                    clear=x>b.L && x<b.R && y>b.T && y<b.B && !Reserved(x,y) && survey.Open(x,y) &&
                        Sites.All(p=>p==post || Distance(x,y,p.X,p.Y)>3);
                }
                if(!clear) continue;
                // A turret door opens onto an adjacent high wall. The stair tool
                // drags down from the next tile to the ground landing.
                Sites.Add(new Site{X=post.X+edge*dx,Y=post.Y+edge*dy,Mapper=25,TowerAccess=true,ForTower=post});
                Sites.Add(new Site{X=post.X+(edge+1)*dx,Y=post.Y+(edge+1)*dy,Mapper=27,
                    EndX=post.X+(edge+6)*dx,EndY=post.Y+(edge+6)*dy,ForTower=post});
                for(int i=edge;i<=edge+7;i++) Reserve(post.X+dx*i,post.Y+dy*i,2);
                return true;
            }
            return false;
        }

        public bool SameBoundarySide(int ax, int ay, int bx, int by)
        {
            int sideB = GateSide(boundary, bx, by);
            if (sideB < 0) return false;
            int sideA = GateSide(boundary, ax, ay);
            if (sideA == sideB) return true;
            if (sideB == 0) return Math.Abs(ax - boundary.L) <= 20 && ay >= boundary.T - 6 && ay <= boundary.B + 6;
            if (sideB == 1) return Math.Abs(ax - boundary.R) <= 20 && ay >= boundary.T - 6 && ay <= boundary.B + 6;
            if (sideB == 2) return Math.Abs(ay - boundary.T) <= 20 && ax >= boundary.L - 6 && ax <= boundary.R + 6;
            return Math.Abs(ay - boundary.B) <= 20 && ax >= boundary.L - 6 && ax <= boundary.R + 6;
        }

        // A native castle can keep expanding after the first survey. Join both ends
        // of the original curtain around an obstruction, leaving it inside the ring.
        public bool TryBypass(int x,int y,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<TeamEnclosure> innerRings=null)
        {
            return TryBypass(x,y,buildings,read,innerRings,null);
        }

        private static bool BypassCellClear(Survey survey,int px,int py,List<InnerGateCorridor> innerGates,
            HashSet<int> failedWallKeys,int targetKey)
        {
            int k=Key(px,py);
            if(k==targetKey)return false;
            if(failedWallKeys!=null && failedWallKeys.Contains(k))return false;
            if(!EdgeClear(survey,px,py,innerGates))return false;
            var t=survey.Tile(px,py);
            if(!NaturalBarrier(t) && !survey.Friendly(t) && (t.logic_layer & SlopeFlag)!=0)return false;
            return true;
        }

        private bool TouchesKeepCoreForBypass(int px,int py)
        {
            for(int i=0;i<Keeps.Count;i++) {
                var k=Keeps[i];
                // Keep 8x8 body [k.X..k.X+7, k.Y..k.Y+7] plus 2-tile doorway clearance ring.
                if(px>=k.X-2 && px<=k.X+9 && py>=k.Y-2 && py<=k.Y+9)return true;
            }
            return false;
        }

        private bool BlocksOwnGateForBypass(int px,int py)
        {
            for(int i=0;i<Sites.Count;i++) {
                var g=Sites[i];
                if(!GateMapper(g.Mapper))continue;
                int half=GateHalfExtent(g.Mapper);
                if(Distance(g.X,g.Y,px,py)<=half)return true;
                int gdx,gdy;
                GateDirection(g,out gdx,out gdy);
                if(gdx!=0 || gdy!=0) {
                    int along=(px-g.X)*gdx+(py-g.Y)*gdy;
                    int across=Math.Abs((px-g.X)*gdy-(py-g.Y)*gdx);
                    // Block the gate's pass-through doorway corridor (front/body/rear approaches),
                    // while allowing bypass walls to attach flush along the gate's solid flanks (across == half + 1).
                    if(across<=half && Math.Abs(along)<=7)return true;
                } else if(Distance(g.X,g.Y,px,py)<6) {
                    return true;
                }
            }
            return false;
        }

        private bool IsUnbuiltPlannedFortTile(Survey survey,int px,int py)
        {
            for(int i=0;i<Sites.Count;i++) {
                var s=Sites[i];
                if(GateMapper(s.Mapper)) {
                    int h=GateHalfExtent(s.Mapper);
                    if(Math.Abs(px-s.X)>h || Math.Abs(py-s.Y)>h)continue;
                    if(survey!=null && survey.Forts.Values.Any(f=>Gate(f.Type) && Distance(f.X,f.Y,s.X,s.Y)<=h+1))
                        continue;
                    return true;
                } else if(s.Mapper==110 || s.Mapper==113 || s.Mapper==RoundTowerMapper) {
                    int lo,hi; ProjectingTowerFootprintBounds(s.Mapper,out lo,out hi);
                    if(px<s.X+lo || px>s.X+hi || py<s.Y+lo || py>s.Y+hi)continue;
                    if(survey!=null && survey.Forts.Values.Any(f=>Tower(f.Type) && Distance(f.X,f.Y,s.X,s.Y)<=3))
                        continue;
                    return true;
                }
            }
            return false;
        }

        private HashSet<int> ExpandBypassBarrierAnchor(int anchorKey,Survey survey,HashSet<int> original,
            HashSet<int> replaced,HashSet<int> plannedFortTiles,int minX,int maxX,int minY,int maxY)
        {
            var set=new HashSet<int>{anchorKey};
            int ax=anchorKey/Width, ay=anchorKey%Width;
            if(original.Contains(anchorKey) && !InsideOwnGateFootprint(ax,ay))return set;
            var at=survey.Tile(ax,ay);
            if(NaturalBarrier(at)) {
                var bq=new Queue<int>(); bq.Enqueue(anchorKey);
                while(bq.Count>0 && set.Count<1024) {
                    int bc=bq.Dequeue();
                    int bcx=bc/Width, bcy=bc%Width;
                    for(int dir=0;dir<4;dir++) {
                        int nx=bcx+(dir==0?-1:dir==1?1:0), ny=bcy+(dir==2?-1:dir==3?1:0);
                        if(nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                        int nk=Key(nx,ny);
                        if(set.Contains(nk) || original.Contains(nk) || replaced.Contains(nk))continue;
                        if(NaturalBarrier(survey.Tile(nx,ny))) { set.Add(nk); bq.Enqueue(nk); }
                    }
                }
                return set;
            }
            // If the anchor sits on a planned Gate footprint, expand across all tiles on that same
            // solid gate flank so bypass detours around an abutting obstacle (e.g. MP-Two Falls struct 461
            // at 310,360-363 beside a 1-2 tile gate abutment gap) can attach cleanly without crossing the doorway.
            for(int i=0;i<Sites.Count;i++) {
                var g=Sites[i];
                if(!GateMapper(g.Mapper))continue;
                int half=GateHalfExtent(g.Mapper);
                if(Math.Abs(ax-g.X)>half || Math.Abs(ay-g.Y)>half)continue;
                int gdx,gdy;
                GateDirection(g,out gdx,out gdy);
                int anchorSide=(gdx!=0 || gdy!=0) ? (ax-g.X)*gdy-(ay-g.Y)*gdx : 0;
                for(int dx=-half;dx<=half;dx++) for(int dy=-half;dy<=half;dy++) {
                    int nx=g.X+dx, ny=g.Y+dy;
                    if(nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                    if(anchorSide!=0) {
                        int side=(nx-g.X)*gdy-(ny-g.Y)*gdx;
                        if(side!=0 && (side>0)!=(anchorSide>0))continue;
                    }
                    int nk=Key(nx,ny);
                    if(!replaced.Contains(nk)) set.Add(nk);
                }
                return set;
            }
            if(survey.Friendly(at) || plannedFortTiles.Contains(anchorKey)) {
                int sid=at.structure_layer;
                bool matchStruct=sid>0 && survey.Forts.ContainsKey(sid);
                var fq=new Queue<int>(); fq.Enqueue(anchorKey);
                while(fq.Count>0 && set.Count<128) {
                    int fc=fq.Dequeue();
                    int fcx=fc/Width, fcy=fc%Width;
                    for(int dir=0;dir<4;dir++) {
                        int nx=fcx+(dir==0?-1:dir==1?1:0), ny=fcy+(dir==2?-1:dir==3?1:0);
                        if(nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                        int nk=Key(nx,ny);
                        if(set.Contains(nk) || original.Contains(nk) || replaced.Contains(nk))continue;
                        var nt=survey.Tile(nx,ny);
                        bool sameFort=matchStruct ? (nt.structure_layer==sid || plannedFortTiles.Contains(nk))
                            : (plannedFortTiles.Contains(anchorKey) ? plannedFortTiles.Contains(nk) : survey.Friendly(nt));
                        if(sameFort) { set.Add(nk); fq.Enqueue(nk); }
                    }
                }
            }
            return set;
        }

        private bool InsideOwnGateFootprint(int px,int py)
        {
            for(int i=0;i<Sites.Count;i++) {
                var g=Sites[i];
                if(!GateMapper(g.Mapper))continue;
                int half=GateHalfExtent(g.Mapper);
                if(Math.Abs(px-g.X)<=half && Math.Abs(py-g.Y)<=half)return true;
            }
            return false;
        }

        public bool TryBypass(int x,int y,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,
            IEnumerable<TeamEnclosure> innerRings,HashSet<int> failedWallKeys)
        {
            if(InsideOwnGateFootprint(x,y))return false;
            int dx=x==boundary.L?-1:x==boundary.R?1:0,dy=y==boundary.T?-1:y==boundary.B?1:0;
            var survey=new Survey(read,buildings,Keeps,alliedOwners);
            var rings=innerRings==null ? new List<TeamEnclosure>() : innerRings.Where(r=>r!=null).ToList();
            var innerGates=new List<InnerGateCorridor>();
            foreach(var ring in rings)innerGates.AddRange(ring.CollectInnerGates());
            var bypassBaseline=CaptureBypassBaseline(rings,buildings,read);
            var original=new HashSet<int>(Sites.Where(p=>p.Mapper==25 && !p.TowerAccess).Select(p=>Key(p.X,p.Y)));
            int targetKey=Key(x,y);
            int cx=x-boundary.L<boundary.R-x?boundary.L:boundary.R,cy=y-boundary.T<boundary.B-y?boundary.T:boundary.B;
            if(Distance(x,y,cx,cy)<=12 && CornerBypass(x,y,cx,cy,survey,original,innerGates,rings,buildings,read,bypassBaseline,failedWallKeys))return true;
            if(Math.Abs(dx)+Math.Abs(dy)==1) {
                int before=1,after=1;
                while(before<=22 && !BypassCellClear(survey,x-before*dy,y-before*dx,innerGates,failedWallKeys,targetKey))before++;
                while(after<=22 && !BypassCellClear(survey,x+after*dy,y+after*dx,innerGates,failedWallKeys,targetKey))after++;
                if(before<=22 && after<=22) {
                    for(int extra=0;extra<=5;extra++) {
                        int left=before+extra,right=after+extra;
                        var replaced=new HashSet<int>();
                        for(int i=1-left;i<right;i++)replaced.Add(Key(x+i*dy,y+i*dx));
                        if(!replaced.IsSubsetOf(original))break;
                        for(int n=1;n<=18;n++) foreach(int sign in new[]{1,-1}) {
                            int depth=n*sign;
                            var bypass=new HashSet<int>();
                            for(int i=-left;i<=right;i++)bypass.Add(Key(x+i*dy+depth*dx,y+i*dx+depth*dy));
                            for(int j=0;j<n;j++)foreach(int end in new[]{-left,right})
                                bypass.Add(Key(x+end*dy+j*dx*sign,y+end*dx+j*dy*sign));
                            if(sign<0 && bypass.Any(p=>TouchesKeepCoreForBypass(p/Width,p%Width)))continue;
                            if(bypass.Any(p=>!GameWorld.ContainsCoordinate(p/Width,p%Width) ||
                                !BypassCellClear(survey,p/Width,p%Width,innerGates,failedWallKeys,targetKey))) continue;
                            // Do not draw across our gate's body/passage lane, any inner gate outlet, or into an existing bypass.
                            if(bypass.Any(p=>BlocksOwnGateForBypass(p/Width,p%Width)) ||
                                bypass.Any(p=>original.Contains(p) && p!=Key(x-left*dy,y-left*dx) && p!=Key(x+right*dy,y+right*dx)))continue;
                            if(TryApplyValidatedBypass(replaced,bypass,original,survey,rings,buildings,read,bypassBaseline))
                                return true;
                        }
                    }
                }
            }
            return ContourBypass(x,y,survey,original,innerGates,rings,buildings,read,bypassBaseline,failedWallKeys);
        }

        private bool ContourBypass(int x,int y,Survey survey,HashSet<int> original,List<InnerGateCorridor> innerGates,
            List<TeamEnclosure> rings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,
            BypassBaseline baseline,HashSet<int> failedWallKeys)
        {
            int targetKey=Key(x,y);
            if(!original.Contains(targetKey))return false;

            // 1. Walk contiguous blocked/failed wall tiles along the contour (4-way + diagonal min-cut steps).
            //    Exclude tiles inside our own planned gate footprints so blockedRun terminates cleanly at
            //    the gate's solid flanks rather than swallowing leftover contour walls inside the gate body.
            var blockedRun=new HashSet<int>{targetKey};
            var q=new Queue<int>(); q.Enqueue(targetKey);
            while(q.Count>0 && blockedRun.Count<48) {
                int cur=q.Dequeue();
                int cx=cur/Width, cy=cur%Width;
                for(int ddx=-1;ddx<=1;ddx++) for(int ddy=-1;ddy<=1;ddy++) {
                    if(ddx==0 && ddy==0)continue;
                    int nx=cx+ddx, ny=cy+ddy;
                    if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                    int nk=Key(nx,ny);
                    if(!original.Contains(nk) || blockedRun.Contains(nk) || InsideOwnGateFootprint(nx,ny))continue;
                    if(!BypassCellClear(survey,nx,ny,innerGates,failedWallKeys,targetKey)) {
                        blockedRun.Add(nk);
                        q.Enqueue(nk);
                    }
                }
            }

            // 2. Collect clear anchor endpoints touching blockedRun on the contour.
            //    Always collect BOTH planned wall anchors AND NaturalBarrier / standing fort / planned gate-or-tower
            //    anchors so a contour bend on one side (e.g. Bow Ridge west notch at 436,387..388) cannot shadow
            //    the opposite cliff/gate/tower abutment (446,388).
            var plannedFortTiles=new HashSet<int>();
            for(int i=0;i<Sites.Count;i++) {
                var s=Sites[i];
                if(GateMapper(s.Mapper)) {
                    int h=GateHalfExtent(s.Mapper);
                    for(int dx=-h;dx<=h;dx++) for(int dy=-h;dy<=h;dy++)
                        if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy)) plannedFortTiles.Add(Key(s.X+dx,s.Y+dy));
                } else if(s.Mapper==110 || s.Mapper==113 || s.Mapper==RoundTowerMapper) {
                    int lo,hi; ProjectingTowerFootprintBounds(s.Mapper,out lo,out hi);
                    for(int dx=lo;dx<=hi;dx++) for(int dy=lo;dy<=hi;dy++)
                        if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy)) plannedFortTiles.Add(Key(s.X+dx,s.Y+dy));
                }
            }
            var anchors=new List<int>();
            var barrierAnchors=new List<int>();
            foreach(int bk in blockedRun) {
                int bx=bk/Width, by=bk%Width;
                for(int ddx=-1;ddx<=1;ddx++) for(int ddy=-1;ddy<=1;ddy++) {
                    if(ddx==0 && ddy==0)continue;
                    int nx=bx+ddx, ny=by+ddy;
                    if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                    int nk=Key(nx,ny);
                    if(blockedRun.Contains(nk))continue;
                    if(original.Contains(nk) && !InsideOwnGateFootprint(nx,ny)) {
                        if(!anchors.Contains(nk) && BypassCellClear(survey,nx,ny,innerGates,failedWallKeys,targetKey))
                            anchors.Add(nk);
                    } else if(Math.Abs(ddx)+Math.Abs(ddy)==1 && !barrierAnchors.Contains(nk)) {
                        var nt=survey.Tile(nx,ny);
                        if(NaturalBarrier(nt) || survey.Friendly(nt) || plannedFortTiles.Contains(nk))
                            barrierAnchors.Add(nk);
                    }
                }
            }
            var allAnchors=new List<int>(anchors);
            foreach(int ba in barrierAnchors)
                if(!allAnchors.Contains(ba)) allAnchors.Add(ba);
            if(allAnchors.Count<2) {
                if(blockedRun.Count<=4 && TryApplyValidatedBypass(blockedRun,new HashSet<int>(),original,survey,rings,buildings,read,baseline,true))
                    return true;
                return false;
            }

            // Rank candidate endpoint pairs by separation (deterministic tie-break) and test up to 6 distinct pairs.
            // Allow barrier-to-barrier pairs (!aWall && !bWall) when separated across a 1-2 tile gap between two
            // distinct forts/cliffs (e.g. a tower/obstacle and a gatehouse flank).
            var pairs=new List<Tuple<int,int,int>>();
            for(int i=0;i<allAnchors.Count;i++) {
                int ax=allAnchors[i]/Width, ay=allAnchors[i]%Width;
                bool aWall=original.Contains(allAnchors[i]) && !InsideOwnGateFootprint(ax,ay);
                for(int j=i+1;j<allAnchors.Count;j++) {
                    int bx=allAnchors[j]/Width, by=allAnchors[j]%Width;
                    bool bWall=original.Contains(allAnchors[j]) && !InsideOwnGateFootprint(bx,by);
                    int sep=Math.Abs(ax-bx)+Math.Abs(ay-by);
                    if(sep<2)continue;
                    int a=allAnchors[i], b=allAnchors[j];
                    if(!aWall && bWall) { int tmp=a; a=b; b=tmp; }
                    pairs.Add(Tuple.Create(sep,a,b));
                }
            }
            pairs.Sort((u,v)=>{
                int uw=(original.Contains(u.Item2) && !InsideOwnGateFootprint(u.Item2/Width,u.Item2%Width)?1:0)+
                    (original.Contains(u.Item3) && !InsideOwnGateFootprint(u.Item3/Width,u.Item3%Width)?1:0);
                int vw=(original.Contains(v.Item2) && !InsideOwnGateFootprint(v.Item2/Width,v.Item2%Width)?1:0)+
                    (original.Contains(v.Item3) && !InsideOwnGateFootprint(v.Item3/Width,v.Item3%Width)?1:0);
                if((uw==0)!=(vw==0))return (uw==0).CompareTo(vw==0);
                int c=v.Item1.CompareTo(u.Item1);
                if(c!=0)return c;
                c=u.Item2.CompareTo(v.Item2);
                return c!=0 ? c : u.Item3.CompareTo(v.Item3);
            });
            if(pairs.Count==0) {
                if(blockedRun.Count<=4 && TryApplyValidatedBypass(blockedRun,new HashSet<int>(),original,survey,rings,buildings,read,baseline,true))
                    return true;
                return false;
            }

            // Compute obstacle bounding box covering blockedRun plus any blocking building/farm footprint touching it.
            int obsMinX=int.MaxValue, obsMaxX=int.MinValue, obsMinY=int.MaxValue, obsMaxY=int.MinValue;
            var blockingStructIds=new HashSet<int>();
            foreach(int k in blockedRun) {
                int kx=k/Width, ky=k%Width;
                if(kx<obsMinX)obsMinX=kx; if(kx>obsMaxX)obsMaxX=kx;
                if(ky<obsMinY)obsMinY=ky; if(ky>obsMaxY)obsMaxY=ky;
                int sid=survey.Tile(kx,ky).structure_layer;
                if(sid>0) blockingStructIds.Add(sid);
            }
            if(buildings!=null) {
                for(int i=0;i<buildings.Count;i++) {
                    var b=buildings[i];
                    if(b==null || b.Id<=0)continue;
                    int fSpan=FarmPlotWidth(b.Type);
                    bool touches=blockingStructIds.Contains(b.Id);
                    if(!touches && fSpan>0) {
                        foreach(int k in blockedRun) {
                            int kx=k/Width, ky=k%Width;
                            if(kx>=b.X && kx<b.X+fSpan && ky>=b.Y && ky<b.Y+fSpan) { touches=true; break; }
                        }
                    }
                    if(!touches)continue;
                    int span=fSpan>0 ? fSpan : (b.Type==40 || b.Type==41 || b.Type==42 || b.Type==43 || b.Type==44) ? 8 : 10;
                    if(b.X<obsMinX)obsMinX=b.X;
                    if(b.X+span-1>obsMaxX)obsMaxX=b.X+span-1;
                    if(b.Y<obsMinY)obsMinY=b.Y;
                    if(b.Y+span-1>obsMaxY)obsMaxY=b.Y+span-1;
                }
            }

            // Step clear contour endpoints outward along original walls if a tight detour fails.
            Func<int,HashSet<int>,int> stepOutward=(anchor,excluded)=>{
                if(!original.Contains(anchor))return -1;
                int ax=anchor/Width, ay=anchor%Width;
                int bestNext=-1;
                for(int pass=0;pass<2 && bestNext<0;pass++) {
                    for(int ddx=-1;ddx<=1;ddx++) for(int ddy=-1;ddy<=1;ddy++) {
                        if(ddx==0 && ddy==0)continue;
                        if(pass==0 && Math.Abs(ddx)+Math.Abs(ddy)!=1)continue;
                        if(pass==1 && Math.Abs(ddx)+Math.Abs(ddy)!=2)continue;
                        int nx=ax+ddx, ny=ay+ddy;
                        if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                        int nk=Key(nx,ny);
                        if(!original.Contains(nk) || excluded.Contains(nk))continue;
                        if(!BypassCellClear(survey,nx,ny,innerGates,failedWallKeys,targetKey))continue;
                        if(bestNext<0 || nk<bestNext) bestNext=nk;
                    }
                }
                return bestNext;
            };

            int maxPairs=Math.Min(6,pairs.Count);
            for(int pi=0;pi<maxPairs;pi++) {
                int endA=pairs[pi].Item2, endB=pairs[pi].Item3;
                var replaced=new HashSet<int>(blockedRun);
                for(int extra=0;extra<=8;extra++) {
                    if(extra>0) {
                        var excl=new HashSet<int>(replaced); excl.Add(endA); excl.Add(endB);
                        int nextA=stepOutward(endA,excl);
                        if(nextA>=0) { replaced.Add(endA); endA=nextA; excl.Add(endA); }
                        int nextB=stepOutward(endB,excl);
                        if(nextB>=0) { replaced.Add(endB); endB=nextB; }
                        if(nextA<0 && nextB<0)break;
                    }
                    int minX=obsMinX, maxX=obsMaxX, minY=obsMinY, maxY=obsMaxY;
                    foreach(int k in replaced) {
                        int kx=k/Width, ky=k%Width;
                        if(kx<minX)minX=kx; if(kx>maxX)maxX=kx;
                        if(ky<minY)minY=ky; if(ky>maxY)maxY=ky;
                    }
                    int ax=endA/Width, ay=endA%Width, bx=endB/Width, by=endB%Width;
                    minX=Math.Max(0,Math.Min(minX,Math.Min(ax,bx))-18);
                    maxX=Math.Min(Width-1,Math.Max(maxX,Math.Max(ax,bx))+18);
                    minY=Math.Max(0,Math.Min(minY,Math.Min(ay,by))-18);
                    maxY=Math.Min(Width-1,Math.Max(maxY,Math.Max(ay,by))+18);

                    // Expand NaturalBarrier (cliff/river/sea) AND standing/planned Gate/Tower flank anchors
                    // so detours around obstacles abutting a cliff or gatehouse (e.g. Bow Ridge cliff notch
                    // or MP-Two Falls struct 461 beside a 5x5 gate) terminate cleanly along the solid flank.
                    var startSet=ExpandBypassBarrierAnchor(endA,survey,original,replaced,plannedFortTiles,minX,maxX,minY,maxY);
                    var goalSet=ExpandBypassBarrierAnchor(endB,survey,original,replaced,plannedFortTiles,minX,maxX,minY,maxY);
                    if(startSet.Overlaps(goalSet))continue;

                    // Bounded 4-way BFS from startSet (plus any clear wall-anchor immediately adjacent to endA) to goalSet.
                    var prev=new Dictionary<int,int>();
                    var bfs=new Queue<int>();
                    foreach(int s in startSet) {
                        prev[s]=-1;
                        bfs.Enqueue(s);
                    }
                    if(extra==0 && original.Contains(endA)) {
                        for(int i=0;i<anchors.Count;i++) {
                            int a=anchors[i];
                            if(prev.ContainsKey(a) || goalSet.Contains(a) || replaced.Contains(a))continue;
                            if(Distance(a/Width,a%Width,ax,ay)<=2) {
                                prev[a]=-1;
                                bfs.Enqueue(a);
                            }
                        }
                    }
                    int reachedGoal=-1;
                    int expanded=0;
                    while(bfs.Count>0 && expanded<16000) {
                        int cur=bfs.Dequeue();
                        expanded++;
                        if(goalSet.Contains(cur)) { reachedGoal=cur; break; }
                        int px=cur/Width, py=cur%Width;
                        for(int dir=0;dir<4;dir++) {
                            int nx=px+(dir==0?-1:dir==1?1:0), ny=py+(dir==2?-1:dir==3?1:0);
                            if(nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                            int nk=Key(nx,ny);
                            if(prev.ContainsKey(nk) || replaced.Contains(nk))continue;
                            if(!goalSet.Contains(nk)) {
                                if(original.Contains(nk))continue;
                                if(!BypassCellClear(survey,nx,ny,innerGates,failedWallKeys,targetKey))continue;
                                if(IsDividerExclusion(nx,ny))continue;
                                if(TouchesKeepCoreForBypass(nx,ny))continue;
                                if(BlocksOwnGateForBypass(nx,ny))continue;
                                if(rings.Any(r=>r.ContainsInterior(nx,ny,0)))continue;
                            }
                            prev[nk]=cur;
                            bfs.Enqueue(nk);
                        }
                    }
                    if(reachedGoal<0)continue;
                    var bypass=new HashSet<int>();
                    for(int cur=reachedGoal;cur!=-1;cur=prev[cur]) bypass.Add(cur);
                    if(bypass.Count<=2 && original.Contains(endA) && original.Contains(reachedGoal))continue;
                    if(TryApplyValidatedBypass(replaced,bypass,original,survey,rings,buildings,read,baseline))
                        return true;
                }
            }
            if(blockedRun.Count<=4 && TryApplyValidatedBypass(blockedRun,new HashSet<int>(),original,survey,rings,buildings,read,baseline,true))
                return true;
            return false;
        }
        private bool TryApplyValidatedBypass(HashSet<int> replaced,HashSet<int> bypass,HashSet<int> original,Survey survey,
            List<TeamEnclosure> innerRings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,BypassBaseline baseline,
            bool requirePhysicalContour=false)
        {
            var savedSites=Sites.ToList();
            var savedTowerAccess=Sites.Select(s=>s.TowerAccess).ToList();
            var savedForTower=Sites.Select(s=>s.ForTower).ToList();
            var savedBeltRole=Sites.Select(s=>s.BeltRole).ToList();
            var savedDividerSite=Sites.Select(s=>s.DividerSite).ToList();
            var savedReserved=new HashSet<int>(reserved);
            var savedBoundary=boundary;
            List<Site> savedBeltC1Sites=BeltInfo!=null ? BeltInfo.Course1Sites.ToList() : null;
            HashSet<int> savedBeltC1Tiles=BeltInfo!=null ? new HashSet<int>(BeltInfo.Course1Tiles) : null;
            HashSet<int> savedBeltMasonry=BeltInfo!=null ? new HashSet<int>(BeltInfo.MasonryTiles) : null;
            Dictionary<int,byte> savedBeltRoles=BeltInfo!=null ? new Dictionary<int,byte>(BeltInfo.RoleByKey) : null;
            ReplaceWalls(replaced,bypass,original,survey);
            if(ValidateBypassResult(innerRings,buildings,read,baseline,requirePhysicalContour)) {
                DeduplicateSites();
                PopulateFlushMoatBelt();
                return true;
            }
            Sites.Clear();
            for(int i=0;i<savedSites.Count;i++) {
                savedSites[i].TowerAccess=savedTowerAccess[i];
                savedSites[i].ForTower=savedForTower[i];
                savedSites[i].BeltRole=savedBeltRole[i];
                savedSites[i].DividerSite=savedDividerSite[i];
                Sites.Add(savedSites[i]);
            }
            reserved.Clear(); reserved.UnionWith(savedReserved);
            boundary=savedBoundary;
            if(BeltInfo!=null) {
                BeltInfo.Course1Sites.Clear(); BeltInfo.Course1Sites.AddRange(savedBeltC1Sites);
                BeltInfo.Course1Tiles.Clear(); BeltInfo.Course1Tiles.UnionWith(savedBeltC1Tiles);
                BeltInfo.MasonryTiles.Clear(); BeltInfo.MasonryTiles.UnionWith(savedBeltMasonry);
                BeltInfo.RoleByKey.Clear();
                foreach(var kv in savedBeltRoles) BeltInfo.RoleByKey[kv.Key]=kv.Value;
            }
            return false;
        }
        private void ReplaceWalls(HashSet<int> replaced,HashSet<int> bypass,HashSet<int> original,Survey survey)
        {
            Sites.RemoveAll(p=>p.Mapper==25 && replaced.Contains(Key(p.X,p.Y)));
            if(BeltInfo!=null) {
                BeltInfo.Course1Sites.RemoveAll(p=>replaced.Contains(Key(p.X,p.Y)));
                foreach(int r in replaced) {
                    BeltInfo.Course1Tiles.Remove(r);
                    BeltInfo.MasonryTiles.Remove(r);
                    BeltInfo.RoleByKey.Remove(r);
                }
            }
            foreach(int p in bypass.OrderBy(cell=>cell)) {
                int x=p/Width,y=p%Width;
                var tile=survey.Tile(x,y);
                if(original.Contains(p) || NaturalBarrier(tile) || survey.Friendly(tile) || IsUnbuiltPlannedFortTile(survey,x,y)) continue;
                var landing=Sites.FirstOrDefault(s=>s.Mapper==25 && s.X==x && s.Y==y);
                if(landing==null) {
                    landing=new Site{X=x,Y=y,Mapper=25,BeltRole=BeltInfo!=null ? CastlePlanScratch.RoleCourse1 : (byte)0};
                    Sites.Add(landing);
                } else {
                    landing.TowerAccess=false;
                    landing.ForTower=null;
                    landing.DividerSite=false;
                    if(BeltInfo!=null) landing.BeltRole=CastlePlanScratch.RoleCourse1;
                }
                if(BeltInfo!=null) {
                    if(BeltInfo.Course1Tiles.Add(p)) BeltInfo.Course1Sites.Add(landing);
                    BeltInfo.MasonryTiles.Add(p);
                    BeltInfo.RoleByKey[p]=CastlePlanScratch.RoleCourse1;
                }
                if(interiorDist!=null) {
                    if(x<boundary.L)boundary.L=x;
                    if(x>boundary.R)boundary.R=x;
                    if(y<boundary.T)boundary.T=y;
                    if(y>boundary.B)boundary.B=y;
                }
                Reserve(x,y,3);
            }
        }
        private bool CornerBypass(int x,int y,int cx,int cy,Survey s,HashSet<int> original,List<InnerGateCorridor> innerGates,
            List<TeamEnclosure> innerRings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,BypassBaseline baseline,
            HashSet<int> failedWallKeys=null)
        {
            int targetKey=Key(x,y);
            int ix=cx==boundary.L?1:-1,iy=cy==boundary.T?1:-1;
            int a=Math.Abs(x-cx)+1,b=Math.Abs(y-cy)+1;
            while(a<=22 && !BypassCellClear(s,cx+a*ix,cy,innerGates,failedWallKeys,targetKey))a++;
            while(b<=22 && !BypassCellClear(s,cx,cy+b*iy,innerGates,failedWallKeys,targetKey))b++;
            if(a>22 || b>22)return false;
            var replaced=new HashSet<int>();
            for(int i=0;i<a;i++) replaced.Add(Key(cx+i*ix,cy));
            for(int i=0;i<b;i++) replaced.Add(Key(cx,cy+i*iy));
            if(!replaced.Contains(targetKey) || !replaced.IsSubsetOf(original))return false;
            int start=Key(cx+a*ix,cy),end=Key(cx,cy+b*iy);
            // 1. Outward detour around the corner obstruction.
            for(int d=1;d<=16;d++) {
                var path=new HashSet<int>();
                for(int i=-d;i<=a;i++)path.Add(Key(cx+i*ix,cy-d*iy));
                for(int i=-d;i<=b;i++)path.Add(Key(cx-d*ix,cy+i*iy));
                for(int i=-d;i<=0;i++) {path.Add(Key(cx+a*ix,cy+i*iy)); path.Add(Key(cx+i*ix,cy+b*iy));}
                if(path.Any(p=> !GameWorld.ContainsCoordinate(p/Width,p%Width) ||
                    !BypassCellClear(s,p/Width,p%Width,innerGates,failedWallKeys,targetKey) ||
                    (p!=start && p!=end && original.Contains(p)) ||
                    BlocksOwnGateForBypass(p/Width,p%Width)))continue;
                if(TryApplyValidatedBypass(replaced,path,original,s,innerRings,buildings,read,baseline)) return true;
            }
            // 2. Inward corner cut (clean L-detour inside the boundary when outward side is blocked by an
            //    ally estate, enemy farm, slope, or cliff — e.g. MP-Two Falls 6x6 Engineers Guild at SE corner).
            for(int extra=0;extra<=4;extra++) {
                int ca=a+extra, cb=b+extra;
                if(ca>24 || cb>24)break;
                var inReplaced=new HashSet<int>();
                for(int i=0;i<ca;i++) inReplaced.Add(Key(cx+i*ix,cy));
                for(int i=0;i<cb;i++) inReplaced.Add(Key(cx,cy+i*iy));
                if(!inReplaced.IsSubsetOf(original))break;
                int inStart=Key(cx+ca*ix,cy), inEnd=Key(cx,cy+cb*iy);
                var path=new HashSet<int>();
                for(int i=0;i<=ca;i++) path.Add(Key(cx+i*ix,cy+cb*iy));
                for(int j=0;j<=cb;j++) path.Add(Key(cx+ca*ix,cy+j*iy));
                if(path.Any(p=> !GameWorld.ContainsCoordinate(p/Width,p%Width) ||
                    !BypassCellClear(s,p/Width,p%Width,innerGates,failedWallKeys,targetKey) ||
                    (p!=inStart && p!=inEnd && original.Contains(p)) ||
                    TouchesKeepCoreForBypass(p/Width,p%Width) ||
                    BlocksOwnGateForBypass(p/Width,p%Width) ||
                    innerRings.Any(r=>r.ContainsInterior(p/Width,p%Width,0))))continue;
                if(TryApplyValidatedBypass(inReplaced,path,original,s,innerRings,buildings,read,baseline)) return true;
            }
            return false;
        }

        private void PlaceTowers(Bounds b,Survey s,Building enemy,List<int> anchors,bool artillery,bool projecting)
        {
            var options=new List<Tuple<int,int,int>>();
            foreach(int p in b.Outline()) {
                int x=p/Width,y=p%Width,dx=x==b.L?1:x==b.R?-1:0,dy=y==b.T?1:y==b.B?-1:0;
                if(dx!=0 && dy!=0) continue;
                // Only Frontier's artillery/worker-gate candidate projects its
                // towers. The footprint still crosses the curtain, and inward
                // access starts on the courtyard side of that same wall.
                int inset=projecting?-1:4;
                int tx=x+dx*inset,ty=y+dy*inset;
                if(Sites.Any(g=>(g.Mapper==144 || g.Mapper==145) && Distance(x,y,g.X,g.Y)<8) ||
                    Reserved(tx,ty) || !s.Footprint(tx,ty,2)) continue;
                if(Reserved(tx+2,ty+2)||Reserved(tx-2,ty-2))continue;
                int natural=anchors.Count==0?30:anchors.Min(a=>Distance(x,y,a/Width,a%Width));
                if(NaturalBarrier(s.Tile(x,y)))continue;
                // Sample the approaches on the enemy side of this wall. A ford
                // channels troops onto a bank even when the curtain is set inland.
                int crossing=20;
                for(int d=0;d<=16;d+=2) for(int across=-8;across<=8;across+=2) {
                    var ground=s.Tile(x-d*dx+across*dy,y-d*dy+across*dx);
                    if((ground.logic_layer&Ford)!=0 && ground.path_connection_layer>0)
                        crossing=Math.Min(crossing,d+Math.Abs(across));
                }
                int score=Math.Min(30,natural)*4+crossing*4+Distance(x,y,enemy.X,enemy.Y)/6;
                options.Add(Tuple.Create(score,tx,ty));
            }
            foreach(var post in options.OrderBy(t=>t.Item1).ThenBy(t=>t.Item2).ThenBy(t=>t.Item3)) {
                if(Sites.Any(g=>Distance(post.Item2,post.Item3,g.X,g.Y)<16))continue;
                // Put a lookout on the exposed approach first. A separate flanking
                // site can carry the square tower without displacing the gate road.
                bool square=artillery && Sites.Any(site=>site.Mapper==110) && Sites.All(site=>site.Mapper!=113) &&
                    s.Footprint(post.Item2,post.Item3,3) &&
                    !Enumerable.Range(-3,6).Any(dx=>Enumerable.Range(-3,6).Any(dy=>Reserved(post.Item2+dx,post.Item3+dy)));
                Sites.Add(new Site{X=post.Item2,Y=post.Item3,Mapper=square?113:110});
                if(Sites.Count(site=>site.Mapper==110 || site.Mapper==113)>=(artillery?3:2))break;
            }
        }
    }
}
