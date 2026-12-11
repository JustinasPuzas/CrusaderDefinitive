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

internal static class FrontierTowerScreenProbe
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
    {
        if(args[2]=="fixture")TowerScreenFixture.Write(args[0],args[1]);
        else if(args[2]=="geometry") {E.sendPath(Path.Combine(args[0],"StreamingAssets"),Path.Combine(args[1],"auto.sav"),args[1]);Captain.CheckScreenGeometry();}
        else Captain.CheckNativeScreen(args[0],args[1],args[2],args.Length>3?Int32.Parse(args[3]):281);
    }
}

internal sealed unsafe class TowerScreenFixture : NativeMapSession
{
    internal static void Write(string data,string work)
    {
        for(int depth=0;depth<=3;depth++) {
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
            var writer=new TowerScreenFixture();var map=new E.LoadMapReturnData();
            E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
            byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
            fixed(byte* p=original)if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Could not load editor fixture.");
            int owner=depth==3?1:2;
            writer.Tick();E.DLL_SetEditorPlayer(owner);
            E.DLL_StartMapAction(113);E.DLL_MapAction(113,310,390,0,owner,false,false,1);writer.Tick();
            var tower=new Battlefield().Buildings().FirstOrDefault(b=>b.Owner==owner && b.Type==77);
            if(tower==null)throw new InvalidDataException("Editor tower placement failed.");
            var bot=new Captain(2,"fixture",false,new[]{1});
            var cells=bot.ScreenFixtureCells(tower,depth==3?0:depth);
            foreach(var cell in cells) {
                E.DLL_StartMapAction(25);
                for(int phase=0;phase<=3;phase++) {writer.TickAt(cell[0],cell[1]);E.DLL_MapAction(25,cell[0],cell[1],0,2,false,true,phase);}
            }
            E.DLL_SetEditorPlayer(1);E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS,260,393,0,1,false,false,1);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS,260,393,0,1,false,false,3);writer.Tick();
            for(int i=0;i<2;i++) {
                E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS);
                E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,259,392+i,0,1,false,false,1);
                E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,259,392+i,0,1,false,false,3);writer.Tick();
            }
            byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"screen"+depth+".map"));
            fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Could not save screen fixture.");
        }
    }
}

