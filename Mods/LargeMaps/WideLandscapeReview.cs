#if WIDE_RUNTIME
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using E = EngineInterface;

internal sealed unsafe partial class WideMatchProbe
{
    private static int RunLandscapeReview(string dir, int width, string phase)
    {
        if(width!=1600) throw new InvalidDataException("Expected a 1600 landscape review.");
        int humans=int.Parse(File.ReadAllText(Path.Combine(dir,"review-seats.txt")));
        if(humans!=2 && humans!=3) throw new InvalidDataException("Expected two or three human seats.");
        var match=new WideMatchProbe(dir,width,humans);
        switch(phase)
        {
            case "review-write":
                match.Write();
                break;
            case "review-terrain":
                match.Init(160);
                var map=match.Load("six-keeps.map",true);
                if(map.multiplayerMap!=1) throw new InvalidDataException("Expected a multiplayer landscape.");
                match.CheckKeeps("Editor reopen");
                WidePathProbe.RebuildNavigation();
                match.ExportLandscape();
                break;
            case "review-seats":
                Console.WriteLine("Attempting {0} human registrations and {1} AI registrations.",humans,match.SeatCount-humans);
                match.Start();
                match.WriteKeepEvidence(true);
                match.Save("seat-check.sav",false);
                break;
            case "review-reload":
                match.Start();
                match.Load("seat-check.sav",false);
                WidePathProbe.RebuildNavigation();
                for(int tick=0;tick<120;tick++) match.Tick();
                match.CheckKeeps("Match save reload");
                match.WriteKeepEvidence(false);
                break;
            case "review-routes":
                match.ReviewRoutes();
                break;
            default:
                throw new InvalidDataException("Unknown landscape review phase.");
        }
        return 0;
    }

    private void WriteKeepEvidence(bool before)
    {
        foreach(var b in new Battlefield().Buildings().Where(x=>x.Type>=40 && x.Type<=44).OrderBy(x=>x.Owner))
            Console.WriteLine("Seat {0} keep {1} {2}.",b.Owner,b.X,b.Y);
        var soldiers=new Battlefield().Army().Where(u=>u.Owner<=reviewHumans &&
            u.Type==(int)Enums.eChimps.CHIMP_TYPE_ARCHER).OrderBy(u=>u.Id).ToArray();
        string[] roster=soldiers.Select(u=>u.Owner+" "+u.Id+" "+u.Serial).ToArray();
        string path=Path.Combine(dir,"seat-check-archers.txt");
        for(int seat=1;seat<=reviewHumans;seat++)
        {
            int count=soldiers.Count(u=>u.Owner==seat);
            Console.WriteLine("Human seat {0}: {1} ready archers.",seat,count);
            if(count<4) throw new InvalidDataException("Fewer than four archers for human seat "+seat+".");
        }
        if(before) File.WriteAllLines(path,roster);
        else
        {
            string[] initial=File.ReadAllLines(path);
            string[] missing=initial.Except(roster).ToArray();
            if(missing.Length!=0)
                throw new InvalidDataException("Missing original seat/archer ID/serial records: "+string.Join("; ",missing));
            Console.WriteLine("All {0} original starting archers survived. {1} more present after advancing the restored clock.",
                initial.Length,roster.Length-initial.Length);
        }
    }

    private void ReviewRoutes()
    {
        checkApproaches=true;
        Start();
        var board=new Battlefield();
        var force=board.Army().Where(u=>u.Owner==1 && u.Type==(int)Enums.eChimps.CHIMP_TYPE_ARCHER)
            .OrderBy(u=>u.Id).Take(4).ToArray();
        if(force.Length!=4) throw new InvalidDataException("Missing archer squad for the wide route test.");
        var identities=force.ToDictionary(u=>u.Id,u=>u.Serial);
        string[] routes=File.ReadAllLines(Path.Combine(dir,"approaches.txt"));
        var dry=File.ReadAllBytes(Path.Combine(dir,"terrain.bin"));
        var links=File.ReadAllBytes(Path.Combine(dir,"links.bin"));
        foreach(string route in routes)
        {
            int[] aim=route.Split(' ').Select(int.Parse).ToArray();
            int goal=aim[1]*width+aim[0];
            int start=force[0].Y*width+force[0].X;
            foreach(int waypoint in ReviewLeg(dry,links,start,goal))
            {
                int x=waypoint%width,y=waypoint/width;
                GroundOrder(force.Select(u=>u.Id).ToArray(),x,y);
                bool visited=false;
                for(int tick=0;tick<2800;tick++)
                {
                    Tick();
                    if(tick%16!=0) continue;
                    force=board.Army().Where(u=>identities.ContainsKey(u.Id) && identities[u.Id]==u.Serial)
                        .OrderBy(u=>u.Id).ToArray();
                    if(force.Length!=4) throw new IOException("Lost a tracked archer.");
                    if(force.All(u=>u.Distance(x,y)<=7)) { visited=true; break; }
                }
                if(!visited) throw new IOException("Squad stopped before "+x+" "+y+
                    " on the route to "+route+" at "+string.Join(" ",force.Select(u=>u.X+","+u.Y)));
            }
            Console.WriteLine("Four original archers reached route waypoint "+route+".");
        }
    }

