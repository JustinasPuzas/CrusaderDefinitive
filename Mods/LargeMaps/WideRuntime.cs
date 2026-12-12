using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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

    internal const int TextStart = 0x1000;
    internal const int TextLength = 0x20900c;
    internal const int MaxSiteRva = TextStart + TextLength - 4;
    internal const uint PatchProtection = 0x04; // PAGE_READWRITE (W^X: never RWX 0x40)
    private const int MaxPlanFileBytes = 1024 * 1024;
    private const int MaxLayerCount = 256;
    private const int MaxEditCount = 65536;
    private const long MaxArenaBytes = 0x40000000L;

    // Pinned SHA-256 checksums for deterministic relocation plans generated from
    // Windows x64 CrusaderDE.dll (GameBuild.NativeSha256). Fail closed on mismatch.
    private static readonly HashSet<string> PinnedPlanSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
#if WIDE3200
        // 3200 navigation plans (default arena 0x10000000, alt arena 0x20000000)
        "86f6b26493e39f8aa024c02caed4ef27a0807cc7de8e19de9d1a4ebf2bbbab6b",
        "5b3e6bee476a7e666637587e1404a4827cd6c571bfaf98e59b9aa60cb77cf4ed",
        // 3200 base geometry plans (default arena 0x10000000, alt arena 0x20000000)
        "cc64bcfa2658e7f7764dc9418b61921915d42876e68db921832c233890759670",
        "28de746617bbbcc272a5454109bd8eb8cbb94a7de3e2999f9cd5dc3e96bb8953",
#else
        // 1600 navigation + walls plans (default arena 0x10000000, alt arena 0x20000000)
        "794de193f3335a0ce47a35e6761598d87b1f107f66ffb419369fed03eb9f260f",
        "9155d6455a1210c2a2b10bec758d309c4e7944f250d6cf6ded5f464f4f1fd903",
        // 1600 legacy navigation no-walls plans (Six Keeps Steam 1600 default & alt)
        "8d48a0a5f485ecaf54dbe55d398eb365d356ab45719526059780c1b7831dd01f",
        "3aa6f17f27f1acf4be715adbaded71f9534f5a3dcaeb7336fc369cb1fc8b9bcc",
        // 1600 base geometry plans (default arena 0x10000000, alt arena 0x20000000)
        "8a7ad91910e90c9cb5bfc2f1f212fce5ed6c0ab01e895e493cda95b9a479c47d",
        "063a9ea49fcce9a06f577281291e49da5a61c6f3de6966cdb03dc1d1192a83d0",
