using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private readonly Dictionary<int, EstateRetry> estateRetries = new Dictionary<int, EstateRetry>();
    private int previousFoodBuy = -1, lastFoodBuy = -1, previousWoodBuy = -1, lastWoodBuy = -1;
    private int closeWorkforceThreat, lastWorkforceAssault, emergencyWorkforceHires;
    private bool loggedEstateOwner;
    private List<int> estateTimberTrees;
    private int nextEstateTimberSurvey;
    private readonly TimberImport timberImport = new TimberImport();
    private const int OrchardOriginOffset = 5, OrchardWidth = 3, OrchardPlotWidth = 10, OrchardMinOasisTiles = 50;
    private const int WheatFarmOriginOffset = 4, WheatFarmPlotWidth = 9, WheatFarmMinOasisTiles = 41;
    private const int MaxFarmWalkSteps = 220, FarFarmAbsoluteMaxSteps = 315, FarFarmMinGold = 500;
    private const int FarmSiteBaseCooldown = 1200, FarmSiteBlacklistThreshold = 2;
    private const int WoodcutterSiteBaseCooldown = 1200, WoodcutterSiteBlacklistThreshold = 2;
    private const int WoodcutterHazardRadius = 12;
    private const int WoodcutterHazardCooldown = 3600;
    private const int WoodcutterHazardBlacklistThreshold = 2;
    private const int WoodcutterStallGraceTicks = 2400;
    private const int WoodcutterStallZoneCooldown = 2400;
    private const int WoodcutterEnemyProximityRadius = 20;
    private const int WoodcutterZeroWoodStalledCap = 4;
    private const int WoodcutterFootprintRadius = 1;
    private const int OrchardLogicOpen = 0x8000, OrchardLogicAllowed = 0xB000;
    private const int OrchardGrassEdge = 0x01, OrchardLushGrass = 0x10, OrchardOasisGrass = 0x80;
    private const int InnFootprintRadius = 2, InnLogicAllowed = 0xA000;
    private const int WoodcutterBlockedLogic =
        0x0001 | 0x0004 | 0x0008 | 0x0080 | 0x4000 | 0x100000 | 0x200000 | 0x20000000 | 0x40000000;
    private const int StockpileSiteBaseCooldown = 1200, StockpileSiteBlacklistThreshold = 2;
    private readonly Dictionary<int,int> orchardTimeouts = new Dictionary<int,int>();
    private readonly Dictionary<int,int> innTimeouts = new Dictionary<int,int>();
    private readonly Dictionary<int,int> stockpileSiteRetryAfter = new Dictionary<int,int>();
    private Dictionary<int,int> stockpileSiteRefusalCounts;
    private HashSet<int> stockpileBlacklistedSites;
    private bool lastStockpileExpansionFailed;
    private Dictionary<long,int> farmSiteRefusalCounts;
    private Dictionary<long,int> farmSiteRetryAfter;
    private HashSet<long> farmBlacklistedSites;
    private Dictionary<int,int> woodcutterSiteRefusalCounts;
    private Dictionary<int,int> woodcutterSiteRetryAfter;
    private HashSet<int> woodcutterBlacklistedSites;
    private sealed class TrackedWoodcutter
    {
        public int Id, X, Y, FirstSeenClock, StalledTicks, LastWorkerX, LastWorkerY, LastWorkerClock;
        public uint Serial;
        public bool HasWorkerPos, StalledState3, CountedStall;
    }
    private sealed class WoodcutterZoneHazard
    {
        public int X, Y, ExpiresClock, Losses, StallFailures;
        public bool Blacklisted;
    }
    private Dictionary<uint, TrackedWoodcutter> trackedWoodcutters;
    private List<WoodcutterZoneHazard> woodcutterZoneHazards;
    private int observedLocalWoodProduced, nextWoodcutterWorkerSurvey;
    private int lastLocalWoodGainClock;
    private bool hasLocalWoodGainClock;
    private bool emergencyWoodTopUpActive;
    private bool woodcuttersStalledState3;
    private const int EmergencyWoodStagnationTicks = 400;
    private const int EmergencyWoodTriggerBelow = 25;
    private const int EmergencyWoodRecoverTarget = 30;
    private const int EmergencyWoodMinGold = 80;
    private const int WoodcutterImpassableWaterMask =
        0x0001 | 0x100000 | TeamEnclosure.MarshFlag;
    private const int WoodcutterWaterCrossingMask =
        WoodcutterImpassableWaterMask | TeamEnclosure.FordFlag;
    private Func<Battlefield, List<Building>, List<long[]>> readWoodcutterWorkers = null;
    private static readonly int[][] OrchardSteps = {
        new[]{0,-1,1,16}, new[]{1,0,4,64}, new[]{0,1,16,1}, new[]{-1,0,64,4}
    };
    // Exact native mapper 72 planted apple-tree offsets within the 10x10 plot [ox..ox+9, oy..oy+9]
    // (verified 8/8 on Crater Lake & Border Patrol: each becomes impassable with path_linkage_layer == 0).
    private static readonly int[][] OrchardAppleTreeOffsets = {
        new[]{1,5}, new[]{1,9}, new[]{5,1}, new[]{5,5}, new[]{5,9}, new[]{9,1}, new[]{9,5}, new[]{9,9}
    };

    private static bool IsFertileFarm(int type)
    {
        return type == Orchard || type == WheatFarm || type == DairyFarm || type == HopsFarm;
    }

    private bool CopperOrchardPlacement(int type) { return frontierName == "The Copper Rider" && type == Orchard; }
    private bool CopperInnPlacement(int type) { return frontierName == "The Copper Rider" && type == Inn; }

    private static int EstateCell(int x,int y) { return x * GameWorld.NativeWidth + y; }
    private static long FarmSiteKey(int type,int x,int y) { return ((long)type * GameWorld.NativeWidth + x) * GameWorld.NativeWidth + y; }

    private Dictionary<long,int> FarmRefusalCounts { get { return farmSiteRefusalCounts ?? (farmSiteRefusalCounts = new Dictionary<long,int>()); } }
    private Dictionary<long,int> FarmRetryAfter { get { return farmSiteRetryAfter ?? (farmSiteRetryAfter = new Dictionary<long,int>()); } }
    private HashSet<long> BlacklistedFarmSites { get { return farmBlacklistedSites ?? (farmBlacklistedSites = new HashSet<long>()); } }

    private Dictionary<int,int> WoodcutterRefusalCounts { get { return woodcutterSiteRefusalCounts ?? (woodcutterSiteRefusalCounts = new Dictionary<int,int>()); } }
    private Dictionary<int,int> WoodcutterRetryAfter { get { return woodcutterSiteRetryAfter ?? (woodcutterSiteRetryAfter = new Dictionary<int,int>()); } }
    private HashSet<int> BlacklistedWoodcutterSites { get { return woodcutterBlacklistedSites ?? (woodcutterBlacklistedSites = new HashSet<int>()); } }

    private bool IsFarmSiteBlacklisted(int type,int x,int y)
    {
        return farmBlacklistedSites != null && farmBlacklistedSites.Contains(FarmSiteKey(type, x, y));
    }

    private static bool IsFarmSiteRejected(Dictionary<long,int> retryAfter,HashSet<long> blacklisted,
        int type,int x,int y,int clock)
    {
        long key = FarmSiteKey(type, x, y);
        if (blacklisted != null && blacklisted.Contains(key)) return true;
        int until;
        return retryAfter != null && retryAfter.TryGetValue(key, out until) && clock < until;
    }

    private bool IsFarmSiteRejected(int type,int x,int y,int clock)
    {
        return IsFarmSiteRejected(farmSiteRetryAfter, farmBlacklistedSites, type, x, y, clock);
    }

    private void RecordFarmSiteRefusal(int type,int x,int y,int clock)
    {
        long key = FarmSiteKey(type, x, y);
        var countsTable = FarmRefusalCounts;
        int count;
        countsTable.TryGetValue(key, out count);
        count++;
        countsTable[key] = count;
        if (count >= FarmSiteBlacklistThreshold) {
            BlacklistedFarmSites.Add(key);
            FarmRetryAfter[key] = int.MaxValue;
        } else {
            FarmRetryAfter[key] = clock + FarmSiteBaseCooldown;
        }
    }

    private void ClearFarmSiteRefusal(int type,int x,int y)
    {
        long key = FarmSiteKey(type, x, y);
        if (farmSiteRefusalCounts != null) farmSiteRefusalCounts.Remove(key);
        if (farmSiteRetryAfter != null) farmSiteRetryAfter.Remove(key);
        if (farmBlacklistedSites != null) farmBlacklistedSites.Remove(key);
    }

    private bool IsWoodcutterSiteBlacklisted(int x,int y)
    {
        return woodcutterBlacklistedSites != null && woodcutterBlacklistedSites.Contains(EstateCell(x, y));
    }

    private static bool IsWoodcutterSiteRejected(Dictionary<int,int> retryAfter,HashSet<int> blacklisted,
        int x,int y,int clock)
    {
        int key = EstateCell(x, y);
        if (blacklisted != null && blacklisted.Contains(key)) return true;
        int until;
        return retryAfter != null && retryAfter.TryGetValue(key, out until) && clock < until;
    }

    private bool IsWoodcutterSiteRejected(int x,int y,int clock)
    {
        return IsWoodcutterSiteRejected(woodcutterSiteRetryAfter, woodcutterBlacklistedSites, x, y, clock);
    }

    private void RecordWoodcutterSiteRefusal(int x,int y,int clock)
    {
        int key = EstateCell(x, y);
        var countsTable = WoodcutterRefusalCounts;
        int count;
        countsTable.TryGetValue(key, out count);
        count++;
        countsTable[key] = count;
        if (count >= WoodcutterSiteBlacklistThreshold) {
            BlacklistedWoodcutterSites.Add(key);
            WoodcutterRetryAfter[key] = int.MaxValue;
        } else {
            WoodcutterRetryAfter[key] = clock + WoodcutterSiteBaseCooldown;
        }
    }

    private void ClearWoodcutterSiteRefusal(int x,int y)
    {
        int key = EstateCell(x, y);
        if (woodcutterSiteRefusalCounts != null) woodcutterSiteRefusalCounts.Remove(key);
        if (woodcutterSiteRetryAfter != null) woodcutterSiteRetryAfter.Remove(key);
        if (woodcutterBlacklistedSites != null) woodcutterBlacklistedSites.Remove(key);
    }

    private void ObserveLocalWoodProduction(int clock, int woodProduced)
    {
        if (woodProduced > observedLocalWoodProduced) {
            observedLocalWoodProduced = woodProduced;
            lastLocalWoodGainClock = clock;
            hasLocalWoodGainClock = true;
            woodcuttersStalledState3 = false;
            if (trackedWoodcutters != null) {
                foreach (var tw in trackedWoodcutters.Values) {
                    tw.StalledTicks = 0;
                    tw.StalledState3 = false;
                }
            }
        } else if (woodProduced < observedLocalWoodProduced) {
            observedLocalWoodProduced = Math.Max(0, woodProduced);
            hasLocalWoodGainClock = false;
        } else if (woodProduced > 0 && !hasLocalWoodGainClock) {
            lastLocalWoodGainClock = clock;
            hasLocalWoodGainClock = true;
        }
    }

    private static bool IsLocalWoodStagnant(int woodProduced, int lastGainClock, int clock, int wood = 0)
    {
        if (woodProduced <= 0) return clock >= 2400 || wood < 15;
        if (lastGainClock < 0) return false;
        return clock - lastGainClock >= EmergencyWoodStagnationTicks;
    }

    private bool IsLocalWoodStagnant(int clock, int wood = 0)
    {
        if (timberOutput != null && timberOutput.Delivered && !timberOutput.Stalled(clock) &&
            observedLocalWoodProduced <= 0 && !hasLocalWoodGainClock)
            return false;
        return IsLocalWoodStagnant(observedLocalWoodProduced, hasLocalWoodGainClock ? lastLocalWoodGainClock : -1, clock, wood);
    }

    private bool EnemyNearWoodcutterSite(int x, int y, int radius = WoodcutterEnemyProximityRadius)
    {
        if (observedEnemyTroops == null) return false;
        for (int i = 0; i < observedEnemyTroops.Count; i++) {
            var foe = observedEnemyTroops[i];
            if (Math.Max(Math.Abs(foe.X - x), Math.Abs(foe.Y - y)) <= radius)
                return true;
        }
        return false;
    }

    private bool IsUnderWoodcutterThreat(int x, int y)
    {
        return !peaceActive || frontierThreat > 0 || closeWorkforceThreat > 0 ||
            EnemyNearWoodcutterSite(x, y, 28);
    }

    private WoodcutterZoneHazard FindOrAddWoodcutterZoneHazard(int x, int y)
    {
        if (woodcutterZoneHazards == null) woodcutterZoneHazards = new List<WoodcutterZoneHazard>();
        WoodcutterZoneHazard best = null;
        int bestDist = int.MaxValue;
        for (int i = 0; i < woodcutterZoneHazards.Count; i++) {
            var h = woodcutterZoneHazards[i];
            int d = Math.Max(Math.Abs(h.X - x), Math.Abs(h.Y - y));
            if (d <= WoodcutterHazardRadius && d < bestDist) {
                best = h;
                bestDist = d;
            }
        }
        if (best == null) {
            best = new WoodcutterZoneHazard { X = x, Y = y };
            woodcutterZoneHazards.Add(best);
        }
        return best;
    }

    private void RecordWoodcutterZoneDestroyed(int x, int y, int clock)
    {
        var hazard = FindOrAddWoodcutterZoneHazard(x, y);
        hazard.Losses++;
        if (hazard.Losses >= WoodcutterHazardBlacklistThreshold) {
            hazard.Blacklisted = true;
            hazard.ExpiresClock = int.MaxValue;
        } else {
            int until = clock + WoodcutterHazardCooldown;
            if (until > hazard.ExpiresClock) hazard.ExpiresClock = until;
        }
    }

    private void RecordWoodcutterZoneStall(int x, int y, int clock)
    {
        var hazard = FindOrAddWoodcutterZoneHazard(x, y);
        hazard.StallFailures++;
        if (hazard.StallFailures >= WoodcutterHazardBlacklistThreshold) {
            hazard.Blacklisted = true;
            hazard.ExpiresClock = int.MaxValue;
        } else {
            int until = clock + WoodcutterStallZoneCooldown;
            if (until > hazard.ExpiresClock) hazard.ExpiresClock = until;
        }
    }

    private bool IsWoodcutterZoneHazardous(int x, int y, int clock)
    {
        if ((!peaceActive || frontierThreat > 0 || closeWorkforceThreat > 0) &&
            EnemyNearWoodcutterSite(x, y, WoodcutterEnemyProximityRadius))
            return true;
        if (woodcutterZoneHazards == null || woodcutterZoneHazards.Count == 0) return false;
        for (int i = 0; i < woodcutterZoneHazards.Count; i++) {
            var hazard = woodcutterZoneHazards[i];
            if (Math.Max(Math.Abs(x - hazard.X), Math.Abs(y - hazard.Y)) > WoodcutterHazardRadius)
                continue;
            if (hazard.StallFailures >= WoodcutterHazardBlacklistThreshold)
                return true;
            if (hazard.StallFailures > 0 && clock < hazard.ExpiresClock)
                return true;
            if (hazard.Losses > 0) {
                bool underThreat = IsUnderWoodcutterThreat(hazard.X, hazard.Y);
                if (hazard.Blacklisted && underThreat) return true;
                if (clock < hazard.ExpiresClock) return true;
                if (EnemyNearWoodcutterSite(hazard.X, hazard.Y, 28)) return true;
            }
        }
        return false;
    }

    private bool HasZeroLocalWoodProduced()
    {
        return observedLocalWoodProduced <= 0 &&
            (timberOutput == null || (!timberOutput.Delivered && timberOutput.LastTotal <= 0));
    }

    private bool ShouldCapStalledZeroWoodWoodcutters(int clock)
    {
        if (!HasZeroLocalWoodProduced()) return false;
        int standing = counts != null ? Count(counts, Woodcutter) : 0;
        if (standing <= 0 && (trackedWoodcutters == null || trackedWoodcutters.Count == 0)) return false;
        if (woodcuttersStalledState3) return true;
        if (workforce != null && workforce.TimberStaffed && timberOutput != null && timberOutput.Stalled(clock))
            return true;
        if (trackedWoodcutters != null) {
            foreach (var tw in trackedWoodcutters.Values) {
                if (tw.StalledState3 || clock - tw.FirstSeenClock >= WoodcutterStallGraceTicks)
                    return true;
            }
        }
        return false;
    }

    private static List<long[]> ReadNativeWoodcutterWorkers(Battlefield board, List<Building> huts)
    {
        if (board == null || huts == null || huts.Count == 0) return null;
        var employers = new Dictionary<uint, int>();
        board.WorkplaceStaff(huts, employers);
        return board.WorkerRecords(employers);
    }

    private void ObserveFrontierWoodcutters(int tick, E.PlayStateReturnData* hud, Battlefield board, List<Building> own)
    {
        if (frontierName == null || hud == null || own == null) return;
        int clock = hud->game_time;
        var huts = own.Where(b => b.Type == Woodcutter).ToList();
        var currentKeys = new HashSet<uint>();
        for (int i = 0; i < huts.Count; i++) {
            var h = huts[i];
            currentKeys.Add(h.Serial != 0 ? h.Serial : (uint)h.Id);
        }

        if (trackedWoodcutters != null) {
            foreach (uint key in trackedWoodcutters.Keys.ToArray()) {
                if (currentKeys.Contains(key)) continue;
                TrackedWoodcutter lost = trackedWoodcutters[key];
                trackedWoodcutters.Remove(key);
                if (IsUnderWoodcutterThreat(lost.X, lost.Y)) {
                    RecordWoodcutterZoneDestroyed(lost.X, lost.Y, clock);
                    if (events != null)
                        Log(tick, "Estate seat " + seat + " recorded enemy-destroyed woodcutter zone near " +
                            lost.X + "," + lost.Y + " at native " + clock + ".");
                }
            }
        }

        if (huts.Count == 0) {
            woodcuttersStalledState3 = false;
            return;
        }

        if (trackedWoodcutters == null) trackedWoodcutters = new Dictionary<uint, TrackedWoodcutter>();
        var byId = new Dictionary<int, TrackedWoodcutter>();
        for (int i = 0; i < huts.Count; i++) {
            var h = huts[i];
            uint key = h.Serial != 0 ? h.Serial : (uint)h.Id;
            TrackedWoodcutter tw;
            if (!trackedWoodcutters.TryGetValue(key, out tw)) {
                tw = new TrackedWoodcutter {
                    Id = h.Id, Serial = key, X = h.X + 1, Y = h.Y + 1, FirstSeenClock = clock
                };
                trackedWoodcutters[key] = tw;
            }
            byId[h.Id] = tw;
        }

        if (clock < nextWoodcutterWorkerSurvey) return;
        nextWoodcutterWorkerSurvey = clock + 200;

        bool noLocalWood = HasZeroLocalWoodProduced();
        bool timberStalled = timberOutput != null && timberOutput.Stalled(clock);
        if (!noLocalWood && !timberStalled) {
            woodcuttersStalledState3 = false;
            return;
        }

        if (readScore != null) {
            var score = readScore();
            ObserveLocalWoodProduction(clock, score.wood_produced[seat]);
            noLocalWood = HasZeroLocalWoodProduced();
            if (!noLocalWood && !timberStalled) {
                woodcuttersStalledState3 = false;
                return;
            }
        }

        List<long[]> workers = readWoodcutterWorkers != null
            ? readWoodcutterWorkers(board, huts)
            : ReadNativeWoodcutterWorkers(board, huts);
        if (workers != null) {
            for (int i = 0; i < workers.Count; i++) {
                var w = workers[i];
                if (w == null || w.Length < 6) continue;
                int owner = (int)w[0], type = (int)w[1], wx = (int)w[2], wy = (int)w[3], wp = (int)w[5];
                if (owner != seat || type != WoodcutterWorker || wp <= 0) continue;
                TrackedWoodcutter tw;
                if (!byId.TryGetValue(wp, out tw)) continue;
                int stateCode = w.Length > 6 ? (int)w[6] : 0;
                int action = w.Length > 7 ? (int)w[7] : 0;
                int carrying = w.Length > 8 ? (int)w[8] : 0;
                int dt = tw.LastWorkerClock > 0 && clock > tw.LastWorkerClock ? clock - tw.LastWorkerClock : 200;
                bool stationary = tw.HasWorkerPos && wx == tw.LastWorkerX && wy == tw.LastWorkerY && carrying == 0;
                bool explicitState3 = carrying == 0 && (stateCode == 3 || (action == 3 && stationary));
                if (stationary || explicitState3) {
                    tw.StalledTicks += dt;
                    if (tw.StalledTicks >= WoodcutterStallGraceTicks) tw.StalledState3 = true;
                } else if (carrying > 0) {
                    tw.StalledTicks = 0;
                    tw.StalledState3 = false;
                }
                tw.HasWorkerPos = true;
                tw.LastWorkerX = wx;
                tw.LastWorkerY = wy;
                tw.LastWorkerClock = clock;
            }
        }

        bool anyStalled = false;
        foreach (var tw in trackedWoodcutters.Values) {
            bool ageStalled = noLocalWood && clock - tw.FirstSeenClock >= WoodcutterStallGraceTicks;
            if (tw.StalledState3 || ageStalled) {
                anyStalled = true;
                if (!tw.CountedStall) {
                    tw.CountedStall = true;
                    RecordWoodcutterZoneStall(tw.X, tw.Y, clock);
                }
            }
        }
        woodcuttersStalledState3 = noLocalWood && anyStalled;
    }

    private static int EstateLastTimeout(Dictionary<int,int> timeouts,int cell)
    {
        int when;
        return timeouts.TryGetValue(cell,out when) ? when : -1;
    }

    private static bool ReciprocalStep(E.LogicDebugInfo from,int nx,int ny,int[] step,
        Func<int,int,E.LogicDebugInfo> read,out E.LogicDebugInfo to)
    {
        to=default(E.LogicDebugInfo);
        if((from.path_linkage_layer & step[2])==0)return false;
        to=read(nx,ny);
        return (to.path_linkage_layer & step[3])!=0;
    }

    private bool FindCopperOrchardSite(Plan plan,List<Building> own,List<Building> world,
        out int x,out int y,out string reason)
    {
        return FindCopperOrchardSite(plan,0,own,world,out x,out y,out reason);
    }

    private bool FindCopperOrchardSite(Plan plan,int clock,List<Building> own,List<Building> world,
        out int x,out int y,out string reason,int gold=-1)
    {
        x=y=0;
        reason=null;
        var read=layerTerrain ?? Terrain;
        var stockpileReserve=StockpileExpansionReserve(world,InnerLayer,read);
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            stockpileReserve.Contains(EstateCell(px,py)) || TileBlockedByInFlightSettlement(px,py);
        Func<int,int,bool> allowed=(px,py)=>{
            if(IsFarmSiteRejected(Orchard,px,py,clock))return false;
            int lx=px, ly=py, ox=px-OrchardOriginOffset, oy=py-OrchardOriginOffset;
            return !FrontierMineralReserved(plan.Type,px,py) && !FrontierMineralReserved(plan.Type,ox+1,oy+1) &&
                LayerPlacement(plan,world,ref lx,ref ly,null,stockpileReserve) &&
                LayerPlacement(plan,world,ref ox,ref oy,null,stockpileReserve);
        };
        bool hasStandingFood=own.Any(b=>IsFertileFarm(b.Type) || b.Type==Hunter || b.Type==Bakery);
        bool allowFarFallback=!hasStandingFood && (gold<0 || gold>=FarFarmMinGold);
        int granKeepOffset=own.Where(b=>b.Type==Granary)
            .Select(h=>SupportDistance(home.X,home.Y,h.X,h.Y)).DefaultIfEmpty(0).Max()+OrchardOriginOffset+4;
        var alliedEstateSeats=EffectiveAlliedEstateSeats();
        int localX, localY, localDist;
        bool hasLocal=SelectCopperOrchardSite(home,plan.Radius,own,world,closedWorkerGates.Keys,orchardTimeouts,
            read,reserved,allowed,out localX,out localY,out localDist,alliedEstateSeats);
        bool localAcceptable=hasLocal &&
            (localDist<=MaxFarmWalkSteps || allowFarFallback && localDist<=FarFarmAbsoluteMaxSteps);
        if(hasLocal && localDist<=MaxFarmWalkSteps && localDist<=Math.Max(0,plan.Radius-granKeepOffset)) {
            x=localX; y=localY;
            int site=EstateCell(x,y);
            reason="fertile clear orchard footprint with a worker-linked granary approach of "+localDist+" ground steps";
            if(orchardTimeouts.ContainsKey(site))reason+=", oldest timeout among eligible cursors";
            return true;
        }
        int wideX, wideY, wideDist, usedRadius;
        bool hasWide=SelectFrontierFarmSite(Orchard,home,Math.Max(plan.Radius+45,135),clock,own,world,
            closedWorkerGates.Keys,farmSiteRetryAfter,farmBlacklistedSites,read,reserved,allowed,
            out wideX,out wideY,out wideDist,out usedRadius,MaxFarmWalkSteps,allowFarFallback,alliedEstateSeats);
        if(localAcceptable && (!hasWide || localDist<=wideDist)) {
            x=localX; y=localY;
            int site=EstateCell(x,y);
            reason="fertile clear orchard footprint with a worker-linked granary approach of "+localDist+" ground steps";
            if(orchardTimeouts.ContainsKey(site))reason+=", oldest timeout among eligible cursors";
            return true;
        }
        if(!hasWide)return false;
        x=wideX; y=wideY;
        reason="widened fertile orchard footprint (radius "+usedRadius+") with a worker-linked granary approach of "+wideDist+" ground steps";
        return true;
    }

    private static void FarmPlotGeometry(int type,out int originOffset,out int plotWidth,out int minOasis,out bool hasAppleTrees)
    {
        if(type==WheatFarm || type==HopsFarm) {
            originOffset=WheatFarmOriginOffset;
            plotWidth=WheatFarmPlotWidth;
            minOasis=WheatFarmMinOasisTiles;
            hasAppleTrees=false;
            return;
        }
        originOffset=OrchardOriginOffset;
        plotWidth=OrchardPlotWidth;
        minOasis=OrchardMinOasisTiles;
        hasAppleTrees=type==Orchard;
    }

    private static bool FarmFootprintClear(int type,int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || read(x,y).town_oasis<=0)return false;
        int originOffset, plotWidth, minOasis;
        bool hasAppleTrees;
        FarmPlotGeometry(type,out originOffset,out plotWidth,out minOasis,out hasAppleTrees);
        int ox = x - originOffset, oy = y - originOffset;
        int baseHeight = -1, oasis = 0, remaining = plotWidth * plotWidth;
        for(int px=ox;px<ox+plotWidth;px++)for(int py=oy;py<oy+plotWidth;py++) {
            remaining--;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved(px,py))return false;
            var tile=read(px,py);
            if(!OrchardPlotTile(tile) || tile.town_iron>0 || tile.town_stone_value>0)return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
            if(OrchardOasisTile(tile.logic2_layer & 0xFF))oasis++;
            if(oasis+remaining<minOasis)return false;
        }
        return oasis>=minOasis;
    }

    private static bool FarmShedContains(int siteX,int siteY,int originOffset,int px,int py)
    {
        int ox=siteX-originOffset, oy=siteY-originOffset;
        return px>=ox && px<ox+OrchardWidth && py>=oy && py<oy+OrchardWidth;
    }

    private static bool FarmShedIntersects(int siteX,int siteY,int originOffset,HashSet<int> cells)
    {
        if(cells==null || cells.Count==0)return false;
        int ox=siteX-originOffset, oy=siteY-originOffset;
        for(int px=ox;px<ox+OrchardWidth;px++)for(int py=oy;py<oy+OrchardWidth;py++)
            if(GameWorld.ContainsCoordinate(px,py) && cells.Contains(EstateCell(px,py)))return true;
        return false;
    }

    private static int MinPreFarmExitDistance(int siteX,int siteY,int originOffset,Dictionary<int,int> preHubDist)
    {
        int ox=siteX-originOffset, oy=siteY-originOffset, best=int.MaxValue;
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outX=px<ox || px>=ox+OrchardWidth, outY=py<oy || py>=oy+OrchardWidth;
            int d;
            if(outX!=outY && GameWorld.ContainsCoordinate(px,py) &&
                preHubDist.TryGetValue(EstateCell(px,py),out d) && d<best)best=d;
        }
        return best;
    }

    private static bool HubToFarmDistance(HashSet<int> hubSeeds,HashSet<int> allowedGround,
        int siteX,int siteY,int originOffset,bool excludeShed,Func<int,int,E.LogicDebugInfo> read,out int distance)
    {
        distance=0;
        int ox=siteX-originOffset, oy=siteY-originOffset;
        var postExits=new HashSet<int>();
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outX=px<ox || px>=ox+OrchardWidth, outY=py<oy || py>=oy+OrchardWidth;
            if(outX!=outY && GameWorld.ContainsCoordinate(px,py)) {
                int cell=EstateCell(px,py);
                if(allowedGround.Contains(cell) && (!excludeShed || !FarmShedContains(siteX,siteY,originOffset,px,py)))
                    postExits.Add(cell);
            }
        }
        if(postExits.Count==0)return false;
        var dist=new Dictionary<int,int>();
        var queue=new Queue<int>();
        foreach(int seed in hubSeeds) {
            int sx=seed/GameWorld.NativeWidth, sy=seed%GameWorld.NativeWidth;
            if(allowedGround.Contains(seed) && (!excludeShed || !FarmShedContains(siteX,siteY,originOffset,sx,sy)) &&
                !dist.ContainsKey(seed)) {
                dist.Add(seed,0);
                queue.Enqueue(seed);
            }
        }
        if(queue.Count==0)return false;
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int steps=dist[current];
            if(postExits.Contains(current)) { distance=steps; return true; }
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                if(excludeShed && FarmShedContains(siteX,siteY,originOffset,nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!allowedGround.Contains(next) || dist.ContainsKey(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                dist.Add(next,steps+1);
                queue.Enqueue(next);
            }
        }
        return false;
    }

    private static bool TryPostPlacementFarmDistance(HashSet<int> keepSeeds,HashSet<int> hubSeeds,
        HashSet<int> workerGround,Dictionary<int,int> preHubDist,Func<int,int,E.LogicDebugInfo> read,
        int siteX,int siteY,int originOffset,bool hasAppleTrees,out int distance)
    {
        if(hasAppleTrees)
            return TryPostPlacementOrchardDistance(keepSeeds,hubSeeds,workerGround,preHubDist,read,siteX,siteY,out distance);
        distance=0;
        int ox=siteX-originOffset, oy=siteY-originOffset;
        if(!FarmShedIntersects(siteX,siteY,originOffset,workerGround)) {
            int preBest=MinPreFarmExitDistance(siteX,siteY,originOffset,preHubDist);
            if(preBest==int.MaxValue)return false;
            distance=preBest;
            return true;
        }
        bool touchesSeeds=FarmShedIntersects(siteX,siteY,originOffset,keepSeeds) ||
            FarmShedIntersects(siteX,siteY,originOffset,hubSeeds);
        if(!touchesSeeds && BoxRingLocallyConnected(ox,ox+OrchardWidth-1,oy,oy+OrchardWidth-1,workerGround,read)) {
            int preBest=MinPreFarmExitDistance(siteX,siteY,originOffset,preHubDist);
            if(preBest==int.MaxValue)return false;
            distance=preBest;
            return true;
        }
        var postGround=new HashSet<int>();
        var queue=new Queue<int>();
        foreach(int seed in keepSeeds) {
            int sx=seed/GameWorld.NativeWidth, sy=seed%GameWorld.NativeWidth;
            if(!FarmShedContains(siteX,siteY,originOffset,sx,sy) && postGround.Add(seed))queue.Enqueue(seed);
        }
        if(queue.Count==0)return false;
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny) || FarmShedContains(siteX,siteY,originOffset,nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!workerGround.Contains(next) || postGround.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                postGround.Add(next);
                queue.Enqueue(next);
            }
        }
        return HubToFarmDistance(hubSeeds,postGround,siteX,siteY,originOffset,false,read,out distance);
    }

    private static bool SelectFrontierFarmSite(int type,Building keep,int baseRadius,int clock,
        List<Building> own,List<Building> world,IEnumerable<int> closedGates,
        Dictionary<long,int> retryAfter,HashSet<long> blacklisted,
        Func<int,int,E.LogicDebugInfo> terrain,Func<int,int,bool> reserved,Func<int,int,bool> allowed,
        out int x,out int y,out int distance,out int usedRadius,
        int maxWalkSteps=MaxFarmWalkSteps,bool allowFarFallback=false,HashSet<int> alliedSeats=null)
    {
        x=y=distance=usedRadius=0;
        if(keep==null || terrain==null)return false;
        int hubType=(type==WheatFarm || type==HopsFarm) ? Stockpile : Granary;
        var hubs=own.Where(b=>b.Type==hubType).ToList();
        if(hubs.Count==0 && hubType==Stockpile)hubs=own.Where(b=>b.Type==Granary).ToList();
        if(hubs.Count==0)return false;
        int originOffset, plotWidth, minOasis;
        bool hasAppleTrees;
        FarmPlotGeometry(type,out originOffset,out plotWidth,out minOasis,out hasAppleTrees);

        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            if(!GameWorld.ContainsCoordinate(px,py))return new E.LogicDebugInfo();
            int cell=EstateCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=terrain(px,py);
            return tile;
        };
        var reservedCache=new Dictionary<int,bool>();
        Func<int,int,bool> isReserved=(px,py)=>{
            if(reserved==null)return false;
            int cell=EstateCell(px,py);
            bool hit;
            if(!reservedCache.TryGetValue(cell,out hit))reservedCache[cell]=hit=reserved(px,py);
            return hit;
        };

        HashSet<int> openGates, camps;
        WorkerRoutePassages(keep,world,closedGates,out openGates,out camps);
        int hubKeepOffset=hubs.Max(h=>SupportDistance(keep.X,keep.Y,h.X,h.Y))+originOffset+4;
        int r0=Math.Max(baseRadius,85);
        int[] radii={ r0, Math.Max(r0+45,135), Math.Max(r0+100,190) };
        var fertileCells=new List<int>();
        var seenCells=new HashSet<int>();
        var failedGeometry=new HashSet<int>();
        int prevRadius=-1;
        bool prevHubReachable=true;
        bool prevHadUnreachedCells=false;
        int overallBestSite=-1, overallBestDistance=int.MaxValue, overallBestOasis=-1, overallBestRadius=0;

        Action<int,int> considerCell=(px,py)=>{
            if(!GameWorld.ContainsCoordinate(px,py))return;
            int cell=EstateCell(px,py);
            if(!seenCells.Add(cell))return;
            var tile=read(px,py);
            if(tile.town_oasis<=0 || !OrchardPlotTile(tile) || tile.town_iron>0 || tile.town_stone_value>0)return;
            if(IsFarmSiteRejected(retryAfter,blacklisted,type,px,py,clock))return;
            if(!WithinKeepEstate(keep,world,px,py,alliedSeats))return;
            fertileCells.Add(cell);
        };

        foreach(int r in radii) {
            int beforeCount=fertileCells.Count;
            int minX=Math.Max(0,keep.X-r), maxX=Math.Min(GameWorld.NativeWidth-1,keep.X+r);
            int minY=Math.Max(0,keep.Y-r), maxY=Math.Min(GameWorld.NativeWidth-1,keep.Y+r);
            int step=prevRadius<0 && r<=90 ? 1 : 2;
            for(int px=minX;px<=maxX;px+=step) {
                for(int py=minY;py<=maxY;py+=step) {
                    if(prevRadius>=0 && Math.Abs(px-keep.X)<=prevRadius && Math.Abs(py-keep.Y)<=prevRadius)continue;
                    if(step==1) {
                        considerCell(px,py);
                    } else {
                        var probe=read(px,py);
                        if(probe.town_oasis<=0)continue;
                        for(int ox=-1;ox<=1;ox++)for(int oy=-1;oy<=1;oy++)
                            considerCell(px+ox,py+oy);
                    }
                }
            }
            prevRadius=r;
            bool hasNew=fertileCells.Count>beforeCount;
            bool hasUnfailed=false;
            for(int i=0;i<fertileCells.Count;i++) {
                if(!failedGeometry.Contains(fertileCells[i])) { hasUnfailed=true; break; }
            }
            if(!hasUnfailed || (!hasNew && !prevHadUnreachedCells && prevHubReachable))continue;

            int routeRadius=Math.Min(GameWorld.NativeWidth,r+60);
            HashSet<int> keepSeeds;
            var workerGround=WorkerGroundComponent(keep,routeRadius,world,openGates,camps,read,out keepSeeds);
            if(workerGround.Count==0) { prevHubReachable=false; continue; }
            var hubSeeds=CollectGranaryApproaches(keep,routeRadius,hubs,workerGround,read);
            if(hubSeeds.Count==0) { prevHubReachable=false; continue; }
            var preHubDist=GranaryDistances(hubSeeds,workerGround,read);
            if(preHubDist.Count==0) { prevHubReachable=false; continue; }
            prevHubReachable=true;
            prevHadUnreachedCells=false;

            var candidates=new List<OrchardCandidate>();
            for(int i=0;i<fertileCells.Count;i++) {
                int cell=fertileCells[i];
                if(failedGeometry.Contains(cell))continue;
                int cx=cell/GameWorld.NativeWidth, cy=cell%GameWorld.NativeWidth;
                int preDist=MinPreFarmExitDistance(cx,cy,originOffset,preHubDist);
                if(preDist==int.MaxValue) { prevHadUnreachedCells=true; continue; }
                candidates.Add(new OrchardCandidate {
                    Cell=cell, Timeout=-1, PreDistance=preDist, Oasis=read(cx,cy).town_oasis
                });
            }
            if(candidates.Count==0)continue;

            candidates.Sort((a,b)=>{
                if(a.PreDistance!=b.PreDistance)return a.PreDistance.CompareTo(b.PreDistance);
                if(a.Oasis!=b.Oasis)return b.Oasis.CompareTo(a.Oasis);
                return a.Cell.CompareTo(b.Cell);
            });

            int bestSite=-1, bestDistance=overallBestSite>=0 ? overallBestDistance : int.MaxValue, bestOasis=-1;
            for(int i=0;i<candidates.Count;i++) {
                var c=candidates[i];
                if(c.PreDistance>bestDistance)break;
                int cx=c.Cell/GameWorld.NativeWidth, cy=c.Cell%GameWorld.NativeWidth;
                if(!FarmFootprintClear(type,cx,cy,read,isReserved) || (allowed!=null && !allowed(cx,cy))) {
                    failedGeometry.Add(c.Cell);
                    continue;
                }
                int postDist;
                if(!TryPostPlacementFarmDistance(keepSeeds,hubSeeds,workerGround,preHubDist,read,
                    cx,cy,originOffset,hasAppleTrees,out postDist))continue;
                if(bestSite<0 && postDist<=bestDistance ||
                    bestSite>=0 && (postDist<bestDistance ||
                        postDist==bestDistance && (c.Oasis>bestOasis || c.Oasis==bestOasis && c.Cell<bestSite))) {
                    bestSite=c.Cell;
                    bestDistance=postDist;
                    bestOasis=c.Oasis;
                }
            }
            if(bestSite>=0 && (overallBestSite<0 || bestDistance<overallBestDistance ||
                bestDistance==overallBestDistance && (bestOasis>overallBestOasis || bestOasis==overallBestOasis && bestSite<overallBestSite))) {
                overallBestSite=bestSite;
                overallBestDistance=bestDistance;
                overallBestOasis=bestOasis;
                overallBestRadius=r;
            }
            // Early-return only when the best verified walk distance cannot be beaten by any site outside ring r.
            if(overallBestSite>=0 && overallBestDistance<=maxWalkSteps &&
                overallBestDistance<=Math.Max(0,r-hubKeepOffset)) {
                x=overallBestSite/GameWorld.NativeWidth;
                y=overallBestSite%GameWorld.NativeWidth;
                distance=overallBestDistance;
                usedRadius=overallBestRadius;
                return true;
            }
        }
        if(overallBestSite<0)return false;
        if(overallBestDistance>maxWalkSteps && (!allowFarFallback || overallBestDistance>FarFarmAbsoluteMaxSteps))
            return false;
        x=overallBestSite/GameWorld.NativeWidth;
        y=overallBestSite%GameWorld.NativeWidth;
        distance=overallBestDistance;
        usedRadius=overallBestRadius;
        return true;
    }

    private bool FindFrontierFarmSite(Plan plan,int clock,List<Building> own,List<Building> world,
        out int x,out int y,out string reason,int gold=-1)
    {
        x=y=0;
        reason=null;
        var read=layerTerrain ?? Terrain;
        var stockpileReserve=StockpileExpansionReserve(world,InnerLayer,read);
        int originOffset, plotWidth, minOasis;
        bool hasAppleTrees;
        FarmPlotGeometry(plan.Type,out originOffset,out plotWidth,out minOasis,out hasAppleTrees);
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            stockpileReserve.Contains(EstateCell(px,py)) || TileBlockedByInFlightSettlement(px,py);
        Func<int,int,bool> allowed=(px,py)=>{
            if(IsFarmSiteRejected(plan.Type,px,py,clock))return false;
            int lx=px, ly=py, ox=px-originOffset, oy=py-originOffset;
            return !FrontierMineralReserved(plan.Type,px,py) && !FrontierMineralReserved(plan.Type,ox+1,oy+1) &&
                LayerPlacement(plan,world,ref lx,ref ly,null,stockpileReserve) &&
                LayerPlacement(plan,world,ref ox,ref oy,null,stockpileReserve);
        };
        bool hasStandingFood=own.Any(b=>IsFertileFarm(b.Type) || b.Type==Hunter || b.Type==Bakery);
        bool allowFarFallback=!hasStandingFood && (gold<0 || gold>=FarFarmMinGold);
        int distance, usedRadius;
        if(!SelectFrontierFarmSite(plan.Type,home,plan.Radius,clock,own,world,closedWorkerGates.Keys,
            farmSiteRetryAfter,farmBlacklistedSites,read,reserved,allowed,out x,out y,out distance,out usedRadius,
            MaxFarmWalkSteps,allowFarFallback,EffectiveAlliedEstateSeats()))
            return false;
        string hubLabel=(plan.Type==WheatFarm || plan.Type==HopsFarm) ? "stockpile" : "granary";
        reason="fertile clear "+plan.Name+" footprint (radius "+usedRadius+") with a worker-linked "+hubLabel+
            " approach of "+distance+" ground steps";
        return true;
    }

    private struct OrchardCandidate
    {
        public int Cell, Timeout, PreDistance, Oasis;
    }

    private static bool OrchardShedContains(int siteX,int siteY,int px,int py)
    {
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        return px>=ox && px<ox+OrchardWidth && py>=oy && py<oy+OrchardWidth;
    }

    private static bool OrchardAppleTreeContains(int siteX,int siteY,int px,int py)
    {
        int rx=px-(siteX-OrchardOriginOffset), ry=py-(siteY-OrchardOriginOffset);
        for(int i=0;i<OrchardAppleTreeOffsets.Length;i++)
            if(OrchardAppleTreeOffsets[i][0]==rx && OrchardAppleTreeOffsets[i][1]==ry)return true;
        return false;
    }

    private static bool OrchardPlacementBlocks(int siteX,int siteY,int px,int py)
    {
        return OrchardShedContains(siteX,siteY,px,py) || OrchardAppleTreeContains(siteX,siteY,px,py);
    }

    private static bool OrchardShedIntersects(int siteX,int siteY,HashSet<int> cells)
    {
        if(cells==null || cells.Count==0)return false;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        for(int px=ox;px<ox+OrchardWidth;px++)for(int py=oy;py<oy+OrchardWidth;py++)
            if(GameWorld.ContainsCoordinate(px,py) && cells.Contains(EstateCell(px,py)))return true;
        return false;
    }

    private static bool OrchardPlacementIntersects(int siteX,int siteY,HashSet<int> cells)
    {
        if(OrchardShedIntersects(siteX,siteY,cells))return true;
        if(cells==null || cells.Count==0)return false;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        foreach(var offset in OrchardAppleTreeOffsets) {
            int tx=ox+offset[0], ty=oy+offset[1];
            if(GameWorld.ContainsCoordinate(tx,ty) && cells.Contains(EstateCell(tx,ty)))return true;
        }
        return false;
    }

    private static bool SelectCopperOrchardSite(Building keep,int radius,List<Building> own,List<Building> world,
        IEnumerable<int> closedGates,Dictionary<int,int> timeouts,Func<int,int,E.LogicDebugInfo> terrain,
        Func<int,int,bool> reserved,Func<int,int,bool> allowed,out int x,out int y,out int distance,
        HashSet<int> alliedSeats=null)
    {
        x=y=distance=0;
        if(keep==null)return false;
        var granaries=own.Where(b=>b.Type==Granary).ToList();
        if(granaries.Count==0)return false;
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=EstateCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=terrain(px,py);
            return tile;
        };
        var reservedCache=new Dictionary<int,bool>();
        Func<int,int,bool> isReserved=(px,py)=>{
            if(reserved==null)return false;
            int cell=EstateCell(px,py);
            bool hit;
            if(!reservedCache.TryGetValue(cell,out hit))reservedCache[cell]=hit=reserved(px,py);
            return hit;
        };
        int routeRadius=radius+90;
        HashSet<int> openGates, camps, keepSeeds;
        WorkerRoutePassages(keep,world,closedGates,out openGates,out camps);
        var workerGround=WorkerGroundComponent(keep,routeRadius,world,openGates,camps,read,out keepSeeds);
        if(workerGround.Count==0)return false;
        var granarySeeds=CollectGranaryApproaches(keep,routeRadius,granaries,workerGround,read);
        if(granarySeeds.Count==0)return false;
        var preGranaryDist=GranaryDistances(granarySeeds,workerGround,read);
        if(preGranaryDist.Count==0)return false;
        var candidates=new List<OrchardCandidate>();
        for(int px=Math.Max(0,keep.X-radius);px<=Math.Min(GameWorld.NativeWidth-1,keep.X+radius);px++) {
            for(int py=Math.Max(0,keep.Y-radius);py<=Math.Min(GameWorld.NativeWidth-1,keep.Y+radius);py++) {
                var tile=read(px,py);
                if(tile.town_oasis<=0 || !OrchardPlotTile(tile))continue;
                int preDist=MinPreGranaryExitDistance(px,py,preGranaryDist);
                if(preDist==int.MaxValue)continue;
                int cell=EstateCell(px,py);
                candidates.Add(new OrchardCandidate {
                    Cell=cell,
                    Timeout=EstateLastTimeout(timeouts,cell),
                    PreDistance=preDist,
                    Oasis=tile.town_oasis
                });
            }
        }
        // Validate expensive footprint, reservation, estate and post-placement checks lazily in
        // priority order so search stops as soon as pre-placement distance exceeds the best route.
        Func<int,int,bool> eligible=(px,py)=>
            OrchardFootprintClear(px,py,read,isReserved) && WithinKeepEstate(keep,world,px,py,alliedSeats) &&
            (allowed==null || allowed(px,py));
        int site=SelectPostPlacementOrchard(candidates,keepSeeds,granarySeeds,workerGround,preGranaryDist,read,eligible,out distance);
        if(site<0)return false;
        x=site/GameWorld.NativeWidth;
        y=site%GameWorld.NativeWidth;
        return true;
    }

    private static bool OrchardGround(E.LogicDebugInfo tile)
    {
        return OrchardLevelGround(tile) && !EstateTree(tile);
    }

    private static bool OrchardLevelGround(E.LogicDebugInfo tile)
    {
        return tile.structure_layer==0 && tile.path_connection_layer>0 && tile.path_linkage_layer>0 &&
            tile.height_layer==tile.default_height_layer && !TeamEnclosure.Wall(tile) &&
            (tile.logic_layer&(PlannedMoatFlag|MoatFlag))==0;
    }

    private static void WorkerRoutePassages(Building keep,IList<Building> world,IEnumerable<int> closedGates,
        out HashSet<int> openGates,out HashSet<int> camps)
    {
        var closed=new HashSet<int>(closedGates ?? Enumerable.Empty<int>());
        openGates=new HashSet<int>(world.Where(b=>b.Owner==keep.Owner && TeamEnclosure.Gate(b.Type) &&
            !closed.Contains(b.Id)).Select(b=>b.Id));
        camps=new HashSet<int>(world.Where(b=>b.Owner==keep.Owner && b.Type==Campground &&
            SupportDistance(b.X,b.Y,keep.X+3,keep.Y+3)<=12).Select(b=>b.Id));
    }

    private static bool OrchardWalkable(E.LogicDebugInfo tile,HashSet<int> openGates,HashSet<int> camps)
    {
        // Wild forest trees with open path_linkage_layer are natively walkable (matching
        // CastleLayers.cs ground traversal) and off-shed plot trees are cleared by mapper 72;
        // impassable trunks (such as planted apple trees) carry path_linkage_layer == 0.
        if(tile.path_connection_layer<=0 || tile.path_linkage_layer<=0 ||
            (tile.logic_layer&(PlannedMoatFlag|MoatFlag))!=0)return false;
        if(openGates.Contains(tile.structure_layer))return true;
        return (tile.structure_layer==0 || camps.Contains(tile.structure_layer)) &&
            tile.height_layer==tile.default_height_layer && !TeamEnclosure.Wall(tile);
    }

    private static bool OrchardOasisTile(int ground)
    {
        return ground==OrchardLushGrass || ground==OrchardOasisGrass;
    }

    private static bool OrchardPlotTile(E.LogicDebugInfo tile)
    {
        int ground = tile.logic2_layer & 0xFF;
        return OrchardLevelGround(tile) && tile.occupancy_layer == 0 &&
            (tile.logic_layer & OrchardLogicOpen) != 0 && (tile.logic_layer & ~OrchardLogicAllowed) == 0 &&
            (ground == OrchardGrassEdge || OrchardOasisTile(ground));
    }

    private static bool OrchardFootprintClear(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        // Mapper 72 validates the full 10x10 plot anchored five tiles northwest of the cursor
        // (the 3x3 shed plus its eight orchard trees) without mutating native preview layers.
        // Native placement requires cursor town_oasis > 0, clears trees/shrubs (0x1000/0x2000),
        // rejects existing farm plots (0x0004), water/obstacles and height changes, requires
        // every cell's low byte to be exact grass/oasis (0x01, 0x10, 0x80) and >= 50 oasis cells
        // (0x10 or 0x80). Individual edge cells with town_oasis == 0 are natively accepted.
        if(!GameWorld.ContainsCoordinate(x,y) || read(x,y).town_oasis<=0)return false;
        int ox = x - OrchardOriginOffset, oy = y - OrchardOriginOffset;
        int baseHeight = -1, oasis = 0, remaining = OrchardPlotWidth * OrchardPlotWidth;
        for(int px=ox;px<ox+OrchardPlotWidth;px++)for(int py=oy;py<oy+OrchardPlotWidth;py++) {
            remaining--;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved(px,py))return false;
            var tile=read(px,py);
            if(!OrchardPlotTile(tile))return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
            if(OrchardOasisTile(tile.logic2_layer & 0xFF))oasis++;
            if(oasis+remaining<OrchardMinOasisTiles)return false;
        }
        return oasis>=OrchardMinOasisTiles;
    }

    private static bool InnFootprintClear(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        int baseHeight = -1;
        for(int dx=-InnFootprintRadius;dx<=InnFootprintRadius;dx++)for(int dy=-InnFootprintRadius;dy<=InnFootprintRadius;dy++) {
            int px=x+dx, py=y+dy;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved(px,py))return false;
            var tile=read(px,py);
            if(!OrchardGround(tile) || tile.occupancy_layer!=0 ||
                (tile.logic_layer & OrchardLogicOpen)==0 || (tile.logic_layer & ~InnLogicAllowed)!=0)return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
        }
        return true;
    }

    private bool FindCopperInnSite(Plan plan,List<Building> own,List<Building> world,out int x,out int y,out string reason)
    {
        x=y=0;
        reason=null;
        var stockpileReserve=StockpileExpansionReserve(world,InnerLayer);
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            stockpileReserve.Contains(EstateCell(px,py)) || TileBlockedByInFlightSettlement(px,py);
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=EstateCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=Terrain(px,py);
            return tile;
        };
        int bestCell=-1, bestTimeout=int.MaxValue, bestDistance=int.MaxValue;
        string bestReason=null;
        int radius=plan.Radius;
        for(int px=Math.Max(InnFootprintRadius,home.X-radius);px<=Math.Min(GameWorld.NativeWidth-1-InnFootprintRadius,home.X+radius);px++) {
            for(int py=Math.Max(InnFootprintRadius,home.Y-radius);py<=Math.Min(GameWorld.NativeWidth-1-InnFootprintRadius,home.Y+radius);py++) {
                int distance=SupportDistance(home.X,home.Y,px,py);
                if(distance<6)continue;
                int cell=EstateCell(px,py);
                int timeout=EstateLastTimeout(innTimeouts,cell);
                if(timeout>bestTimeout || timeout==bestTimeout && distance>=bestDistance)continue;
                var tile=read(px,py);
                int lx=px, ly=py;
                string estateReason;
                if(!OrchardGround(tile) || FrontierMineralReserved(plan.Type,px,py) ||
                    !InnFootprintClear(px,py,read,reserved) || !LayerPlacement(plan,world,ref lx,ref ly) ||
                    !EstatePlacement(plan,own,world,px,py,tile,out estateReason))continue;
                bestCell=cell;
                bestTimeout=timeout;
                bestDistance=distance;
                bestReason=estateReason+", clear 5x5 inn footprint";
            }
        }
        if(bestCell<0)return false;
        x=bestCell/GameWorld.NativeWidth;
        y=bestCell%GameWorld.NativeWidth;
        reason=bestReason;
        return true;
    }

    private static HashSet<int> WorkerGroundComponent(Building keep,int radius,IList<Building> world,
        HashSet<int> openGates,HashSet<int> camps,Func<int,int,E.LogicDebugInfo> read,out HashSet<int> seeds)
    {
        seeds=new HashSet<int>();
        var component=new HashSet<int>();
        if(keep==null)return component;
        var body=new HashSet<int>();
        for(int px=Math.Max(0,keep.X-2);px<=Math.Min(GameWorld.NativeWidth-1,keep.X+12);px++)
            for(int py=Math.Max(0,keep.Y-2);py<=Math.Min(GameWorld.NativeWidth-1,keep.Y+12);py++)
                if(read(px,py).structure_layer==keep.Id)body.Add(EstateCell(px,py));
        if(body.Count==0)return component;
        var entries=new HashSet<int>(world.Where(b=>b.Owner==keep.Owner && IsKeepDoor(b.Type) &&
            SupportDistance(b.X,b.Y,keep.X+3,keep.Y+3)<=10).Select(b=>b.Id));
        var attachedEntries=new HashSet<int>();
        foreach(int cell in body) {
            int cx=cell/GameWorld.NativeWidth, cy=cell%GameWorld.NativeWidth;
            foreach(var step in OrchardSteps) {
                int nx=cx+step[0], ny=cy+step[1];
                if(GameWorld.ContainsCoordinate(nx,ny) && entries.Contains(read(nx,ny).structure_layer))
                    attachedEntries.Add(read(nx,ny).structure_layer);
            }
        }
        var queue=new Queue<int>();
        for(int px=Math.Max(0,keep.X-3);px<=Math.Min(GameWorld.NativeWidth-1,keep.X+13);px++) {
            for(int py=Math.Max(0,keep.Y-3);py<=Math.Min(GameWorld.NativeWidth-1,keep.Y+13);py++) {
                var via=read(px,py);
                bool floor=body.Contains(EstateCell(px,py)) && via.height_layer==via.default_height_layer;
                bool door=attachedEntries.Contains(via.structure_layer);
                if((!floor && !door) || via.path_connection_layer<=0 ||
                    (via.logic_layer&(PlannedMoatFlag|MoatFlag))!=0)continue;
                foreach(var step in OrchardSteps) {
                    int nx=px+step[0], ny=py+step[1];
                    if(!GameWorld.ContainsCoordinate(nx,ny) || SupportDistance(keep.X,keep.Y,nx,ny)>radius)continue;
                    E.LogicDebugInfo ground;
                    if(!ReciprocalStep(via,nx,ny,step,read,out ground))continue;
                    if(!OrchardWalkable(ground,openGates,camps) || openGates.Contains(ground.structure_layer))continue;
                    int next=EstateCell(nx,ny);
                    seeds.Add(next);
                    if(component.Add(next))queue.Enqueue(next);
                }
            }
        }
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny) || SupportDistance(keep.X,keep.Y,nx,ny)>radius)continue;
                int next=EstateCell(nx,ny);
                if(component.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor) || !OrchardWalkable(neighbor,openGates,camps))continue;
                component.Add(next);
                queue.Enqueue(next);
            }
        }
        return component;
    }

    private static HashSet<int> ReachableKeepGroundWithinSteps(Building keep, int maxRadius, int maxWalkSteps,
        IList<Building> world, IEnumerable<int> closedGates, Func<int, int, E.LogicDebugInfo> read,
        HashSet<int> targetCells = null)
    {
        var reached = new HashSet<int>();
        if (keep == null || read == null || maxRadius <= 0 || maxWalkSteps <= 0) return reached;
        var openGates = new HashSet<int>();
        var camps = new HashSet<int>();
        if (world != null)
            WorkerRoutePassages(keep, world, closedGates, out openGates, out camps);

        const int ImpassableTerrain = 0x0001 | 0x0080 | 0x100000 | 0x20000000 | PlannedMoatFlag | MoatFlag;
        Func<E.LogicDebugInfo, bool> walkable = tile =>
            (tile.logic_layer & ImpassableTerrain) == 0 && OrchardWalkable(tile, openGates, camps);

        int minX = Math.Max(0, keep.X - maxRadius);
        int maxX = Math.Min(GameWorld.NativeWidth - 1, keep.X + maxRadius);
        int minY = Math.Max(0, keep.Y - maxRadius);
        int maxY = Math.Min(GameWorld.NativeWidth - 1, keep.Y + maxRadius);
        int boxW = maxX - minX + 1;
        int boxH = maxY - minY + 1;
        var distPlusOne = new int[boxW * boxH];

        var body = new HashSet<int>();
        for (int px = Math.Max(0, keep.X - 2); px <= Math.Min(GameWorld.NativeWidth - 1, keep.X + 12); px++)
            for (int py = Math.Max(0, keep.Y - 2); py <= Math.Min(GameWorld.NativeWidth - 1, keep.Y + 12); py++)
                if (read(px, py).structure_layer == keep.Id) body.Add(EstateCell(px, py));

        var queue = new Queue<int>();
        int foundTargets = 0;
        int targetGoal = targetCells != null ? targetCells.Count : -1;

        Action<int, int, int> enqueue = (px, py, stepPlusOne) => {
            int idx = (px - minX) * boxH + (py - minY);
            if (distPlusOne[idx] != 0) return;
            distPlusOne[idx] = stepPlusOne;
            int cell = EstateCell(px, py);
            reached.Add(cell);
            if (targetCells != null && targetCells.Contains(cell)) foundTargets++;
            queue.Enqueue(cell);
        };

        if (body.Count > 0) {
            var entries = new HashSet<int>();
            if (world != null) {
                for (int i = 0; i < world.Count; i++) {
                    var b = world[i];
                    if (b.Owner == keep.Owner && IsKeepDoor(b.Type) &&
                        SupportDistance(b.X, b.Y, keep.X + 3, keep.Y + 3) <= 10)
                        entries.Add(b.Id);
                }
            }
            var attachedEntries = new HashSet<int>();
            foreach (int cell in body) {
                int cx = cell / GameWorld.NativeWidth, cy = cell % GameWorld.NativeWidth;
                foreach (var step in OrchardSteps) {
                    int nx = cx + step[0], ny = cy + step[1];
                    if (GameWorld.ContainsCoordinate(nx, ny) && entries.Contains(read(nx, ny).structure_layer))
                        attachedEntries.Add(read(nx, ny).structure_layer);
                }
            }
            for (int px = Math.Max(0, keep.X - 3); px <= Math.Min(GameWorld.NativeWidth - 1, keep.X + 13); px++) {
                for (int py = Math.Max(0, keep.Y - 3); py <= Math.Min(GameWorld.NativeWidth - 1, keep.Y + 13); py++) {
                    var via = read(px, py);
                    bool floor = body.Contains(EstateCell(px, py)) && via.height_layer == via.default_height_layer;
                    bool door = attachedEntries.Contains(via.structure_layer);
                    if ((!floor && !door) || via.path_connection_layer <= 0 ||
                        (via.logic_layer & (PlannedMoatFlag | MoatFlag)) != 0) continue;
                    foreach (var step in OrchardSteps) {
                        int nx = px + step[0], ny = py + step[1];
                        if (nx < minX || nx > maxX || ny < minY || ny > maxY) continue;
                        E.LogicDebugInfo ground;
                        if (!ReciprocalStep(via, nx, ny, step, read, out ground)) continue;
                        if (!walkable(ground) || openGates.Contains(ground.structure_layer)) continue;
                        enqueue(nx, ny, 1);
                    }
                }
            }
        } else {
            for (int px = Math.Max(minX, keep.X - 2); px <= Math.Min(maxX, keep.X + 9); px++) {
                for (int py = Math.Max(minY, keep.Y - 2); py <= Math.Min(maxY, keep.Y + 9); py++) {
                    if (walkable(read(px, py))) enqueue(px, py, 1);
                }
            }
        }

        while (queue.Count > 0 && (targetGoal < 0 || foundTargets < targetGoal)) {
            int current = queue.Dequeue();
            int px = current / GameWorld.NativeWidth, py = current % GameWorld.NativeWidth;
            int stepPlusOne = distPlusOne[(px - minX) * boxH + (py - minY)];
            if (stepPlusOne - 1 >= maxWalkSteps) continue;
            var tile = read(px, py);
            foreach (var step in OrchardSteps) {
                int nx = px + step[0], ny = py + step[1];
                if (nx < minX || nx > maxX || ny < minY || ny > maxY) continue;
                int nIdx = (nx - minX) * boxH + (ny - minY);
                if (distPlusOne[nIdx] != 0) continue;
                E.LogicDebugInfo neighbor;
                if (!ReciprocalStep(tile, nx, ny, step, read, out neighbor)) continue;
                if (!walkable(neighbor)) continue;
                if (Math.Abs(tile.default_height_layer - neighbor.default_height_layer) > 16) continue;
                enqueue(nx, ny, stepPlusOne + 1);
            }
        }
        return reached;
    }

    private static HashSet<int> CollectGranaryApproaches(Building keep,int radius,List<Building> granaries,
        HashSet<int> workerGround,Func<int,int,E.LogicDebugInfo> read)
    {
        var approaches=new HashSet<int>();
        foreach(var granary in granaries) {
            for(int px=Math.Max(0,granary.X-1);px<=Math.Min(GameWorld.NativeWidth-1,granary.X+8);px++) {
                for(int py=Math.Max(0,granary.Y-1);py<=Math.Min(GameWorld.NativeWidth-1,granary.Y+8);py++) {
                    var granaryTile=read(px,py);
                    if(granaryTile.structure_layer!=granary.Id)continue;
                    foreach(var step in OrchardSteps) {
                        int nx=px+step[0], ny=py+step[1];
                        if(!GameWorld.ContainsCoordinate(nx,ny) || SupportDistance(keep.X,keep.Y,nx,ny)>radius)continue;
                        E.LogicDebugInfo approach;
                        if(granaryTile.path_linkage_layer!=0 && !ReciprocalStep(granaryTile,nx,ny,step,read,out approach))
                            continue;
                        int cell=EstateCell(nx,ny);
                        if(workerGround.Contains(cell))approaches.Add(cell);
                    }
                }
            }
        }
        return approaches;
    }

    private static Dictionary<int,int> GranaryDistances(HashSet<int> granarySeeds,HashSet<int> workerGround,
        Func<int,int,E.LogicDebugInfo> read)
    {
        var reached=new Dictionary<int,int>();
        var queue=new Queue<int>();
        foreach(int seed in granarySeeds) {
            if(workerGround.Contains(seed) && !reached.ContainsKey(seed)) {
                reached.Add(seed,0);
                queue.Enqueue(seed);
            }
        }
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int steps=reached[current];
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!workerGround.Contains(next) || reached.ContainsKey(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                reached.Add(next,steps+1);
                queue.Enqueue(next);
            }
        }
        return reached;
    }

    private static int MinPreGranaryExitDistance(int siteX,int siteY,Dictionary<int,int> preGranaryDist)
    {
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset, best=int.MaxValue;
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outX=px<ox || px>=ox+OrchardWidth, outY=py<oy || py>=oy+OrchardWidth;
            int d;
            if(outX!=outY && GameWorld.ContainsCoordinate(px,py) &&
                preGranaryDist.TryGetValue(EstateCell(px,py),out d) && d<best)best=d;
        }
        return best;
    }

    private static bool BoxRingLocallyConnected(int minX,int maxX,int minY,int maxY,HashSet<int> workerGround,
        Func<int,int,E.LogicDebugInfo> read)
    {
        var ring=new HashSet<int>();
        var perimeter=new List<int>(12);
        for(int px=minX-1;px<=maxX+1;px++)for(int py=minY-1;py<=maxY+1;py++) {
            bool outX=px<minX || px>maxX, outY=py<minY || py>maxY;
            if(!outX && !outY || !GameWorld.ContainsCoordinate(px,py))continue;
            int cell=EstateCell(px,py);
            if(!workerGround.Contains(cell))continue;
            ring.Add(cell);
            if(outX!=outY)perimeter.Add(cell);
        }
        if(perimeter.Count==0)return false;
        var seen=new HashSet<int>();
        var queue=new Queue<int>();
        seen.Add(perimeter[0]);
        queue.Enqueue(perimeter[0]);
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!ring.Contains(next) || seen.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                seen.Add(next);
                queue.Enqueue(next);
            }
        }
        for(int i=0;i<perimeter.Count;i++)if(!seen.Contains(perimeter[i]))return false;
        return true;
    }

    private static bool OrchardBlockedRingsConnected(int ox,int oy,HashSet<int> workerGround,
        Func<int,int,E.LogicDebugInfo> read)
    {
        // The 3x3 shed [0..2, 0..2] and the 8 planted apple trees at {1,5,9}x{1,5,9}\{(1,1)} have
        // pairwise disjoint 1-rings, so verifying each intersecting box's 1-ring guarantees that
        // workerGround \ B remains connected without a full keep-ingress re-flood.
        if(OrchardShedIntersects(ox+OrchardOriginOffset,oy+OrchardOriginOffset,workerGround) &&
            !BoxRingLocallyConnected(ox,ox+OrchardWidth-1,oy,oy+OrchardWidth-1,workerGround,read))
            return false;
        foreach(var offset in OrchardAppleTreeOffsets) {
            int tx=ox+offset[0], ty=oy+offset[1];
            if(GameWorld.ContainsCoordinate(tx,ty) && workerGround.Contains(EstateCell(tx,ty)) &&
                !BoxRingLocallyConnected(tx,tx,ty,ty,workerGround,read))
                return false;
        }
        return true;
    }

    private static bool GranaryToOrchardDistance(HashSet<int> granarySeeds,HashSet<int> allowedGround,
        int siteX,int siteY,bool excludeBlocked,Func<int,int,E.LogicDebugInfo> read,out int distance)
    {
        distance=0;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        var postExits=new HashSet<int>();
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outX=px<ox || px>=ox+OrchardWidth, outY=py<oy || py>=oy+OrchardWidth;
            if(outX!=outY && GameWorld.ContainsCoordinate(px,py)) {
                int cell=EstateCell(px,py);
                if(allowedGround.Contains(cell) && (!excludeBlocked || !OrchardPlacementBlocks(siteX,siteY,px,py)))
                    postExits.Add(cell);
            }
        }
        if(postExits.Count==0)return false;
        var dist=new Dictionary<int,int>();
        var queue=new Queue<int>();
        foreach(int seed in granarySeeds) {
            int sx=seed/GameWorld.NativeWidth, sy=seed%GameWorld.NativeWidth;
            if(allowedGround.Contains(seed) && (!excludeBlocked || !OrchardPlacementBlocks(siteX,siteY,sx,sy)) &&
                !dist.ContainsKey(seed)) {
                dist.Add(seed,0);
                queue.Enqueue(seed);
            }
        }
        if(queue.Count==0)return false;
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int steps=dist[current];
            if(postExits.Contains(current)) { distance=steps; return true; }
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                if(excludeBlocked && OrchardPlacementBlocks(siteX,siteY,nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!allowedGround.Contains(next) || dist.ContainsKey(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                dist.Add(next,steps+1);
                queue.Enqueue(next);
            }
        }
        return false;
    }

    private static bool TryPostPlacementOrchardDistance(HashSet<int> keepSeeds,HashSet<int> granarySeeds,
        HashSet<int> workerGround,Dictionary<int,int> preGranaryDist,Func<int,int,E.LogicDebugInfo> read,
        int siteX,int siteY,out int distance)
    {
        distance=0;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        if(!OrchardPlacementIntersects(siteX,siteY,workerGround)) {
            int preBest=MinPreGranaryExitDistance(siteX,siteY,preGranaryDist);
            if(preBest==int.MaxValue)return false;
            distance=preBest;
            return true;
        }
        bool touchesSeeds=OrchardPlacementIntersects(siteX,siteY,keepSeeds) ||
            OrchardPlacementIntersects(siteX,siteY,granarySeeds);
        if(!touchesSeeds && OrchardBlockedRingsConnected(ox,oy,workerGround,read)) {
            int preBest=MinPreGranaryExitDistance(siteX,siteY,preGranaryDist);
            if(preBest==int.MaxValue)return false;
            bool appleCloser=false;
            foreach(var offset in OrchardAppleTreeOffsets) {
                int tx=ox+offset[0], ty=oy+offset[1], td;
                if(GameWorld.ContainsCoordinate(tx,ty) &&
                    preGranaryDist.TryGetValue(EstateCell(tx,ty),out td) && td<preBest) {
                    appleCloser=true;
                    break;
                }
            }
            if(!appleCloser) { distance=preBest; return true; }
            return GranaryToOrchardDistance(granarySeeds,workerGround,siteX,siteY,true,read,out distance);
        }
        // Exact post-placement reachability with the 3x3 shed and 8 planted apple trees blocked:
        // keep ingress must still reach a valid granary approach and an orchard exit in G \ B.
        var postGround=new HashSet<int>();
        var queue=new Queue<int>();
        foreach(int seed in keepSeeds) {
            int sx=seed/GameWorld.NativeWidth, sy=seed%GameWorld.NativeWidth;
            if(!OrchardPlacementBlocks(siteX,siteY,sx,sy) && postGround.Add(seed))queue.Enqueue(seed);
        }
        if(queue.Count==0)return false;
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny) || OrchardPlacementBlocks(siteX,siteY,nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!workerGround.Contains(next) || postGround.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                postGround.Add(next);
                queue.Enqueue(next);
            }
        }
        return GranaryToOrchardDistance(granarySeeds,postGround,siteX,siteY,false,read,out distance);
    }

    private static int SelectPostPlacementOrchard(List<OrchardCandidate> candidates,HashSet<int> keepSeeds,
        HashSet<int> granarySeeds,HashSet<int> workerGround,Dictionary<int,int> preGranaryDist,
        Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> eligible,out int distance)
    {
        distance=0;
        if(candidates.Count==0)return -1;
        // Keep untried cursors strictly ahead of timed-out cursors, and among timed-out cursors
        // rotate by oldest timeout first. Within each tier, pre-placement distance lower-bounds
        // post-placement distance so search can stop once preDist exceeds the best verified route.
        candidates.Sort((a,b)=>{
            int aTried=a.Timeout<0 ? 0 : 1, bTried=b.Timeout<0 ? 0 : 1;
            if(aTried!=bTried)return aTried.CompareTo(bTried);
            if(a.Timeout!=b.Timeout)return a.Timeout.CompareTo(b.Timeout);
            if(a.PreDistance!=b.PreDistance)return a.PreDistance.CompareTo(b.PreDistance);
            if(a.Oasis!=b.Oasis)return b.Oasis.CompareTo(a.Oasis);
            return a.Cell.CompareTo(b.Cell);
        });
        int bestSite=-1, bestTimeout=int.MaxValue, bestDistance=int.MaxValue, bestOasis=-1;
        for(int i=0;i<candidates.Count;i++) {
            var c=candidates[i];
            if(bestSite>=0) {
                if(bestTimeout<0 && c.Timeout>=0)break;
                if(c.Timeout>bestTimeout)break;
                if(c.Timeout==bestTimeout && c.PreDistance>bestDistance)break;
            }
            int cx=c.Cell/GameWorld.NativeWidth, cy=c.Cell%GameWorld.NativeWidth, postDist;
            if(eligible!=null && !eligible(cx,cy))continue;
            if(!TryPostPlacementOrchardDistance(keepSeeds,granarySeeds,workerGround,preGranaryDist,read,cx,cy,out postDist))
                continue;
            if(bestSite<0 || postDist<bestDistance ||
                postDist==bestDistance && (c.Oasis>bestOasis || c.Oasis==bestOasis && c.Cell<bestSite)) {
                bestSite=c.Cell;
                bestTimeout=c.Timeout;
                bestDistance=postDist;
                bestOasis=c.Oasis;
            }
        }
        if(bestSite<0)return -1;
        distance=bestDistance;
        return bestSite;
    }

    private bool TryTimberImport(int tick, E.PlayStateReturnData* hud)
    {
        if (frontierName==null || hud->game_time<2400 || Count(counts,Woodcutter)>0 || estateTimberTrees==null ||
            estateTimberTrees.Count>0 || Count(counts,Market)==0 || Count(counts,Granary)==0 ||
            hud->total_food<Math.Max(25,hud->population) || FrontierTimberServed(hud)) return false;

        var good=Enums.Goods.STORED_WOOD_PLANKS;
        int stock=hud->resources[(int)good], pads=Count(counts,Stockpile);
        int price=hud->trade_buy_costs[(int)good], amount=hud->trade_buy_amounts[(int)good];
        int availableGold = frontierName == "The Copper Rider" ? hud->gold - PendingGoldDebits(hud->game_time) : hud->gold;
        if (!timberImport.MayRequest(hud->game_time,lastWoodBuy,stock,pads,availableGold,
            price,amount,FrontierWoodReserve)) return false;
        if (!CopperCanSpend(hud, price, WorkforceBudget.OperatingCashReserve)) return false;

        timberImport.Requested(hud->game_time,stock,pads);
        playerOrders.Buy(good);
        Log(tick,"Estate seat "+seat+" requested paid timber at native "+hud->game_time+
            ", quoted "+amount+" for "+price+" gold, stock "+stock+", stockpile pads "+pads+".");
        return true;
    }

    private void ObserveProvisionPurchase(int good, int clock)
    {
        if (good == GoodWood) {
            previousWoodBuy = lastWoodBuy;
            lastWoodBuy = clock;
        } else if (Food(good)) {
            previousFoodBuy = lastFoodBuy;
            lastFoodBuy = clock;
        }
    }

    private static bool LocalTimberServed(bool timberStaffed,bool delivered,bool stalled,int wood)
    {
        return timberStaffed && delivered && (!stalled || wood >= CopperTimberFloor);
    }

    private static bool LocalFoodServed(bool foodStaffed,bool delivered,bool stalled,int totalFood,int population)
    {
        return foodStaffed && delivered && (!stalled || totalFood >= Math.Max(25,population));
    }

    private static bool CopperReliesOnPaidSupply(string lord,bool timberStaffed,bool timberDelivered,bool timberStalled,
        bool foodStaffed,bool foodDelivered,bool foodStalled)
    {
        if (lord != "The Copper Rider") return false;
        // Keep the paid-supply operating cash reserve active whenever local food or timber
        // is not actively flowing (unstaffed, zero deliveries, or stalled in a haul gap),
        // even if temporary stock replenishment lifts stock to or above population.
        bool freshLocalFood = foodStaffed && foodDelivered && !foodStalled;
        bool freshLocalTimber = timberStaffed && timberDelivered && !timberStalled;
        return !freshLocalFood || !freshLocalTimber;
    }

    private bool CopperPaidSupplyActive(E.PlayStateReturnData* hud)
    {
        if (frontierName != "The Copper Rider") return false;
        return CopperReliesOnPaidSupply(frontierName,
            workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            workforce.FoodStaffed,foodOutput.Delivered,foodOutput.Stalled(hud->game_time));
    }

    private bool FrontierTimberServed(E.PlayStateReturnData* hud)
    {
        return TimberSupplyServed(workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            Count(counts,Market)>0,hud->game_time,previousWoodBuy,lastWoodBuy,hud->gold,hud->resources[GoodWood]);
    }

    private static bool TimberSupplyServed(bool timberStaffed,bool delivered,bool stalled,bool hasMarket,
        int clock,int previousBuy,int lastBuy,int gold,int wood)
    {
        if (timberStaffed && LocalTimberServed(true,delivered,stalled,wood))
            return true;
        if (hasMarket && WorkforceBudget.PaidSupply(clock,previousBuy,lastBuy,gold,wood,16))
            return true;
        return timberStaffed && stalled && hasMarket &&
            gold >= WorkforceBudget.OperatingCashReserve && wood >= 20;
    }

    private bool FrontierFoodServed(E.PlayStateReturnData* hud)
    {
        return FoodSupplyServed(frontierName,workforce.FoodStaffed,foodOutput.Delivered,foodOutput.Stalled(hud->game_time),
            Count(counts,Market)>0 && Count(counts,Granary)>0,hud->game_time,previousFoodBuy,lastFoodBuy,
            hud->gold,hud->total_food,hud->population);
    }

    private static bool FoodSupplyServed(string lord,bool foodStaffed,bool delivered,bool stalled,
        bool hasMarketAndGranary,int clock,int previousBuy,int lastBuy,int gold,int totalFood,int population)
    {
        int desired=Math.Max(25,population);
        if(foodStaffed) {
            if(LocalFoodServed(true,delivered,stalled,totalFood,population))return true;
            if(lord!="The Copper Rider")return false;
        }
        return hasMarketAndGranary &&
            WorkforceBudget.PaidSupply(clock,previousBuy,lastBuy,gold,totalFood,desired);
    }

    private bool FrontierCoreReady(E.PlayStateReturnData* hud)
    {
        return workforce.CoreReady(FrontierTimberServed(hud),FrontierFoodServed(hud));
    }

    private static bool IsOpeningInfrastructureDuringTimberStartup(int type, int existingCount, int quarries)
    {
        switch (type) {
            case Stockpile: return existingCount < 8;
            case Quarry: return existingCount < 2;
            case OxTether: return existingCount < Math.Max(3, quarries * 2);
            case EngineersGuild: return existingCount == 0;
            case WheatFarm: return existingCount < 3;
            case Mill: return existingCount == 0;
            case Bakery: return existingCount < 4;
            case Hunter: return existingCount < 2;
            case Orchard: return existingCount < 4;
            case StoneBarracks:
            case MercenaryPost:
            case Armoury:
            case Fletcher:
            case IronMine:
                return existingCount == 0;
            default:
                return false;
        }
    }

    private static bool BuildLoopWoodAffordable(bool isFrontier, int type, int woodCost, int wood)
    {
        if (type == Granary || isFrontier && type == Stockpile) return true;
        int floor = isFrontier && type == Woodcutter ? Math.Max(3, woodCost) : 5;
        return wood >= floor;
    }

    private static bool OpeningTimberStartupBuildAllowed(int type, int existingCount, int stockpiles, int quarries,
        int woodCost, int workplaceSlots, bool localTimberFlowing, bool foodServed,
        int wood, int totalFood, int idlePeasants, bool zeroWoodStalled = false)
    {
        if (localTimberFlowing || stockpiles <= 0) return false;
        if (type == Woodcutter) {
            // Never let an undelivered, asleep, or grove-stalled Woodcutter block fresh hut recovery
            // while on-hand wood can pay for another hut and an idle peasant is available,
            // but stop spamming past <= 4 huts when local wood produced == 0 and existing huts are stalled.
            int startupCap = zeroWoodStalled ? WoodcutterZeroWoodStalledCap : 6;
            return existingCount < startupCap && wood >= Math.Max(3, woodCost) && idlePeasants >= 1;
        }
        if (!IsOpeningInfrastructureDuringTimberStartup(type, existingCount, quarries)) return false;
        // Align Quarry #1, IronMine #1, and Fletcher #1 with the 20-wood opening threshold; retain the +5 margin for other builds.
        int minWood = (type == Quarry || type == IronMine || type == Fletcher) && existingCount == 0
            ? Math.Max(20, woodCost)
            : Math.Max(20, woodCost + 5);
        if (wood < minWood) return false;
        bool foodSafe = foodServed || totalFood >= 20 || type == Orchard;
        if (!foodSafe) return false;
        int minPeasants = Math.Max(type == Stockpile ? 0 : WorkforceBudget.BaseReserve, workplaceSlots);
        return idlePeasants >= minPeasants;
    }

    private bool EstateBuildReady(Plan plan, E.PlayStateReturnData* hud)
    {
        if (frontierName == null) return true;
        EstateRetry retry;
        if (settlementRequests.ContainsKey(plan.Type) ||
            estateRetries.TryGetValue(plan.Type,out retry) && !retry.Ready(hud->game_time)) return false;
        if (plan.Type == Hovel || plan.Type == Granary || plan.Type == Market) return true;
        if (plan.Type == Woodcutter && Count(counts,Stockpile)==0) return false;
        if (plan.Type == Woodcutter && Count(counts,Woodcutter) >= WoodcutterZeroWoodStalledCap &&
            ShouldCapStalledZeroWoodWoodcutters(hud->game_time)) return false;
        if (workforce.FirstFoodOrTimber(plan.Type) && Count(counts,plan.Type)==0)
            return plan.Type == Woodcutter ? Count(counts,Stockpile)>0 : Count(counts,Granary)>0;
        if (closeWorkforceThreat >= 7 && (plan.Type == MercenaryPost || plan.Type == StoneBarracks || plan.Type == BedouinStockade) &&
            Count(counts,plan.Type) == 0) return true;
        if (plan.Type == Stockpile && Count(counts,Stockpile)==0) return true;
        if (FrontierCoreReady(hud)) return true;
        bool localTimberFlowing = workforce.TimberStaffed && timberOutput.Delivered && !timberOutput.Stalled(hud->game_time);
        return OpeningTimberStartupBuildAllowed(plan.Type, Count(counts,plan.Type), Count(counts,Stockpile),
            Count(counts,Quarry), MapperWoodCost(plan.Building.Mapper), WorkplaceSlots(plan.Type),
            localTimberFlowing, FrontierFoodServed(hud), hud->resources[GoodWood],
            hud->total_food, hud->peasants_available_for_troops, ShouldCapStalledZeroWoodWoodcutters(hud->game_time));
    }

    private void EstateBuildMiss(Plan plan, int tick, E.PlayStateReturnData* hud, string why)
    {
        EstateBuildMiss(plan.Type,plan.Name,tick,hud,why);
    }

    private void EstateBuildMiss(int type, string name, int tick, E.PlayStateReturnData* hud, string why)
    {
        EstateRetry retry;
        if (!estateRetries.TryGetValue(type,out retry)) {
            retry = new EstateRetry();
            estateRetries[type] = retry;
        }
        retry.Fail(hud->game_time);
        Log(tick,"Estate seat "+seat+" deferred "+name+" at native "+hud->game_time+
            ", "+why+", next native review "+retry.Next+".");
    }

    private const int AlliedKeepCoreHalo=12;

    private HashSet<int> EffectiveAlliedEstateSeats()
    {
        HashSet<int> allies=null;
        if(alliedLords!=null && alliedLords.Count>0) {
            foreach(int s in alliedLords) {
                if(s!=seat && !Opposes(s)) {
                    if(allies==null)allies=new HashSet<int>();
                    allies.Add(s);
                }
            }
        }
        if(frontierBuilders!=null && frontierBuilders.Length>1) {
            for(int i=0;i<frontierBuilders.Length;i++) {
                int s=frontierBuilders[i];
                if(s!=seat && !Opposes(s)) {
                    if(allies==null)allies=new HashSet<int>();
                    allies.Add(s);
                }
            }
        }
        return allies;
    }

    private bool WithinKeepEstate(Building keep,IList<Building> buildings,int x,int y)
    {
        return WithinKeepEstate(keep,buildings,x,y,EffectiveAlliedEstateSeats());
    }

    private static bool WithinKeepEstate(Building keep,IList<Building> buildings,int x,int y,HashSet<int> alliedSeats)
    {
        if(keep==null || buildings==null)return true;
        int distance=SupportDistance(keep.X,keep.Y,x,y);
        for(int i=0;i<buildings.Count;i++) {
            var b=buildings[i];
            if(b==null || b.Owner==keep.Owner || !IsKeep(b.Type))continue;
            int otherDist=SupportDistance(b.X,b.Y,x,y);
            if(alliedSeats!=null && alliedSeats.Contains(b.Owner)) {
                // Close allied teammate keeps share surrounding estate outside the ally's immediate keep core
                // so 2v2 maps like MP-Two Falls never lock S1 out of hovels, farms, or quarries.
                if(otherDist<AlliedKeepCoreHalo)return false;
                continue;
            }
            if(otherDist<distance)return false;
        }
        return true;
    }

    private bool EstatePlacement(Plan plan, List<Building> own, List<Building> buildings,
        int x, int y, E.LogicDebugInfo ground, out string why, bool fourQuadFootprintChecked = false)
    {
        why = "outside the keep's estate";
        int distance = SupportDistance(home.X,home.Y,x,y);
        if (!WithinKeepEstate(home,buildings,x,y)) return false;
        if (FootprintOverlapsInFlightSettlement(plan.Type, x, y)) {
            why = "overlaps in-flight settlement build";
            return false;
        }
        if (IsFourQuadBarracks(plan.Type)) {
            int bMin, bMax;
            FourQuadBarracksBounds(plan.Type, out bMin, out bMax);
            if (!WithinKeepEstate(home, buildings, x + bMin, y + bMin) ||
                !WithinKeepEstate(home, buildings, x + bMax, y + bMin) ||
                !WithinKeepEstate(home, buildings, x + bMin, y + bMax) ||
                !WithinKeepEstate(home, buildings, x + bMax, y + bMax))
                return false;
            if (!fourQuadFootprintChecked && !FourQuadBarracksFootprintValid(plan.Type, x, y, layerTerrain ?? Terrain, bMin, bMax)) {
                why = "10x10 recruiting footprint obstructed or sloped";
                return false;
            }
        }

        why = "no matching local resource";
        if (IsFertileFarm(plan.Type) && ground.town_oasis<=0) return false;
        if (plan.Type==IronMine && ground.town_iron<=0 || plan.Type==Quarry && ground.town_stone_value<=0) return false;
        if (plan.Type==Woodcutter && !EstateTimberNearby(x,y,buildings)) return false;

        if (plan.Type == Stockpile && own.Any(b => b.Type == Stockpile)) {
            why = "no walkable perimeter access beside stockpile expansion";
            if (TeamEnclosure.Wall(ground) || (ground.logic_layer & MoatFlag) != 0 ||
                !CastleServicePolicy.HasStockpilePerimeterAccess(x, y, layerTerrain)) return false;
            why = "keep distance " + distance + ", adjacent stockpile expansion with walkable perimeter";
            return true;
        }
        int serviceType = plan.Type == WheatFarm || plan.Type == HopsFarm ||
            plan.Type == Woodcutter || plan.Type == OxTether || plan.Type == IronMine || plan.Type == Quarry
            ? Stockpile : WorkforceBudget.Food(plan.Type) ? Granary : 0;
        var store = own.Where(b=>b.Type==serviceType).OrderBy(b=>SupportDistance(x,y,b.X,b.Y)).FirstOrDefault();
        if (store == null && (plan.Type == WheatFarm || plan.Type == HopsFarm)) {
            store = own.Where(b=>b.Type==Granary).OrderBy(b=>SupportDistance(x,y,b.X,b.Y)).FirstOrDefault();
            if (store != null) serviceType = Granary;
        }
        Building destination = store ?? home;
        why = "no dry approach toward the "+(store==null ? "keep" : serviceType==Granary ? "granary" : "stockpile");
        if (TeamEnclosure.Wall(ground) || (ground.logic_layer&MoatFlag)!=0 ||
            !EstateApproach(x,y,destination.X,destination.Y)) return false;

        why = "keep distance "+distance+", "+(store==null ? "keep approach" :
            (serviceType==Granary ? "granary" : "stockpile")+" "+store.Id+" at distance "+
            SupportDistance(x,y,store.X,store.Y))+
            (plan.Type==Woodcutter ? ", standing timber nearby" : plan.Type==Hunter ? ", local deer "+localDeer :
             plan.Type==IronMine || plan.Type==Quarry ? ", mineral deposit" :
             IsFertileFarm(plan.Type) ? ", fertile ground" : "");
        return true;
    }

    private static bool WoodcutterFootprintClear(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        int baseHeight=-1;
        for(int dx=-WoodcutterFootprintRadius;dx<=WoodcutterFootprintRadius;dx++)
        for(int dy=-WoodcutterFootprintRadius;dy<=WoodcutterFootprintRadius;dy++) {
            int px=x+dx, py=y+dy;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved!=null && reserved(px,py))return false;
            var tile=read(px,py);
            if(tile.structure_layer!=0 || tile.path_connection_layer<=0 || tile.path_linkage_layer<=0 ||
                TeamEnclosure.Wall(tile) || tile.occupancy_layer!=0 || EstateTree(tile) ||
                tile.height_layer!=tile.default_height_layer ||
                tile.town_iron>0 || tile.town_stone_value>0 ||
                (tile.logic_layer & WoodcutterBlockedLogic)!=0)return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
        }
        return true;
    }

    private static bool WoodcutterTouchesGround(int x,int y,HashSet<int> workerGround)
    {
        int edge=WoodcutterFootprintRadius+1;
        for(int off=-WoodcutterFootprintRadius;off<=WoodcutterFootprintRadius;off++) {
            if(GameWorld.ContainsCoordinate(x+off,y-edge) && workerGround.Contains(EstateCell(x+off,y-edge)) ||
                GameWorld.ContainsCoordinate(x+off,y+edge) && workerGround.Contains(EstateCell(x+off,y+edge)) ||
                GameWorld.ContainsCoordinate(x-edge,y+off) && workerGround.Contains(EstateCell(x-edge,y+off)) ||
                GameWorld.ContainsCoordinate(x+edge,y+off) && workerGround.Contains(EstateCell(x+edge,y+off)))
                return true;
        }
        return false;
    }

    private static bool WoodcutterTileCrossesWater(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer & WoodcutterWaterCrossingMask) != 0;
    }

    private static Dictionary<int, int> WoodcutterStockpileDistances(Building keep, Building anchor, int routeRadius,
        HashSet<int> workerGround, HashSet<int> keepSeeds, HashSet<int> openGates, HashSet<int> camps,
        Func<int, int, E.LogicDebugInfo> read, bool drySameBankOnly)
    {
        var dist = new Dictionary<int, int>();
        if (keep == null || anchor == null || read == null) return dist;
        var queue = new Queue<int>();
        bool useWorkerGround = workerGround != null && workerGround.Count > 0;

        Func<E.LogicDebugInfo, bool> canStep = tile => {
            if ((tile.logic_layer & WoodcutterImpassableWaterMask) != 0) return false;
            if (drySameBankOnly && WoodcutterTileCrossesWater(tile)) return false;
            return OrchardWalkable(tile, openGates, camps);
        };

        Action<int, int> trySeed = (sx, sy) => {
            if (!GameWorld.ContainsCoordinate(sx, sy) || SupportDistance(keep.X, keep.Y, sx, sy) > routeRadius) return;
            int cell = EstateCell(sx, sy);
            if (dist.ContainsKey(cell)) return;
            if (useWorkerGround && !workerGround.Contains(cell)) return;
            var t = read(sx, sy);
            if (!canStep(t)) return;
            dist[cell] = 0;
            queue.Enqueue(cell);
        };

        if (anchor.Type == Stockpile) {
            bool sawAnchorBody = false;
            for (int px = Math.Max(0, anchor.X - 2); px <= Math.Min(GameWorld.NativeWidth - 1, anchor.X + 6); px++) {
                for (int py = Math.Max(0, anchor.Y - 2); py <= Math.Min(GameWorld.NativeWidth - 1, anchor.Y + 6); py++) {
                    var t = read(px, py);
                    if (t.structure_layer != anchor.Id) continue;
                    sawAnchorBody = true;
                    foreach (var step in OrchardSteps) {
                        int nx = px + step[0], ny = py + step[1];
                        if (!GameWorld.ContainsCoordinate(nx, ny)) continue;
                        E.LogicDebugInfo ground;
                        if (ReciprocalStep(t, nx, ny, step, read, out ground))
                            trySeed(nx, ny);
                    }
                }
            }
            if (!sawAnchorBody) {
                for (int px = Math.Max(0, anchor.X - 2); px <= Math.Min(GameWorld.NativeWidth - 1, anchor.X + 6); px++)
                    for (int py = Math.Max(0, anchor.Y - 2); py <= Math.Min(GameWorld.NativeWidth - 1, anchor.Y + 6); py++)
                        trySeed(px, py);
            }
        }
        if (queue.Count == 0 && keepSeeds != null && keepSeeds.Count > 0) {
            foreach (int seed in keepSeeds)
                trySeed(seed / GameWorld.NativeWidth, seed % GameWorld.NativeWidth);
        }
        if (queue.Count == 0) {
            for (int px = Math.Max(0, anchor.X - 2); px <= Math.Min(GameWorld.NativeWidth - 1, anchor.X + 9); px++)
                for (int py = Math.Max(0, anchor.Y - 2); py <= Math.Min(GameWorld.NativeWidth - 1, anchor.Y + 9); py++)
                    trySeed(px, py);
        }

        while (queue.Count > 0) {
            int current = queue.Dequeue();
            int steps = dist[current];
            int px = current / GameWorld.NativeWidth, py = current % GameWorld.NativeWidth;
            var tile = read(px, py);
            foreach (var step in OrchardSteps) {
                int nx = px + step[0], ny = py + step[1];
                if (!GameWorld.ContainsCoordinate(nx, ny) || SupportDistance(keep.X, keep.Y, nx, ny) > routeRadius) continue;
                int next = EstateCell(nx, ny);
                if (dist.ContainsKey(next)) continue;
                if (useWorkerGround && !workerGround.Contains(next)) continue;
                E.LogicDebugInfo neighbor;
                if (!ReciprocalStep(tile, nx, ny, step, read, out neighbor) || !canStep(neighbor)) continue;
                dist[next] = steps + 1;
                queue.Enqueue(next);
            }
        }
        return dist;
    }

    private static int MinTreeRouteDistance(int tx, int ty, Func<int, int, E.LogicDebugInfo> read, Dictionary<int, int> distMap)
    {
        if (distMap == null || distMap.Count == 0) return int.MaxValue;
        int best = int.MaxValue;
        int d;
        if (distMap.TryGetValue(EstateCell(tx, ty), out d) && d < best) best = d;
        int th = read(tx, ty).default_height_layer;
        foreach (var step in OrchardSteps) {
            int nx = tx + step[0], ny = ty + step[1];
            if (!GameWorld.ContainsCoordinate(nx, ny)) continue;
            if (!distMap.TryGetValue(EstateCell(nx, ny), out d) || d >= best) continue;
            if (Math.Abs(read(nx, ny).default_height_layer - th) <= 16) best = d;
        }
        return best;
    }

    private static int MinWoodcutterRouteDistance(int x, int y, Dictionary<int, int> distMap)
    {
        if (distMap == null || distMap.Count == 0) return int.MaxValue;
        int best = int.MaxValue;
        int edge = WoodcutterFootprintRadius + 1;
        for (int off = -WoodcutterFootprintRadius; off <= WoodcutterFootprintRadius; off++) {
            int[] xs = { x + off, x + off, x - edge, x + edge };
            int[] ys = { y - edge, y + edge, y + off, y + off };
            for (int i = 0; i < 4; i++) {
                int d;
                if (GameWorld.ContainsCoordinate(xs[i], ys[i]) &&
                    distMap.TryGetValue(EstateCell(xs[i], ys[i]), out d) && d < best)
                    best = d;
            }
        }
        return best;
    }

    private static bool SelectFrontierWoodcutterSite(Building keep,int baseRadius,int clock,
        List<Building> own,List<Building> world,IEnumerable<int> closedGates,
        Dictionary<int,int> retryAfter,HashSet<int> blacklisted,
        Func<int,int,E.LogicDebugInfo> terrain,Func<int,int,bool> reserved,Func<int,int,bool> allowed,
        out int x,out int y,out List<int> surveyedTrees,out int usedRadius,
        Func<int,int,bool> treeHazardous = null,HashSet<int> alliedSeats = null)
    {
        x=y=usedRadius=0;
        var foundTrees=new List<int>();
        surveyedTrees=foundTrees;
        if(keep==null || terrain==null)return false;
        int foundX=0, foundY=0, foundRadius=0;
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            if(!GameWorld.ContainsCoordinate(px,py))return new E.LogicDebugInfo();
            int cell=EstateCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=terrain(px,py);
            return tile;
        };
        var reservedCache=new Dictionary<int,bool>();
        Func<int,int,bool> isReserved=(px,py)=>{
            if(reserved==null)return false;
            int cell=EstateCell(px,py);
            bool hit;
            if(!reservedCache.TryGetValue(cell,out hit))reservedCache[cell]=hit=reserved(px,py);
            return hit;
        };
        var anchor=own.Where(b=>b.Type==Stockpile).OrderBy(b=>SupportDistance(keep.X,keep.Y,b.X,b.Y)).FirstOrDefault() ?? keep;
        HashSet<int> openGates, camps;
        WorkerRoutePassages(keep,world,closedGates,out openGates,out camps);
        int r0=Math.Max(baseRadius+10,75);
        int[] radii={ r0, Math.Max(r0+50,125), Math.Max(r0+110,185) };
        var seenTrees=new HashSet<int>();
        var unreachedTrees=new List<int>();
        var checkedGeometries=new HashSet<int>();
        int prevRadius=-1;
        bool hasShrubFallback=false;
        int shrubX=0, shrubY=0, shrubRadius=0;

        foreach(int r in radii) {
            var tierTrees=new List<int>(unreachedTrees);
            unreachedTrees.Clear();
            Action<int> scanRing=step=>{
                int minX=Math.Max(0,keep.X-r), maxX=Math.Min(GameWorld.NativeWidth-1,keep.X+r);
                int minY=Math.Max(0,keep.Y-r), maxY=Math.Min(GameWorld.NativeWidth-1,keep.Y+r);
                for(int tx=minX;tx<=maxX;tx+=step) {
                    for(int ty=minY;ty<=maxY;ty+=step) {
                        if(prevRadius>=0 && Math.Abs(tx-keep.X)<=prevRadius && Math.Abs(ty-keep.Y)<=prevRadius)continue;
                        if(!ChoppableWildTree(tx,ty,read(tx,ty),world))continue;
                        if(!WithinKeepEstate(keep,world,tx,ty,alliedSeats))continue;
                        if(treeHazardous!=null && treeHazardous(tx,ty))continue;
                        int cell=EstateCell(tx,ty);
                        if(seenTrees.Add(cell)) {
                            foundTrees.Add(cell);
                            tierTrees.Add(cell);
                        }
                    }
                }
            };
            bool scannedDense=false;
            int beforeNewScan=tierTrees.Count;
            scanRing(2);
            // Sparse open-desert palms can fall between stride-2 points; fall back to stride-1 when empty.
            if(tierTrees.Count==beforeNewScan) { scanRing(1); scannedDense=true; }
            if(tierTrees.Count==0) { prevRadius=r; continue; }

            int routeRadius=Math.Min(GameWorld.NativeWidth,r+60);
            HashSet<int> keepSeeds;
            var workerGround=WorkerGroundComponent(keep,routeRadius,world,openGates,camps,read,out keepSeeds);
            bool enforceRoute=workerGround.Count>0;
            // Compute actual ground BFS walking distances from the Stockpile (or Keep):
            // Tier 0 = same dry land bank (strictly avoiding river/ford/marsh crossings);
            // Tier 1 = across-ford fallback only when no same-bank tree & hut site is available.
            var sameBankDist=WoodcutterStockpileDistances(keep,anchor,routeRadius,workerGround,keepSeeds,openGates,camps,read,true);
            var allWalkDist=WoodcutterStockpileDistances(keep,anchor,routeRadius,workerGround,keepSeeds,openGates,camps,read,false);
            bool hasRouteMap=allWalkDist.Count>0;

            Func<List<int>,bool> tryTreeList=list=>{
                var reachable=new List<int>(list.Count);
                var treeBankTierMap=new Dictionary<int,int>(list.Count);
                var treeWalkDistMap=new Dictionary<int,int>(list.Count);
                for(int i=0;i<list.Count;i++) {
                    int tree=list[i];
                    int tx=tree/GameWorld.NativeWidth, ty=tree%GameWorld.NativeWidth;
                    if(enforceRoute && !TreeTouchesGround(tx,ty,read,workerGround)) {
                        unreachedTrees.Add(tree);
                        continue;
                    }
                    int sameD=MinTreeRouteDistance(tx,ty,read,sameBankDist);
                    int allD=sameD<int.MaxValue ? sameD : MinTreeRouteDistance(tx,ty,read,allWalkDist);
                    if(hasRouteMap && allD==int.MaxValue) {
                        unreachedTrees.Add(tree);
                        continue;
                    }
                    treeBankTierMap[tree]=sameD<int.MaxValue ? 0 : 1;
                    treeWalkDistMap[tree]=allD<int.MaxValue ? allD : SupportDistance(anchor.X,anchor.Y,tx,ty);
                    reachable.Add(tree);
                }
                if(reachable.Count==0)return false;
                reachable.Sort((a,b)=>{
                    int ba=treeBankTierMap[a], bb=treeBankTierMap[b];
                    if(ba!=bb)return ba.CompareTo(bb);
                    int ax=a/GameWorld.NativeWidth, ay=a%GameWorld.NativeWidth;
                    int bx=b/GameWorld.NativeWidth, by=b%GameWorld.NativeWidth;
                    int ta=WoodcutterTreeTier(read(ax,ay)), tb=WoodcutterTreeTier(read(bx,by));
                    if(ta!=tb)return ta.CompareTo(tb);
                    int wa=treeWalkDistMap[a], wb=treeWalkDistMap[b];
                    if(wa!=wb)return wa.CompareTo(wb);
                    int da=SupportDistance(anchor.X,anchor.Y,ax,ay), db=SupportDistance(anchor.X,anchor.Y,bx,by);
                    return da!=db ? da.CompareTo(db) : a.CompareTo(b);
                });
                var visitedBuckets=new HashSet<int>();
                var representatives=new List<int>();
                foreach(int tree in reachable) {
                    int tx=tree/GameWorld.NativeWidth, ty=tree%GameWorld.NativeWidth;
                    if(visitedBuckets.Add((tx/4)*GameWorld.NativeWidth+(ty/4))) {
                        representatives.Add(tree);
                        if(representatives.Count>=64)break;
                    }
                }
                foreach(int tree in representatives) {
                    int tx=tree/GameWorld.NativeWidth, ty=tree%GameWorld.NativeWidth;
                    int treeTier=WoodcutterTreeTier(read(tx,ty));
                    int treeBank=treeBankTierMap[tree];
                    int towardX=Math.Sign(anchor.X-tx), towardY=Math.Sign(anchor.Y-ty);
                    int[][] dirs={
                        new[]{towardX,towardY}, new[]{towardX,0}, new[]{0,towardY},
                        new[]{-towardY,towardX}, new[]{towardY,-towardX},
                        new[]{1,0}, new[]{-1,0}, new[]{0,1}, new[]{0,-1},
                        new[]{1,1}, new[]{1,-1}, new[]{-1,1}, new[]{-1,-1}
                    };
                    bool sawUnreachedClear=false;
                    bool hasBestCand=false;
                    int bestX=0, bestY=0, bestBank=int.MaxValue, bestWalk=int.MaxValue, bestStraight=int.MaxValue;
                    foreach(int dist in new[]{4,6,8,3,5,7,9}) {
                        foreach(var d in dirs) {
                            if(d[0]==0 && d[1]==0)continue;
                            int px=tx+d[0]*dist, py=ty+d[1]*dist;
                            if(!GameWorld.ContainsCoordinate(px,py))continue;
                            int candKey=EstateCell(px,py);
                            if(checkedGeometries.Contains(candKey))continue;
                            if(IsWoodcutterSiteRejected(retryAfter,blacklisted,px,py,clock) ||
                                !WithinKeepEstate(keep,world,px,py,alliedSeats) ||
                                !WoodcutterFootprintClear(px,py,read,isReserved)) {
                                checkedGeometries.Add(candKey);
                                continue;
                            }
                            if(enforceRoute && !WoodcutterTouchesGround(px,py,workerGround)) {
                                sawUnreachedClear=true;
                                continue;
                            }
                            int hutSame=MinWoodcutterRouteDistance(px,py,sameBankDist);
                            int hutAll=hutSame<int.MaxValue ? hutSame : MinWoodcutterRouteDistance(px,py,allWalkDist);
                            if(hasRouteMap && hutAll==int.MaxValue) {
                                sawUnreachedClear=true;
                                continue;
                            }
                            int hutBank=hutSame<int.MaxValue ? 0 : 1;
                            // Always keep the woodcutter hut on the same land bank as its target tree
                            // (never place a hut across a river/ford from the tree it is meant to chop).
                            if(sameBankDist.Count>0 && hutBank!=treeBank) continue;
                            if(allowed!=null && !allowed(px,py)) {
                                checkedGeometries.Add(candKey);
                                continue;
                            }
                            int hutWalk=hutAll<int.MaxValue ? hutAll : SupportDistance(anchor.X,anchor.Y,px,py);
                            int hutStraight=SupportDistance(anchor.X,anchor.Y,px,py);
                            if(!hasBestCand || hutBank<bestBank ||
                                (hutBank==bestBank && (hutWalk<bestWalk ||
                                    (hutWalk==bestWalk && (hutStraight<bestStraight ||
                                        (hutStraight==bestStraight && candKey<EstateCell(bestX,bestY))))))) {
                                hasBestCand=true;
                                bestX=px; bestY=py; bestBank=hutBank; bestWalk=hutWalk; bestStraight=hutStraight;
                            }
                        }
                        if(hasBestCand)break;
                    }
                    if(hasBestCand) {
                        if(treeTier>=2) {
                            if(!hasShrubFallback) {
                                hasShrubFallback=true;
                                shrubX=bestX; shrubY=bestY; shrubRadius=r;
                            }
                            continue;
                        }
                        foundX=bestX; foundY=bestY; foundRadius=r;
                        return true;
                    }
                    if(sawUnreachedClear)unreachedTrees.Add(tree);
                }
                return false;
            };
            if(tryTreeList(tierTrees)) { x=foundX; y=foundY; usedRadius=foundRadius; return true; }
            if(!scannedDense && r<=125) {
                int beforeDense=tierTrees.Count;
                scanRing(1);
                if(tierTrees.Count>beforeDense && tryTreeList(tierTrees.GetRange(beforeDense,tierTrees.Count-beforeDense))) {
                    x=foundX; y=foundY; usedRadius=foundRadius; return true;
                }
            }
            prevRadius=r;
        }
        if(hasShrubFallback) { x=shrubX; y=shrubY; usedRadius=shrubRadius; return true; }
        return false;
    }

    private bool FindFrontierWoodcutterSite(Plan plan,int tick,int clock,List<Building> own,List<Building> world,
        out int x,out int y,out string reason)
    {
        x=y=0;
        reason=null;
        var read=layerTerrain ?? Terrain;
        var stockpileReserve=StockpileExpansionReserve(world,InnerLayer,read);
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            stockpileReserve.Contains(EstateCell(px,py)) || TileBlockedByInFlightSettlement(px,py);
        // When keep body tiles are painted, SelectFrontierWoodcutterSite verifies full reciprocal
        // WorkerGroundComponent connectivity (including open gate detours); otherwise require EstateApproach.
        bool hasPaintedKeep=false;
        if(home!=null) {
            for(int px=Math.Max(0,home.X-2);px<=Math.Min(GameWorld.NativeWidth-1,home.X+12) && !hasPaintedKeep;px++)
                for(int py=Math.Max(0,home.Y-2);py<=Math.Min(GameWorld.NativeWidth-1,home.Y+12);py++)
                    if(read(px,py).structure_layer==home.Id) { hasPaintedKeep=true; break; }
        }
        Func<int,int,bool> allowed=(px,py)=>{
            if(IsWoodcutterSiteRejected(px,py,clock) || IsWoodcutterZoneHazardous(px,py,clock))return false;
            if(FrontierMineralReserved(Woodcutter,px,py) || StockpileExpansionBlocked(Woodcutter,px,py,world,stockpileReserve))return false;
            int lx=px, ly=py;
            if(!LayerPlacement(plan,world,ref lx,ref ly,null,stockpileReserve))return false;
            if(hasPaintedKeep) return EstateTimberNearby(px,py,world);
            string estateWhy;
            return EstatePlacement(plan,own,world,px,py,read(px,py),out estateWhy);
        };
        List<int> trees;
        int usedRadius;
        bool found=SelectFrontierWoodcutterSite(home,plan.Radius,clock,own,world,closedWorkerGates.Keys,
            woodcutterSiteRetryAfter,woodcutterBlacklistedSites,read,reserved,allowed,out x,out y,out trees,out usedRadius,
            (tx,ty)=>IsWoodcutterZoneHazardous(tx,ty,clock),EffectiveAlliedEstateSeats());
        estateTimberTrees=found ? trees : new List<int>();
        nextEstateTimberSurvey=tick+1200;
        if(!found)return false;
        reason="clear 3x3 woodcutter site (radius "+usedRadius+") with standing timber nearby";
        return true;
    }

    private bool EstateTimberSite(Plan plan, int tick, int attempt, ref int x, ref int y)
    {
        var read = layerTerrain ?? Terrain;
        if (estateTimberTrees==null || tick>=nextEstateTimberSurvey) {
            nextEstateTimberSurvey=tick+1200;
            int radius=Math.Max(75,plan.Radius+10);
            estateTimberTrees=new List<int>();
            for(int dx=-radius;dx<=radius;dx+=2)for(int dy=-radius+(dx/2&1);dy<=radius;dy+=2) {
                int tx=home.X+dx,ty=home.Y+dy;
                if(GameWorld.ContainsCoordinate(tx,ty) && ChoppableWildTree(tx,ty,read(tx,ty),lastSurveyBuildings))
                    estateTimberTrees.Add(tx*GameWorld.NativeWidth+ty);
            }
            estateTimberTrees=estateTimberTrees.OrderBy(cell=>SupportDistance(home.X,home.Y,
                cell/GameWorld.NativeWidth,cell%GameWorld.NativeWidth)).ToList();
        }
        if(estateTimberTrees.Count==0)return false;
        int tree=estateTimberTrees[placement.Next(Math.Min(estateTimberTrees.Count,12+attempt*2))];
        int treeX=tree/GameWorld.NativeWidth,treeY=tree%GameWorld.NativeWidth;
        x=treeX+Math.Sign(home.X-treeX)*7+placement.Next(-4,5);
        y=treeY+Math.Sign(home.Y-treeY)*7+placement.Next(-4,5);
        return true;
    }

    private static bool EstateTree(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer&0x1000)!=0 && tile.organism_layer>0;
    }

    private static bool ChoppableWildTree(int x, int y, E.LogicDebugInfo tile, IList<Building> world)
    {
        if (!EstateTree(tile)) return false;
        if (tile.structure_layer != 0 || TeamEnclosure.Wall(tile) || tile.path_connection_layer <= 0)
            return false;
        if ((tile.logic_layer & WoodcutterBlockedLogic) != 0)
            return false;
        if (world != null && TeamEnclosure.OnStandingFarmFootprint(world, x, y))
            return false;
        return true;
    }

    private static int WoodcutterTreeTier(E.LogicDebugInfo tile)
    {
        if ((tile.logic_layer & 0x2000) != 0) return 2;
        return tile.path_linkage_layer > 0 ? 0 : 1;
    }

    private static bool TreeTouchesGround(int tx, int ty, Func<int, int, E.LogicDebugInfo> read, HashSet<int> workerGround)
    {
        if (workerGround == null || workerGround.Count == 0) return true;
        if (workerGround.Contains(EstateCell(tx, ty))) return true;
        int th = read(tx, ty).default_height_layer;
        foreach (var step in OrchardSteps) {
            int nx = tx + step[0], ny = ty + step[1];
            if (!GameWorld.ContainsCoordinate(nx, ny)) continue;
            if (!workerGround.Contains(EstateCell(nx, ny))) continue;
            if (Math.Abs(read(nx, ny).default_height_layer - th) <= 16) return true;
        }
        return false;
    }

    private bool EstateTimberNearby(int x, int y, IList<Building> world = null)
    {
        // Native resource brush fixtures identify tree tiles with this flag and a live organism index;
        // exclude unchoppable orchard/farm-plot and blocked terrain trees.
        var read = layerTerrain ?? Terrain;
        var buildings = world ?? lastSurveyBuildings;
        for (int dx=-20;dx<=20;dx++) for (int dy=-20;dy<=20;dy++) {
            int px = x+dx, py = y+dy;
            if (!GameWorld.ContainsCoordinate(px,py)) continue;
            var tile=read(px,py);
            if (ChoppableWildTree(px,py,tile,buildings)) return true;
        }
        return false;
    }

    private bool EstateApproach(int x, int y, int destinationX, int destinationY)
    {
        int dx = Math.Sign(destinationX-x), dy = Math.Sign(destinationY-y);
        if (dx==0 && dy==0) return false;
        if (dx!=0 && EstateApproachLane(x,y,dx,0)) return true;
        if (dy!=0 && EstateApproachLane(x,y,0,dy)) return true;
        return dx!=0 && dy!=0 && EstateApproachLane(x,y,dx,dy);
    }

    private bool EstateApproachLane(int x, int y, int dx, int dy)
    {
        // Check an exit past the footprint toward the estate. Live worker arrivals
        // and delivery readbacks verify whether it joins a longer native route.
        for (int n=4;n<=6;n++) {
            int px = x+dx*n, py = y+dy*n;
            if (!GameWorld.ContainsCoordinate(px, py)) return false;
            var tile=layerTerrain(px,py);
            if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile) ||
                (tile.logic_layer&MoatFlag)!=0) return false;
        }
        return true;
    }

    private int stockpilePlacementClock;

    private Dictionary<int,int> StockpileRefusalCounts { get { return stockpileSiteRefusalCounts ?? (stockpileSiteRefusalCounts = new Dictionary<int,int>()); } }
    private HashSet<int> BlacklistedStockpileSites { get { return stockpileBlacklistedSites ?? (stockpileBlacklistedSites = new HashSet<int>()); } }

    private bool IsStockpileSiteBlacklisted(int x, int y)
    {
        return stockpileBlacklistedSites != null && stockpileBlacklistedSites.Contains(EstateCell(x, y));
    }

    private bool IsStockpileSiteCooling(int x, int y, int clock)
    {
        int until;
        return stockpileSiteRetryAfter != null && stockpileSiteRetryAfter.TryGetValue(EstateCell(x, y), out until) && clock < until;
    }

    private void RecordStockpileSiteRefusal(int x, int y, int clock)
    {
        int key = EstateCell(x, y);
        var countsTable = StockpileRefusalCounts;
        int count;
        countsTable.TryGetValue(key, out count);
        count++;
        countsTable[key] = count;
        if (count >= StockpileSiteBlacklistThreshold) {
            BlacklistedStockpileSites.Add(key);
            stockpileSiteRetryAfter[key] = int.MaxValue;
        } else {
            stockpileSiteRetryAfter[key] = clock + StockpileSiteBaseCooldown;
        }
    }

    private void ClearStockpileSiteRefusal(int x, int y)
    {
        int key = EstateCell(x, y);
        if (stockpileSiteRefusalCounts != null) stockpileSiteRefusalCounts.Remove(key);
        if (stockpileSiteRetryAfter != null) stockpileSiteRetryAfter.Remove(key);
        if (stockpileBlacklistedSites != null) stockpileBlacklistedSites.Remove(key);
    }

    private bool StockpileExpansionSiteEligible(List<Building> buildings, int px, int py, Func<int,int,E.LogicDebugInfo> terrain = null)
    {
        var read = terrain ?? layerTerrain;
        if (read == null || !GameWorld.ContainsCoordinate(px, py)) return false;
        if (frontierName != null && home != null && !WithinKeepEstate(home, buildings, px, py)) return false;
        var ground = read(px, py);
        if (ground.structure_layer != 0 || TeamEnclosure.Wall(ground) || (ground.logic_layer & MoatFlag) != 0) return false;
        return !FrontierMineralReserved(Stockpile, px, py);
    }

    private bool StrictStockpileWallBlocked(int px, int py)
    {
        if (FrontierResourceReserved(px, py) || FrontierMoatGroundReserved(px, py) || FrontierMineralReserved(Stockpile, px, py) ||
            IsPlannedTowerStairPad(px, py, 1))
            return true;
        if (previousPerimeters != null) {
            foreach (var ring in previousPerimeters) {
                if (ring.BlocksGateOutlet(px, py, true)) return true;
                foreach (var s in ring.Sites) {
                    if (s.Mapper == StairMapper) {
                        if (TeamEnclosure.StairSiteCoversTile(s, px, py, 1)) return true;
                        continue;
                    }
                    int r = s.Mapper == WallMapper ? 1 : (s.Mapper == SquareTowerMapper || s.Mapper == RoundTowerMapper) ? 3 : 2;
                    if (Math.Abs(s.X - px) <= r && Math.Abs(s.Y - py) <= r) return true;
                }
            }
        }
        if (shared != null) {
            if (shared.BlocksGateOutlet(px, py, true)) return true;
            foreach (var s in shared.Sites) {
                if (s.Mapper == StairMapper) {
                    if (TeamEnclosure.StairSiteCoversTile(s, px, py, 1)) return true;
                    continue;
                }
                int r = s.Mapper == WallMapper ? 1 : (s.Mapper == SquareTowerMapper || s.Mapper == RoundTowerMapper) ? 3 : 2;
                if (Math.Abs(s.X - px) <= r && Math.Abs(s.Y - py) <= r) return true;
            }
        }
        if (frontierEarlyPost != null && frontierEarlyPost.Any(s =>
            s.Mapper == StairMapper ? StairSiteCoversTile(s, px, py, 1) : (Math.Abs(s.X - px) <= 3 && Math.Abs(s.Y - py) <= 3)))
            return true;
        return false;
    }

    private List<CastleServicePolicy.StockpilePad> RankedStockpileExpansionSites(List<Building> own, List<Building> buildings, int clock)
    {
        stockpilePlacementClock = clock;
        var piles = own.Where(z => z.Type == Stockpile).ToList();
        if (piles.Count == 0) return new List<CastleServicePolicy.StockpilePad>();
        Func<int,int,bool> wallReserved = (px,py) => Reserved(px,py) || reservedOuter != null && reservedOuter.Reserved(px,py) ||
            FrontierMineralReserved(Stockpile, px, py) || TileBlockedByInFlightSettlement(px, py);
        Func<int,int,bool> eligible = (px,py) => StockpileExpansionSiteEligible(buildings, px, py);
        var region = frontierName != null ? InnerLayer : null;
        var combined = new List<CastleServicePolicy.StockpilePad>();
        var seen = new HashSet<int>();
        Action<List<CastleServicePolicy.StockpilePad>> addUnique = list => {
            for (int i = 0; i < list.Count; i++) {
                var c = list[i];
                if (IsStockpileSiteBlacklisted(c.X, c.Y)) continue;
                if (seen.Add(EstateCell(c.X, c.Y))) combined.Add(c);
            }
        };
        if (region != null) {
            addUnique(CastleServicePolicy.StockpileExpansionCandidates(piles, layerTerrain, wallReserved,
                (px,py) => region.ContainsInterior(px,py,3) && eligible(px,py)));
        }
        addUnique(CastleServicePolicy.StockpileExpansionCandidates(piles, layerTerrain, wallReserved, eligible));
        // If all candidates honoring the full +/-3 speculative wall/outer-ring margin are exhausted or cooling,
        // broaden to adjacent faces that still clear actual walls (+/-1), towers (+/-3), gates/outlets, moats & minerals.
        if (!combined.Any(c => !IsStockpileSiteCooling(c.X, c.Y, clock))) {
            Func<int,int,bool> strictWall = (px,py) => StrictStockpileWallBlocked(px, py) || TileBlockedByInFlightSettlement(px, py);
            addUnique(CastleServicePolicy.StockpileExpansionCandidates(piles, layerTerrain, strictWall, eligible));
        }
        if (combined.Count == 0) return combined;
        // Prefer ready inside-InnerLayer pads clear of unbuilt core pads, then ready exterior adjacent faces
        // (rotating cleanly out of refused/cooling inner cursors), before retrying any cooling cursor.
        return combined.Select((c, idx) => {
            int until;
            bool cooling = stockpileSiteRetryAfter.TryGetValue(EstateCell(c.X, c.Y), out until) && clock < until;
            bool outsideInner = region != null && !region.ContainsInterior(c.X, c.Y, 3);
            bool overlapsUnbuilt = region != null && !outsideInner && UnbuiltCorePadOverlaps(region, buildings, c.X, c.Y);
            int tier = (cooling ? 8 : 0) + (outsideInner ? 4 : 0) + (overlapsUnbuilt ? 2 : 0) + c.HeightTier;
            int cooldownKey = cooling ? until : 0;
            return Tuple.Create(c, tier, cooldownKey, idx);
        }).OrderBy(t => t.Item2).ThenBy(t => t.Item3).ThenBy(t => t.Item4).Select(t => t.Item1).ToList();
    }

    private bool SelectStockpileExpansionSite(List<Building> own, List<Building> buildings, int clock, out int x, out int y)
    {
        x = y = 0;
        var ranked = RankedStockpileExpansionSites(own, buildings, clock);
        if (ranked.Count == 0) return false;
        x = ranked[0].X;
        y = ranked[0].Y;
        return true;
    }

    private void LogEstateOrder(int tick, E.PlayStateReturnData* hud, string purpose, int mapper,
        int x, int y, string why)
    {
        if (frontierName==null) return;
        Log(tick,"Estate seat "+seat+", keep owner "+home.Owner+", native "+hud->game_time+
            ", "+purpose+" mapper "+mapper+" at "+x+","+y+", "+why+".");
    }
}
