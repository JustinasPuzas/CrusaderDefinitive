using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal sealed class DefenceSeat
{
    internal int Id,Team,Lord,Subtype;
    internal bool Frontier;
    internal byte[] Config=new byte[0];
    internal short[] Layout=new short[0];
}
internal sealed class MatchPlan
{
    internal byte[] Setup;
    internal string Map;
    internal readonly List<DefenceSeat> Seats=new List<DefenceSeat>();
    internal void Write(string path)
    {
        using(var w=new BinaryWriter(File.Create(path))) {
            w.Write(Map);w.Write(Setup.Length);w.Write(Setup);w.Write(Seats.Count);
            foreach(var s in Seats) {
                w.Write(s.Id);w.Write(s.Team);w.Write(s.Lord);w.Write(s.Subtype);w.Write(s.Frontier);
                w.Write(s.Config.Length);w.Write(s.Config);WriteLayout(w,s.Layout);
            }
        }
    }
    internal static void WriteLayout(BinaryWriter w,short[] layout)
    {w.Write(layout.Length);foreach(short v in layout)w.Write(v);}
    internal static short[] ReadLayout(BinaryReader r)
    {
        int n=r.ReadInt32();if(n<0||n>1000000)throw new InvalidDataException("Invalid castle length.");
        var raw=new short[n];for(int i=0;i<n;i++)raw[i]=r.ReadInt16();return raw;
    }
    internal static MatchPlan Read(string path)
    {
        using(var r=new BinaryReader(File.OpenRead(path))) {
            var m=new MatchPlan{Map=r.ReadString(),Setup=r.ReadBytes(r.ReadInt32())};
            int n=r.ReadInt32();if(n<1||n>8)throw new InvalidDataException("Invalid roster.");
            for(int i=0;i<n;i++)m.Seats.Add(new DefenceSeat{Id=r.ReadInt32(),Team=r.ReadInt32(),Lord=r.ReadInt32(),
                Subtype=r.ReadInt32(),Frontier=r.ReadBoolean(),Config=r.ReadBytes(r.ReadInt32()),Layout=ReadLayout(r)});
            return m;
        }
    }
    internal static Dictionary<int,short[]> Results(string file)
    {
        var plans=new Dictionary<int,short[]>();
        using(var r=new BinaryReader(File.OpenRead(file))) {
            while(r.BaseStream.Position<r.BaseStream.Length) plans.Add(r.ReadInt32(),ReadLayout(r));
        }
        return plans;
    }
}
