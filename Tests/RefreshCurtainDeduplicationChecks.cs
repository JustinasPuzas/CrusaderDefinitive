using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class RefreshCurtainDeduplicationChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: RefreshCurtainDeduplicationChecks (1: DemoteUnbuildableTowerToCurtainWall -> RestoreContourWallsForRemovedTower -> RefreshCurtain overlapping TowerAccess/contour + repeated demotions, 2: RefreshCurtain deterministic duplicate merge & CurtainWork deduplication, 3: Ring1/Ring2/Ring3/Union/Outpost zero-duplicate plans, 4: TryBypass/ReplaceWalls + TryRelocateFailedTowerStair + Export/Import/SyncFrontierWalls deduplication, 5: Duplicate Building.Id dictionary hardening).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckRefreshCurtainDeduplication();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class RegC42OrderSink : INativeOrderSink
    {
        public int GameAction(int action, int structureId, int value, int value2) { return 1; }
        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckRefreshCurtainDeduplication()
    {
        CheckDemoteTowerWithOverlappingTowerAccessAndRepeatedDemotions();
        CheckRefreshCurtainDeterministicMergeAndCurtainWorkDedup();
        CheckSteppedContourPlansStayDuplicateFree();
        CheckBypassRelocateAndSyncImportExportStayDuplicateFree();
        CheckAuditedBuildingDictionariesSurviveDuplicateIds();
    }

    private static void RequireC42(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("c428c277 check failed: " + reason);
    }

    private static int CellC42(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo OpenC42(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo WallC42(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo StairC42(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 40, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo RockC42(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0400
        };
    }

    private static E.LogicDebugInfo TreeSlopeC42(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000 | 0x1000 | 0x0008
        };
    }

    private static void PaintBlockC42(Dictionary<int, E.LogicDebugInfo> tiles, int id, int x, int y, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[CellC42(x + dx, y + dy)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void PaintKeepAndDoorsC42(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int doorIdBase)
    {
        buildings.Add(keep);
        PaintBlockC42(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var door = new Building { Id = doorIdBase, Owner = keep.Owner, Type = 73, X = keep.X + 3, Y = keep.Y + 8 };
        buildings.Add(door);
        tiles[CellC42(door.X, door.Y)] = new E.LogicDebugInfo {
            structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
        };
    }

    private static void PaintGateC42(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, int mapper, int cx, int cy)
    {
        bool ew = mapper == GateEastWestMapper || mapper == LargeGateEastWestMapper;
        int half = TeamEnclosure.GateHalfExtent(mapper);
        int link = ew ? (0x04 | 0x40) : (0x01 | 0x10);
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++) {
                bool lane = ew ? dy == 0 : dx == 0;
                tiles[CellC42(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id, path_connection_layer = 1,
                    path_linkage_layer = lane ? link : 0,
                    height_layer = 98, default_height_layer = 8,
                    wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
    }

    private static void MaterializePlanSitesC42(TeamEnclosure plan, int seat, Dictionary<int, E.LogicDebugInfo> tiles,
        List<Building> buildings, ref int nextId, Func<TeamEnclosure.Site, bool> skipPredicate = null)
    {
        foreach (var s in plan.Sites) {
            if (skipPredicate != null && skipPredicate(s)) continue;
            if (IsStoneGateMapper(s.Mapper)) {
                int half = TeamEnclosure.GateHalfExtent(s.Mapper);
                int gType = TeamEnclosure.IsLargeGateMapper(s.Mapper) ? 133 : InnerGate;
                var gb = new Building { Id = nextId++, Owner = seat, Type = gType, X = s.X - half, Y = s.Y - half };
                buildings.Add(gb);
                PaintGateC42(tiles, gb, s.Mapper, s.X, s.Y);
            } else if (CastleTowerMapper(s.Mapper)) {
                int lo = (s.Mapper == SquareTowerMapper || s.Mapper == RoundTowerMapper) ? -3 : -1;
                int span = (s.Mapper == SquareTowerMapper || s.Mapper == RoundTowerMapper) ? 6 : 3;
                var tb = new Building { Id = nextId++, Owner = seat, Type = TowerStructureForMapper(s.Mapper), X = s.X + lo, Y = s.Y + lo };
                buildings.Add(tb);
                PaintBlockC42(tiles, tb.Id, tb.X, tb.Y, span, span);
            } else if (s.Mapper == WallMapper) {
                tiles[CellC42(s.X, s.Y)] = WallC42(seat);
            } else if (s.Mapper == StairMapper) {
                int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                for (int i = 0; i <= len; i++)
                    tiles[CellC42(s.X + i * sdx, s.Y + i * sdy)] = StairC42(seat);
            }
        }
    }

    private static Captain CreateCaptainC42(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure plan = null, int[] builders = null)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, val);
        };
        set("seat", keep.Owner);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("home", keep);
        set("enemy", enemyKeep);
        set("layerTerrain", read);
        set("castleTerrain", read);
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("mineralTerrain", read);
        set("riderTerrain", read);
        set("mapMin", 0);
        set("mapMax", 400);
        set("sharedDistance", 96);
        set("alliedLords", new HashSet<int>());
        set("frontierBuilders", builders ?? new[] { keep.Owner });
        set("previousPerimeters", new List<TeamEnclosure>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("layerObservedSites", new HashSet<string>());
        set("counts", new Dictionary<int, int>());
        set("events", new List<object>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("wallRequests", new Dictionary<int, string>());
        set("playerOrders", new PlayerOrders(keep.Owner, new RegC42OrderSink()));
        if (plan != null) {
            cap.shared = plan;
            cap.curtain = cap.CurtainWork().Select(LocalSite).ToList();
        }
        return cap;
    }

    private static void RequireNoDuplicateEnclosureSites(TeamEnclosure plan, string label)
    {
        RequireC42(plan != null && plan.Sites != null, label + ": plan/Sites must be non-null");
        var seen = new HashSet<Tuple<int, int, int>>();
        foreach (var s in plan.Sites) {
            var key = Tuple.Create(s.X, s.Y, s.Mapper);
            RequireC42(seen.Add(key), label + ": duplicate shared.Sites key (" + s.X + "," + s.Y + "," + s.Mapper + ")");
        }
    }

    private static void RequireNoDuplicateCurtainSites(List<Site> curtainList, string label)
    {
        RequireC42(curtainList != null, label + ": curtain must be non-null");
        var seen = new HashSet<Tuple<int, int, int>>();
        foreach (var s in curtainList) {
            var key = Tuple.Create(s.X, s.Y, s.Mapper);
            RequireC42(seen.Add(key), label + ": duplicate curtain key (" + s.X + "," + s.Y + "," + s.Mapper + ")");
        }
    }

    // =========================================================================
    // 1. Live Crash Reproduction (Border Patrol Stage 2 tick ~16,420):
    //    DemoteUnbuildableTowerToCurtainWall -> RestoreContourWallsForRemovedTower -> RefreshCurtain()
    //    with overlapping TowerAccess wall on contour inside removed tower footprint + repeated demotions!
    // =========================================================================
    private static void CheckDemoteTowerWithOverlappingTowerAccessAndRepeatedDemotions()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };

        // Border Patrol 400x400 style Orchard 1v2 Ring 1 -> Ring 2 setup
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 180 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsC42(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        buildings.Add(sp1);
        PaintBlockC42(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);

        // Obstructions near Ring 2 contour (Border Patrol rim pattern)
        for (int ty = 172; ty <= 188; ty++) tiles[CellC42(150, ty)] = TreeSlopeC42();

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        RequireC42(r1 != null, "1A: PlanRing1 must succeed");
        RequireNoDuplicateEnclosureSites(r1, "1A PlanRing1");

        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, scratch, 400);
        RequireC42(r2 != null && r2.PlanStage == 2, "1A: PlanRing2 must succeed");
        RequireNoDuplicateEnclosureSites(r2, "1A PlanRing2");

        var towers = r2.Sites.Where(s => CastleTowerMapper(s.Mapper)).ToList();
        RequireC42(towers.Count >= 2, "1A: PlanRing2 must have >= 2 towers for overlapping + repeated demotion test");

        var towerA = towers.FirstOrDefault(t => r2.TowerCoversContourGap(t.X, t.Y, t.Mapper, buildings, read)) ?? towers[0];
        var towerB = towers.First(t => t != towerA);

        // Find a contour tile inside towerA's footprint where RestoreContourWallsForRemovedTower will restore a wall.
        int loA = (towerA.Mapper == SquareTowerMapper || towerA.Mapper == RoundTowerMapper) ? -3 : -1;
        int hiA = (towerA.Mapper == SquareTowerMapper || towerA.Mapper == RoundTowerMapper) ? 2 : 1;
        int overlapX = -1, overlapY = -1;
        for (int dx = loA; dx <= hiA && overlapX < 0; dx++) {
            for (int dy = loA; dy <= hiA; dy++) {
                int tx = towerA.X + dx, ty = towerA.Y + dy;
                if (!r2.IsContourTile(tx, ty)) continue;
                if (r2.Sites.Any(s => s.X == tx && s.Y == ty)) continue;
                overlapX = tx; overlapY = ty; break;
            }
        }
        RequireC42(overlapX >= 0, "1A: Expected at least one uncovered contour tile inside towerA footprint");

        // Inject an active TowerAccess wall belonging to towerB right onto (overlapX, overlapY) on towerA's contour!
        // Before fix: RestoreContourWallsForRemovedTower only checked !s.TowerAccess, inserting a DUPLICATE (overlapX, overlapY, 25),
        // which poisoned curtain on the 1st RefreshCurtain and crashed with ArgumentException on the 2nd RefreshCurtain!
        var overlappingAccess = new TeamEnclosure.Site {
            X = overlapX, Y = overlapY, Mapper = WallMapper, TowerAccess = true, ForTower = towerB
        };
        r2.Sites.Add(overlappingAccess);

        var cap = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r2);
        cap.previousPerimeters.Add(r1);
        cap.ringStage = 2;

        // First demotion: demote towerA -> restores contour walls (must promote overlappingAccess in-place, ZERO duplicates!)
        var localTowerA = cap.curtain.First(s => s.Mapper == towerA.Mapper && s.X == towerA.X && s.Y == towerA.Y);
        bool demotedA = cap.DemoteUnbuildableTowerToCurtainWall(16420, localTowerA, buildings, read);
        RequireC42(demotedA, "1A: DemoteUnbuildableTowerToCurtainWall(towerA) must succeed");
        RequireNoDuplicateEnclosureSites(r2, "1A after demote towerA");
        RequireNoDuplicateCurtainSites(cap.curtain, "1A curtain after demote towerA");

        var promotedShared = r2.Sites.Where(s => s.Mapper == WallMapper && s.X == overlapX && s.Y == overlapY).ToList();
        RequireC42(promotedShared.Count == 1 && !promotedShared[0].TowerAccess && promotedShared[0].ForTower == null,
            "1A: Overlapping TowerAccess wall must be promoted in-place to plain contour wall with ForTower=null");
        var promotedCurtain = cap.curtain.Where(s => s.Mapper == WallMapper && s.X == overlapX && s.Y == overlapY).ToList();
        RequireC42(promotedCurtain.Count == 1 && !promotedCurtain[0].TowerAccess,
            "1A: Curtain entry for promoted contour wall must be unique and have TowerAccess=false");

        // Second demotion (repeated demotion!) + explicit RefreshCurtain(): MUST NOT throw ArgumentException!
        // Also verifies that demoting towerB does NOT delete the promoted contour wall at (overlapX, overlapY)!
        var localTowerB = cap.curtain.First(s => s.Mapper == towerB.Mapper && s.X == towerB.X && s.Y == towerB.Y);
        bool demotedB = cap.DemoteUnbuildableTowerToCurtainWall(16430, localTowerB, buildings, read);
        RequireC42(demotedB, "1B: Second DemoteUnbuildableTowerToCurtainWall(towerB) must succeed without ArgumentException");
        cap.RefreshCurtain();
        RequireNoDuplicateEnclosureSites(r2, "1B after demote towerB");
        RequireNoDuplicateCurtainSites(cap.curtain, "1B curtain after demote towerB");

        RequireC42(r2.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X == overlapX && s.Y == overlapY),
            "1B: Demoting towerB must NOT delete the contour wall promoted at (" + overlapX + "," + overlapY + ")");

        // Materialize all remaining Ring 2 sites and verify intact physical sealing (IsClosed && LayerSealed)
        int nextId = 600;
        MaterializePlanSitesC42(r2, 1, tiles, buildings, ref nextId);
        RequireC42(r2.IsClosed(buildings, read), "1B: Ring 2 must report IsClosed=true after repeated tower demotions");
        RequireC42(r2.LayerSealed(buildings, read), "1B: Ring 2 must report LayerSealed=true after repeated tower demotions");
    }

    // =========================================================================
    // 2. RefreshCurtain() deterministic merge & CurtainWork() deduplication
    // =========================================================================
    private static void CheckRefreshCurtainDeterministicMergeAndCurtainWorkDedup()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 180 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsC42(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        buildings.Add(sp1);
        PaintBlockC42(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);

        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        RequireC42(r1 != null, "2: PlanRing1 must succeed");

        var plainWall = r1.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess);
        var accessWall = r1.Sites.First(s => s.Mapper == WallMapper && s.TowerAccess);

        // 2A: Test both insertion orders of duplicate entries in cap.curtain before RefreshCurtain()
        for (int order = 0; order < 2; order++) {
            var cap = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r1);
            cap.curtain.RemoveAll(s => s.Mapper == WallMapper && s.X == plainWall.X && s.Y == plainWall.Y);
            var dupConfirmed = new Site {
                X = plainWall.X, Y = plainWall.Y, Mapper = WallMapper,
                Confirmed = true, Tries = 1, TowerAccess = false, LastAttempt = 500, Next = 1700
            };
            var dupRetried = new Site {
                X = plainWall.X, Y = plainWall.Y, Mapper = WallMapper,
                Confirmed = false, Tries = 4, TowerAccess = true, LastAttempt = 650, Next = 900
            };
            if (order == 0) { cap.curtain.Add(dupConfirmed); cap.curtain.Add(dupRetried); }
            else { cap.curtain.Add(dupRetried); cap.curtain.Add(dupConfirmed); }

            // Also test equal-Confirmed/Tries duplicate on active TowerAccess site
            cap.curtain.RemoveAll(s => s.Mapper == WallMapper && s.X == accessWall.X && s.Y == accessWall.Y);
            var taInactive = new Site {
                X = accessWall.X, Y = accessWall.Y, Mapper = WallMapper,
                Confirmed = false, Tries = 2, TowerAccess = false, LastAttempt = 220, Next = 580
            };
            var taActive = new Site {
                X = accessWall.X, Y = accessWall.Y, Mapper = WallMapper,
                Confirmed = false, Tries = 2, TowerAccess = true, LastAttempt = 180, Next = 540
            };
            if (order == 0) { cap.curtain.Add(taInactive); cap.curtain.Add(taActive); }
            else { cap.curtain.Add(taActive); cap.curtain.Add(taInactive); }

            cap.RefreshCurtain();
            RequireNoDuplicateCurtainSites(cap.curtain, "2A order=" + order);

            var mergedPlain = cap.curtain.Single(s => s.Mapper == WallMapper && s.X == plainWall.X && s.Y == plainWall.Y);
            RequireC42(mergedPlain.Confirmed && mergedPlain.Tries == 4 &&
                mergedPlain.LastAttempt == 650 && mergedPlain.Next == 1700 && !mergedPlain.TowerAccess,
                "2A order=" + order + ": merged plain wall state mismatch (Conf=" + mergedPlain.Confirmed +
                " Tries=" + mergedPlain.Tries + " Last=" + mergedPlain.LastAttempt + " Next=" + mergedPlain.Next +
                " TA=" + mergedPlain.TowerAccess + ")");

            var mergedTa = cap.curtain.Single(s => s.Mapper == WallMapper && s.X == accessWall.X && s.Y == accessWall.Y);
            RequireC42(!mergedTa.Confirmed && mergedTa.Tries == 2 &&
                mergedTa.LastAttempt == 220 && mergedTa.Next == 580 && mergedTa.TowerAccess,
                "2A order=" + order + ": merged TowerAccess wall state mismatch");
        }

        // 2B: Even if a caller manually inserts duplicate (X,Y,25) entries directly into shared.Sites
        //     (TowerAccess=true before TowerAccess=false), BOTH CurtainWork() and RefreshCurtain() deduplicate
        //     and prefer the plain contour wall (!TowerAccess)!
        var capDirty = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r1);
        r1.Sites.Insert(0, new TeamEnclosure.Site { X = plainWall.X, Y = plainWall.Y, Mapper = WallMapper, TowerAccess = true });
        var workMatches = capDirty.CurtainWork().Where(s => s.Mapper == WallMapper && s.X == plainWall.X && s.Y == plainWall.Y).ToList();
        RequireC42(workMatches.Count == 1 && !workMatches[0].TowerAccess,
            "2B: CurtainWork() must deduplicate shared.Sites duplicates and keep !TowerAccess plain wall");
        capDirty.curtain = null;
        capDirty.RefreshCurtain();
        RequireNoDuplicateCurtainSites(capDirty.curtain, "2B null curtain RefreshCurtain");
        var rebuiltPlain = capDirty.curtain.Single(s => s.Mapper == WallMapper && s.X == plainWall.X && s.Y == plainWall.Y);
        RequireC42(!rebuiltPlain.TowerAccess, "2B: Rebuilt curtain must keep plain wall (!TowerAccess)");
        r1.DeduplicateSites();
        RequireNoDuplicateEnclosureSites(r1, "2B after DeduplicateSites");
    }

    // =========================================================================
    // 3. Stepped min-cut contours: PlanRing1 / PlanRing2 / PlanRing3 /
    //    PlanAlliedUnionRing2 / PlanResourceOutpost must never emit duplicate Sites
    // =========================================================================
    private static void CheckSteppedContourPlansStayDuplicateFree()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 180 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsC42(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        buildings.Add(sp1);
        PaintBlockC42(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);

        // Carve stepped rock outcrops around expected Ring 2 perimeter to force concave/stepped min-cut contours!
        for (int s = 0; s < 3; s++) {
            for (int dx = 0; dx < 5; dx++)
                for (int dy = 0; dy < 5; dy++)
                    tiles[CellC42(215 + s * 4 + dx, 158 + s * 8 + dy)] = RockC42();
        }
        for (int tx = 148; tx <= 156; tx++)
            for (int ty = 152; ty <= 160; ty++)
                tiles[CellC42(tx, ty)] = RockC42();

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        RequireC42(r1 != null, "3: PlanRing1 must succeed");
        RequireNoDuplicateEnclosureSites(r1, "3 PlanRing1");

        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, scratch, 400);
        RequireC42(r2 != null, "3: PlanRing2 must succeed on stepped rock contour");
        RequireNoDuplicateEnclosureSites(r2, "3 PlanRing2 stepped contour");

        // Demoting every unbuilt tower in r2 sequentially must never throw and must keep r2 duplicate-free
        var cap = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r2);
        foreach (var tw in r2.Sites.Where(s => CastleTowerMapper(s.Mapper)).ToList()) {
            var localTw = cap.curtain.FirstOrDefault(s => s.Mapper == tw.Mapper && s.X == tw.X && s.Y == tw.Y);
            if (localTw != null)
                cap.DemoteUnbuildableTowerToCurtainWall(20000, localTw, buildings, read);
            RequireNoDuplicateEnclosureSites(r2, "3 r2 after demote " + tw.X + "," + tw.Y);
            RequireNoDuplicateCurtainSites(cap.curtain, "3 curtain after demote " + tw.X + "," + tw.Y);
        }

        // Materialize r2 and verify PlanRing3 is also duplicate-free
        var r3Tiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        var r3Buildings = new List<Building>(buildings);
        Func<int, int, E.LogicDebugInfo> r3Read = (x, y) => {
            E.LogicDebugInfo t;
            return r3Tiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        int nextId = 700;
        MaterializePlanSitesC42(r2, 1, r3Tiles, r3Buildings, ref nextId);
        var r3 = TeamEnclosure.PlanRing3(new List<Building> { keep }, enemy, r3Buildings, r3Read, r1, r2, scratch, 400);
        if (r3 != null) RequireNoDuplicateEnclosureSites(r3, "3 PlanRing3");

        // Allied Union Ring 2 (two close allies) must also be duplicate-free
        var allyTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> allyRead = (x, y) => {
            E.LogicDebugInfo t;
            return allyTiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        var k1 = new Building { Id = 1, Owner = 1, Type = 41, X = 292, Y = 390 };
        var k2 = new Building { Id = 2, Owner = 2, Type = 41, X = 324, Y = 359 };
        var foe = new Building { Id = 3, Owner = 3, Type = 41, X = 120, Y = 120 };
        var allyBlds = new List<Building>();
        PaintKeepAndDoorsC42(allyTiles, allyBlds, k1, 100);
        PaintKeepAndDoorsC42(allyTiles, allyBlds, k2, 110);
        allyBlds.Add(foe);
        var r1A = TeamEnclosure.PlanRing1(new List<Building> { k1 }, foe, allyBlds, allyRead, 800, new List<Building> { k1, k2 });
        var r1B = TeamEnclosure.PlanRing1(new List<Building> { k2 }, foe, allyBlds, allyRead, 800, new List<Building> { k1, k2 });
        RequireC42(r1A != null && r1B != null, "3: Allied Ring 1 plans must succeed");
        RequireNoDuplicateEnclosureSites(r1A, "3 Allied r1A");
        RequireNoDuplicateEnclosureSites(r1B, "3 Allied r1B");
        var unionR2 = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { k1, k2 }, foe, allyBlds, allyRead,
            new[] { r1A, r1B }, scratch, 800);
        RequireC42(unionR2 != null, "3: PlanAlliedUnionRing2 must succeed");
        RequireNoDuplicateEnclosureSites(unionR2, "3 PlanAlliedUnionRing2");

        // Resource Outpost (Phase 5) must also be duplicate-free
        var outTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> outRead = (x, y) => {
            E.LogicDebugInfo t;
            return outTiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        for (int dx = 0; dx < 8; dx++)
            for (int dy = 0; dy < 8; dy++)
                outTiles[CellC42(260 + dx, 180 + dy)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 8, default_height_layer = 8,
                    logic_layer = 0x8000, town_stone_value = 1
                };
        var quarry = new Building { Id = 80, Owner = 1, Type = Quarry, X = 260, Y = 180 };
        var outBlds = new List<Building>(buildings) { quarry };
        PaintBlockC42(outTiles, quarry.Id, quarry.X, quarry.Y, 6, 6);
        TeamEnclosure.OutpostBlueprintInfo outInfo;
        HashSet<int> outRoads;
        var outpost = TeamEnclosure.PlanResourceOutpost(keep, new List<Building> { quarry }, enemy, outBlds, outRead,
            new[] { r1 }, out outInfo, out outRoads, null, scratch, 400);
        if (outpost != null) RequireNoDuplicateEnclosureSites(outpost, "3 PlanResourceOutpost");
    }

    // =========================================================================
    // 4. TryBypass/ReplaceWalls (plus rollback), TryRelocateFailedTowerStair,
    //    and Export/Import/SyncFrontierWalls stay duplicate-free
    // =========================================================================
    private static void CheckBypassRelocateAndSyncImportExportStayDuplicateFree()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 180 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsC42(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        buildings.Add(sp1);
        PaintBlockC42(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);

        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        RequireC42(r1 != null, "4: PlanRing1 must succeed");

        // 4A: TryBypass / ReplaceWalls landing on an existing TowerAccess wall must promote in-place,
        //     clear ForTower, produce zero duplicates, and survive RefreshCurtain()!
        var capBypass = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r1);
        // Find a straight-side plain wall tile away from corners, gates, and towers
        var gates = r1.Sites.Where(s => IsStoneGateMapper(s.Mapper)).ToList();
        var r1Towers = r1.Sites.Where(s => CastleTowerMapper(s.Mapper)).ToList();
        var targetWall = r1.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            gates.All(g => SupportDistance(s.X, s.Y, g.X, g.Y) >= 8) &&
            r1Towers.All(t => SupportDistance(s.X, s.Y, t.X, t.Y) >= 8));
        // Block targetWall with a tree+slope so TryBypass detours 1 tile outward (or inward)
        tiles[CellC42(targetWall.X, targetWall.Y)] = TreeSlopeC42();
        // Place a TowerAccess site 1 tile on both perpendicular sides of targetWall to ensure bypass hits it
        int minX = r1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).Min(s => s.X);
        int maxX = r1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).Max(s => s.X);
        int outDx = targetWall.X == minX ? -1 : targetWall.X == maxX ? 1 : 0;
        int outDy = outDx != 0 ? 0 : (targetWall.Y == r1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).Min(s => s.Y) ? -1 : 1);
        var hostTower = r1Towers[0];
        var detourTa = new TeamEnclosure.Site {
            X = targetWall.X + outDx, Y = targetWall.Y + outDy,
            Mapper = WallMapper, TowerAccess = true, ForTower = hostTower
        };
        r1.Sites.Add(detourTa);
        capBypass.RefreshCurtain();
        bool bypassed = r1.TryBypass(targetWall.X, targetWall.Y, buildings, read);
        RequireC42(bypassed, "4A: TryBypass must succeed around blocked wall tile");
        capBypass.RefreshCurtain();
        RequireNoDuplicateEnclosureSites(r1, "4A after TryBypass");
        RequireNoDuplicateCurtainSites(capBypass.curtain, "4A curtain after TryBypass");
        var detourSite = r1.Sites.Single(s => s.Mapper == WallMapper && s.X == detourTa.X && s.Y == detourTa.Y);
        RequireC42(!detourSite.TowerAccess && detourSite.ForTower == null,
            "4A: Bypass detour tile promoted from TowerAccess must clear TowerAccess and ForTower");

        // 4B: TryRelocateFailedTowerStair must never insert duplicate wall or stair sites!
        var r1Reloc = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        // Reset targetWall tile back to open so relocation has room
        tiles.Remove(CellC42(targetWall.X, targetWall.Y));
        var capReloc = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r1Reloc);
        var sqPost = r1Reloc.Sites.First(s => s.Mapper == SquareTowerMapper);
        var origStair = r1Reloc.Sites.First(s => s.Mapper == StairMapper && s.ForTower == sqPost);
        var sqBld = new Building { Id = 400, Owner = 1, Type = SquareTower, X = sqPost.X - 3, Y = sqPost.Y - 3 };
        var relocBlds = new List<Building>(buildings) { sqBld };
        var relocOwn = relocBlds.Where(b => b.Owner == 1).ToList();
        var localStair = capReloc.curtain.First(s => s.Mapper == StairMapper && s.X == origStair.X && s.Y == origStair.Y);
        localStair.Tries = 4;
        bool relocated = capReloc.TryRelocateFailedTowerStair(5000, localStair, relocOwn, relocBlds, read);
        RequireC42(relocated, "4B: TryRelocateFailedTowerStair must succeed");
        RequireNoDuplicateEnclosureSites(r1Reloc, "4B after TryRelocateFailedTowerStair");
        RequireNoDuplicateCurtainSites(capReloc.curtain, "4B curtain after TryRelocateFailedTowerStair");
        capReloc.RefreshCurtain();
        RequireNoDuplicateCurtainSites(capReloc.curtain, "4B curtain after second RefreshCurtain");

        // 4B2: TryShiftBlockedGate with an overlapping TowerAccess wall on the vacated gate aperture must promote
        //      in-place with zero duplicates and survive RefreshCurtain()!
        var r1GateShift = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        RequireC42(r1GateShift != null, "4B2: PlanRing1 must succeed");
        var shiftGate = r1GateShift.Sites.First(s => IsStoneGateMapper(s.Mapper));
        var shiftTower = r1GateShift.Sites.First(s => CastleTowerMapper(s.Mapper));
        var vacatedAccess = new TeamEnclosure.Site {
            X = shiftGate.X, Y = shiftGate.Y, Mapper = WallMapper, TowerAccess = true, ForTower = shiftTower
        };
        r1GateShift.Sites.Add(vacatedAccess);
        var capShift = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r1GateShift);
        int shiftedX, shiftedY;
        bool shifted = r1GateShift.TryShiftBlockedGate(shiftGate.X, shiftGate.Y, shiftGate.Mapper, buildings, read,
            (cx, cy) => cx == shiftGate.X && cy == shiftGate.Y, out shiftedX, out shiftedY);
        RequireC42(shifted, "4B2: TryShiftBlockedGate must succeed");
        capShift.RefreshCurtain();
        RequireNoDuplicateEnclosureSites(r1GateShift, "4B2 after TryShiftBlockedGate");
        RequireNoDuplicateCurtainSites(capShift.curtain, "4B2 curtain after TryShiftBlockedGate");
        var promotedVacated = r1GateShift.Sites.Single(s => s.Mapper == WallMapper && s.X == vacatedAccess.X && s.Y == vacatedAccess.Y);
        RequireC42(!promotedVacated.TowerAccess && promotedVacated.ForTower == null,
            "4B2: Vacated gate tile promoted from TowerAccess must clear TowerAccess and ForTower");

        // 4C: Export / Import / SyncFrontierWalls stay duplicate-free even when fed legacy/corrupted duplicates!
        var k1 = new Building { Id = 1, Owner = 1, Type = 41, X = 292, Y = 390 };
        var k2 = new Building { Id = 2, Owner = 2, Type = 41, X = 324, Y = 359 };
        var foe = new Building { Id = 3, Owner = 3, Type = 41, X = 120, Y = 120 };
        var syncTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> syncRead = (x, y) => {
            E.LogicDebugInfo t;
            return syncTiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        var syncBlds = new List<Building>();
        PaintKeepAndDoorsC42(syncTiles, syncBlds, k1, 100);
        PaintKeepAndDoorsC42(syncTiles, syncBlds, k2, 110);
        syncBlds.Add(foe);
        var union = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { k1, k2 }, foe, syncBlds, syncRead, null, new CastlePlanScratch(), 800);
        RequireC42(union != null, "4C: PlanAlliedUnionRing2 must succeed");

        var sampleWall = union.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess);
        var sampleTower = union.Sites.First(s => CastleTowerMapper(s.Mapper));
        var sampleStair = union.Sites.First(s => s.Mapper == StairMapper && s.ForTower == sampleTower);
        // Inject a duplicate TowerAccess wall AND a duplicate tower (pointing stair to the duplicate tower)
        int rawCountBeforeExport = union.Sites.Count;
        var dupTower = new TeamEnclosure.Site { X = sampleTower.X, Y = sampleTower.Y, Mapper = sampleTower.Mapper };
        sampleStair.ForTower = dupTower;
        union.Sites.Add(dupTower);
        union.Sites.Add(new TeamEnclosure.Site { X = sampleWall.X, Y = sampleWall.Y, Mapper = WallMapper, TowerAccess = true, ForTower = dupTower });

        // Export must NOT mutate union.Sites yet must emit deduplicated sites with remapped ForTower!
        string exported = union.Export();
        RequireC42(union.Sites.Count == rawCountBeforeExport + 2, "4C: Export() must not mutate source Sites list");
        var imported = TeamEnclosure.Import(exported, new List<Building> { k1, k2 });
        RequireNoDuplicateEnclosureSites(imported, "4C Import(Export(dirty))");
        var impWall = imported.Sites.Single(s => s.Mapper == WallMapper && s.X == sampleWall.X && s.Y == sampleWall.Y);
        RequireC42(!impWall.TowerAccess && impWall.ForTower == null, "4C: Export/Import must keep plain contour wall (!TowerAccess)");
        var impTower = imported.Sites.Single(s => s.Mapper == sampleTower.Mapper && s.X == sampleTower.X && s.Y == sampleTower.Y);
        var impStair = imported.Sites.Single(s => s.Mapper == StairMapper && s.X == sampleStair.X && s.Y == sampleStair.Y);
        RequireC42(impStair.ForTower == impTower, "4C: Export/Import must remap stair.ForTower to the surviving tower");

        // Also test Import() reading a raw wire payload containing literal duplicate sites (legacy peer payload) via SyncFrontierWalls!
        string rawDirtyPayload = BuildRawDuplicateExportPayloadC42(union);
        var importedDirtyRaw = TeamEnclosure.Import(rawDirtyPayload, new List<Building> { k1, k2 });
        RequireNoDuplicateEnclosureSites(importedDirtyRaw, "4C Import(raw legacy duplicate payload)");
        var rawWall = importedDirtyRaw.Sites.Single(s => s.Mapper == WallMapper && s.X == sampleWall.X && s.Y == sampleWall.Y);
        RequireC42(!rawWall.TowerAccess && rawWall.ForTower == null, "4C: Import(raw duplicate) must promote plain wall");

        string tmpDir = Path.Combine(Path.GetTempPath(), "c428c277-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try {
            string council = Path.Combine(tmpDir, "council.txt");
            var capFollower = CreateCaptainC42("The Orchard Keeper", k2, foe, syncRead, imported, new[] { 1, 2 });
            typeof(Captain).GetField("councilFile", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(capFollower, council);
            capFollower.ringStage = 2;
            capFollower.wallPlanPath = capFollower.FrontierWallPath(new List<Building> { k1, k2 });
            capFollower.wallRevision = Guid.NewGuid().ToString("N");
            // Publish raw dirty duplicate payload on disk as a new revision -> SyncFrontierWalls must adopt cleanly & deduplicate!
            string newRev = Guid.NewGuid().ToString("N");
            string pub = "2\n" + newRev + "\n" + imported.UnionGroup + "\n" + imported.DividerTag + "\n" + rawDirtyPayload;
            File.WriteAllText(capFollower.wallPlanPath, pub);
            capFollower.SyncFrontierWalls(600, syncBlds);
            RequireNoDuplicateEnclosureSites(capFollower.shared, "4C after SyncFrontierWalls");
            RequireNoDuplicateCurtainSites(capFollower.curtain, "4C curtain after SyncFrontierWalls");
            capFollower.RefreshCurtain();
            RequireNoDuplicateCurtainSites(capFollower.curtain, "4C curtain after SyncFrontierWalls + RefreshCurtain");
        } finally {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    // Builds a v1 wire payload directly from plan.Sites WITHOUT deduplicating so we can prove Import()
    // defensively deduplicates even pre-fix peer publications!
    private static string BuildRawDuplicateExportPayloadC42(TeamEnclosure plan)
    {
        var wallXs = plan.Sites.Select(s => s.X).ToList();
        var wallYs = plan.Sites.Select(s => s.Y).ToList();
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms)) {
            bw.Write(3); // version 3
            bw.Write(wallXs.Min()); bw.Write(wallXs.Max());
            bw.Write(wallYs.Min()); bw.Write(wallYs.Max());
            bw.Write(plan.NaturalTiles); bw.Write(plan.ExistingWallTiles);
            var orderedKeeps = plan.Keeps.OrderBy(k => k.Owner).ToList();
            bw.Write(orderedKeeps.Count);
            foreach (var k in orderedKeeps) { bw.Write(k.Owner); bw.Write(k.X); bw.Write(k.Y); }
            bw.Write(plan.Sites.Count);
            foreach (var s in plan.Sites) {
                bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                bw.Write(s.EndX); bw.Write(s.EndY);
                bw.Write(s.KeepPost); bw.Write(s.TowerAccess);
                bw.Write(s.ForTower == null ? -1 : plan.Sites.IndexOf(s.ForTower));
                bw.Write((sbyte)s.OutX); bw.Write((sbyte)s.OutY); bw.Write(s.BeltRole);
                bw.Write(s.DividerSite); bw.Write(s.AssignedOwner);
            }
            bw.Write(0); // reserved
            bw.Write(false); // hasInterior
            bw.Write(plan.PlanStage);
            bw.Write(plan.UnionGroup ?? "");
            bw.Write(plan.DividerTag ?? "");
            bw.Flush();
            return Convert.ToBase64String(ms.ToArray());
        }
    }

    // =========================================================================
    // 5. Audited dictionary lookups survive duplicate Building.Id without throwing
    // =========================================================================
    private static void CheckAuditedBuildingDictionariesSurviveDuplicateIds()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellC42(x, y), out t) ? t : OpenC42();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 180 };
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsC42(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        buildings.Add(sp1);
        PaintBlockC42(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);

        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        RequireC42(r1 != null, "5: PlanRing1 must succeed");
        int nextId = 500;
        MaterializePlanSitesC42(r1, 1, tiles, buildings, ref nextId);

        // Inject duplicate Building.Id entries for a gate and a keepdoor!
        var gateBld = buildings.First(b => TeamEnclosure.Gate(b.Type));
        var doorBld = buildings.First(b => b.Type == 73);
        buildings.Add(new Building { Id = gateBld.Id, Owner = gateBld.Owner, Type = gateBld.Type, X = gateBld.X, Y = gateBld.Y });
        buildings.Add(new Building { Id = doorBld.Id, Owner = doorBld.Owner, Type = doorBld.Type, X = doorBld.X, Y = doorBld.Y });

        // Must NOT throw ArgumentException in Survey, SurveyGroundRoutes, FinalizePerimeterEnclosure, or BuildCurtain!
        RequireC42(r1.IsClosed(buildings, read), "5: IsClosed must survive duplicate Building.Id");
        RequireC42(r1.LayerSealed(buildings, read), "5: LayerSealed must survive duplicate Building.Id");
        string reason;
        RequireC42(r1.LayerFunctional(buildings, read, null, out reason), "5: LayerFunctional must survive duplicate Building.Id (" + reason + ")");

        var cap = CreateCaptainC42("The Orchard Keeper", keep, enemy, read, r1);
        cap.counts[Market] = 1;
        cap.FinalizePerimeterEnclosure(1000, buildings);
        RequireC42(cap.enclosed, "5: FinalizePerimeterEnclosure must survive duplicate Building.Id and mark enclosed=true");

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 1200; hud.gold = 500; hud.total_food = 50; hud.resources[GoodStone] = 60;
        cap.nextCurtainBuild = 0;
        var own = buildings.Where(b => b.Owner == 1).ToList();
        cap.BuildCurtain(1200, &hud, own, buildings, false);
    }
}
