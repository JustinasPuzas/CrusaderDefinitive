using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class FrontierFearReligionChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: FrontierFearReligionChecks (Fear3WaySwitch+CombatNeutralize, SafeProtectedCivicPlacement, Manhattan40Religion+PermanentFallback).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckFrontierFearAndReligionAll(); }
}

public sealed unsafe partial class Captain
{
    private sealed class FearReligionOrderSink : INativeOrderSink
    {
        public struct MapCall
        {
            public int Mapper, X, Y, MouseState;
        }

        public readonly List<MapCall> Placed = new List<MapCall>();
        public readonly List<MapCall> Deleted = new List<MapCall>();
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();

        public void Clear()
        {
            Placed.Clear();
            Deleted.Clear();
            Bought.Clear();
        }

        public int GameAction(int action, int structureId, int value, int value2)
        {
            if ((Enums.GameActionCommand)action == Enums.GameActionCommand.BuyGoods)
                Bought.Add((Enums.Goods)value);
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            if (mouseState == 1)
            {
                var call = new MapCall { Mapper = mapper, X = x, Y = y, MouseState = mouseState };
                if (mapper == (int)Enums.eMappers.MAPPER_DELETE) Deleted.Add(call);
                else Placed.Add(call);
            }
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }
    }

    private static void RequireFR(bool condition, string message)
    {
        if (!condition) throw new Exception("FrontierFearReligion check failed: " + message);
    }

    private static E.LogicDebugInfo FRFlatGround(byte height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            default_height_layer = height,
            height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static int FRCell(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static void PaintFRStructure(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int width, byte height = 8)
    {
        for (int dx = 0; dx < width; dx++)
            for (int dy = 0; dy < width; dy++)
            {
                var t = FRFlatGround(height);
                t.structure_layer = (ushort)b.Id;
                t.path_connection_layer = 0;
                t.path_linkage_layer = 0;
                tiles[FRCell(b.X + dx, b.Y + dy)] = t;
            }
    }

    private static void PaintFRKeepAndDoors(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, byte height = 8)
    {
        buildings.Add(keep);
        PaintFRStructure(tiles, keep, 7, height);
    }

    private static Captain CreateFRCaptain(string lord, Building keep, Building foeKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure innerLayer, out FearReligionOrderSink sink)
    {
        sink = new FearReligionOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, value) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, value);
        };
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("alliedLords", new HashSet<int>());
        set("events", new List<object>());
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("pendingTrades", new List<ReplayTrade>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("ownMix", new int[5]);
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
        set("castleApproach", new Dictionary<uint, int>());
        set("castleRejectedPosts", new Dictionary<int, int>());
        set("castleFlank", new HashSet<uint>());
        set("castlePosting", new HashSet<uint>());
        set("breachParty", new HashSet<uint>());
        set("reliefParty", new HashSet<uint>());
        set("reliefHomeGuard", new HashSet<uint>());
        set("resourcePatrol", new HashSet<uint>());
        set("closeVolleyUntil", new Dictionary<uint, int>());
        set("closeVolleyTargets", new Dictionary<uint, int>());
        set("formationPosts", new Dictionary<uint, FormationPost>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("castleServiceChanges", new List<object>());
        set("castleLayerChanges", new List<object>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("castleTerrain", read);
        set("siegeTerrain", read);
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", new[] { 1 });
        set("home", keep);
        set("enemy", foeKeep);
        set("shared", innerLayer);
        set("curtain", new List<Site>());
        set("ringStage", innerLayer != null ? 1 : 0);
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        cap.SetPeaceMinutes(30);
        return cap;
    }

    private static void MarkFRCoreReady(Captain cap, int clock)
    {
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(Math.Max(100, clock - 600), 10, true);
        cap.timberOutput.Observe(Math.Max(200, clock - 100), 40, true);
        cap.foodOutput.Observe(Math.Max(100, clock - 600), 10, true);
        cap.foodOutput.Observe(Math.Max(200, clock - 100), 40, true);
    }

    internal static void CheckFrontierFearAndReligionAll()
    {
        CheckFear3WayPostureSwitchAndCombatNeutralization();
        CheckSafeProtectedFearAndReligionPlacement();
        CheckManhattan40ReligionReachAndPermanentFallbacks();
    }

    // ---------------------------------------------------------------------------------------------
    // 1. 3-Way Dynamic Fear Switching (-5 Boom -> 0 Neutralize on Threat/Peace-End -> +5 Pure-Tax/Combat)
    // ---------------------------------------------------------------------------------------------
    private static void CheckFear3WayPostureSwitchAndCombatNeutralization()
    {
        // Catalog & mapper cost alignment: 40g Bad (cesspit), 20g Good (dancingbear), 250/500/1000 Religion.
        var cessOpt = BuildOption.Find("cesspit");
        var bearOpt = BuildOption.Find("dancingbear");
        var chapelOpt = BuildOption.Find("chapel");
        var churchOpt = BuildOption.Find("church");
        var cathOpt = BuildOption.Find("cathedral");
        RequireFR(cessOpt != null && cessOpt.Mapper == Enums.eMappers.MAPPER_CESS_PIT1 && cessOpt.Structure == Enums.eStructs.STRUCT_CESS_PIT &&
            MapperGoldCost(cessOpt.Mapper) == EconomyPolicy.BadThingGoldCost,
            "cesspit must map to cost-optimal 40g Bad Thing (MAPPER_CESS_PIT1 -> STRUCT_CESS_PIT)");
        RequireFR(bearOpt != null && bearOpt.Mapper == Enums.eMappers.MAPPER_DANCING_BEAR && bearOpt.Structure == Enums.eStructs.STRUCT_DANCING_BEAR &&
            MapperGoldCost(bearOpt.Mapper) == EconomyPolicy.GoodThingGoldCost,
            "dancingbear must map to cost-optimal 20g Good Thing (MAPPER_DANCING_BEAR -> STRUCT_DANCING_BEAR)");
        RequireFR(chapelOpt != null && (int)chapelOpt.Structure == 36 && MapperGoldCost(chapelOpt.Mapper) == 250 &&
            churchOpt != null && (int)churchOpt.Structure == 37 && MapperGoldCost(churchOpt.Mapper) == 500 &&
            cathOpt != null && (int)cathOpt.Structure == 38 && MapperGoldCost(cathOpt.Mapper) == 1000,
            "chapel (36/250g), church (37/500g), and cathedral (38/1000g) must match DE 2.8.2 constants");

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        PaintFRKeepAndDoors(tiles, buildings, keep);
        buildings.Add(foeKeep);
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FRCell(px, py), out v) ? v : FRFlatGround();
        };

        FearReligionOrderSink sink;
        var cap = CreateFRCaptain("The Bellfounder", keep, foeKeep, read, null, out sink);
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4;
        cap.counts[WheatFarm] = 2;
        cap.counts[Mill] = 1;
        cap.counts[Bakery] = 6;
        cap.counts[IronMine] = 3;
        cap.counts[Fletcher] = 3;
        cap.counts[Inn] = 2;
        MarkFRCoreReady(cap, 2400);

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2400;
        hud.population = 100; // needed = 100 // 16 + 1 = 7
        hud.housing_cap = 112;
        hud.popularity = 100;
        hud.gold = 1800;
        hud.total_food = 100;
        hud.rationing = 2;
        hud.tax_rate = 7;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 0; // nonTax25 = 0 - (-200) = +200 (Inns +8!)
        hud.fearFactor_popularity = 0;
        hud.fear_factor = 0;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodBread] = 100;

