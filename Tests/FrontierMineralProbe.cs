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

internal static unsafe class FrontierMineralProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
        if(args.Length>1) {Packing(args[0],args[1]);return;}
        Run(args[0]);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Packing(string data,string policy)
    {Captain.CheckNativeMineralPacking(data,policy);}
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Run(string data)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),Directory.GetCurrentDirectory());
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Mineral probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"),615);
        var simulation=OfflineSimulation.Start(615);var board=new Battlefield();var player=new PlayerOrders(1);
        Action<int> wait=n=>{for(int i=0;i<n;i++)simulation.Step(-1,-1,(hud,selected)=>{});};
        wait(100);
        var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        foreach(string name in new[]{"iron","quarry","ox"}) {
            var option=BuildOption.Find(name);Building built=null;int cursorX=0,cursorY=0;
            for(int radius=1;radius<98 && built==null;radius++)for(int dx=-radius;dx<=radius && built==null;dx++)foreach(int dy in new[]{-radius,radius}) {
                int x=keep.X+dx,y=keep.Y+dy;E.LogicDebugInfo t;
                if(!GameWorld.TryReadTile(x,y,out t) || t.structure_layer!=0 ||
                    name=="iron" && t.town_iron<=0 || name=="quarry" && t.town_stone_value<=0 || name=="ox" && t.path_connection_layer<=0)continue;
                player.Build(option,x,y);wait(3);
                built=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==(int)option.Structure);
                cursorX=x;cursorY=y;
                if(built!=null)break;
            }
            if(built==null)throw new Exception("Failed to place "+name);
            var cells=new List<int[]>();
            for(int x=built.X-8;x<=built.X+10;x++)for(int y=built.Y-8;y<=built.Y+10;y++) {
                E.LogicDebugInfo t;if(GameWorld.TryReadTile(x,y,out t) && t.structure_layer==built.Id)cells.Add(new[]{x,y});
            }
            Console.WriteLine(name+" cursor "+cursorX+","+cursorY+" origin "+built.X+","+built.Y+" bounds "+
                cells.Min(c=>c[0])+","+cells.Min(c=>c[1])+".."+cells.Max(c=>c[0])+","+cells.Max(c=>c[1])+" count "+cells.Count);
            if(cells.Count!=(name=="iron"?16:name=="quarry"?36:4))throw new Exception("The native mineral footprint changed.");
            Console.WriteLine("Resource cells "+cells.Count(c=>{E.LogicDebugInfo t;GameWorld.TryReadTile(c[0],c[1],out t);return name=="iron" ? t.town_iron>0 : t.town_stone_value>0;}));
        }
    }
}

