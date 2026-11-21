using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using CrusaderDE;

// Exercise the built plugin against the actual managed lobby types, without
// opening Unity or invoking native simulation.
internal static class ManagedPickerIdentityProbe
{
    private const string Rush = "The Rush Keeper";
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string file = new AssemblyName(request.Name).Name + ".dll";
            foreach (string folder in new[]{ args[0], args[1] }) {
                string path = Path.Combine(folder, file);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try { Run(args); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string[] args)
    {
        var plugin = Assembly.LoadFrom(args[2]);
        var registry = plugin.GetType("ControllerRegistry", true);
        var lookup = registry.GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Static);
        string helper = Path.Combine(Path.GetDirectoryName(args[2]), "CaptainPeer.exe");
        var host = plugin.GetType("CaptainDuelPlugin", true);
        host.GetField("Registry", BindingFlags.NonPublic | BindingFlags.Static)
            .SetValue(null, lookup.Invoke(null, new object[]{ helper, new string[0] }));
        var select = plugin.GetType("PickerSeats", true)
            .GetMethod("Select", BindingFlags.NonPublic | BindingFlags.Static);
        var lobby = new Platform_Multiplayer.MPLobby();
        var human = new Platform_Multiplayer.MPLobbyMember();
        human.SetSkirmishPlayer(101UL);
        human.SkirmishHumanMember = true;
        var cpu = new Platform_Multiplayer.MPLobbyMember();
        cpu.SetCustmSkirmishPlayer(Rush, 241UL);
        lobby.members.Add(human);
        lobby.members.Add(cpu);
        var mapping = (ulong[])lobby.GetType().GetField("this_player_to_SteamID_mapping", Fields).GetValue(lobby);
        mapping[0] = 101; mapping[1] = 241;
        lobby.setTeam(human, 1);
        lobby.setTeam(cpu, 2);
        var panel = (FRONT_Multiplayer)FormatterServices.GetUninitializedObject(typeof(FRONT_Multiplayer));
        var aivs = new FRONT_Multiplayer.MPAIVInfo[8];
        var visible = new FRONT_Multiplayer.MPAIVInfo { lordName = Rush, builtInLord = false };
        aivs[1] = visible;
        typeof(FRONT_Multiplayer).GetField("AIVs", Fields).SetValue(panel, aivs);

        Check("matching seat and lord", "2=" + Rush, select, lobby, panel, true);
        cpu.customLordName = "Unregistered profile";
        Check("visible Rush Keeper, different lobby member name", "rejected", select, lobby, panel, args.Length == 3);
        cpu.customLordName = "The Copper Rider";
        Check("visible Rush Keeper, stale bundled controller name", "rejected", select, lobby, panel, args.Length == 3);
        cpu.customLordName = Rush;
        visible.lordName = "The Rat"; visible.builtInLord = true;
        Check("built-in Rat, stale Rush Keeper name", "native", select, lobby, panel, true);
        aivs[1] = null;
        Check("missing visible slot despite stale lobby data", "native", select, lobby, panel, true);
        visible.lordName = Rush; visible.builtInLord = false;
        aivs[0] = visible;
        cpu.SetCustmSkirmishPlayer(Rush, 101UL);
        lobby.setTeam(cpu, 0);
        Check("CPU role aliases human-mapped seat", "rejected", select, lobby, panel, args.Length == 3);
        if (args.Length == 3) Console.WriteLine("PASS built picker policy with original managed menu and lobby types.");
    }

    private static void Check(string label, string expected, MethodInfo select, object lobby, object panel, bool enforce)
    {
        string actual;
        try {
            var selected = (SortedDictionary<int,string>)select.Invoke(null, new[]{ lobby, panel });
            actual = selected.Count == 0 ? "native" : String.Join(",", System.Linq.Enumerable.Select(selected, pair => pair.Key+"="+pair.Value));
        }
        catch (TargetInvocationException ex) {
            if (!(ex.InnerException is InvalidDataException)) throw;
            actual = "rejected";
            Console.WriteLine(ex.InnerException.Message);
        }
        Console.WriteLine(label + " -> " + actual);
        if (enforce && actual != expected) throw new InvalidDataException("Expected "+expected+" for "+label+".");
    }
}
