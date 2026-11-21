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
using Crusader.Offline;
using E = EngineInterface;

// Test driver for the private native runner. No mod rules are active.
internal sealed unsafe class ForwardPadProbe : NativeMapSession
{
    private const int Width = 800, Seed = 615, BuildTicks = 8, RouteTicks = 8000;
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
            if (args.Length != 4) throw new ArgumentException("Expected data, work, map and write/seat.");
            string data = Path.GetFullPath(args[0]);
            string work = Path.GetFullPath(args[1]);
            string map = Path.GetFullPath(args[2]);
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
                string file = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            Require(SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")), "Missing native engine.");
            if (args[3] == "write") Write(data, work, map);
            else Run(data, work, map, int.Parse(args[3]));
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Write(string data, string work, string map)
    {
        E.sendPath(Path.Combine(data, "StreamingAssets"), Path.Combine(work, "auto.sav"), work);
        GameBuild.RequireSupportedModule();
        var editor = new ForwardPadProbe();
        E.LoadMapReturnData loaded = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(Width, 0, false, true, (byte*)&loaded);
        Require(loaded.errorCode == 1 && loaded.mapSize == Width && loaded.multiplayerMap == 1,
            "Unable to create a stock-size skirmish editor map.");
        E.DLL_SetMPRandSeed(Seed);
        editor.Tick();
        E.DLL_SetEditorPlayer(1);
        int grass = (int)Enums.eMappers.MAPPER_GRASS;
        for (int x = 320; x <= 480; x += 8)
            for (int y = 368; y <= 448; y += 8)
                editor.Stamp(grass, x, y, 10, 1);
        for (int seat = 1; seat <= 2; seat++) {
            E.DLL_SetEditorPlayer(seat);
            editor.Stamp((int)Enums.eMappers.MAPPER_KEEP1, KeepX[seat - 1], KeepY, 0, seat);
        }
        byte[] title = Encoding.ASCII.GetBytes("Forward Pad Probe");
        fixed (byte* t = title) E.DLL_SetUTF8MapName(t, title.Length, t, title.Length);
        byte[] filename = Encoding.Unicode.GetBytes(map);
        fixed (byte* p = filename)
            Require(E.DLL_SaveSaveGame(p, filename.Length, 400, 400, 400, 400, false, false, true) > 0,
                "Unable to write the private skirmish map.");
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
        internal readonly OfflineSimulation Sim;
        internal readonly Battlefield Board = new Battlefield();
        internal readonly PlayerOrders Orders;
        internal readonly int Seat;
        internal PlayerEconomy Economy;
        internal int Tick;
        internal readonly List<Placement> Placements = new List<Placement>();

        internal Match(OfflineSimulation sim, int seat)
        {
            Sim = sim;
            Seat = seat;
            Orders = new PlayerOrders(seat);
        }

        internal void Advance(int ticks)
        {
            for (int i = 1; i <= ticks; i++)
                Sim.Step(-1, -1, (hud, selection) => {
                    if (i == ticks) Economy = new PlayerEconomy(hud);
                });
            Tick += ticks;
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
        public int Radius, Blocked, Elevation;
    }

    private sealed class Stock
    {
        public int Gold, Wood, Stone, Population, FreePeasants, Clock;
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

    private static Pad Survey(int x, int y, bool grass)
    {
        const int radius = 4;
        E.LogicDebugInfo centre;
        Require(GameWorld.TryReadTile(x, y, out centre), "Pad centre outside the stock map.");
        var pad = new Pad { Radius = radius, Elevation = centre.default_height_layer };
        for (int dx = -radius; dx <= radius; dx++)
            for (int dy = -radius; dy <= radius; dy++) {
                E.LogicDebugInfo tile;
                if (!GameWorld.TryReadTile(x + dx, y + dy, out tile) ||
                    tile.structure_layer != 0 || tile.path_connection_layer <= 0 ||
                    tile.default_height_layer != pad.Elevation ||
                    (tile.logic_layer & (0x1000 | 0x20000 | 0x80000 | 0x100000)) != 0 ||
                    (grass && (tile.logic2_layer & 16) == 0))
                    pad.Blocked++;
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string data, string work, string map, int seat)
    {
        Require(seat == 1 || seat == 2, "Seat 1 or 2 required.");
        var setup = OfflineSimulation.BeginSetup(Path.Combine(data, "StreamingAssets"), work);
        setup.advanced_skirmish_options = 1;
        setup.advopt_pre_build = 0;
        setup.starting_goods_level = 3;
        setup.starting_gamespeed = 40;
        setup.fairness = 3;
        setup.peacetime = 30;
        setup.autosave = 0;
        for (int i = 0; i < 8; i++) setup.start_keep_location_order[i] = i < 2 ? i : -10;
        E.setMultiplayerStartingData(setup);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1, "West", 1, seat == 1, -1);
        E.RegisterMPPlayer(2, "East", 2, seat == 2, -1);
        var loaded = OfflineSimulation.LoadMap(map, Seed);
        Require(loaded.mapSize == Width && loaded.multiplayerMap == 1 && loaded.playerID == seat &&
            loaded.computer_register0 == 0 && loaded.computer_register1 == 0,
            "Expected two human seats with local control assigned to " + seat + ". Native local seat: " + loaded.playerID);
        var match = new Match(OfflineSimulation.Start(Seed), seat);
        match.Advance(120);
        var keeps = match.Board.Buildings().Where(b => b.Type >= 40 && b.Type <= 44).OrderBy(b => b.Owner).ToArray();
        Require(keeps.Length == 2 && keeps[0].Owner == 1 && keeps[1].Owner == 2 &&
            keeps.All(b => Distance(b.X, b.Y, KeepX[b.Owner - 1], KeepY) <= 5), "Wrong native keep positions.");
        var home = keeps[seat - 1];
        Stock startingStock = Stock.Read(match.Economy);
        if (startingStock.Stone < 60 || startingStock.Wood < 60) {
            var market = match.Place("market", "supply", new[] {home.X - 16, home.Y - 4});
            if (market.Building != null) {
                for (int i = 0; i < 24 && Stock.Read(match.Economy).Stone < 60; i++) {
                    match.Orders.Buy(Enums.Goods.STORED_STONE_BLOCKS);
                    match.Advance(4);
                }
                for (int i = 0; i < 24 && Stock.Read(match.Economy).Wood < 60; i++) {
                    match.Orders.Buy(Enums.Goods.STORED_WOOD_PLANKS);
                    match.Advance(4);
                }
            }
        }
        match.Place("hovel", "near-hovel", new[] {home.X, home.Y + 18});
        match.Place("tower", "near-tower", new[] {home.X, home.Y - 18});
        // Test the hovel before the tower so neither seat relies on a new anchor.
        match.Place("hovel", "forward-hovel", ForwardHovel);
        match.Place("tower", "forward-tower", ForwardTower);
        var granary = match.Place("granary", "route-granary", new[] {home.X, home.Y + 32}).Building;
        var orchard = match.Place("orchard", "route-orchard", OrchardPad, true).Building;
        var route = granary != null && orchard != null ? TraceRoute(match, orchard, granary) : null;
        var report = new { seed = Seed, width = Width, seat, loaded.playerID, keeps, startingStock,
            finalTick = match.Tick, placements = match.Placements, route };
        string json = new JavaScriptSerializer().Serialize(report);
        File.WriteAllText(Path.Combine(work, "seat-" + seat + ".json"), json);
        Console.WriteLine("Seat {0}: {1} placements logged. Orchard to granary: {2}.",
            seat, match.Placements.Count, route != null && route.Completed);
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
