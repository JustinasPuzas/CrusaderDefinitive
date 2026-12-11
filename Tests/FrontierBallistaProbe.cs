using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

internal static class FrontierBallistaProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(
                Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
            if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
            if(args.Length>2 && args[2]=="fixture") {TowerBallistaFixture.Write(args[0],args[1]);return 0;}
            Check(args[0],args[1],args.Length>2 && args[2]=="target");return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string data,string work,bool target)
    {Captain.CheckNativeTowerBattery(data,work,target);}
}

public sealed unsafe partial class Captain
{
    private static void BatteryRequire(bool condition,string reason)
    {if(!condition)throw new InvalidDataException(reason);}

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void CheckNativeTowerBattery(string data,string work,bool targetFixture)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;
        setup.starting_gamespeed=40;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Tower battery probe",1,true,-1);
        E.RegisterSkirmishUser(2,0,0,2);
        var loaded=OfflineSimulation.LoadMap(targetFixture?Path.Combine(work,"tower-target.map"):
            Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"),281);
        BatteryRequire(loaded.mapSize>0,"Could not load the tower test map.");
        var simulation=OfflineSimulation.Start(281);
        var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{});};
        wait(120);
        var bot=new Captain(1,"test",false,new[]{2});
        bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        var player=new PlayerOrders(1);
        Func<string,Building> build=key=>{
            var option=BuildOption.Find(key);
            for(int radius=10;radius<=38;radius+=7) {
                foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                    if(dx==0 && dy==0)continue;
                    player.Build(option,bot.home.X+dx,bot.home.Y+dy);wait(4);
                    var placed=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==(int)option.Structure);
                    if(placed!=null)return placed;
                }
            }
            throw new InvalidDataException("Could not place "+key);
        };
        build("market");build("granary");build("hovel");build("engineers");
        for(int i=0;i<45;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(3);}
        var towers=new List<Building>();
        foreach(int mapper in new[]{110,111,112,113,114}) {
            Building tower=null;
            for(int x=bot.home.X-40;x<=bot.home.X+40 && tower==null;x+=8)
                for(int y=bot.home.Y-36;y<=bot.home.Y+36 && tower==null;y+=8) {
                    E.DLL_StartMapAction(mapper);E.DLL_MapAction(mapper,x,y,0,1,true,false,1);wait(3);
                    tower=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==74+mapper-110);
                }
            BatteryRequire(tower!=null,"Could not place tower mapper "+mapper);
            towers.Add(tower);
        }
        foreach(var tower in towers.Where(t=>t.Type==77 || t.Type==78)) {
            int tx=tower.X+3,ty=tower.Y+3;
            foreach(var site in new[]{new Site{Mapper=25,X=tx+3,Y=ty},
                new Site{Mapper=27,X=tx+4,Y=ty,EndX=tx+9,EndY=ty}}) {
                E.DLL_StartMapAction(site.Mapper);
                bot.drawing=site;bot.drawPhase=0;bot.MouseX=site.X;bot.MouseY=site.Y;
                while(bot.drawing!=null)simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>bot.DrawWall());
                wait(10);
            }
        }
        for(int i=0;i<1500;i++) {
            simulation.Step(-1,-1,(hud,selected)=>{
                if(i%100==0 && hud->peasants_available_for_troops>0 &&
                    board.Army().Count(u=>u.Owner==1 && u.Type==30)<8)
                    player.Recruit(Enums.eChimps.CHIMP_TYPE_ENGINEER,1);
            });
        }
        BatteryRequire(board.Army().Count(u=>u.Owner==1 && u.Type==30)>=2,"Could not recruit paid engineers.");
        bot.counts[24]=1;
        int selectedCrew=0,orders=0,catapultSelections=0;bool crewArrived=false;
        uint catapultSerial=0,catapultHealth=0,minimumCatapultHealth=uint.MaxValue;
        var initialCatapult=board.Army().FirstOrDefault(u=>u.Owner==2 && u.Type==39);
        if(targetFixture)BatteryRequire(initialCatapult!=null,"Editor catapult was missing from the match.");
        if(initialCatapult!=null){catapultSerial=initialCatapult.Serial;catapultHealth=initialCatapult.Health;}
        for(int tick=2000;tick<=12000;tick++) {
            simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                var troops=board.Army();
                var enemyCatapult=troops.FirstOrDefault(u=>u.Serial==catapultSerial);
                if(enemyCatapult!=null)minimumCatapultHealth=Math.Min(minimumCatapultHealth,enemyCatapult.Health);
                if(bot.activeOrder!=null) {
                    if(bot.activeOrder.NextPhase==5) {
                        for(int i=0;i<hud->numSelectedChimps;i++)
                            if(troops.Any(u=>u.Id==selected[2*i] && u.Owner==1 && u.Type==30))selectedCrew++;
                    }
                    string name=bot.orderName;
                    bot.AdvanceOrder(tick,hud,selected);
                    if(name=="Tower ballista target catapult" && bot.activeOrder==null && bot.previousConfirmed>0)catapultSelections++;

                } else if(tick%50==0 && bot.RunTowerBattery(tick,troops.Where(u=>u.Owner==1).ToList(),
                    troops.Where(u=>u.Owner==2).ToList(),board.Buildings(),hud))orders++;
                var mounted=troops.Where(u=>u.Owner==1 && u.Type==61).ToList();
                if(mounted.Any(g=>troops.Any(u=>u.Owner==1 && u.Type==30 && u.Distance(g.X,g.Y)<=1)))crewArrived=true;
            });
        }
        var guns=board.Army().Where(u=>u.Owner==1 && u.Type==61).ToList();
        Console.WriteLine("Native mounted guns "+String.Join(" ",guns.Select(g=>g.Id+"@"+g.X+","+g.Y))+
            "; engineer selections "+selectedCrew+"; crew arrival "+crewArrived+"; actions "+orders);
        foreach(var tower in towers) {
            int count=guns.Count(g=>g.Distance(tower.X+2,tower.Y+2)<=4);
            BatteryRequire(count==(tower.Type<77?0:1),"Unexpected battery count "+count+" on tower "+tower.Type);
        }
        BatteryRequire(guns.Count==2,"Expected exactly two tower ballistas after repeated controller updates.");
        BatteryRequire(selectedCrew>0 && crewArrived,"Engineers were not selected and delivered to a mounted engine.");
        BatteryRequire(bot.mannedMounts.Count==2,"The production controller did not recognize both arrived crews.");
        if(!targetFixture)BatteryRequire(selectedCrew==4,"A manned battery consumed additional engineer selections.");
        var piece=new Soldier{Owner=1,Id=1,Serial=1,Type=61,X=300,Y=300,Health=100,MaxHealth=100};
        var sword=new Soldier{Owner=2,Id=2,Serial=2,Type=27,X=304,Y=300,Health=100,MaxHealth=100};
        var trebuchet=new Soldier{Owner=2,Id=3,Serial=3,Type=40,X=310,Y=300,Health=100,MaxHealth=100};
        var catapult=new Soldier{Owner=2,Id=4,Serial=4,Type=39,X=320,Y=300,Health=100,MaxHealth=100};
        BatteryRequire(TowerBatteryTarget(piece,new[]{sword,trebuchet,catapult}).Id==catapult.Id,"Battery ignored a catapult in range.");
        BatteryRequire(TowerBatteryTarget(piece,new[]{sword,trebuchet}).Id==trebuchet.Id,"Battery ignored a trebuchet in range.");
        if(targetFixture) {
            bool survived=board.Army().Any(u=>u.Serial==catapultSerial);
            Console.WriteLine("Editor catapult native target selections "+catapultSelections+
                "; health "+catapultHealth+" to "+minimumCatapultHealth+"; alive "+survived);
            BatteryRequire(catapultSelections>0,"Mounted ballista did not select the real enemy catapult.");
            BatteryRequire(minimumCatapultHealth<catapultHealth || !survived,"Targeted catapult took no damage.");
        }
        Console.WriteLine("Tower size, single placement, paid engineer assignment and counter-siege target checks passed.");
    }
}


internal sealed unsafe class TowerBallistaFixture : NativeMapSession
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Write(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var writer=new TowerBallistaFixture();
        E.LoadMapReturnData map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)
            if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Could not open fixture editor.");
        writer.Tick();
        E.DLL_SetEditorPlayer(2);
        E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS);
        E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS,250,386,0,2,false,false,1);
        E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS,250,386,0,2,false,false,3);
        writer.Tick();
        if(!new Battlefield().Army().Any(u=>u.Owner==2 && u.Type==39))
            throw new InvalidDataException("The editor did not place a catapult.");
        E.DLL_SetEditorPlayer(1);
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"tower-target.map"));
        fixed(byte* p=path)
            if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)
                throw new IOException("Could not save the tower target map.");
    }
}