        // 1a. Supplied industrial Peace Boom -> selects EconomyBoom (-5) and places 40g Cess Pits scaled to P//16+1 = 7.
        cap.peaceActive = true;
        cap.peaceEndClock = 2400 + 15 * EconomyPolicy.TicksPerMonth; // 15.0m remaining
        var own = buildings.Where(b => b.Owner == 1).ToList();
        int nextId = 50;
        uint nextSerial = 500;
        int tick = 2400;
        for (int step = 0; step < 9; step++)
        {
            hud.game_time = tick;
            bool acted = cap.ManageFrontierFearPosture(tick, &hud, own, buildings, null);
            if (step < 7)
            {
                RequireFR(acted && sink.Placed.Count == step + 1 &&
                    sink.Placed[step].Mapper == (int)Enums.eMappers.MAPPER_CESS_PIT1,
                    "Industrial peace boom step " + step + " must place 40g MAPPER_CESS_PIT1 (got posture=" + cap.frontierFearDecision.Posture + ")");
                // Simulate native confirmation of the new Cess Pit.
                var call = sink.Placed[step];
                var placed = new Building { Id = nextId++, Serial = nextSerial++, Owner = 1, Type = CessPit, X = call.X, Y = call.Y };
                buildings.Add(placed);
                own.Add(placed);
                PaintFRStructure(tiles, placed, 2);
                cap.settlementRequests.Remove(CessPit);
                hud.bad_things = own.Count(b => b.Type == CessPit);
                hud.gold -= 40;
            }
            else
            {
                RequireFR(!acted && sink.Placed.Count == 7,
                    "Fear controller must stop building Bad Things once (P//16+1)=7 stand (placed=" + sink.Placed.Count + ")");
            }
            tick += 100;
        }
        RequireFR(cap.frontierFearDecision.Posture == FearPosture.EconomyBoom &&
            own.Count(b => b.Type == CessPit) == 7,
            "Industrial Peace Boom must reach exact 7 Cess Pits for P=100");

        // OperatingCashReserve guard when P grows to 112 (needed=8): gold=239 (< 200+40) blocks, gold=240 unlocks!
        hud.population = 112;
        hud.fear_factor = -4;
        hud.gold = 239;
        hud.game_time = tick;
        sink.Clear();
        RequireFR(!cap.ManageFrontierFearPosture(tick, &hud, own, buildings, null) && sink.Placed.Count == 0,
            "Fear Bad build (40g) must be blocked at gold=239 (< 200 OperatingCashReserve + 40)");
        hud.gold = 240;
        RequireFR(cap.ManageFrontierFearPosture(tick, &hud, own, buildings, null) && sink.Placed.Count == 1 &&
            sink.Placed[0].Mapper == (int)Enums.eMappers.MAPPER_CESS_PIT1,
            "Fear Bad build (40g) must unlock at exact gold=240 (200 reserve + 40) when P scales to 112 (needed=8)");
        cap.settlementRequests.Remove(CessPit);

