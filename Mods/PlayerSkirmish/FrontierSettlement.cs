using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Mapper = Enums.eMappers;

public sealed unsafe partial class Captain
{
    private const int HuntingRadius = 75;
    private const int SettlementOrderWindow = 80;
    private const int SettlementSiteBaseCooldown = 600, SettlementSiteBlacklistThreshold = 2;
    private int nextWildlifeSurvey, nextSettlementLog, localDeer, settlementSurveyClock;
    private List<Building> lastSurveyBuildings;
    private List<Soldier> observedEnemyTroops;
    private List<Soldier> observedAllEnemyUnits;
    private List<Soldier> observedOwnTroops;
    private bool hovelAvailable, hunterAvailable, surveyedSettlement;
    private Func<int, bool> mapperAvailable = E.IsMapperAvailable;
    private readonly Dictionary<int, SettlementRequest> settlementRequests =
        new Dictionary<int, SettlementRequest>();
    private Dictionary<long, int> settlementSiteRefusalCounts;
    private Dictionary<long, int> settlementSiteRetryAfter;
    private HashSet<long> settlementBlacklistedSites;

    private static long SettlementSiteKey(int type, int x, int y)
    {
        return ((long)type * GameWorld.NativeWidth + x) * GameWorld.NativeWidth + y;
    }

    private int CurrentSettlementClock()
    {
        return settlementSurveyClock > observedClock ? settlementSurveyClock : observedClock;
    }

    private static bool HasDedicatedSiteRefusalTracker(int type)
    {
        return IsFertileFarm(type) || type == Woodcutter || type == Stockpile ||
            IsFearStructure(type) || IsReligionStructure(type);
    }

    private Dictionary<long, int> SettlementRefusalCounts
    {
        get { return settlementSiteRefusalCounts ?? (settlementSiteRefusalCounts = new Dictionary<long, int>()); }
    }

    private Dictionary<long, int> SettlementRetryAfter
    {
        get { return settlementSiteRetryAfter ?? (settlementSiteRetryAfter = new Dictionary<long, int>()); }
    }

    private HashSet<long> BlacklistedSettlementSites
    {
        get { return settlementBlacklistedSites ?? (settlementBlacklistedSites = new HashSet<long>()); }
    }

    private bool IsSettlementSiteBlacklisted(int type, int x, int y)
    {
        return settlementBlacklistedSites != null &&
            settlementBlacklistedSites.Contains(SettlementSiteKey(type, x, y));
    }

    private bool IsSettlementSiteRejected(int type, int x, int y, int clock = -1)
    {
        long key = SettlementSiteKey(type, x, y);
        if (settlementBlacklistedSites != null && settlementBlacklistedSites.Contains(key)) return true;
        int until;
        int effectiveClock = clock >= 0 ? clock : CurrentSettlementClock();
        return settlementSiteRetryAfter != null &&
            settlementSiteRetryAfter.TryGetValue(key, out until) && effectiveClock < until;
    }

    private int SettlementSiteCooldownUntil(int type, int x, int y, int clock = -1)
    {
        if (settlementSiteRetryAfter == null) return 0;
        long key = SettlementSiteKey(type, x, y);
        int until;
        int effectiveClock = clock >= 0 ? clock : CurrentSettlementClock();
        if (!settlementSiteRetryAfter.TryGetValue(key, out until) || effectiveClock >= until) return 0;
        if (until == int.MaxValue) return int.MaxValue;
        return layerPlacementTick + (until - effectiveClock);
    }

    private void RecordSettlementSiteRefusal(int type, int x, int y, int clock)
    {
        long key = SettlementSiteKey(type, x, y);
        var countsTable = SettlementRefusalCounts;
        int count;
        countsTable.TryGetValue(key, out count);
        count++;
        countsTable[key] = count;
        if (count >= SettlementSiteBlacklistThreshold) {
            BlacklistedSettlementSites.Add(key);
            SettlementRetryAfter[key] = int.MaxValue;
        } else {
            SettlementRetryAfter[key] = clock + SettlementSiteBaseCooldown;
        }
    }

