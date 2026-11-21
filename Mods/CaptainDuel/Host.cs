using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CrusaderDE;
using E=EngineInterface;

#if !MARSHAL_PICKER
[assembly: AssemblyFileVersion(CaptainRelease.FileVersion)]
[BepInPlugin("local.captain.duel","Frontier Lords",CaptainRelease.PackageVersion)]
public sealed class CaptainDuelPlugin : BaseUnityPlugin
#else
internal static class CaptainDuelPlugin
#endif
{
    internal const string MarshalName="The March Marshal";
    internal static bool MarshalInstalled {
        get { return BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("local.crusader.marchmarshal"); }
    }
    internal static bool CaptainInstalled {
        get { return BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("local.captain.duel"); }
    }
    internal const string Marker = "The Captain - Local Duel";
    internal static ManualLogSource DuelLog;
    internal static volatile bool Starting, Running;
    internal static byte[] Setup, Restart;
    internal static string Map, Data, Notice = "";
    internal static bool Skip, SeedPending;
    internal static string PeerPath;
    internal static string HumanName, MapTitle, LeaderName="The Captain";
    internal static int Speed;
    internal static Dictionary<int,DuelWire> Wires=new Dictionary<int,DuelWire>();
    internal static SkirmishRoster Roster;
#if LIVE_CONTROLLERS
    internal const string LiveHelperVersion=CaptainRelease.FileVersion+"+live-LAI1";
    internal static ControllerRegistry Registry=ControllerRegistry.Empty;
    internal static IEnumerable<string> ReservedControllerNames
    {
        get {return Crusader.Game.FrontierLords.Names.Concat(new[]{MarshalName,Marker,"The Captain"});}
    }
    internal static void RequireLiveHelper(string path)
    {
        CaptainRelease.RequireMatchingHelper(path);
        var file=FileVersionInfo.GetVersionInfo(path);
        if(!String.Equals(file.ProductVersion,LiveHelperVersion,StringComparison.Ordinal))
            throw ControllerRegistry.Incompatible("helper",
                "CaptainPeer.exe does not support live controller protocol LAI1 (found "+
                (String.IsNullOrEmpty(file.ProductVersion)?"none":file.ProductVersion)+")");
    }
#endif
    private static readonly List<Process> processes=new List<Process>();

#if !MARSHAL_PICKER
    private void Awake()
    {
        Initialize(Logger,Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),"CaptainPeer.exe"));
    }
