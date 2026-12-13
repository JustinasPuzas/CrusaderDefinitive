using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Structure = Enums.eStructs;

public sealed unsafe partial class Captain
{
    private const int RecruitTraceRadius = 6;
    private const int MaxRecruitTraceRequests = 24;
    private static readonly int[] RecruitTraceSampleAges = { 1, 10, 30, 80 };
    private readonly List<CopperRecruitAttempt> copperRecruitTrace = new List<CopperRecruitAttempt>();
    private int copperRecruitTraceRequests;

    private sealed class CopperRecruitAttempt
    {
        internal int Clock, Type, X, Y;
        private int nextSample;
        internal HashSet<uint> Existing;

        internal bool Finished { get { return nextSample == RecruitTraceSampleAges.Length; } }

        internal int TakeDueSample(int clock)
        {
            int age = clock - Clock;
            if (Finished || age < RecruitTraceSampleAges[nextSample]) return 0;
            int due = RecruitTraceSampleAges[nextSample];
            do { nextSample++; }
            while (!Finished && age >= RecruitTraceSampleAges[nextSample]);
            return due;
        }

        internal bool IsNewOwnedStructure(Building building, int owner)
        {
            return building.Owner == owner && building.Type == Type && !Existing.Contains(building.Serial);
        }
    }

    private CopperRecruitAttempt TraceCopperRecruitPlacement(Plan plan, E.PlayStateReturnData* hud,
        List<Building> own, Battlefield board, int x, int y, bool permitted)
    {
        if (seat != 2 || frontierName != "The Copper Rider" || copperRecruitTraceRequests >= MaxRecruitTraceRequests ||
            (plan.Type != (int)Structure.STRUCT_BARRACKS_WOOD && plan.Type != (int)Structure.STRUCT_BARRACKS_STONE &&
             plan.Type != (int)Structure.STRUCT_ENGINEERS_GUILD)) return null;

        int clock = hud->game_time;
        int mapper = (int)plan.Building.Mapper;
        copperRecruitTraceRequests++;
        Console.WriteLine("COPPER_RECRUIT before request={0} type={1} mapper={2} allowed={3} x={4} y={5} mapperSize={6} {7}",
            clock, plan.Type, mapper, permitted, x, y, E.DLL_GetMapperSize(mapper), CopperRecruitStock(hud));
        LogCopperRecruitTiles("before", clock, clock, x, y, board.Buildings());
        if (!permitted) return null;

        var previous = copperRecruitTrace.Find(attempt => attempt.Type == plan.Type);
        if (previous != null) {
            Console.WriteLine("COPPER_RECRUIT superseded request={0} clock={1}", previous.Clock, clock);
            copperRecruitTrace.Remove(previous);
        }
        var trace = new CopperRecruitAttempt {
            Clock = clock, Type = plan.Type, X = x, Y = y,
            Existing = new HashSet<uint>(own.Where(building => building.Type == plan.Type).Select(building => building.Serial))
        };
        copperRecruitTrace.Add(trace);
        return trace;
    }

    private static void TraceCopperRecruitResponse(CopperRecruitAttempt trace, int status)
    {
        if (trace == null) return;
        var marked = new List<string>();
        for (int dy = -RecruitTraceRadius; dy <= RecruitTraceRadius; dy++) {
            for (int dx = -RecruitTraceRadius; dx <= RecruitTraceRadius; dx++) {
                E.LogicDebugInfo cell;
                if (GameWorld.TryReadTile(trace.X + dx, trace.Y + dy, out cell) && cell.problem_build != 0)
                    marked.Add(String.Format("{0},{1},{2}", trace.X + dx, trace.Y + dy, cell.problem_build));
            }
        }
        Console.WriteLine("COPPER_RECRUIT raw request={0} status={1} problemBuild={2}",
            trace.Clock, status, marked.Count == 0 ? "-" : String.Join(";", marked));
    }

    private void ObserveCopperRecruitPlacement(E.PlayStateReturnData* hud, Battlefield board)
    {
        if (copperRecruitTrace.Count == 0) return;
        int clock = hud->game_time;
        List<Building> buildings = null;
        for (int i = copperRecruitTrace.Count - 1; i >= 0; i--) {
            var attempt = copperRecruitTrace[i];
            // Keep scheduled and actual ages separate when the helper skips a tick.
            int due = attempt.TakeDueSample(clock);
            if (due == 0) continue;
            if (buildings == null) buildings = board.Buildings();
            var matches = buildings.Where(building => attempt.IsNewOwnedStructure(building, seat)).ToArray();
            Console.WriteLine("COPPER_RECRUIT sample request={0} clock={1} dueAge={2} {3} new={4}",
                attempt.Clock, clock, due, CopperRecruitStock(hud),
                matches.Length == 0 ? "-" : String.Join(";", matches.Select(CopperRecruitStructure)));
            if (matches.Any(building => Math.Abs(building.X - attempt.X) <= RecruitTraceRadius &&
                Math.Abs(building.Y - attempt.Y) <= RecruitTraceRadius)) {
                LogCopperRecruitTiles("readback", attempt.Clock, clock, attempt.X, attempt.Y, buildings);
                copperRecruitTrace.RemoveAt(i);
            } else if (attempt.Finished) {
                copperRecruitTrace.RemoveAt(i);
            }
        }
    }

    private static string CopperRecruitStock(E.PlayStateReturnData* hud)
    {
        return String.Format("gold={0} wood={1} stone={2} food={3} available={4}",
            hud->gold, hud->resources[GoodWood], hud->resources[GoodStone], hud->total_food, hud->peasants_available_for_troops);
    }

    private static string CopperRecruitStructure(Building building)
    {
        return String.Format("{0},{1},{2},{3},{4},{5}", building.Id, building.Owner, building.Type,
            building.Serial, building.X, building.Y);
    }

    private static void LogCopperRecruitTiles(string phase, int request, int clock, int x, int y, List<Building> buildings)
    {
        var structureIds = new HashSet<int>();
        for (int dy = -RecruitTraceRadius; dy <= RecruitTraceRadius; dy++) {
            var cells = new List<string>();
            for (int dx = -RecruitTraceRadius; dx <= RecruitTraceRadius; dx++) {
                E.LogicDebugInfo cell;
                if (!GameWorld.TryReadTile(x + dx, y + dy, out cell)) {
                    cells.Add("-");
                    continue;
                }
                if (cell.structure_layer > 0) structureIds.Add(cell.structure_layer);
                cells.Add(String.Format("{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12}", cell.structure_layer,
                    cell.logic_layer, cell.height_layer, cell.default_height_layer, cell.path_connection_layer,
                    cell.organism_layer, cell.logic2_layer, cell.chimp_layer, cell.occupancy_layer,
                    cell.path_linkage_layer, cell.problem_build, cell.aiv_block_zone, cell.aiv_block_layer));
            }
            Console.WriteLine("COPPER_RECRUIT tiles phase={0} request={1} clock={2} x0={3} y={4} cells={5}",
                phase, request, clock, x - RecruitTraceRadius, y + dy, String.Join(";", cells));
        }
        var occupied = buildings.Where(building => structureIds.Contains(building.Id)).Select(CopperRecruitStructure);
        Console.WriteLine("COPPER_RECRUIT structures phase={0} request={1} clock={2} records={3}",
            phase, request, clock, String.Join(";", occupied));
    }
}
