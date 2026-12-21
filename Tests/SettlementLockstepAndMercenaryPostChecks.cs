using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class SettlementLockstepAndMercenaryPostChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Settlement lockstep async confirmation, in-flight pad protection, and DE 2.8.2 Mercenary Post 10x10 footprint checks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckSettlementLockstepAndMercenaryPost();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class LockstepOrderSink : INativeOrderSink
    {
        public int NextMapStatus = -1;
        public readonly List<Tuple<int, int, int>> BuildRequests = new List<Tuple<int, int, int>>();

        public int GameAction(int action, int structureId, int value, int value2) { return 0; }
        public int StartMapAction(int mapper) { return 0; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            BuildRequests.Add(Tuple.Create(mapper, x, y));
            return NextMapStatus;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    private static void RequireSL(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("SettlementLockstep/MercPost check failed: " + message);
    }

    private static int CellSL(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo OpenSL(byte h = 140)
    {
        return new E.LogicDebugInfo {
            structure_layer = 0, path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = h, default_height_layer = h, logic_layer = 0x8000,
            occupancy_layer = 0, organism_layer = 0
        };
    }

    private static E.LogicDebugInfo CliffSL(byte h = 140)
    {
        return new E.LogicDebugInfo {
            structure_layer = 0, path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = h, default_height_layer = h, logic_layer = 0x0001 | 0x0004,
            occupancy_layer = 0, organism_layer = 0
        };
    }

    private static void PaintBlockSL(Dictionary<int, E.LogicDebugInfo> tiles, int id, int x0, int y0, int w, int h, byte elev = 140)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[CellSL(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 0, path_linkage_layer = 0,
                    height_layer = elev, default_height_layer = elev, logic_layer = 0x8000
                };
    }

    private static void PaintKeepAndDoorsSL(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings,
        Building keep, int doorId, byte elev = 140)
    {
        buildings.Add(keep);
        PaintBlockSL(tiles, keep.Id, keep.X, keep.Y, 7, 7, elev);
        var door = new Building { Id = doorId, Owner = keep.Owner, Type = KeepDoorMax, X = keep.X + 3, Y = keep.Y + 7 };
        buildings.Add(door);
        tiles[CellSL(door.X, door.Y)] = new E.LogicDebugInfo {
            structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = elev, default_height_layer = elev, logic_layer = 0x8000
        };
    }

    private static TeamEnclosure BuildBoxPlanSL(Building keep, int l, int r, int t, int b, int gateX, int gateY, int gateMapper)
    {
        var sites = new List<Site>();
        for (int x = l; x <= r; x++) {
            sites.Add(new Site { X = x, Y = t, Mapper = WallMapper });
            if (!(Math.Abs(x - gateX) <= 2 && gateY == b))
                sites.Add(new Site { X = x, Y = b, Mapper = WallMapper });
        }
        for (int y = t + 1; y < b; y++) {
            sites.Add(new Site { X = l, Y = y, Mapper = WallMapper });
            sites.Add(new Site { X = r, Y = y, Mapper = WallMapper });
        }
        sites.Add(new Site { X = gateX, Y = gateY, Mapper = gateMapper });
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
                    bw.Write(s.EndX); bw.Write(s.EndY);
                    bw.Write(s.KeepPost); bw.Write(s.TowerAccess);
                    bw.Write(-1);
                }
                bw.Write(0);
                bw.Flush();
            }
            return TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { keep });
        }
    }

    private static Captain CreateCaptainSL(string lordName, Building homeKeep, Building foeKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure activePlan, out LockstepOrderSink sink)
    {
        sink = new LockstepOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, val);
        };
        set("seat", homeKeep.Owner);
        set("opponents", new HashSet<int> { foeKeep.Owner });
        set("alliedLords", new HashSet<int>());
        set("frontierName", lordName);
        set("specialty", FrontierLords.Role(lordName));
        set("frontierBuilders", new[] { homeKeep.Owner });
        set("home", homeKeep);
        set("enemy", foeKeep);
        set("playerOrders", new PlayerOrders(homeKeep.Owner, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("riderTerrain", read);
        set("resourceTerrain", read);
        set("shared", activePlan);
        set("ringStage", activePlan == null ? 0 : Math.Max(1, activePlan.PlanStage));
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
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
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("wallRequests", new Dictionary<int, string>());
        set("resourceRoads", new HashSet<int>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("mannedMounts", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("placement", new Random(42));
        cap.sharedDistance = TeamEnclosure.AlliedUnionMaxKeepDistance;
        cap.outerMargin = 30;
        cap.mapMin = 0;
        cap.mapMax = 800;
        cap.curtain = activePlan == null ? new List<Site>() : cap.CurtainWork().Select(LocalSite).ToList();
        return cap;
    }

    private static string EventTextSL(object ev)
    {
        return ev == null ? "" : ev.ToString();
    }

    internal static void CheckSettlementLockstepAndMercenaryPost()
    {
        CheckUniversalLockstepAsyncConfirmationAndBackoff();
        CheckUnconfirmedTimeoutDeferAndSiteBlacklist();
        CheckInFlightSettlementPadCollisionProtection();
        CheckMercenaryPostExactDe282Footprint10x10();
    }

    // -------------------------------------------------------------------------
    // 1. Universal lockstep async confirmation for ALL TryFrontierSettlementBuild structures
    //    and elimination of false failures / exponential +75->+150->+300 backoff
    // -------------------------------------------------------------------------
    private static void CheckUniversalLockstepAsyncConfirmationAndBackoff()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellSL(x, y), out t) ? t : OpenSL();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 500, Y = 500 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsSL(tiles, buildings, keep, 10);
        buildings.Add(enemy);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        LockstepOrderSink sink;
        var cap = CreateCaptainSL("The Salt Widow", keep, enemy, read, null, out sink);
        cap.peaceActive = true;
        cap.hovelAvailable = true;

        var hud = new E.PlayStateReturnData();
        hud.game_time = 120;
        hud.gold = 2000;
        hud.total_food = 200;
        hud.population = 12;
        hud.housing_cap = 16;
        hud.peasants_available_for_troops = 8;
        hud.resources[GoodWood] = 200;
        hud.resources[GoodStone] = 100;

        // Test every core/manufacturing settlement structure returning raw status -1 under --lockstep.
        // Pair: (buildOptionName, nativeOriginOffset)
        var structures = new[] {
            Tuple.Create("hovel", 2),
            Tuple.Create("mill", 1),
            Tuple.Create("bakery", 2),
            Tuple.Create("fletcher", 2),
            Tuple.Create("market", 2),
            Tuple.Create("granary", 2),
            Tuple.Create("armoury", 2),
            Tuple.Create("poleturner", 2),
            Tuple.Create("blacksmith", 2),
            Tuple.Create("armourer", 2),
            Tuple.Create("tanner", 2),
            Tuple.Create("brewer", 2),
            Tuple.Create("engineers", 2),
        };

        int nextId = 50;
        uint nextSerial = 5000;
        int tick = 120;
        int cursorX = 320;
        for (int i = 0; i < structures.Length; i++) {
            string optName = structures[i].Item1;
            int originOff = structures[i].Item2;
            var plan = new Plan(optName, 5, 40);
            int cx = cursorX + i * 10;
            int cy = 320;

            cap.events.Clear();
            sink.NextMapStatus = -1;
            hud.game_time = tick;

            bool issued = cap.TryFrontierSettlementBuild(plan, tick, &hud, own, null, cx, cy, "lockstep economy");
            RequireSL(issued, optName + ": TryFrontierSettlementBuild must return true on raw status -1");

            SettlementRequest req;
            RequireSL(cap.settlementRequests.TryGetValue(plan.Type, out req),
                optName + ": raw status -1 MUST enter settlementRequests instead of failing immediately");
            RequireSL(req.AcceptsRawFailure && req.RawStatus == -1,
                optName + ": SettlementRequest must have AcceptsRawFailure=true and RawStatus=-1");
            RequireSL(!cap.estateRetries.ContainsKey(plan.Type),
                optName + ": raw status -1 MUST NOT immediately create/increment estateRetries");
            RequireSL(!cap.events.Any(e => EventTextSL(e).Contains("deferred ")),
                optName + ": raw status -1 MUST NOT immediately log EstateBuildMiss ('deferred')");

            int expectedSlots = cap.WorkplaceSlots(plan.Type);
            if (expectedSlots > 0) {
                RequireSL(cap.PendingWorkplace(hud.game_time) == expectedSlots,
                    optName + ": ReserveWorkplace must reserve " + expectedSlots + " slots after raw status -1");
            }

            // Building materializes 10 ticks later at native origin (cx - originOff, cy - originOff).
            tick += 10;
            hud.game_time = tick;
            var spawned = new Building {
                Id = nextId++, Serial = nextSerial++, Owner = 1, Type = plan.Type,
                X = cx - originOff, Y = cy - originOff
            };
            own.Add(spawned);
            buildings.Add(spawned);

            cap.SurveyFrontierSettlement(tick, &hud, null, own, buildings);
            RequireSL(!cap.settlementRequests.ContainsKey(plan.Type),
                optName + ": SurveyFrontierSettlement must resolve and remove confirmed SettlementRequest");
            RequireSL(!cap.estateRetries.ContainsKey(plan.Type),
                optName + ": estateRetries must stay empty after confirmation");
            RequireSL(!cap.events.Any(e => EventTextSL(e).Contains("deferred ")),
                optName + ": confirmed lockstep build must emit zero deferred messages");
            RequireSL(cap.events.Any(e => EventTextSL(e).Contains("observed ")),
                optName + ": confirmed lockstep build must emit observed message");

            tick += 20;
        }

        // Verify SettlementRequest.Matches radius for Apothecary (Healer=23, size 6 -> offset 3) and Well (27, size 3 -> offset 1).
        var apothReq = new SettlementRequest {
            X = 350, Y = 350, Mapper = (int)Enums.eMappers.MAPPER_HEALER, Expires = 5000,
            RawStatus = -1, Name = "apothecary", Existing = new HashSet<uint>()
        };
        RequireSL(apothReq.AcceptsRawFailure &&
            apothReq.Matches(new Building { Type = (int)Enums.eStructs.STRUCT_HEALER, X = 347, Y = 347, Serial = 8801 },
                (int)Enums.eStructs.STRUCT_HEALER),
            "Apothecary (Healer) SettlementRequest must accept raw failure and match at native offset -3");
        var wellReq = new SettlementRequest {
            X = 360, Y = 360, Mapper = (int)Enums.eMappers.MAPPER_WELL, Expires = 5000,
            RawStatus = -1, Name = "well", Existing = new HashSet<uint>()
        };
        RequireSL(wellReq.AcceptsRawFailure &&
            wellReq.Matches(new Building { Type = Well, X = 359, Y = 359, Serial = 8802 }, Well),
            "Well SettlementRequest must accept raw failure and match at native offset -1");

        // Crater Lake replay sequence: 3 consecutive Hovels (and 3 Bakeries / 3 Fletchers) with raw status -1,
        // starting with a pre-existing retry penalty on Hovel that must clear on Hovel #1 confirmation ->
        // ZERO exponential +75 -> +150 -> +300 backoff!
        var priorRetry = new EstateRetry();
        priorRetry.Fail(tick - 100); // already ready now, would escalate to +150 if not cleared on confirmation
        cap.estateRetries[Hovel] = priorRetry;

        var hovelPlan = new Plan("hovel", 10, 40);
        for (int h = 0; h < 3; h++) {
            int hx = 320 + h * 8, hy = 350;
            hud.game_time = tick;
            RequireSL(cap.EstateBuildReadyForHovel(&hud),
                "Hovel #" + (h + 1) + " must be ready without exponential backoff at native " + hud.game_time);
            cap.events.Clear();
            RequireSL(cap.TryFrontierSettlementBuild(hovelPlan, tick, &hud, own, null, hx, hy, "consecutive hovel"),
                "Hovel #" + (h + 1) + " submit failed");
            tick += 10;
            hud.game_time = tick;
            var b = new Building { Id = nextId++, Serial = nextSerial++, Owner = 1, Type = Hovel, X = hx - 2, Y = hy - 2 };
            own.Add(b);
            buildings.Add(b);
            cap.SurveyFrontierSettlement(tick, &hud, null, own, buildings);
            RequireSL(!cap.estateRetries.ContainsKey(Hovel),
                "Hovel #" + (h + 1) + " confirmation must clear estateRetries[Hovel] cleanly");
            RequireSL(cap.EstateBuildReadyForHovel(&hud),
                "Hovel #" + (h + 1) + " must remain immediately ready for next hovel (zero +75/+150/+300 backoff)");
            RequireSL(!cap.events.Any(e => EventTextSL(e).Contains("deferred ")),
                "Hovel #" + (h + 1) + " must emit zero deferred failure logs");
            tick += 50; // < +75/+150/+300 so any exponential backoff would fail EstateBuildReadyForHovel above!
        }

        // Consecutive Bakeries (3x) and Fletchers (3x) with raw status -1 must also clear estateRetries with zero backoff.
        cap.counts[Granary] = 1; cap.counts[Stockpile] = 1; cap.counts[Market] = 1;
        cap.counts[Woodcutter] = 2; cap.counts[Orchard] = 1; cap.counts[Mill] = 1; cap.counts[Armoury] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(100, 0, true); cap.timberOutput.Observe(200, 10, true);
        cap.foodOutput.Observe(100, 0, true); cap.foodOutput.Observe(200, 10, true);
        foreach (string consecName in new[] { "bakery", "fletcher" }) {
            var cPlan = new Plan(consecName, 6, 40);
            var preFail = new EstateRetry();
            preFail.Fail(tick - 100);
            cap.estateRetries[cPlan.Type] = preFail;
            for (int n = 0; n < 3; n++) {
                int sx = 320 + n * 8, sy = consecName == "bakery" ? 370 : 390;
                hud.game_time = tick;
                RequireSL(cap.EstateBuildReady(cPlan, &hud),
                    consecName + " #" + (n + 1) + " must be ready without exponential backoff at native " + hud.game_time);
                cap.events.Clear();
                RequireSL(cap.TryFrontierSettlementBuild(cPlan, tick, &hud, own, null, sx, sy, "consecutive " + consecName),
                    consecName + " #" + (n + 1) + " submit failed");
                tick += 10;
                hud.game_time = tick;
                var built = new Building { Id = nextId++, Serial = nextSerial++, Owner = 1, Type = cPlan.Type, X = sx - 2, Y = sy - 2 };
                own.Add(built);
                buildings.Add(built);
                cap.SurveyFrontierSettlement(tick, &hud, null, own, buildings);
                RequireSL(!cap.estateRetries.ContainsKey(cPlan.Type),
                    consecName + " #" + (n + 1) + " confirmation must clear estateRetries cleanly");
                RequireSL(!cap.events.Any(e => EventTextSL(e).Contains("deferred ")),
                    consecName + " #" + (n + 1) + " must emit zero deferred failure logs");
                tick += 50;
            }
        }
    }

    // -------------------------------------------------------------------------
    // 2. Genuine unconfirmed timeout past request.Expires -> EstateBuildMiss + site refusal/blacklist
    // -------------------------------------------------------------------------
    private static void CheckUnconfirmedTimeoutDeferAndSiteBlacklist()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellSL(x, y), out t) ? t : OpenSL();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 500, Y = 500 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsSL(tiles, buildings, keep, 10);
        buildings.Add(enemy);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        LockstepOrderSink sink;
        var cap = CreateCaptainSL("The Salt Widow", keep, enemy, read, null, out sink);
        cap.peaceActive = true;
        cap.hovelAvailable = true;

        var hud = new E.PlayStateReturnData();
        hud.gold = 2000;
        hud.total_food = 200;
        hud.population = 12;
        hud.housing_cap = 16;
        hud.peasants_available_for_troops = 8;
        hud.resources[GoodWood] = 200;
        hud.resources[GoodStone] = 100;

        // 2A: Hovel genuinely fails natively at pad A -> stays pending before Expires, then at Expires logs
        //     EstateBuildMiss, increments estateRetries, cools down pad A, and moves FindLayerHousingSite to pad B!
        int hxA = 308, hyA = 308;
        var hovelPlan = new Plan("hovel", 10, 40);
        hud.game_time = 1000;
        sink.NextMapStatus = -1;
        RequireSL(cap.TryFrontierSettlementBuild(hovelPlan, 1000, &hud, own, null, hxA, hyA, "hovel pad A"),
            "Hovel submit at pad A must succeed");

        // Before Expires: still pending, no miss
        hud.game_time = 1000 + SettlementOrderWindow - 1;
        cap.SurveyFrontierSettlement(1079, &hud, null, own, buildings);
        RequireSL(cap.settlementRequests.ContainsKey(Hovel) && !cap.estateRetries.ContainsKey(Hovel),
            "Hovel must remain pending before request.Expires with zero EstateBuildMiss");

        // At Expires with no building: EstateBuildMiss + cooldown on (Hovel, hxA, hyA)
        cap.events.Clear();
        hud.game_time = 1000 + SettlementOrderWindow;
        cap.SurveyFrontierSettlement(1080, &hud, null, own, buildings);
        RequireSL(!cap.settlementRequests.ContainsKey(Hovel), "Expired Hovel request must be removed");
        RequireSL(cap.estateRetries.ContainsKey(Hovel) && !cap.EstateBuildReadyForHovel(&hud),
            "Genuine unconfirmed Hovel timeout must trigger EstateBuildMiss backoff in estateRetries");
        RequireSL(cap.events.Any(e => EventTextSL(e).Contains("deferred hovel") &&
            EventTextSL(e).Contains("native placement unconfirmed after raw status -1")),
            "Genuine unconfirmed Hovel timeout must log deferred unconfirmed after raw status -1");

        // Hovel pad A is now rejected -> LayerPlacement must move Hovel cleanly away from (hxA, hyA) to a fresh pad B!
        int nextHx = hxA, nextHy = hyA;
        RequireSL(cap.LayerPlacement(hovelPlan, buildings, ref nextHx, ref nextHy) && (nextHx != hxA || nextHy != hyA),
            "After unconfirmed Hovel refusal at (" + hxA + "," + hyA + "), LayerPlacement must move to a different pad, got (" + nextHx + "," + nextHy + ")");

        // Refusal #2 after cooldown expires -> permanently blacklists (Hovel, hxA, hyA) even 50,000 ticks later!
        hud.game_time += 2000;
        cap.SurveyFrontierSettlement(3080, &hud, null, own, buildings); // advance settlement clock past cooldown
        RequireSL(cap.TryFrontierSettlementBuild(hovelPlan, 3080, &hud, own, null, hxA, hyA, "hovel pad A retry"),
            "Hovel retry at pad A after cooldown must succeed");
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(3160, &hud, null, own, buildings);
        int lateHx = hxA, lateHy = hyA;
        hud.game_time += 50000;
        cap.SurveyFrontierSettlement(53160, &hud, null, own, buildings);
        RequireSL(cap.LayerPlacement(hovelPlan, buildings, ref lateHx, ref lateHy) && (lateHx != hxA || lateHy != hyA),
            "2nd Hovel refusal at (" + hxA + "," + hyA + ") must permanently blacklist pad A even 50,000t later");

        // 2B: Layered service (Bakery) genuinely fails at inner pad A -> moves cleanly to a different pad B!
        var r1 = BuildBoxPlanSL(keep, 286, 326, 286, 326, 303, 326, GateNorthSouthMapper);
        LockstepOrderSink sink2;
        var cap2 = CreateCaptainSL("The Salt Widow", keep, enemy, read, r1, out sink2);
        cap2.peaceActive = true;
        cap2.layerPlacementTick = 2000;
        var bakeryPlan = new Plan("bakery", 3, 40);
        int bx1 = keep.X, by1 = keep.Y;
        RequireSL(cap2.LayerPlacement(bakeryPlan, buildings, ref bx1, ref by1),
            "Layered Bakery must find initial pad A");
        hud.game_time = 2000;
        sink2.NextMapStatus = -1;
        RequireSL(cap2.TryFrontierSettlementBuild(bakeryPlan, 2000, &hud, own, null, bx1, by1, "bakery pad A"),
            "Layered Bakery submit at pad A must succeed");
        hud.game_time = 2000 + SettlementOrderWindow;
        cap2.SurveyFrontierSettlement(2080, &hud, null, own, buildings);
        RequireSL(cap2.estateRetries.ContainsKey(Bakery),
            "Unconfirmed Bakery past Expires must record EstateBuildMiss in estateRetries");
        int bx2 = keep.X, by2 = keep.Y;
        RequireSL(cap2.LayerPlacement(bakeryPlan, buildings, ref bx2, ref by2) && (bx2 != bx1 || by2 != by1),
            "After unconfirmed Bakery refusal at (" + bx1 + "," + by1 + "), LayerPlacement must move cleanly to a new pad, got (" + bx2 + "," + by2 + ")");
    }

    // -------------------------------------------------------------------------
    // 3. In-flight settlementRequests footprints prevent overlapping same-window placements
    // -------------------------------------------------------------------------
    private static void CheckInFlightSettlementPadCollisionProtection()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellSL(x, y), out t) ? t : OpenSL();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 500, Y = 500 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsSL(tiles, buildings, keep, 10);
        buildings.Add(enemy);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        var r1 = BuildBoxPlanSL(keep, 286, 326, 286, 326, 303, 326, GateNorthSouthMapper);
        LockstepOrderSink sink;
        var cap = CreateCaptainSL("The Salt Widow", keep, enemy, read, r1, out sink);
        cap.peaceActive = true;
        cap.hovelAvailable = true;
        cap.layerPlacementTick = 500;

        var hud = new E.PlayStateReturnData();
        hud.game_time = 500;
        hud.gold = 2000;
        hud.total_food = 200;
        hud.population = 12;
        hud.housing_cap = 16;
        hud.peasants_available_for_troops = 8;
        hud.resources[GoodWood] = 200;
        hud.resources[GoodStone] = 100;

        // Place Mill into in-flight settlementRequests (raw status -1) at pad (mx, my).
        var millPlan = new Plan("mill", 1, 40);
        int mx = keep.X, my = keep.Y;
        RequireSL(cap.LayerPlacement(millPlan, buildings, ref mx, ref my), "Mill must pick an initial pad");
        sink.NextMapStatus = -1;
        RequireSL(cap.TryFrontierSettlementBuild(millPlan, 500, &hud, own, null, mx, my, "in-flight mill"),
            "Mill submit must enter settlementRequests");
        int requestsBefore = sink.BuildRequests.Count;

        // 3A: Direct overlapping TryFrontierSettlementBuild for Bakery at exact same pad (mx, my) or +1,+1 MUST be blocked
        //     without issuing a native build call or triggering EstateBuildMiss!
        var bakeryPlan = new Plan("bakery", 2, 40);
        cap.events.Clear();
        RequireSL(!cap.TryFrontierSettlementBuild(bakeryPlan, 500, &hud, own, null, mx, my, "overlap exact"),
            "TryFrontierSettlementBuild must reject Bakery colliding with in-flight Mill pad");
        RequireSL(!cap.TryFrontierSettlementBuild(bakeryPlan, 500, &hud, own, null, mx + 2, my + 2, "overlap edge"),
            "TryFrontierSettlementBuild must reject Bakery overlapping in-flight Mill footprint edge");
        RequireSL(sink.BuildRequests.Count == requestsBefore && !cap.estateRetries.ContainsKey(Bakery),
            "In-flight collision rejection must neither call RequestBuild nor record EstateBuildMiss");

        // 3B: LayerPlacement for Bakery must automatically steer away from in-flight Mill pad (mx, my)!
        int bx = keep.X, by = keep.Y;
        RequireSL(cap.LayerPlacement(bakeryPlan, buildings, ref bx, ref by), "Bakery must find an alternate pad");
        RequireSL(Math.Abs(bx - mx) > 4 || Math.Abs(by - my) > 4,
            "LayerPlacement for Bakery (" + bx + "," + by + ") must not collide with in-flight Mill (" + mx + "," + my + ")");

        // 3C: Hovel LayerPlacement / IsValidHovelTile must also avoid in-flight Mill pad (mx, my)!
        var hovelPlan = new Plan("hovel", 10, 40);
        int hx = mx, hy = my;
        RequireSL(cap.LayerPlacement(hovelPlan, buildings, ref hx, ref hy) && (Math.Abs(hx - mx) > 3 || Math.Abs(hy - my) > 3),
            "Hovel LayerPlacement must steer away from in-flight Mill pad (" + mx + "," + my + "), got (" + hx + "," + hy + ")");

        // 3D: EstatePlacement must reject exact overlap with in-flight Mill!
        string estWhy;
        RequireSL(!cap.EstatePlacement(bakeryPlan, own, buildings, mx, my, read(mx, my), out estWhy),
            "EstatePlacement must reject pad overlapping in-flight settlementRequests entry");

        // 3E: Non-overlapping pad for Bakery succeeds cleanly in the same settlement window!
        RequireSL(cap.TryFrontierSettlementBuild(bakeryPlan, 500, &hud, own, null, bx, by, "clean alternate pad"),
            "Bakery on non-overlapping pad (" + bx + "," + by + ") must succeed alongside in-flight Mill");
        RequireSL(cap.settlementRequests.ContainsKey(Mill) && cap.settlementRequests.ContainsKey(Bakery),
            "Both non-overlapping Mill and Bakery must coexist in settlementRequests");

        // 3F: MercenaryPost in-flight 10x10 [-2..+7] protects its Q3 quadrant (+6,+6) against Hovel/Bakery overlap!
        var postPlan = new Plan("post", 1, 40);
        int px = 340, py = 340;
        RequireSL(cap.TryFrontierSettlementBuild(postPlan, 500, &hud, own, null, px, py, "in-flight merc post"),
            "MercenaryPost must enter settlementRequests at (340,340)");
        RequireSL(!cap.TryFrontierSettlementBuild(hovelPlan, 500, &hud, own, null, px + 6, py + 6, "hovel in post Q3"),
            "Hovel at (+6,+6) inside in-flight MercenaryPost 10x10 [-2..+7] Q3 must be blocked");
        RequireSL(cap.TryFrontierSettlementBuild(hovelPlan, 500, &hud, own, null, px + 12, py + 12, "hovel clear of post"),
            "Hovel at (+12,+12) outside in-flight MercenaryPost 10x10 [-2..+7] must succeed");

        // 3G: After in-flight Mill expires/clears, another building type can use (mx, my) cleanly!
        cap.settlementRequests.Remove(Mill);
        RequireSL(cap.EstatePlacement(new Plan("fletcher", 2, 40), own, buildings, mx, my, read(mx, my), out estWhy),
            "Once Mill leaves settlementRequests, (mx,my) must no longer be blocked as in-flight");
    }

    // -------------------------------------------------------------------------
    // 4. Exact DE 2.8.2 MAPPER_BARRACKS_WOOD (86, Mercenary Post) 10x10 [-2..+7] footprint
    // -------------------------------------------------------------------------
    private static void CheckMercenaryPostExactDe282Footprint10x10()
    {
        // 4A: Pure DE 2.8.2 footprint bounds & tile rules in CastleServicePolicy
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellSL(x, y), out t) ? t : OpenSL(140);
        };
        int cx = 630, cy = 444;
        RequireSL(CastleServicePolicy.MercenaryPostMinOffset == -2 && CastleServicePolicy.MercenaryPostMaxOffset == 7,
            "4A: DE 2.8.2 MAPPER_BARRACKS_WOOD (86) bounds must be exact four-quadrant 10x10 [-2..+7]");
        RequireSL(CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read),
            "4A: Uniform flat 10x10 [-2..+7] pad must be valid for MercenaryPost");

        // Obstructions in Q1 (+5,0), Q2 (0,+6), Q3 (+7,+7) — all missed by old 5x5 [-2..+2]!
        int[][] qOffsets = { new[] { 5, 0 }, new[] { 0, 6 }, new[] { 7, 7 }, new[] { 3, 3 } };
        foreach (var off in qOffsets) {
            tiles[CellSL(cx + off[0], cy + off[1])] = OpenSL(120); // height drop-off
            RequireSL(!CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read),
                "4A: Height drop-off at (" + off[0] + "," + off[1] + ") in 10x10 must reject MercenaryPost");
            tiles.Remove(CellSL(cx + off[0], cy + off[1]));
        }

        // Rock (0x0400), shrub (0x2000), organism, standing structure, elevation > 200, mineral in Q1..Q3 -> REJECT
        var rock = OpenSL(140); rock.logic_layer |= 0x0400;
        tiles[CellSL(cx + 7, cy + 7)] = rock;
        RequireSL(!CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read), "4A: Rock at (+7,+7) must reject MercenaryPost");
        tiles.Remove(CellSL(cx + 7, cy + 7));

        var shrub = OpenSL(140); shrub.logic_layer |= 0x2000;
        tiles[CellSL(cx + 0, cy + 5)] = shrub;
        RequireSL(!CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read), "4A: Shrub at (0,+5) must reject MercenaryPost");
        tiles.Remove(CellSL(cx + 0, cy + 5));

        var org = OpenSL(140); org.organism_layer = 3;
        tiles[CellSL(cx + 5, cy + 2)] = org;
        RequireSL(!CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read), "4A: organism_layer!=0 at (+5,+2) must reject MercenaryPost");
        tiles.Remove(CellSL(cx + 5, cy + 2));

        var high = OpenSL(201);
        for (int dx = -2; dx <= 7; dx++)
            for (int dy = -2; dy <= 7; dy++)
                tiles[CellSL(cx + dx, cy + dy)] = high;
        RequireSL(!CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read), "4A: Elevation > 200 must reject MercenaryPost");
        tiles.Clear();

        var iron = OpenSL(140); iron.town_iron = 10;
        tiles[CellSL(cx + 6, cy + 1)] = iron;
        RequireSL(!CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read), "4A: Iron deposit at (+6,+1) must reject MercenaryPost");
        tiles.Remove(CellSL(cx + 6, cy + 1));

        // Obstacles strictly outside [-2..+7] (-3 and +8) MUST NOT reject MercenaryPost!
        tiles[CellSL(cx - 3, cy)] = CliffSL(140);
        tiles[CellSL(cx, cy - 3)] = CliffSL(140);
        tiles[CellSL(cx + 8, cy)] = CliffSL(140);
        tiles[CellSL(cx, cy + 8)] = CliffSL(140);
        RequireSL(CastleServicePolicy.MercenaryPostFootprintValid(cx, cy, read),
            "4A: Obstacles strictly outside [-2..+7] (-3 and +8) must not reject MercenaryPost");

        // 4B: Crater Lake (630, 444) reproduction:
        //     Closer deceptive 5x5/6x6 flat pad (where Mill succeeds cleanly!) vs farther true 10x10 [-2..+7] pad.
        //     MercenaryPost MUST reject the deceptive 5x5/6x6 pad and choose the true 10x10 pad in:
        //       - LayerPlacement (layered)
        //       - LayerPlacement (unlayered)
        //       - FindInitialRecruitSite (layered)
        //       - FindInitialRecruitSite (unlayered)
        var clTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> clRead = (x, y) => {
            E.LogicDebugInfo t;
            return clTiles.TryGetValue(CellSL(x, y), out t) ? t : CliffSL(180);
        };
        // Sloped interior [288..314, 288..314] (prevents inner 10x10 barracks/post)
        for (int x = 288; x <= 314; x++)
            for (int y = 288; y <= 314; y++)
                clTiles[CellSL(x, y)] = OpenSL((byte)(180 - ((x + y) % 3) * 2));
        // Walkable ramp south from gate (303, 315)
        for (int x = 301; x <= 306; x++) {
            for (int y = 315; y <= 324; y++)
                clTiles[CellSL(x, y)] = OpenSL((byte)(180 - (y - 314) * 3));
            for (int y = 325; y <= 345; y++)
                clTiles[CellSL(x, y)] = OpenSL(148);
        }
        // Deceptive closer 6x6 flat shelf [309..314, 327..332] at height 150 (drops to 120 at x>=315 / y>=333),
        // clear of the gate outlet (across<=4 -> x<=307, along<=11 -> y<=326) and connected to the ramp via x=307..308.
        // Mill (3x3) and old 5x5 MercenaryPost accept cursor (312, 330), but native DE 2.8.2 10x10 MercenaryPost rejects it!
        for (int x = 307; x <= 308; x++)
            for (int y = 327; y <= 335; y++)
                clTiles[CellSL(x, y)] = OpenSL(148);
        for (int x = 309; x <= 317; x++)
            for (int y = 327; y <= 335; y++)
                clTiles[CellSL(x, y)] = OpenSL((byte)((x <= 314 && y <= 332) ? 150 : (y <= 333 ? 120 : 148)));
        // Genuine exact 10x10 flat terrace [307..316, 336..345] at height 150 -> cursor (309, 338) covers [-2..+7]!
        for (int x = 307; x <= 316; x++)
            for (int y = 336; y <= 345; y++)
                clTiles[CellSL(x, y)] = OpenSL(150);

        var clKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 300, Y = 300 };
        var clEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 120, Y = 120 };
        var clBuildings = new List<Building>();
        PaintKeepAndDoorsSL(clTiles, clBuildings, clKeep, 100, 180);
        clBuildings.Add(clEnemy);
        var clOwn = clBuildings.Where(b => b.Owner == 1).ToList();
        var clR1 = BuildBoxPlanSL(clKeep, 287, 315, 287, 315, 303, 315, GateNorthSouthMapper);

        LockstepOrderSink clSink;
        var clCap = CreateCaptainSL("The Copper Rider", clKeep, clEnemy, clRead, clR1, out clSink);
        clCap.peaceActive = true;
        clCap.layerPlacementTick = 2000;

        // Verify precondition: deceptive shelf (312, 330) passes 5x5 FlatServiceFootprint (Mill fits!) but FAILS MercenaryPost 10x10!
        RequireSL(CastleServicePolicy.FlatServiceFootprint(312, 330, clRead, -2, 2) &&
            !CastleServicePolicy.MercenaryPostFootprintValid(312, 330, clRead),
            "4B precondition: deceptive 5x5 shelf (312,330) must pass 5x5 check but fail DE 2.8.2 10x10 MercenaryPost check");

        // Mill (3x3) still accepts the closer 6x6 shelf (312, 330) (reproducing Crater Lake where Mill succeeded
        // on the exact site where MercenaryPost failed), while MercenaryPost rejects (312, 330) and picks (309, 338).
        var millPlanCL = new Plan("mill", 1, 40);
        int mlx = clKeep.X, mly = clKeep.Y;
        string millWhy;
        RequireSL(clCap.LayerPlacement(millPlanCL, clBuildings, ref mlx, ref mly, (x, y) => x == 312 && y == 330) &&
            mlx == 312 && mly == 330 && clCap.EstatePlacement(millPlanCL, clOwn, clBuildings, 312, 330, clRead(312, 330), out millWhy),
            "4B: Mill must still succeed on the closer 6x6 shelf (312,330), got (" + mlx + "," + mly + ")");

        var postPlan = new Plan("post", 1, 40);
        int lpx = clKeep.X, lpy = clKeep.Y;
        RequireSL(clCap.LayerPlacement(postPlan, clBuildings, ref lpx, ref lpy) && lpx == 309 && lpy == 338,
            "4B: Layered LayerPlacement for MercenaryPost must reject deceptive 5x5 shelf and pick 10x10 pad (309,338), got (" + lpx + "," + lpy + ")");

        var initLayered = clCap.FindInitialRecruitSite(postPlan, 2000, 22, clOwn, clBuildings);
        RequireSL(initLayered != null && initLayered.X == 309 && initLayered.Y == 338,
            "4B: Layered FindInitialRecruitSite for MercenaryPost must reject 5x5 shelf and pick 10x10 pad (309,338), got " +
            (initLayered == null ? "null" : initLayered.X + "," + initLayered.Y));

        // Unlayered MercenaryPost checks (before Ring 1 exists)
        LockstepOrderSink ulSink;
        var ulCap = CreateCaptainSL("The Copper Rider", clKeep, clEnemy, clRead, null, out ulSink);
        ulCap.peaceActive = true;
        int ulBadX = 312, ulBadY = 330;
        RequireSL(!ulCap.LayerPlacement(postPlan, clBuildings, ref ulBadX, ref ulBadY),
            "4B: Unlayered LayerPlacement must reject deceptive 5x5 shelf (312,330) for MercenaryPost");
        int ulGoodX = 309, ulGoodY = 338;
        RequireSL(ulCap.LayerPlacement(postPlan, clBuildings, ref ulGoodX, ref ulGoodY),
            "4B: Unlayered LayerPlacement must accept true 10x10 pad (309,338) for MercenaryPost");

        // Unlayered FindInitialRecruitSite: flat terrain with deceptive closer 5x5 shelf at (311, 303)
        // (height drops at x=314 -> +3) vs true 10x10 pad at (319, 303).
        var ulTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> ulRead = (x, y) => {
            E.LogicDebugInfo t;
            return ulTiles.TryGetValue(CellSL(x, y), out t) ? t : OpenSL(140);
        };
        var ulBuildings = new List<Building>();
        PaintKeepAndDoorsSL(ulTiles, ulBuildings, clKeep, 100, 140);
        ulBuildings.Add(clEnemy);
        // Drop-off at x=314..315, y=300..308 ruins Q1 of closer cursor (311, 303) while leaving [-2..+2] = [309..313] flat!
        for (int x = 314; x <= 315; x++)
            for (int y = 300; y <= 308; y++)
                ulTiles[CellSL(x, y)] = OpenSL(120);
        // Also paint drop-off on west/north/south closer pads so (319, 303) is cleanly tested, or simply check chosen site is valid 10x10!
        LockstepOrderSink ulSink2;
        var ulCap2 = CreateCaptainSL("The Copper Rider", clKeep, clEnemy, ulRead, null, out ulSink2);
        ulCap2.peaceActive = true;
        var ulOwn = ulBuildings.Where(b => b.Owner == 1).ToList();
        var initUnlayered = ulCap2.FindInitialRecruitSite(postPlan, 2000, 24, ulOwn, ulBuildings);
        RequireSL(initUnlayered != null &&
            CastleServicePolicy.MercenaryPostFootprintValid(initUnlayered.X, initUnlayered.Y, ulRead),
            "4B: Unlayered FindInitialRecruitSite for MercenaryPost must only select a valid 10x10 [-2..+7] pad, got " +
            (initUnlayered == null ? "null" : initUnlayered.X + "," + initUnlayered.Y));
        RequireSL(!(initUnlayered.X == 311 && initUnlayered.Y == 303),
            "4B: Unlayered FindInitialRecruitSite must reject deceptive 5x5 shelf (311,303)");

        // 4C: StockpileExpansionBlocked & BuildingFootprintBounds must protect full [-2..+7] for MercenaryPost!
        int minOff, maxOff;
        BuildingFootprintBounds(MercenaryPost, out minOff, out maxOff);
        RequireSL(minOff == -2 && maxOff == 7,
            "4C: BuildingFootprintBounds(MercenaryPost) must be [-2..+7], got [" + minOff + ".." + maxOff + "]");

        var spTiles = new HashSet<int> { CellSL(350, 350) };
        RequireSL(clCap.StockpileExpansionBlocked(MercenaryPost, 343, 343, clBuildings, spTiles),
            "4C: MercenaryPost at (343,343) whose Q3 (+7,+7)=(350,350) hits Stockpile #2 reserve must be blocked");
        RequireSL(!clCap.StockpileExpansionBlocked(MercenaryPost, 342, 342, clBuildings, spTiles),
            "4C: MercenaryPost at (342,342) whose max (+7,+7)=(349,349) clears (350,350) must not be blocked");
    }
}
