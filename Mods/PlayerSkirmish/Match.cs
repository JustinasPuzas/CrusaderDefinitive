using System;
using System.IO;
using System.Linq;
using Crusader.Game;
using Crusader.Offline;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using E = EngineInterface;

public static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        string data = args[0];
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request) {
            string path = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")))
            throw new IOException("Could not load the simulation library.");
        return Start(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Start(string[] args)
    {
        return Match.Run(args[0], args[1], int.Parse(args[2]), int.Parse(args[3]), args[4], bool.Parse(args[5]), bool.Parse(args[6]));
    }
}

public static unsafe class Match
{
    public static int Run(string data, string work, int limit, int seed, string report, bool capture, bool interactive)
    {
        string assets = Path.Combine(data, "StreamingAssets");
        string map = Path.Combine(assets, "Maps", "Border Patrol.map");
        if (!File.Exists(map)) throw new FileNotFoundException(map);
        var setup = OfflineSimulation.BeginSetup(assets, work);
        setup.advanced_skirmish_options = 1;
        setup.advopt_pre_build = 1;
        setup.advopt_enemy_hps = 1;
        setup.starting_goods_level = 1;
        setup.fairness = 3;
        setup.autosave = 0;
        setup.starting_gamespeed = 40;
        for (int i = 0; i < 8; i++) setup.start_keep_location_order[i] = i < 2 ? i : -10;
        E.setMultiplayerStartingData(setup);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1, "The Captain", 0, true, -1);
        CustomLord.Register(2, 30, 0, Path.Combine(work, "The Iron Warden.lordjson"),
            Path.Combine(work, "Iron Gate.aivjson"));
        var loaded = OfflineSimulation.LoadMap(map, seed);
        if (loaded.mapSize != 400 || loaded.computer_register0 != 0 || loaded.computer_register1 != 31)
            throw new InvalidDataException("Expected a local human seat and a custom AI on Border Patrol.");
        var simulation = OfflineSimulation.Start(seed);
        var captain = new Captain();
        bool stopped = false;
        var board = new Battlefield();
        Console.WriteLine("Border Patrol | The Captain (human seat) vs The Iron Warden (prebuilt) | seed " + seed);
        int tick = 0;
        bool finished = false;
        OfflineSimulation.AfterTick afterTick = delegate(E.PlayStateReturnData* hud, int* selected)
        {
            if (capture && (tick == 1 || tick % Math.Max(300, limit / 550) == 0))
                captain.Capture(tick, hud, board);
            if (tick == 1 || tick % 10 == 0 || tick == limit)
            {
                var score = GameWorld.ReadScore();
                finished = score.time_lord_killed[1] != 0 || score.time_lord_killed[2] != 0 || tick == limit;
            }
            if (!finished && interactive && tick >= 50 && captain.Manual) {
                if (tick % 10 == 0) captain.ObserveArmy(hud);
                stopped = !captain.ManualTurn(tick, hud, board, selected);
            } else if (!finished && (!interactive || !captain.Manual)) {
                captain.Step(tick, hud, board, selected);
            }
            if (finished || stopped) {
                if (capture) captain.Capture(tick, hud, board);
                var finalScore = GameWorld.ReadScore();
                captain.Finish(tick, seed, hud, &finalScore, report, stopped);
            }
        };
        while (!finished && !stopped) {
            tick++;
            simulation.Step(captain.MouseX, captain.MouseY, afterTick);
        }
        return 0;
    }
}