    private void ClearSettlementSiteRefusal(int type, int x, int y)
    {
        long key = SettlementSiteKey(type, x, y);
        if (settlementSiteRefusalCounts != null) settlementSiteRefusalCounts.Remove(key);
        if (settlementSiteRetryAfter != null) settlementSiteRetryAfter.Remove(key);
        if (settlementBlacklistedSites != null) settlementBlacklistedSites.Remove(key);
    }

    private bool TileBlockedByInFlightSettlement(int px, int py, int excludeType = -1)
    {
        if (settlementRequests == null || settlementRequests.Count == 0) return false;
        foreach (var kv in settlementRequests) {
            if (kv.Key == excludeType) continue;
            var req = kv.Value;
            if (req == null) continue;
            int rMin, rMax;
            BuildingFootprintBounds(kv.Key, out rMin, out rMax);
            if (px >= req.X + rMin && px <= req.X + rMax && py >= req.Y + rMin && py <= req.Y + rMax)
                return true;
        }
        return false;
    }

    private bool FootprintOverlapsInFlightSettlement(int type, int x, int y, int excludeType = -1)
    {
        if (settlementRequests == null || settlementRequests.Count == 0) return false;
        int minOff, maxOff;
        BuildingFootprintBounds(type, out minOff, out maxOff);
        int cMinX = x + minOff, cMaxX = x + maxOff;
        int cMinY = y + minOff, cMaxY = y + maxOff;
        foreach (var kv in settlementRequests) {
            if (kv.Key == excludeType) continue;
            var req = kv.Value;
            if (req == null) continue;
            int rMin, rMax;
            BuildingFootprintBounds(kv.Key, out rMin, out rMax);
            int rMinX = req.X + rMin, rMaxX = req.X + rMax;
            int rMinY = req.Y + rMin, rMaxY = req.Y + rMax;
            if (cMinX <= rMaxX && cMaxX >= rMinX && cMinY <= rMaxY && cMaxY >= rMinY)
                return true;
        }
        return false;
    }

    private sealed class SettlementRequest
    {
        public int X, Y, Mapper, Expires, RawStatus, GoldCost;
        public string Name, ServiceName;
        public bool InitialRecruit, CopperOrchard, CopperInn, StoneHaul, StockpileExpansion, FertileFarm, WoodcutterSite, FearSite, ReligionSite;
        public HashSet<uint> Existing;

        public bool AcceptsRawFailure { get { return true; } }

        public bool Matches(Building building, int type)
        {
            return building != null && building.Type == type &&
                (Existing == null || !Existing.Contains(building.Serial)) &&
                (CopperOrchard ? building.X == X - OrchardOriginOffset && building.Y == Y - OrchardOriginOffset :
                    CopperInn ? building.X == X - InnFootprintRadius && building.Y == Y - InnFootprintRadius :
                    StoneHaul ? (type == Quarry ?
                        building.X == X - StoneHaulSurvey.QuarryOriginOffset && building.Y == Y - StoneHaulSurvey.QuarryOriginOffset :
                        type == IronMine ?
                        building.X == X - StoneHaulSurvey.IronMineOriginOffset && building.Y == Y - StoneHaulSurvey.IronMineOriginOffset :
                        building.X == X - StoneHaulSurvey.TetherOriginOffset && building.Y == Y - StoneHaulSurvey.TetherOriginOffset) :
                    (FertileFarm || IsFertileFarm(type)) ? Math.Max(Math.Abs(building.X - X), Math.Abs(building.Y - Y)) <= OrchardOriginOffset :
                    type == Cathedral ? Math.Max(Math.Abs(building.X - X), Math.Abs(building.Y - Y)) <= 7 :
                    type == Church ? Math.Max(Math.Abs(building.X - X), Math.Abs(building.Y - Y)) <= 5 :
                    Math.Max(Math.Abs(building.X - X), Math.Abs(building.Y - Y)) <= 4);
        }
    }

