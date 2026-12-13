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
    // Peers must agree on the Frontier-only picker and roster rules.
    internal const string Version=CaptainRelease.FileVersion, Capability="frontier_lords_v2", MatchKey="frontier_match_v2";
#if LIVE_CONTROLLERS
    private const string ControllerManifestKey="frontier_live_manifest_v1";
#endif
    internal static bool Configured {get {return session!=null;}}
    internal static string Mode {get {var m=session; return m==null ? "Steam match" : m.Mode;}}
    internal static volatile bool Active;
    internal static string RecordingMatchId {get;private set;}
    private static volatile Match session;
    private static volatile string failure;
    private static ulong announced;
    private static string Profile {get {return Version+(CaptainDuelPlugin.MarshalInstalled?"M":"")+(CaptainDuelPlugin.CaptainInstalled?"C":"");}}
    private static bool Supports(string profile,bool marshal,bool captain)
    {
        if(profile!=Version+"M" && profile!=Version+"C" && profile!=Version+"MC") return false;
        return (!marshal || profile.Contains("M")) && (!captain || profile.Contains("C"));
    }
    private static float nextPoll;
    private static byte flags;
    private static int frame;
    private static Battlefield board;
    private static bool startRequested;
    private sealed class Match
    {
        internal int Host,Local;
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
            Notice("Adaptive skirmish ended. "+why);
        }
        if(Time.realtimeSinceStartup<nextPoll || Platform_Multiplayer.Instance==null) return;
        nextPoll=Time.realtimeSinceStartup+0.5f;
        var mp=Platform_Multiplayer.Instance;
        var lobby=mp.GetActiveLobby();
        if(lobby==null) {announced=0; return;}
        if(!SteamManager.Initialized) return;
        if(lobby.identifier!=announced) {
            SteamMatchmaking.SetLobbyMemberData(lobby.id,Capability,Profile);
#if LIVE_CONTROLLERS
            string manifest=CaptainDuelPlugin.Registry.Manifest;
            if(manifest.Length!=0) SteamMatchmaking.SetLobbyMemberData(lobby.id,ControllerManifestKey,manifest);
#endif
            if(SteamMatchmaking.GetLobbyMemberData(lobby.id,SteamUser.GetSteamID(),Capability)==Profile
#if LIVE_CONTROLLERS
                && (manifest.Length==0 || SteamMatchmaking.GetLobbyMemberData(lobby.id,SteamUser.GetSteamID(),ControllerManifestKey)==manifest)
#endif
            )
                announced=lobby.identifier;
        }
    }
    internal static bool HostReady(Platform_Multiplayer mp)
    {
        var lobby=mp.GetActiveLobby();
        if(lobby==null || !lobby.isHost) return true;
        if(lobby.coopTrailGame) return true;
        SortedDictionary<int,string> selected;
        try { selected=PickerSeats.Select(lobby); }
        catch(InvalidDataException e) { Notice(e.Message); return false; }
        if(selected.Count==0) {
            // The same Steam lobby may be reused with a different set of lords.
            if(String.IsNullOrEmpty(SteamMatchmaking.GetLobbyData(lobby.id,MatchKey)) ||
                SteamMatchmaking.SetLobbyData(lobby.id,MatchKey,"off")) return true;
            Notice("Steam could not clear the previous Frontier roster. Start again."); return false;
        }
        foreach(var seat in selected.Keys) {
            var lord=lobby.GetLobbyMemberFromThis_PlayerID(seat);
            int team=lobby.getTeam(lord);
            if(lobby.gameTypeCoop=="1" && team!=0 &&
                lobby.members.Any(m=>!m.SkirmishMember && lobby.getTeam(m)==team)) {
                Notice("Choose an enemy AI seat for "+selected[seat]+" in Co-op.");
                return false;
            }
            if(!lobby.members.Any(m=>m!=lord && (team==0 || lobby.getTeam(m)!=team))) {
                Notice("Choose an opponent for "+selected[seat]+"."); return false;
            }
        }
        bool needsMarshal=CaptainDuelPlugin.MarshalInstalled && selected.ContainsValue(CaptainDuelPlugin.MarshalName);
        bool needsCaptain=selected.Values.Any(name=>!CaptainDuelPlugin.MarshalInstalled || name!=CaptainDuelPlugin.MarshalName);
        var missing=lobby.members.FirstOrDefault(m=>!m.SkirmishMember && !m.IsSelf() &&
            !Supports(SteamMatchmaking.GetLobbyMemberData(lobby.id,m.id,Capability),needsMarshal,needsCaptain));
        if(missing!=null) {Notice(missing.Name+" needs the matching adaptive lord package before starting.");return false;}
#if LIVE_CONTROLLERS
        var live=PickerSeats.Roster(lobby.getThisPlayerFromSteamID(SteamUser.GetSteamID().m_SteamID),selected).Live;
        if(live.Count!=0) {
            string issue=ControllerManifestMismatch(lobby);
            if(issue!=null) {Notice(issue);return false;}
        }
#endif
        var seats=selected.Select(pair=>{
            string row=pair.Key+","+lobby.getTeam(lobby.GetLobbyMemberFromThis_PlayerID(pair.Key))+","+
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(pair.Value));
#if LIVE_CONTROLLERS
            ControllerRegistry.Entry controller;
            if(live.TryGetValue(pair.Key,out controller)) row+=","+controller.Id+","+controller.Hash;
#endif
            return row;
        });
        string decision=SteamUser.GetSteamID().m_SteamID+"/"+Guid.NewGuid().ToString("N")+"/"+String.Join(";",seats);
        if(!SteamMatchmaking.SetLobbyData(lobby.id,MatchKey,decision)) {
            Notice("Steam could not publish the adaptive lord settings. Start again.");return false;
        }
        CaptainDuelPlugin.Notice="";
        return true;
    }
