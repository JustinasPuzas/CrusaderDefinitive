using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Run the actual picker policy without loading Unity. These doubles provide
// only the menu state read by PickerSeats.Select and its roster builder.
internal static class CaptainDuelPlugin
{
    internal static ControllerRegistry Registry;
    internal static string LeaderName;
}

internal sealed class SkirmishRoster
{
    internal readonly Dictionary<int, ControllerRegistry.Entry> Live = new Dictionary<int, ControllerRegistry.Entry>();
    internal readonly Dictionary<int, string> Seats = new Dictionary<int, string>();
    internal SkirmishRoster(int human, int leader, string name) { Seats.Add(leader, name); }
    internal void AddController(int seat, string name) { Seats[seat] = name; }
}

internal static class Platform_Multiplayer
{
    internal sealed class MPLobby
    {
        internal readonly List<Member> members = new List<Member>();
        internal int getThisPlayerFromSteamID(ulong id) { return (int)id; }
        internal int getTeam(Member member) { return member.Team; }
    }

    internal sealed class Member
    {
        internal readonly Id id = new Id();
        internal bool SkirmishMember = true, SkirmishHumanMember, CustomProfile;
        internal int Team;
        internal string customLordName;
    }

    internal sealed class Id { internal ulong m_SteamID; }
}

namespace CrusaderDE
{
    internal sealed class FRONT_Multiplayer
    {
        internal readonly Aiv[] AIVs = new Aiv[8];
    }

    internal sealed class Aiv { internal bool builtInLord; internal string lordName; }
}

namespace Crusader.Online
{
    internal static class SteamLobby
    {
        internal static class Member
        {
            internal static bool MatchesCustomLord(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.Member member,
                int seat, string name) { return member.customLordName == name; }
            internal static bool HasCustomProfile(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.Member member,
                int seat) { return member.CustomProfile; }
        }
    }
}

internal static class PickerPolicyProbe
{
    private const string RushKeeper = "The Rush Keeper";

    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    private static int Main(string[] args)
    {
        var reserved = Crusader.Game.FrontierLords.Names;
        var lobby = new Platform_Multiplayer.MPLobby();
        var human = new Platform_Multiplayer.Member { SkirmishHumanMember = true, Team = 1 };
        var cpu = new Platform_Multiplayer.Member { Team = 2, customLordName = RushKeeper };
        human.id.m_SteamID = 1;
        cpu.id.m_SteamID = 2;
        lobby.members.Add(human);
        lobby.members.Add(cpu);
        var panel = new CrusaderDE.FRONT_Multiplayer();
        var aiv = new CrusaderDE.Aiv { lordName = RushKeeper };
        panel.AIVs[1] = aiv;
        string helper = args[0], config = ControllerRegistry.DirectoryFor(helper);
        Directory.CreateDirectory(config);
        string allowlist = Path.Combine(config, "enabled.tsv");
        File.Copy(args[1], Path.Combine(config, "sample.rush-keeper.dll"));
        CaptainDuelPlugin.Registry = ControllerRegistry.Read(helper, reserved);
        Check(PickerSeats.Select(lobby, panel).Count == 0, "Imported profile with no descriptor claimed seat 2.");
        File.Copy(args[2], allowlist);
        CaptainDuelPlugin.Registry = ControllerRegistry.Read(helper, reserved);
        var selected = PickerSeats.Select(lobby, panel);
        Check(selected.Count == 1 && selected[2] == RushKeeper, "Registered menu lord was not selected on seat 2.");
        var roster = PickerSeats.Roster(1, selected);
        Check(roster.Live[2].Id == "sample.rush-keeper", "Picker roster lost the controller identity.");
        File.Copy(args[3], allowlist, true);
        CaptainDuelPlugin.Registry = ControllerRegistry.Read(helper, reserved);
        bool rejected = false;
        try { PickerSeats.Select(lobby, panel); }
        catch (InvalidDataException e) { rejected = e.Message.StartsWith("[controller-incompatible]"); }
        Check(rejected, "A stale descriptor was not rejected by the picker.");

        aiv.builtInLord = true;
        aiv.lordName = "The Rat";
        cpu.CustomProfile = true;
        Check(PickerSeats.Select(lobby, panel).Count == 0, "Stale lobby metadata captured a built-in seat.");
        aiv.builtInLord = false;
        aiv.lordName = cpu.customLordName = "The Copper Rider";
        selected = PickerSeats.Select(lobby, panel);
        Check(selected[2] == "The Copper Rider" && PickerSeats.Roster(1, selected).Live.Count == 0,
            "The existing Frontier binding was changed.");
        string secondBundled = reserved.Contains("The Red Jackal") ? "The Red Jackal" : "The Bellfounder";
        aiv.lordName = cpu.customLordName = secondBundled;
        selected = PickerSeats.Select(lobby, panel);
        Check(selected[2] == secondBundled && PickerSeats.Roster(1, selected).Live.Count == 0,
            "The existing bundled Frontier/Vanguard binding was changed.");
        Console.WriteLine("PASS actual PickerSeats policy: registered seat 2, stale hash rejected, unregistered import and built-in fall through, Frontier and Vanguard retain bundled routing.");
        return 0;
    }
}
