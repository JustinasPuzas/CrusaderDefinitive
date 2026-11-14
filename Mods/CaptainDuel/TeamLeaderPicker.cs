using System;
using System.Collections.Generic;
using System.Linq;
using CrusaderDE;
using Steamworks;
using UnityEngine;

// Host opt-in for a single controller seat in an otherwise native lord team.
internal static class TeamLeaderPicker
{
    private const string LobbyKey = "allied_lord_leader_v16";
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

    private static List<Platform_Multiplayer.MPLobbyMember> Options(Platform_Multiplayer.MPLobby lobby)
    {
        return lobby.members.Where(m => Cpu(m) && lobby.getThisPlayerFromSteamID(m.id.m_SteamID) >= 1 && lobby.getTeam(m) > 0 &&
            lobby.members.Any(a => a != m && Cpu(a) && lobby.getTeam(a) == lobby.getTeam(m)) &&
            lobby.members.Any(a => lobby.getTeam(a) != lobby.getTeam(m)) &&
            (lobby.gameTypeCoop != "1" || !lobby.members.Any(a => !Cpu(a) && lobby.getTeam(a) == lobby.getTeam(m))))
            .OrderBy(m => lobby.getThisPlayerFromSteamID(m.id.m_SteamID)).ToList();
    }

    private static string Token(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, FRONT_Multiplayer panel)
    {
        return lobby.getThisPlayerFromSteamID(member.id.m_SteamID) + "/" + lobby.getTeam(member) + "/" + Name(lobby,member,panel);
    }

    internal static void InputLobby(FRONT_Multiplayer panel)
    {
        var lobby = panel.currentLobby;
        if (lobby == null || !panel.panelActive || panel.trailMakerMode || lobby.coopTrailGame ||
            !Application.isFocused || !Input.GetKeyDown(KeyCode.F7)) return;
        bool local = FRONT_Multiplayer.skirmishGame && !FRONT_Multiplayer.coopGame;
        if (!local && (!lobby.isHost || !SteamManager.Initialized)) return;
        if (!ReferenceEquals(lastLobby,lobby)) { lastLobby=lobby; localChoice=""; }
        var choices = Options(lobby);
        var infoPanel = local ? panel : null;
        if (lobby.members.Any(m => Cpu(m) && (String.Equals(Name(lobby,m,infoPanel),CaptainDuelPlugin.Marker,StringComparison.OrdinalIgnoreCase)
            || Crusader.Online.SteamLobby.Member.MatchesCustomLord(lobby,m,lobby.getThisPlayerFromSteamID(m.id.m_SteamID),CaptainDuelPlugin.Marker)))) {
            Show("The Captain is already leading his team."); return;
        }
        string current = local ? localChoice : SteamMatchmaking.GetLobbyData(lobby.id,LobbyKey);
        int index = choices.FindIndex(m => Token(lobby,m,infoPanel) == current) + 1;
        var next = index < choices.Count ? choices[index] : null;
        string choice = next == null ? "" : Token(lobby,next,infoPanel);
        if (local) localChoice=choice;
        else if (!SteamMatchmaking.SetLobbyData(lobby.id,LobbyKey,choice.Length==0 ? "off" : choice)) {
            Show("Steam could not save the team leader. Press F7 to try again."); return;
        }
        Show(next == null ? (choices.Count == 0 ? "Put at least two CPU lords on the same team, then press F7." : "Team leader off. All lords use native AI.")
            : "Team leader: " + Name(lobby,next,infoPanel) + " (slot " + lobby.getThisPlayerFromSteamID(next.id.m_SteamID)
            + "). This lord uses the Captain controller. F7 cycles.");
    }

    internal static Platform_Multiplayer.MPLobbyMember Selected(Platform_Multiplayer.MPLobby lobby, FRONT_Multiplayer localPanel = null)
    {
        if (lobby.coopTrailGame) return null;
        string choice;
        if (!ReferenceEquals(localPanel,null)) choice = ReferenceEquals(lastLobby,lobby) ? localChoice : "";
        else choice = SteamManager.Initialized ? SteamMatchmaking.GetLobbyData(lobby.id,LobbyKey) : "";
        if (String.IsNullOrEmpty(choice) || choice == "off") return null;
        return Options(lobby).FirstOrDefault(m => Token(lobby,m,localPanel) == choice);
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
