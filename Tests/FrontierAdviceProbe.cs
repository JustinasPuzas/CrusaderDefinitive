using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace BepInEx
{
    public class BaseUnityPlugin : UnityEngine.MonoBehaviour { }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class BepInPlugin : Attribute { public BepInPlugin(string id, string name, string version) { } }
}

namespace BepInEx.Bootstrap
{
    public static class Chainloader
    {
        public static readonly Dictionary<string, object> PluginInfos = new Dictionary<string, object>();
    }
}

namespace BepInEx.Logging
{
    public class ManualLogSource
    {
        public ManualLogSource(string name) { }
        public void LogInfo(object message) { }
        public void LogWarning(object message) { }
        public void LogError(object message) { }
    }
}

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type type, string method) { } }
    public sealed class PatchClassProcessor { public void Patch() { } }
    public sealed class Harmony
    {
        public Harmony(string id) { }
        public PatchClassProcessor CreateClassProcessor(Type type) { return new PatchClassProcessor(); }
    }
    public sealed class CodeInstruction
    {
        public OpCode opcode;
        public object operand;
        public CodeInstruction(OpCode op, object arg = null) { opcode = op; operand = arg; }
        public bool Calls(MethodInfo method) { return false; }
    }
    public static class AccessTools
    {
        public static MethodInfo PropertyGetter(Type type, string name) { return null; }
        public static MethodInfo Method(Type type, string name) { return null; }
    }
}

internal static class SteamCaptain
{
    internal static string RecordingMatchId = null, Mode = "Steam";
    internal static bool Active = false, Configured = false;
    internal static void Close() { }
    internal static void HostSeed(int seed) { }
    internal static bool Pause(bool paused) { return paused; }
    internal static bool FrameSkip(bool skip) { return skip; }
    internal static void FinishFrame(MemoryBuffers.MemBuffer buf) { }
}

internal static class LocalAutosave
{
    internal static bool NeedsAudit = false;
    internal static void Start() { }
    internal static void Stop() { }
    internal static void Update() { }
    internal static bool Configure(int interval, string path) { return false; }
    internal static void SaveValidated(int clock, uint hash) { }
}

internal static class PickerSeats
{
    internal static SortedDictionary<int, string> Select(object lobby, object ui) { return new SortedDictionary<int, string>(); }
    internal static SkirmishRoster Roster(int human, SortedDictionary<int, string> selected) { return null; }
}

