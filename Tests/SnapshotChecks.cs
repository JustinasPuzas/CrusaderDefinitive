using System;
using System.IO;
using System.Web.Script.Serialization;

// Managed contract checks only. No engine initialization or native save calls.
internal static class SnapshotChecks
{
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid restored state accepted.");
    }

    private static void Main(string[] args)
    {
        var json = new JavaScriptSerializer();
        var state = new Snapshot.State {
            tick = 525650, clock = 525651, mapSize = 800,
            keeps = new[] { new Building { Id = 3, Owner = 1, Type = 41, X = 654, Y = 448, Serial = 7331379 } },
            units = new[] { new Soldier { Id = 100, Owner = 2, Type = 55, X = 419, Y = 133, Serial = 7331945 } }
        };
        if (args.Length != 0) state = json.Deserialize<Snapshot.State>(File.ReadAllText(args[0]));
        var restored = json.Deserialize<Snapshot.State>(json.Serialize(state));
        var units = restored.units;
        var keeps = restored.keeps;
        int clock = state.clock + 1;
        units[0].X++;
        state.CheckLoaded(keeps, units);
        // A missing soldier is invalid at load. A casualty between load and the
        // first HUD read must not invalidate an already verified world.
        restored.units = new Soldier[0];
        state.CheckFirstClock(clock);
        Reject(() => state.CheckLoaded(keeps, restored.units));
        Reject(() => state.CheckFirstClock(clock + 3));
        Reject(() => state.CheckFirstClock(clock - 2));
        units[0].Serial++;
        Reject(() => state.CheckLoaded(keeps, units));
        units[0].Serial--;
        units[0].Y += 3;
        Reject(() => state.CheckLoaded(keeps, units));
        units[0].Y -= 3;
        keeps[0].Owner++;
        Reject(() => state.CheckLoaded(keeps, units));
        Console.WriteLine("Restoration checks passed for {0} unit(s) and {1} keep(s).", units.Length, keeps.Length);
    }
}
