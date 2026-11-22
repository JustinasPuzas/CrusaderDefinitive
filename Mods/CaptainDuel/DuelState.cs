internal static class DuelState
{
    // Compare shared engine state in native slot order, omitting each player's UI.
    internal static uint Fingerprint(Battlefield board,int clock=-1)
    {
        uint hash=2166136261;
        var buildings=board.Buildings();
        foreach(var b in buildings) {
            hash=Mix(hash,b.Id); hash=Mix(hash,b.Owner); hash=Mix(hash,b.Type);
            hash=Mix(hash,b.X); hash=Mix(hash,b.Y); hash=Mix(hash,b.Health);
        }
        var units=board.Army();
        foreach(var u in units) {
            hash=Mix(hash,u.Id); hash=Mix(hash,u.Owner); hash=Mix(hash,u.Type);
            hash=Mix(hash,u.X); hash=Mix(hash,u.Y);
        }
        TraceAudit(buildings,units,clock,hash);
        return hash;
    }

    private static int traceSequence;
    // Diagnostic fixtures opt in. These are the exact immutable copies hashed above.
    private static void TraceAudit(System.Collections.Generic.IEnumerable<Building> buildings,
                                   System.Collections.Generic.IEnumerable<Soldier> units,int clock,uint hash)
    {
        string folder=System.Environment.GetEnvironmentVariable("FRONTIER_AUDIT_TRACE_DIR");
        if(System.String.IsNullOrWhiteSpace(folder) || clock<23000 || clock>26000)return;
        try {
            System.IO.Directory.CreateDirectory(folder);
            int sequence=System.Threading.Interlocked.Increment(ref traceSequence);
            var text=new System.Text.StringBuilder();
            text.AppendLine("nativeClock="+clock+", fingerprint="+hash.ToString("X8")+", audit="+sequence);
            foreach(var b in buildings)
                text.AppendLine("B,"+b.Id+","+b.Owner+","+b.Type+","+b.X+","+b.Y+","+b.Health);
            foreach(var u in units)
                text.AppendLine("U,"+u.Id+","+u.Owner+","+u.Type+","+u.X+","+u.Y);
            string file=System.Diagnostics.Process.GetCurrentProcess().Id+"-"+sequence+"-"+clock+".txt";
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder,file),text.ToString());
        } catch(System.Exception error) {
            System.Console.Error.WriteLine("Integrity audit trace unavailable: "+error.Message);
        }
    }
    private static uint Mix(uint hash,int value) { return unchecked((hash^(uint)value)*16777619); }
}
