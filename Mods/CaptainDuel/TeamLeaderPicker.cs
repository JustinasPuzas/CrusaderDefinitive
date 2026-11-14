using System;
using System.Collections.Generic;
using System.Linq;
using CrusaderDE;
using Steamworks;
using UnityEngine;

// Automatic team leadership with an optional host override for this lobby.
internal static class TeamLeaderPicker
{
    private const string LobbyKey = "allied_lord_leader_v16"; // Retain existing manual choices.
    private const string Automatic = "auto", Disabled = "off";
    private static Platform_Multiplayer.MPLobby lastLobby;
    private static string localChoice = "";

    private static string Name(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, FRONT_Multiplayer panel)
    {
        int seat = lobby.getThisPlayerFromSteamID(member.id.m_SteamID);
        if (!ReferenceEquals(panel,null) && panel.AIVs != null && seat >= 1 && seat <= panel.AIVs.Length &&
            panel.AIVs[seat-1] != null && !String.IsNullOrEmpty(panel.AIVs[seat-1].lordName))
            return panel.AIVs[seat-1].lordName;
        if (!String.IsNullOrEmpty(member.customLordName)) return member.customLordName;
        string encoded = Crusader.Online.SteamLobby.Member.EncodedLord(lobby,member,seat);
        return String.IsNullOrEmpty(encoded) ? member.Name : encoded;
    }

    private static bool Cpu(Platform_Multiplayer.MPLobbyMember m) { return m.SkirmishMember && !m.SkirmishHumanMember; }

