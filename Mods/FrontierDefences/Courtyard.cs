using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

// Measure the castle editor's axes at the actual start. The engine can turn
// a castle to fit the map, even when two starts face the same opponent.
internal sealed class CastleFacing
{
    internal Building Keep;
    private int originX,originY,ax,ay,bx,by;
    internal const int Marker=3530;
    internal static CastleFacing Measure(Building keep,Func<int,int,E.LogicDebugInfo> read)
    {
        // Position of editor cell (30,35) relative to the live keep in each facing.
        int[,] samples={{-15,-13,0,1,1,0},{19,-15,-1,0,0,1},{21,19,0,-1,-1,0},{-13,21,1,0,0,-1}};
        CastleFacing found=null;
        for(int d=0;d<4;d++) {
            var f=new CastleFacing{Keep=keep, originX=keep.X+samples[d,0],originY=keep.Y+samples[d,1],
                ax=samples[d,2],ay=samples[d,3],bx=samples[d,4],by=samples[d,5]};
            if(!MarkerCells.All(p=>{int x,y;f.World(p,out x,out y);var t=read(x,y);
                return t.structure_layer==0 && TeamEnclosure.Wall(t) && t.wall_owner_layer+1==keep.Owner;})) continue;
            if(found!=null) return null;
            found=f;
        }
        return found;
    }
    internal static readonly int[] MarkerCells={Marker,Marker+1,Marker+2,Marker+100,Marker+200,Marker+300};
    internal void World(int cell,out int x,out int y)
    {
        int a=cell%100-30,b=cell/100-35;
        x=originX+a*ax+b*bx;y=originY+a*ay+b*by;
    }
    internal int Cell(int x,int y,bool gate)
    {
        int dx=x-originX,dy=y-originY;
        int a=30+dx*ax+dy*ay, b=35+dx*bx+dy*by;
        // Imported small gates cover five tiles. The frame points to a corner.
        if(gate){a-=2;b+=2;}
        return a<1||a>98||b<1||b>98?-1:b*100+a;
    }
    internal int GateTool(bool vertical){return (ax==0)==vertical ? 144 : 145;}
}

