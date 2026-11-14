using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

internal static class SurveyProgram
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool SetDllDirectory(string path);
    public static int Main(string[] args)
    {
        try{
            string data=args[0];
            AppDomain.CurrentDomain.AssemblyResolve+=(o,e)=>Assembly.LoadFrom(Path.Combine(data,"Managed",new AssemblyName(e.Name).Name+".dll"));
            if(!SetDllDirectory(Path.Combine(data,"Plugins","x86_64")))return 1;
            Run(data,args[1]);return 0;
        } catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    private static unsafe E.LogicDebugInfo Read(int x,int y)
    {var t=new E.LogicDebugInfo();E.DLL_GetLayerDebug(x,y,(byte*)&t);return t;}
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void Run(string data,string phase)
    {
        var m=MatchPlan.Read("request");bool survey=phase=="survey";
        var replacements=survey?new Dictionary<int,short[]>():MatchPlan.Results("wings");
        OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),Environment.CurrentDirectory);
        if(m.Setup.Length!=Marshal.SizeOf(typeof(E.MultiplayerSetupTransferData)))throw new InvalidDataException("Invalid settings.");
        var options=E.getMPSetup(E.Deserialize<E.MultiplayerSetupTransferData>(m.Setup));
        E.setMultiplayerStartingData(options);E.InitAIVLoading();
        foreach(var s in m.Seats){
            if(s.Lord<0) {E.RegisterMPPlayer(s.Id,"Player "+s.Id,s.Team,s.Id==m.Seats.First(x=>x.Lord<0).Id,-1);continue;}
            E.RegisterSkirmishUser(s.Id,s.Lord,s.Subtype,s.Team);
            short[] raw=s.Layout;
            if(survey && s.Frontier) {
                var bp=Blueprint.Read(raw);
                raw=bp.Write(bp.Frames.Take(2).Concat(new[]{new Blueprint.Frame(25,CastleFacing.MarkerCells)}));
            } else if(replacements.ContainsKey(s.Id))raw=replacements[s.Id];
            if(raw.Length>0)E.ImportAIV(s.Id-1,0,raw,1);
            else AIVLoader.UploadDefaultAIV(s.Lord,s.Id,false,false);
            if(s.Config.Length>0) {
                var c=E.Deserialize<E.AILordConfigTransferData>(s.Config);
                E.setCustomLordConfig(ref c,s.Id);
            }
        }
        var map=OfflineSimulation.LoadMap(m.Map,42);
        if(map.mapSize<1||map.mapSize>800||map.multiplayerMap!=1)throw new InvalidDataException("Unsupported skirmish size.");
        var sim=OfflineSimulation.Start(42);
        // Run castle work in a private copy. Shared layouts are offered to the
        // live match only after the real AI has built the curtain and both gates.
        for(int i=0;i<(survey?700:6000);i++)sim.Step(-1,-1,(h,sel)=>{});
        CastlePlans.Evaluate(survey,m.Seats,replacements,new Battlefield(),Read,GameWorld.NativeWidth);
    }
}
