using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using E = EngineInterface;

// Certification scenario, always in disposable processes. There is deliberately
// no fallback to moving units by rewriting their coordinates or using a lord.
internal sealed unsafe partial class WideMatchProbe : NativeMapSession
{
    private readonly int width, mid;
    private readonly string dir;
#if WIDE_RUNTIME
    private IDisposable sections;
#endif
    private readonly int[,] starts;
    private readonly int reviewHumans;
    private int SeatCount { get { return starts.GetLength(0); } }
    internal readonly bool Twinwall;
    internal string WorkDirectory { get { return dir; } }
    private bool checkApproaches;
    internal int LocalSeat = 1;
    internal bool Cooperative;
    internal int StartX(int seat) { return starts[seat-1,0]; }
    internal int StartY(int seat) { return starts[seat-1,1]; }
    internal string LordName(int seat)
    {
        if(seat==1) return Cooperative?"Host":"Player";
        if(seat==2 && Cooperative) return "Ally";
        string path=Path.Combine(dir,"lords.txt");
        return File.Exists(path)?Path.GetFileNameWithoutExtension(File.ReadAllLines(path)[seat-2].Split('\t')[0]):"Rat";
    }
    private WideMatchProbe(string dir, int width, int reviewHumans=0)
    {
        this.dir=dir; this.width=width; mid=width/2;
        this.reviewHumans=reviewHumans;
        string landscape=Path.Combine(dir,"landscape.txt");
        Twinwall=File.Exists(landscape) && File.ReadAllText(landscape).Trim()=="Twinwall March";
        starts=new int[,] {{mid-35,mid-26},{mid-125,mid+95},{mid+75,mid-115},
                            {mid+75,mid+115},{mid+185,mid-55},{mid+185,mid+55}};
        string sites=Path.Combine(dir,"keeps.txt");
        if(File.Exists(sites))
        {
            var lines=File.ReadAllLines(sites);
            int expected=reviewHumans==3 ? 8 : 6;
            if(lines.Length!=expected) throw new InvalidDataException("Expected " + expected + " starting sites.");
            starts=new int[expected,2];
            for(int i=0;i<expected;i++)
            {
                var fields=lines[i].Split(' ').Select(int.Parse).ToArray();
                if(fields.Length!=2 || !Inside(fields[0],fields[1])) throw new InvalidDataException("Invalid keep site.");
                starts[i,0]=fields[0]; starts[i,1]=fields[1];
            }
        }
    }
    internal static int Run(string dir, int width, string phase)
    {
        try
        {
#if WIDE_RUNTIME
            if(phase.StartsWith("review-",StringComparison.Ordinal))
                return RunLandscapeReview(dir,width,phase);
#endif
            var match=new WideMatchProbe(dir,width);
            if(phase=="write") match.Write();
            else if(phase=="castle") {
                match.Start();
                for(int tick=0;tick<6000;tick++) match.Tick();
                match.CheckTwinwall(); match.Save("castle.sav",false);
            }
            else if(phase=="castle-load") {
                match.Start(); match.Load("castle.sav",false);
                match.Tick(); match.CheckTwinwall();
            }
#if WIDE_PLAY
            else if(phase=="frontier-survey" || phase=="frontier-verify") {
                bool survey=phase=="frontier-survey";
                match.Cooperative=!File.Exists(Path.Combine(dir,"solo-frontier"));
                match.frontierSurvey=survey;
                match.Start();
                for(int i=110;i<(survey?700:6000);i++)match.Tick();
                var seats=match.FrontierSeats();
                CastlePlans.Evaluate(survey,seats,match.frontierPlans,new Battlefield(),FrontierTile,width);
            }
            else if(phase=="castle-peer") {
                using(var link=WideCoop.Connect(dir,width)) {
                    match.LocalSeat=link.Seat; match.Cooperative=true; match.pendingLink=link;
                    match.Start();
                    for(int tick=0;tick<6000;tick++) match.Tick();
                    match.VerifyCoopKeeps();
                    Console.WriteLine("Local multiplayer seat "+link.Seat+" passed.");
                }
            }
#endif
#if WIDE_RUNTIME
            else if(phase=="opening") { match.Start(); match.CheckOpening(); }
            else if(phase=="approaches") match.CheckApproaches();
#endif
            else if(phase=="wall-drag") match.CheckWallDrag();
            else if(phase=="order") match.VerifyEditorOrders();
            else if(phase=="march" || phase=="native" || phase=="keeps" || phase=="crossing") match.March(phase);
            else if(phase=="resume" || phase=="reload-keeps") match.Resume(phase=="reload-keeps");
            else throw new ArgumentException("Unknown match phase");
            return 0;
        }
        catch(Exception e) {Console.Error.WriteLine(e.Message); return 1;}
    }
    private void CheckWallDrag()
    {
        Init(160);
        Load("six-keeps.map",true);
        int x=StartX(5)+15, y=StartY(5)-18;
        E.DLL_SetEditorPlayer(5);
        TickAt(x,y);
        E.DLL_StartMapAction(25);
        for(int phase=0;phase<4;phase++) {
            int tip=phase<2 ? x : x+5;
            E.DLL_MapAction(25,tip,y,0,5,false,true,phase);
            TickAt(tip,y);
        }
        TickAt(x,y);
        for(int tick=0;tick<16;tick++) TickAt(x,y);
        for(int i=-1;i<=6;i++) {
            var tile=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(x+i,y,(byte*)&tile);
            bool wall=Crusader.Game.TeamEnclosure.Wall(tile);
            if(i==-1 || i==6) {
                if(wall) throw new IOException("Wall drag extended beyond its endpoints.");
                continue;
            }
            int frame=i==0 ? 47 : i==5 ? 32 : 16-((x+i)&15);
            if(tile.wall_gfx_layer!=0xa0000+frame)
                throw new IOException("Unexpected wall sprite at ("+(x+i)+","+y+"): "+tile.wall_gfx_layer+".");
            int links=i==0 ? 0x04 : i==5 ? 0x40 : 0x44;
            if(!wall || tile.structure_layer!=0 || tile.wall_owner_layer!=4 || (tile.logic_layer&0x100)==0 ||
               tile.height_layer-tile.default_height_layer!=90 || tile.path_linkage_layer!=links)
                throw new IOException("Unexpected wall at ("+(x+i)+","+y+"), owner "+tile.wall_owner_layer+
                    ", height "+tile.height_layer+"/"+tile.default_height_layer+", links "+tile.path_linkage_layer+
                    ", flags "+tile.logic_layer+", sprite "+tile.wall_gfx_layer+".");
        }
        // A ground tile next to the middle of the drag cannot enter the curtain,
        // even diagonally. The wall tops remain connected east/west.
        var north=new E.LogicDebugInfo(); var south=new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x+2,y-1,(byte*)&north);
        E.DLL_GetLayerDebug(x+2,y+1,(byte*)&south);
        if((north.path_linkage_layer&0x38)!=0 || (south.path_linkage_layer&0x83)!=0 ||
           (north.path_linkage_layer&0x44)!=0x44 || (south.path_linkage_layer&0x44)!=0x44)
            throw new IOException("Unexpected ground links north/south of the wall: "+
                north.path_linkage_layer.ToString("X")+"/"+south.path_linkage_layer.ToString("X")+".");
        Console.WriteLine("Six seat-5 walls at ("+x+","+y+"): wall links 04/44/44/44/44/40, adjacent ground "+
            north.path_linkage_layer.ToString("X")+"/"+south.path_linkage_layer.ToString("X")+".");
    }
    private void VerifyEditorOrders()
    {
        Init(width);
        Load("six-keeps.map",true);
        CheckKeeps("Fresh editor process after map save");
#if WIDE_RUNTIME
        var archers=new Battlefield().Army().Where(u=>u.Owner==1 && u.Type==(int)Enums.eChimps.CHIMP_TYPE_ARCHER).ToList();
        if(archers.Count!=4) throw new InvalidDataException("Expected four saved archers. Found "+archers.Count+
            ". Live military: "+string.Join(" ",new Battlefield().Army(true).Select(u=>u.Owner+"/"+u.Type+"@"+u.X+","+u.Y)));
        WidePathProbe.VerifyOrders(archers);
#endif
    }
    private E.LoadMapReturnData Init(int size)
    {
        E.LoadMapReturnData info=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(size,0,false,true,(byte*)&info);
        if(info.errorCode!=1 || info.mapSize!=size) throw new IOException("Cannot initialize editor.");
#if WIDE_RUNTIME
        if(width>800 && sections==null)
        {
            Tick();
            var runtime=WideRuntime.Open(Path.Combine(dir,"wide-runtime.bin"));
            WidePathProbe.ReserveQueue();
            if(width!=WideRuntime.Width) throw new InvalidOperationException("Runtime width mismatch.");
            sections=new WideMapSections(runtime.Layer,width);
            if(width==1600 && runtime.HasWallPlacement) wallSprites=new WideWallSprites(runtime,width);
        }
#endif
        return info;
    }
    private byte[] PathBytes(string filename) {return Encoding.Unicode.GetBytes(Path.Combine(dir,filename));}
    private E.LoadMapReturnData LoadMultiplayer(string file)
    {
        byte[] path=PathBytes(file), name=Encoding.Unicode.GetBytes(Path.GetFileName(file));
        var d=new E.LoadMapReturnData();
        fixed(byte* p=path,n=name) E.DLL_LoadMapToPlay(-1,p,path.Length,(byte*)&d,false,n,name.Length,false,-1,0,false);
        if(d.errorCode!=1 || d.mapSize!=width) throw new IOException("Multiplayer map load failed.");
#if WIDE_RUNTIME
        if(wallSprites!=null) wallSprites.RefreshAll();
#endif
        return d;
    }
    private void Save(string filename,bool map)
    {
        byte[] path=PathBytes(filename);
#if WIDE_RUNTIME
        if(wallSprites!=null) wallSprites.RefreshAll();
#endif
        fixed(byte* p=path)
            if(E.DLL_SaveSaveGame(p,path.Length,mid,mid,mid,mid,false,false,map)<=0)
                throw new IOException("Native save failed: "+filename);
    }
    private E.LoadMapReturnData Load(string filename,bool map)
    {
        E.LoadMapReturnData d=new E.LoadMapReturnData();
        byte[] path=PathBytes(filename);
        fixed(byte* p=path)
            if(E.DLL_LoadSaveGame(p,path.Length,(byte*)&d,map)<=0 || d.mapSize!=width)
                throw new IOException("Native load failed: "+filename);
#if WIDE_RUNTIME
        if(wallSprites!=null) wallSprites.RefreshAll();
#endif
        return d;
    }
    private static int Offset(int x,int y)
    {
        E.LogicDebugInfo d=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(x,y,(byte*)&d); return d.mapOfset;
    }
    private void Write()
    {
        Init(width); E.DLL_SetMPRandSeed(Seed()); Tick();
        // Both calls are safe on the unpatched build. Refuse to issue any
        // actions beyond the stock row table until lookup is demonstrably wide.
        if(width>800 && Offset(900,399)==Offset(100,400))
            throw new InvalidDataException("1600 blocked before keep placement: (900,399) aliases (100,400).");
        if(reviewHumans>0) PlaceStartingKeeps();
#if WIDE_RUNTIME
        if(File.Exists(Path.Combine(dir,"summit.txt")))
        {
            var terrainSections=(WideMapSections)sections;
            foreach(string line in File.ReadLines(Path.Combine(dir,"summit.txt"))) {
                var cell=line.Split(' ').Select(int.Parse).ToArray();
                if(cell.Length!=3 || !Inside(cell[0],cell[1]) || cell[2]<1 || cell[2]>32)
                    throw new InvalidDataException("Invalid hill terrain.");
                terrainSections.SetGroundHeight(Offset(cell[0],cell[1]),(byte)cell[2]);
            }
        }
#endif
        string terrain=Path.Combine(dir,"terrain.txt");
        if(File.Exists(terrain))
        {
            foreach(string line in File.ReadLines(terrain))
            {
                var stroke=line.Split(' ').Select(int.Parse).ToArray();
                if(stroke.Length!=4 || !Inside(stroke[1],stroke[2]))
                    throw new InvalidDataException("Invalid terrain stroke.");
                E.DLL_StartMapAction(stroke[0]);
                E.DLL_MapAction(stroke[0],stroke[1],stroke[2],stroke[3],1,false,false,1);
                Tick();
            }
            Tick();
        }
        if(reviewHumans==0) PlaceStartingKeeps();
        if(width>800) CheckKeeps("Editor placement");
        E.DLL_SetEditorPlayer(1);
        for(int n=0;n<4;n++) Stamp((int)Enums.eMappers.MAPPER_PEOPLE_ARCHERS,starts[0,0]+10+n,starts[0,1]+16,1);
        if(reviewHumans>0)
        {
            for(int seat=2;seat<=reviewHumans;seat++)
            {
                E.DLL_SetEditorPlayer(seat);
                for(int n=0;n<4;n++)
                    Stamp((int)Enums.eMappers.MAPPER_PEOPLE_ARCHERS,StartX(seat)+10+n,StartY(seat)+16,seat);
            }
            E.DLL_SetEditorPlayer(1);
            byte[] title=Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(dir,"landscape.txt")).Trim());
            fixed(byte* text=title) E.DLL_SetUTF8MapName(text,title.Length,text,title.Length);
        }
        if(width>800) Console.WriteLine("Military before save: "+string.Join(" ",new Battlefield().Army(true).Select(u=>u.Owner+"/"+u.Type+"@"+u.X+","+u.Y)));
        Save("six-keeps.map",true);
    }
    private void PlaceStartingKeeps()
    {
        for(int seat=1;seat<=SeatCount;seat++)
        {
            int x=StartX(seat),y=StartY(seat);
            if(reviewHumans>0) Console.WriteLine("Placing seat {0} at ({1},{2}).",seat,x,y);
            E.DLL_SetEditorPlayer(seat);
            Stamp(60,x,y,seat);
            if(width>800) Console.WriteLine("Editor submitted seat {0} at ({1},{2}).",seat,x,y);
        }
        E.DLL_SetEditorPlayer(1);
    }
    private void CheckResources()
    {
        string path=Path.Combine(dir,"home-terrain.txt");
        if(!File.Exists(path)) path=Path.Combine(dir,"terrain.txt");
        if(!File.Exists(path)) return;
        var totals=new Dictionary<int,int[]>();
        var painted=new Dictionary<int,int[]>();
        foreach(string line in File.ReadLines(path))
        {
            int[] stroke=line.Split(' ').Select(int.Parse).ToArray();
            E.LogicDebugInfo tile=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(stroke[1],stroke[2],(byte*)&tile);
            bool present;
            switch(stroke[0])
            {
                case 19: present=(tile.logic2_layer&16)!=0; break;
                case 41: present=(tile.logic_layer&0x1000)!=0; break;
                case 12: present=(tile.logic_layer&0x20000)!=0; break;
                case 16: present=(tile.logic_layer&0x80000)!=0; break;
                default: continue;
            }
            int tool=stroke[0];
            int seat=Enumerable.Range(0,6).OrderBy(i=>Math.Pow(starts[i,0]-stroke[1],2)+Math.Pow(starts[i,1]-stroke[2],2)).First();
            if(!totals.ContainsKey(tool)) { totals.Add(tool,new int[6]); painted.Add(tool,new int[6]); }
            totals[tool][seat]++;
            if(present) painted[tool][seat]++;
        }
        foreach(var entry in totals)
        {
            var counts=painted[entry.Key];
            Console.WriteLine("Resource mapper {0}, loaded centers by seat: {1}.",entry.Key,string.Join(", ",counts));
            for(int i=0;i<6;i++)
                if(counts[i]<1 || counts[i]<entry.Value[i]*0.75) throw new IOException("Resource district is missing at keep "+(i+1));
            double ratio=(double)(counts[0]+counts[1])/counts.Skip(2).Sum();
            if(ratio<.9 || ratio>1.1) throw new IOException("Generated teams' resource totals differ by more than ten percent.");
        }
        string witnesses=Path.Combine(dir,"witnesses.txt");
        if(File.Exists(witnesses) && new FileInfo(witnesses).Length>0)
            CheckLandscape(File.ReadAllLines(witnesses));
    }

    private void CheckLandscape(string[] rows)
    {
        var reachable=new bool[width*width];
        const int blocked=0x10|0x20|0x80|0x400|0x1000|0x20000|0x80000|0x100000;
        for(int y=5;y<width-5;y++)
        {
            int left=mid-Math.Min(y+1,width-y)+5;
            for(int x=left;x<width-left;x++)
            {
                E.LogicDebugInfo tile=new E.LogicDebugInfo();
                E.DLL_GetLayerDebug(x,y,(byte*)&tile);
                // Empty wide-editor land can have a zero primary logic layer.
                // The playable diamond is bounded above; exclude solid terrain.
                reachable[y*width+x]=(tile.logic_layer&blocked)==0;
            }
        }
        var seen=new bool[reachable.Length];
        var queue=new Queue<int>();
        int start=(StartY(1)+12)*width+StartX(1);
        if(!reachable[start]) {
            E.LogicDebugInfo tile=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(StartX(1),StartY(1)+12,(byte*)&tile);
            throw new IOException("Blocked starting castle entrance, logic flags "+tile.logic_layer.ToString("X")+"/"+tile.logic2_layer.ToString("X"));
        }
        seen[start]=true;
        queue.Enqueue(start);
        int[] steps={1,-1,width,-width};
        while(queue.Count>0)
        {
            int i=queue.Dequeue();
            foreach(int step in steps)
            {
                int next=i+step;
                if(reachable[next] && !seen[next]) { seen[next]=true; queue.Enqueue(next); }
            }
        }
        for(int seat=1;seat<=6;seat++)
            if(!seen[(StartY(seat)+12)*width+StartX(seat)])
                throw new IOException("No ground route to keep "+seat);
        foreach(string row in rows)
        {
            int[] s=row.Split(' ').Select(int.Parse).ToArray();
            E.LogicDebugInfo tile=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(s[1],s[2],(byte*)&tile);
            bool present;
            switch(s[0]) {
                case 24: present=tile.default_height_layer==s[3]; break;
                case 40: case 41: case 42: case 43:
                    present=(tile.logic_layer&0x1000)!=0 && tile.organism_layer>0; break;
                case 14: present=(tile.logic_layer&0x100000)!=0; break;
                case 15: present=(tile.logic_layer&0x200000)!=0; break;
                case 17: present=(tile.logic_layer&0x20000000)!=0; break;
                case 18: present=(tile.logic2_layer&2)!=0; break;
                default: present=ResourceTile(s[1],s[2],s[0]); break;
            }
            if(!present) throw new IOException("Missing landscape tile "+row+" flags "+tile.logic_layer.ToString("X")+"/"+tile.logic2_layer.ToString("X")+" height "+tile.height_layer+"/"+tile.default_height_layer);
            if(s[0]==14) continue;
            // Mineral outcrops are solid. Check for a reachable approach at their edge.
            bool access=false;
            for(int y=s[2]-8;y<=s[2]+8;y++)
                for(int x=s[1]-8;x<=s[1]+8;x++) access |= seen[y*width+x];
            if(!access) throw new IOException("Isolated landscape feature "+row);
        }
        Console.WriteLine("Verified connected ground approaches to all six keeps and "+rows.Length+" saved landscape samples.");
    }
    private void Stamp(int tool,int x,int y,int seat)
    {
        E.DLL_StartMapAction(tool); E.DLL_MapAction(tool,x,y,0,seat,false,false,1);
        E.DLL_MapAction(tool,x,y,0,seat,false,false,3); Tick();
    }
    private void Register()
    {
        var setup=E.initMultiplayerGame(!Cooperative,new byte[0]);
        for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<SeatCount?i:-10;
        setup.advanced_skirmish_options=1; setup.starting_goods_level=3;
        setup.fairness=3; setup.autosave=0; setup.advopt_pre_build=0;
        if(Cooperative) setup.starting_gamespeed=40;
        E.setMultiplayerStartingData(setup);
        if(Cooperative) E.GameAction(Enums.GameActionCommand.MPConfig,40,0);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Host",1,LocalSeat==1,-1);
        int teamOne = reviewHumans>0 ? reviewHumans : 2;
        for(int i=2;i<=SeatCount;i++)
        {
            if(checkApproaches) {
                E.RegisterMPPlayer(i,"Route check "+i,i<=teamOne?1:2,false,-1);
                continue;
            }
            if(reviewHumans>0){
                if(i<=reviewHumans)
                    E.RegisterMPPlayer(i,"Allied peer "+i,1,LocalSeat==i,-1);
                else
                    E.RegisterSkirmishUser(i,0,0,2);
                continue;
            }
            if(i==2 && Cooperative) {
                E.RegisterMPPlayer(2,"Ally",1,LocalSeat==2,-1);
                continue;
            }
#if WIDE_PLAY
            if(File.Exists(Path.Combine(dir,"lords.txt"))) {
                string[] assets=File.ReadAllLines(Path.Combine(dir,"lords.txt"))[i-2].Split('\t');
                short[] wing=null;
                if(frontierSurvey && i>=3){
                    var bp=Blueprint.Read(ReadLayout(assets[1]));
                    wing=bp.Write(bp.Frames.Take(2).Concat(new[]{new Blueprint.Frame(25,CastleFacing.MarkerCells)}));
                } else frontierPlans.TryGetValue(i,out wing);
                Crusader.Offline.CustomLord.Register(i,30+i-2,i<=2?1:2,assets[0],assets[1],wing);
                continue;
            }
#endif
            E.RegisterSkirmishUser(i,0,0,i<=2?1:2);
            AIVLoader.UploadDefaultAIV(0,i,false,false);
        }
    }
    private void CheckKeeps(string when)
    {
        var keeps=new Battlefield().Buildings().Where(b=>b.Type>=40 && b.Type<=44).ToList();
        int n=0;
        for(int seat=1;seat<=SeatCount;seat++)
            if(keeps.Count(b=>b.Owner==seat && Math.Abs(b.X-starts[seat-1,0])<=5 &&
                Math.Abs(b.Y-starts[seat-1,1])<=5)==1) n++;
        Console.WriteLine("{0}: {1}/{2} occupied keeps at the requested world coordinates.",when,n,SeatCount);
        if(n!=SeatCount || (reviewHumans>0 && keeps.Count!=SeatCount))
            throw new InvalidDataException("Missing or misplaced keep. Live seats: "+string.Join("; ",
            keeps.Select(b=>b.Owner+"@"+b.X+","+b.Y)));
    }
    private int Seed()
    {
        string file=Path.Combine(dir,"seed.txt");
        return File.Exists(file) ? int.Parse(File.ReadAllText(file)) : 42;
    }
    private void CheckTwinwall()
    {
        CheckKeeps("Castle check");
        var forts=new Battlefield().Buildings().Where(b=>Crusader.Game.TeamEnclosure.Gate(b.Type) ||
            Crusader.Game.TeamEnclosure.Tower(b.Type)).ToDictionary(b=>b.Id);
        var walls=new Dictionary<int,int>(); var gates=new HashSet<int>();
        var closed=new Dictionary<int,int>();
        for(int seat=3;seat<=6;seat++)
            for(int y=StartY(seat)-48;y<=StartY(seat)+48;y++)
                for(int x=StartX(seat)-48;x<=StartX(seat)+48;x++) {
                    int k=y*width+x;
                    E.LogicDebugInfo t=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(x,y,(byte*)&t);
                    Building fort;
                    if(forts.TryGetValue(t.structure_layer,out fort)) {
                        closed[k]=fort.Owner;
                        if(Crusader.Game.TeamEnclosure.Gate(fort.Type)) gates.Add(k);
                    }
                    else if(t.structure_layer==0 && Crusader.Game.TeamEnclosure.Wall(t)) {
                        if((t.wall_gfx_layer>>16)!=10)
                            throw new IOException("Missing curtain sprite at ("+x+","+y+").");
                        walls[k]=closed[k]=t.wall_owner_layer+1;
                    }
                }
        int l=StartX(5)-26,r=StartX(5)+27,t0=StartY(5)-27,b0=StartY(6)+30;
        var rim=new HashSet<int>();
        for(int x=l;x<=r;x++) {rim.Add(t0*width+x);rim.Add(b0*width+x);}
        for(int y=t0;y<=b0;y++) {rim.Add(y*width+l);rim.Add(y*width+r);}
        int[] counts=new[]{5,6}.Select(s=>rim.Count(k=>walls.ContainsKey(k) && walls[k]==s)).ToArray();
        int holes=rim.Count(k=>!closed.ContainsKey(k) || (closed[k]!=5 && closed[k]!=6));
        if(holes>0 || counts.Min()<90 || new[]{5,6}.Any(s=>!rim.Any(k=>gates.Contains(k) && closed[k]==s)))
            throw new IOException("Incomplete twin castle: "+holes+" open perimeter tiles; wall contributions "+string.Join("/",counts)+".");
        // Both entrances must connect inside a single courtyard. Exclude ordinary
        // raised buildings as well as curtain walls, and stop at the closed gates.
        var seen=new HashSet<int>(); var pending=new Queue<int>();
        int start=(StartY(5)+12)*width+StartX(5), end=(StartY(6)+12)*width+StartX(6);
        pending.Enqueue(start); seen.Add(start);
        while(pending.Count>0) {
            int k=pending.Dequeue();
            foreach(int step in new[]{1,-1,width,-width}) {
                int n=k+step,x=n%width,y=n/width;
                if(x<=l||x>=r||y<=t0||y>=b0||closed.ContainsKey(n)||seen.Contains(n)) continue;
                E.LogicDebugInfo t=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(x,y,(byte*)&t);
                if(t.structure_layer!=0 || t.path_connection_layer<=0) continue;
                seen.Add(n);pending.Enqueue(n);
            }
        }
        if(!seen.Contains(end) || !rim.Where(gates.Contains).GroupBy(k=>closed[k]).All(g=>g.Any(
                k=>Enumerable.Range(1,7).Any(delta=>seen.Contains(k-delta)))))
            throw new IOException("Keeps and gates do not share a walkable courtyard.");
        foreach(int seat in new[]{3,4}) {
            int sx=StartX(seat),sy=StartY(seat);
            var q=new Queue<int>(); var interior=new HashSet<int>();
            q.Enqueue((sy+8)*width+sx); interior.Add(q.Peek());
            while(q.Count>0) {
                int k=q.Dequeue();
                if(Math.Max(Math.Abs(k%width-sx),Math.Abs(k/width-sy))>=46)
                    throw new IOException("Independent castle "+seat+" has an open curtain.");
                foreach(int step in new[]{1,-1,width,-width}) {
                    int n=k+step,owner;
                    if(closed.TryGetValue(n,out owner) && owner==seat || !interior.Add(n)) continue;
                    q.Enqueue(n);
                }
            }
            if(interior.Count<2 || walls.Count(p=>p.Value==seat)<50 || !gates.Any(k=>closed[k]==seat))
                throw new IOException("Missing independent fortifications at castle "+seat);
        }
        Console.WriteLine("Twinwall: closed shared perimeter, "+counts[0]+" Sapper and "+counts[1]+
            " Marshal wall tiles, both gates accessible; seats 3 and 4 separately enclosed.");
    }
    internal bool Inside(int x,int y)
    {
        if(y<5 || y>=width-5) return false;
        int left=mid-Math.Min(y+1,width-y);
        return x>=left+5 && x<width-left-5;
    }
    private void Start(bool verifyResources=false)
    {
#if WIDE_PLAY
        string wings=Path.Combine(dir,"frontier-wings");
        if(File.Exists(wings))frontierPlans=MatchPlan.Results(wings);
#endif
        Init(160); Load("six-keeps.map",true);
        if(verifyResources) CheckResources();
        Register();
        if(Cooperative) E.DLL_SetMPRandSeed(Seed());
        var d=LoadMultiplayer("six-keeps.map");
        if(d.multiplayerMap!=1) throw new IOException("Skirmish launch failed.");
        if(!Cooperative || LocalSeat==1) E.StartMultiplayerGame(false);
        E.DLL_SetMPRandSeed(Seed());
        if(Cooperative) E.DLL_StartMultiplayerGameSynced();
        Console.WriteLine("Loaded lord registrations: {0}, {1}, {2}, {3}, {4}, {5}.",
            d.computer_register0,d.computer_register1,d.computer_register2,d.computer_register3,d.computer_register4,d.computer_register5);
#if WIDE_PLAY
        if(File.Exists(Path.Combine(dir,"lords.txt"))) {
            int[] roster={d.computer_register0,d.computer_register1,d.computer_register2,d.computer_register3,d.computer_register4,d.computer_register5};
            for(int i=0;i<6;i++)
                if(roster[i]!=(checkApproaches || i==0 || (Cooperative && i==1)?0:30+i))
                    throw new InvalidDataException("Unexpected lord at seat "+(i+1));
        }
#endif
        if(d.playerID!=LocalSeat) throw new InvalidDataException("The engine opened a different human seat.");
#if WIDE_RUNTIME
        if(width>800) WidePathProbe.RebuildNavigation();
#endif
#if WIDE_PLAY
        Link=pendingLink;
        if(Link!=null && Twinwall) Link.CastleState=TwinwallWallHash;
#endif
        for(int i=0;i<110;i++) Tick();
        CheckKeeps("Skirmish after reopening the map");
    }