internal static class FrontierAdviceProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=> {
            string path=Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try {
            if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"))) throw new IOException("Missing engine directory.");
            if(args.Length==4 && (args[3]=="steam" || args[3]=="duel")) {
                RunHostPeerCheck(args[0],int.Parse(args[1]),args[2]);
                return 0;
            }
            if(args.Length>1 && args[1]=="--helper-check") {
                CheckHelperBoundary(args[0],args[2]);
                return 0;
            }
            Check(args[0]); return 0;
        }
        catch(Exception e) {Console.Error.WriteLine(e); return 1;}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunHostPeerCheck(string data,int port,string key)
    {
        string resultFile=Environment.GetEnvironmentVariable("FRONTIER_PROBE_RESULT");
        string expectedMode=Environment.GetEnvironmentVariable("FRONTIER_PROBE_EXPECTED_MODE") ?? "env";
        EngineInterface.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(Environment.CurrentDirectory,"auto.sav"),Environment.CurrentDirectory);
        using(var client=new TcpClient("127.0.0.1",port))
        using(var wire=new DuelWire(client)) {
            wire.Timeout(8000);
            wire.Output.Write(key);
            wire.Output.Flush();
            wire.Input.ReadString(); // Map
            wire.Input.ReadInt32();  // seed
            wire.Input.ReadString(); // HumanName
            wire.Input.ReadString(); // MapTitle
            wire.Input.ReadInt32();  // Speed
            wire.ReadBlock();        // Setup
            wire.ReadBlock();        // Restart
            wire.Input.ReadInt32();  // Human
            wire.Input.ReadInt32();  // localSeat
            wire.Input.ReadString(); // NameOf(localSeat)
            wire.Input.ReadBoolean();// marshal
            int count=wire.Input.ReadInt32();
            for(int i=0;i<count;i++) {
                byte kind=wire.Input.ReadByte();
                wire.Input.ReadInt32(); wire.Input.ReadInt32(); wire.Input.ReadInt32(); wire.Input.ReadInt32();
                if(kind==0 || kind==1) wire.Input.ReadString();
            }
            try {
                Captain.CheckHostHandoffHelper(expectedMode);
                if(!String.IsNullOrEmpty(resultFile)) File.WriteAllText(resultFile,"OK");
                wire.Output.Write(1);
                wire.Output.Flush();
            } catch(Exception ex) {
                if(!String.IsNullOrEmpty(resultFile)) File.WriteAllText(resultFile,"FAIL: "+ex);
                wire.Output.Write(0);
                wire.Output.Flush();
                throw;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckHelperBoundary(string data,string expectedMode)
    {
        EngineInterface.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(Environment.CurrentDirectory,"auto.sav"),Environment.CurrentDirectory);
        Captain.CheckHostHandoffHelper(expectedMode);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Check(string data)
    {
        EngineInterface.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(Environment.CurrentDirectory,"auto.sav"),Environment.CurrentDirectory);
        Captain.CheckFrontierAdvice(data);
    }
}

public sealed unsafe partial class Captain
{
    internal static void CheckHostHandoffHelper(string expectedMode)
    {
        var team1=new Captain(3,"test",false,new[]{1},new[]{4});
        team1.SetFrontier("The Salt Widow",new[]{3,4},1);
        var team2=new Captain(4,"test",false,new[]{1},new int[0]);
        team2.SetFrontier("The Copper Rider",new[]{4},2);
        var team3=new Captain(5,"test",false,new[]{1},new[]{6});
        team3.SetFrontier("The Bellfounder",new[]{5,6},3);
        if(expectedMode=="env") {
            if(team1.frontierAdviser!="both" || team2.frontierAdviser!="luna" || team3.frontierAdviser!="terra")
                throw new Exception("Host-to-helper FRONTIER_TEAM_RULES handoff lost overrides: "+
                    team1.frontierAdviser+","+team2.frontierAdviser+","+team3.frontierAdviser);
        } else if(expectedMode=="local") {
            if(team1.frontierAdviser!="local" || team2.frontierAdviser!="local" || team3.frontierAdviser!="local")
                throw new Exception("Unconfigured host-to-helper handoff did not stay local: "+
                    team1.frontierAdviser+","+team2.frontierAdviser+","+team3.frontierAdviser);
            team1.StartConfiguredAdviser();
            if(team1.adviserStarted || Directory.Exists(team1.AdviceFolder))
                throw new Exception("Local default helper launched adviser process.");
        } else {
            string[] parts=expectedMode.Split(',');
            if(parts.Length!=3 || team1.frontierAdviser!=parts[0] || team2.frontierAdviser!=parts[1] || team3.frontierAdviser!=parts[2])
                throw new Exception("Host-to-helper handoff mismatch (expected "+expectedMode+"): "+
                    team1.frontierAdviser+","+team2.frontierAdviser+","+team3.frontierAdviser);
        }
    }

    private static void RunHelperCheck(string data,string rules,string expectedMode)
    {
        var launch=new System.Diagnostics.ProcessStartInfo {
            FileName=Assembly.GetExecutingAssembly().Location,
            Arguments="\""+data+"\" --helper-check "+expectedMode,
            WorkingDirectory=Environment.CurrentDirectory,
            UseShellExecute=false,
            CreateNoWindow=true,
            RedirectStandardOutput=true,
            RedirectStandardError=true
        };
        launch.EnvironmentVariables["FRONTIER_TEAM_RULES"]=rules;
        var stdout=new StringBuilder();
        var stderr=new StringBuilder();
        using(var outDone=new System.Threading.ManualResetEventSlim(false))
        using(var errDone=new System.Threading.ManualResetEventSlim(false))
        using(var child=new System.Diagnostics.Process { StartInfo=launch }) {
            child.OutputDataReceived+=(s,e)=> {
                if(e.Data==null) outDone.Set();
                else lock(stdout) stdout.AppendLine(e.Data);
            };
            child.ErrorDataReceived+=(s,e)=> {
                if(e.Data==null) errDone.Set();
                else lock(stderr) stderr.AppendLine(e.Data);
            };
            child.Start();
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            if(!child.WaitForExit(15000)) {
                try { child.Kill(); } catch(InvalidOperationException) { }
                throw new TimeoutException("Host-to-helper handoff check timed out.");
            }
            outDone.Wait(1000);
            errDone.Wait(1000);
            if(child.ExitCode!=0)
                throw new Exception("Host-to-helper handoff failed ("+expectedMode+"): "+stderr+stdout);
        }
    }