    private IEnumerable<int> ReviewLeg(byte[] dry,byte[] links,int start,int goal)
    {
        var predecessor=new int[dry.Length];
        var open=new Queue<int>();
        int[] offsets={-width,width,-1,1}, masks={1,16,64,4};
        open.Enqueue(start);
        predecessor[start]=start+1;
        while(open.Count>0 && predecessor[goal]==0)
        {
            int cell=open.Dequeue();
            for(int d=0;d<4;d++)
            {
                int next=cell+offsets[d];
                if((links[cell]&masks[d])==0 || (dry[next]&1)==0 || predecessor[next]!=0) continue;
                predecessor[next]=cell+1;
                open.Enqueue(next);
            }
        }
        if(predecessor[goal]==0) throw new IOException("Native navigation has no route to "+goal%width+" "+goal/width+".");
        var path=new List<int>();
        for(int cell=goal;cell!=start;cell=predecessor[cell]-1) path.Add(cell);
        path.Reverse();
        for(int pos=0;pos<path.Count-1;)
        {
            int next=Math.Min(pos+55,path.Count-1);
            while(next>pos && !FormationSpace(dry,path[next])) next--;
            if(next==pos) throw new IOException("No space to reform the squad on its march.");
            yield return path[next];
            pos=next;
        }
    }

    private static bool FormationSpace(byte[] dry,int cell)
    {
        for(int i=0;i<4;i++) if((dry[cell+i]&1)==0) return false;
        return true;
    }

    private void ExportLandscape()
    {
        var terrain=new byte[width*width];
        var links=new byte[terrain.Length];
        var heights=new byte[terrain.Length];
        var surface=new byte[terrain.Length];
        const int blocked=0x10|0x20|0x80|0x400|0x1000|0x20000|0x80000|0x100000;
        for(int y=4;y<width-4;y++)
        {
            int left=mid-Math.Min(y+1,width-y)+4;
            for(int x=left;x<width-left;x++)
            {
                int index=y*width+x;
                E.LogicDebugInfo tile=new E.LogicDebugInfo();
                E.DLL_GetLayerDebug(x,y,(byte*)&tile);
                int f=tile.logic_layer, cover=tile.logic2_layer;
                bool open=(f&blocked)==0 && tile.path_linkage_layer!=0 && tile.structure_layer==0;
                byte value=128;
                if(open) value|=1;
                if((cover&16)!=0 && open) value|=2;
                if((f&0x1000)!=0) value|=4;
                if((f&0x20000)!=0) value|=8;
                if((f&0x80000)!=0) value|=16;
                if((f&0x100000)!=0) value|=32;
                if((f&0x200000)!=0) value|=64;
                terrain[index]=value;
                links[index]=(byte)tile.path_linkage_layer;
                heights[index]=(byte)tile.default_height_layer;
                surface[index]=(byte)(tile.organism_layer!=0 && (value&60)==0 ? 4 :
                    (f&0x80)!=0 ? 5 : (cover&128)!=0 ? 3 : (cover&64)!=0 ? 2 : (cover&2)!=0 ? 1 : 0);
            }
        }
        File.WriteAllBytes(Path.Combine(dir,"terrain.bin"),terrain);
        File.WriteAllBytes(Path.Combine(dir,"links.bin"),links);
        File.WriteAllBytes(Path.Combine(dir,"surface.bin"),surface);
        File.WriteAllBytes(Path.Combine(dir,"height.bin"),heights);
        string stamps=Path.Combine(dir,"detail-witnesses.txt");
        if(!File.Exists(stamps)) return;
        using(var report=File.CreateText(Path.Combine(dir,"detail-readback.tsv")))
        {
            report.WriteLine("mapper\tx\ty\trequested\tlogic\tlogic2\torganism\theight\tlinks");
            foreach(string line in File.ReadLines(stamps))
            {
                int[] row=line.Split(' ').Select(int.Parse).ToArray();
                E.LogicDebugInfo tile=new E.LogicDebugInfo();
                E.DLL_GetLayerDebug(row[1],row[2],(byte*)&tile);
                report.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}",
                    row[0],row[1],row[2],row[3],tile.logic_layer,tile.logic2_layer,
                    tile.organism_layer,tile.default_height_layer,tile.path_linkage_layer);
            }
        }
    }
}
#endif
