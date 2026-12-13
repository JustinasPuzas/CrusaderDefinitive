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
        Bind(args[0]);
        return Start(args);
    }

    internal static void Bind(string data)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request) {
            string path = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")))
            throw new IOException("Could not load the simulation library.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Start(string[] args)
    {
        return Match.Run(args[0], args[1], int.Parse(args[2]), int.Parse(args[3]), args[4], bool.Parse(args[5]), bool.Parse(args[6]),
            args.Length>7 ? int.Parse(args[7]) : 1,args.Length>8 && bool.Parse(args[8]),args.Length>9 && bool.Parse(args[9]),
            args.Length>10 ? int.Parse(args[10]) : 0,args.Length>11 ? args[11] : "Border Patrol",args.Length<=12 || bool.Parse(args[12]), args.Length>13 ? args[13] : null,
            args.Length>14 && bool.Parse(args[14]));
    }
}

public static unsafe class Match
{
    public static readonly string[] Lords={"The Captain","The Iron Warden","The Kestrel","The Sapper"};
    internal static string[] Register(E.MultiplayerSetupData setup, string work, int rivals,
                                      bool warChest, int peaceMinutes, bool prebuilt, string frontier)
    {
        setup.advanced_skirmish_options = 1;
        setup.advopt_pre_build = prebuilt ? 1 : 0;
        setup.advopt_enemy_hps = 1;
        setup.starting_goods_level = warChest ? 3 : 1;
        setup.fairness = 3;
        setup.peacetime = peaceMinutes;
        setup.autosave = 0;
        setup.starting_gamespeed = 40;
        for (int i = 0; i < 8; i++) setup.start_keep_location_order[i] = i <= rivals ? i : -10;
        E.setMultiplayerStartingData(setup);
        E.InitAIVLoading();
        var names=(string[])Lords.Clone();
        if(!String.IsNullOrEmpty(frontier)) {
            if(!FrontierLords.Names.Contains(frontier)) throw new ArgumentException("Unknown Frontier lord.");
            names[0]=frontier;
        }
        E.RegisterMPPlayer(1,names[0],1,true,-1);
        string[] castles = {"Iron Gate", "Falcon Roost", "Breach Yard"};
        for (int i = 0; i < rivals; i++)
            CustomLord.Register(i+2, 30+i, 2, Path.Combine(work, Lords[i+1]+".lordjson"),
                                Path.Combine(work, castles[i]+".aivjson"));
        return names;
    }

    internal static E.LoadMapReturnData LoadFresh(string map, int seed, int rivals)
    {
        var loaded = OfflineSimulation.LoadMap(map, seed);
        if (loaded.mapSize <= 0 || loaded.computer_register0 != 0 || loaded.computer_register1 != 31 ||
            (rivals>=2 && loaded.computer_register2!=32) || (rivals==3 && loaded.computer_register3!=33))
            throw new InvalidDataException("Map did not register the expected player and custom AI seats.");
        return loaded;
    }

    public static int Run(string data, string work, int limit, int seed, string report, bool capture, bool interactive,
                          int rivals, bool terra, bool warChest, int peaceMinutes, string mapName, bool prebuilt,
                          string frontier = null, bool lockstep = false)
    {
        if (lockstep && (interactive || terra)) throw new ArgumentException("Lockstep requires autonomous controllers.");
        string assets = Path.Combine(data, "StreamingAssets");
        string map = Path.Combine(assets, "Maps", mapName+".map");
        if (!File.Exists(map)) throw new FileNotFoundException(map);
        var setup = OfflineSimulation.BeginSetup(assets, work, lockstep: lockstep);
        var names = Register(setup, work, rivals, warChest, peaceMinutes, prebuilt, frontier);
        var loaded = LoadFresh(map, seed, rivals);
        var simulation = OfflineSimulation.Start(seed, lockstep);
        var captain = new Captain(1,names[1],false,Enumerable.Range(2,rivals).ToArray());
        if(!String.IsNullOrEmpty(frontier)) {
            captain.SetFrontier(frontier,new[]{1},1);
            Console.WriteLine("Frontier authority: offline simulation seat 1, mode "+(interactive ? "manual by default" : "autonomous benchmark")+".");
        }
        if(capture) {
            captain.ConfigureRecording(Guid.NewGuid().ToString("N"),1,loaded.mapSize);
            captain.StartRecording(names.Take(rivals+1).ToArray(),data);
        }
        captain.SetMapBounds(loaded.mapSize);
        captain.SetPeaceMinutes(peaceMinutes);
        captain.ConfigureArena(mapName,prebuilt);
        if(terra) captain.EnableCheckpoints();
        bool stopped = false;
        var board = new Battlefield();
        Console.WriteLine(mapName+" | "+names[0]+" vs "+String.Join(", ",names.Skip(1).Take(rivals))+" (allied, prebuilt "+prebuilt+") | seed " + seed);
        int tick = 0;
        bool finished = false;
        OfflineSimulation.AfterTick afterTick = delegate(E.PlayStateReturnData* hud, int* selected)
        {
            int remaining;
            if (peaceMinutes > 0 && tick <= 100 && !captain.SawPeaceTimer && simulation.TryReadPeaceTimer(out remaining))
                captain.ObservePeaceTimer(hud->game_time, remaining);
            if (peaceMinutes > 0 && tick == 110 && !captain.SawPeaceTimer)
                throw new InvalidDataException("The engine did not report the requested peace timer.");
            if (tick == 110 && board.Buildings().Where(b=>b.Type>=(int)Enums.eStructs.STRUCT_KEEP_ONE && b.Type<=(int)Enums.eStructs.STRUCT_KEEP_FIVE).Select(b=>b.Owner).Distinct().Count()!=rivals+1)
                throw new InvalidDataException("Missing starting keeps.");
            if(capture) {
                captain.ObserveRecordingStep(tick,hud,board);
                captain.RecordReplayCheckpoint(tick,hud,board,false);
            }
            if (tick == 1 || tick % 10 == 0 || tick == limit)
            {
                var score = GameWorld.ReadScore();
                finished = (tick >= 50 && captain.ObserveResult(tick,hud,&score,names,rivals)) || tick == limit;
            }
            if (!finished && interactive && tick >= 50 && captain.Manual) {
                if (tick % 10 == 0) captain.ObserveArmy(hud);
                stopped = !captain.ManualTurn(tick, hud, board, selected);
            } else if (!finished && (!interactive || !captain.Manual)) {
                captain.Step(tick, hud, board, selected);
                if (terra && (tick==200 || tick==8000 || tick==24000 || (tick>24000 && (tick-24000)%40000==0)))
                    captain.WaitForAdvice(tick,hud,board);
            }
            if (finished || stopped) {
                if(capture)captain.RecordReplayCheckpoint(tick,hud,board,true);
                var finalScore = GameWorld.ReadScore();
                captain.Finish(tick, seed, hud, &finalScore, report, stopped, warChest ? 10000 : 2000);
            }
        };
        while (!finished && !stopped) {
            tick++;
            simulation.Step(captain.MouseX, captain.MouseY, afterTick, prebuilt);
        }
        return 0;
    }
}
