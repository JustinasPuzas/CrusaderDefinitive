using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Crusader.Game;
using E = EngineInterface;

// Disposable single-thread process only. All native edits are private to it.
// A production plugin cannot switch these process-wide operands during play.
internal sealed unsafe class WideRuntime
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr hint, UIntPtr bytes, uint flags, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtect(IntPtr address, UIntPtr bytes, uint protection, out uint original);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void Build(IntPtr owner);

    internal bool HasWallPlacement { get; private set; }
    private readonly byte* image;
    private readonly Dictionary<int, IntPtr> layers = new Dictionary<int, IntPtr>();
    private readonly Dictionary<int, int> sizes = new Dictionary<int, int>();
    private readonly List<KeyValuePair<int,int>> builderFields = new List<KeyValuePair<int,int>>();
    private readonly IntPtr grid;
    private readonly int* neighbors;
    private readonly byte* coarse;
#if WIDE3200
    internal const int Width = 3200;
#else
    internal const int Width = 1600;
#endif
    private const int Manager = 0x405edb0, Header = 0x3a11dc0;
    private static IntPtr reservedArena;
    private static string reservedPlan;

    // WinForms and sockets can load libraries into the wide battlefield's address range.
    // Reserve it as soon as the game library is loaded, before opening the tactical window.
    internal static void ReserveArena(string plan)
    {
        if(TryReserveArena(plan)) return;
        string alternative=Path.Combine(Path.GetDirectoryName(plan),"wide-runtime-alt.bin");
        if(File.Exists(alternative) && TryReserveArena(alternative)) return;
        throw new IOException("Could not reserve the wide battlefield's memory.");
    }
    private static bool TryReserveArena(string plan)
    {
        using(var reader=new BinaryReader(File.OpenRead(plan))) {
            if(System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8))!="CLWIDE01" || reader.ReadInt32()!=Width)
                throw new InvalidDataException("Wrong relocation plan.");
            int offset=reader.ReadInt32(),bytes=reader.ReadInt32();
            IntPtr address=IntPtr.Add(GameBuild.RequireSupportedModule(),offset);
            if(VirtualAlloc(address,(UIntPtr)(uint)bytes,0x3000,4)!=address) return false;
            reservedArena=address;
            reservedPlan=plan;
            return true;
        }
    }

    internal WideRuntime(string plan)
    {
        image = (byte*)GameBuild.RequireSupportedModule();
        using (var reader = new BinaryReader(File.OpenRead(reservedPlan ?? plan)))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "CLWIDE01" ||
                reader.ReadInt32() != Width) throw new InvalidDataException("Wrong relocation plan.");
            int arena = reader.ReadInt32(), bytes = reader.ReadInt32();

            grid = (IntPtr)(image + reader.ReadInt32());
            reader.ReadInt32(); // Scratch lives in the same arena.
            var target = (IntPtr)(image + arena);
            if (reservedArena != target && VirtualAlloc(target, (UIntPtr)(uint)bytes, 0x3000, 4) != target)
                throw new IOException("The private engine arena is unavailable.");
            reservedArena=IntPtr.Zero;
            reservedPlan=null;
            int count = reader.ReadInt32();
            for (int i=0; i<count; i++)
            {
                int stock = reader.ReadInt32();
                layers.Add(stock, (IntPtr)(image+reader.ReadInt32()));
                sizes.Add(stock, reader.ReadInt32());
            }
            int end=0;
            foreach(var entry in sizes)
            {
                int offset=(int)((byte*)layers[entry.Key]-image);
                end=Math.Max(end,offset+((entry.Value+4095)&~4095));
            }
            neighbors=(int*)(image+end);
            coarse=image+arena+bytes-(Width/5)*(Width/5)*56;
            int edits = reader.ReadInt32();
            var sites = new int[edits];
            var values = new int[edits];
            for (int i=0; i<edits; i++)
            {
                sites[i] = reader.ReadInt32();
                int stock=reader.ReadInt32();
                if (*(int*)(image+sites[i]) != stock)
                    throw new InvalidDataException("Wrong native bytes at RVA " + sites[i].ToString("X"));
                values[i] = reader.ReadInt32();
                int site=sites[i];
                if(site==0x545dd) HasWallPlacement=true; // Expanded AIV curtain placement.
                if ((site>=0x4bc10 && site<0x4c192) || (site>=0x50190 && site<0x50217) ||
                    (site>=0x59a90 && site<0x59b47))
                    builderFields.Add(new KeyValuePair<int,int>(site,stock));
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("Trailing relocation data.");
            WriteCode(delegate { for (int i=0; i<edits; i++) *(int*)(image+sites[i]) = values[i]; });
            Console.WriteLine("Bound {0} operands and {1} world layer buffers.", edits, count);
        }
    }

    private void WriteCode(Action write)
    {
        uint previous, ignored;
        var code=(IntPtr)(image+0x1000);
        var length=(UIntPtr)0x20900cU;
        if (!VirtualProtect(code,length,0x40,out previous)) throw new IOException("Cannot patch private code pages.");
        try { write(); }
        finally
        {
            if (!VirtualProtect(code,length,previous,out ignored) ||
                !FlushInstructionCache(new IntPtr(-1),code,length))
                throw new IOException("Cannot seal private engine code.");
        }
    }

    // Suitable for WideMapSections(Func<int,int,IntPtr>) when both are bound
    // in the same disposable process. Missing or undersized layers fail closed.
    internal IntPtr Layer(int stockRva, int requiredBytes)
    {
        if (!sizes.ContainsKey(stockRva) || requiredBytes > sizes[stockRva])
            throw new InvalidDataException("Unsupported layer " + stockRva.ToString("X"));
        return layers[stockRva];
    }

    private void Call(int rva, IntPtr owner)
    {
        ((Build)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+rva),typeof(Build)))(owner);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int UpdateNavigationCell(IntPtr context, int y, int packed);

    // Use the engine's terrain/structure/neighbor tests to construct the
    // navigation links for every interior tile of the new flat world.
    private void InitializeNavigation()
    {
        var update=(UpdateNavigationCell)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0xd86f0),typeof(UpdateNavigationCell));
        IntPtr context=(IntPtr)(image+0x60ad660);
        byte* links=(byte*)Layer(0x51890d0,Width*(Width/2+1));
        short* components=(short*)Layer(0x50ec690,2*Width*(Width/2+1));
        uint* flags=(uint*)Layer(0x48f71b0,4*Width*(Width/2+1));
        int packed=0;
        for(int y=0;y<Width;y++)
        {
            int length=2*Math.Min(y+1,Width-y);
            for(int i=0;i<length;i++,packed++)
            {
                if((flags[packed]&0x30)!=0) continue;
                update(context,y,packed);
                // A fresh blank map has one connected walkable component.
                // Component maintenance on non-flat or edited maps is a separate path.
                if (links[packed]!=0) components[packed]=1;
            }
        }
    }

    private static int Bias(int y)
    {
        int row = Math.Min(y+1,Width-y);
        int start = y<=Width/2 ? y*(y+1) : Width*(Width/2+1)-(Width-y)*(Width-y+1);
        return start-(Width/2-row);
    }

    private static int Expected(int x, int y)
    {
        int length = 2 * Math.Min(y+1, Width-y);
        if (x < (Width-length)/2 || x >= (Width+length)/2) return -1;
        int top = y <= Width/2 ? y*(y+1) :
            Width*(Width/2+1) - (Width-y)*(Width-y+1);
        return top + x - (Width-length)/2;
    }

    internal static WideRuntime Open(string plan)
    {
        var rt = new WideRuntime(plan);
        rt.Call(0x4bc10,rt.grid);
        rt.Call(0x59a90,(IntPtr)(rt.image+Manager));
        rt.Call(0x50190,rt.grid);
        // Native load calls these builders again with the original stock object.
        // Revert the temporary builder widths before any ordinary engine call.
        rt.WriteCode(delegate
        {
            foreach (var field in rt.builderFields) *(int*)(rt.image+field.Key)=field.Value;
        });
        // Packed neighbor deltas in N, NE, E, SE, S, SW, W, NW order.
        for (int y=0; y<Width; y++)
        {
            int here=Bias(y), above=Bias(y-1)-here, below=Bias(y+1)-here;
            int* n=rt.neighbors+y*8;
            n[0]=above; n[1]=above+1; n[2]=1; n[3]=below+1;
            n[4]=below; n[5]=below-1; n[6]=-1; n[7]=above-1;
        }
        // The stock coarse-grid flood skips explicit bounds checks in an
        // interior cell. Set the native edge flag on the expanded perimeter.
        int side=Width/5;
        for(int i=0;i<side;i++)
        {
            rt.coarse[(i*side)*48+16]=1;
            rt.coarse[(i*side+side-1)*48+16]=1;
            rt.coarse[i*48+16]=1;
            rt.coarse[((side-1)*side+i)*48+16]=1;
        }
        rt.InitializeNavigation();
        return rt;
    }

    private sealed class ProbeClock : NativeMapSession { internal void Step() { Tick(); } }

    internal static void Prove(string work)
    {
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(Width,0,false,true,(byte*)&data);
        if(data.mapSize != Width || data.errorCode != 1) throw new IOException("Editor init failed.");
        var clock = new ProbeClock();
        clock.Step();
        var rt = Open(Path.Combine(work,"wide-runtime.bin"));
        int far=Expected(1520,800);
        byte* links=(byte*)rt.Layer(0x51890d0,far+1);
        short* components=(short*)rt.Layer(0x50ec690,2*(far+1));
        if (links[far]!=255 || components[far]!=1 || links[0]!=0)
            throw new IOException("Native flat terrain navigation failed.");
        Console.WriteLine("Open ground at (1520,800) has eight links and component 1; the map edge is closed.");
        int[,] points = {{900,399},{100,400},{800,800},{1520,800},{799,800},{20,801},{800,1560}};
        for (int i=0; i<points.GetLength(0); i++)
        {
            int x=points[i,0], y=points[i,1], expected=Expected(x,y);
            E.LogicDebugInfo tile = new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(x,y,(byte*)&tile);
            // The debug export itself does not bounds-check x against the
            // diamond. The former alias lies outside the new diamond.
            if(expected>=0 && tile.mapOfset!=expected) throw new IOException("Incorrect inspector row.");
            Console.WriteLine("Native inspector ({0},{1}) -> {2} (inside={3}).",x,y,tile.mapOfset,expected>=0);
        }
        // A normal non-constructing hover passes through DLL_MapAction. The
        // header records its native packed candidate before dispatch.
        E.DLL_StartMapAction(19);
        E.DLL_MapAction(19,900,399,1,1,false,false,0);
        int candidate = *(int*)(rt.image+Header+0x14);
        if (candidate!=Expected(900,399)) throw new IOException("Native action still aliases: " + candidate);
        int[,] strokes={{900,399},{799,800},{800,800},{1520,800},{800,1560}};
        for (int i=0; i<strokes.GetLength(0); i++)
        {
            int x=strokes[i,0], y=strokes[i,1];
            E.LogicDebugInfo before=new E.LogicDebugInfo(), after=new E.LogicDebugInfo(), adjacent=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(x,y,(byte*)&before);
            E.DLL_MapAction(19,x,y,1,1,false,false,1);
            clock.Step();
            E.DLL_GetLayerDebug(x,y,(byte*)&after);
            E.DLL_GetLayerDebug(x+1,y,(byte*)&adjacent);
            if (before.logic2_layer!=0 || after.logic2_layer!=16 || adjacent.logic2_layer!=0)
                throw new IOException("Native grass click failed at ("+x+","+y+").");
            Console.WriteLine("Native grass press and tick at ({0},{1}): 0 -> 16, adjacent tile remained 0.",x,y);
        }
        int[,] starts={{735,774},{675,895},{875,685},{875,915},{985,745},{985,855}};
        for (int i=0; i<6; i++)
        {
            int x=starts[i,0], y=starts[i,1], seat=i+1;
            E.DLL_SetEditorPlayer(seat);
            E.DLL_StartMapAction(60);
            E.DLL_MapAction(60,x,y,0,seat,false,false,1);
            E.DLL_MapAction(60,x,y,0,seat,false,false,3);
            clock.Step();
            var keep=new Battlefield().Buildings().Find(b=>b.Owner==seat && b.Type>=40 && b.Type<=44 &&
                Math.Abs(b.X-x)<=5 && Math.Abs(b.Y-y)<=5);
            if(keep==null) throw new IOException("Missing keep for seat " + seat);
            Console.WriteLine("Seat {0} has a keep at ({1},{2}).",seat,x,y);
        }
        E.DLL_SetEditorPlayer(1);
        int tool=(int)Enums.eMappers.MAPPER_PEOPLE_ARCHERS;
        for (int n=0; n<4; n++)
        {
            int x=745+n,y=790;
            E.DLL_StartMapAction(tool);
            E.DLL_MapAction(tool,x,y,0,1,false,false,1);
            E.DLL_MapAction(tool,x,y,0,1,false,false,3);
            clock.Step();
        }
        var archers=new Battlefield().Army().FindAll(u=>u.Owner==1 &&
            u.Type==(int)Enums.eChimps.CHIMP_TYPE_ARCHER && u.Y==790 && u.X>=745 && u.X<=748);
        if (archers.Count!=4) throw new IOException("Four archer stamps failed to become live units.");
        Console.WriteLine("Four native archers are present west of x=800.");
        Console.WriteLine("Native mapper candidate at (900,399) = {0}.",candidate);
    }
}
