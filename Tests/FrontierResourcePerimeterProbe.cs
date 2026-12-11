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

internal static class FrontierResourcePerimeterProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
        if(args.Length>2 && args[2]=="fixture") {ResourceDistrictFixture.Write(args[0],args[1]);return;}
        Check(args[0],args[1]);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        Captain.CheckResourceDistrict();
        Captain.CheckNativeResourceDistrict(data,work);
    }
}

public sealed unsafe partial class Captain
{
    private static void ResourceRequire(bool ok,string reason) {if(!ok)throw new Exception(reason);}
    internal static void CheckResourceDistrict()
    {
        var bot=new Captain(1,"test",false,new[]{3},new[]{2});
        bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1,2};
        bot.home=new Building{Id=1,Owner=1,Type=40,X=300,Y=300};
        bot.curtain=new List<Site>();
        var resources=new List<Building>{
            new Building{Id=3,Owner=1,Type=5,X=350,Y=296},
            new Building{Id=4,Owner=1,Type=20,X=350,Y=304}};
        var buildings=new List<Building>{bot.home};buildings.AddRange(resources);
        var open=new E.LogicDebugInfo{path_connection_layer=1};
        bot.resourceTerrain=(x,y)=>open;
        HashSet<int> roads;
        var plan=bot.PlanResourceDistrict(resources,buildings,out roads);
        ResourceRequire(plan!=null && roads.Count>0,"An accessible mining cluster received no gated district.");
        bot.resourcePerimeter=plan;bot.resourceRoads.UnionWith(roads);
        ResourceRequire(roads.Any(p=>bot.FrontierResourceReserved(p/800,p%800)),"Worker roads were not reserved.");
        ResourceRequire(!plan.IsClosed(buildings,bot.resourceTerrain),"A blueprint counted as paid protection.");
        var foreign=new Building{Id=8,Owner=2,Type=32,X=350,Y=300};buildings.Add(foreign);
        ResourceRequire(bot.PlanResourceDistrict(resources,buildings,out roads)==null,"A teammate's resource ownership was enclosed privately.");
        buildings.Remove(foreign);
        bot.resourceTerrain=(x,y)=>x==325 ? new E.LogicDebugInfo{logic_layer=0x100000} : open;
        ResourceRequire(bot.PlanResourceDistrict(resources,buildings,out roads)==null,"A district with no return path crossed an impassable river.");
        bot.resourceTerrain=(x,y)=>x>=330 ? new E.LogicDebugInfo{logic_layer=0x200000,path_connection_layer=1} : open;
        ResourceRequire(bot.PlanResourceDistrict(resources,buildings,out roads)==null,"A walkable unbuildable ford supplied a wall contour.");
        bot.resourceTerrain=(x,y)=>open;
        bot.shared=TeamEnclosure.Outer(new List<Building>{bot.home},resources[0],buildings,bot.resourceTerrain,null,42);
        ResourceRequire(bot.shared!=null && bot.PlanResourceDistrict(resources,buildings,out roads)==null,"A private district intersected an existing friendly perimeter road.");
        bot.shared=null;
        bot.curtain=new List<Site>{new Site{Mapper=27,X=291,Y=300,EndX=296,EndY=300}};
        buildings.Add(new Building{Id=12,Owner=1,Type=74,X=286,Y=298});
        buildings.Add(new Building{Id=13,Owner=1,Type=45,X=310,Y=300});
        bot.resourceTerrain=(x,y)=>x==291 && y==300 || x==280 && y>=276 && y<=324 ?
            new E.LogicDebugInfo{path_connection_layer=1,logic_layer=256,wall_gfx_layer=1,height_layer=98,default_height_layer=8,wall_owner_layer=0}:open;
        ResourceRequire(!bot.ResourceHomeReady(20000,buildings) && bot.ResourceHomeReady(22400,buildings),"Anchored paid home defenses did not receive a stability interval.");
        bot.resourceTerrain=(x,y)=>open;
        ResourceRequire(!bot.ResourceHomeReady(23000,buildings) && bot.resourceHomeStable==0,"Lost home cover retained a stale stability interval.");
        E.PlayStateReturnData budget=new E.PlayStateReturnData();budget.gold=10000;budget.total_food=100;budget.resources[4]=200;
        bot.resourcePerimeter=null;bot.frontierName=null;
        ResourceRequire(!bot.BuildFrontierResourcePerimeter(24000,&budget,resources,buildings),"Resource defenses changed a legacy lord.");
        bot.frontierName="The Copper Rider";
        bot.resourceTerrain=(x,y)=>x==291 && y==300 || x==280 && y>=276 && y<=324 ?
            new E.LogicDebugInfo{path_connection_layer=1,logic_layer=256,wall_gfx_layer=1,height_layer=98,default_height_layer=8,wall_owner_layer=0}:open;
        bot.resourceHomeStable=20000;
        budget.gold=2199;budget.total_food=80;budget.resources[2]=25;
        bot.SurveyResourcePerimeter(24000,&budget,resources,buildings);
        ResourceRequire(bot.resourcePerimeter==null,"A resource ring spent the operating cash reserve.");
        budget.gold=3000;budget.total_food=64;bot.nextResourceSurvey=0;
        bot.SurveyResourcePerimeter(26000,&budget,resources,buildings);
        ResourceRequire(bot.resourcePerimeter==null,"A resource ring expanded before food was ample.");
        var supplied=new List<Building>(resources);
        supplied.Add(new Building{Owner=1,Type=20,X=305,Y=310});supplied.Add(new Building{Owner=1,Type=20,X=310,Y=310});
        for(int i=0;i<6;i++)supplied.Add(new Building{Owner=1,Type=4,X=305,Y=310+i});
        budget.total_food=80;budget.resources[4]=39;bot.nextResourceSurvey=0;
        bot.SurveyResourcePerimeter(28000,&budget,supplied,buildings);
        ResourceRequire(bot.resourcePerimeter==null,"A productive economy discarded its repair-stone floor.");
        budget.resources[4]=40;bot.nextResourceSurvey=0;
        bot.SurveyResourcePerimeter(30000,&budget,supplied,buildings);
        ResourceRequire(bot.resourcePerimeter!=null && bot.FrontierResourceStoneDemand>0,"A supplied economy could not start a resource ring at40stone.");
        bot.resourcePerimeter=null;bot.nextResourceSurvey=0;
        var trading=new List<Building>(resources){new Building{Id=50,Owner=1,Type=26,X=304,Y=304},
            new Building{Id=51,Owner=1,Type=4,X=307,Y=307},new Building{Id=52,Owner=1,Type=4,X=310,Y=307}};
        budget.resources[4]=48;budget.trade_buy_costs[4]=70;budget.gold=2200;
        bot.SurveyResourcePerimeter(32000,&budget,trading,buildings);
        ResourceRequire(bot.resourcePerimeter==null && bot.resourceSurveyStatus.Contains("fund the full district"),"A trading lord committed its army cash to an unfunded ring.");
        budget.gold=5000;bot.nextResourceSurvey=0;
        bot.SurveyResourcePerimeter(34000,&budget,trading,buildings);
        ResourceRequire(bot.resourcePerimeter!=null,"A cash-backed trading lord with48stone and2oxen could not fund a safe ring.");
        bot.resourcePerimeter=null;bot.nextResourceSurvey=0;
        bot.SurveyResourcePerimeter(36000,&budget,new List<Building>{trading[2]},buildings);
        ResourceRequire(bot.resourcePerimeter==null && bot.resourceSurveyStatus.Contains("no exposed eligible"),"A missing resource cluster was confused with insufficient funding.");
        Console.WriteLine("Resource geometry, reservations, physical closure, ownership, ford and return-route rejection passed.");
    }

    internal static void CheckNativeResourceDistrict(string data,string work)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Resource probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"resource-district.map"),281);
        var simulation=OfflineSimulation.Start(281);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{});};
        wait(120);
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);bot.curtain=new List<Site>();
        var player=new PlayerOrders(1);
        for(int radius=10;radius<=24 && !board.Buildings().Any(b=>b.Owner==1 && b.Type==26);radius+=7)
            foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                player.Build(BuildOption.Find("market"),bot.home.X+dx,bot.home.Y+dy);wait(4);
            }
        ResourceRequire(board.Buildings().Any(b=>b.Owner==1 && b.Type==26),"Could not build the native fixture market.");
        int quote=0,beforeGold=0,afterGold=0,beforeStone=0,afterStone=0,controlBefore=0,controlAfter=0,measuredDebit=0;
        for(int purchase=0;purchase<6;purchase++) {
            simulation.Step(-1,-1,(hud,selected)=>controlBefore=hud->gold);wait(3);
            simulation.Step(-1,-1,(hud,selected)=>controlAfter=hud->gold);
            simulation.Step(-1,-1,(hud,selected)=>{quote=hud->trade_buy_costs[4];beforeGold=hud->gold;beforeStone=hud->resources[4];});
            player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(3);
            simulation.Step(-1,-1,(hud,selected)=>{afterGold=hud->gold;afterStone=hud->resources[4];});
            if(controlAfter-controlBefore+beforeGold-afterGold==quote && afterStone-beforeStone==5)measuredDebit=quote;
            if(measuredDebit>0)break;
        }
        Console.WriteLine("Native stone quote="+quote+", matched-control purchase debit="+measuredDebit+" for5stone.");
        ResourceRequire(measuredDebit==quote && quote>0,"Matched controls did not confirm the five-stone native quote.");
        for(int i=0;i<54;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(3);}
        foreach(var point in new[]{new[]{312,400},new[]{324,400}}) {
            player.Build(BuildOption.Find("iron"),point[0],point[1]);wait(4);
        }
        var cluster=board.Buildings().Where(b=>b.Owner==1 && b.Type==5).ToList();
        Console.WriteLine("Native paid mines="+cluster.Count+"; home="+bot.home.X+","+bot.home.Y);
        ResourceRequire(cluster.Count==2,"The editor fixture did not accept two paid mines.");
        HashSet<int> roads;
        var plan=bot.PlanResourceDistrict(cluster,board.Buildings(),out roads);
        ResourceRequire(plan!=null,"No feasible native farm/mine cluster could be surveyed.");
        Console.WriteLine("Native surveyed district resources="+cluster.Count+", sites="+plan.Sites.Count+", gate="+plan.Sites[0].X+","+plan.Sites[0].Y+", worker road cells="+roads.Count);
        bot.resourcePerimeter=plan;bot.resourceRoads.UnionWith(roads);bot.resourceCurtain=plan.WorkFor(1,new[]{1}).Select(LocalSite).ToList();
        // Exercise the production placement/confirmation path, with an already
        // surveyed district so this test isolates paid construction from home policy.
        int issued=0;
        for(int tick=24000;tick<90000 && !bot.resourceClosed;tick++) {
            int now=tick;
            simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                if(bot.drawing!=null)bot.DrawWall();
                else if(now%60==0) {
                    if(hud->resources[4]<60)player.Buy(Enums.Goods.STORED_STONE_BLOCKS);
                    // The fixture's economy is intentionally idle. Policy budgets
                    // are checked separately; use a view with ample operating cash.
                    var view=*hud;view.gold=Math.Max(2500,view.gold);view.total_food=Math.Max(80,view.total_food);
                    var buildings=board.Buildings();
                    if(bot.BuildFrontierResourcePerimeter(now,&view,buildings.Where(b=>b.Owner==1).ToList(),buildings))issued++;
                }
            });
        }
        ResourceRequire(bot.resourceClosed && plan.IsClosed(board.Buildings(),Terrain),"Paid native walls and gate never formed the surveyed contour.");
        int left=plan.Sites.Min(s=>s.X),right=plan.Sites.Max(s=>s.X),top=plan.Sites.Min(s=>s.Y),bottom=plan.Sites.Max(s=>s.Y);
        var liveRoads=new HashSet<int>();
        var gates=plan.Sites.Where(s=>s.Mapper==144 || s.Mapper==145).ToList();
        ResourceRequire(gates.Count>=2,"The two-mine district lacks a second usable exit.");
        foreach(var gate in gates) {
            int nx,ny;plan.GateDirection(gate,out nx,out ny);
            ResourceRequire(board.Buildings().Any(b=>b.Owner==1 && TeamEnclosure.Gate(b.Type) && SupportDistance(b.X,b.Y,gate.X,gate.Y)<=3),"A district gatehouse was not physically built.");
            ResourceRequire(bot.ResourcePaths(plan,cluster,board.Buildings(),gate.X-nx*5,gate.Y-ny*5,left,right,top,bottom,true,liveRoads),"Paid district cut access to a real mine.");
            ResourceRequire(bot.ResourcePaths(plan,new List<Building>{bot.home},board.Buildings(),gate.X+nx*8,gate.Y+ny*8,
                Math.Min(left,bot.home.X)-18,Math.Max(right,bot.home.X)+18,Math.Min(top,bot.home.Y)-18,Math.Max(bottom,bot.home.Y)+18,false,liveRoads),"Paid district cut the real return path to home.");
        }
        ResourceRequire(board.Buildings().Count(b=>b.Owner==1 && FrontierResourceBuilding(b))>=cluster.Count,"Resource perimeter destroyed the farms/mines.");
        Console.WriteLine("Native district closed with "+gates.Count+" gates around "+cluster.Count+" real farms/mines after "+issued+" paid placement actions; worker reservations="+roads.Count+", post-build live worker route cells="+liveRoads.Count+".");
    }
}

internal sealed unsafe class ResourceDistrictFixture : NativeMapSession
{
    internal static void Write(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var editor=new ResourceDistrictFixture();E.LoadMapReturnData map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)
            if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Could not open fixture editor.");
        editor.Tick();E.DLL_SetEditorPlayer(1);
        foreach(int mapper in new[]{(int)Enums.eMappers.MAPPER_DELETE_EDITOR,(int)Enums.eMappers.MAPPER_LAND,(int)Enums.eMappers.MAPPER_GRASS}) {
            E.DLL_StartMapAction(mapper);
            for(int x=286;x<=354;x+=4)for(int y=370;y<=442;y+=4) {
                E.DLL_MapAction(mapper,x,y,5,1,false,false,1);editor.TickAt(x,y);
                E.DLL_MapAction(mapper,x,y,5,1,false,false,3);editor.TickAt(x,y);
            }
            editor.Tick();
        }
        E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_IRON);
        foreach(int x in new[]{312,324}) {
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_IRON,x,400,5,1,false,false,1);editor.TickAt(x,400);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_IRON,x,400,5,1,false,false,3);editor.TickAt(x,400);
        }
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"resource-district.map"));
        fixed(byte* p=path)
            if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Could not save resource fixture.");
    }
}