        // Verify ActiveObservedFearPosture(-5) propagates into EvaluateFrontierAleMode (200% brewery yield).
        hud.population = 100;
        hud.fear_factor = 0;
        hud.resources[GoodAle] = 3;
        cap.counts[Inn] = 4;
        cap.frontierFarmland = 0;
        cap.peaceEndClock = tick + 12 * EconomyPolicy.TicksPerMonth;
        var aleNeutral = cap.EvaluateFrontierAleMode(&hud);
        hud.fear_factor = -5;
        var aleBoom = cap.EvaluateFrontierAleMode(&hud);
        RequireFR(aleBoom.TargetBreweries < aleNeutral.TargetBreweries,
            "Observed Fear -5 must propagate into EvaluateFrontierAleMode (halving Brewery target vs Neutral)");

        // 1b. Peace-end lead-time neutralization (<= 1.0m remaining -> neutralize -5 -> 0 BEFORE war even starts!).
        sink.Clear();
        hud.gold = 200; // Even at exact cash reserve (0 spare gold!), demolition is 0g and MUST proceed!
        hud.fear_factor = -5;
        hud.fearFactor_popularity = -125;
        hud.upcoming_total_popularity = -125; // baseNonTax25 = -125 - (-200) - (-125) = +200
        cap.peaceActive = true;
        cap.peaceEndClock = tick + 600; // 0.75m <= 1.0m lead window!
        hud.game_time = tick;
        bool preWarNeutralized = cap.NeutralizeFrontierNegativeFear(tick, &hud, own, buildings);
        RequireFR(preWarNeutralized &&
            cap.frontierFearDecision.EconomyBoomForbidden &&
            cap.frontierFearDecision.NeutralizeBeforeFight &&
            cap.frontierFearDecision.Posture == FearPosture.Neutral &&
            sink.Deleted.Count == 1 &&
            sink.Placed.Count == 0,
            "PeaceRemaining <= 1.0m must immediately forbid -5 and demolish Bad Fear structure via MAPPER_DELETE at 0g cost");

        // 1c. Active frontierThreat / DefendFrontierCastle approaching army -> IMMEDIATELY neutralizes ALL Bad buildings!
        sink.Clear();
        cap.pendingFearDeletes.Clear();
        cap.peaceActive = false;
        cap.frontierActiveFearTarget = FearPosture.EconomyBoom;
        var approachingFoes = new List<Soldier> {
            new Soldier { Id = 901, Serial = 9001, Owner = 2, Type = Swordsman, X = 295, Y = 250, Health = 100, MaxHealth = 100 },
            new Soldier { Id = 902, Serial = 9002, Owner = 2, Type = Swordsman, X = 296, Y = 250, Health = 100, MaxHealth = 100 },
            new Soldier { Id = 903, Serial = 9003, Owner = 2, Type = Crossbowman, X = 297, Y = 250, Health = 100, MaxHealth = 100 }
        };
        // Even with frontierThreat == 0 (enemies at dist 45..47 > 44), DefendFrontierCastle detects incoming & neutralizes!
        cap.frontierThreat = 0;
        cap.DefendFrontierCastle(tick + 100, new List<Soldier>(), approachingFoes, buildings);
        RequireFR(cap.castleIncomingCount == 3 && sink.Deleted.Count == 1 &&
            cap.frontierActiveFearTarget == FearPosture.Neutral,
            "DefendFrontierCastle must detect approaching troops and immediately begin neutralizing Negative Fear");

        // Now raise frontierThreat = 4 and step Build ticks until every single one of the 7 distinct Bad structures is demolished!
        sink.Clear();
        cap.pendingFearDeletes.Clear();
        cap.frontierThreat = 4;
        var deletedCoords = new HashSet<int>();
        for (int i = 0; i < 7; i++)
        {
            int t = tick + 200 + i * 10;
            hud.game_time = t;
            bool del = cap.NeutralizeFrontierNegativeFear(t, &hud, own, buildings);
            RequireFR(del && sink.Deleted.Count == i + 1,
                "Threat neutralization tick " + i + " must immediately demolish next Bad Fear structure without dwell delay");
            deletedCoords.Add(FRCell(sink.Deleted[i].X, sink.Deleted[i].Y));
        }
        RequireFR(deletedCoords.Count == 7,
            "Neutralization must target all 7 distinct Bad Fear buildings before retrying any earlier one (distinct=" + deletedCoords.Count + ")");
        // Remove deleted Bad structures from world and verify zero Bad builds occur while threatened.
        foreach (var b in own.Where(x => IsBadFearStructure(x.Type)).ToList())
        {
            own.Remove(b);
            buildings.Remove(b);
        }
        hud.bad_things = 0;
        hud.fear_factor = 0;
        hud.fearFactor_popularity = 0;
        hud.gold = 2000;
        sink.Clear();
        cap.ManageFrontierFearPosture(tick + 400, &hud, own, buildings, null);
        RequireFR(sink.Placed.Count == 0 && cap.frontierFearDecision.Posture == FearPosture.Neutral,
            "Under small active threat (4 foes), Fear posture must hold Neutral (0) and never rebuild Bad Fear");

