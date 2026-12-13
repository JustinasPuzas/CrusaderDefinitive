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
using System.Text;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    internal int BenchmarkPeakArmy
    {
        get { return highestArmy; }
    }

    internal bool BenchmarkEnclosed
    {
        get { return enclosed; }
    }

    internal int BenchmarkFirstWallSealTick()
    {
        return BenchmarkEventTracker.FirstMatchingTick(events, BenchmarkEventTracker.IsWallSealMessage);
    }

    internal bool BenchmarkAdoptedSharedWall()
    {
        if (BenchmarkEventTracker.CountMatching(events, BenchmarkEventTracker.IsSharedWallAdoptionMessage) > 0)
            return true;
        return shared != null
            && shared.Keeps != null
            && BenchmarkEventTracker.IsFollowerSharedWallState(seat, shared.Keeps.Select(k => k.Owner), wallPlanPath);
    }

    internal int BenchmarkReliefEventCount()
    {
        return BenchmarkEventTracker.CountMatching(events, BenchmarkEventTracker.IsReliefMessage);
    }

    internal int BenchmarkAllyGiftEventCount()
    {
        return BenchmarkEventTracker.CountMatching(events, BenchmarkEventTracker.IsAllyGiftMessage);
    }

    internal void BenchmarkWriteReport(
        string path, int tick, int seed, E.PlayStateReturnData* hud,
        E.multiplayer_stats_export* score, int goldPerSeat, string outcome,
        object[] scoresPayload, object benchmarkPayload)
    {
        SetRecordingClock(tick, hud->game_time);
        if (recordMatch) ObserveReplayEconomy(hud, true);
        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string json = serializer.Serialize(new
        {
            schemaVersion = 3,
            matchId = replayMatchId,
            clock = "steps",
            nativeTick = replayNativeTick,
            clockMap = replayClockMap.ToArray(),
            battlefieldSeat = replayBattlefieldSeat,
            mapInfo = RecordingMapInfo(),
            terrain = ReplayTerrainPayload(),
            tactical = ReplayTacticalPayload(),
            economy = ReplayEconomyPayload(),
            map = mapName,
            seed,
            tick,
            outcome,
            scores = scoresPayload,
            advicePlans,
            goldPerSeat,
            prebuilt,
            peaceMinutes,
            peaceEndTick,
            reviews,
            economyEstablished = hasEconomy,
            siegeSeen,
            siegeRepelled,
            counterOrdered,
            counterArrived,
            captainRecruited = score->troops_produced[1],
            wardenRecruited = score->troops_produced[2],
            peakArmy = highestArmy,
            captainBuildingsLost = score->buildings_lost[1],
            wardenBuildingsLost = score->buildings_lost[2],
            foodProduced = score->food_produced[1],
            woodProduced = score->wood_produced[1],
            stoneProduced = score->stone_produced[1],
            ironProduced = score->iron_produced[1],
            peakThreat,
            lastDispatchSize = dispatched,
            recordingSeat = seat,
            fortificationArt,
            workerLabels,
            workerTypes,
            masonryChanges,
            events,
            frames,
            constructionChanges,
            formationOrders,
            guardMusters,
            productionGoals,
            castleLayerChanges,
            castleServiceChanges,
            benchmark = benchmarkPayload
        });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }
}

internal static class BenchmarkEventTracker
{
    internal static bool IsWallSealMessage(string message)
    {
        return message != null
            && message.StartsWith("Assigned perimeter complete around ", StringComparison.Ordinal);
    }

    internal static bool IsSharedWallAdoptionMessage(string message)
    {
        return message != null
            && message.StartsWith("Adopted team enclosure ", StringComparison.Ordinal);
    }

    internal static bool IsFollowerSharedWallState(int seat, IEnumerable<int> keepOwners, string wallPlanPath)
    {
        if (String.IsNullOrEmpty(wallPlanPath) || keepOwners == null) return false;
        int minOwner = int.MaxValue;
        int count = 0;
        foreach (int owner in keepOwners)
        {
            count++;
            if (owner < minOwner) minOwner = owner;
        }
        return count >= 2 && seat != minOwner;
    }

    internal static bool IsReliefMessage(string message)
    {
        return message != null
            && message.StartsWith("Providing relief to allied seat ", StringComparison.Ordinal);
    }

    internal static bool IsAllyGiftMessage(string message)
    {
        return message != null
            && message.StartsWith("Sent ", StringComparison.Ordinal)
            && message.IndexOf(" to allied seat ", StringComparison.Ordinal) >= 0;
    }

    internal static int CountMatching(IEnumerable<object> events, Func<string, bool> predicate)
    {
        if (events == null) return 0;
        int count = 0;
        foreach (object entry in events)
        {
            string message = ReadStringProperty(entry, "message");
            if (predicate(message)) count++;
        }
        return count;
    }

    internal static int FirstMatchingTick(IEnumerable<object> events, Func<string, bool> predicate)
    {
        if (events == null) return 0;
        int earliest = 0;
        foreach (object entry in events)
        {
            string message = ReadStringProperty(entry, "message");
            if (!predicate(message)) continue;
            int tick = ReadIntProperty(entry, "tick");
            if (tick > 0 && (earliest == 0 || tick < earliest))
                earliest = tick;
        }
        return earliest;
    }