#if WIDE_RUNTIME
    internal static WideMatchProbe OpenMatch(string work,string savedGame)
    {
        var match=new WideMatchProbe(work,WideRuntime.Width);
        if(savedGame==null) match.Start();
        else
        {
            // Initialize the map and its custom lords before restoring saved state.
            // Registering the lords alone can fail on a later simulation tick.
            match.Start();
            match.Load(savedGame,false);
            WidePathProbe.RebuildNavigation();
            match.Tick();
        }
        return match;
    }
    internal void Advance() { Tick(); }
#if WIDE_PLAY
    private WideCoop pendingLink;
    private bool frontierSurvey;
    private Dictionary<int,short[]> frontierPlans=new Dictionary<int,short[]>();
    private static E.LogicDebugInfo FrontierTile(int x,int y) {
        var t=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(x,y,(byte*)&t);return t;
    }
    private static short[] ReadLayout(string path){
        return new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<AIVLoader.SaveData>(File.ReadAllText(path)).GetRawData();
    }
    private List<DefenceSeat> FrontierSeats(){
        var roster=File.ReadAllLines(Path.Combine(dir,"lords.txt"));
        return Enumerable.Range(1,6).Select(id=>new DefenceSeat{Id=id,Team=id<=2?1:2,Frontier=id>=3,
            Layout=id>=3?ReadLayout(roster[id-2].Split('\t')[1]):new short[0]}).ToList();
    }
    internal static WideMatchProbe OpenCoop(string work,WideCoop link)
    {
        var match=new WideMatchProbe(work,WideRuntime.Width) { LocalSeat=link.Seat, Cooperative=true };
        match.pendingLink=link;
        match.Start();
        link.Checkpoint.Replay(match,link);
        return match;
    }
    internal void SaveCheckpoint(string save,int frame)
    {
        uint state=Link.Fingerprint();
        SaveMatch(save);
        Link.Checkpoint.Write(save+".checkpoint",Path.Combine(dir,"six-keeps.map"),Link.CheckpointId(frame),frame,state);
    }
    internal void VerifyCoopKeeps() {
        if(File.Exists(Path.Combine(dir,"frontier-roster"))){
            CheckKeeps("Frontier battlefield");
            if(frontierPlans.Count>0){
                var buildings=new Battlefield().Buildings();
                var keeps=buildings.Where(b=>b.Type>=40 && b.Type<=44).ToList();
                var planned=Courtyard.Load(Path.Combine(dir,"courtyards"),keeps).Where(c=>frontierPlans.ContainsKey(c.A.Keep.Owner)).ToList();
                if(planned.Count*2!=frontierPlans.Count || planned.Any(c=>!c.Complete(buildings,FrontierTile)))
                    throw new IOException("The shared Frontier courtyard is incomplete.");
            }
        } else if(Twinwall) CheckTwinwall();
        else CheckKeeps("Co-op battlefield");
    }
    private uint TwinwallWallHash(uint hash)
    {
        // Both replicas compare the actual wall positions and owners at the same game clock.
        // Visiting each tile in map order also distinguishes a breach from an intact wall.
        for(int seat=3;seat<=5;seat++) {
            for(int y=StartY(seat)-48;y<=StartY(seat==5?6:seat)+48;y++)
                for(int x=StartX(seat)-48;x<=StartX(seat)+48;x++) {
                    E.LogicDebugInfo tile=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(x,y,(byte*)&tile);
                    if(tile.structure_layer==0 && Crusader.Game.TeamEnclosure.Wall(tile)) {
                        hash=unchecked((hash^(uint)(y*width+x))*16777619);
                        hash=unchecked((hash^(uint)(tile.wall_owner_layer+1))*16777619);
                    }
                }
        }
        return hash;
    }
    internal void RecruitArcher()
    {
        if(Link!=null) Link.Checkpoint.Record(Link.Frame,"recruit",new[]{1});
        new Crusader.Game.PlayerOrders(LocalSeat).Recruit(Enums.eChimps.CHIMP_TYPE_ARCHER,1);
    }
    internal static void PrepareCoopMap(string work)
    {
        var match=OpenEditor(work);
        E.DLL_SetEditorPlayer(2);
        if(!new Battlefield().Army().Any(u=>u.Owner==2))
            for(int i=0;i<4;i++) match.Stamp((int)Enums.eMappers.MAPPER_PEOPLE_ARCHERS,match.StartX(2)+10+i,match.StartY(2)+16,2);
        match.Save("coop.map",true);
    }