public sealed unsafe partial class Captain
{
    private static void ScreenRequire(bool value,string reason) {if(!value)throw new InvalidDataException(reason);}
    internal List<int[]> ScreenFixtureCells(Building tower,int depth)
    {
        enemy=new Building{X=tower.X-50,Y=tower.Y};
        return Enumerable.Range(1,depth).SelectMany(d=>TowerScreenCells(tower,d)).ToList();
    }
    internal static void CheckScreenGeometry()
    {
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";
        bot.home=new Building{Id=1,Owner=1,Type=41,X=280,Y=300};bot.enemy=new Building{Id=2,Owner=2,Type=41,X=550,Y=300};
        var tower=new Building{Id=3,Owner=1,Type=77,X=310,Y=300};bot.curtain=new List<Site>();
        bot.castleTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,structure_layer=(short)(x>=310 && x<=316 && y>=300 && y<=306?3:0)};
        var first=bot.TowerScreenCells(tower,1).ToList();var second=bot.TowerScreenCells(tower,2).ToList();
        ScreenRequire(first.Any(p=>p[0]==317 && p[1]==303) && first.Any(p=>p[0]==313 && p[1]==299) &&
            first.Any(p=>p[0]==313 && p[1]==307) && second.Any(p=>p[0]==318 && p[1]==303) &&
            second.Any(p=>p[0]==313 && p[1]==298) && second.Any(p=>p[0]==313 && p[1]==308) &&
            first.All(p=>p[0]>=310) && second.All(p=>p[0]>=310),
            "Tower courses failed to protect both exposed flanks while retaining the rear.");
        var sites=new List<Building>{bot.home,bot.enemy,tower};
        ScreenRequire(bot.TowerScreenClear(317,303,tower,sites),"Open tower front rejected a short screen.");
        bot.curtain.Add(new Site{Mapper=27,X=317,Y=303,EndX=322,EndY=303});
        ScreenRequire(!bot.TowerScreenClear(317,303,tower,sites),"Screen blocked a stair landing.");bot.curtain.Clear();
        bot.curtain.Add(new Site{Mapper=145,X=321,Y=303});
        ScreenRequire(!bot.TowerScreenClear(317,303,tower,sites),"Screen blocked a gate road.");bot.curtain.Clear();
        sites.Add(new Building{Id=4,Owner=1,Type=20,X=340,Y=303});
        ScreenRequire(!bot.TowerScreenClear(317,303,tower,sites),"Screen blocked a worker corridor.");
        bot.castleTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=(short)(y==303?1:0)};
        ScreenRequire(!bot.WallCoursePassage(317,303),"Screen closed a narrow terrain crossing.");
        bot.castleTerrain=(x,y)=>x>=310 && x<=316 && y>=300 && y<=306 ?
            new E.LogicDebugInfo{path_connection_layer=1,structure_layer=3} :
            x==311 && (y<300 || y>306) ? new E.LogicDebugInfo{height_layer=98,wall_gfx_layer=1,path_connection_layer=1} :
            new E.LogicDebugInfo{path_connection_layer=1};
        first=bot.TowerScreenCells(tower,1).ToList();
        ScreenRequire(first.Any(p=>p[0]==312 && p[1]==299) && first.All(p=>p[0]>311),
            "Actual adjoining curtain did not limit protection to the exposed part of each flank.");
        // The same geometry works in all rotations and every Frontier plan.
        foreach(string name in FrontierLords.Names)foreach(var face in new[]{new[]{1,0},new[]{-1,0},new[]{0,1},new[]{0,-1}}) {
            bot.frontierName=name;bot.frontX=face[0];bot.frontY=face[1];
            var layout=bot.Layout(20,0,12);
            var post=layout.First(p=>p.Mapper==110);
            int forward=(post.X-bot.home.X)*face[0]+(post.Y-bot.home.Y)*face[1];
            ScreenRequire(forward==21 && layout.Any(p=>p.TowerAccess && p.X==post.X-2*face[0] && p.Y==post.Y-2*face[1]),
                "A Frontier plan lost its projecting lookout or rear connection.");
        }
        bot.frontierName=null;
        ScreenRequire(bot.Layout(20,0,12).Where(p=>p.Mapper==110).All(p=>
            (p.X-bot.home.X)*bot.frontX+(p.Y-bot.home.Y)*bot.frontY==20),"Legacy layout was changed by tower projection.");
        var keeps=new List<Building>{bot.home,new Building{Id=5,Owner=3,Type=41,X=312,Y=304}};
        var buildings=keeps.Concat(new[]{bot.enemy}).ToList();
        var ring=TeamEnclosure.Outer(keeps,bot.enemy,buildings,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1},null,30,true,true);
        ScreenRequire(ring!=null,"Open terrain lost its Frontier enclosure candidate.");
        var outline=ring.Sites.Where(p=>p.Mapper==25 && !p.TowerAccess).ToList();
        int left=outline.Min(p=>p.X),right=outline.Max(p=>p.X),top=outline.Min(p=>p.Y),bottom=outline.Max(p=>p.Y);
        var posts=ring.Sites.Where(p=>(p.Mapper==110 || p.Mapper==113) && !p.KeepPost).ToList();
        ScreenRequire(posts.Count>=2 && posts.All(p=>p.X==left-1 || p.X==right+1 || p.Y==top-1 || p.Y==bottom+1),
            "A Frontier enclosure tower failed to project from its curtain.");
        foreach(var post in posts)ScreenRequire(ring.Sites.Any(p=>p.ForTower==post && p.TowerAccess && p.X>left && p.X<right && p.Y>top && p.Y<bottom) &&
            ring.Sites.Any(p=>p.ForTower==post && p.Mapper==27),"Projection lost a tower's inward connection or assigned stairs.");
        var smallOnly=TeamEnclosure.Import(ring.Export(),keeps);
        smallOnly.Sites.RemoveAll(p=>p.Mapper==113 || p.ForTower!=null && p.ForTower.Mapper==113);
        var refreshed=smallOnly.WithWorkerGates(bot.enemy,buildings,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1});
        ScreenRequire(refreshed.Sites.Where(p=>(p.Mapper==110 || p.Mapper==113) && !p.KeepPost)
            .All(p=>p.X==left-1 || p.X==right+1 || p.Y==top-1 || p.Y==bottom+1),"A small-only Frontier re-survey moved its lookouts behind the curtain.");
        var oldRing=TeamEnclosure.Outer(keeps,bot.enemy,buildings,(x,y)=>new E.LogicDebugInfo{path_connection_layer=1},null,30,true);
        ScreenRequire(oldRing!=null && oldRing.Sites.Where(p=>(p.Mapper==110 || p.Mapper==113) && !p.KeepPost)
            .All(p=>p.X>left && p.X<right && p.Y>top && p.Y<bottom),"Legacy enclosure candidates were changed by projection.");
        Console.WriteLine("Tower front and both flank courses, adjoining curtain, four Frontier plans/rotations, legacy layout, stairs, gates, worker corridors and narrow terrain checks passed.");
    }
    internal static void CheckNativeScreen(string data,string work,string mode,int seed)
    {
        bool construction=mode=="construction";int depth=construction?3:Int32.Parse(mode.Substring(6));
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.starting_gamespeed=40;setup.starting_goods_level=3;setup.advanced_skirmish_options=1;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Catapult probe",1,true,-1);E.RegisterMPPlayer(2,"Tower probe",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"screen"+depth+".map"),seed);
        var simulation=OfflineSimulation.Start(seed);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{});};wait(100);
        var tower=board.Buildings().Single(b=>b.Owner==(construction?1:2) && b.Type==77);
        if(construction) {
            var bot=new Captain(1,"probe",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};bot.curtain=new List<Site>();
            bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
            bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
            var player=new PlayerOrders(1);
            foreach(string key in new[]{"market","granary"})for(int radius=10;radius<=30;radius+=10)
                foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                    var option=BuildOption.Find(key);
                    if(board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure))continue;
                    player.Build(option,bot.home.X+dx,bot.home.Y+dy);wait(4);
                }
            for(int i=0;i<20;i++){player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
            for(int i=0;i<25;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(3);}
            // Native editor tower has no access. Add the same paid wall and stair used by the controller.
            foreach(var site in new[]{new Site{Mapper=25,X=tower.X+7,Y=tower.Y+3},new Site{Mapper=27,X=tower.X+8,Y=tower.Y+3,EndX=tower.X+13,EndY=tower.Y+3}}) {
                E.DLL_StartMapAction(site.Mapper);bot.drawing=site;bot.drawPhase=0;bot.MouseX=site.X;bot.MouseY=site.Y;
                while(bot.drawing!=null)simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>bot.DrawWall());wait(5);
            }
            bot.frontierEarlyPost=new List<Site>{new Site{Mapper=27,X=tower.X+8,Y=tower.Y+3,EndX=tower.X+13,EndY=tower.Y+3}};
            int before=0,after=0,lastStone=0,paidWallDebits=0,wallDebitWindow=0;
            simulation.Step(-1,-1,(hud,selected)=>before=hud->resources[4]);
            lastStone=before;
            for(int tick=1000;tick<=9000;tick++)simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                if(tick<wallDebitWindow && hud->resources[4]<lastStone)paidWallDebits+=lastStone-hud->resources[4];
                if(bot.drawing!=null)bot.DrawWall();
                else if(tick%60==0 && bot.WidenFrontierWall(tick,hud,board.Buildings()))wallDebitWindow=tick+12;
                after=hud->resources[4];
                lastStone=after;
            });
            int built=bot.TowerScreenCells(tower,1).Concat(bot.TowerScreenCells(tower,2)).Count(p=>OwnWall(Terrain(p[0],p[1]),1));
            Console.WriteLine("Native protective wall cells "+built+", stone debits while drawing "+paidWallDebits+"; stock "+before+" to "+after+".");
            ScreenRequire(built>0 && paidWallDebits>0,"The production controller failed to pay for real protective walls.");
            var legacy=new Captain(1,"width regression",false,new[]{2});legacy.frontierName="The Copper Rider";
            legacy.home=new Building{Id=1,Owner=1,Type=41,X=280,Y=300};legacy.enemy=new Building{Id=2,Owner=2,Type=41,X=550,Y=300};
            legacy.curtain=Enumerable.Range(320,5).Select(x=>new Site{Mapper=25,X=x,Y=330,Confirmed=true}).ToList();
            legacy.curtain.Add(new Site{Mapper=27,X=250,Y=302});
            legacy.castleTerrain=(x,y)=>x==250 && y==302 ? new E.LogicDebugInfo{height_layer=2,wall_gfx_layer=1,path_connection_layer=1} :
                y==330 && x>=320 && x<=324 ? new E.LogicDebugInfo{height_layer=98,default_height_layer=8,wall_gfx_layer=1,logic_layer=256,wall_owner_layer=0,path_connection_layer=1} :
                new E.LogicDebugInfo{path_connection_layer=1};
            E.PlayStateReturnData budget=new E.PlayStateReturnData();budget.resources[4]=45;budget.total_food=80;budget.gold=3000;
            var forts=new List<Building>{legacy.home,legacy.enemy,new Building{Id=3,Owner=1,Type=77,X=260,Y=300},new Building{Id=4,Owner=1,Type=46,X=300,Y=300}};
            ScreenRequire(legacy.WidenFrontierWall(1000,&budget,forts) && legacy.pendingWallDepth==2 && legacy.drawing.Y==331 && !legacy.pendingTowerScreen,
                "Protective tower screens prevented the existing second wall course.");
            Console.WriteLine("Existing perimeter wall widening still selects an exposed second course.");return;
        }
        var catapult=board.Army().Single(u=>u.Owner==1 && u.Type==39);
        var layout=new Captain(2,"layout",false,new[]{1});
        var screenCells=layout.ScreenFixtureCells(tower,depth);
        int wallCount=screenCells.Count(p=>OwnWall(Terrain(p[0],p[1]),2));
        ScreenRequire(wallCount==screenCells.Count,"The native fixture is missing protective wall tiles.");
        var crew=board.Army().Where(u=>u.Owner==1 && u.Type==30).ToList();
        ScreenRequire(crew.Count==2,"Catapult crew fixture is missing.");
        var man=new TroopOrder(1,crew,catapult.X,catapult.Y,new[]{catapult.Id});
        for(int tick=0;tick<800;tick++)simulation.Step(man.MouseX,man.MouseY,(hud,selected)=>{if(!man.Complete)man.Advance(true,true,Enums.eMappers.MAPPER_STANCE_STAND);});
        var attack=new TroopOrder(1,new[]{catapult},tower.X+3,tower.Y+3);
        int startHealth=tower.Health,minHealth=startHealth,selectedCount=0,damageFrames=0,lastHealth=startHealth;
        for(int tick=0;tick<7000;tick++)simulation.Step(attack.MouseX,attack.MouseY,(hud,selected)=>{
            if(!attack.Complete)attack.Advance(true,true,Enums.eMappers.MAPPER_STANCE_STAND);
            selectedCount=Math.Max(selectedCount,hud->numSelectedChimps);
            var current=board.Buildings().FirstOrDefault(b=>b.Id==tower.Id);int health=current==null?0:current.Health;
            if(health<lastHealth)damageFrames++;lastHealth=health;minHealth=Math.Min(minHealth,health);
        });
        int damage=startHealth-minHealth;
        Console.WriteLine("Native seed "+seed+" screen depth "+depth+" ("+wallCount+" walls) tower health "+startHealth+" to "+minHealth+", damage events "+damageFrames+", selected "+selectedCount+".");
        File.WriteAllText(Path.Combine(work,"damage"+depth+"-"+seed+".json"),new JavaScriptSerializer().Serialize(new{seed,depth,damage,startHealth,minHealth,damageFrames,wallCount}));
    }
}
