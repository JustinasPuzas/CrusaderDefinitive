using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using E = EngineInterface;

// Exercise observation while a player hires, suspends and reopens a real workplace.
internal static unsafe class FrontierReplayDetailProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))return 1;
        Run(args[0],args[1]);
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string data,string work)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.autosave=0;setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2 ? i : -10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Copper recording drill",1,true,-1);E.RegisterMPPlayer(2,"Second keep",2,false,-1);
        var map=OfflineSimulation.LoadMap(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"),615);
        var sim=OfflineSimulation.Start(615);
        var board=new Battlefield();var player=new PlayerOrders(1);
        var recorder=new Captain(1,"Second keep",false,new[]{2});
        recorder.SetMapBounds(map.mapSize);recorder.StartRecording(new[]{"Copper recording drill","Second keep"},data);
        int tick=0;E.PlayStateReturnData ui=new E.PlayStateReturnData();
        Action<int> wait=amount=>{
            for(int i=0;i<amount;i++)sim.Step(-1,-1,(hud,selected)=>{
                tick++;ui=*hud;
                if(tick==1 || tick%100==0)recorder.RecordConstruction(tick,board);
                if(tick==1 || tick%50==0)recorder.Capture(tick,hud,board);
            });
        };
        wait(120);
        var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        Func<string,Building> build=name=>{
            var option=BuildOption.Find(name);
            var old=new HashSet<int>(board.Buildings().Select(b=>b.Id));
            for(int r=10;r<45;r+=5)for(int dx=-r;dx<=r;dx+=r)for(int dy=-r;dy<=r;dy+=r){
                player.Build(option,keep.X+dx,keep.Y+dy);wait(5);
                var placed=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==(int)option.Structure && !old.Contains(b.Id));
                if(placed!=null)return placed;
            }
            throw new InvalidOperationException("Failed to place "+name);
        };
        build("market");build("granary");
        for(int i=0;i<18;i++){player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(3);}
        for(int i=0;i<10;i++){player.Buy(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
        build("hovel");build("hovel");build("woodcutter");build("woodcutter");wait(2500);
        E.DLL_GameAction((int)Enums.GameActionCommand.SelectBuildingType,3,0,0);
        E.DLL_SetAppMode((int)Enums.AppModes.APP_MODE_IN_BUILDING,(int)Enums.InBuildingModes.INSIDE_WOODCUTTERS_HUT);
        wait(10);
        E.DLL_GameAction((int)Enums.GameActionCommand.ToggleSleep,ui.in_structure,0,0);wait(900);
        E.DLL_GameAction((int)Enums.GameActionCommand.ToggleSleep,ui.in_structure,0,0);wait(1500);
        var payload=recorder.ReplayPayload("Border Patrol workplace drill",tick,"Workplaces reopened");
        var serializer=new JavaScriptSerializer{MaxJsonLength=int.MaxValue};
        File.WriteAllText(Path.Combine(work,"workplaces.json"),serializer.Serialize(payload));
    }
}
