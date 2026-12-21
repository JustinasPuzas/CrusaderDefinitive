using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using E = EngineInterface;

// Peace is a rule of the loaded scenario, independent of the selected strategy.
partial class Captain
{
    internal void SavePeace(Snapshot.State state)
    {
        state.peaceEndClock = peaceEndClock;
        state.peaceEndTick = peaceActive && state.clock >= peaceEndClock ? state.tick : peaceEndTick;
        state.sawPeaceTimer = SawPeaceTimer;
    }

    internal void RestorePeace(Snapshot.State state)
    {
        if (state.peaceEndClock <= 0) return; // Older snapshots only recorded the configured minutes.
        peaceEndClock = state.peaceEndClock;
        peaceEndTick = state.peaceEndTick;
        peaceActive = state.clock < peaceEndClock;
        SawPeaceTimer = state.sawPeaceTimer;
    }
}

// Separate executable. The regular skirmish launcher never reads a snapshot or a strategy request.
internal static unsafe class Snapshot
{
    private sealed class Request
    {
        public string mode { get; set; }
        public string map { get; set; }
        public string frontier { get; set; }
        public string posture { get; set; }
        public string focus { get; set; }
        public string milestone { get; set; }
        public int tick { get; set; }
        public int seed { get; set; }
        public int rivals { get; set; }
        public int peaceMinutes { get; set; }
        public int ticks { get; set; }
        public bool prebuilt { get; set; }
        public bool warChest { get; set; }
        public uint[] track { get; set; }
        public float[] policyWeights { get; set; }
    }

    internal sealed class State
    {
        public int tick, clock, mapSize, peaceEndClock, peaceEndTick;
        public bool sawPeaceTimer;
        public Building[] keeps;
        public Soldier[] units;

        internal void CheckFirstClock(int restoredClock)
        {
            if (restoredClock < clock || (long)restoredClock - clock > 3)
                throw new InvalidDataException("Restored native clock mismatch.");
        }

