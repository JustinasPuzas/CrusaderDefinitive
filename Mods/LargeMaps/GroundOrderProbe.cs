using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Crusader.Game;
using System.Text;
using E = EngineInterface;

// Three disposable processes create the map, issue a ground right-click and
// reopen the skirmish save. The native simulation controls every unit position.
internal sealed unsafe class GroundOrderProbe : NativeMapSession
{
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern IntPtr VirtualAlloc(IntPtr hint,UIntPtr bytes,uint allocation,uint protection);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Neighbors(IntPtr context,int y,int packedTile);

    private static void RebuildNavigation()
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        IntPtr context=(IntPtr)(image+0x60ad660);
        var recalc=(Neighbors)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0xd86f0),typeof(Neighbors));
        const int width=WideRuntime.Width;
        int first=0;
        for(int y=0;y<width;y++)
        {
            int length=2*Math.Min(y+1,width-y);
            // The four-tile native border is impassable. The adjacency
            // builder reads the surrounding footprint, including diagonals.
            if(y>=4 && y<width-4)
                for(int j=4;j<length-4;j++) recalc(context,y,first+j);
            first+=length;
        }
    }
    private static void ReserveQueue()
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        IntPtr queue=(IntPtr)(image+0x30000000);
        if(VirtualAlloc(queue,(UIntPtr)(7*WideMapSections.Cells),0x3000,4)!=queue)
            throw new IOException("Cannot reserve full-size native path queue.");
    }

    private readonly int width, mid;
    private readonly string dir;
    private IDisposable sections;
    private readonly int[,] starts;
    private GroundOrderProbe(string dir, int width)
    {
        this.dir=dir; this.width=width; mid=width/2;
        starts=new int[,] {{mid-65,mid-26},{mid-125,mid+95},{mid+75,mid-115},
                            {mid+75,mid+115},{mid+185,mid-55},{mid+185,mid+55}};
    }

    internal static void Run(string directory, int width, string phase)
    {
        var probe = new GroundOrderProbe(directory, width);
        switch (phase)
        {
            case "write": probe.Write(); break;
            case "paint": probe.Write(true); break;
            case "editor": probe.ReadResources(true); break;
            case "play": probe.ReadResources(false); break;
            case "saved": probe.ReadSavedResources(); break;
            case "march": probe.March(); break;
            case "reload": probe.Resume(); break;
            default: throw new ArgumentException("Unknown ground order phase " + phase);
        }
    }
    private E.LoadMapReturnData Init(int size)
    {
        E.LoadMapReturnData info=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(size,0,false,true,(byte*)&info);
        if(info.errorCode!=1 || info.mapSize!=size) throw new IOException("Cannot initialize editor.");
        if(width>800 && sections==null)
        {
            Tick();
            var runtime=WideRuntime.Open(Path.Combine(dir,"wide-runtime.bin"));
            ReserveQueue();
            sections=new WideMapSections(runtime.Layer);
        }
        return info;
    }
    private byte[] PathBytes(string filename) {return Encoding.Unicode.GetBytes(Path.Combine(dir,filename));}
    private void Save(string filename,bool map)
    {
        byte[] path=PathBytes(filename);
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
        return d;
    }
    private static int Offset(int x,int y)
    {
        E.LogicDebugInfo d=new E.LogicDebugInfo(); E.DLL_GetLayerDebug(x,y,(byte*)&d); return d.mapOfset;
    }
    private void Write(bool resources = false)
    {
        Init(width); E.DLL_SetMPRandSeed(42); Tick();
        // Both calls are safe on the unpatched build. Refuse to issue any
        // actions beyond the stock row table until lookup is demonstrably wide.
        if(width>800 && Offset(900,399)==Offset(100,400))
            throw new InvalidDataException("1600 blocked before keep placement: (900,399) aliases (100,400).");
        for(int i=0;i<6;i++)
        {
            E.DLL_SetEditorPlayer(i+1); Stamp(60,starts[i,0],starts[i,1],i+1);
            if(width>800) Console.WriteLine("Editor submitted seat {0} at ({1},{2}).",i+1,starts[i,0],starts[i,1]);
        }
        if(width>800) CheckKeeps("Editor placement");
        E.DLL_SetEditorPlayer(1);
        for(int n=0;n<4;n++) Stamp((int)Enums.eMappers.MAPPER_PEOPLE_ARCHERS,starts[0,0]+10+n,starts[0,1]+16,1);
        CheckArchers(new Battlefield());
        if (resources)
        {
            var brushes = new ResourceBrushProbe(width, starts);
            brushes.Paint();
            brushes.Verify("After painting");
        }
        Save("six-keeps.map",true);
    }
    private void Stamp(int tool,int x,int y,int seat)
    {
        E.DLL_StartMapAction(tool); E.DLL_MapAction(tool,x,y,0,seat,false,false,1);
        E.DLL_MapAction(tool,x,y,0,seat,false,false,3); Tick();
    }
    private void Register()
    {
        var setup=E.initMultiplayerGame(true,new byte[0]);
        for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<6?i:-10;
        setup.advanced_skirmish_options=1; setup.starting_goods_level=3;
        setup.fairness=3; setup.autosave=0; setup.advopt_pre_build=0;
        E.setMultiplayerStartingData(setup); E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Crossing test",1,true,-1);
        for(int i=2;i<=6;i++) E.RegisterSkirmishUser(i,0,0,i<=2?1:2);
    }
    private void CheckKeeps(string when)
    {
        var keeps=new Battlefield().Buildings().Where(b=>b.Type>=40 && b.Type<=44).ToList();
        int n=0;
        for(int seat=1;seat<=6;seat++)
            if(keeps.Count(b=>b.Owner==seat && Math.Abs(b.X-starts[seat-1,0])<=5 &&
                Math.Abs(b.Y-starts[seat-1,1])<=5)==1) n++;
        Console.WriteLine("{0}: {1}/6 occupied keeps at the requested world coordinates.",when,n);
        if(n!=6) throw new InvalidDataException("Missing or misplaced keep. Live seats: "+string.Join("; ",
            keeps.Select(b=>b.Owner+"@"+b.X+","+b.Y)));
    }

    private Soldier[] CheckArchers(Battlefield board)
    {
        var archers = board.Army().Where(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_ARCHER)
            .OrderBy(u => u.Id).ToArray();
        if (archers.Length != 4 || archers.Any(u => u.X >= mid))
            throw new InvalidDataException("Expected four player archers west of the crossing.");
        return archers;
    }

    private void OpenSkirmish()
    {
        Init(160);
        Load("six-keeps.map", true);
        Register();
        byte[] path = PathBytes("six-keeps.map"), name = Encoding.Unicode.GetBytes("six-keeps.map");
        E.LoadMapReturnData result = new E.LoadMapReturnData();
        fixed (byte* p = path, n = name)
            E.DLL_LoadMapToPlay(-1,p,path.Length,(byte*)&result,false,n,name.Length,false,-1,0,false);
        if (result.errorCode != 1 || result.mapSize != width || result.multiplayerMap != 1)
            throw new IOException("Skirmish launch failed.");
        E.StartMultiplayerGame(false);
        E.DLL_SetMPRandSeed(42);
        if (width > 800) RebuildNavigation();
        for (int i = 0; i < 110; i++) Tick();
        CheckKeeps("Skirmish after reopening the map");
    }

    private void ReadResources(bool editor)
    {
        if (editor)
        {
            Init(160);
            Load("six-keeps.map", true);
            Tick();
            CheckKeeps("Editor reload");
        }
        else OpenSkirmish();
        var brushes = new ResourceBrushProbe(width, starts);
        brushes.Verify(editor ? "Editor reload" : "Skirmish startup");
        if (!editor)
        {
            brushes.VerifyResourceScan();
            Save("six-keeps.sav", false);
        }
    }

    private void ReadSavedResources()
    {
        Init(160);
        Register();
        Load("six-keeps.sav", false);
        Tick();
        CheckKeeps("Skirmish save reload");
        new ResourceBrushProbe(width, starts).Verify("Skirmish save reload");
    }

    private void March()
    {
        OpenSkirmish();
        var board = new Battlefield();
        var archers = CheckArchers(board);
        int tx = mid + 26, ty = mid - 6;
        Console.WriteLine("Ground right-click to ({0},{1}) from {2}", tx, ty,
            string.Join(" ", archers.Select(u => "(" + u.X + "," + u.Y + ")")));
        E.LogicDebugInfo cell = new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(tx, ty, (byte*)&cell);
        if (((int*)&cell)[30] != 255) throw new InvalidDataException("Destination must have eight open links.");

        int[] ids = archers.Select(u => u.Id).ToArray();
        fixed (int* group = ids)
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
        var serials = archers.ToDictionary(u => u.Id, u => u.Serial);
        var previous = archers.ToDictionary(u => u.Id, u => u);
        var assigned = new Dictionary<int,int[]>();
        var crossed = new HashSet<int>();
        for (int tick = 0; tick < 3600; tick++)
        {
            Tick();
            if (tick == 0 || tick == 100)
            {
                byte* manager = (byte*)GameBuild.RequireSupportedModule() + 0x67e8400;
                foreach (var archer in archers)
                {
                    byte* slot = manager + archer.Id * 0x490;
                    int x = *(short*)(slot + 0x744), y = *(short*)(slot + 0x746);
                    int steps = *(short*)(slot + 0x754);
                    if (Math.Abs(x - tx) > 1 || Math.Abs(y - ty) > 1 || steps <= 0)
                        throw new InvalidDataException(string.Format(
                            "Tick {0}: archer {1} targets ({2},{3}) with {4} steps.", tick, archer.Id, x, y, steps));
                    if (tick == 0) assigned.Add(archer.Id, new int[] {x,y});
                    else if (x != assigned[archer.Id][0] || y != assigned[archer.Id][1])
                        throw new InvalidDataException("Formation target changed before arrival.");
                    Console.WriteLine("Tick {0}: archer {1} targets ({2},{3}) with {4} steps.", tick, archer.Id, x,y,steps);
                }
                if (assigned.Values.Select(p => p[1]*width+p[0]).Distinct().Count() != ids.Length ||
                    !assigned.Values.Any(p => p[0] == tx && p[1] == ty))
                    throw new InvalidDataException("Expected four distinct positions including the clicked tile.");
            }
            if (tick % 4 != 0) continue;
            var living = board.Army().Where(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_ARCHER &&
                serials.ContainsKey(u.Id) && serials[u.Id] == u.Serial).ToArray();
            if (living.Length != ids.Length) throw new InvalidDataException("Lost a tracked archer.");
            foreach (var u in living)
            {
                Soldier last = previous[u.Id];
                if (last.Distance(u.X, u.Y) > 4) throw new InvalidDataException("Archer jumped between samples.");
                if (last.X < mid && u.X >= mid) crossed.Add(u.Id);
                previous[u.Id] = u;
            }
            if (crossed.Count != ids.Length || living.Any(u => u.Distance(assigned[u.Id][0], assigned[u.Id][1]) != 0))
                continue;

            Console.WriteLine("All four archers crossed x={0} and reached their formation tiles by tick {1}.", mid, tick+1);
            CheckKeeps("After the crossing");
            Save("six-keeps.sav", false);
            File.WriteAllLines(Path.Combine(dir,"soldiers.txt"), living.Select(u => u.Id+" "+u.Serial+" "+u.X+" "+u.Y));
            return;
        }
        throw new InvalidDataException("Four archers did not reach the assigned formation.");
    }
    private void Resume()
    {
        Init(160);
        Register();
        Load("six-keeps.sav",false);
        Tick();
        CheckKeeps("Reloaded match");
        var board = new Battlefield();
        var army = board.Army().Where(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_ARCHER).ToArray();
        string[] saved = File.ReadAllLines(Path.Combine(dir,"soldiers.txt"));
        if (saved.Length != 4) throw new InvalidDataException("Expected four saved archer identities.");
        foreach (string line in saved)
        {
            string[] fields = line.Split(' ');
            if (!army.Any(u => u.Id == int.Parse(fields[0]) && u.Serial == uint.Parse(fields[1]) &&
                u.X >= mid && u.X == int.Parse(fields[2]) && u.Y == int.Parse(fields[3])))
                throw new InvalidDataException("Reload changed an archer identity or formation position.");
        }
        Console.WriteLine("Reloaded the same four living archers on their exact formation tiles.");
    }
}
