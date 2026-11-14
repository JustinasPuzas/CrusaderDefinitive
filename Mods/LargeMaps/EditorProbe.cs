using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using E = EngineInterface;

internal static class EditorProbe
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("Expected game data path, temporary directory and probe mode.");
        string data = Path.GetFullPath(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request) {
            string file = Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")))
            throw new IOException("Cannot set native library search path.");
        return Run(data, Path.GetFullPath(args[1]), args[2]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe int Run(string data, string work, string mode)
    {
        E.sendPath(Path.Combine(data, "StreamingAssets"), Path.Combine(work, "auto.sav"), work);
#if WIDE_RUNTIME
        if(mode.StartsWith("ground-order-",StringComparison.Ordinal) || mode.StartsWith("resource-brush-",StringComparison.Ordinal))
        {
            string[] pieces=mode.Split('-');
            GroundOrderProbe.Run(work,int.Parse(pieces[2]),pieces[3]);
            return 0;
        }
        if(mode=="relocated") { WideRuntime.Prove(work); return 0; }
        if(mode=="path") { WidePathProbe.Run(work); return 0; }
#endif
#if WIDE_PLAY
        if(mode=="coop" || mode=="coop-check" || mode=="play" || mode=="continue" || mode=="wall-view-check" || mode.Contains("-frontier-"))
            WideRuntime.ReserveArena(Path.Combine(work,"wide-runtime.bin"));
        if(mode=="coop-map") { WideMatchProbe.PrepareCoopMap(work); return 0; }
        if(mode=="coop" || mode=="coop-check") return WidePlay.Open(work,mode);
        if(mode=="validate-edit") { WideMatchProbe.ValidateEditor(work); return 0; }
        if(mode=="opening") { WideMatchProbe.OpenMatch(work,null).CheckOpening(); return 0; }
        if(mode=="resume-check") {
            WideMatchProbe.OpenMatch(work,File.ReadAllText(Path.Combine(work,"save-path.txt")).Trim()).CheckResumedSimulation();
            return 0;
        }
        if(mode=="play" || mode=="continue" || mode=="window-check" || mode=="wall-view-check" || mode=="edit" || mode=="edit-check" || mode=="edit-verify")
            return WidePlay.Open(work,mode);
#endif
        if (mode.StartsWith("combined-",StringComparison.Ordinal))
        {
            WideSaveProbe.Run(work,mode=="combined-write",true);
            return 0;
        }
        if(mode.StartsWith("match-",StringComparison.Ordinal))
        {
            string[] parts=mode.Split('-');
            return WideMatchProbe.Run(work,int.Parse(parts[1]),string.Join("-",parts,2,parts.Length-2));
        }
        if (mode.StartsWith("sections-",StringComparison.Ordinal))
        {
            string[] fields = mode.Split('-');
            WideSaveProbe.Run(work, fields[2]=="write",false,int.Parse(fields[1]));
            return 0;
        }
        if (mode.StartsWith("terrain-", StringComparison.Ordinal))
            return EditorRoundTrip.Run(work, mode);
        if (mode.StartsWith("width-", StringComparison.Ordinal))
        {
            NativeWidthProbe.Run(work, int.Parse(mode.Substring(6)));
            return 0;
        }
        int size = int.Parse(mode);
        if (size != 800 && size != 1600 && size != 3200) throw new ArgumentOutOfRangeException("size");
        E.LoadMapReturnData loaded = new E.LoadMapReturnData();
        Console.WriteLine("Calling DLL_PreInitMap_Editor for " + size);
        Console.Out.Flush();
        // This is the native call used by newMapEditor. The managed wrapper also
        // updates a Unity GameMap instance, which is unavailable in this process.
        E.DLL_PreInitMap_Editor(size, 0, false, false, (byte*)&loaded);
        Console.WriteLine("RESULT requested=" + size + " returned=" + loaded.mapSize +
            " error=" + loaded.errorCode + " rotation=" + loaded.mapRotation);
        Console.WriteLine("Initialization alone does not establish playable terrain or working save files.");
        return loaded.errorCode == 1 && loaded.mapSize == size ? 0 : 2;
    }
}
