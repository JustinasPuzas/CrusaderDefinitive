using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using CrusaderDE;
using E=EngineInterface;

// The regular lobby supplies the map, rules, teams, Steam identities and native
// readiness handshake. Only during a Captain match are simulation orders relayed
// separately: Steam otherwise attributes every host packet to the host's seat.
internal static class SteamCaptain
{
    internal const string Version="1.3.0.0", Capability="captain_player_v13", MatchKey="captain_match_v13";
    internal static bool Configured {get {return session!=null;}}
    internal static volatile bool Active;
    private static volatile Match session;
    private static volatile string failure;
    private static ulong announced;
    private static float nextPoll;
    private static byte flags;
    private static int frame;
    private static Battlefield board;
    private static bool startRequested;
    private sealed class Match
    {
        internal int Host,Local,Captain;
        internal int[] Seats;
        internal SteamOrders Wire;
    }

    private static void Notice(string message)
    {
        CaptainDuelPlugin.Notice=message;
        if(FatControler.instance!=null && FatControler.instance.GetComponent<DuelOverlay>()==null)
            FatControler.instance.gameObject.AddComponent<DuelOverlay>();
    }
    internal static void Update()
    {
        if(failure!=null) {
            string why=failure; failure=null;
            CaptainDuelPlugin.Stop();
            MainViewModel.Instance.InitNewScene(Enums.SceneIDS.FrontEnd);
            Notice("Captain match ended. "+why);
        }
        if(Time.realtimeSinceStartup<nextPoll || Platform_Multiplayer.Instance==null) return;
        nextPoll=Time.realtimeSinceStartup+0.5f;
        var mp=Platform_Multiplayer.Instance;
        var lobby=mp.GetActiveLobby();
        if(lobby==null) {announced=0; return;}
        if(!SteamManager.Initialized) return;
        if(lobby.identifier!=announced) {
            SteamMatchmaking.SetLobbyMemberData(lobby.id,Capability,Version);
            if(SteamMatchmaking.GetLobbyMemberData(lobby.id,SteamUser.GetSteamID(),Capability)==Version)
                announced=lobby.identifier;
        }
    }
    private static int[] Markers(Platform_Multiplayer.MPLobby lobby)
    {
        string[] encoded={null,null,lobby.AIVDataPlayer2,lobby.AIVDataPlayer3,lobby.AIVDataPlayer4,
            lobby.AIVDataPlayer5,lobby.AIVDataPlayer6,lobby.AIVDataPlayer7,lobby.AIVDataPlayer8};
        return lobby.members.Where(m=>m.SkirmishMember).Select(m=>{
            int slot=lobby.getThisPlayerFromSteamID(m.id.m_SteamID);
            if(slot<=0 || slot>8) return 0;
            string[] fields=(encoded[slot]??"").Split(':');
            return String.Equals(m.customLordName,CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase) ||
                (fields.Length>=5 && String.Equals(fields[4],CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase)) ? slot : 0;
        }).Where(slot=>slot!=0).ToArray();
    }
    internal static bool HostReady(Platform_Multiplayer mp)
    {
        var lobby=mp.GetActiveLobby();
        if(lobby==null || !lobby.isHost) return true;
        var markers=Markers(lobby);
        if(markers.Length==0) return true;
        if(markers.Length!=1) {Notice("Choose one Captain for this match.");return false;}
        var captain=lobby.GetLobbyMemberFromThis_PlayerID(markers[0]);
        int team=lobby.getTeam(captain);
        if(!lobby.members.Any(m=>m!=captain && (team==0 || lobby.getTeam(m)!=team))) {
            Notice("Choose an opposing team for at least one player or lord."); return false;
        }
        var missing=lobby.members.FirstOrDefault(m=>!m.SkirmishMember && !m.IsSelf() &&
            SteamMatchmaking.GetLobbyMemberData(lobby.id,m.id,Capability)!=Version);
        if(missing!=null) {Notice(missing.Name+" needs Captain Duel 1.3.0 enabled before starting.");return false;}
        if(!SteamMatchmaking.SetLobbyData(lobby.id,MatchKey,Guid.NewGuid().ToString("N"))) {
            Notice("Steam could not publish the Captain match settings. Start again.");return false;
        }
        CaptainDuelPlugin.Notice="";
        return true;
    }
    internal static void Configure(Platform_Multiplayer mp,FileHeader map,int coopTrailID)
    {
        CaptainDuelPlugin.Stop();
        var lobby=mp.GetActiveLobby();
        if(lobby==null || map==null || coopTrailID!=0) return;
        int[] markers=Markers(lobby);
        if(markers.Length==0) return;
        Guid id;
        if(markers.Length!=1 || !Guid.TryParseExact(SteamMatchmaking.GetLobbyData(lobby.id,MatchKey),"N",out id))
            throw new InvalidDataException("Missing matching Captain lobby setup. Recreate the lobby with Captain Duel enabled.");
        int captain=markers[0];
        var members=lobby.members.Where(m=>!m.SkirmishMember).ToDictionary(
            m=>lobby.getThisPlayerFromSteamID(m.id.m_SteamID),m=>m.id);
        int host=members.Single(p=>p.Value==SteamMatchmaking.GetLobbyOwner(lobby.id)).Key;
        int local=members.Single(p=>p.Value==SteamUser.GetSteamID()).Key;
        if(members.Keys.Any(k=>k<=0 || k>8) || members.ContainsKey(captain))
            throw new InvalidDataException("Steam lobby seat assignments changed.");
        var target=new Match {Host=host,Local=local,Captain=captain,
            Seats=members.Keys.Concat(new[]{captain}).OrderBy(x=>x).ToArray(),
            Wire=new SteamOrders(id,members,local,host)};
        CaptainDuelPlugin.Roster=new SkirmishRoster(host,captain);
        CaptainDuelPlugin.HumanName=lobby.GetLobbyMemberFromThis_PlayerID(host).Name;
        CaptainDuelPlugin.MapTitle=map.display_filename;
        CaptainDuelPlugin.Starting=true;
        session=target;
        Notice("");
        CaptainDuelPlugin.DuelLog.LogInfo("Steam Captain selected on seat "+captain+", local human "+local+", map "+map.display_filename);
    }
    internal static void HostSeed(int seed)
    {
        if(session.Local==session.Host) {
            try {CaptainDuelPlugin.StartPeer(seed,true);}
            catch(Exception e) {Fail(e,session);}
        }
    }
    internal static bool AllowStart()
    {
        if(!Configured || Active) return true;
        startRequested=true;
        return false;
    }
    internal static void Arm()
    {
        if(!Configured || Active || !startRequested || failure!=null) return;
        // The native start handshake completes before the first audited tick.
        board=new Battlefield(); frame=0; flags=0; Active=true;
        CaptainDuelPlugin.Starting=false;
        Director.instance.startSimThread();
    }
    internal static void BeginFrame()
    {
        var match=session;
        if(!Active || match==null || failure!=null) return;
        try {
            frame++;
            match.Wire.Frame=frame;
            if(match.Local!=match.Host) {
                var started=match.Wire.Receive(match.Host,LobbyFrames.Begin);
                if(started.Length!=1 || started[0]>7) throw new IOException("Invalid host frame flags.");
                flags=started[0];
            }
        } catch(Exception e) { Fail(e,match); }
    }
    internal static bool Pause(bool local) {var m=session;return Active && m!=null && m.Local!=m.Host ? (flags&1)!=0 : local;}
    internal static bool FrameSkip(bool local) {var m=session;return Active && m!=null && m.Local!=m.Host ? (flags&2)!=0 : local;}
    internal static void FinishFrame(MemoryBuffers.MemBuffer buf)
    {
        var m=session;
        if(!Active || m==null || failure!=null) return;
        try {
            if(m.Local==m.Host)
                flags=(byte)((DuelTick.NativePause?1:0)|(CaptainDuelPlugin.Skip?2:0)|
                    (frame==1 || frame%600==0 ? TeamFrames.Audit : 0));
            var report=TeamFrames.Make(buf.gameState.game_time,flags,buf.MPChores,board);
            if(m.Local==m.Host) LobbyFrames.Host(m.Host,m.Captain,m.Seats,CaptainDuelPlugin.Wire,report,flags,m.Wire.Send,m.Wire.Receive);
            else LobbyFrames.Guest(m.Local,m.Seats,report,m.Host,m.Wire.Send,m.Wire.Receive);
            if((flags&TeamFrames.Audit)!=0 && (frame<=1200 || frame%6000==0))
                CaptainDuelPlugin.DuelLog.LogInfo("Steam Captain verified frame "+frame+", clock "+report.Clock+", battlefield "+report.Hash.ToString("X8"));
        } catch(Exception e) {Fail(e,m);}
    }
    private static void Fail(Exception e,Match m)
    {
        if(session!=m) return;
        failure=e.Message; Active=false; m.Wire.Closed=true;
        CaptainDuelPlugin.DuelLog.LogError(e);
    }
    internal static void Close()
    {
        var m=session; session=null; Active=false; startRequested=false;
        if(m!=null) m.Wire.Closed=true;
    }
    internal static void Abort(Exception error)
    {
        failure=error.Message;
        Active=false;
        CaptainDuelPlugin.DuelLog.LogError(error);
    }
}

[HarmonyPatch(typeof(Platform_Multiplayer),"HostStartGame")]
internal static class SteamCaptainReady { static bool Prefix(Platform_Multiplayer __instance) {return SteamCaptain.HostReady(__instance);} }
[HarmonyPatch(typeof(Platform_Multiplayer),"StartGame")]
internal static class SteamCaptainSetup
{
    static bool Prefix(Platform_Multiplayer __instance,FileHeader map,int coopTrailID)
    {
        try {SteamCaptain.Configure(__instance,map,coopTrailID);return true;}
        catch(Exception e) {SteamCaptain.Abort(e);return false;}
    }
}
[HarmonyPatch(typeof(Director),"startSimThread")]
internal static class SteamCaptainStart {static bool Prefix() {return SteamCaptain.AllowStart();}}
[HarmonyPatch(typeof(E),"StartMultiplayerGameSynced")]
internal static class SteamCaptainSynced {static void Postfix() {SteamCaptain.Arm();}}
[HarmonyPatch(typeof(Platform_Multiplayer),"SendChores")]
internal static class SteamCaptainSend {static bool Prefix() {return !SteamCaptain.Configured;}}
