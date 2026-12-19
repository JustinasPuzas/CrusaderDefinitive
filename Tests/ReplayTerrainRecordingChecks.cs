using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class ReplayTerrainRecordingChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        string payloadOut = args.Length > 1 ? args[1] : null;
        Run(payloadOut);
        Console.WriteLine("PASS: ReplayTerrainRecording checks - all terrain codes (-1..10), precedence, exact per-tile oasis/stone/iron/pitch/water, dynamic tree clearing, delta compactness, and legend verified.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string payloadOut)
    {
        Captain.CheckReplayTerrainRecording(payloadOut);
    }
}

public sealed unsafe partial class Captain
{
    private sealed class TerrainCheckSink : INativeOrderSink
    {
        public int GameAction(int action, int structureId, int value, int value2) { return 1; }
        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    private static void RequireTerrain(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
    }

    private static void RequireKind(int actual, int expected, string label)
    {
        if (actual != expected)
            throw new InvalidOperationException(
                String.Format("FAIL: {0} expected terrain code {1}, got {2}.", label, expected, actual));
    }

    private static E.LogicDebugInfo OpenGroundTile(int height = 8)
    {
        return new E.LogicDebugInfo {
            logic_layer = 0x8000,
            logic2_layer = 0,
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height
        };
    }

    internal static void CheckReplayTerrainRecording(string payloadOut)
    {
        CheckTerrainTileClassification();
        CheckTerrainRowRecordingDeforestationAndCompactness(payloadOut);
    }