    internal static int CombineSealTicks(int observedStepTick, int eventTick)
    {
        if (eventTick > 0 && (observedStepTick <= 0 || eventTick < observedStepTick))
            return eventTick;
        return observedStepTick > 0 ? observedStepTick : 0;
    }

    private static string ReadStringProperty(object entry, string name)
    {
        if (entry == null) return null;
        PropertyInfo prop = entry.GetType().GetProperty(name);
        return prop == null ? null : prop.GetValue(entry, null) as string;
    }

    private static int ReadIntProperty(object entry, string name)
    {
        if (entry == null) return 0;
        PropertyInfo prop = entry.GetType().GetProperty(name);
        if (prop == null) return 0;
        object val = prop.GetValue(entry, null);
        return val is int ? (int)val : 0;
    }
}

// Unified headless benchmark runner supporting both 1v1 single-process matches and
// multi-Frontier (2v2) synchronized peer matches over loopback DuelWire.
internal static unsafe class BenchmarkMatch
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    internal sealed class SeatSpec
    {
        public int seat { get; set; }
        public int team { get; set; }
        public string kind { get; set; }
        public string name { get; set; }
        public int lordType { get; set; }
        public string profilePath { get; set; }
        public string castlePath { get; set; }
    }

    internal sealed class Request
    {
        public string scenarioId { get; set; }
        public string mapPath { get; set; }
        public string mapName { get; set; }
        public int ticks { get; set; }
        public int seed { get; set; }
        public int peaceMinutes { get; set; }
        public bool prebuilt { get; set; }
        public bool warChest { get; set; }
        public bool lockstep { get; set; }
        public bool recordReplay { get; set; }
        public string reportPath { get; set; }
        public SeatSpec[] seats { get; set; }
    }

    internal sealed class PeerTelemetry
    {
        public int seat { get; set; }
        public int peakArmy { get; set; }
        public int wallSealTick { get; set; }
        public bool sharedWallAdopted { get; set; }
        public int teamReliefEvents { get; set; }
        public int allyGiftEvents { get; set; }
        public int steps { get; set; }
    }

    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2)
                throw new ArgumentException("Usage: BenchmarkMatch.exe <dataDir> <request.json> [--peer <seat> <port> <token>]");
            string data = args[0];
            AppDomain.CurrentDomain.AssemblyResolve += delegate (object sender, ResolveEventArgs request)
            {
                string path = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")))
                throw new IOException("Could not configure native simulation directory.");
            if (args.Length >= 6 && args[2] == "--peer")
                return RunPeer(data, args[1], int.Parse(args[3]), int.Parse(args[4]), args[5]);
            return RunHost(data, args[1]);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static Request LoadRequest(string requestPath)
    {
        var job = Json.Deserialize<Request>(File.ReadAllText(requestPath, Encoding.UTF8));
        Require(job != null, "Benchmark request JSON is empty.");
        Require(!String.IsNullOrWhiteSpace(job.mapPath) && File.Exists(job.mapPath), "Map file missing: " + job.mapPath);
        Require(job.ticks >= 1 && job.ticks <= 2147483646, "Tick limit out of range.");
        Require(job.peaceMinutes >= 0 && job.peaceMinutes <= 60, "Peace minutes must be 0..60.");
        Require(job.seats != null && job.seats.Length >= 2 && job.seats.Length <= GameWorld.MaxSeats,
            "Benchmark requires between 2 and 8 seats.");
        var ordered = job.seats.OrderBy(s => s.seat).ToArray();
        for (int i = 0; i < ordered.Length; i++)
        {
            Require(ordered[i].seat == i + 1, "Seats must be contiguous starting at 1.");
            Require(ordered[i].team >= 1 && ordered[i].team <= GameWorld.MaxSeats, "Seat team out of range.");
            Require(!String.IsNullOrWhiteSpace(ordered[i].name), "Seat name is required.");
            string kind = (ordered[i].kind ?? "").ToLowerInvariant();
            Require(kind == "frontier" || kind == "custom" || kind == "classic", "Unsupported seat kind: " + ordered[i].kind);
            ordered[i].kind = kind;
        }
        job.seats = ordered;
        Require(ordered.Any(s => s.kind == "frontier"), "At least one Frontier seat is required.");
        Require(ordered.Select(s => s.team).Distinct().Count() >= 2, "At least two opposing teams are required.");
        return job;
    }

    private static void ApplySetupAndSeats(E.MultiplayerSetupData setup, Request job, int localSeat, bool multiPeer)
    {
        setup.advanced_skirmish_options = 1;
        setup.advopt_pre_build = job.prebuilt ? 1 : 0;
        setup.advopt_enemy_hps = 1;
        setup.starting_goods_level = job.warChest ? 3 : 1;
        setup.fairness = 3;
        setup.peacetime = job.peaceMinutes;
        setup.autosave = 0;
        setup.starting_gamespeed = 40;
        for (int i = 0; i < 8; i++)
            setup.start_keep_location_order[i] = i < job.seats.Length ? i : -10;
        E.setMultiplayerStartingData(setup);
        if (multiPeer)
            E.DLL_GameAction((int)Enums.GameActionCommand.MPConfig, 40, 0, 0);
        E.InitAIVLoading();

        foreach (var s in job.seats)
        {
            if (s.kind == "frontier")
            {
                Require(FrontierLords.Names.Contains(s.name), "Unknown Frontier lord: " + s.name);
                E.RegisterMPPlayer(s.seat, s.name, s.team, s.seat == localSeat, -1);
            }
            else if (s.kind == "custom")
            {
                Require(File.Exists(s.profilePath), "Missing custom lord profile: " + s.profilePath);
                Require(File.Exists(s.castlePath), "Missing custom lord castle: " + s.castlePath);
                CustomLord.Register(s.seat, s.lordType, s.team, s.profilePath, s.castlePath);
            }
            else
            {
                Require(s.lordType >= 0 && s.lordType <= 28, "Classic lord ID must be 0..28, got " + s.lordType);
                E.RegisterSkirmishUser(s.seat, s.lordType, 0, s.team);
                AIVLoader.UploadDefaultAIV(s.lordType, s.seat, false, false);
            }
        }
    }

    private static Captain CreateCaptain(Request job, int localSeat, int mapSize, string data)
    {
        SeatSpec self = job.seats.First(s => s.seat == localSeat);
        int[] enemies = job.seats.Where(s => s.team != self.team).Select(s => s.seat).ToArray();
        int[] allies = job.seats.Where(s => s.team == self.team && s.seat != self.seat).Select(s => s.seat).ToArray();
        int[] party = job.seats.Where(s => s.team == self.team && s.kind == "frontier").Select(s => s.seat).ToArray();
        string primaryEnemy = job.seats.First(s => s.team != self.team).name;
        var captain = new Captain(localSeat, primaryEnemy, false, enemies, allies);
        captain.SetFrontier(self.name, party, self.team);
        captain.SetMapBounds(mapSize);
        captain.SetPeaceMinutes(job.peaceMinutes);
        captain.ConfigureArena(job.mapName, job.prebuilt);
        if (job.recordReplay && localSeat == party.Min())
        {
            string sessionId = Environment.GetEnvironmentVariable("FRONTIER_SESSION") ?? Guid.NewGuid().ToString("N");
            captain.ConfigureRecording(sessionId, localSeat, mapSize);
            captain.StartRecording(job.seats.Select(s => s.name).ToArray(), data);
        }
        return captain;
    }

    private static void UpdateEliminations(
        int tick, E.PlayStateReturnData* hud, E.multiplayer_stats_export* score,
        SeatSpec[] seats, Dictionary<int, int> eliminated)
    {
        foreach (var s in seats)
        {
            if (eliminated.ContainsKey(s.seat)) continue;
            if (hud->lord_alive[s.seat - 1] == 0 && score->time_lord_killed[s.seat] > 0)
                eliminated[s.seat] = tick;
        }
    }

    private static int RunTickDirect(
        short* tiles, byte* radar, byte* state, byte* orders, int* selection,
        int mx, int my, bool paused, bool skip, bool prebuilt)
    {
        return E.DLL_RunTick(
            tiles, radar, false, mx, my, false, false, false, state, paused,
            false, false, false, false, false, false, false,
            0, 0, 32, 32, 128, 128, 1, 1, false, false, 400, 400, orders, selection,
            skip, prebuilt ? 24000 : -32767, prebuilt ? -32767 : 32000,
            Math.Max(0, mx - 10), Math.Max(32, mx + 10), Math.Max(0, my - 10), Math.Max(32, my + 10));
    }

    private static Process StartPeerProcess(
        string data, string requestPath, int seat, int port, string token, string work,
        ICollection<StreamWriter> logs)
    {
        var utf8 = new UTF8Encoding(false);
        var stdout = new StreamWriter(Path.Combine(work, "peer-" + seat + ".log"), false, utf8) { AutoFlush = true };
        var stderr = new StreamWriter(Path.Combine(work, "peer-" + seat + ".err"), false, utf8) { AutoFlush = true };
        logs.Add(stdout);
        logs.Add(stderr);
        string exe = Assembly.GetExecutingAssembly().Location;
        var launch = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = work,
            Arguments = "\"" + data + "\" \"" + requestPath + "\" --peer " + seat + " " + port + " " + token,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8
        };
        launch.EnvironmentVariables["CRUSADER_CONSOLE_UTF8"] = "1";
        launch.EnvironmentVariables["FRONTIER_REPLAY_DIR"] = "off";
        var process = Process.Start(launch);
        process.OutputDataReceived += delegate (object sender, DataReceivedEventArgs e)
        {
            if (e.Data != null) stdout.WriteLine(e.Data);
        };
        process.ErrorDataReceived += delegate (object sender, DataReceivedEventArgs e)
        {
            if (e.Data != null) stderr.WriteLine(e.Data);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunHost(string data, string requestPath)
    {
        Request job = LoadRequest(requestPath);
        SeatSpec[] frontierSeats = job.seats.Where(s => s.kind == "frontier").OrderBy(s => s.seat).ToArray();
        if (frontierSeats.Length == 1)
            return RunSingleFrontierHost(data, job, frontierSeats[0]);
        return RunMultiFrontierHost(data, requestPath, job, frontierSeats);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunSingleFrontierHost(string data, Request job, SeatSpec localSpec)
    {
        string assets = Path.Combine(data, "StreamingAssets");
        string work = Environment.CurrentDirectory;
        var setup = OfflineSimulation.BeginSetup(assets, work, false, job.lockstep);
        ApplySetupAndSeats(setup, job, localSpec.seat, false);
        var loaded = OfflineSimulation.LoadMap(job.mapPath, job.seed);
        Require(loaded.mapSize > 0 && loaded.playerID == localSpec.seat,
            "Map did not register expected local seat " + localSpec.seat + " (got " + loaded.playerID + ").");
        E.SetUTF8MapName(job.mapName);
        var simulation = OfflineSimulation.Start(job.seed, job.lockstep);
        var captain = CreateCaptain(job, localSpec.seat, loaded.mapSize, data);
        var board = new Battlefield();
        var eliminated = new Dictionary<int, int>();
        int[] enemySeats = job.seats.Where(s => s.team != localSpec.team).Select(s => s.seat).ToArray();
        var frontierSet = new HashSet<int> { localSpec.seat };
        int wallSealTick = 0;
        int simultaneousTeamPeakArmy = 0;
        int tick = 0;
        bool finished = false;
        int finalTick = 0;

        OfflineSimulation.AfterTick afterTick = delegate (E.PlayStateReturnData* hud, int* selected)
        {
            int remaining;
            if (job.peaceMinutes > 0 && tick <= 100 && !captain.SawPeaceTimer && simulation.TryReadPeaceTimer(out remaining))
                captain.ObservePeaceTimer(hud->game_time, remaining);
            if (job.peaceMinutes > 0 && tick == 110 && !captain.SawPeaceTimer)
                throw new InvalidDataException("The engine did not report the requested peace timer.");
            if (tick == 110)
            {
                int keepOwners = board.Buildings()
                    .Where(b => b.Type >= (int)Enums.eStructs.STRUCT_KEEP_ONE && b.Type <= (int)Enums.eStructs.STRUCT_KEEP_FIVE)
                    .Select(b => b.Owner).Distinct().Count();
                Require(keepOwners >= job.seats.Length, "Missing starting keeps: expected " + job.seats.Length + ", found " + keepOwners);
            }
            if (job.recordReplay)
            {
                captain.ObserveRecordingStep(tick, hud, board);
                captain.RecordReplayCheckpoint(tick, hud, board, false);
            }
            if (tick == 1 || tick % 10 == 0 || tick == job.ticks)
            {
                var score = GameWorld.ReadScore();
                if (tick >= 50)
                {
                    UpdateEliminations(tick, hud, &score, job.seats, eliminated);
                    captain.ObserveResult(tick, hud, &score, job.seats.Select(s => s.name).ToArray(), job.seats.Length - 1);
                }
                int liveTeamArmy = board.Army().Count(u => frontierSet.Contains(u.Owner));
                if (liveTeamArmy > simultaneousTeamPeakArmy) simultaneousTeamPeakArmy = liveTeamArmy;
                bool won = tick >= 50 && !eliminated.ContainsKey(localSpec.seat) && enemySeats.All(id => eliminated.ContainsKey(id));
                bool lost = tick >= 50 && eliminated.ContainsKey(localSpec.seat);
                finished = won || lost || tick == job.ticks;
            }
            if (!finished)
                captain.Step(tick, hud, board, selected);

            if (wallSealTick == 0 && captain.BenchmarkEnclosed)
                wallSealTick = tick;

            if (finished)
            {
                finalTick = tick;
                if (job.recordReplay) captain.RecordReplayCheckpoint(tick, hud, board, true);
                var finalScore = GameWorld.ReadScore();
                UpdateEliminations(tick, hud, &finalScore, job.seats, eliminated);
                int finalTeamArmy = board.Army().Count(u => frontierSet.Contains(u.Owner));
                if (finalTeamArmy > simultaneousTeamPeakArmy) simultaneousTeamPeakArmy = finalTeamArmy;
                int exactSeal = BenchmarkEventTracker.CombineSealTicks(wallSealTick, captain.BenchmarkFirstWallSealTick());
                var telemetry = new Dictionary<int, PeerTelemetry>();
                telemetry[localSpec.seat] = new PeerTelemetry
                {
                    seat = localSpec.seat,
                    peakArmy = captain.BenchmarkPeakArmy,
                    wallSealTick = exactSeal,
                    sharedWallAdopted = captain.BenchmarkAdoptedSharedWall(),
                    teamReliefEvents = captain.BenchmarkReliefEventCount(),
                    allyGiftEvents = captain.BenchmarkAllyGiftEventCount(),
                    steps = tick
                };
                EmitUnifiedReport(job, job.seed, loaded.mapSize, finalTick, simultaneousTeamPeakArmy, hud, &finalScore, captain, eliminated, telemetry);
            }
        };

        while (!finished)
        {
            tick++;
            simulation.Step(captain.MouseX, captain.MouseY, afterTick, job.prebuilt);
        }
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunMultiFrontierHost(string data, string requestPath, Request job, SeatSpec[] frontierSeats)
    {
        string assets = Path.Combine(data, "StreamingAssets");
        string work = Environment.CurrentDirectory;
        int localSeat = frontierSeats[0].seat;
        int frontierTeam = frontierSeats[0].team;
        int[] playerSeats = frontierSeats.Select(s => s.seat).ToArray();
        int[] enemySeats = job.seats.Where(s => s.team != frontierTeam).Select(s => s.seat).ToArray();

        var processes = new Dictionary<int, Process>();
        var wires = new SortedDictionary<int, DuelWire>();
        var logs = new List<StreamWriter>();

        try
        {
            E.sendPath(assets, Path.Combine(work, "auto.sav"), work);
            var setup = E.initMultiplayerGame(false, new byte[0]);
            ApplySetupAndSeats(setup, job, localSeat, true);
            E.DLL_SetMPRandSeed(1234);
            var loaded = GameWorld.LoadSkirmishMap(job.mapPath);
            Require(loaded.mapSize > 0 && loaded.playerID == localSeat,
                "Map did not register expected host seat " + localSeat + " (got " + loaded.playerID + ").");
            E.SetUTF8MapName(job.mapName);
            if (!job.lockstep) E.StartMultiplayerGame(false);
            int actualSeed = job.seed;

            foreach (var peerSpec in frontierSeats.Skip(1))
            {
                var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start(1);
                try
                {
                    string token = Guid.NewGuid().ToString("N");
                    int port = ((IPEndPoint)server.LocalEndpoint).Port;
                    var proc = StartPeerProcess(data, requestPath, peerSpec.seat, port, token, work, logs);
                    processes.Add(peerSpec.seat, proc);
                    var pending = server.BeginAcceptTcpClient(null, null);
                    using (var wait = pending.AsyncWaitHandle)
                        if (!wait.WaitOne(20000))
                            throw new IOException("Benchmark peer seat " + peerSpec.seat + " did not connect.");
                    var wire = new DuelWire(server.EndAcceptTcpClient(pending));
                    wire.Timeout(30000);
                    wires.Add(peerSpec.seat, wire);
                    Require(wire.Input.ReadString() == token, "Peer token mismatch on seat " + peerSpec.seat);
                    wire.Output.Write(actualSeed);
                    wire.Output.Flush();
                    Require(wire.Input.ReadInt32() == loaded.mapSize, "Peer map size mismatch on seat " + peerSpec.seat);
                }
                finally { server.Stop(); }
            }

            E.DLL_SetMPRandSeed(actualSeed);
            E.DLL_StartMultiplayerGameSynced();

            var captain = CreateCaptain(job, localSeat, loaded.mapSize, data);
            var board = new Battlefield();
            var tiles = new short[14700000];
            var radar = new byte[4 * 802 * 802];
            var state = new byte[Math.Max(2000000, Marshal.SizeOf(typeof(E.PlayStateReturnData)))];
            var orders = new byte[1000000];
            var selection = new int[20000];
            var eliminated = new Dictionary<int, int>();
            var frontierSet = new HashSet<int>(playerSeats);

            int lastClock = -1;
            int steps = 0;
            int wallSealTick = 0;
            int simultaneousTeamPeakArmy = 0;

            fixed (short* t = tiles)
            fixed (byte* r = radar, d = state, c = orders)
            fixed (int* selected = selection)
            {
                E.PlayStateReturnData* finalHud = null;
                for (int frame = 1; frame <= job.ticks; frame++)
                {
                    bool audit = frame == 1 || frame % 250 == 0 || frame == job.ticks;
                    byte flags = (byte)(audit ? TeamFrames.Audit : 0);
                    int mx = eliminated.ContainsKey(localSeat) ? -1 : captain.MouseX;
                    int my = eliminated.ContainsKey(localSeat) ? -1 : captain.MouseY;
                    int renderCount = RunTickDirect(t, r, d, c, selected, mx, my, false, false, job.prebuilt);
                    var hud = (E.PlayStateReturnData*)d;
                    finalHud = hud;

                    var report = TeamFrames.Make(hud->game_time, flags, orders, board);
                    LobbyFrames.Host(localSeat, playerSeats, wires, report, flags, null, null, clocked: job.lockstep);

                    if (hud->game_time != lastClock)
                    {
                        lastClock = hud->game_time;
                        steps++;
                        int remaining;
                        if (job.peaceMinutes > 0 && steps <= 100 && !captain.SawPeaceTimer &&
                            GameWorld.TryReadPeaceTimer(tiles, renderCount, out remaining))
                            captain.ObservePeaceTimer(hud->game_time, remaining);
                        if (job.peaceMinutes > 0 && steps == 110 && !captain.SawPeaceTimer)
                            throw new InvalidDataException("The engine did not report the requested peace timer.");
                        if (steps == 110)
                        {
                            int keepOwners = board.Buildings()
                                .Where(b => b.Type >= (int)Enums.eStructs.STRUCT_KEEP_ONE && b.Type <= (int)Enums.eStructs.STRUCT_KEEP_FIVE)
                                .Select(b => b.Owner).Distinct().Count();
                            Require(keepOwners >= job.seats.Length, "Missing starting keeps in 2v2 match.");
                        }
                        if (job.recordReplay)
                        {
                            captain.ObserveRecordingStep(steps, hud, board);
                            captain.RecordReplayCheckpoint(steps, hud, board, false);
                        }
                        bool endNow = false;
                        if (steps == 1 || steps % 10 == 0 || frame == job.ticks)
                        {
                            var score = GameWorld.ReadScore();
                            if (steps >= 50)
                                UpdateEliminations(steps, hud, &score, job.seats, eliminated);
                            int liveTeamArmy = board.Army().Count(u => frontierSet.Contains(u.Owner));
                            if (liveTeamArmy > simultaneousTeamPeakArmy) simultaneousTeamPeakArmy = liveTeamArmy;
                            bool allEnemiesDown = steps >= 50 && enemySeats.All(id => eliminated.ContainsKey(id));
                            bool allAlliesDown = steps >= 50 && playerSeats.All(id => eliminated.ContainsKey(id));
                            endNow = allEnemiesDown || allAlliesDown || frame == job.ticks;
                        }
                        if (!endNow && !eliminated.ContainsKey(localSeat))
                            captain.Step(steps, hud, board, selected);

                        if (wallSealTick == 0 && captain.BenchmarkEnclosed)
                            wallSealTick = steps;

                        if (endNow) break;
                    }
                }

                foreach (var wire in wires.Values)
                {
                    wire.Output.Write((byte)255);
                    wire.Output.Flush();
                }
                foreach (var entry in processes)
                {
                    Require(entry.Value.WaitForExit(15000), "Peer seat " + entry.Key + " did not exit in time.");
                    entry.Value.WaitForExit();
                    Require(entry.Value.ExitCode == 0, "Peer seat " + entry.Key + " exited with code " + entry.Value.ExitCode);
                }

                var finalScore = GameWorld.ReadScore();
                UpdateEliminations(steps, finalHud, &finalScore, job.seats, eliminated);
                int finalTeamArmy = board.Army().Count(u => frontierSet.Contains(u.Owner));
                if (finalTeamArmy > simultaneousTeamPeakArmy) simultaneousTeamPeakArmy = finalTeamArmy;
                if (job.recordReplay && finalHud != null)
                    captain.RecordReplayCheckpoint(steps, finalHud, board, true);

                var telemetry = new Dictionary<int, PeerTelemetry>();
                int hostSeal = BenchmarkEventTracker.CombineSealTicks(wallSealTick, captain.BenchmarkFirstWallSealTick());
                telemetry[localSeat] = new PeerTelemetry
                {
                    seat = localSeat,
                    peakArmy = captain.BenchmarkPeakArmy,
                    wallSealTick = hostSeal,
                    sharedWallAdopted = captain.BenchmarkAdoptedSharedWall(),
                    teamReliefEvents = captain.BenchmarkReliefEventCount(),
                    allyGiftEvents = captain.BenchmarkAllyGiftEventCount(),
                    steps = steps
                };
                foreach (var peerSpec in frontierSeats.Skip(1))
                {
                    string peerFile = Path.Combine(work, "peer-" + peerSpec.seat + "-telemetry.json");
                    if (File.Exists(peerFile))
                        telemetry[peerSpec.seat] = Json.Deserialize<PeerTelemetry>(File.ReadAllText(peerFile, Encoding.UTF8));
                }
                EmitUnifiedReport(job, actualSeed, loaded.mapSize, steps, simultaneousTeamPeakArmy, finalHud, &finalScore, captain, eliminated, telemetry);
            }
            return 0;
        }
        finally
        {
            foreach (var wire in wires.Values) wire.Dispose();
            foreach (var process in processes.Values)
            {
                try
                {
                    if (!process.WaitForExit(3000)) process.Kill();
                    process.WaitForExit();
                }
                catch (InvalidOperationException) { }
                process.Dispose();
            }
            foreach (var log in logs) log.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunPeer(string data, string requestPath, int localSeat, int port, string token)
    {
        Request job = LoadRequest(requestPath);
        int[] playerSeats = job.seats.Where(s => s.kind == "frontier").OrderBy(s => s.seat).Select(s => s.seat).ToArray();
        string assets = Path.Combine(data, "StreamingAssets");
        string work = Path.Combine(Path.GetTempPath(), "bench-peer-" + localSeat + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            using (var socket = new TcpClient())
            {
                socket.Connect(IPAddress.Loopback, port);
                using (var wire = new DuelWire(socket))
                {
                    wire.Timeout(30000);
                    wire.Output.Write(token);
                    wire.Output.Flush();
                    int seed = wire.Input.ReadInt32();

                    E.sendPath(assets, Path.Combine(work, "auto.sav"), work);
                    var setup = E.initMultiplayerGame(false, new byte[0]);
                    ApplySetupAndSeats(setup, job, localSeat, true);
                    E.DLL_SetMPRandSeed(1234);
                    var loaded = GameWorld.LoadSkirmishMap(job.mapPath);
                    Require(loaded.mapSize > 0 && loaded.playerID == localSeat,
                        "Peer map did not assign seat " + localSeat + " (got " + loaded.playerID + ").");
                    E.SetUTF8MapName(job.mapName);
                    E.DLL_SetMPRandSeed(seed);
                    E.DLL_StartMultiplayerGameSynced();
                    wire.Output.Write(loaded.mapSize);
                    wire.Output.Flush();

                    var captain = CreateCaptain(job, localSeat, loaded.mapSize, data);
                    var board = new Battlefield();
                    var tiles = new short[14700000];
                    var radar = new byte[4 * 802 * 802];
                    var state = new byte[Math.Max(2000000, Marshal.SizeOf(typeof(E.PlayStateReturnData)))];
                    var orders = new byte[1000000];
                    var selection = new int[20000];

                    int lastClock = -1, engineClock = -1, steps = 0, wallSealTick = 0;

                    fixed (short* t = tiles)
                    fixed (byte* r = radar, d = state, c = orders)
                    fixed (int* selected = selection)
                    {
                        for (;;)
                        {
                            byte flags;
                            try { flags = wire.Input.ReadByte(); }
                            catch (EndOfStreamException) { break; }
                            if (flags == 255) break;
                            int targetClock = (flags & LobbyFrames.HostClock) != 0 ? wire.Input.ReadInt32() : -1;
                            int renderCount = 0;
                            bool nativeAdvanced = true;
                            TeamFrames.Report frameReport = null;
                            if ((flags & LobbyFrames.HostClock) != 0)
                            {
                                if (engineClock < 0)
                                    engineClock = checked((int)GameWorld.ReadScore().game_time);
                                int beforeClock = engineClock;
                                IntPtr tp = (IntPtr)t, rp = (IntPtr)r, dp = (IntPtr)d, cp = (IntPtr)c, sp = (IntPtr)selected;
                                frameReport = HostClockFrame.Collect(targetClock, engineClock, flags, delegate (bool paused, bool skip)
                                {
                                    renderCount = RunTickDirect((short*)tp, (byte*)rp, (byte*)dp, (byte*)cp, (int*)sp,
                                        captain.MouseX, captain.MouseY, paused, skip, job.prebuilt);
                                    var cur = (E.PlayStateReturnData*)dp;
                                    return TeamFrames.Make(cur->game_time, flags, orders, board);
                                });
                                engineClock = frameReport.Clock;
                                nativeAdvanced = engineClock > beforeClock;
                            }
                            else
                            {
                                renderCount = RunTickDirect(t, r, d, c, selected, captain.MouseX, captain.MouseY,
                                    (flags & 1) != 0, (flags & 2) != 0, job.prebuilt);
                            }
                            var hud = (E.PlayStateReturnData*)d;
                            int remaining;
                            if (job.peaceMinutes > 0 && !captain.SawPeaceTimer && steps <= 100 &&
                                GameWorld.TryReadPeaceTimer(tiles, renderCount, out remaining))
                                captain.ObservePeaceTimer(hud->game_time, remaining);

                            LobbyFrames.Helper(wire, localSeat, playerSeats,
                                frameReport ?? TeamFrames.Make(hud->game_time, flags, orders, board));

                            if (HostClockFrame.ShouldStep(nativeAdvanced, hud->game_time, lastClock, flags))
                            {
                                lastClock = hud->game_time;
                                steps++;
                                if (hud->lord_alive[localSeat - 1] != 0)
                                    captain.Step(steps, hud, board, selected);
                                if (wallSealTick == 0 && captain.BenchmarkEnclosed)
                                    wallSealTick = steps;
                            }
                        }
                    }

                    int exactSeal = BenchmarkEventTracker.CombineSealTicks(wallSealTick, captain.BenchmarkFirstWallSealTick());
                    var telemetry = new PeerTelemetry
                    {
                        seat = localSeat,
                        peakArmy = captain.BenchmarkPeakArmy,
                        wallSealTick = exactSeal,
                        sharedWallAdopted = captain.BenchmarkAdoptedSharedWall(),
                        teamReliefEvents = captain.BenchmarkReliefEventCount(),
                        allyGiftEvents = captain.BenchmarkAllyGiftEventCount(),
                        steps = steps
                    };
                    string outPath = Path.Combine(Environment.CurrentDirectory, "peer-" + localSeat + "-telemetry.json");
                    File.WriteAllText(outPath, Json.Serialize(telemetry), new UTF8Encoding(false));
                }
            }
            return 0;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    private static void EmitUnifiedReport(
        Request job, int actualSeed, int mapSize, int finalTick, int simultaneousTeamPeakArmy,
        E.PlayStateReturnData* hud, E.multiplayer_stats_export* score, Captain captain,
        Dictionary<int, int> eliminated, Dictionary<int, PeerTelemetry> telemetry)
    {
        var frontierSeats = job.seats.Where(s => s.kind == "frontier").ToArray();
        int frontierTeam = frontierSeats[0].team;
        var enemySeats = job.seats.Where(s => s.team != frontierTeam).ToArray();

        bool allEnemiesDown = enemySeats.All(s => eliminated.ContainsKey(s.seat) || (hud != null && hud->lord_alive[s.seat - 1] == 0));
        bool allFrontierDown = frontierSeats.All(s => eliminated.ContainsKey(s.seat) || (hud != null && hud->lord_alive[s.seat - 1] == 0));
        string normalizedOutcome = (allEnemiesDown && !allFrontierDown)
            ? "victory"
            : allFrontierDown ? "defeat" : "unresolved";

        string actorLabel = frontierSeats.Length == 1
            ? frontierSeats[0].name
            : String.Join(" & ", frontierSeats.Select(s => s.name));
        string outcomeText = normalizedOutcome == "victory"
            ? actorLabel + " victorious"
            : normalizedOutcome == "defeat" ? actorLabel + " defeated" : "Reached time limit";

        var scoresList = new List<object>();
        var seatMetrics = new List<object>();
        int frontierRecruits = 0, rivalRecruits = 0;
        int frontierBuildingsLost = 0, rivalBuildingsLost = 0;
        int frontierStone = 0, rivalStone = 0;
        int frontierIron = 0, rivalIron = 0;
        int frontierFood = 0, frontierWood = 0;
        int singleSeatPeak = 0;
        int earliestWallSeal = 0;
        bool sharedWallAdopted = false;
        int teamReliefEvents = 0;
        int allyGiftEvents = 0;
        var wallSealBySeat = new Dictionary<string, object>();

        foreach (var s in job.seats)
        {
            int id = s.seat;
            int elimTick = eliminated.ContainsKey(id) ? eliminated[id] : 0;
            bool alive = hud != null ? hud->lord_alive[id - 1] != 0 : elimTick == 0;
            int recruits = score->troops_produced[id];
            int lost = score->buildings_lost[id];
            int stone = score->stone_produced[id];
            int iron = score->iron_produced[id];
            int food = score->food_produced[id];
            int wood = score->wood_produced[id];
            PeerTelemetry pt;
            telemetry.TryGetValue(id, out pt);
            int seatPeak = pt != null ? pt.peakArmy : 0;
            int seatSeal = pt != null ? pt.wallSealTick : 0;

            if (s.team == frontierTeam)
            {
                frontierRecruits += recruits;
                frontierBuildingsLost += lost;
                frontierStone += stone;
                frontierIron += iron;
                frontierFood += food;
                frontierWood += wood;
                if (seatPeak > singleSeatPeak) singleSeatPeak = seatPeak;
                if (seatSeal > 0 && (earliestWallSeal == 0 || seatSeal < earliestWallSeal))
                    earliestWallSeal = seatSeal;
                if (pt != null)
                {
                    if (pt.sharedWallAdopted) sharedWallAdopted = true;
                    teamReliefEvents += pt.teamReliefEvents;
                    allyGiftEvents += pt.allyGiftEvents;
                }
                wallSealBySeat[id.ToString()] = seatSeal > 0 ? (object)seatSeal : null;
            }
            else
            {
                rivalRecruits += recruits;
                rivalBuildingsLost += lost;
                rivalStone += stone;
                rivalIron += iron;
            }

            scoresList.Add(new
            {
                seat = id,
                name = s.name,
                team = s.team,
                alive,
                winner = normalizedOutcome == "victory" && s.team == frontierTeam ? 1 : (normalizedOutcome == "defeat" && s.team != frontierTeam ? 1 : 0),
                deathMonth = score->time_lord_killed[id],
                eliminationTick = elimTick,
                lordKills = score->lords_killed[id],
                recruits,
                buildingsLost = lost
            });

            seatMetrics.Add(new
            {
                seat = id,
                name = s.name,
                team = s.team,
                kind = s.kind,
                alive,
                eliminationTick = elimTick > 0 ? (object)elimTick : null,
                recruits,
                buildingsLost = lost,
                stoneMined = stone,
                ironMined = iron,
                foodProduced = food,
                woodProduced = wood,
                peakArmy = seatPeak,
                wallSealTick = seatSeal > 0 ? (object)seatSeal : null,
                lordKills = score->lords_killed[id]
            });
        }

        // For 1v1 preserve single-seat HUD peak; for 2v2 report true simultaneous
        // team troop count observed on the same tick (never summing separate seat peaks).
        int frontierPeakArmy = frontierSeats.Length == 1
            ? Math.Max(simultaneousTeamPeakArmy, singleSeatPeak)
            : simultaneousTeamPeakArmy;

        object benchmarkPayload = new
        {
            scenarioId = job.scenarioId,
            map = job.mapName,
            mapSize,
            seed = actualSeed,
            seedVerified = true,
            ticksLimit = job.ticks,
            peaceMinutes = job.peaceMinutes,
            prebuilt = job.prebuilt,
            warChest = job.warChest,
            lockstep = job.lockstep,
            outcome = normalizedOutcome,
            outcomeDetail = outcomeText,
            survivalTick = finalTick,
            peakArmy = frontierPeakArmy,
            totalRecruits = frontierRecruits,
            rivalRecruits,
            stoneMined = frontierStone,
            rivalStoneMined = rivalStone,
            ironMined = frontierIron,
            rivalIronMined = rivalIron,
            foodProduced = frontierFood,
            woodProduced = frontierWood,
            wallSealTick = earliestWallSeal > 0 ? (object)earliestWallSeal : null,
            wallSealTicksBySeat = wallSealBySeat,
            buildingsLost = frontierBuildingsLost,
            rivalBuildingsLost,
            sharedWallAdopted,
            teamReliefEvents,
            allyGiftEvents,
            seats = seatMetrics.ToArray()
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(job.reportPath)));
        captain.BenchmarkWriteReport(
            job.reportPath, finalTick, actualSeed, hud, score,
            job.warChest ? 10000 : 2000, outcomeText, scoresList.ToArray(), benchmarkPayload);
    }
}
