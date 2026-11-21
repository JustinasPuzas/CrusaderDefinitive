using System;
using System.Collections.Generic;
using System.IO;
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
            bool local=!ReferenceEquals(panel,null);
            var aiv=local && panel.AIVs!=null && seat<=panel.AIVs.Length ? panel.AIVs[seat-1] : null;
            if(local && (aiv==null || aiv.builtInLord)) continue;
            foreach(string lord in pickerNames) {
                if(local) {
                    if(!String.Equals(aiv.lordName,lord,StringComparison.OrdinalIgnoreCase)) continue;
                    if(!String.Equals(member.customLordName,lord,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The local chooser and lobby disagree for AI seat "+seat+". Select the lord again.");
                } else if(!SteamLobby.Member.MatchesCustomLord(lobby,member,seat,lord)) continue;
#if LIVE_CONTROLLERS
                if(!Crusader.Game.FrontierLords.Names.Contains(lord)) {
                    if(!local && !SteamLobby.Member.HasCustomProfile(lobby,member,seat)) continue;
                    CaptainDuelPlugin.Registry.ForProfile(lord);
                }
#endif
                if(local && lobby.members.Count(m=>lobby.getThisPlayerFromSteamID(m.id.m_SteamID)==seat)!=1)
                    throw new InvalidDataException("AI seat "+seat+" is assigned to more than one lobby member. Select the lord again.");
                if(team>0 && humans.Any(h=>lobby.getTeam(h)==team))
                    throw new InvalidDataException("Place "+lord+" on an enemy team to start this match.");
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
