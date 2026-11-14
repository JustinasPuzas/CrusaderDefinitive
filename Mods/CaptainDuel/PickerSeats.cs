using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Online;
using CrusaderDE;

internal static class PickerSeats
{
    internal static SortedDictionary<int,string> Select(Platform_Multiplayer.MPLobby lobby, FRONT_Multiplayer panel=null)
    {
        var selected=new SortedDictionary<int,string>();
        int captains=0;
        foreach(var member in lobby.members.Where(m=>m.SkirmishMember && !m.SkirmishHumanMember)) {
            int seat=lobby.getThisPlayerFromSteamID(member.id.m_SteamID);
            if(seat<1 || seat>8) continue;
            Func<string,bool> isLord=name=>SteamLobby.Member.MatchesCustomLord(lobby,member,seat,name) ||
                (!ReferenceEquals(panel,null) && panel.AIVs!=null && seat<=panel.AIVs.Length && panel.AIVs[seat-1]!=null &&
                 String.Equals(panel.AIVs[seat-1].lordName,name,StringComparison.OrdinalIgnoreCase));
            if(CaptainDuelPlugin.MarshalInstalled && isLord(CaptainDuelPlugin.MarshalName))
                selected.Add(seat,CaptainDuelPlugin.MarshalName);
            else if(CaptainDuelPlugin.CaptainInstalled && isLord(CaptainDuelPlugin.Marker)) {
                selected.Add(seat,"The Captain");
                captains++;
            }
        }
        if(captains>1) throw new System.IO.InvalidDataException("Choose one Captain for this match.");
        if(captains==0 && CaptainDuelPlugin.CaptainInstalled) {
            var elected=TeamLeaderPicker.Selected(lobby,panel);
            if(elected!=null) {
                int seat=lobby.getThisPlayerFromSteamID(elected.id.m_SteamID);
                if(!selected.ContainsKey(seat)) selected.Add(seat,TeamLeaderPicker.Display(lobby,elected,panel));
            }
        }
        return selected;
    }

    internal static SkirmishRoster Roster(int human,SortedDictionary<int,string> selected)
    {
        var first=selected.First();
        var roster=new SkirmishRoster(human,first.Key,first.Value);
        foreach(var controller in selected) roster.AddController(controller.Key,controller.Value);
        CaptainDuelPlugin.LeaderName=String.Join(" + ",selected.Values);
        return roster;
    }
}