    private static void RunProductionHostStartPeerCheck(string data,string rulesPath,string envRules,string expectedMode)
    {
        string resultFile=Path.Combine(Environment.CurrentDirectory,"host-peer-result-"+Guid.NewGuid().ToString("N")+".txt");
        string prevRulesPath=Crusader.Game.FrontierLords.RulesPathOverride;
        string prevRules=Environment.GetEnvironmentVariable("FRONTIER_TEAM_RULES");
        string prevResult=Environment.GetEnvironmentVariable("FRONTIER_PROBE_RESULT");
        string prevExpected=Environment.GetEnvironmentVariable("FRONTIER_PROBE_EXPECTED_MODE");
        try {
            Crusader.Game.FrontierLords.RulesPathOverride=rulesPath;
            Environment.SetEnvironmentVariable("FRONTIER_TEAM_RULES",envRules);
            Environment.SetEnvironmentVariable("FRONTIER_PROBE_RESULT",resultFile);
            Environment.SetEnvironmentVariable("FRONTIER_PROBE_EXPECTED_MODE",expectedMode);
            var roster=new SkirmishRoster(1,3,"The Salt Widow");
            roster.HumanPlayer(1,"Host",1,-1);
            roster.Player(3,2,0,0);
            CaptainDuelPlugin.Data=data;
            CaptainDuelPlugin.PeerPath=Assembly.GetExecutingAssembly().Location;
            CaptainDuelPlugin.Map="Border Patrol.map";
            CaptainDuelPlugin.HumanName="Host";
            CaptainDuelPlugin.MapTitle="Border Patrol";
            CaptainDuelPlugin.Speed=40;
            CaptainDuelPlugin.Setup=new byte[0];
            CaptainDuelPlugin.Restart=new byte[0];
            CaptainDuelPlugin.DuelLog=new BepInEx.Logging.ManualLogSource("probe");
            CaptainDuelPlugin.Roster=roster;
            CaptainDuelPlugin.StartPeer(1234,true);
            if(!File.Exists(resultFile) || File.ReadAllText(resultFile)!="OK")
                throw new Exception("Production Host.cs StartPeer->StartSeat handoff did not pass: "+
                    (File.Exists(resultFile) ? File.ReadAllText(resultFile) : "missing result"));
        } finally {
            CaptainDuelPlugin.Stop();
            Crusader.Game.FrontierLords.RulesPathOverride=prevRulesPath;
            Environment.SetEnvironmentVariable("FRONTIER_TEAM_RULES",prevRules);
            Environment.SetEnvironmentVariable("FRONTIER_PROBE_RESULT",prevResult);
            Environment.SetEnvironmentVariable("FRONTIER_PROBE_EXPECTED_MODE",prevExpected);
            if(File.Exists(resultFile)) File.Delete(resultFile);
        }
    }

    private static void CheckHostRulesBoundary(string data)
    {
        string tempIni=Path.Combine(Environment.CurrentDirectory,"host-frontier-teams.ini");
        string overrideIni=Path.Combine(Environment.CurrentDirectory,"host-override-frontier-teams.ini");
        string missingIni=Path.Combine(Environment.CurrentDirectory,"missing-frontier-teams.ini");
        File.WriteAllText(tempIni,"default=terra\n");
        File.WriteAllText(overrideIni,"default=both\nteam.2=luna\nseat.5=terra\n");
        if(Crusader.Game.FrontierLords.ReadRules(missingIni,null)!="")
            throw new Exception("Missing INI without env override should return empty rules.");
        if(Crusader.Game.FrontierLords.ReadRules(tempIni,null).Trim()!="default=terra")
            throw new Exception("INI rules were not loaded when env override was absent.");
        if(Crusader.Game.FrontierLords.ReadRules(tempIni,"   ").Trim()!="default=terra")
            throw new Exception("Whitespace env override should fall back to INI rules.");
        if(Crusader.Game.FrontierLords.ReadRules(tempIni,"default=both")!="default=both")
            throw new Exception("Explicit env override must take precedence over INI rules.");

        // Exercise real production Mods/CaptainDuel/Host.cs StartPeer -> StartSeat -> FRONTIER_TEAM_RULES handoff
        // with independent host-only INI and child rule sources (isolated from the shared user profile):
        // 1. Host reads overrideIni while host FRONTIER_TEAM_RULES is unset (or whitespace); removing Host.cs:99 fails.
        RunProductionHostStartPeerCheck(data,overrideIni,null,"env");
        RunProductionHostStartPeerCheck(data,overrideIni,"   ","env");
        // 2. Host has no INI and explicit env override; verifies ReadRules() preserves inherited override without clobbering.
        RunProductionHostStartPeerCheck(data,missingIni,"default=both\nteam.2=luna\nseat.5=terra","env");
        // 3. Host has no INI and no env override; verifies shipped default stays local without touching user profile.
        RunProductionHostStartPeerCheck(data,missingIni,null,"local");
        RunHelperCheck(data,Crusader.Game.FrontierLords.ReadRules(missingIni,null),"local");
    }

