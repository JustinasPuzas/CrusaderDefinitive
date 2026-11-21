using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

// Test driver for the private native runner. No mod rules are active.
internal sealed unsafe class ForwardPadProbe : NativeMapSession
{
    private const int Width = 800, Seed = 615, BuildTicks = 12, RouteTicks = 8000;
    private const int StockWindow = 64, StockWindows = 40, FrameLimit = 16000;
    private static readonly int[] ForwardHovel = {400, 409};
    private static readonly int[] ForwardTower = {400, 389};
    private static readonly int[] OrchardPad = {400, 432};
    private static readonly int[] KeepX = {344, 456};
    private const int KeepY = 400;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        try {
            if (args.Length < 4) throw new ArgumentException("Expected data, work, map and phase.");
            string data = Path.GetFullPath(args[0]);
            string work = Path.GetFullPath(args[1]);
            string map = Path.GetFullPath(args[2]);
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
                string file = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            Require(SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")), "Missing native engine.");
            switch (args[3]) {
            case "write": Write(data, work, args[4], map); break;
            case "verify": VerifyMap(data, work, map); break;
            case "seat": Run(data, work, map, int.Parse(args[4]), int.Parse(args[5]), int.Parse(args[6])); break;
            default: throw new ArgumentException("Unknown forward-pad phase.");
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Write(string data, string work, string baseline, string map)
    {
        var editor = new ForwardPadProbe();
        editor.OpenEditor(data, work, baseline);
        E.DLL_SetEditorPlayer(1);
        // Use the same land-then-grass brush size and overlap as the native
        // gate-traffic orchard. Touch only the orchard, away from proven pads.
        foreach (int tool in new[] {(int)Enums.eMappers.MAPPER_LAND, (int)Enums.eMappers.MAPPER_GRASS})
            for (int dx = -8; dx <= 8; dx += 4)
                for (int dy = -8; dy <= 8; dy += 4)
                    editor.Stamp(tool, OrchardPad[0] + dx, OrchardPad[1] + dy, 5, 1);
        byte[] title = Encoding.ASCII.GetBytes("Forward Pad Probe");
        fixed (byte* t = title) E.DLL_SetUTF8MapName(t, title.Length, t, title.Length);
        byte[] filename = Encoding.Unicode.GetBytes(map);
        fixed (byte* p = filename)
            Require(E.DLL_SaveSaveGame(p, filename.Length, 400, 400, 400, 400, false, false, true) > 0,
                "Unable to write the private skirmish map.");
    }

    private void OpenEditor(string data, string work, string map)
    {
        E.sendPath(Path.Combine(data, "StreamingAssets"), Path.Combine(work, "auto.sav"), work);
        GameBuild.RequireSupportedModule();
        E.LoadMapReturnData loaded = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(Width, 0, false, true, (byte*)&loaded);
        byte[] filename = Encoding.Unicode.GetBytes(map);
        fixed (byte* p = filename)
            Require(E.DLL_LoadSaveGame(p, filename.Length, (byte*)&loaded, true) > 0 &&
                loaded.errorCode == 1 && loaded.mapSize == Width, "Unable to open the fixture map in the editor.");
        E.DLL_SetMPRandSeed(Seed);
        Tick();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyMap(string data, string work, string map)
    {
        new ForwardPadProbe().OpenEditor(data, work, map);
        Pad orchard = Survey(OrchardPad[0], OrchardPad[1], true, false);
        Pad hovel = Survey(ForwardHovel[0], ForwardHovel[1], false, false);
        Pad tower = Survey(ForwardTower[0], ForwardTower[1], false, false);
        WriteReport(work, "terrain.json", new {orchard, hovel, tower});
        Require(orchard.Blocked == 0 && hovel.Blocked == 0 && tower.Blocked == 0,
            "Reopened terrain preflight failed. Read terrain.json for the measured flags.");
    }

    private void Stamp(int tool, int x, int y, int radius, int owner)
    {
        E.DLL_StartMapAction(tool);
        E.DLL_MapAction(tool, x, y, radius, owner, false, false, 1);
        TickAt(x, y);
        E.DLL_MapAction(tool, x, y, radius, owner, false, false, 3);
        TickAt(x, y);
    }

    private sealed class Match
    {
        internal readonly ForwardPadSession Sim;
        internal readonly Battlefield Board = new Battlefield();
        internal readonly PlayerOrders Orders;
        internal readonly int Seat;
        internal PlayerEconomy Economy { get { return Sim.Economy(); } }
        internal int Tick { get { return Sim.Frame; } }
        internal readonly List<Placement> Placements = new List<Placement>();

        internal Match(ForwardPadSession sim, int seat)
        {
            Sim = sim;
            Seat = seat;
            Orders = new PlayerOrders(seat);
        }

        internal void Advance(int ticks)
        {
            for (int i = 0; i < ticks; i++) {
                Require(Tick < FrameLimit, "Forward-pad experiment exceeded the frame cap.");
                Sim.Step();
            }
        }

        internal bool WaitForQuietStock()
        {
            int quiet = 0;
            var prior = Stock.Read(Economy);
            for (int i = 0; i < StockWindows; i++) {
                Advance(StockWindow);
                var current = Stock.Read(Economy);
                if (current.Clock > prior.Clock && current.SameResources(prior)) {
                    if (++quiet == 3) return true;
                } else {
                    quiet = 0;
                }
                prior = current;
            }
            return false;
        }

        internal Placement Place(string name, string role, int[] point, bool grass = false)
        {
            int x = point[0], y = point[1];
            var option = BuildOption.Find(name);
            var placement = new Placement {
                Role = role, Name = name, Seat = Seat, Requested = point, ExpectedType = (int)option.Structure,
                Pad = Survey(x, y, grass)
            };
            Placements.Add(placement);
            if (placement.Pad.Blocked != 0) return placement;

            var beforeIds = new HashSet<int>(Board.Buildings().Select(b => b.Id));
            placement.IdleBefore = Stock.Read(Economy);
            Advance(BuildTicks);
            placement.Before = Stock.Read(Economy);
            if (!placement.Before.SameResources(placement.IdleBefore) ||
                placement.Before.Clock <= placement.IdleBefore.Clock)
                return placement;
            placement.RequestTick = Tick;
            placement.TroopsWithin12 = Board.Army(true).Where(u => u.Distance(x, y) <= 12)
                .Select(u => u.Owner).ToArray();
            Orders.Build(option, x, y);
            placement.Submitted = true;
            Advance(BuildTicks);
            placement.After = Stock.Read(Economy);
            var observed = Board.Buildings().Where(b => !beforeIds.Contains(b.Id) && b.Type == placement.ExpectedType &&
                Distance(x, y, b.X, b.Y) <= 5).ToArray();
            placement.Observed = observed;
            placement.Building = observed.SingleOrDefault(b => b.Owner == Seat);
            if (placement.Building != null)
                placement.Footprint = Footprint(placement.Building);
            return placement;
        }
    }

    private sealed class Pad
    {
        public int Radius, Blocked, Elevation, MissingGrass, Obstructed, Disconnected;
    }

    private sealed class Stock
    {
        public int Gold, Wood, Stone, Population, FreePeasants, Clock;
        internal bool SameResources(Stock other)
        {
            return Gold == other.Gold && Wood == other.Wood && Stone == other.Stone;
        }
        internal static Stock Read(PlayerEconomy eco)
        {
            return new Stock {
                Gold = eco.Gold, Wood = eco.Stock(Enums.Goods.STORED_WOOD_PLANKS),
                Stone = eco.Stock(Enums.Goods.STORED_STONE_BLOCKS), Population = eco.Population,
                FreePeasants = eco.FreePeasants, Clock = eco.Clock
            };
        }
    }

    private sealed class Placement
    {
        public string Role, Name;
        public int Seat, ExpectedType, RequestTick;
        public int[] Requested, TroopsWithin12;
        public bool Submitted;
        public Pad Pad;
        public Stock IdleBefore, Before, After;
        public Building Building;
        public Building[] Observed;
        public int[][] Footprint;
    }

    private static int Distance(int x, int y, int otherX, int otherY)
    {
        return Math.Max(Math.Abs(x - otherX), Math.Abs(y - otherY));
    }

    private static Pad Survey(int x, int y, bool grass, bool requirePath = true)
    {
        const int radius = 4;
        E.LogicDebugInfo centre;
        Require(GameWorld.TryReadTile(x, y, out centre), "Pad centre outside the stock map.");
        var pad = new Pad { Radius = radius, Elevation = centre.default_height_layer };
        for (int dx = -radius; dx <= radius; dx++)
            for (int dy = -radius; dy <= radius; dy++) {
                E.LogicDebugInfo tile;
                Require(GameWorld.TryReadTile(x + dx, y + dy, out tile), "Pad extends outside the stock map.");
                bool obstruction = tile.structure_layer != 0 ||
                    tile.default_height_layer != pad.Elevation ||
                    (tile.logic_layer & (0x1000 | 0x20000 | 0x80000 | 0x100000)) != 0;
                bool disconnected = requirePath && tile.path_connection_layer <= 0;
                bool grassMissing = grass && (tile.logic2_layer & 16) == 0;
                if (obstruction) pad.Obstructed++;
                if (disconnected) pad.Disconnected++;
                if (grassMissing) pad.MissingGrass++;
                if (obstruction || disconnected || grassMissing) pad.Blocked++;
            }
        return pad;
    }

    private static int[][] Footprint(Building building)
    {
        var cells = new List<int[]>();
        for (int dx = -10; dx <= 10; dx++)
            for (int dy = -10; dy <= 10; dy++) {
                int x = building.X + dx, y = building.Y + dy;
                E.LogicDebugInfo tile;
                if (GameWorld.TryReadTile(x, y, out tile) && tile.structure_layer == building.Id)
                    cells.Add(new[] {x, y});
            }
        return cells.ToArray();
    }

    private sealed class Site
    {
        public int[] Point;
        public Pad Pad;

        internal Site(int[] point, bool grass = false)
        {
            Point = point;
            Pad = Survey(point[0], point[1], grass);
        }
    }

    private static Site[] NearSites(Building[] keeps, int[][] offsets, int[][] reserved = null)
    {
        Site[] result = null;
        foreach (int[] offset in offsets) {
            result = keeps.Select((keep, index) => new Site(new[] {
                keep.X + offset[0] * (index == 0 ? -1 : 1), keep.Y + offset[1]
            })).ToArray();
            if (result.Select((site, index) => site.Pad.Blocked == 0 &&
                (reserved == null || Distance(site.Point[0], site.Point[1], reserved[index][0], reserved[index][1]) >= 14))
                .All(ok => ok))
                return result;
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string data, string work, string map, int seat, int actingSeat, int port)
    {
        Require((seat == 1 || seat == 2) && (actingSeat == 1 || actingSeat == 2), "Seat 1 or 2 required.");
        using (var session = new ForwardPadSession(seat, actingSeat, work, port))
            RunMatch(data, work, map, seat, actingSeat, session);
    }

    private static void RunMatch(string data, string work, string map, int seat, int actingSeat, ForwardPadSession session)
    {
        E.sendPath(Path.Combine(data, "StreamingAssets"), Path.Combine(work, "auto.sav"), work);
        GameBuild.RequireSupportedModule();
        var setup = E.initMultiplayerGame(false, new byte[0]);
        setup.advanced_skirmish_options = 1;
        setup.advopt_pre_build = 0;
        setup.starting_goods_level = 3;
        setup.starting_gamespeed = 40;
        setup.fairness = 3;
        setup.peacetime = 30;
        setup.autosave = 0;
        for (int i = 0; i < 8; i++) setup.start_keep_location_order[i] = i < 2 ? i : -10;
        E.setMultiplayerStartingData(setup);
        E.GameAction(Enums.GameActionCommand.MPConfig, 40, 0);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1, "West", 1, seat == 1, -1);
        E.RegisterMPPlayer(2, "East", 2, seat == 2, -1);
        E.DLL_SetMPRandSeed(Seed);
        var loaded = GameWorld.LoadSkirmishMap(map);
        WriteReport(work, "registration.json", new {seat, actingSeat, loaded.playerID, loaded.mapSize,
            loaded.multiplayerMap, loaded.computer_register0, loaded.computer_register1});
        Require(loaded.mapSize == Width && loaded.multiplayerMap == 1 && loaded.playerID == seat &&
            loaded.computer_register0 == 0 && loaded.computer_register1 == 0,
            "Expected two human seats with local control assigned to " + seat + ". Native local seat: " + loaded.playerID);
        if (seat == 1) E.StartMultiplayerGame(false);
        E.DLL_SetMPRandSeed(Seed);
        E.DLL_StartMultiplayerGameSynced();
        var match = new Match(session, seat);
        match.Advance(120);
        Require(session.Clock >= 60, "The synchronized startup did not advance the native clock.");
        var keeps = match.Board.Buildings().Where(b => b.Type >= 40 && b.Type <= 44).OrderBy(b => b.Owner).ToArray();
        Require(keeps.Length == 2 && keeps[0].Owner == 1 && keeps[1].Owner == 2 &&
            keeps.All(b => Distance(b.X, b.Y, KeepX[b.Owner - 1], KeepY) <= 5), "Wrong native keep positions.");

        // Both replicas survey before either sends orders. Choose the first
        // matched pair that clears the whole footprint on both sides.
        var hovels = NearSites(keeps, new[] {new[] {14, 20}, new[] {23, 20}, new[] {23, 10}, new[] {0, 24}});
        var towers = NearSites(keeps, new[] {new[] {0, -18}, new[] {10, -20}, new[] {16, -22}});
        var granaries = hovels == null ? null : NearSites(keeps,
            new[] {new[] {0, 32}, new[] {-8, 32}, new[] {0, 40}},
            hovels.Select(h => h.Point).ToArray());
        var markets = NearSites(keeps, new[] {new[] {16, -4}, new[] {22, -6}, new[] {24, 0}});
        var forwardHovel = new Site(ForwardHovel);
        var forwardTower = new Site(ForwardTower);
        var orchardSite = new Site(OrchardPad, true);
        WriteReport(work, "game-terrain.json", new {
            keeps, hovels, towers, granaries, markets, forwardHovel, forwardTower, orchardSite
        });
        Require(hovels != null && towers != null && granaries != null &&
            forwardHovel.Pad.Blocked == 0 && forwardTower.Pad.Blocked == 0 && orchardSite.Pad.Blocked == 0,
            "Live terrain preflight found no complete set of clear pads.");

        if (seat != actingSeat) {
            while (!session.Done) {
                Require(session.Frame < FrameLimit, "Actor did not finish within the frame cap.");
                session.Step();
            }
            WriteReport(work, "replica.json", new {
                seat, actingSeat, loaded.playerID, finalTick = session.Frame, clock = session.Clock,
                buildings = match.Board.Buildings()
            });
            return;
        }

        int index = seat - 1;
        Stock startingStock = Stock.Read(match.Economy);
        bool quietStock = match.WaitForQuietStock();
        if (quietStock && markets != null &&
            (Stock.Read(match.Economy).Stone < 24 || Stock.Read(match.Economy).Wood < 40)) {
            var market = match.Place("market", "supply", markets[index].Point);
            if (market.Building != null) {
                for (int i = 0; i < 24 && Stock.Read(match.Economy).Stone < 24; i++) {
                    match.Orders.Buy(Enums.Goods.STORED_STONE_BLOCKS);
                    match.Advance(BuildTicks);
                }
                for (int i = 0; i < 24 && Stock.Read(match.Economy).Wood < 40; i++) {
                    match.Orders.Buy(Enums.Goods.STORED_WOOD_PLANKS);
                    match.Advance(BuildTicks);
                }
                quietStock = match.WaitForQuietStock();
            }
        }
        WorkerRoute route = null;
        if (quietStock) {
            match.Place("hovel", "near-hovel", hovels[index].Point);
            match.Place("tower", "near-tower", towers[index].Point);
            // The central hovel comes before the tower in both fresh matches.
            match.Place("hovel", "forward-hovel", ForwardHovel);
            match.Place("tower", "forward-tower", ForwardTower);
            var granary = match.Place("granary", "route-granary", granaries[index].Point).Building;
            var orchard = match.Place("orchard", "route-orchard", OrchardPad, true).Building;
            if (granary != null && orchard != null)
                route = TraceRoute(match, orchard, granary);
        }
        match.Advance(64);
        session.Step(finish: true);
        WriteReport(work, "seat-" + seat + ".json", new {seed = Seed, width = Width, seat, actingSeat,
            loaded.playerID, keeps, startingStock, quietStock, finalTick = session.Frame, clock = session.Clock,
            placements = match.Placements, buildings = match.Board.Buildings(), route});
        Console.WriteLine("Seat {0}: {1} placements logged. Orchard to granary: {2}.",
            seat, match.Placements.Count, route != null && route.Completed);
    }

    private static void WriteReport(string work, string filename, object report)
    {
        string json = new JavaScriptSerializer().Serialize(report);
        File.WriteAllText(Path.Combine(work, filename), json);
    }

    private sealed class WorkerRoute
    {
        public readonly uint Serial;
        public bool LeftOrchard, Completed;
        public readonly List<int[]> Samples = new List<int[]>();
        internal WorkerRoute(uint serial) { Serial = serial; }
    }

    // Uses the supported build's worker record layout already observed in the
    // gate-traffic probe. The army API intentionally excludes these workers.
    private static WorkerRoute TraceRoute(Match match, Building orchard, Building granary)
    {
        byte* units = (byte*)GameBuild.RequireSupportedModule().ToPointer() + 0x67e8400 + 0x65c;
        var tracks = new Dictionary<uint, WorkerRoute>();
        for (int step = 0; step < RouteTicks; step += 8) {
            match.Advance(8);
            for (int id = 1; id < 10000; id++) {
                byte* row = units + id * 0x490;
                if (*(short*)(row + 0x88) != 2 || row[0x92] != match.Seat || *(ushort*)(row + 0x29c) == 1 ||
                    *(ushort*)(row + 0x8a) != (int)Enums.eChimps.CHIMP_TYPE_FARMER_APPLE)
                    continue;
                uint serial = *(uint*)(row + 0x94);
                if (serial == 0) continue;
                int x = *(ushort*)(row + 0xc0), y = *(ushort*)(row + 0xc2);
                bool atOrchard = Distance(x, y, orchard.X, orchard.Y) <= 5;
                bool atGranary = Distance(x, y, granary.X, granary.Y) <= 5;
                WorkerRoute track;
                if (!tracks.TryGetValue(serial, out track)) {
                    if (!atOrchard) continue;
                    tracks.Add(serial, track = new WorkerRoute(serial));
                }
                int[] last = track.Samples.LastOrDefault();
                if (last == null || last[1] != x || last[2] != y)
                    track.Samples.Add(new[] {match.Tick, x, y});
                if (!atOrchard && !atGranary) track.LeftOrchard = true;
                if (atGranary && track.LeftOrchard) {
                    track.Completed = true;
                    return track;
                }
            }
        }
        return tracks.Values.OrderByDescending(track => track.Samples.Count).ThenBy(track => track.Serial)
            .FirstOrDefault();
    }
}