#endif

    internal static void Initialize(ManualLogSource logger,string peerPath)
    {
        DuelLog=logger;
        Data=Application.dataPath;
        PeerPath=peerPath;
        using(var stream=File.OpenRead(Path.Combine(Data,"Plugins/x86_64/CrusaderDE.dll")))
        using(var sha=SHA256.Create())
        {
            if (!String.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-",""),Crusader.Game.GameBuild.NativeSha256,StringComparison.OrdinalIgnoreCase))
            { Notice="Frontier Lords requires Crusader DE 2.8.2."; logger.LogWarning(Notice); return; }
        }
#if LIVE_CONTROLLERS
        try {
            Registry=ControllerRegistry.Read(peerPath,ReservedControllerNames);
            foreach(string problem in Registry.Problems) logger.LogWarning(problem);
        } catch(Exception e) {
            if(!(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                 e is System.Text.DecoderFallbackException)) throw;
            logger.LogWarning("[controller-incompatible] Could not read local controller allowlist: "+e.Message);
        }
#endif
        var patches=new Harmony("local.captain.duel");
        foreach(var type in typeof(CaptainDuelPlugin).Assembly.GetTypes())
            if(type.Namespace!= "MarchMarshal" && Attribute.IsDefined(type,typeof(HarmonyPatch)))
                patches.CreateClassProcessor(type).Patch();
        logger.LogInfo("Skirmish controller seats ready.");
    }

    internal static void StartPeer(int seed,bool steam=false)
    {
        string session=steam && !String.IsNullOrEmpty(SteamCaptain.RecordingMatchId) ? SteamCaptain.RecordingMatchId : Guid.NewGuid().ToString("N");
        string rules=Crusader.Game.FrontierLords.ReadRules();
#if LIVE_CONTROLLERS
        if(Roster.Live.Count!=0) {
            Registry.RequireManifest(Registry.Manifest);
            RequireLiveHelper(PeerPath);
        }
#endif
        if(!steam && Roster.UsesBatch) CaptainRelease.RequireMatchingHelper(PeerPath);
        foreach(int seat in Roster.Controllers) StartSeat(seed,seat,steam,session,rules);
        if(!steam) E.DLL_StartMultiplayerGameSynced();
        Running=!steam; Starting=false; SeedPending=false; DuelFrame.Reset();
        if(!steam) LocalAutosave.Start();
    }
    private static void StartSeat(int seed,int seat,bool onlineMatch,string session,string rules)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        try
        {
            string key=Guid.NewGuid().ToString("N");
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            bool batch=onlineMatch || Roster.UsesBatch;
            string mode=batch?"steam":"duel";
#if LIVE_CONTROLLERS
            bool live=Roster.Live.Count!=0;
            if(live) mode="live-batch";
#endif
            var launch=new ProcessStartInfo {
                FileName=PeerPath,Arguments="\""+Data+"\" "+port+" "+key+" "+mode,
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(PeerPath)
            };
            launch.EnvironmentVariables["FRONTIER_SESSION"]=session;
            launch.EnvironmentVariables["FRONTIER_REPLAY_MASTER"]=Roster.Controllers
                .Where(s=>Crusader.Game.FrontierLords.Names.Contains(Roster.NameOf(s))).DefaultIfEmpty(seat).Min().ToString();
            launch.EnvironmentVariables["FRONTIER_ONLINE_MATCH"]=onlineMatch ? "1" : "0";
            launch.EnvironmentVariables["FRONTIER_TEAM_RULES"]=rules;
            var peer=Process.Start(launch);
            processes.Add(peer);
            var pending=listener.BeginAcceptTcpClient(null,null);
            using (var wait=pending.AsyncWaitHandle) {
                if(!wait.WaitOne(7000))throw new TimeoutException("Captain process did not connect.");
            }
            var Wire=new DuelWire(listener.EndAcceptTcpClient(pending));
            Wires.Add(seat,Wire);
            Wire.Timeout(12000);
            if(Wire.Input.ReadString()!=key) throw new InvalidDataException("Unexpected local peer.");
#if LIVE_CONTROLLERS
            if(live) {
                int protocol;
                try {protocol=Wire.Input.ReadInt32();}
                catch(IOException) {throw ControllerRegistry.Incompatible("helper","missing live controller protocol");}
                if(protocol!=ControllerRegistry.Protocol)
                    throw ControllerRegistry.Incompatible("helper","different live controller protocol");
                ControllerSelection.Write(Wire.Output,Registry.Manifest,Roster.Live);
            }
#endif
            Wire.Output.Write(Map);
            Wire.Output.Write(seed);
            Wire.Output.Write(HumanName);
            Wire.Output.Write(MapTitle ?? Path.GetFileNameWithoutExtension(Map));
            Wire.Output.Write(Speed);
            Wire.WriteBlock(Setup);
            Wire.WriteBlock(Restart);
            Roster.Write(Wire,seat,MarshalInstalled && Roster.NameOf(seat)==MarshalName);
            Wire.Output.Flush();
            if(Wire.Input.ReadInt32()<=0) {
#if LIVE_CONTROLLERS
                if(live) throw new InvalidDataException(Wire.Input.ReadString());
#endif
                throw new InvalidDataException("Captain could not load the selected map.");
            }
            DuelLog.LogInfo(Roster.NameOf(seat)+" connected on AI seat "+seat+": "+Map);
        }
        finally { listener.Stop(); }
    }
    internal static void Stop()
    {
        SteamCaptain.Close();
        LocalAutosave.Stop();
        LeaderName="The Captain";
        Running=false; Starting=false; SeedPending=false;
        var oldWires=Wires;
        Wires=new Dictionary<int,DuelWire>();
        foreach(var wire in oldWires.Values) wire.Dispose();
        foreach(var process in processes) {
            try { if(!process.HasExited && !process.WaitForExit(250)) process.Kill(); }
            catch(InvalidOperationException) { }
            finally { process.Dispose(); }
        }
        processes.Clear();
    }
    internal static void Fail(Exception e)
    {
        Notice="AI seat disconnected. Return to the main menu and start a new skirmish.";
#if LIVE_CONTROLLERS
        if(e.Message.StartsWith("[controller-",StringComparison.Ordinal)) Notice=e.Message;
#endif
        DuelLog.LogError(e);
        Stop();
    }
    internal static void FailStartup(Exception e)
    {
        Notice="Frontier Lords could not start. "+e.Message;
#if LIVE_CONTROLLERS
        if(e.Message.StartsWith("[controller-",StringComparison.Ordinal)) Notice=e.Message;
#endif
        DuelLog.LogError("Frontier Lords startup failed before the match began: "+e);
        Stop();
    }
}