    private static void CheckTerrainTileClassification()
    {
        var open = OpenGroundTile(8);

        // 1. Unobserved, open, blocked ground (cliffs / impassable).
        RequireKind(ClassifyTerrainTile(false, open), -1, "unobserved tile");
        RequireKind(ClassifyTerrainTile(true, open), 0, "open ground");

        var cliff = new E.LogicDebugInfo {
            logic_layer = 0x0080,
            path_connection_layer = 0,
            height_layer = 130,
            default_height_layer = 130
        };
        RequireKind(ClassifyTerrainTile(true, cliff), 1, "steep cliff blocked ground");

        // 2. Exact fertile farmland (oasis) — lush grass (0x10) and oasis grass (0x80 / signed -128).
        var lushGrass = open;
        lushGrass.logic2_layer = 0x10;
        lushGrass.town_oasis = 25;
        RequireKind(ClassifyTerrainTile(true, lushGrass), 2, "lush grass (0x10) fertile farmland");

        var oasisGrassSigned = open;
        oasisGrassSigned.logic2_layer = -128; // native movsx of 0x80
        oasisGrassSigned.town_oasis = 25;
        RequireKind(ClassifyTerrainTile(true, oasisGrassSigned), 2, "oasis grass (0x80 / -128) fertile farmland");

        var farmPlotGrass = lushGrass;
        farmPlotGrass.logic_layer = 0x8004; // FarmPlotFlag on lush grass
        RequireKind(ClassifyTerrainTile(true, farmPlotGrass), 2, "standing farm plot grass remains fertile farmland");

        // Non-fertile tiles sharing a 5x5 town_oasis block must NOT smear into code 2.
        var bareSandNearOasis = open;
        bareSandNearOasis.logic2_layer = 0x00;
        bareSandNearOasis.town_oasis = 18;
        RequireKind(ClassifyTerrainTile(true, bareSandNearOasis), 0, "bare sand in 5x5 town_oasis block stays open");

        var scrubEdgeNearOasis = open;
        scrubEdgeNearOasis.logic2_layer = 0x01;
        scrubEdgeNearOasis.town_oasis = 18;
        RequireKind(ClassifyTerrainTile(true, scrubEdgeNearOasis), 0, "scrub edge (0x01) alone is not lush/oasis farmland");

        var dirtNearOasis = open;
        dirtNearOasis.logic2_layer = 0x02;
        dirtNearOasis.town_oasis = 18;
        RequireKind(ClassifyTerrainTile(true, dirtNearOasis), 0, "dirt (0x02) in 5x5 town_oasis block stays open");

        var riverbankOasis = open;
        riverbankOasis.logic2_layer = unchecked((sbyte)0x88); // 0x80 | 0x08 unbuildable riverbank
        riverbankOasis.town_oasis = 18;
        RequireKind(ClassifyTerrainTile(true, riverbankOasis), 0, "combined riverbank logic2 (0x88) is not exact oasis");

        var cliffWithOasisBlock = cliff;
        cliffWithOasisBlock.town_oasis = 6;
        cliffWithOasisBlock.logic2_layer = 0x10;
        RequireKind(ClassifyTerrainTile(true, cliffWithOasisBlock), 1, "impassable cliff with town_oasis stays blocked");

        var walkableCliffFlagOasis = open;
        walkableCliffFlagOasis.logic_layer = 0x8080;
        walkableCliffFlagOasis.logic2_layer = 0x10;
        walkableCliffFlagOasis.town_oasis = 6;
        RequireKind(ClassifyTerrainTile(true, walkableCliffFlagOasis), 0, "cliff-flagged tile is not fertile farmland");

        // Minimal synthetic fallback when logic_layer and logic2_layer are zero-initialized.
        var syntheticOasis = new E.LogicDebugInfo { town_oasis = 10, path_connection_layer = 1 };
        RequireKind(ClassifyTerrainTile(true, syntheticOasis), 2, "synthetic town_oasis fallback");

        // 3. Exact Stone (code 3) and Iron (code 4) without 5x5 coarse smearing.
        var stoneTile = new E.LogicDebugInfo {
            logic_layer = 0x20000, // StoneFlag, solid (path_connection_layer == 0)
            path_connection_layer = 0,
            town_stone_value = 18,
            default_height_layer = 24,
            height_layer = 24
        };
        RequireKind(ClassifyTerrainTile(true, stoneTile), 3, "exact solid stone deposit");

        var slopedStone = stoneTile;
        slopedStone.logic_layer = 0x20088; // StoneFlag | CliffFlag | SlopeFlag (Bow Ridge)
        RequireKind(ClassifyTerrainTile(true, slopedStone), 3, "sloped stone deposit with cliff/slope flags");

        var desertNearStone = open;
        desertNearStone.town_stone_value = 18;
        RequireKind(ClassifyTerrainTile(true, desertNearStone), 0, "open desert in 5x5 town_stone block stays open");

        var decorativePebbles = open;
        decorativePebbles.logic_layer = 0x48000; // MAPPER_PEBBLES (0x40000) is not quarry stone
        RequireKind(ClassifyTerrainTile(true, decorativePebbles), 0, "decorative pebbles (0x40000) not misclassified as stone");

        var syntheticStone = new E.LogicDebugInfo { town_stone_value = 9 };
        RequireKind(ClassifyTerrainTile(true, syntheticStone), 3, "synthetic town_stone fallback");

        var ironTile = new E.LogicDebugInfo {
            logic_layer = 0x80000, // IronFlag, solid (path_connection_layer == 0)
            path_connection_layer = 0,
            town_iron = 12,
            default_height_layer = 16,
            height_layer = 16
        };
        RequireKind(ClassifyTerrainTile(true, ironTile), 4, "exact solid iron deposit");

        var desertNearIron = open;
        desertNearIron.town_iron = 12;
        RequireKind(ClassifyTerrainTile(true, desertNearIron), 0, "open desert in 5x5 town_iron block stays open");

        var syntheticIron = new E.LogicDebugInfo { town_iron = 6 };
        RequireKind(ClassifyTerrainTile(true, syntheticIron), 4, "synthetic town_iron fallback");

        // 4. Trees (code 5) matching EstateTree(tile): (logic_layer & 0x1000) != 0 && organism_layer > 0.
        var desertTree = open;
        desertTree.logic_layer = 0x9000;
        desertTree.organism_layer = 42;
        RequireKind(ClassifyTerrainTile(true, desertTree), 5, "living tree on desert");

        var oasisTree = lushGrass;
        oasisTree.logic_layer = 0x9000;
        oasisTree.organism_layer = 77;
        RequireKind(ClassifyTerrainTile(true, oasisTree), 5, "living tree on oasis takes precedence over oasis");

        var deadTreeFlag = open;
        deadTreeFlag.logic_layer = 0x9000;
        deadTreeFlag.organism_layer = 0;
        RequireKind(ClassifyTerrainTile(true, deadTreeFlag), 0, "tree flag with organism_layer == 0 is not a living tree");

        var deadTreeOnOasis = lushGrass;
        deadTreeOnOasis.logic_layer = 0x9000;
        deadTreeOnOasis.organism_layer = 0;
        RequireKind(ClassifyTerrainTile(true, deadTreeOnOasis), 2, "cleared tree on oasis reveals fertile farmland");

        var nonTreeOrganism = open;
        nonTreeOrganism.organism_layer = 19;
        RequireKind(ClassifyTerrainTile(true, nonTreeOrganism), 0, "organism without 0x1000 flag is not a tree");

        // 5. Natural Water (code 9) vs Dug Moat (code 8) vs Pitch (code 10) vs Blocked (code 1).
        var river = new E.LogicDebugInfo {
            logic_layer = 0x100000,
            path_connection_layer = 0,
            town_oasis = 15,
            logic2_layer = 0x10
        };
        RequireKind(ClassifyTerrainTile(true, river), 9, "natural river water distinct from cliffs and oasis");

        var sea = new E.LogicDebugInfo {
            logic_layer = 0x0001,
            path_connection_layer = 0
        };
        RequireKind(ClassifyTerrainTile(true, sea), 9, "natural sea water");

        var ford = new E.LogicDebugInfo {
            logic_layer = 0x208000,
            path_connection_layer = 1
        };
        RequireKind(ClassifyTerrainTile(true, ford), 9, "walkable river ford");

        var plainMarsh = new E.LogicDebugInfo {
            logic_layer = 0x20008000,
            path_connection_layer = 1
        };
        RequireKind(ClassifyTerrainTile(true, plainMarsh), 9, "plain marsh (without oil bit) is natural water, not pitch");

        var pitchOnMarsh = new E.LogicDebugInfo {
            logic_layer = unchecked((int)0xA0000000), // 0x80000000 (oil) | 0x20000000 (marsh)
            path_connection_layer = 1
        };
        RequireKind(ClassifyTerrainTile(true, pitchOnMarsh), 10, "pitch oil pool on marsh");

        var dugMoat = new E.LogicDebugInfo {
            logic_layer = 0x40008000, // MoatFlag
            path_connection_layer = 0,
            town_oasis = 10,
            logic2_layer = 0x10
        };
        RequireKind(ClassifyTerrainTile(true, dugMoat), 8, "dug moat distinct from natural water and oasis");

        var plannedMoat = open;
        plannedMoat.logic_layer = 0xC000; // PlannedMoatFlag (0x4000) | Open (0x8000)
        RequireKind(ClassifyTerrainTile(true, plannedMoat), 0, "planned undug moat is not dug moat");

        // 6. Precedence: Building footprint (6) > Masonry (7) > Moat (8) > Iron (4) > Stone (3) > Pitch (10) > Trees (5) > Fertile (2) > Water (9) > Blocked (1) > Open (0).
        var ironMineBuilding = ironTile;
        ironMineBuilding.structure_layer = 15;
        RequireKind(ClassifyTerrainTile(true, ironMineBuilding), 6, "standing iron mine building footprint overrides iron");

        var orchardBuilding = oasisTree;
        orchardBuilding.structure_layer = 22;
        RequireKind(ClassifyTerrainTile(true, orchardBuilding), 6, "standing building overrides tree and oasis");

        var pitchRigBuilding = pitchOnMarsh;
        pitchRigBuilding.structure_layer = 31;
        RequireKind(ClassifyTerrainTile(true, pitchRigBuilding), 6, "standing pitch rig overrides pitch");

        var wallOnOasis = lushGrass;
        wallOnOasis.logic_layer = 0x8100;
        wallOnOasis.height_layer = 24;
        wallOnOasis.default_height_layer = 8;
        wallOnOasis.wall_owner_layer = 0;
        RequireKind(ClassifyTerrainTile(true, wallOnOasis), 7, "masonry wall overrides oasis");

        var stairOnStone = stoneTile;
        stairOnStone.logic_layer = 0x20900; // Stone + Wall + Stair
        stairOnStone.height_layer = 24;
        stairOnStone.default_height_layer = 8;
        stairOnStone.wall_owner_layer = 0;
        RequireKind(ClassifyTerrainTile(true, stairOnStone), 7, "masonry stair overrides stone");

        var moatOnIron = ironTile;
        moatOnIron.logic_layer |= MoatFlag;
        RequireKind(ClassifyTerrainTile(true, moatOnIron), 8, "dug moat overrides iron");

        var ironOverTree = desertTree;
        ironOverTree.logic_layer |= StoneHaulSurvey.IronFlag;
        RequireKind(ClassifyTerrainTile(true, ironOverTree), 4, "iron overrides tree");

        var stoneOverTree = desertTree;
        stoneOverTree.logic_layer |= StoneHaulSurvey.StoneFlag;
        RequireKind(ClassifyTerrainTile(true, stoneOverTree), 3, "stone overrides tree");
    }

