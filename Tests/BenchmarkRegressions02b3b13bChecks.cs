using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions02b3b13bChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: 02b3b13b regressions - post-peace Negative Fear hard-block, Fear dwell hysteresis & live fear_factor=-1 classification, Dancing Bear (103) delete tile resolution & bounded retry blacklist, and 0 raw hops buy/sell flips.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions02b3b13b();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Reg02OrderSink : INativeOrderSink
    {
        internal struct MapCall
        {
            public int Mapper, X, Y;
        }

        internal readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        internal readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        internal readonly List<MapCall> Placed = new List<MapCall>();
        internal readonly List<MapCall> Deleted = new List<MapCall>();

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            Placed.Clear();
            Deleted.Clear();
        }

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            if (mouseState == 1)
            {
                var call = new MapCall { Mapper = mapper, X = x, Y = y };
                if (mapper == (int)Enums.eMappers.MAPPER_DELETE) Deleted.Add(call);
                else Placed.Add(call);
            }
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckBenchmarkRegressions02b3b13b()
    {
        CheckPostPeaceNegativeFearHardBlock();
        CheckFearDwellHysteresisAndLiveFearFactor();
        CheckDancingBearDeleteResolutionAndBoundedRetries();
        CheckZeroRawHopsBuySellPingPong();
    }

    private static void Require02(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("02b3b13b check failed: " + reason);
    }

    private static int Cell02(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo FlatGround02(byte height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            default_height_layer = height,
            height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static void PaintStructure02(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int width, bool solid = true)
    {
        for (int dx = 0; dx < width; dx++)
            for (int dy = 0; dy < width; dy++)
            {
                var t = FlatGround02();
                t.structure_layer = (ushort)b.Id;
                t.path_connection_layer = (byte)(solid ? 0 : 1);
                t.path_linkage_layer = (byte)(solid ? 0 : 255);
                tiles[Cell02(b.X + dx, b.Y + dy)] = t;
            }
    }

    private static Captain Create02Captain(string lord, Building keep, Building foeKeep,
        Func<int, int, E.LogicDebugInfo> read, out Reg02OrderSink sink)
    {
        sink = new Reg02OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, val);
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
        set("observedEnemyTroops", new List<Soldier>());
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
        set("ownGranary", new Building { Id = 19, Owner = 1, Type = Granary, X = keep.X + 8, Y = keep.Y });
        set("curtain", new List<Site>());
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        set("nextLayerSurvey", int.MaxValue);
        cap.SetPeaceMinutes(30);
        return cap;
    }

    private static void Mark02CoreReady(Captain cap, int clock)
    {
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(Math.Max(100, clock - 600), 10, true);
        cap.timberOutput.Observe(Math.Max(200, clock - 100), 40, true);
        cap.foodOutput.Observe(Math.Max(100, clock - 600), 10, true);
        cap.foodOutput.Observe(Math.Max(200, clock - 100), 40, true);
    }

    // ---------------------------------------------------------------------------------------------
    // 1. Post-peace Negative Fear hard-block even with 0 nearby enemies & <= 800t peace remaining
    // ---------------------------------------------------------------------------------------------
    private static void CheckPostPeaceNegativeFearHardBlock()
    {
        // Policy layer: heavy industrial economy after peace ends (PeaceActive=false, FightImminent=false)
        // MUST strictly forbid EconomyBoom (-5).
        var postPeaceSnap = new FearEconomySnapshot
        {
            Population = 100,
            Popularity = 100,
            BaseNonTaxPop25 = 200,
            Gold = 2500,
            OperatingCashReserve = 200,
            EnforceCashReserve = true,
            HorizonMonths = 12.0,
            PeaceActive = false,
            PeaceRemainingMonths = 0.0,
            FightImminent = false,
            GrainProdMo = 16.0,
            GrainDemandMo = 16.0,
            IronProdMo = 4.0,
            WorkshopProdMo = 4.0,
            WorkshopDemandMo = 4.0
        };
        var postPeaceDec = EconomyPolicy.SelectFearPosture3Way(postPeaceSnap);
        Require02(postPeaceDec.EconomyBoomForbidden && postPeaceDec.NeutralizeBeforeFight &&
            postPeaceDec.Posture != FearPosture.EconomyBoom,
            "SelectFearPosture3Way must hard-block EconomyBoom when PeaceActive=false even with FightImminent=false (got " + postPeaceDec.Posture + ")");

        // Exact 800-tick (1.0m) peace-remaining boundary must also hard-block EconomyBoom.
        var boundarySnap = postPeaceSnap;
        boundarySnap.PeaceActive = true;
        boundarySnap.PeaceRemainingMonths = 1.0;
        var boundaryDec = EconomyPolicy.SelectFearPosture3Way(boundarySnap);
        Require02(boundaryDec.EconomyBoomForbidden && boundaryDec.Posture != FearPosture.EconomyBoom,
            "SelectFearPosture3Way must hard-block EconomyBoom at PeaceRemainingMonths == 1.0 (800 ticks)");

        // Captain wiring: post-peace lull with 0 nearby enemies, 0 frontierThreat, 0 incoming, rich industry.
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building> { keep, foeKeep };
        PaintStructure02(tiles, keep, 7);
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(Cell02(px, py), out v) ? v : FlatGround02();
        };

        Reg02OrderSink sink;
        var cap = Create02Captain("The Bellfounder", keep, foeKeep, read, out sink);
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4; cap.counts[WheatFarm] = 3; cap.counts[Mill] = 1;
        cap.counts[Bakery] = 6; cap.counts[IronMine] = 3; cap.counts[Fletcher] = 3; cap.counts[Inn] = 2;
        Mark02CoreReady(cap, 80000);

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 80000;
        hud.population = 100;
        hud.housing_cap = 112;
        hud.popularity = 100;
        hud.gold = 2200;
        hud.total_food = 120;
        hud.rationing = 2;
        hud.tax_rate = 7;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 0; // BaseNonTaxPop25 = +200
        hud.resources[GoodWood] = 60;
        hud.resources[GoodBread] = 120;

        // Post-peace lull: peaceActive=false, 0 enemies anywhere, 0 threat.
        cap.peaceActive = false;
        cap.frontierThreat = 0;
        cap.observedEnemyTroops.Clear();
        var own = buildings.Where(b => b.Owner == 1).ToList();
        for (int i = 0; i < 10; i++)
        {
            int t = 80000 + i * 200;
            hud.game_time = t;
            cap.ManageFrontierFearPosture(t, &hud, own, buildings, null);
        }
        Require02(cap.frontierFearDecision.EconomyBoomForbidden &&
            cap.frontierActiveFearTarget != FearPosture.EconomyBoom &&
            sink.Placed.Count(c => c.Mapper == (int)Enums.eMappers.MAPPER_CESS_PIT1) == 0,
            "Post-peace lull with 0 nearby enemies must NEVER enter EconomyBoom or place Cess Pits (placed=" + sink.Placed.Count + ")");

        // Leftover Cess Pit from peace when !peaceActive and 0 nearby enemies must be neutralized immediately!
        var leftoverCess = new Building { Id = 90, Serial = 900, Owner = 1, Type = CessPit, X = 236, Y = 236 };
        own.Add(leftoverCess);
        buildings.Add(leftoverCess);
        PaintStructure02(tiles, leftoverCess, 2);
        hud.bad_things = 1;
        hud.fear_factor = -1;
        hud.fearFactor_popularity = -25;
        hud.upcoming_total_popularity = -25;
        sink.Clear();
        bool neutralized = cap.NeutralizeFrontierNegativeFear(82500, &hud, own, buildings);
        Require02(neutralized && sink.Deleted.Count == 1 && sink.Placed.Count == 0,
            "Post-peace NeutralizeFrontierNegativeFear must immediately demolish leftover Cess Pit even with 0 nearby enemies");

        // Exact 800-tick peace-remaining boundary in Captain must also forbid EconomyBoom and demolish standing Bad Fear.
        cap.peaceActive = true;
        cap.peaceEndClock = 83800; // 83800 - 83000 == 800 ticks remaining!
        hud.game_time = 83000;
        cap.pendingFearDeletes.Clear();
        sink.Clear();
        bool boundaryNeutralized = cap.NeutralizeFrontierNegativeFear(83000, &hud, own, buildings);
        Require02(boundaryNeutralized && cap.frontierFearDecision.EconomyBoomForbidden && sink.Deleted.Count == 1,
            "peaceRemainingTicks == 800 must hard-block EconomyBoom and demolish standing Bad Fear");

        // Post-peace non-emergency CombatSurge <-> Neutral must still obey FearPostureDwellTicks (>= 1600),
        // NOT bypass dwell simply because !peaceActive sets EconomyBoomForbidden.
        Reg02OrderSink dwellSink;
        var dwellCap = Create02Captain("The Orchard Keeper", keep, foeKeep, read, out dwellSink);
        dwellCap.counts[Granary] = 1; dwellCap.counts[Market] = 1; dwellCap.counts[Stockpile] = 4;
        dwellCap.counts[Woodcutter] = 1;
        Mark02CoreReady(dwellCap, 90000);
        dwellCap.peaceActive = false;
        dwellCap.frontierThreat = 0;
        dwellCap.observedEnemyTroops.Clear();
        var dwellOwn = new List<Building> { keep };
        var dwellWorld = new List<Building> { keep, foeKeep };
        var dwellHud = default(E.PlayStateReturnData);
        dwellHud.game_time = 90000;
        dwellHud.population = 200;
        dwellHud.housing_cap = 208;
        dwellHud.popularity = 100;
        dwellHud.gold = 2200;
        dwellHud.total_food = 120;
        dwellHud.tax_rate = 4;
        dwellHud.tax_popularity = -50;
        dwellHud.upcoming_total_popularity = 25; // BaseNonTaxPop25 = +75 -> CombatSurge (+5) wins
        dwellCap.ManageFrontierFearPosture(90000, &dwellHud, dwellOwn, dwellWorld, null);
        Require02(dwellCap.frontierActiveFearTarget == FearPosture.CombatSurge && dwellSink.Placed.Count == 1,
            "Post-peace large pure-tax town may still enter CombatSurge (+5)");
        var bear = new Building { Id = 120, Serial = 1200, Owner = 1, Type = DancingBear, X = dwellSink.Placed[0].X, Y = dwellSink.Placed[0].Y };
        dwellOwn.Add(bear); dwellWorld.Add(bear);
        dwellCap.settlementRequests.Remove(DancingBear);
        dwellHud.good_things = 1;
        dwellHud.fear_factor = 1;
        dwellHud.fearFactor_popularity = 25;
        // 500 ticks later (< 1600 dwell!), raise baseNonTax to +200 so Neutral beats CombatSurge: MUST hold CombatSurge until dwell passes!
        dwellSink.Clear();
        dwellHud.game_time = 90500;
        dwellHud.tax_popularity = -200;
        dwellHud.upcoming_total_popularity = 25; // BaseNonTaxPop25 = 25 - (-200) - 25 = +200
        dwellCap.counts[Bakery] = 6; dwellCap.counts[IronMine] = 3; dwellCap.counts[Fletcher] = 3;
        dwellCap.ManageFrontierFearPosture(90500, &dwellHud, dwellOwn, dwellWorld, null);
        Require02(dwellCap.frontierActiveFearTarget == FearPosture.CombatSurge && dwellSink.Deleted.Count == 0,
            "Post-peace CombatSurge -> Neutral must obey 1600-tick dwell hysteresis instead of bypassing dwell on !peaceActive");
    }

    // ---------------------------------------------------------------------------------------------
    // 2. Fear dwell hysteresis (including out of Neutral) & live fear_factor == -1 classification
    // ---------------------------------------------------------------------------------------------
    private static void CheckFearDwellHysteresisAndLiveFearFactor()
    {
        // Live fear_factor == -1 / +1 must NOT be misclassified as Neutral!
        var probeHud = default(E.PlayStateReturnData);
        probeHud.fear_factor = -1;
        Require02(ActiveObservedFearPosture(&probeHud) == FearPosture.EconomyBoom,
            "ActiveObservedFearPosture must classify live fear_factor == -1 as EconomyBoom (got " + ActiveObservedFearPosture(&probeHud) + ")");
        probeHud.fear_factor = 1;
        Require02(ActiveObservedFearPosture(&probeHud) == FearPosture.CombatSurge,
            "ActiveObservedFearPosture must classify live fear_factor == +1 as CombatSurge (got " + ActiveObservedFearPosture(&probeHud) + ")");
        probeHud.fear_factor = 0;
        Require02(ActiveObservedFearPosture(&probeHud) == FearPosture.Neutral,
            "ActiveObservedFearPosture must classify fear_factor == 0 as Neutral");

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building> { keep, foeKeep };
        PaintStructure02(tiles, keep, 7);
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(Cell02(px, py), out v) ? v : FlatGround02();
        };

        Reg02OrderSink sink;
        var cap = Create02Captain("The Bellfounder", keep, foeKeep, read, out sink);
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4; cap.counts[WheatFarm] = 2; cap.counts[Mill] = 1;
        cap.counts[Bakery] = 6; cap.counts[IronMine] = 3; cap.counts[Fletcher] = 3; cap.counts[Inn] = 2;
        Mark02CoreReady(cap, 2400);
        cap.peaceActive = true;
        cap.peaceEndClock = 72001; // 30m peace

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2400;
        hud.population = 70; // needed = (70 / 16) + 1 = 5
        hud.housing_cap = 80;
        hud.popularity = 100;
        hud.gold = 1600;
        hud.total_food = 100;
        hud.rationing = 2;
        hud.tax_rate = 5;
        hud.tax_popularity = -100;
        hud.upcoming_total_popularity = 0; // BaseNonTaxPop25 = +100 (+4): tight enough that popularity=99 makes TargetMetBoom=false!
        hud.resources[GoodWood] = 60;
        hud.resources[GoodBread] = 100;

        // Build the initial 5 Cess Pits for pop=70; live native HUD only reaches fear_factor = -1!
        var own = buildings.Where(b => b.Owner == 1).ToList();
        int nextId = 60;
        uint nextSerial = 600;
        int tick = 2400;
        for (int i = 0; i < 6; i++)
        {
            hud.game_time = tick;
            bool acted = cap.ManageFrontierFearPosture(tick, &hud, own, buildings, null);
            if (i < 5)
            {
                Require02(acted && sink.Placed.Count == i + 1, "Expected initial Cess Pit #" + (i + 1) + " at pop=70");
                var c = sink.Placed[i];
                var b = new Building { Id = nextId++, Serial = nextSerial++, Owner = 1, Type = CessPit, X = c.X, Y = c.Y };
                own.Add(b);
                buildings.Add(b);
                PaintStructure02(tiles, b, 2);
                cap.settlementRequests.Remove(CessPit);
                hud.bad_things = own.Count(x => x.Type == CessPit);
                hud.fear_factor = hud.bad_things >= 5 ? -1 : 0; // Real live Border Patrol fear_factor = -1 at badThings=5, pop=70!
                hud.fearFactor_popularity = hud.fear_factor * 25;
                hud.upcoming_total_popularity = hud.fearFactor_popularity; // keep baseNonTax25 = +100
                hud.gold -= 40;
            }
            else
            {
                Require02(!acted && sink.Placed.Count == 5,
                    "Must stop building once 5 Cess Pits stand for pop=70 even though live fear_factor is -1");
            }
            tick += 100;
        }

        // Scenario 2a: Border Patrol peace churn trigger #1 — popularity flickers 100 <-> 99 and gold dips to 220 when pop grows to 80!
        // With dwell hysteresis and incremental capex hold, ZERO Cess Pits should be demolished or rebuilt!
        sink.Clear();
        for (int step = 0; step < 30; step++)
        {
            tick += 100;
            hud.game_time = tick;
            // Alternate popularity 99/100 (causes TargetMetBoom to flicker false/true at BaseNonTaxPop25=+100!)
            hud.popularity = (step % 2 == 0) ? 99 : 100;
            // Halfway through, cross pop 80 (needed 5 -> 6) with gold=220 (< 200+40 reserve+capex) -> MUST HOLD, NOT demolish!
            if (step >= 10 && step < 20)
            {
                hud.population = 80;
                hud.gold = 220;
            }
            else
            {
                hud.population = 70;
                hud.gold = 1200;
            }
            cap.ManageFrontierFearPosture(tick, &hud, own, buildings, null);
        }
        Require02(sink.Deleted.Count == 0 && sink.Placed.Count == 0 && cap.frontierActiveFearTarget == FearPosture.EconomyBoom,
            "Border Patrol peace popularity flicker (99<->100) and temporary pop=80/gold=220 dip must cause 0 demolishes and 0 rebuilds (del=" +
            sink.Deleted.Count + ", placed=" + sink.Placed.Count + ", target=" + cap.frontierActiveFearTarget + ")");

        // Scenario 2b: Real popularity emergency (popularity=58 < 65, TargetMetBoom=false) switches EconomyBoom -> Neutral;
        // then even if popularity/baseNonTax recovers 100 ticks later, dwell hysteresis OUT of Neutral MUST hold Neutral for >= 1600 ticks!
        sink.Clear();
        tick += 100;
        int switchClock = tick;
        hud.game_time = switchClock;
        hud.population = 70;
        hud.popularity = 58; // real popularity drop emergency!
        hud.gold = 1200;
        hud.tax_popularity = -100;
        hud.fearFactor_popularity = -25;
        hud.upcoming_total_popularity = -25; // BaseNonTaxPop25 = +100 -> -5 fails TargetMetBoom at pop=58
        cap.ManageFrontierFearPosture(switchClock, &hud, own, buildings, null);
        Require02(cap.frontierActiveFearTarget == FearPosture.Neutral && sink.Deleted.Count == 1,
            "True low-popularity emergency (popularity=58) must allow exiting EconomyBoom to Neutral");

        // Now immediately recover popularity=100 and BaseNonTaxPop25=+200 (strong EconomyBoom score):
        // Dwell hysteresis OUT of Neutral MUST hold Neutral across switchClock + 100 .. switchClock + 1500!
        own.RemoveAll(b => IsBadFearStructure(b.Type));
        buildings.RemoveAll(b => IsBadFearStructure(b.Type));
        hud.bad_things = 0;
        hud.fear_factor = 0;
        hud.fearFactor_popularity = 0;
        hud.popularity = 100;
        hud.tax_popularity = -200;
        hud.upcoming_total_popularity = 0; // BaseNonTaxPop25 = +200
        sink.Clear();
        for (int dt = 100; dt <= 1500; dt += 100)
        {
            int t = switchClock + dt;
            hud.game_time = t;
            cap.ManageFrontierFearPosture(t, &hud, own, buildings, null);
            Require02(cap.frontierActiveFearTarget == FearPosture.Neutral && sink.Placed.Count == 0,
                "Dwell hysteresis OUT of Neutral must block re-entering EconomyBoom at dt=" + dt + " (< 1600 ticks)");
        }
        // Once dwell >= 1600 ticks passes, re-entry is allowed cleanly!
        int unlockClock = switchClock + 1600;
        hud.game_time = unlockClock;
        cap.ManageFrontierFearPosture(unlockClock, &hud, own, buildings, null);
        Require02(cap.frontierActiveFearTarget == FearPosture.EconomyBoom && sink.Placed.Count == 1,
            "After >= 1600 ticks dwell out of Neutral, strong peaceful EconomyBoom may resume cleanly");

        // Scenario 2c: Conservative spend cap (MaxFearMatchSpendGold = 1200) cleanly bounds worst-case Fear spend.
        cap.settlementRequests.Remove(CessPit);
        cap.frontierFearSpendGold = MaxFearMatchSpendGold;
        sink.Clear();
        hud.game_time = unlockClock + 200;
        bool overCap = cap.ManageFrontierFearPosture(unlockClock + 200, &hud, own, buildings, null);
        Require02(!overCap && sink.Placed.Count == 0,
            "ManageFrontierFearPosture must stop building once MaxFearMatchSpendGold is reached");
    }

    // ---------------------------------------------------------------------------------------------
    // 3. Dancing Bear (type 103) delete tile resolution & bounded retry blacklist
    // ---------------------------------------------------------------------------------------------
    private static void CheckDancingBearDeleteResolutionAndBoundedRetries()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintStructure02(tiles, keep, 7);
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(Cell02(px, py), out v) ? v : FlatGround02();
        };

        // 3a. 5x5 Dancing Bear (type 103) whose solid stake tile is at center (X+2, Y+2), while outer tiles are walkable!
        //     Attempt 0 MUST hit exact center (X+2, Y+2), NOT top-left corner (X, Y)!
        var bear1 = new Building { Id = 155, Serial = 15501, Owner = 1, Type = DancingBear, X = 232, Y = 232 };
        PaintStructure02(tiles, bear1, 5, false); // walkable 5x5 arena with structure_layer = 155
        var stake = FlatGround02();
        stake.structure_layer = (ushort)bear1.Id;
        stake.path_connection_layer = 0; // solid center post at (234, 234)!
        stake.path_linkage_layer = 0;
        tiles[Cell02(234, 234)] = stake;

        Reg02OrderSink sink1;
        var cap1 = Create02Captain("The Orchard Keeper", keep, foeKeep, read, out sink1);
        var list1 = new List<Building> { bear1 };
        bool del1 = cap1.TryDemolishFearBuilding(1000, 1000, list1, "test dancing bear solid center");
        Require02(del1 && sink1.Deleted.Count == 1 && sink1.Deleted[0].X == 234 && sink1.Deleted[0].Y == 234,
            "Dancing Bear (103) delete attempt 0 must target solid center tile (234,234), got (" +
            (sink1.Deleted.Count > 0 ? sink1.Deleted[0].X + "," + sink1.Deleted[0].Y : "none") + ")");

        // 3b. Dancing Bear (type 103) where structure_layer == id sits only at (X+4, Y+4) (outside old 0..3 scan)!
        var tiles2 = new Dictionary<int, E.LogicDebugInfo>();
        var bear2 = new Building { Id = 156, Serial = 15601, Owner = 1, Type = DancingBear, X = 232, Y = 232 };
        var farTile = FlatGround02();
        farTile.structure_layer = (ushort)bear2.Id;
        farTile.path_connection_layer = 0;
        tiles2[Cell02(236, 236)] = farTile;
        Func<int, int, E.LogicDebugInfo> read2 = (px, py) => {
            E.LogicDebugInfo v;
            return tiles2.TryGetValue(Cell02(px, py), out v) ? v : FlatGround02();
        };
        Reg02OrderSink sink2;
        var cap2 = Create02Captain("The Orchard Keeper", keep, foeKeep, read2, out sink2);
        bool del2 = cap2.TryDemolishFearBuilding(1000, 1000, new List<Building> { bear2 }, "test dancing bear +4 offset");
        Require02(del2 && sink2.Deleted.Count == 1 && sink2.Deleted[0].X == 236 && sink2.Deleted[0].Y == 236,
            "Dancing Bear (103) delete must locate structure_layer tile at +4,+4 offset (236,236), got (" +
            (sink2.Deleted.Count > 0 ? sink2.Deleted[0].X + "," + sink2.Deleted[0].Y : "none") + ")");

        // 3c. Persistent un-deletable Dancing Bear (103) (no structure_layer painted, stays alive after every delete):
        //     Must rotate across DISTINCT center/footprint offsets on retry, cap retries cleanly (<= 6), and blacklist
        //     instead of looping 14-18+ times forever!
        var tiles3 = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read3 = (px, py) => FlatGround02();
        var bear3 = new Building { Id = 157, Serial = 15701, Owner = 1, Type = DancingBear, X = 232, Y = 232 };
        Reg02OrderSink sink3;
        var cap3 = Create02Captain("The Orchard Keeper", keep, foeKeep, read3, out sink3);
        var list3 = new List<Building> { bear3 };
        for (int i = 0; i < 25; i++)
        {
            int t = 1000 + i * 50; // > FearDeleteSettleTicks (40) every step
            cap3.TryDemolishFearBuilding(t, t, list3, "test bounded retries");
        }
        var distinctTiles = new HashSet<int>(sink3.Deleted.Select(c => Cell02(c.X, c.Y)));
        Require02(sink3.Deleted.Count >= 3 && sink3.Deleted.Count <= 6,
            "Un-deletable Dancing Bear (103) must stop after bounded retries (3..6), got " + sink3.Deleted.Count + " attempts");
        Require02(distinctTiles.Count == sink3.Deleted.Count,
            "Each retry on Dancing Bear (103) must probe a distinct center/footprint tile (distinct=" +
            distinctTiles.Count + " vs total=" + sink3.Deleted.Count + ")");
        // Confirm once blacklisted, further calls return false and emit 0 deletes.
        int beforeExtra = sink3.Deleted.Count;
        bool extra = cap3.TryDemolishFearBuilding(5000, 5000, list3, "post-blacklist");
        Require02(!extra && sink3.Deleted.Count == beforeExtra,
            "Blacklisted un-deletable Dancing Bear (103) must never emit additional delete commands");

        // 3d. Solid 5x5 Dancing Bear (103) where all 25 tiles have structure_layer == id and path_connection_layer == 0:
        //     bounded retries must cover center (X+2,Y+2), inner (X+1,Y+1), origin (X,Y), and far corner (X+4,Y+4)!
        var tiles4 = new Dictionary<int, E.LogicDebugInfo>();
        var bear4 = new Building { Id = 158, Serial = 15801, Owner = 1, Type = DancingBear, X = 232, Y = 232 };
        PaintStructure02(tiles4, bear4, 5, true);
        Func<int, int, E.LogicDebugInfo> read4 = (px, py) => {
            E.LogicDebugInfo v;
            return tiles4.TryGetValue(Cell02(px, py), out v) ? v : FlatGround02();
        };
        Reg02OrderSink sink4;
        var cap4 = Create02Captain("The Orchard Keeper", keep, foeKeep, read4, out sink4);
        var list4 = new List<Building> { bear4 };
        for (int i = 0; i < 10; i++)
            cap4.TryDemolishFearBuilding(1000 + i * 50, 1000 + i * 50, list4, "test solid 5x5 retries");
        var probed4 = new HashSet<int>(sink4.Deleted.Select(c => Cell02(c.X, c.Y)));
        Require02(sink4.Deleted.Count == MaxFearDeleteRetries &&
            sink4.Deleted[0].X == 234 && sink4.Deleted[0].Y == 234 &&
            probed4.Contains(Cell02(233, 233)) &&
            probed4.Contains(Cell02(232, 232)) &&
            probed4.Contains(Cell02(236, 236)),
            "Solid 5x5 Dancing Bear retries must hit center (234,234) first and cover inner, origin, and far corner within bounded retries");
    }

    // ---------------------------------------------------------------------------------------------
    // 4. Zero raw hops buy/sell ping-pong (BuyRawHopsAndBrew + Brewer==0 + iron-saturated stockpile)
    // ---------------------------------------------------------------------------------------------
    private static void CheckZeroRawHopsBuySellPingPong()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var foeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        Func<int, int, E.LogicDebugInfo> read = (px, py) => FlatGround02();

        // 4a. BuyRawHopsAndBrew active with Brewer == 0 (both TargetBreweries > 0 AND transient flip to TargetBreweries == 0
        //     via lastAleMode / pending Brewer build request): MUST NEVER sell STORED_RAW_HOPS!
        Reg02OrderSink sink;
        var cap = Create02Captain("The Salt Widow", keep, foeKeep, read, out sink);
        cap.frontierFarmland = 0; // Arid map -> BuyRawHopsAndBrew
        cap.counts[Market] = 1; cap.counts[Granary] = 1; cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4; cap.counts[Mill] = 1; cap.counts[Bakery] = 4;
        cap.counts[Inn] = 2;
        cap.counts[Brewer] = 0;
        Mark02CoreReady(cap, 20000);
        cap.peaceActive = true;
        cap.peaceEndClock = 72001;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.population = 70;
        hud.housing_cap = 80;
        hud.popularity = 100;
        hud.gold = 1200;
        hud.total_food = 100;
        hud.rationing = 2;
        hud.tax_rate = 5;
        hud.tax_popularity = -100;
        hud.upcoming_total_popularity = 100;
        hud.resources[GoodBread] = 100;
        hud.resources[GoodWood] = 30;
        hud.resources[GoodAle] = 2;
        hud.resources[GoodHops] = 5;
        hud.trade_buy_costs[GoodAle] = 100;
        hud.trade_buy_costs[GoodHops] = 75;
        hud.trade_sell_costs[GoodHops] = 40;

        // First tick: BuyRawHopsAndBrew is selected (establishes lastAleMode = BuyRawHopsAndBrew) with Brewer == 0!
        cap.RunFrontierEconomy(20000, &hud);
        Require02(cap.frontierAleDecision.Mode == AleSupplyMode.BuyRawHopsAndBrew &&
            !sink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "BuyRawHopsAndBrew with Brewer==0 must NOT sell STORED_RAW_HOPS");

        // Second tick: simulate peace end / short horizon flipping frontierAleDecision to BuyAle (TargetBreweries=0)
        // while lastAleMode was BuyRawHopsAndBrew and Inns still stand -> still must NOT dump raw hops immediately!
        sink.Clear();
        cap.peaceActive = false;
        hud.game_time = 20050;
        hud.resources[GoodWood] = 0; // pushes BuyAle over BuyRawHopsAndBrew (TargetBreweries=0)
        hud.resources[GoodAle] = 1;
        hud.resources[GoodHops] = 5;
        cap.RunFrontierEconomy(20050, &hud);
        Require02(cap.frontierAleDecision.TargetBreweries == 0 &&
            !sink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Transient flip to TargetBreweries==0 when lastAleMode required raw hops must NOT dump STORED_RAW_HOPS");

        // Third case: fresh captain with Brewer build request in settlementRequests (Brewer==0, TargetBreweries==0) -> must NOT sell!
        Reg02OrderSink reqSink;
        var reqCap = Create02Captain("The Salt Widow", keep, foeKeep, read, out reqSink);
        reqCap.frontierFarmland = 0;
        reqCap.counts[Market] = 1; reqCap.counts[Granary] = 1; reqCap.counts[Stockpile] = 4;
        reqCap.counts[Woodcutter] = 4; reqCap.counts[Inn] = 1; reqCap.counts[Brewer] = 0;
        Mark02CoreReady(reqCap, 25000);
        reqCap.peaceActive = false;
        reqCap.settlementRequests[Brewer] = new SettlementRequest { X = 240, Y = 240, Expires = 26000, Name = "brewery" };
        var reqHud = hud;
        reqHud.game_time = 25000;
        reqHud.resources[GoodWood] = 0;
        reqHud.resources[GoodAle] = 2;
        reqHud.resources[GoodHops] = 5;
        reqCap.RunFrontierEconomy(25000, &reqHud);
        Require02(!reqSink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "In-flight Brewer build request in settlementRequests must protect STORED_RAW_HOPS from sale");

        // 4b. Border Patrol t=96,851 multi-tick ping-pong simulation:
        //     IronMine=1 + 4-tile Stockpile saturated + Brewer=1 + BuyRawHopsAndBrew + stockAle=5 (< aleStockCap=10).
        //     Previously: RunFrontierAleSupply bought Hops (-75g) and TryRelieveSaturatedStockpileForIron sold Hops (+40g)
        //     every 50t/200t -> 89 flips (~1,540g burn)!
        Reg02OrderSink loopSink;
        var loopCap = Create02Captain("The Bellfounder", keep, foeKeep, read, out loopSink);
        loopCap.frontierFarmland = 0;
        loopCap.frontierIron = true;
        loopCap.counts[Market] = 1; loopCap.counts[Granary] = 1; loopCap.counts[Stockpile] = 4;
        loopCap.counts[Woodcutter] = 4; loopCap.counts[IronMine] = 1;
        loopCap.counts[Mill] = 1; loopCap.counts[Bakery] = 4;
        loopCap.counts[Inn] = 2; loopCap.counts[Brewer] = 1;
        Mark02CoreReady(loopCap, 96800);
        loopCap.peaceActive = false; // War H=6.0m

        var loopHud = hud;
        loopHud.gold = 2500;
        loopHud.resources[GoodWood] = 48;  // 1 stockpile tile
        loopHud.resources[GoodStone] = 24; // 1 stockpile tile
        loopHud.resources[GoodAle] = 5;    // 1 stockpile tile (>= 4 relief threshold, < 10 aleStockCap!)
        loopHud.resources[GoodIron] = 0;   // iron % 16 == 0
        loopHud.resources[GoodHops] = 0;   // buying 5 hops fills 4th stockpile tile -> StockpileSaturatedForIron!

        int hopsFlips = 0;
        int lastHopsDir = 0; // +1 buy, -1 sell
        for (int step = 0; step < 40; step++)
        {
            int t = 96850 + step * 50;
            loopHud.game_time = t;
            loopSink.Clear();
            loopCap.RunFrontierEconomy(t, &loopHud);
            bool boughtHops = loopSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS);
            bool soldHops = loopSink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS);
            Require02(!(boughtHops && soldHops),
                "Same-tick buy+sell of STORED_RAW_HOPS at t=" + t);
            if (boughtHops)
            {
                if (lastHopsDir == -1) hopsFlips++;
                lastHopsDir = 1;
                loopHud.resources[GoodHops] += 5;
                loopHud.gold -= 75;
            }
            if (soldHops)
            {
                if (lastHopsDir == 1) hopsFlips++;
                lastHopsDir = -1;
                loopHud.resources[GoodHops] = Math.Max(0, loopHud.resources[GoodHops] - 5);
                loopHud.gold += 40;
            }
        }
        Require02(hopsFlips == 0,
            "Border Patrol t=96,851 loop must produce 0 raw hops buy/sell flips (got " + hopsFlips + " flips)");

        // 4c. Same-tick / cooldown hysteresis when Brewer is destroyed right after buying raw hops!
        Reg02OrderSink cdSink;
        var cdCap = Create02Captain("The Bellfounder", keep, foeKeep, read, out cdSink);
        cdCap.frontierFarmland = 0;
        cdCap.counts[Market] = 1; cdCap.counts[Granary] = 1; cdCap.counts[Stockpile] = 4;
        cdCap.counts[Woodcutter] = 4; cdCap.counts[Inn] = 2; cdCap.counts[Brewer] = 1;
        Mark02CoreReady(cdCap, 30000);
        cdCap.peaceActive = true;
        cdCap.peaceEndClock = 72001;
        var cdHud = hud;
        cdHud.game_time = 30000;
        cdHud.resources[GoodAle] = 2;
        cdHud.resources[GoodHops] = 0;
        cdCap.RunFrontierEconomy(30000, &cdHud);
        Require02(cdSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Precondition: standing Brewer in BuyRawHopsAndBrew must buy STORED_RAW_HOPS");

        // Immediately destroy Brewer AND Inn 50 ticks later -> buy cooldown MUST still block dumping the just-bought hops!
        cdSink.Clear();
        cdCap.counts[Brewer] = 0;
        cdCap.counts[Inn] = 0;
        cdHud.game_time = 30050;
        cdHud.resources[GoodHops] = 5;
        cdCap.RunFrontierEconomy(30050, &cdHud);
        Require02(!cdSink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Recent raw hops buy cooldown must block dumping just-bought STORED_RAW_HOPS 50 ticks later");

        // Positive control: once cooldown (>= 1200 ticks) expires with Inn==0, Brewer==0, HopsFarm==0, truly orphaned hops may liquidate.
        cdSink.Clear();
        cdHud.game_time = 31300;
        cdCap.RunFrontierEconomy(31300, &cdHud);
        Require02(cdSink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "After cooldown expires with Inn==0 and Brewer==0, truly orphaned STORED_RAW_HOPS may liquidate cleanly");
    }
}