// Crusader disposes the loader's startup GameObject. Keep the overlay on the
// game's own persistent controller and the Harmony hooks alive until process exit.
public sealed class DuelOverlay : MonoBehaviour
{
    private void Update() { LocalAutosave.Update(); }
    private void OnGUI()
    {
        if (CaptainDuelPlugin.Notice.Length>0) {
            if(GUI.Button(new Rect(12,12,Math.Min(Screen.width-24,700),52),CaptainDuelPlugin.Notice+"   [Dismiss]"))
                CaptainDuelPlugin.Notice="";
        } else if((SteamCaptain.Active || CaptainDuelPlugin.Running) && !CaptainDuelPlugin.Roster.HasMarshal) {
            int count=CaptainDuelPlugin.Roster.Controllers.Count();
            string mode=SteamCaptain.Active ? SteamCaptain.Mode : "Custom Skirmish";
            GUI.Box(new Rect((Screen.width-270)/2,5,270,26),mode+" Â· "+count+(count==1 ? " Frontier lord" : " Frontier lords"));
        }
    }
}

[HarmonyPatch(typeof(FatControler),"OnApplicationQuit")]
internal static class QuitDuel
{
    private static void Prefix() {
#if !MARSHAL_PICKER
        TeamGame.Stop();
#endif
        CaptainDuelPlugin.Stop(); }
}

[HarmonyPatch(typeof(FRONT_Multiplayer),"StartSkirmishGame")]
internal static class ChooseDuel
{
    private static bool Prefix(FRONT_Multiplayer __instance)
    {
        CaptainDuelPlugin.Stop();
        if(!FRONT_Multiplayer.skirmishGame || FRONT_Multiplayer.coopGame || __instance.trailMakerMode || __instance.currentLobby==null)
            return true;
        var list=__instance.currentLobby.members;
        SortedDictionary<int,string> selected;
        try { selected=PickerSeats.Select(__instance.currentLobby,__instance); }
        catch(InvalidDataException e) {
            CaptainDuelPlugin.Notice=e.Message;
            if(FatControler.instance.GetComponent<DuelOverlay>()==null) FatControler.instance.gameObject.AddComponent<DuelOverlay>();
            return false;
        }
        if(selected.Count==0 || FRONT_Multiplayer.spectatorMode) return true;
        if(FatControler.instance.GetComponent<DuelOverlay>()==null)
            FatControler.instance.gameObject.AddComponent<DuelOverlay>();
        var human=list.FirstOrDefault(m=>m.SkirmishHumanMember);
        int humanSeat=human==null ? -1 : __instance.currentLobby.getThisPlayerFromSteamID(human.id.m_SteamID);
        if(humanSeat<1 || humanSeat>8 || selected.ContainsKey(humanSeat) || list.Count(m=>m.SkirmishHumanMember)!=1 ||
            selected.Keys.Any(s=>{
                var m=__instance.currentLobby.GetLobbyMemberFromThis_PlayerID(s);
                int team=__instance.currentLobby.getTeam(m);
                return !list.Any(other=>other!=m && (team==0 || __instance.currentLobby.getTeam(other)!=team));
            })) {
            CaptainDuelPlugin.Notice="Choose one human settlement and an opponent for each adaptive lord.";
            return false;
        }
        CaptainDuelPlugin.Starting=true;
        CaptainDuelPlugin.HumanName=human.Name;
        CaptainDuelPlugin.Roster=PickerSeats.Roster(humanSeat,selected);
        CaptainDuelPlugin.Notice="";
        CaptainDuelPlugin.MapTitle=null;
        CaptainDuelPlugin.DuelLog.LogInfo("Preparing adaptive AI seats: "+CaptainDuelPlugin.LeaderName);
        return true;
    }
}

