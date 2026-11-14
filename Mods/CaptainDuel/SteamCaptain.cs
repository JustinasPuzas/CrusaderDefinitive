using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection.Emit;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using CrusaderDE;
using Crusader.Online;
using E=EngineInterface;

// The regular lobby supplies the map, rules, teams, Steam identities and native
// readiness handshake. Only during a Captain match are simulation orders relayed
// separately: Steam otherwise attributes every host packet to the host's seat.
internal static class SteamCaptain
{
    internal const string Version="1.7.1.0", Capability="captain_player_v17", MatchKey="captain_match_v17";
    internal static bool Configured {get {return session!=null;}}
    internal static string Mode {get {var m=session; return m==null ? "Steam match" : m.Mode;}}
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
        internal string Mode;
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
    private static bool IsMarker(SteamLobby.Member member)
    {
        return !member.IsSteamPeer && member.Seat>=1 && member.Seat<=8 &&
            (String.Equals(member.CustomLord,CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase) ||
             String.Equals(member.EncodedCustomLord,CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase));
    }

    private static int[] Markers(SteamLobby snapshot,Platform_Multiplayer.MPLobby lobby)
    {
        var explicitSeats=snapshot.Members.Where(IsMarker).Select(member=>member.Seat).ToArray();
        if(explicitSeats.Length!=0) return explicitSeats;
        var elected=lobby.isHost ? TeamLeaderPicker.Selected(lobby) : null;
        return elected==null ? new int[0] : new[]{lobby.getThisPlayerFromSteamID(elected.id.m_SteamID)};
    }
    internal static bool HostReady(Platform_Multiplayer mp)
    {
        var lobby=mp.GetActiveLobby();
        if(lobby==null || !lobby.isHost) return true;
        var markers=Markers(SteamLobby.Capture(lobby),lobby);
        if(markers.Length==0) {
            // The same Steam lobby may be reused with a different set of lords.
            if(String.IsNullOrEmpty(SteamMatchmaking.GetLobbyData(lobby.id,MatchKey)) ||
                SteamMatchmaking.SetLobbyData(lobby.id,MatchKey,"off")) return true;
            Notice("Steam could not clear the previous team leader. Start again."); return false;
        }
        if(markers.Length!=1) {Notice("Choose one Captain for this match.");return false;}
        var captain=lobby.GetLobbyMemberFromThis_PlayerID(markers[0]);
        int team=lobby.getTeam(captain);
        if(!lobby.coopTrailGame && lobby.gameTypeCoop=="1" && team!=0 &&
            lobby.members.Any(m=>!m.SkirmishMember && lobby.getTeam(m)==team)) {
            Notice("In Co-op the Captain needs an enemy slot opposite both human players. Remove and re-add the Captain on the enemy side.");
            return false;
        }
        if(!lobby.members.Any(m=>m!=captain && (team==0 || lobby.getTeam(m)!=team))) {
            Notice("Choose an opposing team for at least one player or lord."); return false;
        }
        var missing=lobby.members.FirstOrDefault(m=>!m.SkirmishMember && !m.IsSelf() &&
            SteamMatchmaking.GetLobbyMemberData(lobby.id,m.id,Capability)!=Version);
        if(missing!=null) {Notice(missing.Name+" needs a compatible Captain Duel enabled before starting.");return false;}
        string decision=SteamUser.GetSteamID().m_SteamID + "/" + markers[0] + "/" + team + "/" + Guid.NewGuid().ToString("N");
        if(!SteamMatchmaking.SetLobbyData(lobby.id,MatchKey,decision)) {
            Notice("Steam could not publish the Captain match settings. Start again.");return false;
        }
        CaptainDuelPlugin.Notice="";
        return true;
    }
    internal static void Configure(Platform_Multiplayer mp,FileHeader map,int coopTrailID,E.MultiplayerSetupData settings)
    {
        CaptainDuelPlugin.Stop();
        var lobby=mp.GetActiveLobby();
        if(lobby==null || map==null || coopTrailID!=0) return;
        var snapshot=SteamLobby.Capture(lobby);
        // HostReady elects once. Guests follow the published seat, even when their
        // custom-lord UI data has not finished loading.
        string decision=SteamMatchmaking.GetLobbyData(lobby.id,MatchKey);
        if(decision=="off") return;
        if(String.IsNullOrEmpty(decision)) {
            var owner=SteamMatchmaking.GetLobbyOwner(lobby.id);
            if(SteamMatchmaking.GetLobbyMemberData(lobby.id,owner,Capability)!=Version ||
                (!snapshot.Members.Any(IsMarker) && TeamLeaderPicker.Selected(lobby)==null)) return;
            throw new InvalidDataException("Steam has not received the host's team leader yet. Start the match again.");
        }
        int captain,team;
        ulong hostId;
        Guid id;
        string[] fields=decision.Split('/');
        if(fields.Length!=4 || !ulong.TryParse(fields[0],out hostId) ||
            hostId!=SteamMatchmaking.GetLobbyOwner(lobby.id).m_SteamID || !int.TryParse(fields[1],out captain) ||
            !int.TryParse(fields[2],out team) || !Guid.TryParseExact(fields[3],"N",out id) ||
            !snapshot.Members.Any(m=>m.IsComputer && m.Seat==captain && m.Team==team))
            throw new InvalidDataException("The team leader's lobby seat changed. Start the match again.");
        var members=snapshot.Members.Where(m=>m.IsSteamPeer).ToDictionary(m=>m.Seat,m=>m.Id);
        int host=snapshot.HostSeat, local=snapshot.LocalSeat;
        if(!members.ContainsKey(host) || !members.ContainsKey(local) || members.Keys.Any(k=>k<=0 || k>8) || members.ContainsKey(captain))
            throw new InvalidDataException("Steam lobby seat assignments changed.");
        string mode=lobby.gameTypeCoop=="1" ? (settings.extreme_troops!=0 ? "Co-op Extreme" : "Co-op") : "Steam match";
        var target=new Match {Host=host,Local=local,Captain=captain,Mode=mode,
            Seats=members.Keys.Concat(new[]{captain}).OrderBy(x=>x).ToArray(),
            Wire=new SteamOrders(id,members,local,host)};
        var selected=snapshot.Members.Single(m=>m.Seat==captain);
        if(!IsMarker(selected))
            CaptainDuelPlugin.LeaderName=TeamLeaderPicker.Display(lobby,lobby.GetLobbyMemberFromThis_PlayerID(captain),null);
        CaptainDuelPlugin.Roster=new SkirmishRoster(host,captain,CaptainDuelPlugin.LeaderName);
        CaptainDuelPlugin.HumanName=lobby.GetLobbyMemberFromThis_PlayerID(host).Name;
        CaptainDuelPlugin.MapTitle=map.display_filename;
        CaptainDuelPlugin.Starting=true;
        session=target;
        Notice("");
        CaptainDuelPlugin.DuelLog.LogInfo(mode+" Captain selected on seat "+captain+", local human "+local+", map "+map.display_filename);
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

// The regular lobby's Play button rejects a lone Steam host when every other
// member occupies an AI slot. The Captain occupies one of those slots until
// the selected map starts. Account for that seat when starting and count human
// admission capacity when showing Invite. The other readiness checks stay native.
[HarmonyPatch(typeof(FRONT_Multiplayer),"Update")]
internal static class SteamCaptainLobbyPlay
{
    private static void Prefix(FRONT_Multiplayer __instance) { TeamLeaderPicker.InputLobby(__instance); }

    internal static int CountForStart(Platform_Multiplayer.MPLobby lobby)
    {
        int count=lobby.CountAIPlayers();
        if(!lobby.isHost || lobby.coopTrailGame || count==0 || lobby.numLobbyMembers!=count+1)
            return count;
        return HasOneCaptain(lobby) ? count-1 : count;
    }

    private static bool HasOneCaptain(Platform_Multiplayer.MPLobby lobby)
    {
        int captains=0;
        foreach(var member in lobby.members) {
            if(!member.SkirmishMember || member.SkirmishHumanMember) continue;
            int seat=lobby.getThisPlayerFromSteamID(member.id.m_SteamID);
            if(seat>=1 && seat<=8 && SteamLobby.Member.MatchesCustomLord(lobby,member,seat,CaptainDuelPlugin.Marker))
                captains++;
        }
        return captains==1 || captains==0 && TeamLeaderPicker.Selected(lobby)!=null;
    }

    internal static int InviteCapacity(Platform_Multiplayer.MPLobby lobby,FileHeader map)
    {
        int original=lobby.iMaxPlayers;
        if(!lobby.isHost || lobby.coopTrailGame || lobby.gameTypeCoop!="1" || map==null || !HasOneCaptain(lobby))
            return original;
        // Native Steam capacity counts humans and guarantees two seats in Co-op.
        // The Invite button compares against all rows, including the selected lords.
        int cpu=lobby.CountAIPlayers();
        return Math.Min(map.maxPlayers,cpu+Math.Max(2,original-cpu));
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var count=AccessTools.Method(typeof(Platform_Multiplayer.MPLobby),"CountAIPlayers");
        var forStart=AccessTools.Method(typeof(SteamCaptainLobbyPlay),"CountForStart");
        var invite=AccessTools.Field(typeof(FRONT_Multiplayer),"RefMultiplayerInvite");
        var map=AccessTools.Field(typeof(FRONT_Multiplayer),"selectedMPHeader");
        var maximum=AccessTools.PropertyGetter(typeof(Platform_Multiplayer.MPLobby),"iMaxPlayers");
        var forInvite=AccessTools.Method(typeof(SteamCaptainLobbyPlay),"InviteCapacity");
        bool inviteButton=false;
        foreach(var instruction in instructions) {
            if(instruction.LoadsField(invite)) inviteButton=true;
            if(inviteButton && instruction.Calls(maximum)) {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld,map);
                instruction.opcode=OpCodes.Call;
                instruction.operand=forInvite;
                inviteButton=false;
            } else if(instruction.Calls(count)) {
                instruction.opcode=OpCodes.Call;
                instruction.operand=forStart;
            }
            yield return instruction;
        }
    }
}

[HarmonyPatch(typeof(Platform_Multiplayer),"HostStartGame")]
internal static class SteamCaptainReady { static bool Prefix(Platform_Multiplayer __instance) {return SteamCaptain.HostReady(__instance);} }
[HarmonyPatch(typeof(Platform_Multiplayer),"StartGame")]
internal static class SteamCaptainSetup
{
    static bool Prefix(Platform_Multiplayer __instance,E.MultiplayerSetupData __0,FileHeader map,int coopTrailID)
    {
        try {SteamCaptain.Configure(__instance,map,coopTrailID,__0);return true;}
        catch(Exception e) {SteamCaptain.Abort(e);return false;}
    }
}
[HarmonyPatch(typeof(Director),"startSimThread")]
internal static class SteamCaptainStart {static bool Prefix() {return SteamCaptain.AllowStart();}}
[HarmonyPatch(typeof(E),"StartMultiplayerGameSynced")]
internal static class SteamCaptainSynced {static void Postfix() {SteamCaptain.Arm();}}
[HarmonyPatch(typeof(Platform_Multiplayer),"SendChores")]
internal static class SteamCaptainSend {static bool Prefix() {return !SteamCaptain.Configured;}}
