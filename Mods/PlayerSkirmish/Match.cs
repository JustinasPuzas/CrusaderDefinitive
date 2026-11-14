using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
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
        E.sendPath(assets, Path.Combine(work, "auto.sav"), work);
        var setup = E.initMultiplayerGame(true, new byte[0]);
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
        E.RegisterSkirmishUser(2, 30, 0, 0);
        var json = new JavaScriptSerializer();
        var profile = json.Deserialize<CustomisationFileManager.LordRoot>(File.ReadAllText(Path.Combine(work, "The Iron Warden.lordjson")));
        var castle = json.Deserialize<AIVLoader.SaveData>(File.ReadAllText(Path.Combine(work, "Iron Gate.aivjson")));
        var config = E.CreateAILordConfigData(profile.lord);
        E.ImportAIV(1, 0, castle.GetRawData(), 1);
        E.setCustomLordConfig(ref config, 2);
        E.DLL_SetMPRandSeed(seed);
        E.LoadMapReturnData loaded = new E.LoadMapReturnData();
        byte[] path = Encoding.Unicode.GetBytes(map), name = Encoding.Unicode.GetBytes(Path.GetFileName(map));
        fixed (byte* p = path, n = name)
        {
            E.DLL_LoadMapToPlay(-1, p, path.Length, (byte*)&loaded, false, n, name.Length, false, -1, 0, false);
        }
        if (loaded.mapSize != 400 || loaded.computer_register0 != 0 || loaded.computer_register1 != 31)
            throw new InvalidDataException("Expected a local human seat and a custom AI on Border Patrol.");
        E.StartMultiplayerGame(false);
        E.DLL_SetMPRandSeed(seed);
        var captain = new Captain();
        bool stopped = false;
        var board = new Battlefield();
        var tiles = new short[14700000];
        var radar = new byte[4 * 802 * 802];
        var state = new byte[Math.Max(Marshal.SizeOf(typeof(E.PlayStateReturnData)), 2000000)];
        var chores = new byte[1000000];
        var selection = new int[20000];
        Console.WriteLine("Border Patrol | The Captain (human seat) vs The Iron Warden (prebuilt) | seed " + seed);
        E.multiplayer_stats_export score = new E.multiplayer_stats_export();
        int tick = 0;
        fixed (short* t = tiles) fixed (byte* r = radar, d = state, c = chores) fixed (int* selected = selection)
        {
            E.PlayStateReturnData* hud = (E.PlayStateReturnData*)d;
            for (tick = 1; tick <= limit; tick++)
            {
                E.DLL_RunTick(t, r, false, captain.MouseX, captain.MouseY, false, false, false, d, false, false, false, false, false, false, false, false,
                    0, 0, 32, 32, 128, 128, 1, 1, false, false, 400, 400, c, selected, false, -1, -1, 0, 32, 0, 32);
                if (capture && (tick == 1 || tick % Math.Max(300, limit / 550) == 0))
                    captain.Capture(tick, hud, board);
                if (tick == 1 || tick % 10 == 0 || tick == limit)
                {
                    E.DLL_GetMPScoreData((byte*)&score);
                    if (score.time_lord_killed[1] != 0 || score.time_lord_killed[2] != 0 || tick == limit) break;
                }
                if (interactive && tick >= 50 && captain.Manual) {
                    if (tick % 10 == 0) captain.ObserveArmy(hud);
                    if (!captain.ManualTurn(tick, hud, board, selected)) { stopped = true; break; }
                } else if (!interactive || !captain.Manual) {
                    captain.Step(tick, hud, board, selected);
                }
            }
            if (capture) captain.Capture(tick, hud, board);
            E.DLL_GetMPScoreData((byte*)&score);
            captain.Finish(tick, seed, hud, &score, report, stopped);
        }
        return 0;
    }
}