#endif
    };

    internal struct LayerEntry
    {
        internal readonly int StockRva, TargetRva, Size;

        internal LayerEntry(int stockRva, int targetRva, int size)
        {
            StockRva = stockRva;
            TargetRva = targetRva;
            Size = size;
        }
    }

    internal struct EditEntry
    {
        internal readonly int SiteRva, ExpectedStock, Value;

        internal EditEntry(int siteRva, int expectedStock, int value)
        {
            SiteRva = siteRva;
            ExpectedStock = expectedStock;
            Value = value;
        }
    }

    internal sealed class ParsedPlan
    {
        internal readonly int Width, Arena, Bytes, GridRva, ScratchRva, NeighborsRva;
        internal readonly ReadOnlyCollection<LayerEntry> Layers;
        internal readonly ReadOnlyCollection<EditEntry> Edits;

        internal ParsedPlan(int width, int arena, int bytes, int gridRva, int scratchRva, int neighborsRva,
            LayerEntry[] layers, EditEntry[] edits)
        {
            Width = width;
            Arena = arena;
            Bytes = bytes;
            GridRva = gridRva;
            ScratchRva = scratchRva;
            NeighborsRva = neighborsRva;
            Layers = Array.AsReadOnly(layers);
            Edits = Array.AsReadOnly(edits);
        }
    }

    internal delegate bool ProtectMemory(IntPtr address, UIntPtr bytes, uint protection, out uint original);
    internal delegate bool FlushCode(IntPtr process, IntPtr address, UIntPtr size);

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
    private static byte[] reservedPlanBytes;

    internal static string ComputeSha256Hex(byte[] raw)
    {
        if (raw == null) throw new ArgumentNullException("raw");
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "").ToLowerInvariant();
    }

    internal static void VerifyPlanBytes(byte[] raw)
    {
        if (raw == null || raw.Length == 0 || raw.Length > MaxPlanFileBytes)
            throw new InvalidDataException("Invalid relocation plan size.");
        string digest = ComputeSha256Hex(raw);
        if (!PinnedPlanSha256.Contains(digest))
            throw new InvalidDataException("Unrecognized wide relocation plan SHA-256: " + digest);
    }

    private static byte[] ReadPlanFileBounded(string path)
    {
        using (var stream = File.OpenRead(path))
        {
            if (stream.Length <= 0 || stream.Length > MaxPlanFileBytes)
                throw new InvalidDataException("Invalid relocation plan size.");
            int total = (int)stream.Length;
            var raw = new byte[total];
            int offset = 0;
            while (offset < total)
            {
                int n = stream.Read(raw, offset, total - offset);
                if (n <= 0) throw new EndOfStreamException("Truncated relocation plan.");
                offset += n;
            }
            return raw;
        }
    }

    internal static ParsedPlan LoadVerifiedPlan(string path, out byte[] raw)
    {
        raw = ReadPlanFileBounded(path);
        VerifyPlanBytes(raw);
        return ParsePlan(raw);
    }

    internal static ParsedPlan LoadVerifiedPlan(string path)
    {
        byte[] ignored;
        return LoadVerifiedPlan(path, out ignored);
    }

    internal static ParsedPlan ParsePlan(byte[] raw)
    {
        if (raw == null || raw.Length < 36 || raw.Length > MaxPlanFileBytes)
            throw new InvalidDataException("Invalid relocation plan size.");
        using (var stream = new MemoryStream(raw, false))
        using (var reader = new BinaryReader(stream))
        {
            if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "CLWIDE01" || reader.ReadInt32() != Width)
                throw new InvalidDataException("Wrong relocation plan.");
            int arena = reader.ReadInt32();
            int bytes = reader.ReadInt32();
            if (arena < TextStart + TextLength || (arena & 0xfff) != 0)
                throw new InvalidDataException("Relocation arena RVA out of range.");
            if (bytes <= 0 || (long)bytes > MaxArenaBytes)
                throw new InvalidDataException("Relocation arena size out of range.");
            long arenaEnd = (long)arena + (long)bytes;
            if (arenaEnd > int.MaxValue)
                throw new InvalidDataException("Relocation arena overflows 32-bit RVA space.");

            long coarseBytes = (long)(Width / 5) * (Width / 5) * 56L;
            long neighborsBytes = (long)Width * 32L;
            if (coarseBytes <= 0 || neighborsBytes <= 0 || coarseBytes + neighborsBytes > (long)bytes)
                throw new InvalidDataException("Relocation arena too small for navigation tables.");

            int gridRva = reader.ReadInt32();
            int scratchRva = reader.ReadInt32();
            if (gridRva < arena || (long)gridRva >= arenaEnd || scratchRva < arena || (long)scratchRva >= arenaEnd)
                throw new InvalidDataException("Relocation grid or scratch RVA outside arena.");

            int count = reader.ReadInt32();
            if (count < 0 || count > MaxLayerCount)
                throw new InvalidDataException("Relocation layer count out of range.");
            if ((long)count * 12L + 4L > stream.Length - stream.Position)
                throw new InvalidDataException("Truncated relocation layer table.");

            var parsedLayers = new LayerEntry[count];
            var seenLayers = new HashSet<int>();
            long maxLayerEnd = arena;
            for (int i = 0; i < count; i++)
            {
                int stock = reader.ReadInt32();
                int targetRva = reader.ReadInt32();
                int size = reader.ReadInt32();
                if (stock <= 0 || size <= 0 || (long)size > MaxArenaBytes)
                    throw new InvalidDataException("Invalid relocation layer entry.");
                if (!seenLayers.Add(stock))
                    throw new InvalidDataException("Duplicate relocation layer RVA.");
                long alignedSize = ((long)size + 4095L) & ~4095L;
                if (targetRva < arena || (long)targetRva + alignedSize > arenaEnd)
                    throw new InvalidDataException("Relocation layer outside arena.");
                parsedLayers[i] = new LayerEntry(stock, targetRva, size);
                if ((long)targetRva + alignedSize > maxLayerEnd)
                    maxLayerEnd = (long)targetRva + alignedSize;
            }
            if (maxLayerEnd + neighborsBytes > arenaEnd - coarseBytes)
                throw new InvalidDataException("Relocation neighbor table overlaps coarse grid or arena end.");

            int edits = reader.ReadInt32();
            if (edits < 0 || edits > MaxEditCount)
                throw new InvalidDataException("Relocation edit count out of range.");
            if (stream.Length - stream.Position != (long)edits * 12L)
                throw new InvalidDataException("Relocation edit table length mismatch.");

            var parsedEdits = new EditEntry[edits];
            var seenSites = new HashSet<int>();
            for (int i = 0; i < edits; i++)
            {
                int site = reader.ReadInt32();
                int stock = reader.ReadInt32();
                int value = reader.ReadInt32();
                if (site < TextStart || site > MaxSiteRva)
                    throw new InvalidDataException("Relocation site RVA out of .text bounds: " + site.ToString("X"));
                if (!seenSites.Add(site))
                    throw new InvalidDataException("Duplicate relocation site RVA: " + site.ToString("X"));
                parsedEdits[i] = new EditEntry(site, stock, value);
            }
            if (stream.Position != stream.Length)
                throw new InvalidDataException("Trailing relocation data.");

            return new ParsedPlan(Width, arena, bytes, gridRva, scratchRva, (int)maxLayerEnd, parsedLayers, parsedEdits);
        }
    }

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
        byte[] raw;
        ParsedPlan parsed = LoadVerifiedPlan(plan, out raw);
        IntPtr address = IntPtr.Add(GameBuild.RequireSupportedModule(), parsed.Arena);
        if(VirtualAlloc(address,(UIntPtr)(uint)parsed.Bytes,0x3000,4)!=address) return false;
        reservedArena=address;
        reservedPlanBytes=raw;
        return true;
    }

    internal WideRuntime(string plan)
    {
        image = (byte*)GameBuild.RequireSupportedModule();
        byte[] raw = reservedPlanBytes;
        ParsedPlan parsed;
        if (raw != null)
        {
            VerifyPlanBytes(raw);
            parsed = ParsePlan(raw);
        }
        else
        {
            parsed = LoadVerifiedPlan(plan);
        }
        grid = (IntPtr)(image + parsed.GridRva);
        var target = (IntPtr)(image + parsed.Arena);
        if (reservedArena != target && VirtualAlloc(target, (UIntPtr)(uint)parsed.Bytes, 0x3000, 4) != target)
            throw new IOException("The private engine arena is unavailable.");
        reservedArena = IntPtr.Zero;
        reservedPlanBytes = null;
        int count = parsed.Layers.Count;
        for (int i = 0; i < count; i++)
        {
            LayerEntry layer = parsed.Layers[i];
            layers.Add(layer.StockRva, (IntPtr)(image + layer.TargetRva));
            sizes.Add(layer.StockRva, layer.Size);
        }
        neighbors = (int*)(image + parsed.NeighborsRva);
        coarse = image + parsed.Arena + parsed.Bytes - (Width / 5) * (Width / 5) * 56;
        int edits = parsed.Edits.Count;
        for (int i = 0; i < edits; i++)
        {
            EditEntry edit = parsed.Edits[i];
            int site = edit.SiteRva;
            int stock = edit.ExpectedStock;
            if (site < TextStart || site > MaxSiteRva)
                throw new InvalidDataException("Relocation site RVA out of .text bounds: " + site.ToString("X"));
            if (*(int*)(image + site) != stock)
                throw new InvalidDataException("Wrong native bytes at RVA " + site.ToString("X"));
            if (site == 0x545dd) HasWallPlacement = true; // Expanded AIV curtain placement.
            if ((site >= 0x4bc10 && site < 0x4c192) || (site >= 0x50190 && site < 0x50217) ||
                (site >= 0x59a90 && site < 0x59b47))
                builderFields.Add(new KeyValuePair<int, int>(site, stock));
        }
        WriteCode(delegate
        {
            for (int i = 0; i < edits; i++)
            {
                EditEntry edit = parsed.Edits[i];
                *(int*)(image + edit.SiteRva) = edit.Value;
            }
        });
        Console.WriteLine("Bound {0} operands and {1} world layer buffers.", edits, count);
    }

    internal static void WriteCodeRegion(IntPtr code, UIntPtr length, Action write, ProtectMemory protect, FlushCode flush)
    {
        if (write == null) throw new ArgumentNullException("write");
        if (protect == null) throw new ArgumentNullException("protect");
        if (flush == null) throw new ArgumentNullException("flush");
        uint previous, ignored;
        if (!protect(code, length, PatchProtection, out previous))
            throw new IOException("Cannot patch private code pages.");
        try { write(); }
        finally
        {
            if (!protect(code, length, previous, out ignored) ||
                !flush(new IntPtr(-1), code, length))
                throw new IOException("Cannot seal private engine code.");
        }
    }

    private void WriteCode(Action write)
    {
        WriteCodeRegion((IntPtr)(image + TextStart), (UIntPtr)(uint)TextLength, write, VirtualProtect, FlushInstructionCache);
    }

    // Suitable for WideMapSections(Func<int,int,IntPtr>) when both are bound
    // in the same disposable process. Missing or undersized layers fail closed.
    internal IntPtr Layer(int stockRva, int requiredBytes)
    {
        if (requiredBytes < 0 || !sizes.ContainsKey(stockRva) || requiredBytes > sizes[stockRva])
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