[HarmonyPatch(typeof(E),"initMultiplayerGame")]
internal static class DuelInit
{
    private static void Prefix(ref bool skirmishGame,byte[] restartInfo)
    {
        if(!CaptainDuelPlugin.Starting) return;
        CaptainDuelPlugin.Restart=restartInfo??new byte[0];
        if(!skirmishGame) return;
        skirmishGame=false;
        CaptainDuelPlugin.DuelLog.LogInfo("Using local peer mode.");
    }
}
[HarmonyPatch(typeof(E),"setMultiplayerStartingData")]
internal static class DuelSettings
{
    private static void Prefix(ref E.MultiplayerSetupData setupData)
    {
        if(!CaptainDuelPlugin.Starting)return;
        CaptainDuelPlugin.Speed=setupData.starting_gamespeed;
        var transfer=E.setMPSetup(setupData);
        if(!SteamCaptain.Configured && CaptainDuelPlugin.Roster!=null && CaptainDuelPlugin.Roster.UsesBatch &&
           LocalAutosave.Configure(setupData.autosave,ConfigSettings.GetMpAutoSavePath())) {
            transfer.autosave=0;
            // Clone the native settings, leaving the lobby's selected interval intact.
            setupData=E.getMPSetup(transfer);
        }
        int size=Marshal.SizeOf(typeof(E.MultiplayerSetupTransferData));
        var buffer=Marshal.AllocHGlobal(size);
        try {
            Marshal.StructureToPtr(transfer,buffer,false);
            CaptainDuelPlugin.Setup=new byte[size];
            Marshal.Copy(buffer,CaptainDuelPlugin.Setup,0,size);
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    private static void Postfix() {
        if(CaptainDuelPlugin.Starting && !SteamCaptain.Configured)
            E.GameAction(Enums.GameActionCommand.MPConfig,CaptainDuelPlugin.Speed,0);
    }
}
[HarmonyPatch(typeof(E),"ImportAIV")]
internal static class DuelCastle
{
    private static bool Prefix(int AILord,int ID,short[] data,int custom) {
        if(!CaptainDuelPlugin.Starting) return true;
        if(CaptainDuelPlugin.Roster.Controls(AILord+1)) return false;
        CaptainDuelPlugin.Roster.Castle(AILord,ID,data,custom);
        return true;
    }
}
[HarmonyPatch(typeof(E),"setCustomLordConfig")]
internal static class DuelLord
{
    private static bool Prefix(int playerID,ref E.AILordConfigTransferData lordData) {
        if(!CaptainDuelPlugin.Starting) return true;
        if(CaptainDuelPlugin.Roster.Controls(playerID)) return false;
        CaptainDuelPlugin.Roster.Lord(playerID,lordData);
        return true;
    }
}
[HarmonyPatch(typeof(E),"SetUTF8MapName")]
internal static class DuelTitle
{
    private static void Prefix(string mapName) { if(CaptainDuelPlugin.Starting) CaptainDuelPlugin.MapTitle=mapName; }
}
[HarmonyPatch(typeof(E),"RegisterSkirmishUser")]
internal static class DuelSeat
{
    private static bool Prefix(int playerID,int AILord,int subType,int team)
    {
        if(!CaptainDuelPlugin.Starting) return true;
        CaptainDuelPlugin.Roster.Player(playerID,team,AILord,subType);
        if(!CaptainDuelPlugin.Roster.Controls(playerID)) return true;
        E.RegisterMPPlayer(playerID,CaptainDuelPlugin.Roster.NameOf(playerID),team,false,-1);
        return false;
    }
}
[HarmonyPatch(typeof(E),"RegisterMPPlayer")]
internal static class DuelHumanSeat
{
    private static void Prefix(int playerID,string name,int team,int lordType) {
        if(CaptainDuelPlugin.Starting && !CaptainDuelPlugin.Roster.Controls(playerID))
            CaptainDuelPlugin.Roster.HumanPlayer(playerID,name,team,lordType);
    }
}
[HarmonyPatch(typeof(E),"loadMultiplayerMap")]
internal static class DuelMap
{
    private static void Prefix(string mapName)
    {
        if(!CaptainDuelPlugin.Starting)return;
        CaptainDuelPlugin.Map=Path.GetFullPath(mapName);
        CaptainDuelPlugin.DuelLog.LogInfo("Selected duel map " + CaptainDuelPlugin.Map);
        E.DLL_SetMPRandSeed(1234);
    }
}
[HarmonyPatch(typeof(E),"StartMultiplayerGame")]
internal static class DuelStart
{
    private static void Postfix(int __result)
    {
        if(SteamCaptain.Configured) { SteamCaptain.HostSeed(__result); return; }
        if(CaptainDuelPlugin.Starting) CaptainDuelPlugin.SeedPending=true;
    }
}
[HarmonyPatch(typeof(E),"SetMPRandSeed")]
internal static class DuelSeed
{
    private static void Postfix(int seed)
    {
        if(SteamCaptain.Configured) return;
        if(!CaptainDuelPlugin.SeedPending)return;
        try { CaptainDuelPlugin.StartPeer(seed); }
        catch(Exception e) { CaptainDuelPlugin.FailStartup(e); }
    }
}
[HarmonyPatch(typeof(E),"run")]
internal static class DuelTick
{
    internal static bool NativePause;
    private static bool CapturePause(bool paused)
    {
        #if !MARSHAL_PICKER
        paused=TeamGame.Pause(paused);
#endif
        NativePause=SteamCaptain.Pause(paused);
        return NativePause;
    }
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getter=AccessTools.PropertyGetter(typeof(Director),"Paused");
        var capture=AccessTools.Method(typeof(DuelTick),"CapturePause");
        int matches=0, skips=0;
        var ops=instructions.ToList();
        int call=ops.FindIndex(op=>op.Calls(AccessTools.Method(typeof(E),"DLL_RunTick")));
        int skipIndex=call>0 ? ops.FindLastIndex(call,op=>op.opcode==OpCodes.Ldarg_0) : -1;
        for(int i=0;i<ops.Count;i++) {
            var op=ops[i];
            yield return op;
            if(i==skipIndex) {
                #if MARSHAL_PICKER
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(SteamCaptain),"FrameSkip"));
#else
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(TeamGame),"FrameSkip"));
#endif
                skips++;
            }
            if(op.Calls(getter)) {
                // Capture the exact value passed to DLL_RunTick. The UI thread can
                // change the pause state before the simulation publishes its buffer.
                yield return new CodeInstruction(OpCodes.Call,capture);
                matches++;
            }
        }
        if(matches!=1 || skips!=1) throw new InvalidOperationException("Unknown Crusader tick handling.");
    }
    private static void Prefix(bool mpFrameSkip)
    {
        if(CaptainDuelPlugin.Running || SteamCaptain.Configured
#if !MARSHAL_PICKER
            || TeamGame.Active
#endif
        ) CaptainDuelPlugin.Skip=mpFrameSkip;
    }
}
[HarmonyPatch(typeof(MemoryBuffers),"returnBuffer")]
internal static class DuelFrame
{
    private static int Updates, clockDrift;
    internal static void Reset() { Updates=0; clockDrift=0; }
    private static void Prefix(MemoryBuffers.MemBuffer buf)
    {
        if(SteamCaptain.Configured && buf.beingFilled && buf.gameState!=null) { SteamCaptain.FinishFrame(buf); return; }
#if !MARSHAL_PICKER
        if(TeamGame.Active && buf.beingFilled && buf.gameState!=null) {
            try {TeamGame.FinishFrame(buf);} catch(Exception ex){TeamGame.Fail(ex);}
            return;
        }
#endif
        if(!CaptainDuelPlugin.Running || !buf.beingFilled || buf.gameState==null)return;
        var roster=CaptainDuelPlugin.Roster;
        var wires=CaptainDuelPlugin.Wires;
        try {
            Updates++;
            bool audit=Updates==200 || Updates%600==0 || LocalAutosave.NeedsAudit;
            if(roster.UsesBatch) {
                byte flags=(byte)((DuelTick.NativePause?1:0)|(CaptainDuelPlugin.Skip?2:0)|(audit?4:0));
                int scoreClock=checked((int)Crusader.Game.GameWorld.ReadScore().game_time);
                if(Updates<=20 || scoreClock!=buf.gameState.game_time)
                    CaptainDuelPlugin.DuelLog.LogInfo("Host clock readback hud="+buf.gameState.game_time+", score="+scoreClock+", paused="+DuelTick.NativePause+", skip="+CaptainDuelPlugin.Skip);
                if(scoreClock!=buf.gameState.game_time) throw new InvalidDataException("Host score/HUD clocks differ: "+scoreClock+"/"+buf.gameState.game_time+".");
                var report=TeamFrames.Make(buf.gameState.game_time,flags,buf.MPChores,new Battlefield());
                LobbyFrames.Host(roster.Human,roster.PlayerSeats(),wires,report,flags,null,null,true,delegate {
                    if((flags&TeamFrames.Audit)!=0) LocalAutosave.SaveValidated(report.Clock,report.Hash);
                });
                return;
            }
            var wire=wires[roster.Captain];
            wire.Output.Write((byte)((DuelTick.NativePause?1:0)|(CaptainDuelPlugin.Skip?2:0)|(audit?4:0)));
            wire.SendOrders(buf.MPChores,CaptainDuelPlugin.Roster.Captain);
            wire.Output.Flush();
            int clock=wire.Input.ReadInt32();
            uint stamp=audit ? wire.Input.ReadUInt32() : 0;
            wire.ReceiveOrders(CaptainDuelPlugin.Roster.Captain);
            int delta=buf.gameState.game_time-clock;
            if(delta!=0) {
                if(clockDrift++==0) CaptainDuelPlugin.DuelLog.LogInfo("Waiting for engine synchronization: "+
                    clock+"/"+buf.gameState.game_time+", paused="+DuelTick.NativePause+", skip="+CaptainDuelPlugin.Skip+
                    ", host orders="+wire.LastSent+", peer orders="+wire.LastReceived);
                if(Math.Abs(delta)>64 || clockDrift>1200) throw new InvalidDataException("Duel clocks failed to converge: "+delta);
            } else if(clockDrift>0) {
                CaptainDuelPlugin.DuelLog.LogInfo("Engine synchronized after "+clockDrift+" updates."); clockDrift=0;
            }
            if(audit && delta==0) {
                var board=new Battlefield();
                uint local=DuelState.Fingerprint(board);
                if(local!=stamp) throw new InvalidDataException("Battlefield mismatch at time "+clock+
                    " (host "+local.ToString("X8")+", peer "+stamp.ToString("X8")+").");
                if(Updates<=1200 || Updates%6000==0) CaptainDuelPlugin.DuelLog.LogInfo("Synchronized updates: "+Updates+". "+roster.NameOf(roster.Captain)+" owns "+
                    board.Buildings().Count(b=>b.Owner==CaptainDuelPlugin.Roster.Captain)+" buildings and "+
                    board.Army().Count(u=>u.Owner==CaptainDuelPlugin.Roster.Captain)+" military units.");
            }
        } catch(Exception e) {
            if(CaptainDuelPlugin.Running && System.Object.ReferenceEquals(roster,CaptainDuelPlugin.Roster))
                CaptainDuelPlugin.Fail(e);
        }
    }
}
[HarmonyPatch(typeof(FatControler),"NewScene")]
internal static class LeaveDuel
{
    private static void Prefix(Enums.SceneIDS sceneNo)
    {
#if !MARSHAL_PICKER
        if(TeamGame.Seat!=0 && FatControler.currentScene==Enums.SceneIDS.ActualMainGame && sceneNo!=Enums.SceneIDS.ActualMainGame)
            TeamGame.Stop();
#endif
        if(((CaptainDuelPlugin.Running || SteamCaptain.Configured) && FatControler.currentScene==Enums.SceneIDS.ActualMainGame &&
            sceneNo!=Enums.SceneIDS.ActualMainGame) || (SteamCaptain.Configured && sceneNo==Enums.SceneIDS.FrontEnd))
            CaptainDuelPlugin.Stop();
    }
}