        // 1d. Raw-capped / unsupplied workshops refuse phantom -5 EconomyBoom!
        FearReligionOrderSink unsupSink;
        var unsupCap = CreateFRCaptain("The Salt Widow", keep, foeKeep, read, null, out unsupSink);
        unsupCap.counts[Market] = 0; // No Market
        unsupCap.counts[IronMine] = 0; // No Iron Mine
        unsupCap.counts[Armourer] = 4; // Unsupplied Armourers!
        var unsupHud = hud;
        unsupHud.game_time = 3000;
        unsupHud.gold = 1500;
        unsupHud.tax_popularity = -200;
        unsupHud.upcoming_total_popularity = 0; // BaseNonTaxPop25 = +200
        unsupCap.peaceActive = true;
        unsupCap.peaceEndClock = 3000 + 12 * EconomyPolicy.TicksPerMonth;
        var unsupDec = unsupCap.EvaluateFrontierFearPosture(3000, &unsupHud, new List<Building> { keep });
        RequireFR(unsupDec.Posture != FearPosture.EconomyBoom,
            "Unsupplied/raw-capped Armourers with 0 IronMines & 0 Market must NOT pick phantom EconomyBoom (-5)");

        // 1e. Pure-tax large-pop town (P=200, low industry, BaseNonTaxPop25=+75) -> CombatSurge (+5) with 20g Dancing Bears!
        FearReligionOrderSink taxSink;
        var taxCap = CreateFRCaptain("The Orchard Keeper", keep, foeKeep, read, null, out taxSink);
        taxCap.counts[Granary] = 1; taxCap.counts[Market] = 1; taxCap.counts[Stockpile] = 4;
        taxCap.counts[Woodcutter] = 1; // tiny industry
        MarkFRCoreReady(taxCap, 4000);
        taxCap.peaceActive = true;
        taxCap.peaceEndClock = 4000 + 12 * EconomyPolicy.TicksPerMonth;
        var taxHud = default(E.PlayStateReturnData);
        taxHud.game_time = 4000;
        taxHud.population = 200; // needed = 200 // 16 + 1 = 13
        taxHud.housing_cap = 208;
        taxHud.popularity = 100;
        taxHud.gold = 2000;
        taxHud.total_food = 120;
        taxHud.rationing = 2;
        taxHud.tax_rate = 4;
        taxHud.tax_popularity = -50;
        taxHud.upcoming_total_popularity = 25; // BaseNonTaxPop25 = 25 - (-50) = +75 (+3 -> +8 jumps t=4->t=7!)
        var taxOwn = new List<Building> { keep };
        var taxWorld = new List<Building> { keep, foeKeep };
        bool taxActed = taxCap.ManageFrontierFearPosture(4000, &taxHud, taxOwn, taxWorld, null);
        RequireFR(taxActed && taxCap.frontierFearDecision.Posture == FearPosture.CombatSurge &&
            taxCap.frontierFearDecision.RequiredBuildings == 13 &&
            taxCap.frontierFearDecision.CapexCombat == 260 &&
            taxSink.Placed.Count == 1 &&
            taxSink.Placed[0].Mapper == (int)Enums.eMappers.MAPPER_DANCING_BEAR,
            "Large-pop pure-tax town must pick CombatSurge (+5) and place cost-optimal 20g MAPPER_DANCING_BEAR");

        // Fallback mapper selection when primary 20g DancingBear or 40g CessPit mapper is unavailable.
        taxCap.mapperAvailable = m => m != (int)Enums.eMappers.MAPPER_DANCING_BEAR && m != (int)Enums.eMappers.MAPPER_CESS_PIT1;
        var fallbackGood = taxCap.SelectCostOptimalFearOption(FearPosture.CombatSurge);
        var fallbackBad = taxCap.SelectCostOptimalFearOption(FearPosture.EconomyBoom);
        RequireFR(fallbackGood != null && fallbackGood.Mapper == Enums.eMappers.MAPPER_MAYPOLE &&
            fallbackBad != null && fallbackBad.Mapper == Enums.eMappers.MAPPER_DUNKING_STOOL,
            "Cost-optimal Fear option must fall back cleanly to Maypole (25g) and DunkingStool (40g) if primary unavailable");