    private static void CheckTerrainRowRecordingDeforestationAndCompactness(string payloadOut)
    {
        var captain = new Captain(new PlayerOrders(1, new TerrainCheckSink()));
        captain.ConfigureRecording("terrain-check", 1, 100);

        const int rowY = 50;
        const int left = 0;
        const int right = 100;
        var tiles = new E.LogicDebugInfo[right];
        var observed = new bool[right];
        for (int x = left; x < right; x++) {
            observed[x] = true;
            tiles[x] = OpenGroundTile(8);
        }

        // Layout across x = 0..23:
        // 0..1: Open ground (0)
        // 2..4: Three living trees on open desert (5) — x=3 will be chopped at tick 300 -> open (0)
        for (int x = 2; x <= 4; x++) {
            tiles[x].logic_layer = 0x9000;
            tiles[x].organism_layer = 100 + x;
        }
        // 5..6: Fertile lush grass (2) with living tree on x=6 (5) — x=6 will be chopped at tick 300 -> fertile (2)
        tiles[5].logic2_layer = 0x10;
        tiles[5].town_oasis = 25;
        tiles[6].logic2_layer = -128; // signed 0x80 oasis grass
        tiles[6].town_oasis = 25;
        tiles[6].logic_layer = 0x9000;
        tiles[6].organism_layer = 206;
        // 7..8: Bare sand in 5x5 oasis block (must stay 0, NOT 2)
        tiles[7].town_oasis = 25;
        tiles[8].town_oasis = 25;
        // 9..10: Stone outcrop (3)
        for (int x = 9; x <= 10; x++) {
            tiles[x] = new E.LogicDebugInfo { logic_layer = 0x20000, town_stone_value = 10, height_layer = 24, default_height_layer = 24 };
        }
        // 11..12: Iron vein (4)
        for (int x = 11; x <= 12; x++) {
            tiles[x] = new E.LogicDebugInfo { logic_layer = 0x80000, town_iron = 8, height_layer = 16, default_height_layer = 16 };
        }
        // 13..14: Natural river water (9) and ford (9)
        tiles[13] = new E.LogicDebugInfo { logic_layer = 0x100000, path_connection_layer = 0, town_oasis = 10, height_layer = 0, default_height_layer = 0 };
        tiles[14] = new E.LogicDebugInfo { logic_layer = 0x208000, path_connection_layer = 1, height_layer = 0, default_height_layer = 0 };
        // 15: Plain marsh (9)
        tiles[15] = new E.LogicDebugInfo { logic_layer = 0x20008000, path_connection_layer = 1, height_layer = 8, default_height_layer = 8 };
        // 16: Pitch oil pool on marsh (10)
        tiles[16] = new E.LogicDebugInfo { logic_layer = unchecked((int)0xA0000000), path_connection_layer = 1, height_layer = 8, default_height_layer = 8 };
        // 17: Dug moat (8)
        tiles[17] = new E.LogicDebugInfo { logic_layer = 0x40008000, path_connection_layer = 0, height_layer = 8, default_height_layer = 8 };
        // 18: Masonry wall (7)
        tiles[18] = new E.LogicDebugInfo { logic_layer = 0x8100, path_connection_layer = 0, height_layer = 24, default_height_layer = 8, wall_owner_layer = 0 };
        // 19..20: Active building footprint (6, structure_layer = 33) over iron
        for (int x = 19; x <= 20; x++) {
            tiles[x] = new E.LogicDebugInfo { logic_layer = 0x80400, structure_layer = 33, town_iron = 10, height_layer = 8, default_height_layer = 8 };
        }
        // 21..22: Blocked cliff (1) at high elevation
        for (int x = 21; x <= 22; x++) {
            tiles[x] = new E.LogicDebugInfo { logic_layer = 0x0080, path_connection_layer = 0, height_layer = 128, default_height_layer = 128 };
        }
        // 23: Unobserved tile (-1)
        observed[23] = false;

        TerrainTileReader reader = (int x, int y, out E.LogicDebugInfo tile) => {
            if (y == rowY && x >= left && x < right && observed[x]) {
                tile = tiles[x];
                return true;
            }
            tile = default(E.LogicDebugInfo);
            return false;
        };

        // Tick 100: initial full row scan.
        captain.RecordTerrainRow(100, rowY, left, right, reader);
        int initialRunsCount = captain.terrainRuns.Count;
        RequireTerrain(initialRunsCount > 0, "initial RecordTerrainRow must emit runs");

        // Verify RLE merges contiguous equal tiles across full row [0..100):
        // [0..2):0, [2..5):5, [5..6):2, [6..7):5, [7..9):0, [9..11):3, [11..13):4,
        // [13..15):9 (h=0), [15..16):9 (h=8), [16..17):10, [17..18):8, [18..19):7,
        // [19..21):6 (s=33), [21..23):1 (h=128), [23..24):-1 (h=-1,s=-1), [24..100):0
        var expectedTick100 = new[] {
            new[] { 100, rowY,  0,  2,  0,   8,  0 },
            new[] { 100, rowY,  2,  5,  5,   8,  0 },
            new[] { 100, rowY,  5,  6,  2,   8,  0 },
            new[] { 100, rowY,  6,  7,  5,   8,  0 },
            new[] { 100, rowY,  7,  9,  0,   8,  0 },
            new[] { 100, rowY,  9, 11,  3,  24,  0 },
            new[] { 100, rowY, 11, 13,  4,  16,  0 },
            new[] { 100, rowY, 13, 15,  9,   0,  0 },
            new[] { 100, rowY, 15, 16,  9,   8,  0 },
            new[] { 100, rowY, 16, 17, 10,   8,  0 },
            new[] { 100, rowY, 17, 18,  8,   8,  0 },
            new[] { 100, rowY, 18, 19,  7,   8,  0 },
            new[] { 100, rowY, 19, 21,  6,   8, 33 },
            new[] { 100, rowY, 21, 23,  1, 128,  0 },
            new[] { 100, rowY, 23, 24, -1,  -1, -1 },
            new[] { 100, rowY, 24, 100, 0,   8,  0 },
        };
        RequireTerrain(captain.terrainRuns.Count == expectedTick100.Length,
            "expected " + expectedTick100.Length + " RLE runs at tick 100, got " + captain.terrainRuns.Count);
        for (int i = 0; i < expectedTick100.Length; i++) {
            RequireTerrain(captain.terrainRuns[i].SequenceEqual(expectedTick100[i]),
                "tick 100 run #" + i + " mismatch: got [" + String.Join(",", captain.terrainRuns[i]) +
                "], expected [" + String.Join(",", expectedTick100[i]) + "]");
        }
        RequireTerrain(captain.terrainCoverage.Count == 2 &&
            captain.terrainCoverage[0].SequenceEqual(new[] { 100, rowY, 0, 23 }) &&
            captain.terrainCoverage[1].SequenceEqual(new[] { 100, rowY, 24, 100 }),
            "terrainCoverage must split around unobserved x=23 into [0, 23) and [24, 100)");

        // Tick 200: unchanged row must NOT append duplicate runs (compact delta encoding).
        captain.RecordTerrainRow(200, rowY, left, right, reader);
        RequireTerrain(captain.terrainRuns.Count == initialRunsCount,
            "unchanged row at tick 200 must not emit duplicate terrain runs");

        // Tick 300: woodcutters chop x=3 (desert tree -> open 0) and x=6 (oasis tree -> fertile 2).
        tiles[3].logic_layer = 0x8000;
        tiles[3].organism_layer = 0;
        tiles[6].organism_layer = 0; // organism cleared even if 0x1000 briefly lingers

        captain.RecordTerrainRow(300, rowY, left, right, reader);
        RequireTerrain(captain.terrainRuns.Count > initialRunsCount,
            "deforestation at tick 300 must emit updated row runs");
        var tick300Runs = captain.terrainRuns.Skip(initialRunsCount).ToList();
        // Verify x=2 stays tree (5), x=3 became open (0), x=4 stays tree (5), x=5..7 merged into fertile (2)!
        RequireTerrain(tick300Runs[0].SequenceEqual(new[] { 300, rowY, 0, 2, 0, 8, 0 }), "tick 300 run 0");
        RequireTerrain(tick300Runs[1].SequenceEqual(new[] { 300, rowY, 2, 3, 5, 8, 0 }), "tick 300 x=2 remains tree");
        RequireTerrain(tick300Runs[2].SequenceEqual(new[] { 300, rowY, 3, 4, 0, 8, 0 }), "tick 300 x=3 chopped to open");
        RequireTerrain(tick300Runs[3].SequenceEqual(new[] { 300, rowY, 4, 5, 5, 8, 0 }), "tick 300 x=4 remains tree");
        RequireTerrain(tick300Runs[4].SequenceEqual(new[] { 300, rowY, 5, 7, 2, 8, 0 }), "tick 300 x=5..6 merged as fertile oasis");

        // Tick 400: unchanged post-deforestation row must again NOT append duplicate runs.
        int countAfterChop = captain.terrainRuns.Count;
        captain.RecordTerrainRow(400, rowY, left, right, reader);
        RequireTerrain(captain.terrainRuns.Count == countAfterChop,
            "unchanged post-deforestation row at tick 400 must not emit duplicate terrain runs");

        // Empty span (right <= left) must be a clean no-op.
        int coverageBeforeEmpty = captain.terrainCoverage.Count;
        captain.RecordTerrainRow(450, rowY, 10, 10, reader);
        RequireTerrain(captain.terrainRuns.Count == countAfterChop && captain.terrainCoverage.Count == coverageBeforeEmpty,
            "empty row span must not emit runs or coverage");

        // Tick 500: destroying the iron mine at x=19..20 (structure_layer -> 0) reveals the underlying iron vein (4).
        tiles[19].structure_layer = 0;
        tiles[19].logic_layer = 0x80000;
        tiles[20].structure_layer = 0;
        tiles[20].logic_layer = 0x80000;
        captain.RecordTerrainRow(500, rowY, left, right, reader);
        var tick500Runs = captain.terrainRuns.Skip(countAfterChop).ToList();
        RequireTerrain(tick500Runs.Any(r => r[0] == 500 && r[2] == 19 && r[3] == 21 && r[4] == 4 && r[6] == 0),
            "destroying iron mine at tick 500 must reveal underlying iron vein (code 4)");

        // Verify backward-compatible ReplayTerrainPayload legend and serialize for replay.html verification.
        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string terrainJson = serializer.Serialize(captain.ReplayTerrainPayload());
        var parsed = serializer.Deserialize<Dictionary<string, object>>(terrainJson);
        var legend = (Dictionary<string, object>)parsed["legend"];
        var expectedLegend = new Dictionary<string, string> {
            { "-1", "Unobserved" },
            { "0", "Open ground" },
            { "1", "Blocked ground" },
            { "2", "Fertile farmland (oasis)" },
            { "3", "Stone" },
            { "4", "Iron" },
            { "5", "Trees" },
            { "6", "Building footprint" },
            { "7", "Masonry" },
            { "8", "Moat" },
            { "9", "Water" },
            { "10", "Pitch" },
        };
        foreach (var pair in expectedLegend) {
            RequireTerrain(legend.ContainsKey(pair.Key) && String.Equals(legend[pair.Key] as string, pair.Value, StringComparison.Ordinal),
                "legend[" + pair.Key + "] expected '" + pair.Value + "', got '" + (legend.ContainsKey(pair.Key) ? legend[pair.Key] : null) + "'");
        }
        RequireTerrain(legend.Count == expectedLegend.Count,
            "expected " + expectedLegend.Count + " legend entries, got " + legend.Count);

        if (!String.IsNullOrEmpty(payloadOut)) {
            File.WriteAllText(payloadOut, terrainJson, new UTF8Encoding(false));
        }
    }
}
