using System;
using System.IO;
using System.Text;
using E = EngineInterface;

// Native format test only. This deliberately never issues a gameplay action
// while the serializer and the simulation are looking at separate allocations.
internal sealed unsafe class WideSaveProbe : NativeMapSession
{
    internal static void Run(string work, bool write, bool shared = false,int width=1600)
    {
        var session = new WideSaveProbe();
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(write ? width : 800, 0, false, true, (byte*)&data);
        if (data.errorCode != 1) throw new InvalidDataException("Editor failed to initialize.");
        session.Tick();
        byte[] path = Encoding.Unicode.GetBytes(Path.Combine(work, "wide-sections.map"));
        Func<int,int,IntPtr> resolve=null;
#if WIDE_RUNTIME
        if(shared)
        {
            string plan=Path.Combine(work,"wide-runtime.bin");
            resolve=WideRuntime.Open(plan).Layer;
        }
#else
        if(shared) throw new NotSupportedException("Missing runtime for this process.");
#endif
        using (var sections = new WideMapSections(resolve,width))
        {
            if (write) { Markers(sections, true); if(shared) Inspect(sections); }
            fixed (byte* p = path)
            {
                int ok = write
                    ? E.DLL_SaveSaveGame(p, path.Length, 400, 400, 400, 400, false, false, true)
                    : E.DLL_LoadSaveGame(p, path.Length, (byte*)&data, true);
                if (ok <= 0 || data.mapSize != width)
                    throw new InvalidDataException("Native file operation failed.");
            }
            if (!write) { Markers(sections, false, shared); if(shared) Inspect(sections); }
            Console.WriteLine("{0} {1} full-width sections through the native {2}.",
                write ? "Wrote" : "Verified", !write && shared ? sections.Count-1 : sections.Count, write ? "saver" : "loader");
        }
    }

    private static void Inspect(WideMapSections sections)
    {
        // Read through native world coordinates rather than indexing the test
        // buffers. The group spans the seam and includes the far southern tip.
        int[] x={799,799,800,1520,800},y={0,799,799,799,1599};
        for(int j=0;j<x.Length;j++)
        {
            E.LogicDebugInfo d=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(x[j],y[j],(byte*)&d);
            int expected=Mark(1,j,0); // native surface is a signed char
            if((d.logic2_layer&255)!=expected || (d.logic_layer&255)!=Mark(0,j,0))
                throw new InvalidDataException("Native inspector lost terrain at "+x[j]+","+y[j]);
        }
        Console.WriteLine("Native terrain inspector reads both expected layers at five world positions.");
    }
    private static byte Mark(int k,int j,int b) {return (byte)(1+((k+1)*47+j*13+b)%254);}

    private static void Markers(WideMapSections sections, bool write, bool runtimeRebuild = false)
    {
        // Include both ends of the packed diamond and positions either side of
        // x=800. Use a different byte for each section, position and byte lane.
        int width=sections.Width,mid=width/2;
        int[] x = { mid-1, mid-1, mid, width-80, mid };
        int[] y = { 0, mid-1, mid-1, mid-1, width-1 };
        for (int k = 0; k < sections.Count; k++)
            for (int j = 0; j < x.Length; j++)
            {
                // The live loader rebuilds edge connectivity after restoring
                // the file. The independent serializer-only test checks 3030.
                if(runtimeRebuild && sections.Id(k)==3030) continue;
                int rowStart = y[j] < width / 2 ? y[j] * (y[j] + 1)
                    : sections.Cells - (width - y[j]) * (width - y[j] + 1);
                int left = width / 2 - Math.Min(y[j] + 1, width - y[j]);
                byte* cell = sections.Buffer(k) + (rowStart + x[j] - left) * sections.Stride(k);
                for (int b = 0; b < sections.Stride(k); b++)
                {
                    byte value = Mark(k,j,b);
                    if (write) cell[b] = value;
                    else if (cell[b] != value)
                        throw new InvalidDataException(string.Format("Section {0} lost byte {1} at ({2},{3}).",
                            sections.Id(k), b, x[j], y[j]));
                }
            }
    }
}
