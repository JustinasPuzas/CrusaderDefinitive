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
        var humans=lobby.members.Where(m=>!m.SkirmishMember || m.SkirmishHumanMember).ToList();
        IEnumerable<string> pickerNames=Crusader.Game.FrontierLords.Names;
#if LIVE_CONTROLLERS
        pickerNames=pickerNames.Concat(CaptainDuelPlugin.Registry.PickerNames);
#endif
        foreach(var member in lobby.members.Where(m=>m.SkirmishMember && !m.SkirmishHumanMember)) {
            int seat=lobby.getThisPlayerFromSteamID(member.id.m_SteamID),team=lobby.getTeam(member);
            if(seat<1 || seat>8) continue;
            foreach(string lord in pickerNames) {
                bool local=!ReferenceEquals(panel,null) && panel.AIVs!=null && seat<=panel.AIVs.Length &&
                    panel.AIVs[seat-1]!=null && !panel.AIVs[seat-1].builtInLord &&
                    String.Equals(panel.AIVs[seat-1].lordName,lord,StringComparison.OrdinalIgnoreCase);
                if(!local && !SteamLobby.Member.MatchesCustomLord(lobby,member,seat,lord)) continue;
#if LIVE_CONTROLLERS
                if(!Crusader.Game.FrontierLords.Names.Contains(lord)) {
                    if(!local && (!ReferenceEquals(panel,null) && panel.AIVs!=null && seat<=panel.AIVs.Length &&
                        panel.AIVs[seat-1]!=null || !SteamLobby.Member.HasCustomProfile(lobby,member,seat))) continue;
                    CaptainDuelPlugin.Registry.ForProfile(lord);
                }
#endif
                if(team>0 && humans.Any(h=>lobby.getTeam(h)==team))
                    throw new System.IO.InvalidDataException("Place "+lord+" on an enemy team to start this match.");
                selected.Add(seat,lord);
                break;
            }
        }
        return selected;
    }

    internal static SkirmishRoster Roster(int human,SortedDictionary<int,string> selected)
    {
        var first=selected.First();
        var roster=new SkirmishRoster(human,first.Key,first.Value);
        foreach(var controller in selected) {
            roster.AddController(controller.Key,controller.Value);
#if LIVE_CONTROLLERS
            if(!Crusader.Game.FrontierLords.Names.Contains(controller.Value)) {
                var entry=CaptainDuelPlugin.Registry.ForProfile(controller.Value);
                if(entry!=null) roster.Live.Add(controller.Key,entry);
            }
#endif
        }
        CaptainDuelPlugin.LeaderName=String.Join(" + ",selected.Values);
        return roster;
    }
}
