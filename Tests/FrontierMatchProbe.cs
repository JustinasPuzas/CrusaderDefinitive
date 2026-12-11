using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

// Run the production helper and frame exchange in five separate native replicas.
internal static unsafe class FrontierMatchProbe
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        try
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
                string path = Path.Combine(args[0], "Managed", new AssemblyName(request.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            if (!SetDllDirectory(Path.Combine(args[0], "Plugins", "x86_64")))
                throw new IOException("Could not load the native simulation.");
            return Run(args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        string data = args[0], map = args[1], helper = args[2], work = args[3];
        string mode = args[4];
        bool prebuilt = Boolean.Parse(args[5]);
        int limit = Int32.Parse(args[6]);
        int peaceMinutes = Int32.Parse(args[8]);
        bool online = args.Length > 9 && Boolean.Parse(args[9]);
        bool expectNoPeaceFighters = args.Length > 10 && Boolean.Parse(args[10]);
        Directory.CreateDirectory(work);
        var names = FrontierLords.Names.ToArray();
        Require(names.Length == 4 && names.Distinct().Count() == 4, "Expected four distinct Frontier lord names.");
        var roster = new SkirmishRoster(1, 2, names[0]);
        for (int i = 0; i < names.Length; i++) roster.AddController(i + 2, names[i]);
        var processes = new Dictionary<int, Process>();
        var wires = new SortedDictionary<int, DuelWire>();
        var logs = new List<StreamWriter>();
        string session = Guid.NewGuid().ToString("N");
        bool success = false;
        try
        {
            E.sendPath(Path.Combine(data, "StreamingAssets"), Path.Combine(work, "auto.sav"), work);
            var setup = E.initMultiplayerGame(false, new byte[0]);
            setup.starting_gamespeed = 40;
            setup.peacetime = peaceMinutes;
            setup.starting_goods_level = 1;
            setup.fairness = 3;
            setup.autosave = 0;
            setup.advanced_skirmish_options = 1;
            setup.advopt_pre_build = prebuilt ? 1 : 0;
            setup.advopt_enemy_hps = 1;
            for (int i = 0; i < 8; i++) setup.start_keep_location_order[i] = i < 6 ? i : -10;
            // This table maps each map start to a player index, the inverse of a seat-to-start list.
            int[] startOrder = { 0, 5, 1, 2, 3, 4 };
            for (int i = 0; i < startOrder.Length; i++) setup.start_keep_location_order[i] = startOrder[i];
            E.setMultiplayerStartingData(setup);
            E.DLL_GameAction((int)Enums.GameActionCommand.MPConfig, 40, 0, 0);
            byte[] rules = E.Serialize(E.setMPSetup(setup));
            E.InitAIVLoading();
            roster.HumanPlayer(1, "Human observer", 1, -1);
            E.RegisterMPPlayer(1, "Human observer", 1, true, -1);
            foreach (int seat in roster.Controllers)
            {
                int team = mode == "all" || seat <= 3 ? 2 : 3;
                roster.Player(seat, team, 30, 0);
                E.RegisterMPPlayer(seat, roster.NameOf(seat), team, false, -1);
            }
            // A regular CPU makes the prebuilt flag observable beside all four controllers.
            roster.Player(6, 1, 30, 0);
            E.RegisterSkirmishUser(6, 30, 0, 1);
            var json = new JavaScriptSerializer();
            var profile = json.Deserialize<CustomisationFileManager.LordRoot>(File.ReadAllText(
                Path.Combine(args[7], "The Iron Warden.lordjson")));
            var layout = json.Deserialize<AIVLoader.SaveData>(File.ReadAllText(Path.Combine(args[7], "Iron Gate.aivjson")));
            var config = E.CreateAILordConfigData(profile.lord);
            short[] castle = layout.GetRawData();
            E.ImportAIV(5, 0, castle, 1);
            roster.Castle(5, 0, castle, 1);
            E.setCustomLordConfig(ref config, 6);
            roster.Lord(6, config);
            Require(roster.Opponents().SequenceEqual(mode == "all" ? new[] { 1, 6 } : new[] { 1, 4, 5, 6 }),
                "The first Frontier controller has incorrect opponents.");
            Require(roster.AlliedCpuSeats().SequenceEqual(mode == "all" ? new[] { 3, 4, 5 } : new[] { 3 }),
                "The first Frontier controller has incorrect allies.");
            E.DLL_SetMPRandSeed(1234);
            var loaded = GameWorld.LoadSkirmishMap(map);
            Require(loaded.playerID == 1 && loaded.mapSize > 0, "Incorrect observer seat or map.");
            E.SetUTF8MapName(Path.GetFileNameWithoutExtension(map));
            int seed = E.StartMultiplayerGame(false);
            foreach (int seat in roster.Controllers)
            {
                var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start(1);
                try
                {
                    string token = Guid.NewGuid().ToString("N");
                    var stdout = new StreamWriter(Path.Combine(work, "peer-" + seat + ".log")) { AutoFlush = true };
                    var stderr = new StreamWriter(Path.Combine(work, "peer-" + seat + ".err")) { AutoFlush = true };
                    logs.Add(stdout);
                    logs.Add(stderr);
                    var launch = new ProcessStartInfo {
                        FileName = helper,
                        WorkingDirectory = Path.GetDirectoryName(helper),
                        Arguments = "\"" + data + "\" " + ((IPEndPoint)server.LocalEndpoint).Port + " " + token + " steam",
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    launch.EnvironmentVariables["FRONTIER_SESSION"] = session;
                    launch.EnvironmentVariables["FRONTIER_TEAM_RULES"] = "default=local";
                    launch.EnvironmentVariables["FRONTIER_ONLINE_MATCH"] = online ? "1" : "0";
                    var process = Process.Start(launch);
                    processes.Add(seat, process);
                    process.OutputDataReceived += (sender, line) => { if (line.Data != null) stdout.WriteLine(line.Data); };
                    process.ErrorDataReceived += (sender, line) => { if (line.Data != null) stderr.WriteLine(line.Data); };
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    var pending = server.BeginAcceptTcpClient(null, null);
                    using (var wait = pending.AsyncWaitHandle)
                        if (!wait.WaitOne(15000)) throw new IOException("Controller seat " + seat + " did not connect.");
                    var wire = new DuelWire(server.EndAcceptTcpClient(pending));
                    wire.Timeout(20000);
                    wires.Add(seat, wire);
                    Require(wire.Input.ReadString() == token, "Controller token mismatch.");
                    wire.Output.Write(map);
                    wire.Output.Write(seed);
                    wire.Output.Write("Human observer");
                    wire.Output.Write(Path.GetFileNameWithoutExtension(map));
                    wire.Output.Write(40);
                    wire.WriteBlock(rules);
                    wire.WriteBlock(new byte[0]);
                    roster.Write(wire, seat, false);
                    wire.Output.Flush();
                    Require(wire.Input.ReadInt32() == loaded.mapSize, "Controller " + seat + " could not load the map.");
                }
                finally { server.Stop(); }
            }
            E.DLL_SetMPRandSeed(seed);
            E.DLL_StartMultiplayerGameSynced();
            var tiles = new short[14700000];
            var radar = new byte[4 * 802 * 802];
            var state = new byte[2000000];
            var orders = new byte[1000000];
            var selection = new int[20000];
            var board = new Battlefield();
            var actions = new PlayerOrders(1);
            int[] seats = roster.PlayerSeats();
            int audits = 0, pauseClock = -1, peaceClock = -1, cpuEarlyBuildings = 0;
            uint finalHash = 0;
            int finalClock = 0;
            var checkpoints = new List<object>();
            var peaceStartingTroops = new Dictionary<int,int>();
            var peacePeakTroops = new Dictionary<int,int>();
            var peaceStartingBallistas = new Dictionary<int,int>();
            var peacePeakTroopMix = new Dictionary<int,Dictionary<string,int>>();
            var peacePeakFighters = roster.Controllers.ToDictionary(seat => seat, seat => 0);
            var firstPostPeaceFighterClock = roster.Controllers.ToDictionary(seat => seat, seat => -1);
            int nativePeaceRemaining = peaceMinutes * 2400;
            bool sawNativePeace = peaceMinutes == 0;
            int nativePeaceEndClock = peaceMinutes == 0 ? 0 : -1;
            int simulationSteps = 0, previousStepClock = -1;
            var stepClocks = new Dictionary<int,int>();
            fixed (short* t = tiles)
            fixed (byte* r = radar, d = state, c = orders)
            fixed (int* selected = selection)
            for (int frame = 1; frame <= limit; frame++)
            {
                bool paused = frame >= 1101 && frame <= 1150;
                bool audit = frame == 1 || frame % 250 == 0 || frame == limit ||
                    frame == 1100 || frame == 1101 || frame == 1150 || frame == 1151;
                byte flags = (byte)((paused ? 1 : 0) | (audit ? TeamFrames.Audit : 0));
                int renderCount = E.DLL_RunTick(t, r, false, -1, -1, false, false, false, d, paused,
                    false, false, false, false, false, false, false,
                    0, 0, 32, 32, 128, 128, 1, 1, false, false, 400, 400, c, selected,
                    false, prebuilt ? 24000 : -32767, prebuilt ? -32767 : 32000, 0, 32, 0, 32);
                var hud = (E.PlayStateReturnData*)d;
                int remaining = 0;
                bool hasPeaceTimer = peaceMinutes > 0 && nativePeaceEndClock < 0 && (frame <= 100 || frame % 100 == 0) &&
                    GameWorld.TryReadPeaceTimer(tiles, renderCount, out remaining);
                if (hasPeaceTimer)
                {
                    sawNativePeace = true;
                    nativePeaceRemaining = remaining;
                    if (nativePeaceEndClock < 0) nativePeaceEndClock = hud->game_time + remaining;
                }
                if (!paused && hud->game_time != previousStepClock)
                {
                    previousStepClock = hud->game_time;
                    stepClocks[++simulationSteps] = hud->game_time;
                }
                if (nativePeaceEndClock >= 0) nativePeaceRemaining = Math.Max(0, nativePeaceEndClock - hud->game_time);
                var report = TeamFrames.Make(hud->game_time, flags, orders, board);
                LobbyFrames.Host(1, seats, wires, report, flags, null, null);
                if (audit) { audits++; finalHash = report.Hash; finalClock = report.Clock; }
                if (frame == 1100) pauseClock = hud->game_time;
                if (paused) Require(hud->game_time == pauseClock, "The host clock advanced while paused.");
                if (frame == 1151) Require(hud->game_time > pauseClock, "The match failed to resume.");
                if (online && peaceMinutes > 0 && nativePeaceEndClock > hud->game_time && frame % 100 == 0)
                {
                    var standing = board.Army();
                    var score = GameWorld.ReadScore();
                    foreach (int seat in roster.Controllers)
                    {
                        int count = standing.Count(u => u.Owner == seat);
                        int fighters = standing.Count(u => u.Owner == seat &&
                            u.Type != (int)Enums.eChimps.CHIMP_TYPE_MINER1 && u.Type != (int)Enums.eChimps.CHIMP_TYPE_MINER2);
                        int ballistas = standing.Count(u => u.Owner == seat && u.Type == (int)Enums.eChimps.CHIMP_TYPE_BALLISTA);
                        if (!peaceStartingTroops.ContainsKey(seat))
                        {
                            peaceStartingTroops[seat] = count;
                            peacePeakTroops[seat] = count;
                            peaceStartingBallistas[seat] = ballistas;
                            peacePeakTroopMix[seat] = new Dictionary<string,int>();
                        }
                        if (count >= peacePeakTroops[seat])
                        {
                            peacePeakTroops[seat] = count;
                            peacePeakTroopMix[seat] = standing.Where(u => u.Owner == seat).GroupBy(u => u.Type)
                                .ToDictionary(group => group.Key.ToString(), group => group.Count());
                        }
                        peacePeakFighters[seat] = Math.Max(peacePeakFighters[seat], fighters);
                        if (expectNoPeaceFighters)
                            Require(fighters == 0, "Online Frontier seat " + seat + " had military units before peace expired on the default fixture.");
                        Require(score.troops_produced[seat] == 0, "Online Frontier seat " + seat + " recruited before peace expired.");
                        Require(ballistas <= peaceStartingBallistas[seat], "Online Frontier seat " + seat + " mounted a ballista before peace expired.");
                    }
                }
                if (online && peaceMinutes > 0 && nativePeaceEndClock >= 0 && hud->game_time >= nativePeaceEndClock &&
                    (hud->game_time <= nativePeaceEndClock + 500 || frame % 50 == 0) &&
                    firstPostPeaceFighterClock.Values.Any(clock => clock < 0))
                {
                    var standing = board.Army();
                    foreach (int seat in roster.Controllers.Where(seat => firstPostPeaceFighterClock[seat] < 0))
                        if (standing.Any(u => u.Owner == seat && u.Type != (int)Enums.eChimps.CHIMP_TYPE_MINER1 &&
                            u.Type != (int)Enums.eChimps.CHIMP_TYPE_MINER2))firstPostPeaceFighterClock[seat] = hud->game_time;
                }
                if (frame == 100)
                {
                    var keeps = board.Buildings().Where(b => b.Type >= 40 && b.Type <= 44).ToArray();
                    Require(keeps.Select(b => b.Owner).OrderBy(x => x).SequenceEqual(Enumerable.Range(1, 6)),
                        "All six settlements must start with independent keeps.");
                    cpuEarlyBuildings = board.Buildings().Count(b => b.Owner == 6);
                    Console.WriteLine("Starting keeps " + String.Join(" ", keeps.Select(b => b.Owner + "=" + b.X + "," + b.Y)));
                }
                if (frame <= 2000 && frame % 100 == 0)
                {
                    var buildings = board.Buildings();
                    var keep = buildings.First(b => b.Owner == 1 && b.Type >= 40 && b.Type <= 44);
                    if (!buildings.Any(b => b.Owner == 1 && b.Type == 19))
                        actions.Build(BuildOption.Find("granary"), keep.X - 12 + frame / 100 % 6, keep.Y - 10 + frame / 600 * 5);
                }
                int peaceCheckpoint = peaceMinutes * 2400 + 50;
                if (peaceMinutes > 0 && frame == peaceCheckpoint)
                {
                    var peaceScore = GameWorld.ReadScore();
                    foreach (int seat in roster.Controllers)
                        Require(peaceScore.troops_produced[seat] == 0, "Frontier seat " + seat + " recruited during peacetime.");
                    peaceClock = hud->game_time;
                }
                if (frame == peaceCheckpoint || frame % 5000 == 0 || frame == limit)
                {
                    var buildings = board.Buildings();
                    var army = board.Army();
                    var score = GameWorld.ReadScore();
                    var observations = new List<object>();
                    var recruited = new List<int>();
                    for (int seat = 1; seat <= 6; seat++)
                    {
                        recruited.Add(score.troops_produced[seat]);
                        observations.Add(new { seat, buildings = buildings.Count(b => b.Owner == seat),
                            army = army.Count(u => u.Owner == seat), recruited = score.troops_produced[seat],
                            killedAt = score.time_lord_killed[seat] });
                    }
                    checkpoints.Add(new { frame, clock = hud->game_time, observations });
                    Console.WriteLine("Frame {0}, clock {1}, hash {2:X8}, buildings {3}, recruits {4}", frame,
                        hud->game_time, DuelState.Fingerprint(board),
                        String.Join("/", Enumerable.Range(1, 6).Select(s => buildings.Count(b => b.Owner == s))),
                        String.Join("/", recruited));
                }
            }
            var finalBuildings = board.Buildings();
            var finalScore = GameWorld.ReadScore();
            Require(finalBuildings.Any(b => b.Owner == 1 && b.Type == 19), "The human observer's construction failed.");
            Require(finalScore.troops_produced[1] == 0, "The observer recruited unexpectedly.");
            foreach (int seat in roster.Controllers)
            {
                Require(finalBuildings.Count(b => b.Owner == seat) >= 20, "Frontier seat " + seat + " failed to develop its own settlement.");
                Require(finalBuildings.Any(b => b.Owner == seat && b.Type == 19), "Frontier seat " + seat + " never built a granary.");
                Require(finalScore.troops_produced[seat] > 0, "Frontier seat " + seat + " never recruited after peace.");
            }
            foreach (var wire in wires.Values) { wire.Output.Write((byte)255); wire.Output.Flush(); }
            foreach (var entry in processes)
            {
                Require(entry.Value.WaitForExit(10000), "Controller " + entry.Key + " failed to exit.");
                entry.Value.WaitForExit();
                Require(entry.Value.ExitCode == 0, "Controller " + entry.Key + " exited with " + entry.Value.ExitCode);
            }
            foreach (var log in logs) log.Dispose();
            logs.Clear();
            var military = new List<object>();
            foreach (int seat in roster.Controllers)
            {
                int peaceEnded = peaceMinutes == 0 ? 0 : -1, firstMilitary = -1, firstAfterPeace = -1, beforePeace = 0;
                int firstMilitaryClock = -1, firstPostPeaceMilitaryClock = -1;
                foreach (string line in File.ReadLines(Path.Combine(work, "peer-" + seat + ".log")))
                {
                    int close = line.IndexOf(']'), tick;
                    if (close < 2 || !Int32.TryParse(line.Substring(1, close - 1).Trim(), out tick)) continue;
                    bool militaryAction = line.Contains(": ordering ") || line.Contains("Mounted tower ballista confirmed") ||
                        line.Contains("Moat excavation confirmed") || line.Contains("Moat patch completed");
                    if (line.Contains("Peace ended with ")) peaceEnded = tick;
                    if (!militaryAction) continue;
                    int clock;
                    Require(stepClocks.TryGetValue(tick, out clock), "A helper action did not map to a native simulation clock.");
                    if (firstMilitary < 0) { firstMilitary = tick; firstMilitaryClock = clock; }
                    if (clock < nativePeaceEndClock) beforePeace++;
                    else if (firstAfterPeace < 0) { firstAfterPeace = tick; firstPostPeaceMilitaryClock = clock; }
                }
                if (online && peaceMinutes > 0)
                {
                    Require(sawNativePeace && peaceStartingTroops.ContainsKey(seat), "Online test never observed the native peace timer and troop census.");
                    Require(peaceEnded >= 0, "Online Frontier seat " + seat + " never observed peace end.");
                    Require(beforePeace == 0, "Online Frontier seat " + seat + " issued military actions before peace expired.");
                    Require(firstAfterPeace >= peaceEnded, "Online Frontier seat " + seat + " did not activate military actions after peace.");
                    Require(firstPostPeaceMilitaryClock >= nativePeaceEndClock, "A helper action preceded the independently observed native peace end.");
                    Require(firstPostPeaceFighterClock[seat] >= nativePeaceEndClock,
                        "Online Frontier seat " + seat + " had no actual military units after peace.");
                }
                military.Add(new { seat, peaceEndedTick = peaceEnded, firstMilitaryTick = firstMilitary,
                    firstPostPeaceMilitaryTick = firstAfterPeace, firstMilitaryClock, firstPostPeaceMilitaryClock,
                    prePeaceMilitaryActions = beforePeace });
            }
            string result = new JavaScriptSerializer().Serialize(new {
                mode, prebuilt, online, expectNoPeaceFighters, peaceMinutes, seed, frames = limit, audits, replicaComparisons = audits * 4, finalClock, finalHash,
                peaceClock, sawNativePeace, nativePeaceRemaining, nativePeaceEndClock,
                peaceTroops = peaceStartingTroops.Select(pair => new { seat = pair.Key, starting = pair.Value,
                    peak = peacePeakTroops[pair.Key], startingBallistas = peaceStartingBallistas[pair.Key],
                    peakTroopMix = peacePeakTroopMix[pair.Key], peakFighters = peacePeakFighters[pair.Key],
                    firstPostPeaceFighterClock = firstPostPeaceFighterClock[pair.Key] }).ToArray(),
                cpuEarlyBuildings, names, checkpoints, military
            });
            File.WriteAllText(Path.Combine(work, "result.json"), result);
            Console.WriteLine("PASS " + result);
            success = true;
            return 0;
        }
        finally
        {
            foreach (var wire in wires.Values) wire.Dispose();
            foreach (var process in processes.Values)
            {
                if (!process.WaitForExit(3000)) { process.Kill(); process.WaitForExit(); }
                process.Dispose();
            }
            foreach (var log in logs) log.Dispose();
            if (!success) Console.Error.WriteLine("Preserved diagnostics in " + work);
        }
    }
}