        internal void CheckLoaded(Building[] buildings, Soldier[] army)
        {
            foreach (var old in keeps)
                if (!buildings.Any(b => b.Id == old.Id && b.Owner == old.Owner && b.Type == old.Type &&
                                    b.X == old.X && b.Y == old.Y))
                    throw new InvalidDataException("Restored keep mismatch for seat " + old.Owner);
            foreach (var old in units)
                if (!army.Any(u => u.Id == old.Id && u.Serial == old.Serial && u.Owner == old.Owner &&
                               u.Type == old.Type && u.Distance(old.X, old.Y) <= 2))
                    throw new InvalidDataException("Restored unit mismatch for serial " + old.Serial);
        }
    }

    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    public static int Main(string[] args)
    {
        try {
            Program.Bind(args[0]);
            Run(args[0]);
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Save(Request job, string work, int size, int clock, Battlefield board, Captain captain)
    {
        var units = board.Army(true).Where(u => u.Type == 55 || job.track.Contains(u.Serial)).ToArray();
        var keeps = board.Buildings().Where(b => b.Type >= 40 && b.Type <= 44).ToArray();
        if (!units.Any(u => u.Owner == 1 && u.Type == 55) || !keeps.Any(b => b.Owner == 1) ||
            job.track.Any(serial => !units.Any(u => u.Serial == serial)))
            throw new InvalidDataException("Missing local lord, keep or requested unit at capture.");
        var state = new State { tick = job.tick, clock = clock, mapSize = size, keeps = keeps, units = units };
        captain.SavePeace(state);
        byte[] path = Encoding.Unicode.GetBytes(Path.Combine(work, "game.msv"));
        fixed (byte* p = path)
            if (E.DLL_SaveSaveGame(p, path.Length, 400, 400, 400, 400, false, false, false) <= 0)
                throw new IOException("Native snapshot save failed.");
        File.WriteAllText("state.json", Json.Serialize(state));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string data)
    {
        var job = Json.Deserialize<Request>(File.ReadAllText("request.json"));
        bool resume = job.mode == "resume";
        if ((!resume && job.mode != "capture") || job.rivals < 1 || job.rivals > 3 ||
            job.tick < 1 || job.tick > int.MaxValue - 40001 || (resume && (job.ticks < 1 || job.ticks > 40000)))
            throw new InvalidDataException("Invalid snapshot request.");
        if (!resume && job.policyWeights != null)
            throw new InvalidDataException("policyWeights is only supported in resume mode.");
        if (resume && job.policyWeights != null && job.policyWeights.Length != 56 && job.policyWeights.Length != 52)
            throw new InvalidDataException("policyWeights must contain 56 (or legacy 52) finite weights.");
        string work = Environment.CurrentDirectory, assets = Path.Combine(data, "StreamingAssets");
        var setup = OfflineSimulation.BeginSetup(assets, work, resume);
        var names = Match.Register(setup, work, job.rivals, job.warChest, job.peaceMinutes, job.prebuilt, job.frontier);
        int size;
        OfflineSimulation simulation;
        State state = null;
        if (resume) {
            state = Json.Deserialize<State>(File.ReadAllText("state.json"));
            if (state.tick != job.tick) throw new InvalidDataException("Snapshot tick mismatch.");
            size = state.mapSize;
            simulation = OfflineSimulation.Restore("game.msv", size);
        } else {
            size = Match.LoadFresh(Path.Combine(assets, "Maps", job.map + ".map"), job.seed, job.rivals).mapSize;
            simulation = OfflineSimulation.Start(job.seed);
        }
        var board = new Battlefield();
        // The native tables are available on load. The first HUD arrives only after
        // RunTick, by which point a tracked unit may already have died.
        if (resume) state.CheckLoaded(board.Buildings().ToArray(), board.Army(true).ToArray());
        var captain = new Captain(1, names[1], false, Enumerable.Range(2, job.rivals).ToArray());
        captain.SetFrontier(job.frontier, new[] { 1 }, 1);
        captain.SetMapBounds(size);
        captain.SetPeaceMinutes(job.peaceMinutes);
        captain.ConfigureArena(job.map, job.prebuilt);
        if (resume) {
            captain.RestorePeace(state);
            if (!captain.ApplyFrontierAdvice(job.posture, job.focus, job.milestone))
                throw new InvalidDataException("Unknown Frontier strategy.");
            if (job.policyWeights != null) {
                try {
                    captain.SetFrontierRecruitPolicyWeights(job.policyWeights);
                } catch (ArgumentException error) {
                    throw new InvalidDataException("Invalid policyWeights: " + error.Message, error);
                }
            }
            captain.ConfigureRecording(Guid.NewGuid().ToString("N"), 1, size);
            captain.StartRecording(names.Take(job.rivals + 1).ToArray(), data);
        }

        int start = resume ? job.tick : 0, end = resume ? start + job.ticks : job.tick;
        int tick = start, initialClock = -1;
        bool done = false;
        OfflineSimulation.AfterTick observe = delegate(E.PlayStateReturnData* hud, int* selected) {
            int clock = hud->game_time;
            bool firstResume = resume && tick == start + 1;
            if (firstResume) {
                state.CheckFirstClock(clock);
                initialClock = clock;
            }
            int remaining;
            if (job.peaceMinutes > 0 && !captain.SawPeaceTimer && tick - start <= 100 &&
                simulation.TryReadPeaceTimer(out remaining))
                captain.ObservePeaceTimer(clock, remaining);
            bool terminal = false;
            if (firstResume || (tick >= 50 && (tick % 10 == 0 || tick == end))) {
                var score = GameWorld.ReadScore();
                terminal = captain.ObserveResult(tick, hud, &score, names, job.rivals);
            }
            if (!resume && terminal)
                throw new InvalidDataException("Match ended before a live snapshot could be captured.");
            done = terminal || tick == end;
            if (resume) {
                captain.ObserveRecordingStep(tick, hud, board, done);
                captain.RecordReplayCheckpoint(tick, hud, board, done || firstResume);
            }
            if (!done) {
                captain.Step(tick, hud, board, selected);
            } else if (!resume) {
                Save(job, work, size, clock, board, captain);
            } else {
                if (clock <= state.clock || (tick > start + 1 && clock <= initialClock))
                    throw new InvalidDataException("Restored clock failed to advance.");
                var score = GameWorld.ReadScore();
                captain.Finish(tick, job.seed, hud, &score, "diagnostic.json", false, job.warChest ? 10000 : 2000);
            }
        };
        while (!done) {
            tick++;
            simulation.Step(captain.MouseX, captain.MouseY, observe, job.prebuilt);
        }
    }
}
