using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

internal static class FrontierStoneProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
        Check(args[0]);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string data) {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(Directory.GetCurrentDirectory(),"auto.sav"),Directory.GetCurrentDirectory());
        Captain.CheckStoneSupply();
        Captain.CheckGranaryRecovery(data,Directory.GetCurrentDirectory());
    }
}

public sealed unsafe partial class Captain
{
    private static void StoneRequire(bool ok,string message) {if(!ok)throw new Exception(message);}

    private static void CheckNativeStoneBarracks(OfflineSimulation simulation,Battlefield board,
        PlayerOrders player,Building keep,Building enemy,int mapSize)
    {
        int wood=0,stone=0;
        Action<int> wait=count=>{
            for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{
                wood=hud->resources[2];stone=hud->resources[4];
            });
        };
        wait(40);
        StoneRequire(!board.Buildings().Any(b=>b.Owner==1 && b.Type==9),
            "The barracks fixture already contained a stone barracks.");
        // Use real market orders and let the native stockpile totals settle.
        for(int attempt=0;attempt<40 && stone<15;attempt++) {
            player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(20);
        }
        for(int attempt=0;attempt<80 && stone>=20;attempt++) {
            player.Sell(Enums.Goods.STORED_STONE_BLOCKS);wait(20);
        }
        for(int attempt=0;attempt<80 && wood>0;attempt++) {
            player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(20);
        }
        StoneRequire(wood==0 && stone>=15 && stone<20,"The barracks fixture requires15-19 stone and zero wood; got stone="+
            stone+", wood="+wood+".");
        var bot=new Captain(1,"static enemy",false,new[]{2});
        bot.SetFrontier("The Copper Rider",new[]{1},1);
        // The normal wartime Frontier plans include barracks without the separate
        // long-truce workshop population and cash prerequisites.
        bot.SetMapBounds(mapSize);bot.SetPeaceMinutes(0);
        bot.ConfigureArena("Border Patrol",true);bot.home=keep;bot.enemy=enemy;
        int builtAt=0,maximumWood=wood,initialStone=stone;
        for(int tick=1000;tick<2000 && builtAt==0;tick++) {
            int now=tick;
            simulation.Step(-1,-1,(hud,selected)=>{
                maximumWood=Math.Max(maximumWood,hud->resources[2]);
                var buildings=board.Buildings();
                if(buildings.Any(b=>b.Owner==1 && b.Type==9))builtAt=now;
                else bot.Build(now,hud,buildings.Where(b=>b.Owner==1).ToList(),buildings);
                wood=hud->resources[2];stone=hud->resources[4];
            });
        }
        StoneRequire(builtAt>0,"Frontier Build did not place a stone-funded barracks with zero wood.");
        wait(4);
        StoneRequire(maximumWood==0 && wood==0,"The barracks fixture acquired timber before placement.");
        StoneRequire(stone==initialStone-15,"The native barracks did not consume exactly15 stone; got "+
            initialStone+" to "+stone+".");
        Console.WriteLine("Native Frontier Build placed type9 at tick="+builtAt+
            " from stone="+initialStone+" to "+stone+", wood stayed="+maximumWood+".");
    }


    internal static void CheckGranaryRecovery(string data,string work)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=1;
        setup.starting_gamespeed=40;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Recovery probe",1,true,-1);
        E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        var loaded=OfflineSimulation.LoadMap(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"),281);
        var simulation=OfflineSimulation.Start(281);
        var board=new Battlefield();int gold=0,wood=0,food=0;
        Action<int> wait=count=>{
            for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{
                gold=hud->gold;wood=hud->resources[2];food=hud->total_food;
            });
        };
        wait(120);
        var player=new PlayerOrders(1);
        var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        Func<string,Building> build=key=>{
            var option=BuildOption.Find(key);
            for(int radius=10;radius<=31;radius+=7)
                foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                    if(dx==0 && dy==0)continue;
                    player.Build(option,keep.X+dx,keep.Y+dy);wait(4);
                    var found=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==(int)option.Structure);
                    if(found!=null)return found;
                }
            throw new IOException("Could not place "+key+" for the recovery fixture.");
        };
        var market=build("market");var granary=build("granary");
        Environment.SetEnvironmentVariable("FRONTIER_TEAM_RULES","default=local");
        var bot=new Captain(1,"static enemy",false,new[]{2});
        bot.SetFrontier("The Copper Rider",new[]{1},1);
        bot.SetMapBounds(loaded.mapSize);bot.SetPeaceMinutes(30);bot.peaceActive=false;
        bot.ConfigureArena("Border Patrol",true);bot.home=keep;
        bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        simulation.Step(-1,-1,(hud,selected)=>{
            var buildings=board.Buildings();
            bot.Build(1000,hud,buildings.Where(b=>b.Owner==1).ToList(),buildings);
        });
        wait(4);StoneRequire(bot.hadGranary,"The controller never observed its original granary.");
        for(int attempt=0;attempt<120 && gold>120;attempt++) {
            player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(4);
        }
        StoneRequire(gold<=120,"Could not create a low-cash fixture through market purchases.");
        E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_DELETE);
        E.DLL_MapAction((int)Enums.eMappers.MAPPER_DELETE,granary.X+1,granary.Y+1,0,1,true,false,1);
        E.DLL_MapAction((int)Enums.eMappers.MAPPER_DELETE,granary.X+1,granary.Y+1,0,1,true,false,3);
        wait(10);
        StoneRequire(!board.Buildings().Any(b=>b.Owner==1 && b.Type==19),"The original granary was not removed.");
        for(int attempt=0;attempt<40 && wood>0;attempt++) {
            player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(4);
        }
        for(int attempt=0;attempt<30 && gold>180;attempt++) {
            player.Buy(Enums.Goods.STORED_FLOUR);wait(4);
        }
        Console.WriteLine("Recovery fixture after clearing goods: wood="+wood+", gold="+gold+", food="+food);
        StoneRequire(wood==0 && gold>=30 && gold<300,"Fixture did not start with zero wood and recovery cash below300.");
        StoneRequire(board.Buildings().Any(b=>b.Id==market.Id && b.Owner==1),"The fixture lost its market.");
        int initialGold=gold,initialWood=wood,initialFood=food,maximumWood=wood,recoveredAt=0;
        for(int tick=90000;tick<93000 && recoveredAt==0;tick++) {
            int now=tick;
            simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                maximumWood=Math.Max(maximumWood,hud->resources[2]);
                bot.Step(now,hud,board,selected);
                if(board.Buildings().Any(b=>b.Owner==1 && b.Type==19))recoveredAt=now;
                gold=hud->gold;wood=hud->resources[2];food=hud->total_food;
            });
        }
        StoneRequire(maximumWood==5,"The controller did not buy exactly five replacement timber.");
        StoneRequire(recoveredAt>0,"The controller did not rebuild its missing granary.");
        Console.WriteLine("Native granary recovery from gold="+initialGold+", wood="+initialWood+", food="+initialFood+
            ": purchased wood="+maximumWood+", rebuilt type19 at tick="+recoveredAt+", retained market="+
            board.Buildings().Any(b=>b.Id==market.Id && b.Owner==1)+".");
        CheckNativeStoneBarracks(simulation,board,player,keep,bot.enemy,loaded.mapSize);
    }

    internal static void CheckStoneSupply()
    {
        StoneRequire(StoneRequirement(0,false,0)==20,"A finished settlement lost its stone reserve.");
        StoneRequire(StoneRequirement(900,false,0)<=100,"A long wall backlog created an unbounded purchase.");
        StoneRequire(StoneRequirement(80,true,2)>StoneRequirement(80,false,0),"Repairs and ammunition were omitted.");
        StoneRequire(StoneCashReserve(false,100,10,15)>StoneCashReserve(true,100,100,0),"An attack could spend the military reserve.");
        var bot=new Captain(1,"Warden",false,new[]{2});
        bot.frontierName="The Copper Rider";
        bot.counts[26]=1;
        bot.frontierStoneTarget=100;
        E.PlayStateReturnData hud=new E.PlayStateReturnData();
        hud.total_food=0;hud.gold=10000;hud.popularity=100;hud.resources[4]=0;
        StoneRequire(!bot.TradeFrontierStone(1000,&hud),"The market bought stone during famine.");
        hud.total_food=80;hud.gold=200;hud.resources[4]=30;
        StoneRequire(!bot.TradeFrontierStone(1000,&hud),"The market spent its last operating cash on a wall.");
        hud.gold=10000;hud.resources[4]=110;
        StoneRequire(!bot.TradeFrontierStone(1000,&hud),"A small buffer was sold straight after a purchase.");
        hud.gold=180;hud.resources[2]=20;hud.total_food=12;hud.peasants_available_for_troops=0;
        StoneRequire(bot.StoneIndustryAffordable(new Plan("quarry",4,95),&hud),"Startup budget prevented the first export chain.");
        bot.counts[20]=1;
        StoneRequire(bot.StoneIndustryAffordable(new Plan("ox",8,40),&hud),"A new quarry could not get its first transport.");
        bot.counts[20]=3;hud.gold=50;
        StoneRequire(!bot.StoneIndustryAffordable(new Plan("quarry",6,95),&hud),"A cash-starved town expanded mining.");
        bot.frontierQuarryGoal=4;bot.frontierOxGoal=9;
        StoneRequire(bot.FrontierSupplyGoal(new Plan("quarry",10,95),10)==4,"Generic growth exceeded useful quarry capacity.");
        StoneRequire(bot.FrontierSupplyGoal(new Plan("ox",20,40),20)==9,"Ox capacity ignored the real quarries.");
        bot.frontierName=null;
        StoneRequire(bot.FrontierSupplyGoal(new Plan("quarry",10,95),10)==10,"The stone policy changed a legacy lord.");
        Console.WriteLine("Stone demand, food and military budgets, trade hysteresis and quarry capacity checks passed.");
    }
}