internal sealed class Courtyard
{
    internal readonly CastleFacing A,B;
    internal readonly Dictionary<int,List<Blueprint.Frame>> Wings=new Dictionary<int,List<Blueprint.Frame>>();
    internal int Left,Right,Top,Bottom;
    internal readonly List<int> Gates=new List<int>();
    internal readonly List<int> Rim=new List<int>();
    // Packing keys is independent of the native world stride.
    internal const int Stride=4096;
    internal static int Key(int x,int y){return y*Stride+x;}
    internal static int Distance(Building a,Building b){return Math.Max(Math.Abs(a.X-b.X),Math.Abs(a.Y-b.Y));}
    private Courtyard(CastleFacing a,CastleFacing b){A=a;B=b;}
    internal static void Save(string file,List<Courtyard> list)
    {
        using(var w=new BinaryWriter(File.Create(file)))foreach(var c in list) {
            foreach(int n in new[]{c.A.Keep.Owner,c.B.Keep.Owner,c.A.Keep.X,c.A.Keep.Y,c.B.Keep.X,c.B.Keep.Y,
                c.Left,c.Right,c.Top,c.Bottom,c.Gates[0],c.Gates[1],c.Rim.Count})w.Write(n);
            foreach(int p in c.Rim)w.Write(p);
        }
    }
    internal static IEnumerable<Courtyard> Load(string file,List<Building> keeps)
    {
        using(var r=new BinaryReader(File.OpenRead(file)))while(r.BaseStream.Position<r.BaseStream.Length) {
            int sa=r.ReadInt32(),sb=r.ReadInt32();
            var a=keeps.Single(k=>k.Owner==sa);var b=keeps.Single(k=>k.Owner==sb);
            int ax=r.ReadInt32(),ay=r.ReadInt32(),bx=r.ReadInt32(),by=r.ReadInt32();
            var c=new Courtyard(new CastleFacing{Keep=a},new CastleFacing{Keep=b}){
                Left=r.ReadInt32(),Right=r.ReadInt32(),Top=r.ReadInt32(),Bottom=r.ReadInt32()};
            c.Gates.Add(r.ReadInt32());c.Gates.Add(r.ReadInt32());
            int n=r.ReadInt32();for(int i=0;i<n;i++)c.Rim.Add(r.ReadInt32());
            if(a.X==ax && a.Y==ay && b.X==bx && b.Y==by)yield return c;
        }
    }
    private static bool Clear(E.LogicDebugInfo t)
    {return t.path_connection_layer>0 && t.structure_layer==0 && !TeamEnclosure.Wall(t) &&
        (t.logic_layer&(0x100000|0x200000|1|0x80|0x1000))==0 && t.town_stone_value==0 && t.town_iron==0;}
    internal static Courtyard Plan(CastleFacing a,CastleFacing b,List<Building> keeps,Func<int,int,E.LogicDebugInfo> read,int width)
    {
        if(Distance(a.Keep,b.Keep)>64)return null;
        // Try multiple margins. Tight starts often have a quarry or palms on just one side.
        foreach(int pad in new[]{26,24,28,22,30,20}) {
            var c=new Courtyard(a,b){Left=Math.Min(a.Keep.X,b.Keep.X)-pad,Right=Math.Max(a.Keep.X,b.Keep.X)+pad,
                Top=Math.Min(a.Keep.Y,b.Keep.Y)-pad,Bottom=Math.Max(a.Keep.Y,b.Keep.Y)+pad};
            if(c.Left<6||c.Top<6||c.Right>=width-6||c.Bottom>=width-6 ||
                keeps.Any(k=>k.Owner!=a.Keep.Owner && k.Owner!=b.Keep.Owner &&
                    k.X>=c.Left-6 && k.X<=c.Right+6 && k.Y>=c.Top-6 && k.Y<=c.Bottom+6))continue;
            if(c.Build(read))return c;
        }
        // A quarry on the west side need not push the east wall out too. Survey
        // each edge independently, then retest corners and both gate footprints.
        int west=Math.Min(a.Keep.X,b.Keep.X),east=Math.Max(a.Keep.X,b.Keep.X);
        int north=Math.Min(a.Keep.Y,b.Keep.Y),south=Math.Max(a.Keep.Y,b.Keep.Y);
        foreach(int initial in new[]{14,19,24}) {
            int l=west-initial,r=east+initial,t=north-initial,bottom=south+initial;
            for(int i=0;i<=36;i++){
                if(l<6||t<6||r>=width-6||bottom>=width-6||west-l>48||r-east>48||north-t>48||bottom-south>48)break;
                bool left=true,right=true,top=true,low=true;
                for(int y=t;y<=bottom;y++){left &= Edge(read(l,y));right &= Edge(read(r,y));}
                for(int x=l;x<=r;x++){top &= Edge(read(x,t));low &= Edge(read(x,bottom));}
                if(left && right && top && low){
                    if(!keeps.Any(k=>k.Owner!=a.Keep.Owner && k.Owner!=b.Keep.Owner && k.X>=l-6&&k.X<=r+6&&k.Y>=t-6&&k.Y<=bottom+6)){
                        var c=new Courtyard(a,b){Left=l,Right=r,Top=t,Bottom=bottom};
                        if(c.Build(read))return c;
                    }
                    break;
                }
                if(!left)l--;if(!right)r++;if(!top)t--;if(!low)bottom++;
            }
        }
        return null;
    }
    private static bool Edge(E.LogicDebugInfo t){return Clear(t)||TeamEnclosure.NaturalBarrier(t);}
    private CastleFacing Owner(int x,int y)
    {
        // Squared distance also separates the ends of a long side when the
        // Chebyshev distances would tie for much of that side.
        Func<Building,int> cost=k=>(k.X-x)*(k.X-x)+(k.Y-y)*(k.Y-y);
        return cost(A.Keep)<=cost(B.Keep)?A:B;
    }
    private bool Build(Func<int,int,E.LogicDebugInfo> read)
    {
        for(int x=Left;x<=Right;x++){Rim.Add(Key(x,Top));Rim.Add(Key(x,Bottom));}
        for(int y=Top+1;y<Bottom;y++){Rim.Add(Key(Left,y));Rim.Add(Key(Right,y));}
        if(Rim.Any(p=>!Clear(read(p%Stride,p/Stride)) && !TeamEnclosure.NaturalBarrier(read(p%Stride,p/Stride))))return false;
        foreach(var f in new[]{A,B}) {
            var candidates=Rim.Where(p=>{
                int x=p%Stride,y=p/Stride;
                bool vertical=x==Left||x==Right;
                return Owner(x,y)==f && (vertical?Math.Min(y-Top,Bottom-y):Math.Min(x-Left,Right-x))>=8
                    && Gates.All(g=>Math.Max(Math.Abs(g%Stride-x),Math.Abs(g/Stride-y))>12);
            }).OrderBy(p=>Math.Abs(p%Stride-f.Keep.X)+Math.Abs(p/Stride-f.Keep.Y)).ThenBy(p=>p);
            int gate=-1;
            foreach(int p in candidates) {
                int x=p%Stride,y=p/Stride;
                bool ok=f.Cell(x,y,true)>=0;
                for(int i=-4;i<=4 && ok;i++) for(int j=-4;j<=4 && ok;j++)ok=Clear(read(x+i,y+j));
                if(ok){gate=p;break;}
            }
            if(gate<0)return false;
            Gates.Add(gate);
            int gx=gate%Stride,gy=gate/Stride;
            Wings[f.Keep.Owner]=new List<Blueprint.Frame>{new Blueprint.Frame(f.GateTool(gx==Left||gx==Right),f.Cell(gx,gy,true))};
        }
        // Add native strokes in clockwise order so adjacent work appears together.
        var line=new List<int>();
        for(int x=Left;x<=Right;x++)line.Add(Key(x,Top));
        for(int y=Top+1;y<=Bottom;y++)line.Add(Key(Right,y));
        for(int x=Right-1;x>=Left;x--)line.Add(Key(x,Bottom));
        for(int y=Bottom-1;y>Top;y--)line.Add(Key(Left,y));
        foreach(var f in new[]{A,B}) {
            var cells=new List<int>();
            foreach(int p in line) {
                int x=p%Stride,y=p/Stride;
                if(Owner(x,y)!=f || TeamEnclosure.NaturalBarrier(read(x,y)) ||
                    Gates.Any(g=>Math.Max(Math.Abs(g%Stride-x),Math.Abs(g/Stride-y))<=2))continue;
                int cell=f.Cell(x,y,false);if(cell<0)return false;
                cells.Add(cell);
            }
            for(int i=0;i<cells.Count;i+=6) Wings[f.Keep.Owner].Add(new Blueprint.Frame(25,cells.Skip(i).Take(6).ToArray()));
        }
        return true;
    }
    internal bool Complete(List<Building> structures,Func<int,int,E.LogicDebugInfo> read)
    {
        var owners=new HashSet<int>{A.Keep.Owner,B.Keep.Owner};
        var forts=structures.Where(b=>owners.Contains(b.Owner) && TeamEnclosure.Gate(b.Type)).ToDictionary(b=>b.Id);
        for(int i=0;i<2;i++) {
            Building gate;var t=read(Gates[i]%Stride,Gates[i]/Stride);
            if(!forts.TryGetValue(t.structure_layer,out gate) || gate.Owner!=(i==0?A:B).Keep.Owner)return false;
        }
        var contributors=new HashSet<int>();
        foreach(int p in Rim) {
            var t=read(p%Stride,p/Stride);
            if(TeamEnclosure.NaturalBarrier(t)||forts.ContainsKey(t.structure_layer))continue;
            if(t.structure_layer!=0 || !TeamEnclosure.Wall(t) || !owners.Contains(t.wall_owner_layer+1))return false;
            contributors.Add(t.wall_owner_layer+1);
        }
        if(contributors.Count!=2)return false;
        // A continuous outer curtain is only useful when both keeps and both
        // gate approaches actually open into the same walkable courtyard.
        var reached=new HashSet<int>();var queue=new Queue<int>();
        foreach(int g in Gates.Take(1)) {
            int x=g%Stride,y=g/Stride;
            int start=Key(x+(x==Left?4:x==Right?-4:0),y+(y==Top?4:y==Bottom?-4:0));
            queue.Enqueue(start);
        }
        while(queue.Count!=0){
            int p=queue.Dequeue(),x=p%Stride,y=p/Stride;
            if(x<=Left||x>=Right||y<=Top||y>=Bottom||reached.Contains(p))continue;
            var t=read(x,y);if(t.path_connection_layer<=0 || t.structure_layer!=0 || TeamEnclosure.Wall(t))continue;
            reached.Add(p);
            foreach(int d in new[]{1,-1,Stride,-Stride})if(!reached.Contains(p+d))queue.Enqueue(p+d);
        }
        foreach(int g in Gates){
            int x=g%Stride,y=g/Stride,dx=x==Left?1:x==Right?-1:0,dy=y==Top?1:y==Bottom?-1:0;
            if(!reached.Contains(Key(x+dx*4,y+dy*4)))return false;
            var outside=read(x-dx*4,y-dy*4);
            if(outside.path_connection_layer<=0 || outside.structure_layer!=0 || TeamEnclosure.Wall(outside))return false;
        }
        return new[]{A,B}.All(f=>reached.Any(p=>Math.Max(Math.Abs(p%Stride-f.Keep.X),Math.Abs(p/Stride-f.Keep.Y))<=6));
    }
}
