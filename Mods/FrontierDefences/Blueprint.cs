using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// The castle editor stores offsets in a 100 by 100 grid. Keep each lord's
// economy and garrison orders in their original order inside its new curtain.
internal sealed class Blueprint
{
    internal sealed class Frame
    {
        internal int Tool;
        internal int[] Cells;
        internal bool Pause;
        internal Frame(int tool, params int[] cells) { Tool=tool; Cells=cells; }
    }
    internal readonly List<Frame> Frames=new List<Frame>();
    private int delay;
    private short[] misc;

    internal static Blueprint Read(short[] raw)
    {
        var castle=new Blueprint();
        int p=0;
        Func<int> next=delegate {
            if(p>=raw.Length) throw new InvalidDataException("Truncated castle plan.");
            return raw[p++];
        };
        castle.delay=next();
        int count=next();
        if(count<0 || count>50) throw new InvalidDataException("Invalid castle pauses.");
        var pauses=new HashSet<int>();
        for(int i=0;i<count;i++) pauses.Add(next());
        count=next();
        if(count<2 || count>10000) throw new InvalidDataException("Invalid castle frames.");
        for(int i=0;i<count;i++) {
            int tool=next(), n=tool<0?next():1;
            if(n<1 || n>10000) throw new InvalidDataException("Invalid castle stroke.");
            var cells=new int[n];
            for(int j=0;j<n;j++) {
                cells[j]=next();
                if(cells[j]<0 || cells[j]>=10000) throw new InvalidDataException("Invalid castle coordinate.");
            }
            castle.Frames.Add(new Frame(Math.Abs(tool),cells){Pause=pauses.Contains(i+2)});
        }
        castle.misc=raw.Skip(p).ToArray();
        if(castle.misc.Length<1 || castle.misc.Length!=1+3*castle.misc[0])
            throw new InvalidDataException("Invalid castle garrison.");
        return castle;
    }
    internal short[] Write(IEnumerable<Frame> frames)
    {
        var list=frames.ToList();
        var pauses=list.Select((f,i)=>f.Pause?i+2:0).Where(i=>i!=0).ToList();
        var raw=new List<int>{delay,pauses.Count};
        raw.AddRange(pauses);raw.Add(list.Count);
        foreach(var f in list) {
            raw.Add(f.Cells.Length==1?f.Tool:-f.Tool);
            if(f.Cells.Length!=1) raw.Add(f.Cells.Length);
            raw.AddRange(f.Cells);
        }
        return raw.Select(v=>checked((short)v)).Concat(misc).ToArray();
    }

    private static bool Fort(int t)
    {return t>=25 && t<=28 || t>=110 && t<=114 || t>=144 && t<=149 || t>=180 && t<=185;}
    internal short[] Wing(List<Frame> defenses)
    {
        var rim=defenses.SelectMany(f=>f.Cells).ToList();
        var economy=Frames.Skip(2).Where(f=>!Fort(f.Tool) && f.Cells.All(c=>rim.All(r=>
            Math.Max(Math.Abs(c%100-r%100),Math.Abs(c/100-r/100))>8)));
        return Write(Frames.Take(2).Concat(defenses).Concat(economy));
    }
}
