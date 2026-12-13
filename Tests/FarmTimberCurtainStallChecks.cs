using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class FarmTimberCurtainStallChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: farm/orchard refusal blacklist & widened fertile search, open-desert woodcutter stall recovery/wide scan/blacklist, and Tier 1 curtain completion under closed gates/contested breaches/refused walls.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckFarmTimberCurtainStalls();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class StallTestOrderSink : INativeOrderSink
    {
        internal int NextMapStatus = 1;
        internal readonly List<Tuple<Enums.eMappers, int, int>> PlacedMapTools = new List<Tuple<Enums.eMappers, int, int>>();
        internal readonly List<Enums.eMappers> BegunMapTools = new List<Enums.eMappers>();

        public int GameAction(int action, int structureId, int value, int value2) { return 1; }
        public int StartMapAction(int mapper)
        {
            BegunMapTools.Add((Enums.eMappers)mapper);
            return 1;
        }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            PlacedMapTools.Add(Tuple.Create((Enums.eMappers)mapper, x, y));
            return NextMapStatus;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckFarmTimberCurtainStalls()
    {
        CheckRiverCrossingFarmRefusalAndBlacklist();
        CheckRiverCrossingWidenedFertileSearch();
        CheckOpenDesertWoodcutterStallGates();
        CheckOpenDesertWoodcutterWideScanAndBlacklist();
        CheckOpenDesertTier1CurtainCompletion();
    }

    private static void RequireFTC(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static int FTCKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo FTCDrySand(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo FTCFertileOasis(int oasis = 85, int height = 8)
    {
        return new E.LogicDebugInfo {
            town_oasis = oasis,
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x80
        };
    }

    private static E.LogicDebugInfo FTCWater(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x20000000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo FTCTree(int organismId = 42, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x9000, logic2_layer = 0x00,
            organism_layer = organismId
        };
    }

    private static E.LogicDebugInfo FTCWall(int height = 8, int owner = 1)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 0,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = owner - 1, logic_layer = 0x0100
        };
    }

    private static void PaintKeepAndDoor(Dictionary<int, E.LogicDebugInfo> tiles, Building keep, Building door, int height = 8)
    {
        for (int kx = keep.X; kx < keep.X + 7; kx++)
            for (int ky = keep.Y; ky < keep.Y + 7; ky++)
                tiles[FTCKey(kx, ky)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, height_layer = 220, default_height_layer = height,
                    path_connection_layer = 1, path_linkage_layer = 0, logic_layer = 0x8000
                };
        tiles[FTCKey(door.X, door.Y)] = new E.LogicDebugInfo {
            structure_layer = door.Id, height_layer = height, default_height_layer = height,
            path_connection_layer = 1, path_linkage_layer = 255, logic_layer = 0x8000
        };
    }

    private static void PaintStructure(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int width, int height = 8)
    {
        for (int px = b.X; px < b.X + width; px++)
            for (int py = b.Y; py < b.Y + width; py++)
                tiles[FTCKey(px, py)] = new E.LogicDebugInfo {
                    structure_layer = b.Id, height_layer = height, default_height_layer = height,
                    path_connection_layer = 1, path_linkage_layer = 0, logic_layer = 0x8000
                };
    }

    private static void PaintOasisPatch(Dictionary<int, E.LogicDebugInfo> tiles, int ox, int oy, int width, int oasis = 85)
    {
        var tile = FTCFertileOasis(oasis);
        for (int px = ox; px < ox + width; px++)
            for (int py = oy; py < oy + width; py++)
                tiles[FTCKey(px, py)] = tile;
    }

    private static Captain CreateFTCCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure tier1, out StallTestOrderSink sink)
    {
        sink = new StallTestOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(_ => true));
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("castleTerrain", read);
        set("shared", tier1);
        set("ringStage", tier1 == null ? 0 : 1);
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("pendingTrades", new List<ReplayTrade>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("alliedLords", new HashSet<int>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("frontierMoat", new List<MoatCell>());
        set("resourceRoads", new HashSet<int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("placement", new Random(438));
        set("nextWildlifeSurvey", int.MaxValue);
        set("nextSettlementLog", int.MaxValue);
        return cap;
    }

    private static void CheckRiverCrossingFarmRefusalAndBlacklist()
    {
        // Reproduce f1ac6a08 Salt Widow 0-food starvation on The Ford Across the River:
        // Repeated native -1 refusal at (264, 410) for Orchard and (268, 416) for WheatFarm
        // MUST cool down on first refusal, immediately fall back to alternate fertile oasis tiles,
        // permanently blacklist on repeated refusal, and clear refusal state on confirmed readback.
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 380 };
        var door = new Building { Id = 3, Owner = 1, Type = 73, X = 253, Y = 387 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 650, Y = 120 };
        var granary = new Building { Id = 10, Owner = 1, Type = Granary, X = 260, Y = 394 };
        var stockpile = new Building { Id = 11, Owner = 1, Type = Stockpile, X = 240, Y = 394 };
        var market = new Building { Id = 12, Owner = 1, Type = Market, X = 250, Y = 396 };
        var own = new List<Building> { keep, door, granary, stockpile, market };
        var world = new List<Building>(own) { enemy };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(tiles, keep, door);
        PaintStructure(tiles, granary, 4);
        PaintStructure(tiles, stockpile, 5);
        PaintStructure(tiles, market, 4);
        // Exact 10x10 patch for Orchard/Dairy cursor (264, 410) -> [259..268, 405..414]
        PaintOasisPatch(tiles, 259, 405, 10, 90);
        // Alternate 10x10 patch for Orchard/Dairy cursor (282, 410) -> [277..286, 405..414]
        PaintOasisPatch(tiles, 277, 405, 10, 80);

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FTCKey(px, py), out v) ? v : FTCDrySand();
        };

        StallTestOrderSink sink;
        var cap = CreateFTCCaptain("The Salt Widow", keep, enemy, read, null, out sink);
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Market] = 1;
        var hud = new E.PlayStateReturnData {
            game_time = 2000, gold = 800, total_food = 50, population = 24, housing_cap = 32,
            peasants_available_for_troops = 10
        };
        hud.resources[GoodWood] = 40;

        var orchardPlan = new Plan("orchard", 10, 68);
        int x, y;
        string why;
        RequireFTC(cap.FindFrontierFarmSite(orchardPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 264 && y == 410,
            "Salt Widow initial Orchard site must select closest fertile cursor (264,410), got " + x + "," + y);

        // 1st native -1 refusal at (264, 410): tracked through SettlementRequest -> expired -> cooldown.
        sink.NextMapStatus = -1;
        RequireFTC(cap.TryFrontierSettlementBuild(orchardPlan, 2000, &hud, own, null, x, y, why),
            "TryFrontierSettlementBuild must submit Orchard and track raw -1 response");
        RequireFTC(cap.settlementRequests.ContainsKey(Orchard) && cap.settlementRequests[Orchard].FertileFarm &&
            cap.settlementRequests[Orchard].RawStatus == -1,
            "Orchard raw -1 must remain tracked in settlementRequests for readback/refusal tracking");

        hud.game_time = 2000 + SettlementOrderWindow;
        cap.SurveyFrontierSettlement(2080, &hud, null, own);
        RequireFTC(cap.IsFarmSiteRejected(Orchard, 264, 410, hud.game_time) &&
            !cap.IsFarmSiteBlacklisted(Orchard, 264, 410),
            "1st unobserved Orchard -1 at (264,410) must cool down without immediate permanent blacklist");

        // Next selection during cooldown must skip (264, 410) and switch to alternate (282, 410).
        RequireFTC(cap.FindFrontierFarmSite(orchardPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 282 && y == 410,
            "cooled-down Orchard cursor (264,410) must fall back immediately to alternate (282,410), got " + x + "," + y);

        // After cooldown expires, 2nd -1 refusal permanently blacklists (264, 410).
        hud.game_time += FarmSiteBaseCooldown + 1;
        RequireFTC(cap.FindFrontierFarmSite(orchardPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 264 && y == 410,
            "after single-refusal cooldown expires, (264,410) may retry once before blacklisting");
        RequireFTC(cap.TryFrontierSettlementBuild(orchardPlan, 3400, &hud, own, null, x, y, why),
            "second Orchard submission at (264,410) must proceed");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(3480, &hud, null, own);
        RequireFTC(cap.IsFarmSiteBlacklisted(Orchard, 264, 410) &&
            cap.IsFarmSiteRejected(Orchard, 264, 410, hud.game_time + 50000),
            "2nd refused Orchard attempt at (264,410) must permanently blacklist it instead of looping 43x");
        RequireFTC(cap.FindFrontierFarmSite(orchardPlan, hud.game_time + 50000, own, world, out x, out y, out why) &&
            x == 282 && y == 410,
            "permanently blacklisted (264,410) must stay excluded 50,000 ticks later");

        // Confirmed readback at offset -5 clears a prior single refusal on (282, 410).
        RequireFTC(cap.TryFrontierSettlementBuild(orchardPlan, 4000, &hud, own, null, 282, 410, why),
            "submit Orchard at alternate (282,410)");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(4080, &hud, null, own);
        RequireFTC(cap.IsFarmSiteRejected(Orchard, 282, 410, hud.game_time),
            "first unobserved miss at (282,410) enters cooldown");
        hud.game_time += FarmSiteBaseCooldown + 1;
        sink.NextMapStatus = 0;
        RequireFTC(cap.TryFrontierSettlementBuild(orchardPlan, 5400, &hud, own, null, 282, 410, why),
            "retry Orchard at (282,410)");
        var observedOrchard = new Building { Id = 50, Serial = 9001, Owner = 1, Type = Orchard, X = 282 - OrchardOriginOffset, Y = 410 - OrchardOriginOffset };
        var ownWithOrchard = new List<Building>(own) { observedOrchard };
        hud.game_time += 20;
        cap.SurveyFrontierSettlement(5420, &hud, null, ownWithOrchard);
        RequireFTC(!cap.IsFarmSiteRejected(Orchard, 282, 410, hud.game_time) &&
            !cap.IsFarmSiteBlacklisted(Orchard, 282, 410),
            "confirmed Orchard readback at (x-5,y-5) must match FertileFarm request and clear refusal state");

        // DairyFarm at (264, 410): per-type refusal isolation (Orchard blacklist does not block DairyFarm),
        // and unobserved raw status 0 also triggers cooldown -> fallback -> permanent blacklist.
        var dairyPlan = new Plan("dairy", 6, 68);
        RequireFTC(cap.FindFrontierFarmSite(dairyPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 264 && y == 410,
            "Orchard blacklist at (264,410) must stay scoped per farm type so DairyFarm can evaluate it");
        sink.NextMapStatus = 0;
        RequireFTC(cap.TryFrontierSettlementBuild(dairyPlan, 5500, &hud, own, null, x, y, why),
            "submit DairyFarm with raw status 0");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(5580, &hud, null, own);
        RequireFTC(cap.IsFarmSiteRejected(DairyFarm, 264, 410, hud.game_time),
            "unobserved raw status 0 DairyFarm must record cooldown refusal");
        RequireFTC(cap.FindFrontierFarmSite(dairyPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 282 && y == 410,
            "cooled-down DairyFarm (264,410) must switch to alternate (282,410)");
        hud.game_time += FarmSiteBaseCooldown + 1;
        RequireFTC(cap.TryFrontierSettlementBuild(dairyPlan, 6900, &hud, own, null, 264, 410, why),
            "second DairyFarm submission at (264,410)");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(6980, &hud, null, own);
        RequireFTC(cap.IsFarmSiteBlacklisted(DairyFarm, 264, 410),
            "2nd unobserved DairyFarm refusal must permanently blacklist (264,410)");

        // WheatFarm at exact refused baseline coordinate (268, 416) + HopsFarm + hub routing verification.
        var wheatTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(wheatTiles, keep, door);
        PaintStructure(wheatTiles, granary, 4);
        PaintStructure(wheatTiles, stockpile, 5);
        PaintStructure(wheatTiles, market, 4);
        // Exact 9x9 patch for WheatFarm/HopsFarm cursor (268, 416) -> [264..272, 412..420]
        PaintOasisPatch(wheatTiles, 264, 412, 9, 90);
        // Alternate 9x9 patch farther from Stockpile: cursor (284, 416) -> [280..288, 412..420]
        PaintOasisPatch(wheatTiles, 280, 412, 9, 80);

        Func<int, int, E.LogicDebugInfo> wheatRead = (px, py) => {
            E.LogicDebugInfo v;
            return wheatTiles.TryGetValue(FTCKey(px, py), out v) ? v : FTCDrySand();
        };
        StallTestOrderSink wheatSink;
        var wheatCap = CreateFTCCaptain("The Salt Widow", keep, enemy, wheatRead, null, out wheatSink);
        wheatCap.counts[Granary] = 1;
        wheatCap.counts[Stockpile] = 4;
        wheatCap.counts[Market] = 1;
        hud.game_time = 2000;
        var wheatPlan = new Plan("wheat", 8, 85);
        RequireFTC(wheatCap.FindFrontierFarmSite(wheatPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 268 && y == 416,
            "WheatFarm initial cursor must pick (268,416), got " + x + "," + y);
        wheatSink.NextMapStatus = -1;
        RequireFTC(wheatCap.TryFrontierSettlementBuild(wheatPlan, 2000, &hud, own, null, x, y, why),
            "submit WheatFarm at (268,416) with raw -1");
        hud.game_time += SettlementOrderWindow;
        wheatCap.SurveyFrontierSettlement(2080, &hud, null, own);
        RequireFTC(wheatCap.IsFarmSiteRejected(WheatFarm, 268, 416, hud.game_time) &&
            !wheatCap.IsFarmSiteBlacklisted(WheatFarm, 268, 416),
            "1st refused WheatFarm at (268,416) must cool down");
        RequireFTC(wheatCap.FindFrontierFarmSite(wheatPlan, hud.game_time, own, world, out x, out y, out why) &&
            x == 284 && y == 416,
            "cooled-down WheatFarm (268,416) must switch immediately to alternate (284,416), got " + x + "," + y);
        hud.game_time += FarmSiteBaseCooldown + 1;
        RequireFTC(wheatCap.TryFrontierSettlementBuild(wheatPlan, 3400, &hud, own, null, 268, 416, why),
            "retry WheatFarm at (268,416) after cooldown");
        hud.game_time += SettlementOrderWindow;
        wheatCap.SurveyFrontierSettlement(3480, &hud, null, own);
        RequireFTC(wheatCap.IsFarmSiteBlacklisted(WheatFarm, 268, 416) &&
            wheatCap.FindFrontierFarmSite(wheatPlan, hud.game_time + 50000, own, world, out x, out y, out why) &&
            x == 284 && y == 416,
            "2nd refused WheatFarm at (268,416) must permanently blacklist instead of looping 21x");

        // Confirmed readback at offset -4 clears WheatFarm refusal state.
        wheatCap.RecordFarmSiteRefusal(WheatFarm, 284, 416, hud.game_time);
        hud.game_time += FarmSiteBaseCooldown + 1;
        wheatSink.NextMapStatus = 0;
        RequireFTC(wheatCap.TryFrontierSettlementBuild(wheatPlan, 4800, &hud, own, null, 284, 416, why),
            "submit WheatFarm at (284,416)");
        var observedWheat = new Building { Id = 51, Serial = 9002, Owner = 1, Type = WheatFarm, X = 284 - WheatFarmOriginOffset, Y = 416 - WheatFarmOriginOffset };
        hud.game_time += 20;
        wheatCap.SurveyFrontierSettlement(4820, &hud, null, new List<Building>(own) { observedWheat });
        RequireFTC(!wheatCap.IsFarmSiteRejected(WheatFarm, 284, 416, hud.game_time),
            "confirmed WheatFarm readback at (x-4,y-4) must clear refusal state");

        // HopsFarm refusal cooldown -> fallback -> permanent blacklist -> confirmed readback clear.
        RequireFTC(IsFertileFarm(HopsFarm), "IsFertileFarm must include HopsFarm");
        int hopsDist, hopsRad;
        RequireFTC(SelectFrontierFarmSite(HopsFarm, keep, 85, hud.game_time, own, world,
            wheatCap.closedWorkerGates.Keys, wheatCap.farmSiteRetryAfter, wheatCap.farmBlacklistedSites,
            wheatRead, null, null, out x, out y, out hopsDist, out hopsRad) && x == 268 && y == 416,
            "HopsFarm selects closest clear fertile 9x9 site (268,416)");
        wheatCap.settlementRequests[HopsFarm] = new SettlementRequest {
            X = 268, Y = 416, Expires = hud.game_time + SettlementOrderWindow,
            Existing = new HashSet<uint>(), Name = "hops", FertileFarm = true, RawStatus = -1
        };
        hud.game_time += SettlementOrderWindow;
        wheatCap.SurveyFrontierSettlement(5080, &hud, null, own);
        RequireFTC(wheatCap.IsFarmSiteRejected(HopsFarm, 268, 416, hud.game_time) &&
            !wheatCap.IsFarmSiteBlacklisted(HopsFarm, 268, 416),
            "1st refused HopsFarm must enter cooldown");
        RequireFTC(SelectFrontierFarmSite(HopsFarm, keep, 85, hud.game_time, own, world,
            wheatCap.closedWorkerGates.Keys, wheatCap.farmSiteRetryAfter, wheatCap.farmBlacklistedSites,
            wheatRead, null, null, out x, out y, out hopsDist, out hopsRad) && x == 284 && y == 416,
            "1st refused HopsFarm must switch immediately to alternate (284,416)");
        hud.game_time += FarmSiteBaseCooldown + 1;
        wheatCap.settlementRequests[HopsFarm] = new SettlementRequest {
            X = 268, Y = 416, Expires = hud.game_time + SettlementOrderWindow,
            Existing = new HashSet<uint>(), Name = "hops", FertileFarm = true, RawStatus = -1
        };
        hud.game_time += SettlementOrderWindow;
        wheatCap.SurveyFrontierSettlement(6480, &hud, null, own);
        RequireFTC(wheatCap.IsFarmSiteBlacklisted(HopsFarm, 268, 416),
            "2nd refused HopsFarm attempt must permanently blacklist (268,416)");

        // Hub-routing affinity check: Orchard & DairyFarm optimize haul to Granary; WheatFarm & HopsFarm optimize haul to Stockpile.
        var hubGranary = new Building { Id = 20, Owner = 1, Type = Granary, X = 285, Y = 385 };
        var hubStockpile = new Building { Id = 21, Owner = 1, Type = Stockpile, X = 215, Y = 385 };
        var hubOwn = new List<Building> { keep, door, hubGranary, hubStockpile, market };
        var hubWorld = new List<Building>(hubOwn) { enemy };
        var hubTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(hubTiles, keep, door);
        PaintStructure(hubTiles, hubGranary, 4);
        PaintStructure(hubTiles, hubStockpile, 5);
        PaintStructure(hubTiles, market, 4);
        PaintOasisPatch(hubTiles, 210, 408, 10, 85); // near Stockpile (10x10 cursor 215,413; 9x9 cursors inside)
        PaintOasisPatch(hubTiles, 280, 408, 10, 85); // near Granary (10x10 cursor 285,413; 9x9 cursors inside)
        Func<int, int, E.LogicDebugInfo> hubRead = (px, py) => {
            E.LogicDebugInfo v;
            return hubTiles.TryGetValue(FTCKey(px, py), out v) ? v : FTCDrySand();
        };
        StallTestOrderSink hubSink;
        var hubCap = CreateFTCCaptain("The Salt Widow", keep, enemy, hubRead, null, out hubSink);
        RequireFTC(hubCap.FindFrontierFarmSite(orchardPlan, 2000, hubOwn, hubWorld, out x, out y, out why) && x == 285 && y == 413,
            "Orchard must route to Granary-side fertile patch (285,413), got " + x + "," + y);
        RequireFTC(hubCap.FindFrontierFarmSite(dairyPlan, 2000, hubOwn, hubWorld, out x, out y, out why) && x == 285 && y == 413,
            "DairyFarm must route to Granary-side fertile patch (285,413), got " + x + "," + y);
        RequireFTC(hubCap.FindFrontierFarmSite(wheatPlan, 2000, hubOwn, hubWorld, out x, out y, out why) && x >= 214 && x <= 215,
            "WheatFarm must route to Stockpile-side fertile patch near x=215, got " + x + "," + y);
        RequireFTC(SelectFrontierFarmSite(HopsFarm, keep, 85, 2000, hubOwn, hubWorld,
            hubCap.closedWorkerGates.Keys, hubCap.farmSiteRetryAfter, hubCap.farmBlacklistedSites,
            hubRead, null, null, out x, out y, out hopsDist, out hopsRad) && x >= 214 && x <= 215,
            "HopsFarm must route to Stockpile-side fertile patch near x=215, got " + x + "," + y);
    }

    private static void CheckRiverCrossingWidenedFertileSearch()
    {
        // All local oasis within plan.Radius (68..85) are contaminated by minerals, walls, moats,
        // or trapped on an unreachable river island. The only valid oasis cluster sits at distance 135
        // across a river ford requiring a detour, testing widened search, obstacle exclusion, reciprocal
        // haul connectivity, Copper Orchard widened fallback, and widened FrontierBuildPlans farmland survey.
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 380 };
        var door = new Building { Id = 3, Owner = 1, Type = 73, X = 253, Y = 387 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 650, Y = 120 };
        var granary = new Building { Id = 10, Owner = 1, Type = Granary, X = 260, Y = 394 };
        var stockpile = new Building { Id = 11, Owner = 1, Type = Stockpile, X = 240, Y = 394 };
        var own = new List<Building> { keep, door, granary, stockpile };
        var world = new List<Building>(own) { enemy };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(tiles, keep, door);
        PaintStructure(tiles, granary, 4);
        PaintStructure(tiles, stockpile, 5);

        // Bad local patch #1: stone mineral inside 10x10 plot at (264, 410).
        PaintOasisPatch(tiles, 259, 405, 10, 90);
        var stoneOasis = FTCFertileOasis(90);
        stoneOasis.town_stone_value = 6;
        tiles[FTCKey(262, 408)] = stoneOasis;

        // Bad local patch #2: iron mineral inside plot at (280, 410).
        PaintOasisPatch(tiles, 275, 405, 10, 90);
        var ironOasis = FTCFertileOasis(90);
        ironOasis.town_iron = 4;
        tiles[FTCKey(278, 408)] = ironOasis;

        // Bad local patch #3: stone wall inside plot at (296, 410).
        PaintOasisPatch(tiles, 291, 405, 10, 90);
        tiles[FTCKey(294, 408)] = FTCWall(8, 1);

        // Bad local patch #4: moat inside plot at (312, 410).
        PaintOasisPatch(tiles, 307, 405, 10, 90);
        var moatOasis = FTCFertileOasis(90);
        moatOasis.logic_layer |= MoatFlag;
        tiles[FTCKey(310, 408)] = moatOasis;

        // Bad local patch #5: unreachable river island enclosed by impassable water around [245..254, 425..434].
        PaintOasisPatch(tiles, 245, 425, 10, 90);
        for (int rx = 243; rx <= 256; rx++) {
            tiles[FTCKey(rx, 423)] = FTCWater();
            tiles[FTCKey(rx, 436)] = FTCWater();
        }
        for (int ry = 423; ry <= 436; ry++) {
            tiles[FTCKey(243, ry)] = FTCWater();
            tiles[FTCKey(256, ry)] = FTCWater();
        }

        // Full-map river barrier at y = 480 with a single ford at x = 155..158.
        for (int rx = 0; rx < GameWorld.NativeWidth; rx++) {
            if (rx >= 155 && rx <= 158) continue;
            tiles[FTCKey(rx, 480)] = FTCWater();
            tiles[FTCKey(rx, 481)] = FTCWater();
        }

        // Valid distant oasis cluster across the ford at (250, 515) -> [245..254, 510..519] (distance 135 > 85 & > 96).
        PaintOasisPatch(tiles, 245, 510, 10, 90);

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FTCKey(px, py), out v) ? v : FTCDrySand();
        };

        StallTestOrderSink sink;
        var saltCap = CreateFTCCaptain("The Salt Widow", keep, enemy, read, null, out sink);
        int x, y;
        string why;
        var orchardPlan = new Plan("orchard", 10, 68);
        RequireFTC(saltCap.FindFrontierFarmSite(orchardPlan, 2000, own, world, out x, out y, out why) &&
            x == 250 && y == 515 && why.Contains("radius 135"),
            "Salt Widow must reject mineral/wall/moat/island oasis and widen across ford to (250,515), got " + x + "," + y + " (" + why + ")");

        var wheatPlan = new Plan("wheat", 8, 85);
        RequireFTC(saltCap.FindFrontierFarmSite(wheatPlan, 2000, own, world, out x, out y, out why) &&
            x >= 249 && x <= 250 && y >= 514 && y <= 515,
            "WheatFarm must widen across ford into distant oasis [245..254, 510..519], got " + x + "," + y);

        // Close the ford: distant cluster becomes unreachable and MUST be rejected cleanly!
        for (int fx = 155; fx <= 158; fx++) {
            tiles[FTCKey(fx, 480)] = FTCWater();
            tiles[FTCKey(fx, 481)] = FTCWater();
        }
        RequireFTC(!saltCap.FindFrontierFarmSite(orchardPlan, 2000, own, world, out x, out y, out why),
            "closing the river ford must reject the distant oasis because reciprocal haul access is severed");
        // Reopen the ford.
        for (int fx = 155; fx <= 158; fx++) {
            tiles.Remove(FTCKey(fx, 480));
            tiles.Remove(FTCKey(fx, 481));
        }

        // Copper Rider FindCopperOrchardSite must also widen past plan.Radius and honor farm refusal blacklist.
        StallTestOrderSink copperSink;
        var copperCap = CreateFTCCaptain("The Copper Rider", keep, enemy, read, null, out copperSink);
        RequireFTC(copperCap.FindCopperOrchardSite(orchardPlan, 2000, own, world, out x, out y, out why) &&
            x == 250 && y == 515,
            "FindCopperOrchardSite must widen past plan.Radius=68 across the ford to (250,515), got " + x + "," + y);
        copperCap.RecordFarmSiteRefusal(Orchard, 250, 515, 2000);
        copperCap.RecordFarmSiteRefusal(Orchard, 250, 515, 3400);
        RequireFTC(!copperCap.FindCopperOrchardSite(orchardPlan, 50000, own, world, out x, out y, out why),
            "FindCopperOrchardSite must exclude permanently blacklisted (250,515)");

        // FrontierBuildPlans must widen its farmland survey beyond [-96..96] to detect the oasis at distance 135.
        var distantOnlyTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintOasisPatch(distantOnlyTiles, 242, 508, 16, 90);
        Func<int, int, E.LogicDebugInfo> distantRead = (px, py) => {
            E.LogicDebugInfo v;
            return distantOnlyTiles.TryGetValue(FTCKey(px, py), out v) ? v : FTCDrySand();
        };
        StallTestOrderSink planSink;
        var planCap = CreateFTCCaptain("The Salt Widow", keep, enemy, distantRead, null, out planSink);
        var builtPlans = planCap.FrontierBuildPlans();
        RequireFTC(planCap.frontierFarmland >= 8 &&
            builtPlans.Any(p => p.Type == Orchard && p.Goal > 0) &&
            builtPlans.Any(p => p.Type == WheatFarm && p.Goal > 0),
            "FrontierBuildPlans must widen farmland survey past 96 tiles to detect distant oasis (found " + planCap.frontierFarmland + ")");
    }

    private static void CheckOpenDesertWoodcutterStallGates()
    {
        // Reproduce Wide_Open_Plain 0m-peace Copper Rider 54-wood stall:
        // Woodcutter #1 is staffed, delivered 54 wood earlier, then stalled (local palm grove gone),
        // leaving Copper with 12 wood (< 40 CopperTimberFloor) and peaceMinutes == 0 (!protectedWindow).
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        StallTestOrderSink sink;
        var cap = CreateFTCCaptain("The Copper Rider", keep, enemy, (x, y) => FTCDrySand(), null, out sink);
        cap.SetPeaceMinutes(0);
        cap.counts[Stockpile] = 4;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Woodcutter] = 1;
        cap.counts[Orchard] = 2;

        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 2, 2);
        cap.timberOutput.Observe(4000, 0, true);
        cap.timberOutput.Observe(6000, 54, true); // delivered 54 wood, then stalled by 12000
        cap.foodOutput.Observe(4000, 100, true);
        cap.foodOutput.Observe(11500, 200, true);

        var hud = new E.PlayStateReturnData {
            game_time = 12000, gold = 800, total_food = 120, population = 32, housing_cap = 40,
            peasants_available_for_troops = 14
        };
        hud.resources[GoodWood] = 12;

        var woodPlan = new Plan("woodcutter", 12, 43);
        RequireFTC(cap.timberOutput.Stalled(hud.game_time), "precondition: timber output must be stalled at 12000");
        RequireFTC(cap.EstateBuildReady(woodPlan, &hud),
            "stalled Woodcutter #1 after 54-wood delivery must not freeze Woodcutter #2 recovery in EstateBuildReady");
        RequireFTC(cap.CopperTimberBuildAllowed(woodPlan, &hud),
            "0m-peace stalled Copper below 40 wood must allow spending 3 wood on Woodcutter recovery");
        RequireFTC(OpeningTimberStartupBuildAllowed(Woodcutter, 3, 1, 0, 3, 1, false, true, 12, 120, 4),
            "stalled timber startup allowance must permit recovery woodcutters beyond 3 huts (< 6)");

        // Negative controls: preserve protected-window reserve (clock >= peaceEndClock - 6000) and >= 40 wood floor contracts.
        cap.SetPeaceMinutes(5);
        hud.game_time = 10000;
        RequireFTC(cap.CopperTimberProtected(hud.game_time), "precondition: game_time=10000 is inside 5m peace protectedWindow");
        RequireFTC(!cap.CopperTimberBuildAllowed(woodPlan, &hud),
            "Copper protected opening window must still block extra woodcutters below 40 wood");
        cap.SetPeaceMinutes(0);
        hud.game_time = 12000;
        hud.resources[GoodWood] = 42;
        RequireFTC(!cap.CopperTimberBuildAllowed(woodPlan, &hud),
            "CopperTimberBuildAllowed must preserve the 40-wood reserve floor at wood=42 when woodcutters >= 1");
    }

    private static void CheckOpenDesertWoodcutterWideScanAndBlacklist()
    {
        // Reproduce Wide_Open_Plain sparse distant palms:
        // - Zero trees within old radius 53/70 (other than an unreachable moat-isolated tree at (200, 130))
        // - Enemy-side tree at (460, 200) must be ignored (!WithinKeepEstate)
        // - Single sparse palm at EVEN coordinate (312, 200) (distance 112, skipped by odd-aligned stride-2)
        //   must be found via widened radius 125 + stride-1 fallback, with refusal cooldown & blacklist.
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var door = new Building { Id = 3, Owner = 1, Type = 73, X = 203, Y = 207 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 200 };
        var stockpile = new Building { Id = 11, Owner = 1, Type = Stockpile, X = 210, Y = 205 };
        var own = new List<Building> { keep, door, stockpile };
        var world = new List<Building>(own) { enemy };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(tiles, keep, door);
        PaintStructure(tiles, stockpile, 5);

        // Unreachable local tree at (200, 130) inside an impassable water box [188..212, 118..142].
        tiles[FTCKey(200, 130)] = FTCTree(10);
        for (int rx = 188; rx <= 212; rx++) {
            tiles[FTCKey(rx, 118)] = FTCWater();
            tiles[FTCKey(rx, 142)] = FTCWater();
        }
        for (int ry = 118; ry <= 142; ry++) {
            tiles[FTCKey(188, ry)] = FTCWater();
            tiles[FTCKey(212, ry)] = FTCWater();
        }
        // Enemy-side tree (closer to enemy keep at 600,200 than home keep at 200,200).
        tiles[FTCKey(460, 200)] = FTCTree(11);
        // Single sparse open-desert palm at even coord (312, 200) (distance 112 > old 53/70 cap).
        tiles[FTCKey(312, 200)] = FTCTree(12);

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FTCKey(px, py), out v) ? v : FTCDrySand();
        };

        StallTestOrderSink sink;
        var cap = CreateFTCCaptain("The Copper Rider", keep, enemy, read, null, out sink);
        cap.SetPeaceMinutes(0);
        cap.counts[Stockpile] = 4;
        var hud = new E.PlayStateReturnData {
            game_time = 6000, gold = 500, total_food = 100, population = 24, housing_cap = 32,
            peasants_available_for_troops = 8
        };
        hud.resources[GoodWood] = 12;
        var woodPlan = new Plan("woodcutter", 12, 43);

        int wx1, wy1, wx2, wy2;
        string why;
        RequireFTC(cap.FindFrontierWoodcutterSite(woodPlan, 6000, hud.game_time, own, world, out wx1, out wy1, out why) &&
            SupportDistance(wx1, wy1, 312, 200) <= 9 && why.Contains("radius 125"),
            "FindFrontierWoodcutterSite must skip unreachable/enemy trees and widen via stride-1 to sparse palm (312,200), got " + wx1 + "," + wy1 + " (" + why + ")");
        RequireFTC(cap.estateTimberTrees != null && cap.estateTimberTrees.Count > 0,
            "successful wide woodcutter search must populate estateTimberTrees");

        // 1st native -1 refusal at (wx1, wy1) cools down that site and moves immediately to another offset (wx2, wy2).
        sink.NextMapStatus = -1;
        RequireFTC(cap.TryFrontierSettlementBuild(woodPlan, 6000, &hud, own, null, wx1, wy1, why),
            "submit Woodcutter with raw -1 response");
        RequireFTC(cap.settlementRequests.ContainsKey(Woodcutter) && cap.settlementRequests[Woodcutter].WoodcutterSite,
            "Woodcutter raw -1 must remain tracked in settlementRequests");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(6080, &hud, null, own);
        RequireFTC(cap.IsWoodcutterSiteRejected(wx1, wy1, hud.game_time) &&
            !cap.IsWoodcutterSiteBlacklisted(wx1, wy1),
            "1st Woodcutter refusal must cool down without immediate permanent blacklist");
        RequireFTC(cap.FindFrontierWoodcutterSite(woodPlan, 6100, hud.game_time, own, world, out wx2, out wy2, out why) &&
            (wx2 != wx1 || wy2 != wy1) && SupportDistance(wx2, wy2, 312, 200) <= 9,
            "cooled-down Woodcutter site must fall back immediately to a different clear offset near (312,200)");

        // 2nd refusal after cooldown permanently blacklists (wx1, wy1).
        hud.game_time += WoodcutterSiteBaseCooldown + 1;
        RequireFTC(cap.TryFrontierSettlementBuild(woodPlan, 7400, &hud, own, null, wx1, wy1, why),
            "second Woodcutter refusal submission at (wx1,wy1)");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(7480, &hud, null, own);
        RequireFTC(cap.IsWoodcutterSiteBlacklisted(wx1, wy1) &&
            cap.IsWoodcutterSiteRejected(wx1, wy1, hud.game_time + 50000),
            "2nd Woodcutter refusal must permanently blacklist the coordinate");

        // Confirmed readback clears prior single refusal on (wx2, wy2).
        cap.RecordWoodcutterSiteRefusal(wx2, wy2, hud.game_time);
        hud.game_time += WoodcutterSiteBaseCooldown + 1;
        sink.NextMapStatus = 0;
        RequireFTC(cap.TryFrontierSettlementBuild(woodPlan, 8800, &hud, own, null, wx2, wy2, why),
            "submit Woodcutter at (wx2,wy2)");
        var builtHut = new Building { Id = 60, Serial = 9003, Owner = 1, Type = Woodcutter, X = wx2 - 1, Y = wy2 - 1 };
        hud.game_time += 20;
        cap.SurveyFrontierSettlement(8820, &hud, null, new List<Building>(own) { builtHut });
        RequireFTC(!cap.IsWoodcutterSiteRejected(wx2, wy2, hud.game_time) && !cap.IsWoodcutterSiteBlacklisted(wx2, wy2),
            "confirmed Woodcutter readback must clear refusal state");

        // If the only remaining tree is unreachable, FindFrontierWoodcutterSite must return false AND
        // leave estateTimberTrees empty so TryTimberImport fallback is not starved.
        tiles.Remove(FTCKey(312, 200));
        RequireFTC(!cap.FindFrontierWoodcutterSite(woodPlan, 9000, hud.game_time, own, world, out wx1, out wy1, out why) &&
            cap.estateTimberTrees != null && cap.estateTimberTrees.Count == 0,
            "when only unreachable/enemy trees remain, FindFrontierWoodcutterSite must clear estateTimberTrees for TryTimberImport fallback");
    }

    private static TeamEnclosure BuildTestTier1Enclosure(Building keep, int radius, int northGateX, int eastGateY,
        out TeamEnclosure.Site northGateSite, out TeamEnclosure.Site eastGateSite)
    {
        int l = keep.X - radius, r = keep.X + radius, t = keep.Y - radius, b = keep.Y + radius;
        var sites = new List<TeamEnclosure.Site>();
        northGateSite = new TeamEnclosure.Site { X = northGateX, Y = t, Mapper = GateNorthSouthMapper };
        eastGateSite = new TeamEnclosure.Site { X = r, Y = eastGateY, Mapper = GateEastWestMapper };
        sites.Add(northGateSite);
        sites.Add(eastGateSite);
        for (int x = l; x <= r; x++) {
            if (Math.Abs(x - northGateX) > 2) sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = WallMapper });
            sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = WallMapper });
        }
        for (int y = t + 1; y < b; y++) {
            sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = WallMapper });
            if (Math.Abs(y - eastGateY) > 2) sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = WallMapper });
        }
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(l); bw.Write(r); bw.Write(t); bw.Write(b);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(keep.Owner); bw.Write(keep.X); bw.Write(keep.Y);
                bw.Write(sites.Count);
                foreach (var s in sites) {
                    bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                    bw.Write(0); bw.Write(0);
                    bw.Write(false); bw.Write(false);
                    bw.Write(-1);
                }
                bw.Write(0);
                bw.Flush();
            }
            return TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { keep });
        }
    }

    private static void PaintTestGate(Dictionary<int, E.LogicDebugInfo> tiles, TeamEnclosure.Site gs, Building gb,
        bool open, bool wrongAxis = false, int height = 8)
    {
        bool ew = gs.Mapper == GateEastWestMapper;
        bool linkEw = wrongAxis ? !ew : ew;
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++) {
                bool passage = linkEw ? dy == 0 : dx == 0;
                tiles[FTCKey(gs.X + dx, gs.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = gb.Id, path_connection_layer = 1,
                    path_linkage_layer = (open && passage) ? (linkEw ? (4 | 64) : (1 | 16)) : 0,
                    height_layer = height + 90, default_height_layer = height, wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
    }

    private static void CheckOpenDesertTier1CurtainCompletion()
    {
        // Reproduce Wide_Open_Plain 0m-peace 25-unbuilt-curtain stall while holding 101 stone:
        // (1) Tier 1 has 2 standing aligned gates: Gate #1 closed in closedWorkerGates, Gate #2 natively
        //     auto-locked under combat (!peaceActive). All 25 remaining walls must build, including on
        //     non-60-multiple ticks once nextCurtainBuild is reached.
        // (2) Negative controls: genuinely unbuilt sole Tier 1 gate and misoriented standing gate still block;
        //     6x-failed redundant secondary gate frees walls outside its 5x5 footprint while keeping <=3 protected.
        // (3) Contested/obstructed observed breach prioritizes repair twice, then falls through pass 1 to finish
        //     sealing the remaining unbuilt curtain walls instead of freezing at 251/290.
        // (4) BypassCurtain failure on Tries >= 4 wall site backs off and continues cleanly to untried walls.
        const int H = 8;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        int northGateX = keep.X + 3, eastGateY = keep.Y + 3;
        TeamEnclosure.Site northGateSite, eastGateSite;
        var tier1 = BuildTestTier1Enclosure(keep, 24, northGateX, eastGateY, out northGateSite, out eastGateSite);

        var g1 = new Building { Id = 201, Owner = 1, Type = InnerGate, X = northGateSite.X - 2, Y = northGateSite.Y - 2 };
        var g2 = new Building { Id = 202, Owner = 1, Type = InnerGate, X = eastGateSite.X - 2, Y = eastGateSite.Y - 2 };
        var buildings = new List<Building> { keep, enemy, g1, g2 };
        PaintTestGate(tiles, northGateSite, g1, false); // closed defensively
        PaintTestGate(tiles, eastGateSite, g2, false);  // natively auto-locked under combat

        var wallSites = tier1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).ToList();
        for (int i = 0; i < wallSites.Count - 25; i++)
            tiles[FTCKey(wallSites[i].X, wallSites[i].Y)] = FTCWall(H, 1);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FTCKey(x, y), out v) ? v : FTCDrySand(H);
        };

        StallTestOrderSink sink;
        var cap = CreateFTCCaptain("The Copper Rider", keep, enemy, read, tier1, out sink);
        cap.SetPeaceMinutes(0);
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.curtain = tier1.Sites.Select(LocalSite).ToList();
        cap.closedWorkerGates[g1.Id] = new ClosedWorkerGate { X = g1.X, Y = g1.Y, LastDanger = 10000 };

        var hud = new E.PlayStateReturnData { game_time = 10000, gold = 500, total_food = 80, population = 32 };
        hud.resources[GoodStone] = 101;
        var own = buildings.Where(x => x.Owner == 1).ToList();

        RequireFTC(cap.BuildCurtain(10020, &hud, own, buildings, false) && cap.drawing != null && cap.drawing.Mapper == WallMapper,
            "Tier 1 with 101 stone and standing aligned defensively closed gates must still build the 25 unbuilt curtain wall tiles");

        // Non-60-multiple tick scheduling: after finishing draw (drawing=null), tick 10085 >= nextCurtainBuild(10080) must run.
        cap.drawing = null;
        RequireFTC(cap.BuildCurtain(10085, &hud, own, buildings, false) && cap.drawing != null && cap.drawing.Mapper == WallMapper,
            "BuildCurtain must run on non-60-multiple ticks once tick >= nextCurtainBuild");
        cap.drawing = null;

        // Negative control 1: genuinely unbuilt Tier 1 gates must STILL hold back curtain walls.
        var noGateBuildings = new List<Building> { keep, enemy };
        var sampleUnbuiltWall = cap.curtain.Last(s => s.Mapper == WallMapper && !s.TowerAccess &&
            SupportDistance(s.X, s.Y, northGateSite.X, northGateSite.Y) > 5 &&
            SupportDistance(s.X, s.Y, eastGateSite.X, eastGateSite.Y) > 5);
        RequireFTC(cap.CurtainWallBlockedByUnbuiltGate(sampleUnbuiltWall, noGateBuildings, false),
            "unbuilt Tier 1 gates must still block sealing curtain walls");

        // Negative control 2: misoriented standing Tier 1 gate (open passage links perpendicular to planned axis) must still block!
        PaintTestGate(tiles, northGateSite, g1, true, wrongAxis: true);
        PaintTestGate(tiles, eastGateSite, g2, true, wrongAxis: false);
        cap.closedWorkerGates.Clear();
        RequireFTC(!cap.GateFootprintAligned(northGateSite.X, northGateSite.Y, northGateSite.Mapper, g1.Id),
            "misoriented standing gate with perpendicular passage links must fail GateFootprintAligned");
        RequireFTC(cap.CurtainWallBlockedByUnbuiltGate(sampleUnbuiltWall, buildings, false),
            "misoriented standing Tier 1 gate must still block curtain walls");

        // Negative control 3: 6x-failed redundant secondary Tier 1 gate allows walls outside 5x5 while protecting <=3.
        PaintTestGate(tiles, northGateSite, g1, true, wrongAxis: false);
        var oneGateBuildings = new List<Building> { keep, enemy, g1 };
        var failedEastGate = cap.curtain.First(s => IsStoneGateMapper(s.Mapper) && s.X == eastGateSite.X && s.Y == eastGateSite.Y);
        failedEastGate.Tries = 6;
        var nearEastGateWall = cap.curtain.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            SupportDistance(s.X, s.Y, eastGateSite.X, eastGateSite.Y) == 3);
        RequireFTC(cap.CurtainWallBlockedByUnbuiltGate(nearEastGateWall, oneGateBuildings, false),
            "walls within 5x5 footprint (<=3) of a failed secondary gate must remain protected");
        RequireFTC(!cap.CurtainWallBlockedByUnbuiltGate(sampleUnbuiltWall, oneGateBuildings, false),
            "walls outside a 6x-failed redundant secondary gate must build when another working Tier 1 gate stands");
        failedEastGate.Tries = 0;

        // Restore both standing gates defensively closed for contested breach & bypass-failure checks.
        PaintTestGate(tiles, northGateSite, g1, false);
        PaintTestGate(tiles, eastGateSite, g2, false);
        cap.closedWorkerGates[g1.Id] = new ClosedWorkerGate { X = g1.X, Y = g1.Y, LastDanger = 10200 };

        // Contested observed breach fallthrough:
        // Mark an observed standing wall site as breached while 25 unbuilt walls wait with 101 stone.
        var breachSite = cap.curtain.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            StandingWall(read(s.X, s.Y)));
        cap.ObserveLayerSite(breachSite);
        tiles.Remove(FTCKey(breachSite.X, breachSite.Y)); // wall breached!
        breachSite.Confirmed = false;
        breachSite.Tries = 0;
        breachSite.Next = 0;
        cap.nextCurtainBuild = 0;
        RequireFTC(cap.HasObservedLayerBreach(buildings), "precondition: breachSite must register as observed breach");

        // Attempts #1 and #2 prioritize the observed breach.
        RequireFTC(cap.BuildCurtain(10200, &hud, own, buildings, false) && cap.drawing == breachSite,
            "attempt #1 must prioritize repairing the observed breach");
        cap.drawing = null;
        RequireFTC(cap.BuildCurtain(10260, &hud, own, buildings, false) && cap.drawing == breachSite && breachSite.Tries == 2,
            "attempt #2 (Tries < 2) must retry the observed breach");
        cap.drawing = null;

        // While breachSite is cooling down after 2 failed repairs (Next = 10260 + 240 = 10500),
        // pass 1 (sealingFallback) must fall through and build one of the remaining 25 unbuilt curtain walls!
        RequireFTC(cap.BuildCurtain(10320, &hud, own, buildings, false) &&
            cap.drawing != null && cap.drawing != breachSite && cap.drawing.Mapper == WallMapper,
            "cooling-down contested breach must fall through via sealingFallback to build remaining unbuilt curtain walls");
        cap.drawing = null;

        // Physically obstructed breach (structure_layer != 0, bypass cooling down) must fall through immediately on pass 1!
        breachSite.Tries = 0;
        breachSite.Next = 0;
        cap.nextBypass = 10500;
        tiles[FTCKey(breachSite.X, breachSite.Y)] = new E.LogicDebugInfo {
            structure_layer = 999, path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = H, default_height_layer = H, logic_layer = 0x8000
        };
        RequireFTC(cap.BuildCurtain(10380, &hud, own, buildings, false) &&
            cap.drawing != null && cap.drawing != breachSite && cap.drawing.Mapper == WallMapper,
            "physically obstructed breach must fall through immediately to build remaining unbuilt curtain walls");
        cap.drawing = null;
        // Restore breach tile so breach mode clears for the BypassCurtain failure test.
        tiles[FTCKey(breachSite.X, breachSite.Y)] = FTCWall(H, 1);

        // BypassCurtain failure on Tries >= 4 wall site + ThenBy(s => s.Tries) ordering:
        var remainingUnbuilt = cap.curtain.Where(s => s.Mapper == WallMapper && !s.TowerAccess && !StandingWall(read(s.X, s.Y))).ToList();
        RequireFTC(remainingUnbuilt.Count >= 2, "precondition: at least 2 unbuilt curtain walls remain");
        var stuckWall = remainingUnbuilt[0];
        var freshWall = remainingUnbuilt.Last(u => SupportDistance(u.X, u.Y, stuckWall.X, stuckWall.Y) > 12);
        foreach (var u in remainingUnbuilt) { u.Tries = 5; u.Next = 0; }
        stuckWall.Tries = 4;
        freshWall.Tries = 0;
        var orderedUnbuilt = cap.FrontierCurtainWork(own, 0, true, false)
            .Where(s => s.Mapper == WallMapper && !s.TowerAccess && !StandingWall(read(s.X, s.Y))).ToList();
        RequireFTC(orderedUnbuilt[0] == freshWall,
            "FrontierCurtainWork must prioritize untried (Tries==0) curtain walls ahead of retried (Tries>=4) sites");

        // Now mark freshWall Tries=5 so stuckWall (Tries=4) is visited first; surround stuckWall with
        // an un-bypassable non-natural obstruction (structure_layer=888) so BypassCurtain returns false,
        // and verify BuildCurtain backs off stuckWall and advances to another unbuilt wall in the same tick!
        freshWall.Tries = 5;
        var blockedTile = new E.LogicDebugInfo {
            structure_layer = 888, path_connection_layer = 1, path_linkage_layer = 0,
            height_layer = H, default_height_layer = H, logic_layer = 0x8000
        };
        for (int dx = -19; dx <= 19; dx++)
            for (int dy = -19; dy <= 19; dy++) {
                if (dx == 0 && dy == 0) continue;
                int px = stuckWall.X + dx, py = stuckWall.Y + dy;
                if (SupportDistance(px, py, freshWall.X, freshWall.Y) <= 2) continue;
                E.LogicDebugInfo cur;
                if (tiles.TryGetValue(FTCKey(px, py), out cur) && (StandingWall(cur) || cur.structure_layer != 0)) continue;
                tiles[FTCKey(px, py)] = blockedTile;
            }
        RequireFTC(!cap.BypassCurtain(stuckWall.X, stuckWall.Y, buildings),
            "precondition: BypassCurtain must return false around the heavily obstructed stuckWall");
        cap.nextBypass = 0;
        cap.nextCurtainBuild = 0;
        RequireFTC(cap.BuildCurtain(10600, &hud, own, buildings, false) &&
            cap.drawing != null && cap.drawing != stuckWall && stuckWall.Tries == 5 && stuckWall.Next >= 10600 + 1200,
            "failed BypassCurtain on Tries>=4 wall site must back off stuckWall and advance cleanly to another unbuilt wall in the same tick");

        // After stuckWall's cooldown expires (Tries == 5, odd, clear tile), it must still receive a draw retry
        // rather than deadlocking permanently when BypassCurtain cannot detour around it.
        cap.drawing = null;
        foreach (var u in remainingUnbuilt) if (u != stuckWall) u.Next = 20000;
        RequireFTC(cap.BuildCurtain(stuckWall.Next, &hud, own, buildings, false) &&
            cap.drawing == stuckWall && stuckWall.Tries == 6,
            "un-bypassable clear wall site must still receive interleaved draw retries after cooldown instead of deadlocking forever");
    }
}
