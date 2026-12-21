// Compile only with Snapshot.cs. This managed world loses the opposing lord
// inside the first Step, before the helper receives its first HUD.
using System;
using System.IO;
using System.Web.Script.Serialization;
using E = EngineInterface;

static class Program { public static void Bind(string path) {} }
class Building { public int Id, Owner, Type, X, Y; }
class Soldier
{
    public int Id, Owner, Type, X, Y;
    public uint Serial;
    public int Distance(int x, int y) { return Math.Max(Math.Abs(X-x), Math.Abs(Y-y)); }
}
class Battlefield
{
    public static Soldier[] army;
    public Soldier[] Army(bool all) { return army; }
    public Building[] Buildings() { return new[] { new Building { Id=1, Owner=1, Type=40, X=20, Y=20 } }; }
}
namespace Crusader.Game { static class GameWorld { public static int ReadScore() { return 0; } } }
static unsafe class EngineInterface
{
    public struct PlayStateReturnData { public int game_time; }
    public static int DLL_SaveSaveGame(byte* path, int length, int a, int b, int c, int d, bool e, bool f, bool g)
    { throw new InvalidOperationException("Unexpected save"); }
}
static class Match
{
    public static string[] Register(int setup, string work, int rivals, bool chest, int peace, bool built, string lord)
    { return new[] { lord, "Warden" }; }
    public static Snapshot.State LoadFresh(string map, int seed, int rivals) { throw new InvalidOperationException(); }
}
namespace Crusader.Offline
{
    class OfflineSimulation
    {
        public static int BeginSetup(string assets, string work, bool resume) { return 1; }
        public static OfflineSimulation Restore(string path, int size)
        {
            Battlefield.army = new[] { new Soldier { Id=100, Owner=2, Serial=42, Type=55, X=50, Y=50 } };
            return new OfflineSimulation();
        }
        public static OfflineSimulation Start(int seed) { throw new InvalidOperationException(); }
        public bool TryReadPeaceTimer(out int remaining) { remaining=0; return false; }
        public unsafe delegate void AfterTick(E.PlayStateReturnData* hud, int* selected);
        public unsafe void Step(int x, int y, AfterTick callback, bool prebuilt)
        {
            File.WriteAllText("advanced.txt", "first casualty");
            Battlefield.army = new Soldier[0];
            var hud = new E.PlayStateReturnData { game_time=102 };
            callback(&hud, null);
        }
    }
}
unsafe partial class Captain
{
    public int MouseX=0, MouseY=0;
    private int peaceEndTick=0, peaceEndClock=0;
    private bool peaceActive;
    private float[] policyWeights;
    public bool SawPeaceTimer { get; private set; }
    public Captain(int seat, string name, bool online, int[] rivals) {}
    public void SetFrontier(string lord, int[] party, int team) {}
    public void SetMapBounds(int size) {}
    public void SetPeaceMinutes(int minutes) { peaceActive=minutes>0; peaceEndClock=minutes*2400+1; }
    public void ConfigureArena(string map, bool built) {}
    public bool ApplyFrontierAdvice(string posture, string focus, string milestone) { return true; }
    public void SetFrontierRecruitPolicyWeights(float[] weights)
    {
        if (weights == null || weights.Length == 0) { policyWeights = null; return; }
        if (weights.Length != 56 && weights.Length != 52)
            throw new ArgumentException("Expected 56 (or legacy 52) policy weights.");
        float[] copy = new float[56];
        for (int i = 0; i < weights.Length; i++) {
            if (float.IsNaN(weights[i]) || float.IsInfinity(weights[i]))
                throw new ArgumentException("Non-finite policy weight.");
            copy[i] = weights[i] == 0.0f ? 0.0f : weights[i];
        }
        policyWeights = copy;
    }
    public void ConfigureRecording(string session, int seat, int size) {}
    public void StartRecording(string[] names, string data) {}
    public void ObservePeaceTimer(int clock, int remaining) {}
    public void ObserveRecordingStep(int tick, E.PlayStateReturnData* hud, Battlefield board, bool final)
    { if (!final) throw new Exception("Missed terminal census"); }
    public void RecordReplayCheckpoint(int tick, E.PlayStateReturnData* hud, Battlefield board, bool force)
    { if (!force) throw new Exception("Missing replay checkpoint"); }
    public bool ObserveResult(int tick, E.PlayStateReturnData* hud, int* score, string[] names, int rivals)
    { return Battlefield.army.Length == 0; }
    public void Step(int tick, E.PlayStateReturnData* hud, Battlefield board, int* selected)
    { throw new Exception("Issued orders after elimination"); }
    public void Finish(int tick, int seed, E.PlayStateReturnData* hud, int* score, string path, bool stop, int gold)
    {
        if (policyWeights != null) {
            File.WriteAllText(path, new JavaScriptSerializer().Serialize(new {
                tick, clock=hud->game_time, survivors=Battlefield.army.Length, peaceEndTick, peaceEndClock, peaceActive,
                policyWeightCount=policyWeights.Length, policyWeight0=policyWeights[0], policyWeightLast=policyWeights[policyWeights.Length - 1]
            }));
            return;
        }
        File.WriteAllText(path, new JavaScriptSerializer().Serialize(new {
            tick, clock=hud->game_time, survivors=Battlefield.army.Length, peaceEndTick, peaceEndClock, peaceActive
        }));
    }
}