#endif
    internal static WideMatchProbe OpenEditor(string work)
    {
        var editor=new WideMatchProbe(work,WideRuntime.Width);
        editor.Init(160);
        editor.Load("six-keeps.map",true);
        editor.Tick();
        E.DLL_SetEditorPlayer(1);
        return editor;
    }
    internal void Paint(int tool,int x,int y,int size)
    {
        if(!Inside(x,y)) return;
        E.DLL_StartMapAction(tool);
        E.DLL_MapAction(tool,x,y,size,1,false,false,1);
        Tick();
    }
    internal void SaveEditor()
    {
        Save("edited.map",true);
        var checker=new System.Diagnostics.ProcessStartInfo {
            FileName=System.Reflection.Assembly.GetExecutingAssembly().Location,
            Arguments="\""+Environment.GetCommandLineArgs()[1]+"\" \""+dir+"\" validate-edit",
            WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true
        };
        using(var process=System.Diagnostics.Process.Start(checker))
        {
            if(!process.WaitForExit(120000)) { process.Kill(); throw new IOException("Map validation timed out."); }
            if(process.ExitCode!=0) throw new IOException("Map validation failed.");
        }
        string target=File.ReadAllText(Path.Combine(dir,"map-target.txt")).Trim();
        File.Replace(Path.Combine(dir,"edited.map"),target,target+".bak");
    }
    internal static void ValidateEditor(string work)
    {
        var editor=new WideMatchProbe(work,WideRuntime.Width);
        editor.Init(160); editor.Load("edited.map",true); editor.CheckKeeps("Edited map");
    }
    internal static bool ResourceTile(int x,int y,int tool)
    {
        E.LogicDebugInfo tile=new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x,y,(byte*)&tile);
        if(tool==19) return (tile.logic2_layer&16)!=0;
        int flag=tool==41?0x1000:tool==12?0x20000:0x80000;
        return (tile.logic_layer&flag)!=0;
    }
    internal bool Build(Crusader.Game.BuildOption building,int x,int y)
    {
        if(!Inside(x,y)) return false;
        var board=new Battlefield();
        var existing=new HashSet<int>(board.Buildings().Select(b=>b.Id));
#if WIDE_PLAY
        if(Link!=null) {
            Link.Checkpoint.Record(Link.Frame,"build",new[]{(int)building.Mapper,x,y});
            Link.InCommand=true;
        }
#endif
        E.DLL_StartMapAction((int)building.Mapper);
        E.DLL_MapAction((int)building.Mapper,x,y,0,LocalSeat,true,false,1);
        for(int i=0;i<4;i++) Tick();
#if WIDE_PLAY
        if(Link!=null) Link.InCommand=false;
#endif
        return board.Buildings().Any(b=>b.Owner==LocalSeat && b.Type==(int)building.Structure && !existing.Contains(b.Id) &&
            Math.Abs(b.X-x)<=8 && Math.Abs(b.Y-y)<=8);
    }
    internal void CheckResumedSimulation()
    {
        var before=Economy().Clock;
        for(int i=0;i<3000;i++) Tick();
        if(Economy().Clock<=before) throw new IOException("The resumed simulation clock did not advance.");
        CheckKeeps("After 3000 resumed ticks");
        Console.WriteLine("Resumed game clock advanced from {0} to {1}.",before,Economy().Clock);
    }
    internal void CheckOpening()
    {
        var board=new Battlefield();
        var initial=Enumerable.Range(1,6).Select(s=>board.Buildings().Count(b=>b.Owner==s)).ToArray();
        if(!Build(Crusader.Game.BuildOption.Find("hovel"),mid-55,mid+12) ||
           !Build(Crusader.Game.BuildOption.Find("granary"),mid-34,mid+24))
            throw new IOException("Opening construction check failed.");
        foreach(int frame in new[]{0,3000,10000})
        {
            for(int i=0;i<(frame==10000?7000:frame);i++) Tick();
            Console.WriteLine("Opening frame {0}, structures per seat {1}, population {2}, food {3}, wood {4}, game clock {5}.",
                frame,string.Join(", ",Enumerable.Range(1,6).Select(s=>board.Buildings().Count(b=>b.Owner==s))),
                Economy().Population,Economy().Food,Economy().Stock(Enums.Goods.STORED_WOOD_PLANKS),Economy().Clock);
        }
        CheckKeeps("After 10000 opening ticks");
        if(Economy().Population<=0 || Economy().Food<=0 ||
           Enumerable.Range(2,5).Any(s=>board.Buildings().Count(b=>b.Owner==s)<=initial[s-1]))
            throw new IOException("The player economy or an AI settlement failed to develop.");
    }
    internal void SaveMatch(string target)
    {
        string tmp=Path.Combine(Path.GetDirectoryName(target),Guid.NewGuid().ToString("N")+".sav");
        try
        {
            Save(tmp,false);
            if(File.Exists(target)) File.Replace(tmp,target,null);
            else File.Move(tmp,target);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
#endif
#if WIDE_RUNTIME
    private void CheckApproaches()
    {
        var board=new Battlefield();
        // Isolate route geometry from enemy attacks. Co-op and opening checks
        // exercise these same starts separately with all four custom opponents.
        checkApproaches=true;
        Start();
        var force=board.Army().Where(u=>u.Owner==1 && u.Type==(int)Enums.eChimps.CHIMP_TYPE_ARCHER)
            .OrderBy(u=>u.Id).Take(4).ToArray();
        if(force.Length!=4) throw new IOException("Missing archers for the approach check.");
        var ids=force.ToDictionary(u=>u.Id,u=>u.Serial);
        foreach(string row in File.ReadAllLines(Path.Combine(dir,"approaches.txt")))
        {
            int[] xy=row.Split(' ').Select(int.Parse).ToArray();
            if(xy.Length!=2 || !Inside(xy[0],xy[1])) throw new IOException("Invalid route waypoint.");
            WidePathProbe.MoveGroup(force,xy[0],xy[1]);
            bool arrived=false;
            for(int tick=0;tick<9000;tick++) {
                Tick();
                if(tick%20!=0) continue;
                force=board.Army().Where(u=>ids.ContainsKey(u.Id) && u.Serial==ids[u.Id]).OrderBy(u=>u.Id).ToArray();
                if(force.Length!=4) throw new IOException("Lost an archer on the approach.");
                if(force.All(u=>u.Distance(xy[0],xy[1])<=7)) { arrived=true; break; }
            }
            if(!arrived) throw new IOException("Squad could not reach "+row+"; positions "+string.Join(" ",force.Select(u=>u.X+","+u.Y)));
            Console.WriteLine("Four original archers reached approach "+row);
        }
    }
#endif
    private void March(string phase)
    {
        checkApproaches=phase=="crossing";
        Start(phase=="keeps");
        if(phase=="keeps") { Save("six-keeps.sav",false); return; }
        var board=new Battlefield();
        var force=board.Army().Where(u=>u.Owner==1 && u.Type==(int)Enums.eChimps.CHIMP_TYPE_ARCHER && u.X<mid)
            .OrderBy(u=>u.Id).Take(4).ToArray();
        if(force.Length<2) throw new InvalidDataException("Need at least two player-owned field soldiers west of the boundary; found "+force.Length+".");
        int[] ids=force.Select(u=>u.Id).ToArray();
        int tx=mid+16, ty=starts[0,1]+20;
        Console.WriteLine("Ground order: {0} soldiers from {1} to ({2},{3}); boundary x={4}.",
            ids.Length,string.Join(" ",force.Select(u=>"("+u.X+","+u.Y+")")),tx,ty,mid);
#if WIDE_RUNTIME
        if(phase=="native" || checkApproaches) WidePathProbe.MoveGroup(force,tx,ty);
        else
#endif
        GroundOrder(ids,tx,ty);
        var serials=force.ToDictionary(u=>u.Id,u=>u.Serial);
        var prev=force.ToDictionary(u=>u.Id,u=>u.X);
        var crossed=new HashSet<int>();
        for(int t=0;t<3600;t++)
        {
            Tick();
            if(t%4!=0) continue;
            var group=board.Army().Where(u=>u.Owner==1 && serials.ContainsKey(u.Id) && serials[u.Id]==u.Serial).ToList();
            if(width>800 && (t==0 || t==100))
            {
                byte* unit=(byte*)Crusader.Game.GameBuild.RequireSupportedModule()+0x67e8400+ids[0]*0x490;
                E.LogicDebugInfo targetTile=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(tx,ty,(byte*)&targetTile);
                Console.WriteLine("Tick {0}: order target {1},{2}, planned steps {3}, movement {4}, target connectivity {5}.",
                    t,*(short*)(unit+0x744),*(short*)(unit+0x746),*(short*)(unit+0x754),*(short*)(unit+0x74e),((int*)&targetTile)[30]);
            }
            if(group.Count!=force.Length) throw new InvalidDataException("Lost a tracked soldier at tick "+t+
                ". Last observed x="+string.Join(",",prev.Values)+". Surviving IDs="+string.Join(",",group.Select(u=>u.Id)));
            foreach(var u in group)
            {
                if(Math.Abs(u.X-prev[u.Id])>6) throw new InvalidDataException("A soldier jumped across the map.");
                if(prev[u.Id]<mid && u.X>=mid) crossed.Add(u.Id);
                prev[u.Id]=u.X;
            }
            if(crossed.Count==force.Length && group.All(u=>u.X>=mid && u.Distance(tx,ty)<=7))
            {
                Console.WriteLine("All {0} tracked soldiers crossed and arrived by tick {1}.",force.Length,t+1);
                CheckKeeps("After the crossing");
                Save("six-keeps.sav",false);
                File.WriteAllLines(Path.Combine(dir,"soldiers.txt"),group.Select(u=>u.Id+" "+u.Serial+" "+u.X+" "+u.Y));
                return;
            }
        }
        throw new InvalidDataException("Squad did not cross and reach the ordered destination.");
    }
    internal void GroundOrder(int[] ids,int tx,int ty)
    {
        if(ids.Length==0 || !Inside(tx,ty)) throw new ArgumentException("Invalid squad or destination.");
#if WIDE_PLAY
        if(Link!=null) {
            Link.Checkpoint.Record(Link.Frame,"move",new[]{tx,ty}.Concat(ids).ToArray());
            Link.InCommand=true;
        }
        try {
#endif
        fixed(int* group=ids)
        {
            E.DLL_GameAction((int)Enums.GameActionCommand.CloseTroopsPanel,0,0,0);
            E.DLL_TroopSelection(1,false,false,0,null,false,false,0,null,10,10,false,ids.Length,group); TickAt(-1,-1);
            E.DLL_TroopSelection(2,false,false,ids.Length,group,true,true,0,null,200,200,false,0,null); TickAt(tx,ty);
            E.DLL_TroopSelection(3,false,false,ids.Length,group,true,false,0,null,200,200,false,0,null); TickAt(tx,ty);
            E.DLL_TroopSelection(0,false,false,0,null,false,false,0,null,220,220,false,0,null); TickAt(tx,ty);
            if(ids.Any(id=>!HasSelection(id))) throw new InvalidDataException("Squad selection failed.");
            E.DLL_TroopSelection(0,true,false,0,null,false,false,0,null,220,220,false,0,null); TickAt(tx,ty);
            E.DLL_TroopSelection(0,false,true,0,null,false,false,0,null,220,220,false,0,null); TickAt(tx,ty);
            E.DLL_TroopSelection(0,false,false,0,null,false,false,0,null,220,220,false,0,null);
        }
#if WIDE_PLAY
        } finally { if(Link!=null) Link.InCommand=false; }
#endif
    }
    private void Resume(bool checkKeepsOnly)
    {
        Init(160); Register(); Load("six-keeps.sav",false); Tick();
        CheckKeeps("Fresh process after loading the match save");
        if(checkKeepsOnly) return;
        var army=new Battlefield().Army();
        foreach(string line in File.ReadAllLines(Path.Combine(dir,"soldiers.txt")))
        {
            string[] s=line.Split(' '); int x=int.Parse(s[2]),y=int.Parse(s[3]);
            if(!army.Any(u=>u.Owner==1 && u.Id==int.Parse(s[0]) && u.Serial==uint.Parse(s[1]) &&
                u.X>=mid && u.Distance(x,y)<=2))
                throw new InvalidDataException("Reload lost a tracked soldier or its world position.");
        }
        Console.WriteLine("Match save restored the same soldiers east of x={0}.",mid);
    }
}
