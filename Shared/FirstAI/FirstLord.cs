using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using Crusader.Offline;
using E = EngineInterface;

// The strategy owns one seat. The host below supplies the real simulation and ticks.
internal sealed unsafe class FirstLord
{
    private readonly int seat;
    private readonly Battlefield board;
    private readonly PlayerOrders orders;
    private readonly BuildOption granary = BuildOption.Find("granary");
    private int candidate;

    internal FirstLord(int seat)
    {
        this.seat = seat;
        board = new Battlefield();
        orders = new PlayerOrders(seat);
    }

    internal bool Step(E.PlayStateReturnData* hud)
    {
        var economy = new PlayerEconomy(hud);
        if (economy.Clock < 100 || economy.Clock % 40 != 0) return false;

        var buildings = board.Buildings();
        var placed = buildings.FirstOrDefault(b => b.Owner == seat && b.Type == (int)granary.Structure);
        if (placed != null)
        {
            Console.WriteLine("Confirmed seat {0} granary at ({1}, {2}), clock {3}.",
                seat, placed.X, placed.Y, economy.Clock);
            return true;
        }

        var keep = buildings.FirstOrDefault(b => b.Owner == seat && b.Type >= 40 && b.Type <= 44);
        int wood = economy.Stock(Enums.Goods.STORED_WOOD_PLANKS);
        if (keep == null || wood < 10 || candidate >= 24) return false;

        // Try different positions near this keep, with a tick gap to observe each result.
        int x = keep.X - 12 + candidate % 6;
        int y = keep.Y - 10 + 5 * (candidate / 6);
        candidate++;
        E.LogicDebugInfo tile;
        if (GameWorld.TryReadTile(x, y, out tile) && tile.structure_layer == 0 && tile.path_connection_layer > 0)
        {
            Console.WriteLine("Clock {0}: seat {1} has {2} wood. Requesting granary at ({3}, {4}).",
                economy.Clock, seat, wood, x, y);
            orders.Build(granary, x, y);
        }
        return false;
    }
}

internal static unsafe class PracticeMatch
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        try
        {
            string data = args[0];
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            {
                string path = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")))
                throw new IOException("Could not find the native simulation directory.");
            return Run(args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    // Set the DLL and managed assembly search paths before loading game types.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        const int seat = 1;
        const int seed = 1234;
        string assets = Path.Combine(args[0], "StreamingAssets");
        var rules = OfflineSimulation.BeginSetup(assets, args[1]);
        rules.peacetime = 5;
        rules.starting_goods_level = 1;
        rules.starting_gamespeed = 40;
        rules.autosave = 0;
        rules.advanced_skirmish_options = 1;
        rules.advopt_pre_build = 0;
        for (int i = 0; i < GameWorld.MaxSeats; i++) rules.start_keep_location_order[i] = i < 2 ? i : -10;
        E.setMultiplayerStartingData(rules);
        E.InitAIVLoading();
        E.RegisterMPPlayer(seat, args[2], 1, true, -1);
        bool custom = args.Length == 5;
        if (custom) CustomLord.Register(2, 30, 2, args[3], args[4]);
        else E.RegisterSkirmishUser(2, 0, 0, 2);

        var map = OfflineSimulation.LoadMap(Path.Combine(assets, "Maps", "Border Patrol.map"), seed);
        if (map.playerID != seat || map.mapSize != 400 || map.computer_register1 != (custom ? 31 : 1))
            throw new InvalidDataException("The map did not start with the expected controller and opponent.");

        var simulation = OfflineSimulation.Start(seed);
        var lord = new FirstLord(seat);
        bool confirmed = false;
        for (int i = 0; i < 1400 && !confirmed; i++)
            simulation.Step(-1, -1, (hud, selection) => confirmed = lord.Step(hud));
        if (!confirmed) throw new InvalidDataException("No granary was confirmed. Check resources and candidate tiles.");
        return 0;
    }
}