    private bool IsSafeDeerLocation(int deerX, int deerY, List<Building> buildings)
    {
        if (home == null) return false;
        if (buildings != null && !WithinKeepEstate(home, buildings, deerX, deerY)) return false;
        if (observedEnemyTroops != null) {
            for (int i = 0; i < observedEnemyTroops.Count; i++) {
                var foe = observedEnemyTroops[i];
                if (Math.Max(Math.Abs(deerX - foe.X), Math.Abs(deerY - foe.Y)) <= EconomyPolicy.DeerEnemySafeRadius)
                    return false;
            }
        }
        return true;
    }

    private int CountSafeEstateDeer(Battlefield board, List<Building> buildings)
    {
        if (board == null || home == null) return 0;
        var world = buildings ?? lastSurveyBuildings;
        return board.CountLivingDeerNear(home.X, home.Y, HuntingRadius,
            (dx, dy) => IsSafeDeerLocation(dx, dy, world));
    }

    private void SurveyFrontierSettlement(int tick, E.PlayStateReturnData* hud, Battlefield board, List<Building> own, List<Building> buildings = null)
    {
        if (frontierName == null) return;
        if (hud != null && hud->game_time > settlementSurveyClock) settlementSurveyClock = hud->game_time;
        if (buildings != null) lastSurveyBuildings = buildings;
        if (tick > layerPlacementTick) layerPlacementTick = tick;
        foreach (int type in settlementRequests.Keys.ToArray()) {
            SettlementRequest request;
            if (!settlementRequests.TryGetValue(type, out request)) continue;
            var built = own.FirstOrDefault(b => request.Matches(b,type));
            if (built == null && hud->game_time < request.Expires) continue;
            settlementRequests.Remove(type);
            if (built == null) {
                if (request.InitialRecruit) {
                    DeferInitialRecruitSite(type,request.X,request.Y,hud->game_time);
                    if (!string.IsNullOrEmpty(request.ServiceName))
                        RecordLayerServiceRefusal(request.ServiceName,request.X,request.Y,tick);
                }
                if (request.CopperOrchard)
                    orchardTimeouts[EstateCell(request.X,request.Y)] = hud->game_time;
                if (request.FertileFarm || IsFertileFarm(type))
                    RecordFarmSiteRefusal(type, request.X, request.Y, hud->game_time);
                if (request.WoodcutterSite || type == Woodcutter)
                    RecordWoodcutterSiteRefusal(request.X, request.Y, hud->game_time);
                if (request.CopperInn)
                    innTimeouts[EstateCell(request.X,request.Y)] = hud->game_time;
                if (type == Stockpile) {
                    RecordStockpileSiteRefusal(request.X, request.Y, hud->game_time);
                    lastStockpileExpansionFailed = true;
                }
                if (request.FearSite || IsFearStructure(type)) {
                    RecordFearSiteRefusal(request.X, request.Y, hud->game_time);
                    if (request.GoldCost > 0)
                        frontierFearSpendGold = Math.Max(0, frontierFearSpendGold - request.GoldCost);
                }
                if (request.ReligionSite || IsReligionStructure(type))
                    RecordReligionSiteRefusal(request.X, request.Y, hud->game_time);
                if (!request.InitialRecruit && !HasDedicatedSiteRefusalTracker(type))
                    RecordSettlementSiteRefusal(type, request.X, request.Y, hud->game_time);
                var clearanceFoes = observedAllEnemyUnits ?? observedEnemyTroops;
                if (HasEnemyNearBuildProblemBand(request.X, request.Y, request.Mapper, clearanceFoes, type))
                    ReportBuildSiteProblemBuild(tick, request.X, request.Y, request.Mapper, type);
                EstateBuildMiss(type, request.Name, tick, hud, "native placement unconfirmed" +
                    (request.AcceptsRawFailure ? " after raw status " + request.RawStatus : "") +
                    ((request.FertileFarm || IsFertileFarm(type)) && IsFarmSiteBlacklisted(type, request.X, request.Y)
                        ? " (farm site blacklisted)" :
                     (request.WoodcutterSite || type == Woodcutter) && IsWoodcutterSiteBlacklisted(request.X, request.Y)
                        ? " (woodcutter site blacklisted)" :
                     !request.InitialRecruit && !HasDedicatedSiteRefusalTracker(type) && IsSettlementSiteBlacklisted(type, request.X, request.Y)
                        ? " (settlement site blacklisted)" : ""));
            } else {
                estateRetries.Remove(type);
                if (request.InitialRecruit && !string.IsNullOrEmpty(request.ServiceName))
                    ClearLayerServiceRefusals(request.ServiceName, request.X, request.Y);
                if (request.FertileFarm || IsFertileFarm(type))
                    ClearFarmSiteRefusal(type, request.X, request.Y);
                if (request.WoodcutterSite || type == Woodcutter)
                    ClearWoodcutterSiteRefusal(request.X, request.Y);
                if (type == Stockpile) {
                    ClearStockpileSiteRefusal(request.X, request.Y);
                    lastStockpileExpansionFailed = false;
                }
                if (request.FearSite || IsFearStructure(type))
                    ClearFearSiteRefusal(request.X, request.Y);
                if (request.ReligionSite || IsReligionStructure(type))
                    ClearReligionSiteRefusal(request.X, request.Y);
                if (!request.InitialRecruit && !HasDedicatedSiteRefusalTracker(type))
                    ClearSettlementSiteRefusal(type, request.X, request.Y);
                Log(tick,"Estate seat "+seat+" observed "+request.Name+" at native "+hud->game_time+
                    " for "+request.X+","+request.Y+" as structure "+built.Id+" serial "+built.Serial+
                    (request.AcceptsRawFailure ? ", submitted raw status " + request.RawStatus : "") + ".");
            }
        }
        ObserveFrontierWoodcutters(tick, hud, board, own);
        if (hud->game_time >= nextWildlifeSurvey) {
            nextWildlifeSurvey = hud->game_time + 300;
            localDeer = CountSafeEstateDeer(board, buildings);
            var checkMapper = mapperAvailable ?? E.IsMapperAvailable;
            hunterAvailable = checkMapper((int)Mapper.MAPPER_HUNTER);
            hovelAvailable = checkMapper((int)Mapper.MAPPER_HOVEL);
        }
        if (hud->game_time < nextSettlementLog) return;
        nextSettlementLog = hud->game_time + 600;
        Log(tick, "Settlement " + (surveyedSettlement ? "survey" : "before automation") + " at native " +
            hud->game_time + ": population " + hud->population + "/" + hud->housing_cap +
            ", available " + hud->peasants_available_for_troops + ", popularity " + hud->popularity +
            ", food " + hud->total_food + ", wood " + hud->resources[GoodWood] + ", local deer " + localDeer +
            ", hunter mapper " + hunterAvailable + ", hovel mapper " + hovelAvailable +
            ", hovels " + own.Count(b => b.Type == Hovel) + ", hunters " + own.Count(b => b.Type == Hunter) +
            ", hovel sites tried " + Count(trials, Hovel) + ".");
        surveyedSettlement = true;
    }