public sealed unsafe partial class Captain
{
    private static void MineralRequire(bool ok,string reason) {if(!ok)throw new Exception(reason);}
    internal static void CheckNativeMineralPacking(string data,string policy)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),Directory.GetCurrentDirectory());
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Mineral packing",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"),615);
        var simulation=OfflineSimulation.Start(615);var board=new Battlefield();var player=new PlayerOrders(1);
        Action<int> wait=n=>{for(int i=0;i<n;i++)simulation.Step(-1,-1,(hud,selected)=>{});};
        wait(100);
        var bot=new Captain(1,"static enemy",false,new[]{2});bot.frontierName="The Copper Rider";
        bot.curtain=new List<Site>();
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        foreach(var offset in new[]{new[]{12,12},new[]{-12,12},new[]{12,-12}}) {
            player.Build(BuildOption.Find("market"),bot.home.X+offset[0],bot.home.Y+offset[1]);wait(3);
            if(board.Buildings().Any(b=>b.Owner==1 && b.Type==26))break;
        }
        MineralRequire(board.Buildings().Any(b=>b.Owner==1 && b.Type==26),"No native market.");
        for(int i=0;i<50;i++){player.Buy(Enums.Goods.STORED_WOOD_PLANKS);wait(2);}
        foreach(string name in new[]{"iron","quarry"}) {
            var plan=new Plan(name,100,98);int start=board.Buildings().Count(b=>b.Owner==1 && b.Type==plan.Type);
            for(int attempt=0;attempt<240;attempt++) {
                int x=0,y=0;
                if(policy=="legacy") {
                    if(!bot.deposits.ContainsKey(plan.Type)) {
                        var cells=new List<int>();
                        for(int dx=-plan.Radius;dx<=plan.Radius;dx+=2)for(int dy=-plan.Radius;dy<=plan.Radius;dy+=2) {
                            var tile=Terrain(bot.home.X+dx,bot.home.Y+dy);
                            if(plan.Type==5?tile.town_iron>0:tile.town_stone_value>0)cells.Add((bot.home.X+dx)*800+bot.home.Y+dy);
                        }
                        bot.deposits[plan.Type]=cells.OrderBy(c=>Math.Abs(c/800-bot.home.X)+Math.Abs(c%800-bot.home.Y)).ToList();
                    }
                    var deposits=bot.deposits[plan.Type];if(deposits.Count==0)break;
                    int cell=deposits[bot.placement.Next(Math.Min(deposits.Count,20+attempt*2))];
                    x=cell/800+bot.placement.Next(-1,2);y=cell%800+bot.placement.Next(-1,2);
                } else if(!bot.ResourceSite(plan,attempt,ref x,ref y))break;
                player.Build(plan.Building,x,y);wait(3);
            }
            int count=board.Buildings().Count(b=>b.Owner==1 && b.Type==plan.Type)-start;
            Console.WriteLine("Native "+policy+" "+name+" placements "+count);
            MineralRequire(count>0,"The packing fixture placed no "+name);
        }
        if(policy=="frontier")CheckNativeIronReserve(simulation,board,player,bot);
        CheckMineralRules();
    }

    private static void CheckNativeIronReserve(OfflineSimulation simulation,Battlefield board,PlayerOrders player,Captain bot)
    {
        int iron=0,food=0;
        Action<int> wait=n=>{for(int i=0;i<n;i++)simulation.Step(-1,-1,(hud,selected)=>{iron=hud->resources[6];food=hud->total_food;});};
        for(int i=0;i<60;i++) {
            player.Sell(Enums.Goods.STORED_WOOD_PLANKS);player.Sell(Enums.Goods.STORED_RAW_HOPS);
            player.Sell(Enums.Goods.STORED_PITCH_RAW);wait(2);
        }
        foreach(var offset in new[]{new[]{-12,-12},new[]{12,-12},new[]{-12,12}}) {
            player.Build(BuildOption.Find("granary"),bot.home.X+offset[0],bot.home.Y+offset[1]);wait(3);
            if(board.Buildings().Any(b=>b.Owner==1 && b.Type==19))break;
        }
        MineralRequire(board.Buildings().Any(b=>b.Owner==1 && b.Type==19),"No granary for native export reserve trial.");
        for(int i=0;i<20 && food<60;i++){player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(3);}
        for(int i=0;i<20 && iron<20;i++){player.Buy(Enums.Goods.STORED_IRON_INGOTS);wait(3);}
        MineralRequire(iron>=20 && food>=40,"Native export trial needs iron and food; got "+iron+","+food);
        bot.SetPeaceMinutes(30);bot.specialty=FrontierLords.Specialty.Armour;
        bot.forgeCount=3;
        bot.counts[26]=1;bot.counts[19]=1;bot.hadGranary=true;
        for(int i=0;i<8;i++) {
            simulation.Step(-1,-1,(hud,selected)=>bot.RunFrontierEconomy(2000,hud));
            wait(2);
        }
        MineralRequire(iron==15,"Iron exports consumed the smith's fifteen-unit reserve; observed "+iron);
        Console.WriteLine("Native market retained15 iron after repeated five-item export decisions.");
        bot.forgeCount=0;bot.marketRequests[6]=5;
        for(int i=0;i<8;i++) { simulation.Step(-1,-1,(hud,selected)=>bot.ExportFrontierSurplus(hud));wait(2); }
        MineralRequire(iron>=5 && iron<10,"Ally iron buffer should retain its five promised ingots after selling full batches; observed "+iron);
        bot.marketRequests[6]=0;
        for(int i=0;i<4;i++) { simulation.Step(-1,-1,(hud,selected)=>bot.ExportFrontierSurplus(hud));wait(2); }
        MineralRequire(iron<5,"A full batch of unused iron remained idle after workshops and requests cleared: "+iron);
    }

    private static void CheckMineralRules()
    {
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";
        bot.curtain=new List<Site>();
        bot.home=new Building{Id=1,Owner=1,Type=41,X=100,Y=100};
        var own=new List<Building>{bot.home,new Building{Id=2,Owner=1,Type=20,X=150,Y=100},
            new Building{Id=3,Owner=1,Type=20,X=159,Y=100},new Building{Id=4,Owner=1,Type=4,X=152,Y=100},
            new Building{Id=5,Owner=1,Type=4,X=157,Y=100},new Building{Id=6,Owner=1,Type=10,X=143,Y=100}};
        E.PlayStateReturnData market=new E.PlayStateReturnData();
        market.popularity=65;market.upcoming_total_popularity=100;market.tax_popularity=-50;market.tax_rate=4;market.total_food=80;
        MineralRequire(FrontierTax(&market)==5,"A sustainable happiness surplus failed to raise tax one bracket.");
        market.popularity=100;market.upcoming_total_popularity=0;
        MineralRequire(FrontierTax(&market)==4,"A neutral happiness forecast produced another tax rise.");
        market.upcoming_total_popularity=-50;
        MineralRequire(FrontierTax(&market)==3,"An adverse forecast did not relax taxation.");
        market.popularity=100;market.tax_rate=6;market.tax_popularity=-150;market.upcoming_total_popularity=150;
        MineralRequire(FrontierTax(&market)==7,"At cap +6 did not fund a safe tax step.");
        market.tax_rate=7;market.tax_popularity=-200;market.upcoming_total_popularity=100;
        MineralRequire(FrontierTax(&market)==8,"At cap +4 could not be converted to a neutral forecast.");
        market.tax_rate=8;market.tax_popularity=-300;market.upcoming_total_popularity=0;
        MineralRequire(FrontierTax(&market)==8,"A neutral forecast at 100 was taxed down.");
        market.popularity=48;market.tax_popularity=0;market.upcoming_total_popularity=-200;market.gold=20;market.total_food=6;
        MineralRequire(FrontierTax(&market)==3,"A failing settlement spent its last operating cash on a bribe.");
        market.population=100;market.total_food=100;market.resources[10]=98;
        market.resources[2]=204;market.trade_sell_amounts[2]=5;
        MineralRequire(!bot.CanExport(&market,2,FrontierWoodReserve),"A sale would have left fewer than 200 planks.");
        market.resources[2]=205;
        MineralRequire(bot.CanExport(&market,2,FrontierWoodReserve),"Wood exceeding the reserve by a full batch was held.");
        MineralRequire(bot.SurplusFood(&market)==0,"Population-sized food reserve was sold.");
        market.total_food=132;market.resources[10]=10;market.resources[11]=71;market.resources[12]=51;
        MineralRequire(bot.SurplusFood(&market)==11,"Surplus cheese was ignored.");
        bot.marketRequests[11]=30;
        MineralRequire(bot.SurplusFood(&market)==0,"A promised ally shipment was spent.");
        market.total_food=200;
        MineralRequire(bot.SurplusFood(&market)==12,"Reserved cheese displaced exportable surplus meat.");
        var service=bot.QuarryOxService(own);
        MineralRequire(service.Values.Sum()==2 && Count(service,2)==1 && Count(service,3)==1,
            "Tethers were counted against more than one quarry.");
        MineralRequire(bot.QuarryOxNeed(own[1],own)==3,"Native throughput tuning did not provide three handlers.");
        bot.stoneShortSince=1000;bot.lastStoneSurvey=8000;
        MineralRequire(bot.QuarryOxNeed(own[1],own)==3,"A nearby quarry requested an unneeded fourth handler.");
        var distant=own.Where(b=>b.Type!=10).ToList();distant.Add(new Building{Id=7,Owner=1,Type=10,X=90,Y=100});
        MineralRequire(bot.QuarryOxNeed(own[1],distant)==4,"Sustained long-haul shortage did not request a fourth handler.");
        var blockedOwn=own.Where(b=>b.Id!=3 && b.Id!=5).Concat(new[]{
            new Building{Id=3,Owner=1,Type=20,X=190,Y=100},new Building{Id=5,Owner=1,Type=4,X=187,Y=100}}).ToList();
        bot.mineralTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,structure_layer=(short)(x<=166?30:0)};
        int oxX=0,oxY=0;
        MineralRequire(bot.FrontierOxSite(blockedOwn,ref oxX,ref oxY) && oxX>166,
            "An obstructed quarry prevented a different quarry getting transport.");
        bot.mineralTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,town_iron=(short)(x==160 && y==100?1:0)};
        MineralRequire(bot.FrontierMineralReserved(4,158,100) && !bot.FrontierMineralReserved(5,160,100),
            "An unrelated building could consume the mine footprint.");
        bot.mineralTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,structure_layer=(short)(x==150 && y==99?12:0)};
        int px=0,py=0;
        MineralRequire(!bot.FrontierMineralSite(new Plan("iron",1,98),new List<int>{151*800+100},ref px,ref py),
            "A mine candidate overlapped an occupied tile outside its cursor.");
        int reads=0;bot.mineralTerrain=(x,y)=>{reads++;return new E.LogicDebugInfo{path_connection_layer=1};};
        MineralRequire(!bot.FrontierMineralSite(new Plan("iron",1,98),new List<int>{151*800+100},ref px,ref py) && reads==0,
            "An exhausted deposit was rescanned before its backoff elapsed.");
        bot.lastTrial[5]=1200;
        MineralRequire(bot.FrontierMineralSite(new Plan("iron",1,98),new List<int>{151*800+100},ref px,ref py) && reads>0,
            "An exhausted deposit never refreshed after demolition could free space.");
        E.PlayStateReturnData hud=new E.PlayStateReturnData();hud.population=264;hud.total_food=100;hud.gold=5000;
        bot.growthStage=4;bot.SurveyStoneSupply(1200,&hud,own);
        MineralRequire(bot.frontierQuarryGoal>6,"A grown settlement retained the fixed six-quarry limit.");
        bot.SetPeaceMinutes(30);hud.population=190;
        MineralRequire(bot.FrontierBuildAllowed(new Plan("hovel",30,50),&hud),"Population190 prevented housing replacements.");
        Console.WriteLine("Mineral footprint, reserved ground and unique ox allocation checks passed.");
    }
}