    internal static void CheckFrontierAdvice(string data)
    {
        var first=new Captain(3,"test",false,new[]{1},new[]{4});
        first.frontierName="The Salt Widow"; first.frontierTeam=1;
        first.frontierLeader=true; first.frontierAdviser="both"; first.lastSnapshot=100;
        var other=new Captain(5,"test",false,new[]{1},new[]{6});
        other.frontierName="The Bellfounder"; other.frontierTeam=2;
        other.frontierLeader=true; other.frontierAdviser="both"; other.lastSnapshot=100;
        var plan=new Advice {match=first.matchId,team=1,seat=3,tick=100,source="luna",
            posture="fortify",focus="ranged",milestone="outer_wall",reason="Stone is available"};
        if(!first.ApplyAdvice(plan,100) || other.ApplyAdvice(plan,100))
            throw new Exception("A valid plan was lost or crossed team sessions.");
        if(first.frontierMilestone!="outer_wall" || first.posture!="fortify" || first.focus!="ranged" || other.adviceTick!=-1)
            throw new Exception("Advice did not update exactly its own controller.");
        if(first.ApplyAdvice(plan,100)) throw new Exception("Duplicate advice was reapplied.");
        first.lastSnapshot=200;
        plan.tick=200; plan.team=2;
        if(first.ApplyAdvice(plan,200)) throw new Exception("Advice crossed a team boundary.");
        plan.team=1; plan.seat=4;
        if(first.ApplyAdvice(plan,200)) throw new Exception("Advice crossed a seat boundary.");
        plan.seat=3; plan.source="both";
        if(first.ApplyAdvice(plan,200)) throw new Exception("An unknown adviser source was accepted.");
        plan.source="terra"; first.frontierAdviser="luna";
        if(first.ApplyAdvice(plan,200)) throw new Exception("An unselected adviser was accepted.");
        first.frontierAdviser="both"; first.frontierLeader=false;
        if(first.ApplyAdvice(plan,200)) throw new Exception("A follower read a leader's inference file.");
        first.frontierLeader=true;
        if(first.ApplyAdvice(plan,24201)) throw new Exception("Expired inference was accepted.");
        if(!first.ApplyAdvice(plan,200)) throw new Exception("The Terra escalation was lost.");
        if(first.ApplyFrontierAdvice("assault","mobile","invented") || first.posture!="fortify")
            throw new Exception("An invalid milestone partially changed team orders.");
        if(!other.ApplyFrontierAdvice("assault","mobile","relief") || other.frontierMilestone!="relief")
            throw new Exception("A valid team directive could not be replayed.");
        CheckFrontierStartup(first,other);
        CheckHostRulesBoundary(data);
        Console.WriteLine("Frontier adviser application, identity, age, source and replay checks passed.");
    }

    private static void CheckFrontierStartup(Captain first,Captain second)
    {
        var follower=new Captain(4,"test");
        follower.frontierName="The Copper Rider"; follower.frontierTeam=1; follower.frontierAdviser="both";
        var local=new Captain(6,"test");
        local.frontierName="The Orchard Keeper"; local.frontierTeam=3; local.frontierLeader=true; local.frontierAdviser="local";
        follower.StartConfiguredAdviser(); local.StartConfiguredAdviser();
        if(follower.adviserStarted || local.adviserStarted || Directory.Exists(follower.AdviceFolder) || Directory.Exists(local.AdviceFolder))
            throw new Exception("A follower or local-only team launched inference.");
        first.StartConfiguredAdviser(); first.StartConfiguredAdviser(); second.StartConfiguredAdviser();
        string marker1=Path.Combine(first.AdviceFolder,"started.txt"), marker2=Path.Combine(second.AdviceFolder,"started.txt");
        var deadline=DateTime.UtcNow.AddSeconds(8);
        while((!File.Exists(marker1) || !File.Exists(marker2)) && DateTime.UtcNow<deadline) System.Threading.Thread.Sleep(25);
        if(first.AdviceFolder==second.AdviceFolder || !File.Exists(marker1) || !File.Exists(marker2) ||
            File.ReadAllLines(marker1).Length!=1 || File.ReadAllLines(marker2).Length!=1)
            throw new Exception("Independent team wrappers did not start exactly once.");
        Console.WriteLine("Two team advisers auto-started without a saved chat. Followers and local teams stayed local.");
    }
}