    private bool CanPlanFrontierHousing(int tick, E.PlayStateReturnData* hud)
    {
        int last;
        return hovelAvailable && EstateBuildReadyForHovel(hud) && SettlementBuildPolicy.MayAddHousing(hud->population, hud->housing_cap) &&
            !settlementRequests.ContainsKey(Hovel) &&
            (!lastTrial.TryGetValue(Hovel, out last) || tick - last >= 40);
    }

    private bool EstateBuildReadyForHovel(E.PlayStateReturnData* hud)
    {
        EstateRetry retry;
        return !estateRetries.TryGetValue(Hovel,out retry) || retry.Ready(hud->game_time);
    }

    private bool TryFrontierSettlementBuild(Plan plan, int tick, E.PlayStateReturnData* hud, List<Building> own,
        Battlefield board, int x, int y, string why, bool initialRecruit = false)
    {
        if (hud != null && hud->game_time > settlementSurveyClock) settlementSurveyClock = hud->game_time;
        if (!CopperTimberBuildAllowed(plan, hud)) return false;
        if (FootprintOverlapsInFlightSettlement(plan.Type, x, y)) return false;
        bool fearSite = IsFearStructure(plan.Type);
        bool religionSite = IsReligionStructure(plan.Type);
        int mapperGold = MapperGoldCost(plan.Building.Mapper);
        int goldCost = (frontierName == "The Copper Rider" || fearSite || religionSite) ? mapperGold : 0;
        bool wartimeLeanGoodFear = fearSite && IsGoodFearStructure(plan.Type) && WartimeLeanGoodFearEligible(hud);
        if (goldCost > 0) {
            if (frontierName == "The Copper Rider" && !wartimeLeanGoodFear && !CopperCanSpend(hud, goldCost)) return false;
            if ((fearSite || religionSite) && hud != null) {
                int avail = hud->gold - PendingGoldDebits(hud->game_time);
                int cashReserve = wartimeLeanGoodFear
                    ? GoodFearCashReserve(hud)
                    : WorkforceBudget.OperatingCashReserve;
                if (avail - goldCost < cashReserve) return false;
            }
        }
        // The human build menu calls the same managed availability check.
        bool permitted = (mapperAvailable ?? E.IsMapperAvailable)((int)plan.Building.Mapper);
        var recruitTrace = TraceCopperRecruitPlacement(plan,hud,own,board,x,y,permitted);
        if (plan.Type == Hovel) {
            hovelAvailable = permitted;
        } else if (plan.Type == Hunter) {
            hunterAvailable = permitted;
            if (permitted && board != null) localDeer = CountSafeEstateDeer(board, lastSurveyBuildings);
            if (permitted && FrontierSupplyGoal(plan, plan.Goal + ExtraCapacity(plan)) <= Count(counts, Hunter)) {
                EstateBuildMiss(plan,tick,hud,"local deer can no longer support another hut");
                return false;
            }
        }
        if (!permitted) {
            EstateBuildMiss(plan,tick,hud,"native mapper unavailable");
            return false;
        }
        var clearanceFoes = observedAllEnemyUnits ?? observedEnemyTroops;
        if (IsBuildSiteContestedByClearance(tick, x, y, (int)plan.Building.Mapper, plan.Type, clearanceFoes)) {
            EstateBuildMiss(plan,tick,hud,"contested build zone; awaiting clearance FSM");
            return false;
        }

        var existing = new HashSet<uint>(own.Where(b => b.Type == plan.Type).Select(b => b.Serial));
        int status = playerOrders.RequestBuild(plan.Building, x, y);
        TraceCopperRecruitResponse(recruitTrace, status);
        LogEstateOrder(tick,hud,plan.Name,(int)plan.Building.Mapper,x,y,why+
            ", native mapper allowed, raw status "+status+", population "+hud->population+"/"+hud->housing_cap);
        // The synchronized call can return -1 before a paid building enters the owned table.
        bool copperOrchard = CopperOrchardPlacement(plan.Type);
        bool copperInn = CopperInnPlacement(plan.Type);
        bool stoneHaul = plan.Type == Quarry || plan.Type == OxTether || plan.Type == IronMine;
        bool stockpileExpansion = plan.Type == Stockpile;
        bool fertileFarm = IsFertileFarm(plan.Type);
        bool woodcutterSite = plan.Type == Woodcutter;
        if (stoneHaul) {
            int key = StoneSiteKey(plan.Type, x, y);
            stoneSiteTries[key] = Count(stoneSiteTries, key) + 1;
        }
        // Under --lockstep, RequestBuild queues asynchronously and always returns raw status -1 even
        // when the structure spawns 10 ticks later; route EVERY settlement build through settlementRequests
        // so only genuine expirations past SettlementOrderWindow trigger EstateBuildMiss/backoff.
        settlementRequests[plan.Type] = new SettlementRequest {
            X = x, Y = y, Mapper = (int)plan.Building.Mapper, Expires = hud->game_time + SettlementOrderWindow, Existing = existing,
            Name = plan.Name, ServiceName = plan.Building.Name,
            InitialRecruit = initialRecruit, CopperOrchard = copperOrchard, CopperInn = copperInn, StoneHaul = stoneHaul,
            StockpileExpansion = stockpileExpansion, FertileFarm = fertileFarm, WoodcutterSite = woodcutterSite,
            FearSite = fearSite, ReligionSite = religionSite,
            RawStatus = status, GoldCost = goldCost
        };
        ReserveWorkplace(plan, hud->game_time);
        return true;
    }

}
