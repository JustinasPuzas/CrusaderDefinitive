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

internal static class FrontierShieldProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
            SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"));Run(args);return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Run(string[] args)
    {if(args[2]=="fixture")ShieldFixture.Write(args[0],args[1]);else Captain.CheckNativeShields(args[0],args[1],args[2],args.Length>3?Int32.Parse(args[3]):281);}
}

internal sealed unsafe class ShieldFixture : NativeMapSession
{
    private void Person(Enums.eMappers mapper,int owner,int x,int y)
    {
        E.DLL_SetEditorPlayer(owner);E.DLL_StartMapAction((int)mapper);
        E.DLL_MapAction((int)mapper,x,y,0,owner,false,false,1);E.DLL_MapAction((int)mapper,x,y,0,owner,false,false,3);Tick();
    }
    internal static void Write(string data,string work)
    {
        foreach(int shields in new[]{0,3}) {
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
            var writer=new ShieldFixture();var map=new E.LoadMapReturnData();
            E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
            byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
            fixed(byte* p=original)if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Could not load shield fixture.");
            writer.Tick();
            for(int i=0;i<24;i++)writer.Person(Enums.eMappers.MAPPER_PEOPLE_SPEARMEN,1,267+i%4,382+i/4);
            for(int i=0;i<6;i++)writer.Person(Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,1,260,386+i);
            for(int i=0;i<12;i++)writer.Person(Enums.eMappers.MAPPER_PEOPLE_ARCHERS,2,320+i%3,386+i/3);
            for(int i=0;i<shields;i++)writer.Person(Enums.eMappers.MAPPER_PEOPLE_PORTABLE_SHIELDS,1,296,384+i*6);
            byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"shields"+shields+".map"));
            fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Could not save shield fixture.");
        }
    }
}

public sealed unsafe partial class Captain
{
    private static void ShieldRequire(bool condition,string reason) {if(!condition)throw new InvalidDataException(reason);}
    internal static void CheckNativeShields(string data,string work,string mode,int seed)
    {
        bool production=mode=="production";int shieldCount=mode=="arrows3"?3:0;
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.starting_gamespeed=40;setup.starting_goods_level=3;setup.advanced_skirmish_options=1;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Shield probe",1,true,-1);E.RegisterMPPlayer(2,"Static archers",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"shields"+shieldCount+".map"),seed);
        var simulation=OfflineSimulation.Start(seed);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{});};wait(100);
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        var infantry=board.Army().Where(u=>u.Owner==1 && u.Type==24).ToList();
        ShieldRequire(infantry.Count>=24,"Missing infantry fixture.");
        var identities=new HashSet<uint>(infantry.Select(u=>u.Serial));
        long initial=infantry.Sum(u=>(long)u.MaxHealth);
        if(production) {
            var player=new PlayerOrders(1);
            foreach(string key in new[]{"granary","market"})for(int radius=10;radius<=30;radius+=10)
                foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                    var option=BuildOption.Find(key);
                    if(board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure))continue;
                    player.Build(option,bot.home.X+dx,bot.home.Y+dy);wait(4);
                }
            for(int i=0;i<20;i++){player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(3);}
            bot.frontierMarching=true;bot.batteryX=285;bot.batteryY=389;
            var engineer=board.Army().First(u=>u.Owner==1 && u.Type==30);
            bot.assignedTowerCrew[engineer.Serial]=999;
            ShieldRequire(!bot.FreeShieldEngineers(1000,board.Army().Where(u=>u.Owner==1).ToList()).Any(u=>u.Serial==engineer.Serial),"A tower engineer was borrowed for a portable shield.");
            bot.assignedTowerCrew.Clear();bot.SetPeaceMinutes(1,true);
            simulation.Step(-1,-1,(hud,selected)=>ShieldRequire(!bot.RunFrontierShields(999,board.Army().Where(u=>u.Owner==1).ToList(),board.Army().Where(u=>u.Owner==2).ToList(),board.Buildings(),hud),"Shield construction ignored online peace."));
            bot.SetPeaceMinutes(0);wait(1000);
            int firstGold=0,lastGold=0;
            simulation.Step(-1,-1,(hud,selected)=>firstGold=hud->gold);
            for(int tick=1000;tick<13000;tick++)simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                lastGold=hud->gold;
                if(bot.siegeCrew!=null)bot.AdvanceSiegePlacement(tick);
                else if(bot.activeOrder!=null)bot.AdvanceOrder(tick,hud,selected);
                else if(tick%50==0)bot.RunFrontierShields(tick,board.Army().Where(u=>u.Owner==1).ToList(),
                    board.Army().Where(u=>u.Owner==2).ToList(),board.Buildings(),hud);
            });
            var shields=board.Army().Where(u=>u.Owner==1 && u.Type==60).ToList();
            Console.WriteLine("Production portable shields "+shields.Count+", observed "+bot.observedShields.Count+", moved "+bot.movingShields.Count+", reserved drivers "+bot.shieldOperators.Count+", gold "+firstGold+" to "+lastGold+".");
            ShieldRequire(shields.Count>0 && bot.observedShields.Count>0,"Production did not build a native shield.");
            ShieldRequire(bot.movingShields.Count>0,"No native portable shield physically moved after its order.");
            ShieldRequire(bot.shieldOperators.Count>0 && bot.shieldOperators.Values.All(id=>!bot.assignedTowerCrew.ContainsKey(id)),"Shield crew conflicted with tower crew.");return;
        }
        var available=board.Army().Where(u=>u.Owner==1 && u.Type==30).ToList();
        foreach(var shield in board.Army().Where(u=>u.Owner==1 && u.Type==60).ToList()) {
            var engineer=available[0];available.RemoveAt(0);
            var crew=new TroopOrder(1,new[]{engineer},shield.X,shield.Y,new[]{shield.Id});
            for(int i=0;i<1000;i++)simulation.Step(crew.MouseX,crew.MouseY,(hud,selected)=>{if(!crew.Complete)crew.Advance(true,true,Enums.eMappers.MAPPER_STANCE_STAND);});
        }
        if(shieldCount==0)wait(3000);
        var enter=new TroopOrder(1,infantry,290,390);
        for(int i=0;i<1000;i++)simulation.Step(enter.MouseX,enter.MouseY,(hud,selected)=>{if(!enter.Complete)enter.Advance(true,true,Enums.eMappers.MAPPER_STANCE_STAND);});
        wait(5000);
        var survivors=board.Army().Where(u=>identities.Contains(u.Serial)).ToList();long remaining=survivors.Sum(u=>(long)u.Health);
        long damage=initial-remaining;int losses=identities.Count-survivors.Count;
        int survivingShields=board.Army().Count(u=>u.Owner==1 && u.Type==60);
        Console.WriteLine("Native seed "+seed+" arrows with "+shieldCount+" shields: infantry losses "+losses+", health damage "+damage+", remaining shields "+survivingShields+".");
        File.WriteAllText(Path.Combine(work,"arrows"+shieldCount+"-"+seed+".json"),new JavaScriptSerializer().Serialize(new{seed,shieldCount,losses,damage,survivingShields}));
    }
}