#if LIVE_CONTROLLERS
    private static string ControllerManifestMismatch(Platform_Multiplayer.MPLobby lobby)
    {
        string manifest=CaptainDuelPlugin.Registry.Manifest;
        if(manifest.Length==0) return "[controller-incompatible] Fix the local controller allowlist before starting.";
        foreach(var member in lobby.members.Where(m=>!m.SkirmishMember)) {
            string theirs=SteamMatchmaking.GetLobbyMemberData(lobby.id,member.id,ControllerManifestKey);
            if(String.IsNullOrEmpty(theirs)) return "[controller-unavailable] "+member.Name+" needs the matching locally enabled controller manifest.";
            if(theirs!=manifest) return "[controller-incompatible] "+member.Name+" has a different locally enabled controller manifest.";
        }
        return null;
    }
#endif
    internal static void Configure(Platform_Multiplayer mp,FileHeader map,int coopTrailID,E.MultiplayerSetupData settings)
    {
        CaptainDuelPlugin.Stop();
        var lobby=mp.GetActiveLobby();
        if(lobby==null || map==null || coopTrailID!=0) return;
        var snapshot=SteamLobby.Capture(lobby);
        // HostReady publishes the roster. Guests use those seats, even when their
        // custom-lord UI data has not finished loading.
        string decision=SteamMatchmaking.GetLobbyData(lobby.id,MatchKey);
        if(decision=="off") return;
        if(String.IsNullOrEmpty(decision)) {
            var owner=SteamMatchmaking.GetLobbyOwner(lobby.id);
            if(!Supports(SteamMatchmaking.GetLobbyMemberData(lobby.id,owner,Capability),false,false) ||
                PickerSeats.Select(lobby).Count==0) return;
            throw new InvalidDataException("Steam has not received the host's Frontier roster yet. Start the match again.");
        }
        ulong hostId;
        Guid id;
        string[] fields=decision.Split(new[]{'/'},3);
        if(fields.Length!=3 || !ulong.TryParse(fields[0],out hostId) ||
            hostId!=SteamMatchmaking.GetLobbyOwner(lobby.id).m_SteamID || !Guid.TryParseExact(fields[1],"N",out id))
            throw new InvalidDataException("Invalid adaptive lord match settings.");
        RecordingMatchId=id.ToString("N");
        var selected=new SortedDictionary<int,string>();
#if LIVE_CONTROLLERS
        var live=new Dictionary<int,ControllerRegistry.Entry>();
#endif
        foreach(var entry in fields[2].Split(';')) {
            var parts=entry.Split(',');
            int seat,team;
            if((parts.Length!=3
#if LIVE_CONTROLLERS
                && parts.Length!=5
#endif
                ) || !int.TryParse(parts[0],out seat) || !int.TryParse(parts[1],out team) ||
                !snapshot.Members.Any(m=>m.IsComputer && m.Seat==seat && m.Team==team))
                throw new InvalidDataException("The AI seat assignments changed. Start the match again.");
            string name=System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
#if LIVE_CONTROLLERS
            if(parts.Length==5) {
                var controller=CaptainDuelPlugin.Registry.Require(parts[3],parts[4]);
                var member=lobby.GetLobbyMemberFromThis_PlayerID(seat);
                if(name!=controller.Name || !SteamLobby.Member.HasCustomProfile(lobby,member,seat) ||
                    !SteamLobby.Member.MatchesCustomLord(lobby,member,seat,controller.Name))
                    throw ControllerRegistry.Incompatible(controller.Id,"native picker profile does not match the match seat");
                live.Add(seat,controller);
            } else
#endif
            if(!Crusader.Game.FrontierLords.Names.Contains(name)) throw new InvalidDataException("Unknown Frontier lord.");
            selected.Add(seat,name);
        }
#if LIVE_CONTROLLERS
        if(live.Count!=0) {
            string issue=ControllerManifestMismatch(lobby);
            if(issue!=null) throw new InvalidDataException(issue);
        }
#endif
        var members=snapshot.Members.Where(m=>m.IsSteamPeer).ToDictionary(m=>m.Seat,m=>m.Id);
        int host=snapshot.HostSeat, local=snapshot.LocalSeat;
        if(!members.ContainsKey(host) || !members.ContainsKey(local) || members.Keys.Any(k=>k<=0 || k>8) || selected.Keys.Any(members.ContainsKey))
            throw new InvalidDataException("Steam lobby seat assignments changed.");
        string mode=lobby.gameTypeCoop=="1" ? (settings.extreme_troops!=0 ? "Co-op Extreme" : "Co-op") : (settings.extreme_troops!=0 ? "Steam Extreme" : "Steam Skirmish");
        var target=new Match {Host=host,Local=local,Mode=mode,
            Seats=members.Keys.Concat(selected.Keys).OrderBy(x=>x).ToArray(),
            Wire=new SteamOrders(id,members,local,host)};
        CaptainDuelPlugin.Roster=PickerSeats.Roster(host,selected);
        CaptainDuelPlugin.HumanName=lobby.GetLobbyMemberFromThis_PlayerID(host).Name;
        CaptainDuelPlugin.MapTitle=map.display_filename;
        CaptainDuelPlugin.Starting=true;
        session=target;
        Notice("");
        CaptainDuelPlugin.DuelLog.LogInfo(mode+" adaptive lords on "+String.Join(",",selected.Keys)+", local human "+local+", map "+map.display_filename);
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
            if(m.Local==m.Host) LobbyFrames.Host(m.Host,m.Seats,CaptainDuelPlugin.Wires,report,flags,m.Wire.Send,m.Wire.Receive);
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
        var m=session; session=null; RecordingMatchId=null; Active=false; startRequested=false;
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


    internal static int CountForStart(Platform_Multiplayer.MPLobby lobby)
    {
        int count=lobby.CountAIPlayers();
        if(!lobby.isHost || lobby.coopTrailGame || count==0 || lobby.numLobbyMembers!=count+1)
            return count;
        return HasOneCaptain(lobby) ? count-1 : count;
    }

    private static bool HasOneCaptain(Platform_Multiplayer.MPLobby lobby)
    {
        try {return PickerSeats.Select(lobby).Count>0;}
        catch(InvalidDataException) {return false;}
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
