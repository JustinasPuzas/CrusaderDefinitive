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
    private const int FrameLimit = 20000;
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

        internal StockSnapshot ReadStock()
        {
            var eco = Economy;
            bool gotMarket;
            int stoneBuyCost, stoneBuyAmount, startingGoodsLevel;
            Sim.ReadTradeInfo(out gotMarket, out stoneBuyCost, out stoneBuyAmount, out startingGoodsLevel);
            int stockpiles = Board.Buildings().Count(b => b.Owner == Seat &&
                b.Type == (int)Enums.eStructs.STRUCT_GOODS_YARD);
            return new StockSnapshot {
                Gold = eco.Gold,
                Wood = eco.Stock(Enums.Goods.STORED_WOOD_PLANKS),
                Stone = eco.Stock(Enums.Goods.STORED_STONE_BLOCKS),
                WoodLogs = eco.Stock(Enums.Goods.STORED_WOOD_LOGS),
                Hops = eco.Stock(Enums.Goods.STORED_RAW_HOPS),
                Iron = eco.Stock(Enums.Goods.STORED_IRON_INGOTS),
                PitchRaw = eco.Stock(Enums.Goods.STORED_PITCH_RAW),
                PitchRefined = eco.Stock(Enums.Goods.STORED_PITCH_REFINED),
                Wheat = eco.Stock(Enums.Goods.STORED_RAW_WHEAT),
                Ale = eco.Stock(Enums.Goods.STORED_FOOD_ALE),
                Flour = eco.Stock(Enums.Goods.STORED_FLOUR),
                Population = eco.Population,
                FreePeasants = eco.FreePeasants,
                Clock = eco.Clock,
                Tick = Tick,
                GotMarket = gotMarket,
                StoneBuyCost = stoneBuyCost,
                StoneBuyAmount = stoneBuyAmount,
                StartingGoodsLevel = startingGoodsLevel,
                StockpileCount = stockpiles
            };
        }

        internal bool WaitForQuietStock(out StockSnapshot[] samples)
        {
            int quiet = 0;
            var recorded = new List<StockSnapshot>();
            var prior = ReadStock();
            recorded.Add(prior);
            for (int i = 0; i < ForwardPadControl.QuietMaxWindows; i++) {
                Advance(ForwardPadControl.QuietWindowTicks);
                var current = ReadStock();
                recorded.Add(current);
                quiet = ForwardPadControl.AdvanceQuietStreak(quiet, prior, current);
                if (quiet == ForwardPadControl.QuietWindowsRequired) {
                    samples = recorded.ToArray();
                    return true;
                }
                prior = current;
            }
            samples = recorded.ToArray();
            return false;
        }

        private void SubmitAndReadback(Placement placement, BuildOption option, int x, int y)
        {
            var beforeIds = new HashSet<int>(Board.Buildings().Select(b => b.Id));
            placement.RequestTick = Tick;
            placement.TroopsWithin12 = Board.Army(true).Where(u => u.Distance(x, y) <= 12)
                .Select(u => u.Owner).ToArray();
            Orders.Build(option, x, y);
            placement.Submitted = true;
            Advance(BuildTicks);
            placement.After = ReadStock();
            var observed = Board.Buildings().Where(b => !beforeIds.Contains(b.Id) &&
                Distance(x, y, b.X, b.Y) <= 5).ToArray();
            placement.Observed = observed;
            var matching = observed.Where(b => b.Owner == Seat && b.Type == placement.ExpectedType).ToArray();
            placement.Building = matching.Length == 1 && observed.Length == 1 ? matching[0] : null;
            if (placement.Building != null)
                placement.Footprint = Footprint(placement.Building);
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
            if (placement.Pad.Blocked != 0) {
                placement.GateCode = GateCodes.PadBlocked;
                placement.GateReason = String.Format("pad was blocked ({0} blocked tiles)", placement.Pad.Blocked);
                placement.Before = ReadStock();
                placement.Observed = new Building[0];
                return placement;
            }

            placement.IdleBefore = ReadStock();
            Advance(BuildTicks);
            placement.Before = ReadStock();
            if (!placement.Before.SameResources(placement.IdleBefore) ||
                placement.Before.Clock <= placement.IdleBefore.Clock) {
                placement.GateCode = GateCodes.UnstableStock;
                placement.GateReason = placement.Before.Clock <= placement.IdleBefore.Clock
                    ? "pre-placement idle clock did not advance"
                    : "stocks drifted during pre-placement idle window";
                placement.Observed = new Building[0];
                return placement;
            }
            SubmitAndReadback(placement, option, x, y);
            return placement;
        }

        internal Placement Gated(string name, string role, int[] point, GateDecision decision, bool grass = false)
        {
            var option = BuildOption.Find(name);
            var placement = new Placement {
                Role = role,
                Name = name,
                GateCode = decision != null ? decision.Code : null,
                GateReason = decision != null ? decision.Reason : null,
                Seat = Seat,
                Requested = point,
                ExpectedType = (int)option.Structure,
                Submitted = false,
                Pad = Survey(point[0], point[1], grass),
                Before = ReadStock(),
                Observed = new Building[0]
            };
            Placements.Add(placement);
            return placement;
        }

        internal bool TryPlaceAdjacentStockpile(int[][] reservedPoints, int targetStone)
        {
            var option = BuildOption.Find("stockpile");
            var existing = Board.Buildings()
                .Where(b => b.Owner == Seat && b.Type == (int)option.Structure)
                .OrderBy(b => b.Id)
                .ToArray();
            foreach (var yard in existing) {
                var cells = Footprint(yard);
                int minX = cells.Length > 0 ? cells.Min(c => c[0]) : yard.X;
                int maxX = cells.Length > 0 ? cells.Max(c => c[0]) : yard.X + 4;
                int minY = cells.Length > 0 ? cells.Min(c => c[1]) : yard.Y;
                int maxY = cells.Length > 0 ? cells.Max(c => c[1]) : yard.Y + 4;
                foreach (var point in ForwardPadControl.AdjacentStockpileCandidates(
                    minX, maxX, minY, maxY, reservedPoints, 10)) {
                    var before = ReadStock();
                    if (before.Stone >= targetStone)
                        return false;
                    var pad = Survey(point[0], point[1], false, true, 2);
                    if (pad.Blocked != 0) continue;
                    string role = Placements.Any(p => p.Role == "supply-stockpile")
                        ? "supply-stockpile-" + (Placements.Count(p => p.Role.StartsWith("supply-stockpile")) + 1)
                        : "supply-stockpile";
                    var placement = new Placement {
                        Role = role,
                        Name = "stockpile",
                        Seat = Seat,
                        Requested = point,
                        ExpectedType = (int)option.Structure,
                        Pad = pad,
                        Before = before
                    };
                    Placements.Add(placement);
                    SubmitAndReadback(placement, option, point[0], point[1]);
                    if (placement.Building != null)
                        return true;
                }
            }
            return false;
        }
    }

    private sealed class MatchSupplyPort : ISupplyPort
    {
        private readonly Match match;
        private readonly int[] marketPoint;
        private readonly int[][] reservedPoints;

        internal MatchSupplyPort(Match match, int[] marketPoint, int[][] reservedPoints)
        {
            this.match = match;
            this.marketPoint = marketPoint;
            this.reservedPoints = reservedPoints;
        }

        public StockSnapshot ReadStock() { return match.ReadStock(); }
        public bool WaitForQuietStock(out StockSnapshot[] samples) { return match.WaitForQuietStock(out samples); }
        public bool PlaceMarket() { return match.Place("market", "supply", marketPoint).Building != null; }
        public bool PlaceAdjacentStockpile(int targetStone) { return match.TryPlaceAdjacentStockpile(reservedPoints, targetStone); }
        public void Sell(int goodsId) { match.Orders.Sell((Enums.Goods)goodsId); match.Advance(BuildTicks); }
        public void Buy(int goodsId) { match.Orders.Buy((Enums.Goods)goodsId); match.Advance(BuildTicks); }
    }

    private sealed class Pad
    {
        public int Radius, Blocked, Elevation, MissingGrass, Obstructed, Disconnected;
    }

    private sealed class Placement
    {
        public string Role, Name, GateCode, GateReason;
        public int Seat, ExpectedType, RequestTick;
        public int[] Requested, TroopsWithin12;
        public bool Submitted;
        public Pad Pad;
        public StockSnapshot IdleBefore, Before, After;
        public Building Building;
        public Building[] Observed;
        public int[][] Footprint;
    }

    private static void VerifyGoodsIds()
    {
        Require((int)Enums.Goods.STORED_WOOD_LOGS == StockpileGoods.WoodLogs &&
            (int)Enums.Goods.STORED_WOOD_PLANKS == StockpileGoods.WoodPlanks &&
            (int)Enums.Goods.STORED_RAW_HOPS == StockpileGoods.RawHops &&
            (int)Enums.Goods.STORED_STONE_BLOCKS == StockpileGoods.StoneBlocks &&
            (int)Enums.Goods.STORED_IRON_INGOTS == StockpileGoods.IronIngots &&
            (int)Enums.Goods.STORED_PITCH_RAW == StockpileGoods.PitchRaw &&
            (int)Enums.Goods.STORED_PITCH_REFINED == StockpileGoods.PitchRefined &&
            (int)Enums.Goods.STORED_RAW_WHEAT == StockpileGoods.RawWheat &&
            (int)Enums.Goods.STORED_FOOD_ALE == StockpileGoods.Ale &&
            (int)Enums.Goods.STORED_FLOUR == StockpileGoods.Flour,
            "StockpileGoods IDs do not match Enums.Goods.");
    }

    private static PlacementWindow ToWindow(Placement placement)
    {
        if (placement == null) return null;
        return new PlacementWindow {
            Submitted = placement.Submitted,
            RequestTick = placement.RequestTick,
            PadBlocked = placement.Pad != null ? placement.Pad.Blocked : -1,
            IdleBefore = placement.IdleBefore,
            Before = placement.Before,
            After = placement.After
        };
    }

    private static void GateMeasuredRoles(Match match, int[] nearHovel, int[] nearTower, GateDecision decision)
    {
        match.Gated("hovel", "near-hovel", nearHovel, decision);
        match.Gated("tower", "near-tower", nearTower, decision);
        match.Gated("hovel", "forward-hovel", ForwardHovel, decision);
        match.Gated("tower", "forward-tower", ForwardTower, decision);
    }

    private static ControlCheck VerifyControl(Placement placement, PaidResource required)
    {
        return ForwardPadControl.VerifyControl(new ControlEvidence {
            Seat = placement.Seat,
            ExpectedType = placement.ExpectedType,
            Window = ToWindow(placement),
            PadBlocked = placement.Pad != null ? placement.Pad.Blocked : -1,
            PadElevation = placement.Pad != null ? placement.Pad.Elevation : 0,
            Requested = placement.Requested,
            HasBuilding = placement.Building != null,
            BuildingOwner = placement.Building != null ? placement.Building.Owner : 0,
            BuildingType = placement.Building != null ? placement.Building.Type : 0,
            BuildingX = placement.Building != null ? placement.Building.X : 0,
            BuildingY = placement.Building != null ? placement.Building.Y : 0,
            ObservedCount = placement.Observed != null ? placement.Observed.Length : -1,
            Footprint = placement.Footprint,
            Required = required
        });
    }

    private static int Distance(int x, int y, int otherX, int otherY)
    {
        return Math.Max(Math.Abs(x - otherX), Math.Abs(y - otherY));
    }

    private static Pad Survey(int x, int y, bool grass, bool requirePath = true, int radius = 4)
    {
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

    private static Site[] NearSites(
        Building[] keeps, int[][] offsets, int? requiredElevation, params Site[][] reservedGroups)
    {
        Site[] fallback = null;
        foreach (int[] offset in offsets) {
            var result = keeps.Select((keep, index) => new Site(new[] {
                keep.X + offset[0] * (index == 0 ? -1 : 1), keep.Y + offset[1]
            })).ToArray();
            bool ok = true;
            bool elevationMatched = true;
            for (int index = 0; index < result.Length && ok; index++) {
                if (result[index].Pad.Blocked != 0) {
                    ok = false;
                    break;
                }
                if (requiredElevation.HasValue && result[index].Pad.Elevation != requiredElevation.Value)
                    elevationMatched = false;
                if (reservedGroups != null) {
                    foreach (var group in reservedGroups) {
                        if (group == null) continue;
                        if (Distance(result[index].Point[0], result[index].Point[1],
                            group[index].Point[0], group[index].Point[1]) < 14) {
                            ok = false;
                            break;
                        }
                    }
                }
            }
            if (!ok) continue;
            if (elevationMatched) return result;
            if (fallback == null) fallback = result;
        }
        return fallback;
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
        VerifyGoodsIds();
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

        // Survey the fixed forward pads first so near-home controls prefer pads at
        // the same elevation before either replica sends orders.
        var forwardHovel = new Site(ForwardHovel);
        var forwardTower = new Site(ForwardTower);
        var orchardSite = new Site(OrchardPad, true);
        var hovels = NearSites(keeps, new[] {new[] {14, 20}, new[] {23, 20}, new[] {23, 10}, new[] {0, 24}},
            forwardHovel.Pad.Elevation);
        var towers = NearSites(keeps, new[] {new[] {0, -18}, new[] {10, -20}, new[] {16, -22}},
            forwardTower.Pad.Elevation, hovels);
        var granaries = NearSites(keeps, new[] {new[] {0, 32}, new[] {-8, 32}, new[] {0, 40}},
            null, hovels, towers);
        var markets = NearSites(keeps, new[] {
            new[] {16, -4}, new[] {22, -6}, new[] {24, 0}, new[] {28, -4}, new[] {26, -12}, new[] {26, 12}
        }, null, hovels, towers, granaries);
        WriteReport(work, "game-terrain.json", new {
            keeps, hovels, towers, granaries, markets, forwardHovel, forwardTower, orchardSite
        });
        Require(hovels != null && towers != null && granaries != null && markets != null &&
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
        StockSnapshot startingStock = match.ReadStock();
        StockSnapshot[] initialQuietSamples;
        bool initialQuiet = match.WaitForQuietStock(out initialQuietSamples);
        bool quietStock = initialQuiet;
        SupplyReport supply = null;
        SupplyReport towerTopUp = null;
        ControlCheck nearHovelControl = null;
        ControlCheck nearTowerControl = null;
        WorkerRoute route = null;

        if (!initialQuiet) {
            GateMeasuredRoles(match, hovels[index].Point, towers[index].Point,
                GateDecision.Deny(GateCodes.UnstableStock, "stocks did not stabilize before supply"));
        } else {
            var reservedForStockpile = new[] {
                hovels[index].Point, towers[index].Point, granaries[index].Point,
                markets[index].Point, ForwardHovel, ForwardTower, OrchardPad
            };
            var supplyPort = new MatchSupplyPort(match, markets[index].Point, reservedForStockpile);
            supply = ForwardPadSupply.Fund(
                supplyPort,
                ForwardPadSupply.DefaultTargetStone,
                ForwardPadSupply.DefaultMinWood,
                ForwardPadSupply.DefaultTrimWoodCap);
            quietStock = supply.QuietAfterSupply;

            if (!quietStock) {
                string reason = !String.IsNullOrEmpty(supply.FailureReason)
                    ? supply.FailureReason : "stocks did not stabilize after supply";
                GateMeasuredRoles(match, hovels[index].Point, towers[index].Point,
                    GateDecision.Deny(GateCodes.UnstableStock, reason));
            } else {
                var nearHovelDecision = ForwardPadControl.CanAttemptNearHovel(supply, match.ReadStock());
                Placement nearHovel = nearHovelDecision.Allowed
                    ? match.Place("hovel", "near-hovel", hovels[index].Point)
                    : match.Gated("hovel", "near-hovel", hovels[index].Point, nearHovelDecision);
                nearHovelControl = VerifyControl(nearHovel, PaidResource.Wood);

                var nearTowerDecision = ForwardPadControl.CanAttemptNearTower(supply, match.ReadStock());
                Placement nearTower = nearTowerDecision.Allowed
                    ? match.Place("tower", "near-tower", towers[index].Point)
                    : match.Gated("tower", "near-tower", towers[index].Point, nearTowerDecision);
                nearTowerControl = VerifyControl(nearTower, PaidResource.Stone);

                bool topUpReady = true;
                if (nearTowerControl.Passed && match.ReadStock().Stone < nearTowerControl.StoneDebit) {
                    towerTopUp = ForwardPadSupply.TopUpStone(
                        supplyPort, nearTowerControl.StoneDebit, supply.MarketPlaced);
                    quietStock = towerTopUp.QuietAfterSupply;
                    topUpReady = ForwardPadControl.IsTopUpFunded(towerTopUp, nearTowerControl.StoneDebit);
                }

                // The central hovel comes before the tower in both fresh matches.
                int forwardHovelElevation = Survey(ForwardHovel[0], ForwardHovel[1], false).Elevation;
                var hovelDecision = !quietStock
                    ? GateDecision.Deny(GateCodes.UnstableStock, "stocks did not stabilize before forward-hovel")
                    : ForwardPadControl.CanCompareForward(
                        nearHovelControl, match.ReadStock(), PaidResource.Wood, forwardHovelElevation);
                Placement forwardHovelPlacement = hovelDecision.Allowed
                    ? match.Place("hovel", "forward-hovel", ForwardHovel)
                    : match.Gated("hovel", "forward-hovel", ForwardHovel, hovelDecision);

                // Compare the forward tower pad only after funded stone, a passing near-home
                // tower control, matching elevation, and an earlier completed forward hovel window.
                int forwardTowerElevation = Survey(ForwardTower[0], ForwardTower[1], false).Elevation;
                GateDecision towerDecision;
                if (!quietStock) {
                    towerDecision = GateDecision.Deny(GateCodes.UnstableStock, "stocks did not stabilize before forward-tower");
                } else if (!topUpReady) {
                    string reason = towerTopUp != null && !String.IsNullOrEmpty(towerTopUp.FailureReason)
                        ? towerTopUp.FailureReason : "stone top-up did not fund forward-tower";
                    towerDecision = GateDecision.Deny(GateCodes.InsufficientResources, reason);
                } else {
                    towerDecision = ForwardPadControl.CanCompareForwardTower(
                        nearTowerControl, ToWindow(forwardHovelPlacement), match.ReadStock(), forwardTowerElevation);
                }
                if (towerDecision.Allowed) {
                    match.Place("tower", "forward-tower", ForwardTower);
                } else {
                    match.Gated("tower", "forward-tower", ForwardTower, towerDecision);
                }

                if (quietStock) {
                    var granary = match.Place("granary", "route-granary", granaries[index].Point).Building;
                    var orchard = match.Place("orchard", "route-orchard", OrchardPad, true).Building;
                    if (granary != null && orchard != null)
                        route = TraceRoute(match, orchard, granary);
                }
            }
        }
        match.Advance(64);
        session.Step(finish: true);
        WriteReport(work, "seat-" + seat + ".json", new {
            seed = Seed, width = Width, seat, actingSeat,
            loaded.playerID, keeps, startingStock, initialQuietSamples, quietStock,
            supply, towerTopUp, nearHovelControl, nearTowerControl,
            finalTick = session.Frame, clock = session.Clock,
            placements = match.Placements, buildings = match.Board.Buildings(), route
        });
        Console.WriteLine(
            "Seat {0}: {1} placements logged. Stone funded: {2}. Near tower passed: {3} (stone debit {4}). Orchard to granary: {5}.",
            seat, match.Placements.Count,
            supply != null && supply.FundedStone,
            nearTowerControl != null && nearTowerControl.Passed,
            nearTowerControl != null ? nearTowerControl.StoneDebit : 0,
            route != null && route.Completed);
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