    private static List<Platform_Multiplayer.MPLobbyMember> Options(Platform_Multiplayer.MPLobby lobby, FRONT_Multiplayer panel)
    {
        return lobby.members.Where(m => Cpu(m) && lobby.getThisPlayerFromSteamID(m.id.m_SteamID) >= 1 && lobby.getTeam(m) > 0 &&
            lobby.members.Any(a => a != m && Cpu(a) && lobby.getTeam(a) == lobby.getTeam(m)) &&
            lobby.members.Any(a => lobby.getTeam(a) != lobby.getTeam(m)) &&
            (lobby.gameTypeCoop != "1" || !lobby.members.Any(a => !Cpu(a) && lobby.getTeam(a) == lobby.getTeam(m))))
            .Where(m => !CaptainDuelPlugin.MarshalInstalled ||
                !String.Equals(Name(lobby,m,panel),CaptainDuelPlugin.MarshalName,StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => lobby.getThisPlayerFromSteamID(m.id.m_SteamID)).ToList();
    }

    private static string Token(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, FRONT_Multiplayer panel)
    {
        return lobby.getThisPlayerFromSteamID(member.id.m_SteamID) + "/" + lobby.getTeam(member) + "/" + Name(lobby,member,panel);
    }

    private static Platform_Multiplayer.MPLobbyMember AutoLeader(Platform_Multiplayer.MPLobby lobby,
        FRONT_Multiplayer panel, List<Platform_Multiplayer.MPLobbyMember> options)
    {
        var custom = options.Where(member => {
            int seat = lobby.getThisPlayerFromSteamID(member.id.m_SteamID);
            if (!ReferenceEquals(panel,null) && panel.AIVs != null && seat <= panel.AIVs.Length) {
                var info = panel.AIVs[seat-1];
                if (info != null) return !info.builtInLord && info.lordConfig != null;
            }
            return Crusader.Online.SteamLobby.Member.HasCustomProfile(lobby,member,seat);
        });
        // Options are in seat order. Stable grouping also resolves tied team sizes.
        var marshalTeams=CaptainDuelPlugin.MarshalInstalled
            ? lobby.members.Where(m=>Cpu(m) && String.Equals(Name(lobby,m,panel),CaptainDuelPlugin.MarshalName,StringComparison.OrdinalIgnoreCase))
                .Select(lobby.getTeam).ToList()
            : new List<int>();
        return custom.GroupBy(lobby.getTeam)
            .Select(team=>new {Leader=team.First(), Count=team.Count()+marshalTeams.Count(t=>t==team.Key)})
            .Where(team=>team.Count>=2).OrderByDescending(team=>team.Count).Select(team=>team.Leader).FirstOrDefault();
    }

    internal static void InputLobby(FRONT_Multiplayer panel)
    {
        var lobby = panel.currentLobby;
        if (lobby == null || !panel.panelActive || panel.trailMakerMode || lobby.coopTrailGame ||
            !Application.isFocused || !Input.GetKeyDown(KeyCode.F7)) return;
        bool local = FRONT_Multiplayer.skirmishGame && !FRONT_Multiplayer.coopGame;
        if (!local && (!lobby.isHost || !SteamManager.Initialized)) return;
        if (!ReferenceEquals(lastLobby,lobby)) { lastLobby=lobby; localChoice=""; }
        var infoPanel = local ? panel : null;
        var choices = Options(lobby,infoPanel);
        if (lobby.members.Any(m => Cpu(m) && (String.Equals(Name(lobby,m,infoPanel),CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase)
            || Crusader.Online.SteamLobby.Member.MatchesCustomLord(lobby,m,lobby.getThisPlayerFromSteamID(m.id.m_SteamID),CaptainDuelPlugin.Marker)))) {
            Show("The Captain is already leading his team."); return;
        }
        string current = local ? localChoice : SteamMatchmaking.GetLobbyData(lobby.id,LobbyKey);
        if (choices.Count == 0) { Show("Put two CPU lords on the same team to choose a leader."); return; }
        var automatic = AutoLeader(lobby,infoPanel,choices);
        int index;
        if (current == Disabled) index = -1; // Return to automatic after the off setting.
        else {
            int previous = choices.FindIndex(m => Token(lobby,m,infoPanel) == current);
            index = previous + 1;
        }
        var next = index >= 0 && index < choices.Count ? choices[index] : null;
        string choice = index < 0 ? Automatic : next == null ? Disabled : Token(lobby,next,infoPanel);
        if (local) localChoice=choice;
        else if (!SteamMatchmaking.SetLobbyData(lobby.id,LobbyKey,choice)) {
            Show("Steam could not save the team leader. Press F7 to try again."); return;
        }
        if (choice == Disabled) Show("Team leader off. F7 restores automatic selection.");
        else if (choice == Automatic) Show(automatic == null ? "Automatic leadership requires two allied custom lords."
            : "Automatic team leader: " + Name(lobby,automatic,infoPanel));
        else Show("Team leader: " + Name(lobby,next,infoPanel) + " (slot " + lobby.getThisPlayerFromSteamID(next.id.m_SteamID) + ").");
    }

    internal static Platform_Multiplayer.MPLobbyMember Selected(Platform_Multiplayer.MPLobby lobby, FRONT_Multiplayer localPanel = null)
    {
        if (lobby.coopTrailGame) return null;
        string choice;
        if (!ReferenceEquals(localPanel,null)) choice = ReferenceEquals(lastLobby,lobby) ? localChoice : "";
        else choice = SteamManager.Initialized ? SteamMatchmaking.GetLobbyData(lobby.id,LobbyKey) : "";
        if (choice == Disabled) return null;
        var options = Options(lobby,localPanel);
        var chosen = String.IsNullOrEmpty(choice) || choice == Automatic ? null
            : options.FirstOrDefault(m => Token(lobby,m,localPanel) == choice);
        return chosen ?? AutoLeader(lobby,localPanel,options);
    }

    internal static string Display(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember chosen, FRONT_Multiplayer panel)
    {
        string name=Name(lobby,chosen,panel);
        return String.IsNullOrWhiteSpace(name) || String.Equals(name,CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase)
            ? "The Captain" : name;
    }

    private static void Show(string text)
    {
        CaptainDuelPlugin.Notice=text;
        if (FatControler.instance != null && FatControler.instance.GetComponent<DuelOverlay>() == null)
            FatControler.instance.gameObject.AddComponent<DuelOverlay>();
    }
}
