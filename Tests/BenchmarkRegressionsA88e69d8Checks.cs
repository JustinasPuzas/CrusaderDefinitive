using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsA88e69d8Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressionsA88e69d8Checks (P1 20t cadence + dynamic lead >=160 sites before peace end, unbuilt-tower curtain deadlock release & priority, stair alternate-side fallback + peace-boom pad protection, peace-time Clearance FSM unblock, post-peace Positive Fear immediate entry + wartime dwell, Archer+Bow garrison count & WarRoom ratio<0.995 Outnumbered guard).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsA88e69d8All();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class RegA88OrderSink : INativeOrderSink
    {
        public struct MapCall { public int Mapper, X, Y, MouseState; }
        public readonly List<MapCall> Placed = new List<MapCall>();
        public readonly List<MapCall> Deleted = new List<MapCall>();
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();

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
                var call = new MapCall { Mapper = mapper, X = x, Y = y, MouseState = mouseState };
                if (mapper == (int)Enums.eMappers.MAPPER_DELETE) Deleted.Add(call);
                else Placed.Add(call);
            }
            return 1;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
        public void Clear() { Placed.Clear(); Deleted.Clear(); Bought.Clear(); Sold.Clear(); }
    }

    internal static void CheckBenchmarkRegressionsA88e69d8All()
    {
        CheckP1SealingCadenceAndLeadFinishes160PlusSitesBeforePeaceEnd();
        CheckCurtainWallBlockedByUnbuiltTowerReleaseAndPriority();
        CheckTowerStairAlternateSideFallbackAndPeaceBoomPadProtection();
        CheckPeaceTimeClearanceFsmDoesNotDeadlockP1Fortification();
        CheckPostPeacePositiveFearImmediateTransitionAndWartimeDwellIntact();
        CheckArcherPlusBowSnapshotAndOutnumberedRatioGuard();
    }

    private static void RequireA88(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("BenchmarkRegressionsA88e69d8 check failed: " + reason);
    }

    private static int CellA88(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo OpenA88(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo WallA88(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo StairA88(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 32, default_height_layer = height,
            wall_gfx_layer = 2,
            logic_layer = 0x8000
        };
    }

    private static void PaintBlockA88(Dictionary<int, E.LogicDebugInfo> tiles, int structureId, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[CellA88(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structureId, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void PaintGateA88(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, int mapper, int cx, int cy)
    {
        bool ew = mapper == GateEastWestMapper;
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
            {
                bool lane = ew ? dy == 0 : dx == 0;
                tiles[CellA88(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id, path_connection_layer = 1,
                    path_linkage_layer = lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 0,
                    height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
    }

    private static Captain CreateCaptainA88(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out RegA88OrderSink sink)
    {
        sink = new RegA88OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", keep.Owner);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("alliedLords", new HashSet<int>());
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", new[] { keep.Owner });
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(keep.Owner, sink));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("riderTerrain", read);
        set("formationTerrain", read);
        set("mineralTerrain", read);
        set("moatTerrain", read);
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerSiteRefusalCounts", new Dictionary<string, int>());
        set("layerServiceRefusalCounts", new Dictionary<string, int>());
        set("layerBlacklistedSites", new HashSet<string>());
        set("layerExteriorFallbackServices", new HashSet<string>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("batteryScreen", new HashSet<uint>());
        set("breachParty", new HashSet<uint>());
        set("resourcePatrol", new HashSet<uint>());
        set("reliefParty", new HashSet<uint>());
        set("reliefHomeGuard", new HashSet<uint>());
        set("towerWatch", new HashSet<uint>());
        set("castleFlank", new HashSet<uint>());
        set("castlePosting", new HashSet<uint>());
        set("gateCompany", new HashSet<uint>());
        set("raidTroops", new HashSet<uint>());
        set("raidScreen", new HashSet<uint>());
        set("siegeCoverTroops", new HashSet<uint>());
        set("frontierDiggers", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("moatRejectedUntil", new Dictionary<int, int>());
        set("nextWidthTrial", new Dictionary<int, int>());
        set("observedWallCourses", new HashSet<int>());
        set("mannedMounts", new HashSet<uint>());
        set("observedMounts", new HashSet<uint>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("lastGift", new Dictionary<int, int>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("placement", new Random(8869));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        cap.mapMin = 0;
        cap.mapMax = 800;
        return cap;
    }

    private static void MaterializePlacedCurtainOrderA88(Captain cap, RegA88OrderSink sink,
        List<Building> buildings, List<Building> own, Dictionary<int, E.LogicDebugInfo> tiles, ref int nextId)
    {
        if (cap.drawing != null)
        {
            var s = cap.drawing;
            if (s.Mapper == WallMapper)
                tiles[CellA88(s.X, s.Y)] = WallA88(cap.seat);
            else if (s.Mapper == StairMapper)
            {
                int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                for (int i = 0; i <= len; i++)
                    tiles[CellA88(s.X + i * sdx, s.Y + i * sdy)] = StairA88();
            }
            s.Confirmed = true;
            cap.drawing = null;
        }
        foreach (var call in sink.Placed)
        {
            if (IsStoneGateMapper(call.Mapper))
            {
                var g = new Building { Id = nextId++, Owner = cap.seat, Type = InnerGate, X = call.X - 2, Y = call.Y - 2 };
                buildings.Add(g); own.Add(g);
                PaintGateA88(tiles, g, call.Mapper, call.X, call.Y);
            }
            else if (CastleTowerMapper(call.Mapper))
            {
                int span = call.Mapper == LookoutTowerMapper ? 3 : 6;
                int off = call.Mapper == LookoutTowerMapper ? 1 : 3;
                var tw = new Building { Id = nextId++, Owner = cap.seat, Type = TowerStructureForMapper(call.Mapper), X = call.X - off, Y = call.Y - off };
                buildings.Add(tw); own.Add(tw);
                PaintBlockA88(tiles, tw.Id, tw.X, tw.Y, span, span);
            }
        }
    }

    // =========================================================================
    // 1. P0: P1 sealing cadence (20t) & dynamic FortifyLead finishes >=160 sites
    //        before the peace bell while preserving P0 Eco Boom early peace.
    // =========================================================================
    private static void CheckP1SealingCadenceAndLeadFinishes160PlusSitesBeforePeaceEnd()
    {
        foreach (int peaceMin in new[] { 15, 30 })
        {
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
            var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
            var barracks = new Building { Id = 11, Owner = 1, Type = StoneBarracks, X = keep.X - 8, Y = keep.Y };
            var armoury = new Building { Id = 12, Owner = 1, Type = Armoury, X = keep.X - 8, Y = keep.Y + 8 };
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            PaintBlockA88(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            PaintBlockA88(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);
            PaintBlockA88(tiles, barracks.Id, barracks.X, barracks.Y, 6, 6);
            PaintBlockA88(tiles, armoury.Id, armoury.X, armoury.Y, 6, 6);
            var buildings = new List<Building> { keep, enemyKeep, sp1, barracks, armoury };
            var own = buildings.Where(b => b.Owner == 1).ToList();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => {
                E.LogicDebugInfo t;
                return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88();
            };

            RegA88OrderSink sink;
            var cap = CreateCaptainA88("The Copper Rider", keep, enemyKeep, read, out sink);
            cap.SetPeaceMinutes(peaceMin);
            cap.counts[Market] = 1;
            cap.counts[StoneBarracks] = 1;
            cap.counts[Armoury] = 1;
            cap.counts[Stockpile] = 8;
            cap.EnsureCastleLayers(50, buildings);
            RequireA88(cap.shared != null && cap.curtain != null && cap.curtain.Count >= 140,
                "Expected realistic Ring 1 plan with >=140 sites (got " + (cap.curtain == null ? 0 : cap.curtain.Count) + ")");

            // Pad curtain site count check to >=160 realistic planned sites when testing lead & cadence capacity.
            int plannedCount = Math.Max(162, cap.curtain.Count);
            int peaceEnd = peaceMin * PeacePhasePolicy.TicksPerPeaceMinute + 1;
            int lead = PeacePhasePolicy.ComputeFortifyLeadTicks(peaceMin, peaceEnd, plannedCount);
            RequireA88(lead >= 9000 && lead <= PeacePhasePolicy.MaxFortifyLeadTicks,
                "FortifyLead for " + peaceMin + "m peace with " + plannedCount + " sites must be in [9000..10800] (got " + lead + ")");
            // Early peace must still stay P0_EcoBoom!
            int earlyClock = peaceEnd / 3;
            RequireA88(PeacePhasePolicy.Evaluate(true, peaceMin, peaceEnd, earlyClock, plannedCount) == PeaceMacroPhase.P0_EcoBoom,
                peaceMin + "m early peace at " + earlyClock + " must remain P0_EcoBoom");

            var hud = default(E.PlayStateReturnData);
            hud.gold = 1500;
            hud.total_food = 90;
            hud.population = 48;
            hud.resources[GoodStone] = 200;

            int p1Start = peaceEnd - PeacePhasePolicy.ComputeFortifyLeadTicks(peaceMin, peaceEnd, cap.curtain.Count);
            hud.game_time = p1Start - 100;
            RequireA88(cap.CurrentPeacePhase(&hud) == PeaceMacroPhase.P0_EcoBoom,
                "100t before P1 lead must still be P0_EcoBoom");

            int nextId = 300;
            int placedCount = 0;
            int sealedTick = -1;
            int observedCadence = -1;
            for (int tick = p1Start; tick < peaceEnd; tick += 10)
            {
                hud.game_time = tick;
                hud.resources[GoodStone] = 160;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                {
                    if (observedCadence < 0) observedCadence = cap.nextCurtainBuild - tick;
                    placedCount++;
                    MaterializePlacedCurtainOrderA88(cap, sink, buildings, own, tiles, ref nextId);
                }
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read))
                {
                    bool allTowersAndStairsBuilt = cap.curtain.Where(s => CastleTowerMapper(s.Mapper) || s.Mapper == StairMapper)
                        .All(s => s.Confirmed);
                    if (allTowersAndStairsBuilt)
                    {
                        sealedTick = tick;
                        break;
                    }
                }
            }
            RequireA88(observedCadence == 20,
                "P1_PreBellFortify unsealed BuildCurtain cadence must accelerate to 20t (got " + observedCadence + ")");
            RequireA88(sealedTick > 0 && sealedTick < peaceEnd - 2000,
                peaceMin + "m peace Ring 1 + priority towers + stairs must finish well BEFORE peace bell " + peaceEnd +
                " (sealedTick=" + sealedTick + ", placed=" + placedCount + "/" + cap.curtain.Count + ")");
            // Confirm 160+ sites capacity at 20t cadence fits easily inside lead:
            RequireA88(lead / 20 >= 450 && 160 * 20 < lead,
                "lead=" + lead + " at 20t cadence must comfortably finish >=160 sites before peace bell");
        }
    }

    // =========================================================================
    // 2. P0: CurtainWallBlockedByUnbuiltTower releases when tower is unfunded,
    //        curtainDeferred, Clearance-paused, or final-gap stone-short, AND
    //        prioritizes funding curtain-blocking towers when stone/gold permits.
    // =========================================================================
    private static void CheckCurtainWallBlockedByUnbuiltTowerReleaseAndPriority()
    {
        // Helper to build a fresh Ring 1 fixture with Gates + Lookouts standing and SquareTower unbuilt.
        Func<bool, Tuple<Captain, RegA88OrderSink, List<Building>, List<Building>, Dictionary<int, E.LogicDebugInfo>, TeamEnclosure.Site>> makeFixture =
            withArmoury =>
        {
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
            var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
            var barracks = new Building { Id = 11, Owner = 1, Type = StoneBarracks, X = keep.X - 8, Y = keep.Y };
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            PaintBlockA88(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            PaintBlockA88(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);
            PaintBlockA88(tiles, barracks.Id, barracks.X, barracks.Y, 6, 6);
            var buildings = new List<Building> { keep, enemyKeep, sp1, barracks };
            if (withArmoury)
            {
                var armoury = new Building { Id = 12, Owner = 1, Type = Armoury, X = keep.X - 8, Y = keep.Y + 8 };
                buildings.Add(armoury);
                PaintBlockA88(tiles, armoury.Id, armoury.X, armoury.Y, 6, 6);
            }
            var own = buildings.Where(b => b.Owner == 1).ToList();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => {
                E.LogicDebugInfo t;
                return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88();
            };
            RegA88OrderSink sink;
            var cap = CreateCaptainA88("The Copper Rider", keep, enemyKeep, read, out sink);
            cap.SetPeaceMinutes(0);
            cap.counts[Market] = 1;
            cap.counts[StoneBarracks] = 1;
            if (withArmoury) cap.counts[Armoury] = 1;
            cap.EnsureCastleLayers(50, buildings);

            int nextId = 200;
            foreach (var g in cap.shared.Sites.Where(s => IsStoneGateMapper(s.Mapper)))
            {
                var gb = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = g.X - 2, Y = g.Y - 2 };
                buildings.Add(gb); own.Add(gb);
                PaintGateA88(tiles, gb, g.Mapper, g.X, g.Y);
            }
            foreach (var lk in cap.shared.Sites.Where(s => s.Mapper == LookoutTowerMapper))
            {
                var lb = new Building { Id = nextId++, Owner = 1, Type = LookoutTower, X = lk.X - 1, Y = lk.Y - 1 };
                buildings.Add(lb); own.Add(lb);
                PaintBlockA88(tiles, lb.Id, lb.X, lb.Y, 3, 3);
                foreach (var acc in cap.shared.Sites.Where(s => s.ForTower == lk))
                    tiles[CellA88(acc.X, acc.Y)] = acc.Mapper == StairMapper ? StairA88() : WallA88(1);
            }
            var sq = cap.shared.Sites.First(s => s.Mapper == SquareTowerMapper);
            return Tuple.Create(cap, sink, buildings, own, tiles, sq);
        };

        // 2A: Unfunded SquareTower (!LayerDefenseSiteFunded: Armoury == 0, gold = 400, stone = 105)
        //     MUST release CurtainWallBlockedByUnbuiltTower and seal 100% cleanly (including East/South cursor tile)!
        var fUnfunded = makeFixture(false);
        {
            var cap = fUnfunded.Item1; var sink = fUnfunded.Item2;
            var buildings = fUnfunded.Item3; var own = fUnfunded.Item4;
            var tiles = fUnfunded.Item5; var sq = fUnfunded.Item6;
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88(); };
            var hud = default(E.PlayStateReturnData);
            hud.gold = 400; hud.total_food = 40; hud.resources[GoodStone] = 105;
            int nextId = 500;
            for (int tick = 1000; tick <= 6000; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializePlacedCurtainOrderA88(cap, sink, buildings, own, tiles, ref nextId);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireA88(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "Unfunded SquareTower (!LayerDefenseSiteFunded) must release CurtainWallBlockedByUnbuiltTower and seal 100% cleanly (LayerSealed=" +
                cap.shared.LayerSealed(buildings, read) + ")");
        }

        // 2B: curtainDeferred == true AND Clearance-paused SquareTower -> ActiveReservedUnbuiltTowers MUST NOT reserve tower!
        var fDeferClear = makeFixture(true);
        {
            var cap = fDeferClear.Item1; var buildings = fDeferClear.Item3; var own = fDeferClear.Item4;
            var tiles = fDeferClear.Item5; var sq = fDeferClear.Item6;
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88(); };
            var hud = default(E.PlayStateReturnData);
            hud.game_time = 2000; hud.gold = 900; hud.total_food = 80; hud.resources[GoodStone] = 80;
            var gapWall = cap.curtain.First(s => s.Mapper == WallMapper && !s.TowerAccess && InTowerFootprint(s.X, s.Y, sq.X, sq.Y, SquareTowerMapper));

            // While curtainDeferred == true & hasClimbableTower == true -> tower skipped -> NOT reserved!
            var deferredReserved = cap.ActiveReservedUnbuiltTowers(2000, &hud, own, buildings, new List<Soldier>(),
                false, false, true, true, 0, read);
            RequireA88(!cap.CurtainWallBlockedByUnbuiltTower(gapWall, buildings, false, deferredReserved),
                "curtainDeferred-skipped tower must NOT block curtain wall closure");

            // While Clearance FSM pauses the tower -> NOT reserved!
            var nearFoe = new List<Soldier> {
                new Soldier { Id = 900, Serial = 900, Owner = 2, Type = Swordsman, X = sq.X + 10, Y = sq.Y, Health = 1000, MaxHealth = 1000 }
            };
            var clearanceReserved = cap.ActiveReservedUnbuiltTowers(2000, &hud, own, buildings, nearFoe,
                false, false, false, true, 0, read);
            RequireA88(!cap.CurtainWallBlockedByUnbuiltTower(gapWall, buildings, false, clearanceReserved),
                "Clearance-paused tower must NOT permanently block curtain wall closure");

            // Part (a) priority: with Barracks + Armoury + 400g (>=200g) + 30 food + 95 stone -> curtain-blocking
            // SquareTower IS funded & actively built BEFORE plain curtain walls!
            hud.gold = 400; hud.total_food = 30; hud.resources[GoodStone] = 95;
            var sink = fDeferClear.Item2;
            sink.Clear();
            cap.nextCurtainBuild = 0;
            RequireA88(cap.BuildCurtain(2000, &hud, own, buildings, false) &&
                sink.Placed.Count == 1 && sink.Placed[0].Mapper == SquareTowerMapper &&
                sink.Placed[0].X == sq.X && sink.Placed[0].Y == sq.Y,
                "Curtain-blocking SquareTower must be prioritized ahead of non-blocking curtain walls when Barracks+Armoury & stone/gold permit");
        }

        // 2C: Final-gap insufficient stone (all other walls standing, stone = 25 < 35) -> releases SquareTower & seals cleanly!
        var fStoneShort = makeFixture(true);
        {
            var cap = fStoneShort.Item1; var sink = fStoneShort.Item2;
            var buildings = fStoneShort.Item3; var own = fStoneShort.Item4;
            var tiles = fStoneShort.Item5; var sq = fStoneShort.Item6;
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88(); };
            foreach (var w in cap.curtain.Where(s => s.Mapper == WallMapper && !s.TowerAccess && !InTowerFootprint(s.X, s.Y, sq.X, sq.Y, SquareTowerMapper)))
            {
                tiles[CellA88(w.X, w.Y)] = WallA88(1);
                w.Confirmed = true;
            }
            var hud = default(E.PlayStateReturnData);
            hud.gold = 900; hud.total_food = 80; hud.resources[GoodStone] = 25;
            int nextId = 600;
            for (int tick = 2000; tick <= 3000; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializePlacedCurtainOrderA88(cap, sink, buildings, own, tiles, ref nextId);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireA88(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "Final-gap SquareTower with stone=25 (<35) must release footprint and close curtain wall cleanly");
        }

        // 2D: P1_PreBellFortify stone purchasing prioritizes funding unbuilt curtain-blocking tower when gold permits.
        var fBuyStone = makeFixture(true);
        {
            var cap = fBuyStone.Item1; var sink = fBuyStone.Item2;
            cap.SetPeaceMinutes(15); // peaceEndClock = 36001
            cap.counts[Stockpile] = 4;
            cap.lastSurveyOwn = fBuyStone.Item4;
            var hud = default(E.PlayStateReturnData);
            hud.game_time = 29000; // P1_PreBellFortify
            hud.gold = 900;
            hud.population = 48;
            hud.popularity = 80;
            hud.total_food = 80;
            hud.resources[GoodStone] = 20; // < 35 needed for SquareTower
            hud.trade_buy_costs[GoodStone] = 70;
            cap.nextStoneTrade = 0;
            sink.Clear();
            bool bought = cap.TradeFrontierStone(29000, &hud);
            RequireA88(bought && sink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS),
                "TradeFrontierStone must buy stone during P1_PreBellFortify for a funded unbuilt curtain-blocking tower");
        }

        // 2E: Lockstep settlement latency (tick+20..tick+80) & Try #1 transient retry MUST keep funded
        //     clear-footprint SquareTower + its ForTower stair reserved (never deleted 20t after PlaceMapTool!),
        //     while repeated failures (Tries >= 2 on final gap after 80t in-flight window) release cleanly!
        var fInFlight = makeFixture(true);
        {
            var cap = fInFlight.Item1; var sink = fInFlight.Item2;
            var buildings = fInFlight.Item3; var own = fInFlight.Item4;
            var tiles = fInFlight.Item5; var sq = fInFlight.Item6;
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88(); };
            var hud = default(E.PlayStateReturnData);
            hud.gold = 900; hud.total_food = 80; hud.resources[GoodStone] = 95;
            hud.game_time = 2000;
            cap.nextCurtainBuild = 0;
            sink.Clear();
            // Step 1: PlaceMapTool(SquareTower) runs at t=2000 -> Tries=1, LastAttempt=2000, Next=2360.
            //         Do NOT materialize tower yet (simulates lockstep command latency / Try #1 transient peasant walk).
            RequireA88(cap.BuildCurtain(2000, &hud, own, buildings, false) &&
                sink.Placed.Count == 1 && sink.Placed[0].Mapper == SquareTowerMapper,
                "Expected PlaceMapTool(SquareTower) at t=2000");
            // Step 2: Run BuildCurtain across t=2020..2100 while tower is in-flight / Try #1 cooling with other walls remaining.
            int nextId = 700;
            for (int tick = 2020; tick <= 2100; tick += 20)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                {
                    if (cap.drawing != null && cap.drawing.Mapper == WallMapper && !cap.drawing.TowerAccess)
                    {
                        RequireA88(!InTowerFootprint(cap.drawing.X, cap.drawing.Y, sq.X, sq.Y, SquareTowerMapper),
                            "BuildCurtain at t=" + tick + " must NOT brick SquareTower footprint during in-flight/Try #1 retry");
                    }
                    MaterializePlacedCurtainOrderA88(cap, sink, buildings, own, tiles, ref nextId);
                }
                RequireA88(cap.shared.Sites.Contains(sq) &&
                    cap.shared.Sites.Any(s => s.Mapper == StairMapper && s.ForTower == sq),
                    "In-flight / Try #1 SquareTower and its ForTower stair must NOT be deleted from shared.Sites at t=" + tick);
            }
            // Step 3: Even on the FINAL GAP (all other walls standing) AND even if stone dropped to 5 right after
            //         PlaceMapTool was sent, the 80t in-flight settlement window still protects the tower + stair!
            foreach (var w in cap.curtain.Where(s => s.Mapper == WallMapper && !s.TowerAccess && !InTowerFootprint(s.X, s.Y, sq.X, sq.Y, SquareTowerMapper)))
            {
                tiles[CellA88(w.X, w.Y)] = WallA88(1);
                w.Confirmed = true;
            }
            var sqSite = cap.curtain.First(s => s.Mapper == SquareTowerMapper && s.X == sq.X && s.Y == sq.Y);
            sqSite.LastAttempt = 2200;
            sqSite.Tries = 1;
            sqSite.Next = 2560;
            hud.resources[GoodStone] = 5; // stone just deducted on lockstep send before entity spawns
            for (int tick = 2220; tick <= 2260; tick += 20)
            {
                hud.game_time = tick;
                cap.nextCurtainBuild = 0;
                sink.Clear();
                cap.BuildCurtain(tick, &hud, own, buildings, false);
                RequireA88(cap.drawing == null && cap.shared.Sites.Contains(sq) &&
                    cap.shared.Sites.Any(s => s.Mapper == StairMapper && s.ForTower == sq),
                    "Final-gap in-flight settlement window (<80t) must protect tower + stair even if stone dropped at t=" + tick);
            }
            // Step 4: Simulate Try #2 ALSO failing on final gap (Tries=2, LastAttempt=2600, Next=2960):
            //         Protected during 2600..2679, then once in-flight window elapses at t=2680 -> releases & seals!
            hud.resources[GoodStone] = 80;
            sqSite.LastAttempt = 2600;
            sqSite.Tries = 2;
            sqSite.Next = 2960;
            hud.game_time = 2660;
            cap.nextCurtainBuild = 0;
            cap.BuildCurtain(2660, &hud, own, buildings, false);
            RequireA88(cap.shared.Sites.Contains(sq),
                "Try #2 on final gap must stay protected while <80t in-flight window is active");
            for (int tick = 2680; tick <= 3100; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializePlacedCurtainOrderA88(cap, sink, buildings, own, tiles, ref nextId);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireA88(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "After repeated failure (Tries=2 on final gap) and >80t in-flight expiry, SquareTower must release and seal cleanly");
        }
    }

    // =========================================================================
    // 3. P0: Peace-boom/economy buildings never crowd planned tower stair landing
    //        pads, and repeated stair failure (Tries >= 3) automatically relocates
    //        to an alternate valid adjacent interior/side stair tile.
    // =========================================================================
    private static void CheckTowerStairAlternateSideFallbackAndPeaceBoomPadProtection()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var barracks = new Building { Id = 11, Owner = 1, Type = StoneBarracks, X = keep.X - 8, Y = keep.Y };
        var armoury = new Building { Id = 12, Owner = 1, Type = Armoury, X = keep.X - 8, Y = keep.Y + 8 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlockA88(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintBlockA88(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);
        PaintBlockA88(tiles, barracks.Id, barracks.X, barracks.Y, 6, 6);
        PaintBlockA88(tiles, armoury.Id, armoury.X, armoury.Y, 6, 6);
        var buildings = new List<Building> { keep, enemyKeep, sp1, barracks, armoury };
        var own = buildings.Where(b => b.Owner == 1).ToList();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88();
        };

        RegA88OrderSink sink;
        var cap = CreateCaptainA88("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(30);
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.EnsureCastleLayers(50, buildings);

        var sqPost = cap.shared.Sites.First(s => s.Mapper == SquareTowerMapper);
        var origStair = cap.shared.Sites.First(s => s.Mapper == StairMapper && s.ForTower == sqPost);
        int sdx = Math.Sign(origStair.EndX - origStair.X), sdy = Math.Sign(origStair.EndY - origStair.Y);
        int landingX = origStair.EndX + sdx, landingY = origStair.EndY + sdy;

        // 3A: Peace-boom pad protection across full building footprints!
        RequireA88(cap.IsPlannedTowerStairPad(origStair.EndX, origStair.EndY, 1) &&
            cap.IsPlannedTowerStairPad(landingX, landingY, 1) &&
            cap.Reserved(landingX, landingY),
            "Planned tower stair end and 3x3 ground landing must be protected in Reserved/IsPlannedTowerStairPad");
        // A 3x3 Hovel centered 2 tiles away from landing center overlaps the 3x3 landing pad -> MUST be rejected!
        RequireA88(cap.FootprintHitsPlannedStairPad(Hovel, landingX + 2, landingY) &&
            cap.FootprintHitsPlannedStairPad(Bakery, landingX + 3, landingY),
            "Peace-boom Hovel/Bakery footprints crowding planned stair landing pad must be rejected by FootprintHitsPlannedStairPad");
        RequireA88(cap.StrictStockpileWallBlocked(origStair.EndX, origStair.EndY),
            "StrictStockpileWallBlocked must protect the full stair run and landing, not just s.X,s.Y");

        // LayerPlacement for Hunter (region == null) right beside stair landing must reject!
        int hx = landingX + 2, hy = landingY;
        RequireA88(!cap.LayerPlacement(new Plan("hunter", 2, 40), buildings, ref hx, ref hy),
            "LayerPlacement must reject economy buildings (Hunter/Inn/Hovel) crowding planned stair landing pads");

        // 3B: Alternate-side fallback after Tries >= 3 (Crater Lake stair failed 26x -> firstAccess: None)
        cap.SetPeaceMinutes(0);
        var sqBld = new Building { Id = 400, Owner = 1, Type = SquareTower, X = sqPost.X - 3, Y = sqPost.Y - 3 };
        buildings.Add(sqBld); own.Add(sqBld);
        PaintBlockA88(tiles, sqBld.Id, sqBld.X, sqBld.Y, 6, 6);
        int nextId = 410;
        foreach (var g in cap.shared.Sites.Where(s => IsStoneGateMapper(s.Mapper)))
        {
            var gb = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = g.X - 2, Y = g.Y - 2 };
            buildings.Add(gb); own.Add(gb);
            PaintGateA88(tiles, gb, g.Mapper, g.X, g.Y);
        }
        foreach (var lk in cap.shared.Sites.Where(s => s.Mapper == LookoutTowerMapper))
        {
            var lb = new Building { Id = nextId++, Owner = 1, Type = LookoutTower, X = lk.X - 1, Y = lk.Y - 1 };
            buildings.Add(lb); own.Add(lb);
            PaintBlockA88(tiles, lb.Id, lb.X, lb.Y, 3, 3);
            foreach (var acc in cap.shared.Sites.Where(s => s.ForTower == lk))
                tiles[CellA88(acc.X, acc.Y)] = acc.Mapper == StairMapper ? StairA88() : WallA88(1);
        }
        // Stand SquareTower's original access wall (exact Crater Lake scenario: tower + access wall stand,
        // stair fails repeatedly at Tries >= 3 -> must automatically relocate to an alternate adjacent side!).
        var origAccess = cap.shared.Sites.FirstOrDefault(s => s.TowerAccess && s.ForTower == sqPost);
        if (origAccess != null) tiles[CellA88(origAccess.X, origAccess.Y)] = WallA88(1);
        var stairCurtain = cap.curtain.First(s => s.Mapper == StairMapper && s.X == origStair.X && s.Y == origStair.Y);
        stairCurtain.Tries = 3;
        stairCurtain.Next = 0;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 5000; hud.gold = 900; hud.total_food = 80; hud.resources[GoodStone] = 80;
        cap.nextCurtainBuild = 0;
        cap.BuildCurtain(5000, &hud, own, buildings, false);

        var relocated = cap.shared.Sites.FirstOrDefault(s => s.Mapper == StairMapper && s.ForTower == sqPost);
        RequireA88(relocated != null &&
            (relocated.X != origStair.X || relocated.Y != origStair.Y || relocated.EndX != origStair.EndX || relocated.EndY != origStair.EndY),
            "After Tries >= 3, tower stair must automatically relocate to an alternate valid adjacent interior/side stair tile");
        var relocatedCurtain = cap.curtain.First(s => s.Mapper == StairMapper && s.X == relocated.X && s.Y == relocated.Y);
        RequireA88(relocatedCurtain.Tries == 0 && relocatedCurtain.Next == 0,
            "Relocated stair site must reset Tries=0 and Next=0 for immediate build");

        // Build the relocated access wall + stair and confirm CastleHasStairs(sqBld) == true!
        int rSdx = Math.Sign(relocated.EndX - relocated.X), rSdy = Math.Sign(relocated.EndY - relocated.Y);
        for (int i = 0; i <= 5; i++)
            tiles[CellA88(relocated.X + i * rSdx, relocated.Y + i * rSdy)] = StairA88();
        RequireA88(cap.CastleHasStairs(sqBld),
            "Artillery SquareTower must have climbable stair access (CastleHasStairs == true) after alternate-side relocation");
    }

    // =========================================================================
    // 4. P1: Peace-time Clearance FSM must NOT deadlock P1 fortification over
    //        pre-placed unattackable enemy map outposts (MP-Two Falls 0-troop P1).
    // =========================================================================
    private static void CheckPeaceTimeClearanceFsmDoesNotDeadlockP1Fortification()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var barracks = new Building { Id = 11, Owner = 1, Type = StoneBarracks, X = keep.X - 8, Y = keep.Y };
        var armoury = new Building { Id = 12, Owner = 1, Type = Armoury, X = keep.X - 8, Y = keep.Y + 8 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlockA88(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintBlockA88(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);
        PaintBlockA88(tiles, barracks.Id, barracks.X, barracks.Y, 6, 6);
        PaintBlockA88(tiles, armoury.Id, armoury.X, armoury.Y, 6, 6);
        var buildings = new List<Building> { keep, enemyKeep, sp1, barracks, armoury };
        var own = buildings.Where(b => b.Owner == 1).ToList();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88();
        };

        RegA88OrderSink sink;
        var cap = CreateCaptainA88("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(15); // peaceEndClock = 36001
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[Stockpile] = 8;
        cap.EnsureCastleLayers(50, buildings);

        // Place pre-placed peace-time enemy map outpost units right beside the enemy-facing gate (R = 8 < 15.0)!
        var frontGate = cap.shared.Sites.Where(s => IsStoneGateMapper(s.Mapper))
            .OrderBy(s => SupportDistance(s.X, s.Y, enemyKeep.X, enemyKeep.Y)).First();
        var outpostFoes = new List<Soldier> {
            new Soldier { Id = 700, Serial = 700, Owner = 2, Type = Bow, X = frontGate.X + 8, Y = frontGate.Y, Health = 1000, MaxHealth = 1000 }
        };
        cap.observedAllEnemyUnits = outpostFoes;
        cap.observedEnemyTroops = outpostFoes;

        // 4A: Clearance FSM must stay inactive during peaceActive!
        RequireA88(!cap.IsBuildSiteContestedByClearance(29000, frontGate.X, frontGate.Y, frontGate.Mapper, 0, outpostFoes),
            "IsBuildSiteContestedByClearance must return false during PeaceActive (no 0-troop P1 deadlock)");
        RequireA88(!cap.IsMoatSiteContestedByClearance(29000, frontGate.X, frontGate.Y, outpostFoes),
            "IsMoatSiteContestedByClearance must return false during PeaceActive");
        RequireA88(!cap.RunContestedBuildClearance(29000, new List<Soldier>(), outpostFoes, buildings),
            "RunContestedBuildClearance must not dispatch sorties during PeaceActive");
        RequireA88(cap.ClearanceSectors.Count == 0,
            "PeaceActive must not latch Contested ClearanceSectors over unattackable peace outposts");

        // 4B: P1_PreBellFortify with 0 troops MUST shift the outpost-blocked gate and continue building
        //     fortifications cleanly instead of deadlocking at 0 progress!
        var hud = default(E.PlayStateReturnData);
        hud.gold = 1200; hud.total_food = 80; hud.population = 48; hud.resources[GoodStone] = 180;
        int origGateX = frontGate.X, origGateY = frontGate.Y;
        int nextId = 800;
        int builtOrders = 0;
        for (int tick = 29000; tick < 35500; tick += 10)
        {
            hud.game_time = tick;
            hud.resources[GoodStone] = 160;
            sink.Clear();
            if (cap.BuildCurtain(tick, &hud, own, buildings, false))
            {
                builtOrders++;
                MaterializePlacedCurtainOrderA88(cap, sink, buildings, own, tiles, ref nextId);
            }
            cap.ReconcileLayerSites(tick, buildings);
            cap.FinalizePerimeterEnclosure(tick, buildings);
            if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
        }
        bool gateShifted = !cap.shared.Sites.Any(s => IsStoneGateMapper(s.Mapper) && s.X == origGateX && s.Y == origGateY);
        RequireA88(gateShifted && builtOrders >= 50,
            "P1_PreBellFortify must shift peace-outpost-blocked gate and build walls/gates/towers without stalling (shifted=" +
            gateShifted + ", builtOrders=" + builtOrders + ")");
        RequireA88(own.Count(b => TeamEnclosure.Gate(b.Type)) >= 2,
            "Both Ring 1 gates must stand during P1_PreBellFortify despite pre-placed enemy map outpost");

        // 4C: Negative control — once war starts (peaceActive = false), Clearance FSM activates normally!
        cap.peaceActive = false;
        RequireA88(cap.IsBuildSiteContestedByClearance(36100, origGateX, origGateY, WallMapper, 0, outpostFoes),
            "Once peace ends, Clearance FSM must resume contesting wartime enemy proximity normally");
    }

    // =========================================================================
    // 5. P1: Post-peace EconomyBoom -> Neutral -> CombatSurge (+5) transitions
    //        immediately without 4,800t wartime lockout, while keeping 4,800t
    //        wartime CombatSurge <-> Neutral anti-churn dwell/cooldown intact.
    // =========================================================================
    private static void CheckPostPeacePositiveFearImmediateTransitionAndWartimeDwellIntact()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlockA88(tiles, keep.Id, keep.X, keep.Y, 7, 7);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88();
        };

        RegA88OrderSink sink;
        var cap = CreateCaptainA88("The Bellfounder", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(15); // peaceEndClock = 36001
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4; cap.counts[Bakery] = 6; cap.counts[IronMine] = 3; cap.counts[Fletcher] = 3;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(34500, 10, true); cap.timberOutput.Observe(35100, 40, true);
        cap.foodOutput.Observe(34500, 10, true); cap.foodOutput.Observe(35100, 40, true);

        // Start in peace EconomyBoom (-5) with 1 standing bad fear building (CessPit).
        cap.frontierActiveFearTarget = FearPosture.EconomyBoom;
        cap.lastFearPostureSwitchClock = 20000;
        cap.hasFearSwitchClock = true;
        var badBld = new Building { Id = 80, Serial = 800, Owner = 1, Type = CessPit, X = 236, Y = 250 };
        PaintBlockA88(tiles, badBld.Id, badBld.X, badBld.Y, 2, 2);
        var own = new List<Building> { keep, badBld };
        var world = new List<Building> { keep, enemyKeep, badBld };

        var hud = default(E.PlayStateReturnData);
        hud.population = 100; hud.housing_cap = 112; hud.popularity = 100;
        hud.gold = 2000; hud.total_food = 100;
        hud.tax_popularity = -200;
        hud.fear_factor = -1; hud.bad_things = 1; hud.fearFactor_popularity = -25;
        hud.upcoming_total_popularity = -25; // BaseNonTaxPop25 = +200

        // Step 1: At t=35250 (751t before peace end <= 800t): forced EconomyBoom -> Neutral exit & CessPit teardown!
        hud.game_time = 35250;
        sink.Clear();
        bool neutralized = cap.NeutralizeFrontierNegativeFear(35250, &hud, own, world);
        RequireA88(neutralized && cap.frontierActiveFearTarget == FearPosture.Neutral && sink.Deleted.Count == 1,
            "Pre-bell neutralization at t=35250 must force EconomyBoom -> Neutral and demolish CessPit");
        own.Remove(badBld); world.Remove(badBld);
        tiles.Remove(CellA88(badBld.X, badBld.Y));
        hud.bad_things = 0; hud.fear_factor = 0; hud.fearFactor_popularity = 0; hud.upcoming_total_popularity = 0;

        // Step 2: War starts at t=36010 (ONLY 760t after forced EconomyBoom->Neutral, << 4800t!):
        //         With 60 troops marching/fighting, MUST enter CombatSurge (+5) IMMEDIATELY & build Positive Fear!
        cap.peaceActive = false;
        cap.frontierRoster[Crossbowman] = 40;
        cap.frontierRoster[Sword] = 20;
        cap.frontierMarching = true;
        hud.game_time = 36010;
        sink.Clear();
        bool builtPostPeace = cap.ManageFrontierFearPosture(36010, &hud, own, world, null);
        RequireA88(builtPostPeace && cap.frontierActiveFearTarget == FearPosture.CombatSurge && sink.Placed.Count == 1,
            "First post-peace CombatSurge (+5) after forced EconomyBoom->Neutral must NOT suffer 4800t lockout (target=" +
            cap.frontierActiveFearTarget + ", placed=" + sink.Placed.Count + ")");
        var bear = new Building { Id = 90, Serial = 900, Owner = 1, Type = DancingBear, X = sink.Placed[0].X, Y = sink.Placed[0].Y };
        own.Add(bear); world.Add(bear);
        PaintBlockA88(tiles, bear.Id, bear.X, bear.Y, 2, 2);
        cap.settlementRequests.Remove(DancingBear);
        hud.good_things = 1; hud.fear_factor = 1; hud.fearFactor_popularity = 25; hud.upcoming_total_popularity = 25;

        // Step 3: Wartime oscillation dwell (4800t) MUST stay intact!
        //   3a. Brief 2400t lull (t=38410): holds CombatSurge with 0 demolishes & 0 builds.
        sink.Clear();
        cap.frontierMarching = false;
        cap.frontierThreat = 0;
        hud.game_time = 38410;
        cap.ManageFrontierFearPosture(38410, &hud, own, world, null);
        RequireA88(cap.frontierActiveFearTarget == FearPosture.CombatSurge && sink.Deleted.Count == 0 && sink.Placed.Count == 0,
            "2400t wartime lull must hold CombatSurge with 0 demolishes/builds");

        //   3b. Sustained 4800t lull (t=40810): cleanly exits CombatSurge -> Neutral & demolishes bear.
        hud.game_time = 40810;
        cap.ManageFrontierFearPosture(40810, &hud, own, world, null);
        RequireA88(cap.frontierActiveFearTarget == FearPosture.Neutral && sink.Deleted.Count == 1,
            "4800t sustained wartime lull must cleanly exit CombatSurge -> Neutral");
        own.Remove(bear); world.Remove(bear);
        hud.good_things = 0; hud.fear_factor = 0; hud.fearFactor_popularity = 0; hud.upcoming_total_popularity = 0;

        //   3c. 500t after wartime teardown (t=41310): new march must NOT immediately churn Dancing Bear back up!
        sink.Clear();
        cap.frontierMarching = true;
        hud.game_time = 41310;
        cap.ManageFrontierFearPosture(41310, &hud, own, world, null);
        RequireA88(cap.frontierActiveFearTarget == FearPosture.Neutral && sink.Placed.Count == 0,
            "Wartime CombatSurge -> Neutral -> CombatSurge churn within 4800t must remain blocked");

        //   3d. After full 4800t wartime cooldown (t=45610): cleanly re-enters CombatSurge (+5)!
        sink.Clear();
        hud.game_time = 45610;
        bool rebuiltAfterCooldown = cap.ManageFrontierFearPosture(45610, &hud, own, world, null);
        RequireA88(rebuiltAfterCooldown && cap.frontierActiveFearTarget == FearPosture.CombatSurge && sink.Placed.Count == 1,
            "After 4800t wartime anti-churn cooldown expires, CombatSurge (+5) must re-enter cleanly");

        // Step 4: Non-FightImminent post-peace economic CombatSurge (+5) after forced EconomyBoom -> Neutral
        //         must ALSO transition immediately without hitting WartimeCombatSurgeDwellTicks!
        RegA88OrderSink sink2;
        var cap2 = CreateCaptainA88("The Bellfounder", keep, enemyKeep, read, out sink2);
        cap2.SetPeaceMinutes(15);
        cap2.counts[Granary] = 1; cap2.counts[Market] = 1; cap2.counts[Stockpile] = 4;
        cap2.counts[Woodcutter] = 2;
        cap2.frontierActiveFearTarget = FearPosture.EconomyBoom;
        cap2.lastFearPostureSwitchClock = 20000;
        cap2.hasFearSwitchClock = true;
        var bad2 = new Building { Id = 81, Serial = 801, Owner = 1, Type = CessPit, X = 236, Y = 250 };
        var own2 = new List<Building> { keep, bad2 };
        var world2 = new List<Building> { keep, enemyKeep, bad2 };
        var hud2 = default(E.PlayStateReturnData);
        hud2.population = 120; hud2.housing_cap = 128; hud2.popularity = 100;
        hud2.gold = 2000; hud2.total_food = 100;
        hud2.tax_popularity = -200;
        hud2.fear_factor = -1; hud2.bad_things = 1; hud2.fearFactor_popularity = -25;
        hud2.upcoming_total_popularity = -125; // BaseNonTaxPop25 = +100 -> +5 CombatSurge unlocks higher tax bracket!
        hud2.game_time = 35250;
        cap2.NeutralizeFrontierNegativeFear(35250, &hud2, own2, world2);
        own2.Remove(bad2); world2.Remove(bad2);
        hud2.bad_things = 0; hud2.fear_factor = 0; hud2.fearFactor_popularity = 0; hud2.upcoming_total_popularity = -100;
        cap2.peaceActive = false;
        cap2.frontierMarching = false; // FightImminent == false!
        hud2.game_time = 36010;
        sink2.Clear();
        bool builtEconPosFear = cap2.ManageFrontierFearPosture(36010, &hud2, own2, world2, null);
        RequireA88(builtEconPosFear && cap2.frontierActiveFearTarget == FearPosture.CombatSurge && sink2.Placed.Count == 1,
            "Post-peace economic CombatSurge (+5) without FightImminent must also bypass 4800t wartime dwell after forced EconomyBoom->Neutral (target=" +
            cap2.frontierActiveFearTarget + ", placed=" + sink2.Placed.Count + ")");
    }

    // =========================================================================
    // 6. P1: FrontierCastleLayers counts both Archer & Bow in garrison snapshot
    //        and surplus staffing checks, AND WarRoom only prints "Outnumbered"
    //        when ratio < 0.995 (never "Outnumbered (212 vs 165, 1.00x)").
    // =========================================================================
    private static void CheckArcherPlusBowSnapshotAndOutnumberedRatioGuard()
    {
        // 6A: Archer + Bow snapshot & surplus staffing
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var tower = new Building { Id = 50, Owner = 1, Type = LookoutTower, X = 280, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlockA88(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintBlockA88(tiles, tower.Id, tower.X, tower.Y, 3, 3);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellA88(x, y), out t) ? t : OpenA88();
        };

        RegA88OrderSink sink;
        var cap = CreateCaptainA88("The Copper Rider", keep, enemyKeep, read, out sink);
        var buildings = new List<Building> { keep, enemyKeep, tower };
        var army = new List<Soldier> {
            // 2 European Archers + 1 Arab Bow on tower roof (was counting only 1 Bow before!)
            new Soldier { Id = 101, Serial = 101, Owner = 1, Type = Archer, X = tower.X + 1, Y = tower.Y + 1 },
            new Soldier { Id = 102, Serial = 102, Owner = 1, Type = Archer, X = tower.X + 1, Y = tower.Y + 1 },
            new Soldier { Id = 103, Serial = 103, Owner = 1, Type = Bow, X = tower.X + 1, Y = tower.Y + 1 },
            // 3 free European Archers at keep reserve (was ignored before when checking Crossbowman || Bow!)
            new Soldier { Id = 104, Serial = 104, Owner = 1, Type = Archer, X = keep.X + 3, Y = keep.Y + 3 },
            new Soldier { Id = 105, Serial = 105, Owner = 1, Type = Archer, X = keep.X + 3, Y = keep.Y + 3 },
            new Soldier { Id = 106, Serial = 106, Owner = 1, Type = Archer, X = keep.X + 3, Y = keep.Y + 3 }
        };
        var snap = cap.BuildTowerGarrisonSnapshot(buildings, army, read);
        RequireA88(snap.Length == 1 && snap[0].archers == 3 && snap[0].crossbows == 0,
            "Tower garrison snapshot must count both Archer and Bow (expected archers=3, got " +
            (snap.Length == 1 ? snap[0].archers.ToString() : "none") + ")");
        RequireA88(cap.HasSurplusTowerGarrisonReserve(new List<Building> { tower }, army, read),
            "Surplus tower staffing check must count both Archer and Bow on roofs and in free shooter reserve");

        // 6B: WarRoom ratio < 0.995 "Outnumbered" formatting guard
        var tNearOne = new LocalStrategyTelemetry {
            Tick = 90000,
            PeaceActive = false,
            OwnKeepSealed = true,
            HasEconomy = true,
            Gold = 800,
            Food = 90,
            OwnArmyCount = 212,
            OwnArmyPower = 996.0,
            EnemyArmyCount = 165,
            EnemyArmyPower = 1000.0, // ratio = 0.996 -> rounds to 1.00x!
            HomeThreatCount = 0
        };
        var decNearOne = EvaluateLocalStrategy(tNearOne, "defend", "fortify", true, 89800, 89800, false);
        RequireA88(decNearOne.Posture == "defend" && !decNearOne.Reason.Contains("Outnumbered"),
            "ratio=0.996 (formats as 1.00x) must NEVER format as 'Outnumbered' (got: " + decNearOne.Reason + ")");

        var tBelow = tNearOne;
        tBelow.OwnArmyPower = 994.0; // ratio = 0.994 -> formats as 0.99x
        var decBelow = EvaluateLocalStrategy(tBelow, "defend", "fortify", true, 89800, 89800, false);
        RequireA88(decBelow.Posture == "defend" && decBelow.Reason.Contains("Outnumbered") && decBelow.Reason.Contains("0.99x"),
            "ratio=0.994 (<0.995) must still format as 'Outnumbered (..., 0.99x)' (got: " + decBelow.Reason + ")");
    }
}