        // 1f. Decisive large-army battle: first demolishes Bad Fear (0g), then places 20g Good Fear for +25% combat power!
        FearReligionOrderSink warSink;
        var warCap = CreateFRCaptain("The Copper Rider", keep, foeKeep, read, null, out warSink);
        warCap.counts[Granary] = 1; warCap.counts[Market] = 1; warCap.counts[Stockpile] = 4;
        warCap.peaceActive = false;
        warCap.castleDefenseStarted = 5000;
        warCap.frontierThreat = 10;
        warCap.frontierRoster[Crossbowman] = 24;
        warCap.frontierRoster[Pikeman] = 12; // 36 fighters -> CombatSurgeBonusGold = 900g!
        var warBad = new Building { Id = 88, Serial = 880, Owner = 1, Type = CessPit, X = 236, Y = 236 };
        var warOwn = new List<Building> { keep, warBad };
        var warWorld = new List<Building> { keep, foeKeep, warBad };
        var warHud = default(E.PlayStateReturnData);
        warHud.game_time = 5100;
        warHud.population = 100;
        warHud.popularity = 100;
        warHud.gold = 1500;
        warHud.total_food = 100;
        warHud.tax_popularity = -200;
        warHud.upcoming_total_popularity = 0; // BaseNonTaxPop25 = +200
        warHud.bad_things = 1;
        warHud.fear_factor = -1;
        warHud.fearFactor_popularity = -25;
        bool step1 = warCap.ManageFrontierFearPosture(5100, &warHud, warOwn, warWorld, null);
        RequireFR(step1 && warCap.frontierFearDecision.Posture == FearPosture.CombatSurge &&
            warSink.Deleted.Count == 1 && warSink.Placed.Count == 0,
            "Decisive combat with standing Bad structure must demolish Bad structure first before placing Good Fear");
        warOwn.Remove(warBad);
        warWorld.Remove(warBad);
        warHud.bad_things = 0;
        warHud.fear_factor = 0;
        warHud.fearFactor_popularity = 0;
        warSink.Clear();
        bool step2 = warCap.ManageFrontierFearPosture(5200, &warHud, warOwn, warWorld, null);
        RequireFR(step2 && warSink.Placed.Count == 1 &&
            warSink.Placed[0].Mapper == (int)Enums.eMappers.MAPPER_DANCING_BEAR,
            "After clearing Bad structures in decisive battle, Fear controller must place 20g Good Fear (+5 CombatSurge)");
    }

    // ---------------------------------------------------------------------------------------------
    // 2. Safe & Protected Placement (Core Pads, Stockpile #2, Gates/Outlets, Walls, Oasis/Minerals, Blacklist)
    // ---------------------------------------------------------------------------------------------
    private static void CheckSafeProtectedFearAndReligionPlacement()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 250 }; // enemy to the East (+X)
        var stockpile = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 234, Y = 250 };
        var gate = new Building { Id = 11, Owner = 1, Type = InnerGate, X = 274, Y = 250 };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        PaintFRKeepAndDoors(tiles, buildings, keep);
        buildings.AddRange(new[] { foeKeep, stockpile, gate });
        PaintFRStructure(tiles, stockpile, 5);
        PaintFRStructure(tiles, gate, 5);

        // Paint oasis & iron ore patches inside inner courtyard to ensure Fear & Religion NEVER step on them.
        for (int x = 240; x <= 246; x++)
            for (int y = 262; y <= 268; y++)
            {
                var oasis = FRFlatGround();
                oasis.town_oasis = 1;
                tiles[FRCell(x, y)] = oasis;
            }
        for (int x = 256; x <= 262; x++)
            for (int y = 262; y <= 268; y++)
            {
                var iron = FRFlatGround();
                iron.town_iron = 1;
                tiles[FRCell(x, y)] = iron;
            }

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FRCell(px, py), out v) ? v : FRFlatGround();
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { keep }, foeKeep, buildings, read, null, 1);
        RequireFR(tier1 != null, "Precondition: TeamEnclosure.Layered tier 1 must plan on flat map");

        FearReligionOrderSink sink;
        var cap = CreateFRCaptain("The Salt Widow", keep, foeKeep, read, tier1, out sink);
        var corePads = cap.LayerSlots(tier1, buildings, 1);
        var stockReserve = cap.StockpileExpansionReserve(buildings, tier1, read);
        RequireFR(corePads.Count > 0 && stockReserve.Count > 0,
            "Precondition: InnerLayer must reserve core pads and Stockpile #2 expansion tiles");

        var cessOpt = BuildOption.Find("cesspit");
        var own = buildings.Where(b => b.Owner == 1).ToList();
        int fx, fy;
        string why;
        bool ok = cap.FindSafeFearPlacementSite(cessOpt, 3000, own, buildings, out fx, out fy, out why);
        RequireFR(ok, "FindSafeFearPlacementSite must find a clean site inside protected layout");

        // Verify ALL geometric safety invariants on the chosen Fear site!
        RequireFR(tier1.ContainsInterior(fx, fy, 3),
            "Fear site must prefer protected InnerLayer interior when clear interior room exists (got " + fx + "," + fy + ")");
        foreach (var pad in corePads)
            RequireFR(Math.Abs(pad.X - fx) >= 7 || Math.Abs(pad.Y - fy) >= 7,
                "Fear site (" + fx + "," + fy + ") must never encroach on core pad (" + pad.X + "," + pad.Y + ")");
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
            {
                int px = fx + dx, py = fy + dy;
                RequireFR(!stockReserve.Contains(FRCell(px, py)),
                    "Fear site (" + fx + "," + fy + ") must never touch Stockpile #2 reserve tile (" + px + "," + py + ")");
                RequireFR(!tier1.Reserved(px, py) && !tier1.BlocksGateOutlet(px, py, true),
                    "Fear site (" + fx + "," + fy + ") must never overlap walls, gates, or gate outlets");
            }
        RequireFR(Math.Abs(fx - (gate.X + 2)) > 6 || Math.Abs(fy - (gate.Y + 2)) > 6,
            "Fear site must stay clear of standing gatehouse approach");
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                var t = read(fx + dx, fy + dy);
                RequireFR(t.town_oasis == 0 && t.town_iron == 0 && t.town_stone_value == 0,
                    "Fear site must never cover oasis farmland or mineral deposits");
            }

        // Refusal blacklisting: 2 refusals permanently blacklist (fx, fy) and rotate cleanly to a distinct safe site!
        cap.RecordFearSiteRefusal(fx, fy, 3000);
        cap.RecordFearSiteRefusal(fx, fy, 3100);
        int fx2, fy2;
        string why2;
        bool ok2 = cap.FindSafeFearPlacementSite(cessOpt, 9000, own, buildings, out fx2, out fy2, out why2);
        RequireFR(ok2 && (fx2 != fx || fy2 != fy),
            "Twice-refused Fear site must be permanently blacklisted and rotate to a distinct safe tile");

        // Safe back-of-keep preference when no enclosure exists and enemy is to the East (+X): chooses West (-X) side!
        FearReligionOrderSink backSink;
        var backCap = CreateFRCaptain("The Salt Widow", keep, foeKeep, read, null, out backSink);
        int bx, by;
        string bwhy;
        RequireFR(backCap.FindSafeFearPlacementSite(cessOpt, 3000, own, buildings, out bx, out by, out bwhy) &&
            bx <= keep.X,
            "Without enclosure, Fear site must prefer safe back-of-keep side away from East enemy (got x=" + bx + " vs keep=" + keep.X + ")");
    }

    // ---------------------------------------------------------------------------------------------
    // 3. Manhattan <= 40 Reach-Gated Religion (Chapel 36 / Church 37 / Cathedral 38) + Permanent Fallbacks
    // ---------------------------------------------------------------------------------------------
    private static void CheckManhattan40ReligionReachAndPermanentFallbacks()
    {
        // Verify Battlefield.IsBlessableCivilian includes peasants/workers/priests and excludes military/animals/lords.
        RequireFR(Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_PEASANT) &&
            Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_BAKER) &&
            Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_FARMER_WHEAT) &&
            Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_PRIEST) &&
            Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_INNKEEPER) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_ARCHER) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_XBOWMAN) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_QUARRY_OX) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_DEER) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_COW) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_DOG) &&
            !Battlefield.IsBlessableCivilian((int)Enums.eChimps.CHIMP_TYPE_LORD),
            "Battlefield.IsBlessableCivilian classification mismatch");

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 650, Y = 650 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        PaintFRKeepAndDoors(tiles, buildings, keep);
        buildings.Add(foeKeep);
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(FRCell(px, py), out v) ? v : FRFlatGround();
        };

        FearReligionOrderSink sink;
        var cap = CreateFRCaptain("The Orchard Keeper", keep, foeKeep, read, null, out sink);
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 4;
        MarkFRCoreReady(cap, 3000);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 3000;
        hud.population = 100;
        hud.housing_cap = 112;
        hud.popularity = 100;
        hud.gold = 1200;
        hud.total_food = 100;
        hud.peasants_available_for_troops = 12;
        hud.tax_rate = 5;
        hud.tax_popularity = -100;
        hud.upcoming_total_popularity = 0; // baseNonTaxPop = (0 - (-100)) / 25 = +4!
        cap.peaceActive = true;
        cap.peaceEndClock = 3000 + 15 * EconomyPolicy.TicksPerMonth; // 15.0m >= 11m

        // 3a. Measured live civilians: 50 clustered near town (Manhattan <= 40) -> builds Chapel (36, 250g)!
        var clustered = new List<int>();
        for (int i = 0; i < 50; i++)
            clustered.Add(FRCell(keep.X + 16 + (i % 5), keep.Y + 4 + (i / 5)));
        cap.readCivilianPositions = seatId => clustered;

        ReligionColdStartDecision dec;
        int rx, ry, reach;
        string why;
        bool okChapel = cap.SelectFrontierReligionPlanAndSite(3000, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
        RequireFR(okChapel && dec.Tier == ReligionTier.Chapel && dec.ShouldBuild && dec.BlessingCredited &&
            reach == 50 && EconomyPolicy.IsWithinReligionReach(rx, ry, keep.X + 16, keep.Y + 4),
            "50 live civilians within Manhattan<=40 at H=15m must select Chapel (36), got tier=" + dec.Tier + " reach=" + reach);

        // Cold-start horizon gate H < 11m (10.5m) strictly rejects Chapel!
        cap.peaceEndClock = 3000 + (int)(10.5 * EconomyPolicy.TicksPerMonth);
        bool shortRejected = cap.SelectFrontierReligionPlanAndSite(3000, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
        RequireFR(!shortRejected && dec.Tier == ReligionTier.None,
            "Cold-start horizon H=10.5m < 11.0m must reject blessing Chapel");

        // Exact horizon boundary H = 11.0m unlocks Chapel and dispatches MAPPER_CHURCH1 (95) via ManageFrontierReligion!
        cap.peaceEndClock = 3000 + 11 * EconomyPolicy.TicksPerMonth;
        cap.nextReligionCheckTick = 0;
        sink.Clear();
        bool builtChapel = cap.ManageFrontierReligion(3000, &hud, own, buildings, null);
        RequireFR(builtChapel && sink.Placed.Count == 1 &&
            sink.Placed[0].Mapper == (int)Enums.eMappers.MAPPER_CHURCH1 &&
            cap.settlementRequests.ContainsKey(Chapel) &&
            cap.settlementRequests[Chapel].GoldCost == 250,
            "H=11.0m with R=50>=25 must dispatch MAPPER_CHURCH1 (95) and record 250g PendingGoldDebits");
        cap.settlementRequests.Remove(Chapel);

        // 3b. Measured R < ceil(0.25 * P) (24 civilians for P=100) -> strictly REJECTS Chapel!
        hud.game_time = 3100;
        cap.peaceEndClock = 3100 + 20 * EconomyPolicy.TicksPerMonth;
        var twentyFour = new List<int>();
        for (int i = 0; i < 24; i++)
            twentyFour.Add(FRCell(keep.X + 16 + (i % 4), keep.Y + 4 + (i / 4)));
        cap.readCivilianPositions = seatId => twentyFour;
        bool lowReachRejected = cap.SelectFrontierReligionPlanAndSite(3100, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
        RequireFR(!lowReachRejected && dec.Tier == ReligionTier.None,
            "Measured R=24 < ceil(0.25*100)=25 must reject Chapel");

        // 3c. Dispersed civilians (4 clusters of 24 at +/-80 tiles -> max 24 reachable from any site < 25) -> REJECTS Chapel!
        //     At P=100 -> None; at P=150 on +11 -> permanent Church (37); at P=200 on +10/+4/+0 -> permanent Cathedral (38)!
        hud.game_time = 3200;
        var dispersed = new List<int>();
        int[][] farOffsets = { new[] { 90, 0 }, new[] { -90, 0 }, new[] { 0, 90 }, new[] { 0, -90 } };
        foreach (var off in farOffsets)
            for (int i = 0; i < 24; i++)
                dispersed.Add(FRCell(keep.X + off[0] + (i % 4), keep.Y + off[1] + (i / 4)));
        cap.readCivilianPositions = seatId => dispersed;

        bool dispersed100 = cap.SelectFrontierReligionPlanAndSite(3200, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
        RequireFR(!dispersed100 && dec.Tier == ReligionTier.None,
            "Dispersed civilians (max R<25 within Manhattan<=40) at P=100 must reject Chapel");

        // Dispersed fallback -> Permanent Church (+1) at P=150 on +11!
        hud.population = 150;
        hud.gold = 2000;
        hud.tax_rate = 7;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 75; // baseNonTaxPop = (75 - (-200)) / 25 = +11!
        cap.peaceEndClock = 3200 + 25 * EconomyPolicy.TicksPerMonth; // H = 25m
        bool dispersedChurch = cap.SelectFrontierReligionPlanAndSite(3200, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
        RequireFR(dispersedChurch && dec.Tier == ReligionTier.Church && !dec.BlessingCredited && dec.PermanentBaseBonus == 1,
            "Dispersed civilians at P=150 on +11 must fall back to permanent-base Church (+1), got " + dec.Tier);

        // Dispersed fallback -> Permanent Cathedral (+2) at P=200 on +10!
        hud.population = 200;
        hud.gold = 2500;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 50; // baseNonTaxPop = (50 - (-200)) / 25 = +10!
        cap.peaceEndClock = 3200 + 30 * EconomyPolicy.TicksPerMonth; // H = 30m
        bool dispersedCath = cap.SelectFrontierReligionPlanAndSite(3200, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
        RequireFR(dispersedCath && dec.Tier == ReligionTier.Cathedral && !dec.BlessingCredited && dec.PermanentBaseBonus == 2,
            "Dispersed civilians at P=200 on +10 must fall back to permanent-base Cathedral (+2), got " + dec.Tier);

        // 3d. Unmeasured reach (board == null, readCivilianPositions == null -> R = -1):
        //     - Rejects Chapel at P=100
        //     - Rejects Church at P=149 on +11, builds Church (37) at P=150 on +11
        //     - Rejects Cathedral at P=199 on +10, builds Cathedral (38) at P=200 on +10 / +4 / +0
        cap.readCivilianPositions = null;
        hud.game_time = 3300;
        cap.peaceEndClock = 3300 + 30 * EconomyPolicy.TicksPerMonth;

        hud.population = 100;
        hud.tax_popularity = -100;
        hud.upcoming_total_popularity = 0; // +4
        RequireFR(!cap.SelectFrontierReligionPlanAndSite(3300, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why) &&
            dec.Tier == ReligionTier.None,
            "Unmeasured reach (R=-1) must strictly reject Chapel at P=100");

        hud.population = 149;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 75; // +11
        RequireFR(!cap.SelectFrontierReligionPlanAndSite(3300, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why),
            "Unmeasured reach permanent Church on +11 must require P >= 150");

        // OperatingCashReserve + PendingGoldDebits gate on Church (500g): gold=749 with 50g pending -> 699 (< 200+500=700) blocked!
        hud.population = 150;
        hud.gold = 749;
        cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 3300, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        sink.Clear();
        cap.nextReligionCheckTick = 0;
        RequireFR(!cap.ManageFrontierReligion(3300, &hud, own, buildings, null) && sink.Placed.Count == 0,
            "Church (500g) must respect OperatingCashReserve (200) + PendingGoldDebits (50)");
        cap.pendingTrades.Clear();

        hud.gold = 700; // exact 200 reserve + 500 Church!
        sink.Clear();
        cap.nextReligionCheckTick = 0;
        RequireFR(cap.ManageFrontierReligion(3300, &hud, own, buildings, null) &&
            sink.Placed.Count == 1 && sink.Placed[0].Mapper == (int)Enums.eMappers.MAPPER_CHURCH2,
            "Unmeasured reach at P=150 on +11 must dispatch MAPPER_CHURCH2 (Church 37) at exact gold=700");
        cap.settlementRequests.Remove(Church);

        hud.game_time = 3400;
        hud.gold = 2500;
        hud.population = 199;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 50; // +10
        RequireFR(!cap.SelectFrontierReligionPlanAndSite(3400, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why),
            "Unmeasured reach permanent Cathedral on +10 must require P >= 200");

        hud.game_time = 3500;
        foreach (int basePop in new[] { 10, 4, 0 })
        {
            hud.population = 200;
            hud.tax_popularity = -200;
            hud.upcoming_total_popularity = basePop * 25 - 200;
            cap.peaceEndClock = 3500 + 30 * EconomyPolicy.TicksPerMonth;
            bool okCath = cap.SelectFrontierReligionPlanAndSite(3500, &hud, own, buildings, null, out dec, out rx, out ry, out reach, out why);
            RequireFR(okCath && dec.Tier == ReligionTier.Cathedral && dec.PermanentBaseBonus == 2 && !dec.BlessingCredited,
                "Unmeasured reach at P=200 on base=+" + basePop + " must select permanent Cathedral (+2)");
        }

        // Dispatch Cathedral (38, 1000g) and verify 13x13 origin-offset readback confirmation (offset=6 > 4) in SurveyFrontierSettlement!
        sink.Clear();
        cap.nextReligionCheckTick = 0;
        hud.population = 200;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 50; // +10
        hud.game_time = 3600;
        RequireFR(cap.ManageFrontierReligion(3600, &hud, own, buildings, null) &&
            sink.Placed.Count == 1 && sink.Placed[0].Mapper == (int)Enums.eMappers.MAPPER_CHURCH3 &&
            cap.settlementRequests.ContainsKey(Cathedral) &&
            cap.settlementRequests[Cathedral].GoldCost == 1000,
            "Unmeasured P=200 on +10 must dispatch MAPPER_CHURCH3 (Cathedral 38) and track 1000g debit");

        var cathCall = sink.Placed[0];
        var builtCathedral = new Building {
            Id = 201, Serial = 2001, Owner = 1, Type = Cathedral,
            X = cathCall.X - 6, Y = cathCall.Y - 6 // 13x13 top-left origin offset = 6!
        };
        own.Add(builtCathedral);
        buildings.Add(builtCathedral);
        hud.game_time = 3620;
        cap.SurveyFrontierSettlement(3620, &hud, null, own, buildings);
        RequireFR(!cap.settlementRequests.ContainsKey(Cathedral) && !cap.estateRetries.ContainsKey(Cathedral),
            "SurveyFrontierSettlement must confirm 13x13 Cathedral at cursor-6 origin offset without false refusal");

        // Once Cathedral stands, ManageFrontierReligion must NOT spam additional Religion buildings!
        sink.Clear();
        cap.nextReligionCheckTick = 0;
        hud.game_time = 3900;
        RequireFR(!cap.ManageFrontierReligion(3900, &hud, own, buildings, null) && sink.Placed.Count == 0,
            "Standing Cathedral must prevent redundant Religion building spam");

        // End-to-end Captain.Build wiring: active threat preempts economy builds to immediately demolish standing Bad Fear!
        var liveBad = new Building { Id = 220, Serial = 2200, Owner = 1, Type = CessPit, X = 236, Y = 236 };
        own.Add(liveBad);
        buildings.Add(liveBad);
        cap.nextLayerSurvey = int.MaxValue;
        cap.peaceActive = false;
        cap.frontierThreat = 5;
        hud.game_time = 4200;
        hud.bad_things = 1;
        hud.fear_factor = -1;
        sink.Clear();
        cap.Build(4200, &hud, own, buildings, null);
        RequireFR(sink.Deleted.Count == 1 && sink.Deleted[0].X == 236 && sink.Deleted[0].Y == 236 &&
            sink.Placed.Count == 0,
            "Captain.Build must preempt normal builds to neutralize standing Bad Fear immediately under frontierThreat");
    }
}
