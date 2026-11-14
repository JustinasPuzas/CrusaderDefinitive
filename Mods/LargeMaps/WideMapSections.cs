using System;
using System.IO;
using System.Runtime.InteropServices;
using Crusader.Game;

// DE 2.8.2 has distinct descriptors for legacy and full-size saves. Only the
// full-size packed sections below use the world tile count on this build.
internal sealed unsafe class WideMapSections : IDisposable
{
    internal const int Width = 1600;
    internal const int StockCells = 320800;
    internal const int Cells = Width * (Width / 2 + 1);
    // Descriptor RVA, section ID, stock layer RVA, serialized bytes per packed tile.
    private static readonly int[,] Layers = {
        {0x336d30, 3003, 0x48f71b0, 4},  // terrain flags
        {0x336d48, 3037, 0x4a312b0, 1},  // ground surface
        {0x336d60, 3043, 0x4e79d90, 1},
        {0x336d78, 3004, 0x4ace010, 2},  // vegetation
        {0x336d90, 3020, 0x5001730, 1},
        {0x336da8, 3036, 0x504fc50, 2},
        {0x336dc0, 3005, 0x4ddd350, 1},
        {0x336dd8, 3045, 0x4e2b870, 1},
        {0x336df0, 3006, 0x4f167d0, 1},
        {0x336e08, 3007, 0x4f64cf0, 2},
        {0x336e20, 3008, 0x485a770, 2},
        {0x336e38, 3009, 0x46848b0, 2},
        {0x336e50, 3010, 0x4c559b0, 2},  // troops
        {0x336e68, 3030, 0x51890d0, 1},
        {0x336e80, 3026, 0x4cf23f0, 2},
        {0x336e98, 3118, 0x4d8ee30, 1},
        {0x336eb0, 3012, 0x4b6aa50, 2},  // structures
        {0x336ec8, 3021, 0x50ec690, 2},  // path components
        {0x336ee0, 3049, 0x4c07490, 1},
        {0x336ef8, 3028, 0x535ef90, 1},
        {0x336f10, 3029, 0x53ad4b0, 1},
        {0x336f70, 3101, 0x5cdae70, 1},
        {0x337768, 3103, 0x53fb9d0, 1},
        {0x337780, 3104, 0x5449ef0, 1},
        // 3105 is the disabled legacy equivalent of 4105 on this build.
        {0x3377b0, 4105, 0x5759230, 18}
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr hint, UIntPtr size, uint allocation, uint protect);
    [DllImport("kernel32.dll")]
    private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint freeType);

    private readonly byte* image;
    private readonly IntPtr[] addresses = new IntPtr[Layers.GetLength(0)];
    private int bound;
    internal int Count { get { return addresses.Length; } }
    internal int Id(int index) { return Layers[index, 1]; }
    internal int Stride(int index) { return Layers[index, 3]; }
    internal byte* Buffer(int index) { return (byte*)addresses[index]; }

    // Call only with no engine tick or concurrent reader running. Bind all
    // descriptors atomically from the single-threaded harness's perspective.
    // A runtime patch can supply its own layer address by stock layer RVA. It
    // owns that allocation and must retain it until this scope is disposed.
    // A zero return allocates a private buffer for this file-format experiment.
    private readonly bool[] owned = new bool[Layers.GetLength(0)];
    internal WideMapSections(Func<int, int, IntPtr> runtimeLayer = null)
    {
        image = (byte*)GameBuild.RequireSupportedModule();
        try
        {
            for (int i = 0; i < Count; i++)
            {
                byte* d = image + Layers[i, 0];
                if (*(int*)(d + 8) != 0 || *(ushort*)(d + 18) != Id(i) || *(byte**)d != image + Layers[i, 2] ||
                    *(int*)(d + 12) != StockCells * Stride(i))
                    throw new InvalidDataException("Unexpected map section " + Id(i));
                int bytes = Cells * Stride(i);
                addresses[i] = runtimeLayer == null ? IntPtr.Zero : runtimeLayer(Layers[i, 2], bytes);
                if (addresses[i] == IntPtr.Zero)
                {
                    addresses[i] = VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)bytes, 0x3000, 4);
                    owned[i] = true;
                }
                if (addresses[i] == IntPtr.Zero) throw new OutOfMemoryException("World layer " + Id(i));
            }
            for (int i = 0; i < Count; i++)
            {
                byte* d = image + Layers[i, 0];
                *(byte**)d = Buffer(i);
                *(int*)(d + 12) = Cells * Stride(i);
                bound++;
            }
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        while (bound > 0)
        {
            int i = --bound;
            byte* d = image + Layers[i, 0];
            *(byte**)d = image + Layers[i, 2];
            *(int*)(d + 12) = StockCells * Stride(i);
        }
        for (int i = 0; i < Count; i++)
            if (addresses[i] != IntPtr.Zero)
            {
                if (owned[i]) VirtualFree(addresses[i], UIntPtr.Zero, 0x8000);
                addresses[i] = IntPtr.Zero;
            }
    }
}
