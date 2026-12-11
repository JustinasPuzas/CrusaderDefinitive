using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

internal sealed unsafe class FrontierHaulProbe : NativeMapSession
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Require(bool ok,string message) {if(!ok)throw new InvalidDataException(message);}
    private static int CountWorkers(Enums.eChimps kind)
    {
        byte* units=(byte*)GameBuild.RequireSupportedModule().ToPointer()+0x67e8400+0x65c;
        int count=0;
        for(int id=1;id<10000;id++) {
            byte* unit=units+id*0x490;
            if(*(short*)(unit+0x88)==2 && *(ushort*)(unit+0x29c)!=1 && unit[0x92]==1 &&
                *(ushort*)(unit+0x8a)==(int)kind)count++;
        }
        return count;
    }
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll"));
        Require(SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")),"Native library unavailable.");
        if(args[2]=="fixture")Write(args[0],args[1]);
        else Run(args[0],args[1],Int32.Parse(args[2]),Int32.Parse(args[3]),args.Length>4?Int32.Parse(args[4]):30000);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Write(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var editor=new FrontierHaulProbe();var map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)Require(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)>0,"Map unavailable.");
        editor.Tick();E.DLL_SetEditorPlayer(1);
        foreach(int mapper in new[]{(int)Enums.eMappers.MAPPER_DELETE_EDITOR,(int)Enums.eMappers.MAPPER_LAND,(int)Enums.eMappers.MAPPER_GRASS}) {
            E.DLL_StartMapAction(mapper);
            for(int x=280;x<=392;x+=4)for(int y=370;y<=440;y+=4) {
                E.DLL_MapAction(mapper,x,y,5,1,false,false,1);editor.TickAt(x,y);
                E.DLL_MapAction(mapper,x,y,5,1,false,false,3);editor.TickAt(x,y);
            }
        }
        const int stoneDeposit=(int)Enums.eMappers.MAPPER_BOULDERS;
        E.DLL_StartMapAction(stoneDeposit);
        foreach(int x in new[]{303,363}) {
            E.DLL_MapAction(stoneDeposit,x,400,8,1,false,false,1);editor.TickAt(x,400);
            E.DLL_MapAction(stoneDeposit,x,400,8,1,false,false,3);editor.TickAt(x,400);
        }
        byte[] target=Encoding.Unicode.GetBytes(Path.Combine(work,"haul.map"));
        fixed(byte* p=target)Require(E.DLL_SaveSaveGame(p,target.Length,400,400,400,400,false,false,true)>0,"Map save failed.");
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Run(string data,string work,int distance,int oxCount,int duration)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Haul probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"haul.map"),911);
        var sim=OfflineSimulation.Start(911);var board=new Battlefield();var player=new PlayerOrders(1);
        int stone=0,gold=0,food=0,population=0,peasants=0,wood=0,workersHave=0,workersNeeded=0;
        Action<int> wait=n=>{for(int i=0;i<n;i++)sim.Step(-1,-1,(hud,selected)=>{
            stone=hud->resources[4];gold=hud->gold;food=hud->total_food;population=hud->population;peasants=hud->peasants_available_for_troops;wood=hud->resources[2];
            workersHave=hud->workers_have;workersNeeded=hud->workers_needed;
        });};
        wait(120);var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        Func<string,int,int,Building> build=(name,x,y)=>{
            var option=BuildOption.Find(name);var existing=new HashSet<int>(board.Buildings().Select(b=>b.Id));
            player.Build(option,x,y);wait(6);
            return board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==(int)option.Structure && !existing.Contains(b.Id));
        };
        var market=build("market",keep.X-12,keep.Y+12);Require(market!=null,"No market.");
        foreach(var point in new[]{new[]{-12,-10},new[]{12,-10},new[]{-10,3},new[]{3,-12}}) {
            if(board.Buildings().Any(b=>b.Owner==1 && b.Type==19))break;
            build("granary",keep.X+point[0],keep.Y+point[1]);
        }
        Require(board.Buildings().Any(b=>b.Owner==1 && b.Type==19),"No granary.");
        for(int i=0;i<40;i++){player.Buy(Enums.Goods.STORED_WOOD_PLANKS);wait(4);}
        for(int i=0;i<80;i++){player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(4);}
        for(int i=0;i<5;i++)build("hovel",keep.X-20-i*5,keep.Y+6);
        for(int i=0;i<30;i++) {
            var piles=board.Buildings().Where(b=>b.Owner==1 && b.Type==10).ToList();bool built=false;
            foreach(var pile in piles) {
                if(built)break;
                foreach(var shift in new[]{new[]{3,0},new[]{-3,0},new[]{0,3},new[]{0,-3}}) {
                    int x=pile.X+shift[0],y=pile.Y+shift[1];
                    if(x>=keep.X+25 || x<keep.X+4 || y<keep.Y-2 || y>keep.Y+24)continue;
                    if(build("stockpile",x+1,y+1)!=null){built=true;break;}
                }
            }
            if(!built)break;
        }
        int quarryX=distance==30?303:363;Building quarry=null;
        for(int dx=-6;dx<=6 && quarry==null;dx++)for(int dy=-6;dy<=6 && quarry==null;dy++)
            quarry=build("quarry",quarryX+dx,400+dy);
        Require(quarry!=null,"No quarry on authored stone patch.");
        int oxBuilt=0;
        foreach(var point in new[]{new[]{-7,-7},new[]{7,-7},new[]{-7,7},new[]{7,7},new[]{-10,0},new[]{10,0},new[]{0,-10},new[]{0,10}}) {
            if(oxBuilt==oxCount)break;
            if(build("ox",quarry.X+point[0],quarry.Y+point[1])!=null)oxBuilt++;
        }
        Require(oxBuilt==oxCount,"Wrong tether count.");
        player.OpenKeep(keep);player.SetTax(keep,3);player.CloseKeep();wait(5);
        Console.WriteLine("SETUP keep="+keep.X+","+keep.Y+" quarry="+quarry.X+","+quarry.Y+" ox="+oxBuilt+" buildings="+String.Join(";",board.Buildings().Where(b=>b.Owner==1).Select(b=>b.Type+"@"+b.X+","+b.Y)));
        wait(6000);
        E.DLL_GameAction((int)Enums.GameActionCommand.SelectBuildingType,20,0,0);
        E.DLL_SetAppMode((int)Enums.AppModes.APP_MODE_IN_BUILDING,(int)Enums.InBuildingModes.INSIDE_QUARRY);wait(10);
        int quarryWorkers=workersHave,quarryNeeded=workersNeeded;
        Require(quarryWorkers==3 && quarryNeeded==3,"The quarry must have all three workers before measurement.");
        int oxen=CountWorkers(Enums.eChimps.CHIMP_TYPE_QUARRY_OX);
        Require(oxen==oxCount,"A paid tether failed to acquire its ox and handler.");
        E.DLL_SetAppMode((int)Enums.AppModes.APP_MODE_MAIN_GAME,0);wait(5);
        Console.WriteLine("WARMUP stone="+stone+" food="+food+" pop="+population+" peasants="+peasants+" wood="+wood+" workers="+quarryWorkers+"/"+quarryNeeded+" oxen="+oxen);
        int before=stone;var baseline=GameWorld.ReadScore();int producedBefore=baseline.stone_produced[1];
        var samples=new List<object>();
        for(int tick=1;tick<=duration;tick++) {
            wait(1);
            if(tick%250==0 && food<200 && gold>100)player.Buy(Enums.Goods.STORED_FOOD_BREAD);
            if(tick%2000==0) {
                var score=GameWorld.ReadScore();
                samples.Add(new{tick,delivered=stone-before,produced=score.stone_produced[1]-producedBefore,population,peasants,food,gold});
            }
        }
        var final=GameWorld.ReadScore();
        var stockpileSites=board.Buildings().Where(b=>b.Owner==1 && b.Type==10).ToList();
        var localPile=board.Buildings().First(b=>b.Owner==1 && b.Type==21);
        var result=new {
            distance,oxCount,oxen,quarry=new[]{quarry.X,quarry.Y},quarryPile=new[]{localPile.X,localPile.Y},
            keep=new[]{keep.X,keep.Y},warmup=6000,duration,quarryWorkers,quarryNeeded,
            delivered=stone-before,produced=final.stone_produced[1]-producedBefore,
            population,peasants,food,gold,wood,stockpiles=stockpileSites.Count,
            stockpileOrigins=stockpileSites.Select(b=>new[]{b.X,b.Y}).ToArray(),
            tetherOrigins=board.Buildings().Where(b=>b.Owner==1 && b.Type==4).Select(b=>new[]{b.X,b.Y}).ToArray(),samples
        };
        string json=new JavaScriptSerializer().Serialize(result);File.WriteAllText(Path.Combine(work,"haul-"+distance+"-"+oxCount+".json"),json);Console.WriteLine(json);
        Require(stone>before,"Quarry chain delivered no stone.");
    }
}
