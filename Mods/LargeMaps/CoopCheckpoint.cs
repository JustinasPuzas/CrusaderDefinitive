using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Crusader.Game;

// The multiplayer controller keeps transient network queues outside a native save.
// Replaying human inputs restores these queues and each local human seat together.
internal sealed class CoopCheckpoint
{
    private readonly List<string> commands=new List<string>();
    internal string Id="";
    internal int EndFrame;
    internal uint ExpectedState;
    private int next;
    private bool replaying;
    private const int Version=1;
    private const int MaxMap=128*1024*1024;

    internal void Record(int frame,string kind,int[] args)
    {
        if(!replaying) commands.Add(frame+" "+kind+" "+string.Join(" ",args));
    }
    internal void Write(string path,string map,string id,int frame,uint state)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N");
        try {
            using(var file=File.Create(temp)) using(var w=new BinaryWriter(file)) {
                w.Write(Version); w.Write(id); w.Write(frame); w.Write(state);
                using(var source=File.OpenRead(map)) { w.Write(checked((int)source.Length)); source.CopyTo(file); }
                w.Write(commands.Count);
                foreach(string line in commands) w.Write(line);
            }
            if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
        } finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    internal static CoopCheckpoint Read(string path,string map)
    {
        var log=new CoopCheckpoint();
        using(var file=File.OpenRead(path)) using(var r=new BinaryReader(file)) {
            if(r.ReadInt32()!=Version) throw new IOException("Unsupported co-op checkpoint version.");
            log.Id=r.ReadString(); log.EndFrame=r.ReadInt32(); log.ExpectedState=r.ReadUInt32();
            int length=r.ReadInt32();
            if(log.Id.Length!=64 || log.EndFrame<110 || length<1 || length>MaxMap) throw new IOException("Invalid co-op checkpoint.");
            byte[] bytes=r.ReadBytes(length);
            if(bytes.Length!=length) throw new EndOfStreamException();
            File.WriteAllBytes(map,bytes);
            int count=r.ReadInt32();
            if(count<0 || count>file.Length-file.Position) throw new IOException("Invalid co-op command history.");
            for(int i=0;i<count;i++) log.commands.Add(r.ReadString());
            if(file.Position!=file.Length) throw new IOException("Invalid end of checkpoint.");
        }
        return log;
    }
    internal void Replay(WideMatchProbe game,WideCoop link)
    {
        if(EndFrame==0) return;
        Console.WriteLine("Restoring co-op match to frame "+EndFrame+"…");
        replaying=true;
        try {
            while(link.Frame<EndFrame) {
                if(next>=commands.Count) { game.Advance(); continue; }
                var fields=commands[next].Split(' ');
                int frame=int.Parse(fields[0],CultureInfo.InvariantCulture);
                if(frame>link.Frame) { game.Advance(); continue; }
                if(frame!=link.Frame) throw new IOException("Unexpected co-op command frame.");
                int[] args=fields.Skip(2).Select(v=>int.Parse(v,CultureInfo.InvariantCulture)).ToArray();
                next++;
                switch(fields[1]) {
                    case "move": game.GroundOrder(args.Skip(2).ToArray(),args[0],args[1]); break;
                    case "build":
                        game.Build(BuildOption.Catalog.Single(b=>(int)b.Mapper==args[0]),args[1],args[2]); break;
                    case "recruit": game.RecruitArcher(); break;
                    default: throw new IOException("Unknown co-op command in checkpoint.");
                }
            }
            if(next!=commands.Count || link.Frame!=EndFrame || WideCoop.Fingerprint()!=ExpectedState)
                throw new IOException("The co-op checkpoint could not reproduce the saved battlefield.");
        } finally { replaying=false; }
    }
}
