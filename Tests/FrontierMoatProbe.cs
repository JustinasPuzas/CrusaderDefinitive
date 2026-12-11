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

internal static class FrontierMoatProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
            SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"));
            Check(args);
            return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string[] args)
    {
        if(args[2]=="fixture") MoatFixture.Write(args[0],args[1]);
        else if(args[2]=="geometry") {E.sendPath(Path.Combine(args[0],"StreamingAssets"),Path.Combine(args[1],"auto.sav"),args[1]);Captain.CheckMoatGeometry();}
        else if(args[2]=="extension") Captain.CheckNativeMoatExtension(args[0],args[1]);
        else if(args[2]=="wallstart") Captain.CheckNativeMoatExtension(args[0],args[1],true);
        else if(args[2]=="reload")MoatSaveProbe.Reload(args[0],args[1]);
        else if(args[2]=="plateau")MoatSaveProbe.Plateau(args[0],args[1]);
        else Captain.CheckNativeMoat(args[0],args[1],args[2]=="engineers");
    }
}

internal sealed unsafe class MoatFixture : NativeMapSession
{
    internal static void Write(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var writer=new MoatFixture();var map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Fixture map load failed.");
        writer.Tick();E.DLL_SetEditorPlayer(1);
        for(int i=0;i<8;i++) {
            E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_PEOPLE_SPEARMEN);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_SPEARMEN,245+i,365,0,1,false,false,1);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_SPEARMEN,245+i,365,0,1,false,false,3);
            writer.Tick();
        }
        for(int i=0;i<4;i++) {
            E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,260+i,390,0,1,false,false,1);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,260+i,390,0,1,false,false,3);
            writer.Tick();
        }
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"moat.map"));
        fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Fixture save failed.");
    }
}

internal sealed unsafe class MoatSaveProbe : NativeMapSession
{
    internal static void Reload(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"reload-auto.sav"),work);
        var info=new E.LoadMapReturnData();E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&info);
        var setup=E.initMultiplayerGame(true,new byte[0]);setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Moat probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"moat-chain.sav"));
        fixed(byte* p=path)if(E.DLL_LoadSaveGame(p,path.Length,(byte*)&info,false)<=0)throw new IOException("Native moat save reload failed.");
        var reader=new MoatSaveProbe();reader.Tick();Captain.CheckReloadedMoat(work);
    }
    internal static void Plateau(string data,string work) {Captain.CheckNativeMoatPlateau(data,work);}
}

public sealed unsafe partial class Captain
{
    private static void MoatRequire(bool condition,string reason) {if(!condition)throw new InvalidDataException(reason);}
    private static int[] BuildNativeMoatWall(Captain bot,OfflineSimulation simulation,Battlefield board)
    {
        for(int axis=0;axis<2;axis++)for(int dx=-60;dx<=60;dx+=3)for(int dy=-60;dy<=60;dy+=3) {
            bool horizontal=axis==0;int sx=bot.home.X+dx,sy=bot.home.Y+dy;
            int ox=horizontal?0:Math.Sign(dx),oy=horizontal?Math.Sign(dy):0;
            if(ox==0 && oy==0)continue;
            var wall=new List<Site>();bool clear=true;
            for(int d=-2;d<=19;d++) {
                int x=sx+(horizontal?d:0),y=sy+(horizontal?0:d);var ground=Terrain(x,y);
                if(ground.path_connection_layer<=0 || ground.structure_layer!=0 || ground.default_height_layer!=8 ||
                    ground.town_oasis>0 || ground.town_iron>0 || ground.town_stone_value>0 || TeamEnclosure.Wall(ground))clear=false;
                wall.Add(new Site{Mapper=25,X=x,Y=y});
            }
            var masonry=(bot.curtain ?? new List<Site>()).Concat(wall).ToList();
            if(!clear)continue;
            for(int i=0;i<6;i++)if(!bot.SafeMoatPatch(sx+(horizontal?i*3:0)+ox*6,
                sy+(horizontal?0:i*3)+oy*6,board.Buildings(),masonry))clear=false;
            if(!clear)continue;
            foreach(var site in wall) {
                E.DLL_StartMapAction(25);bot.drawing=site;bot.drawPhase=0;bot.MouseX=site.X;bot.MouseY=site.Y;
                while(bot.drawing!=null)simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>bot.DrawWall());
            }
            for(int tick=0;tick<10;tick++)simulation.Step(-1,-1,(hud,selected)=>{});
            bot.MouseX=bot.MouseY=-1;
            MoatRequire(wall.All(s=>bot.MoatStandingWall(s.X,s.Y)),"Native frontage wall was not fully purchased and standing.");
            bot.curtain.AddRange(wall);return new[]{sx,sy,ox,oy,horizontal?1:0};
        }
        throw new InvalidDataException("Could not locate six low-ground moat patches beside an affordable wall run.");
    }

    private static void CheckNativeMoatChain(Captain bot,List<Building> buildings,int minimum)
    {
        var complete=bot.frontierMoat.Where(p=>p.Completed).ToList();
        MoatRequire(complete.Count>=minimum && MoatComponent(complete[0],complete).Count==complete.Count,"Native moat water is not one continuous end-to-end chain.");
        var dry=bot.MoatDryGround(buildings,Enumerable.Empty<MoatFrontage>());
        foreach(var patch in complete) {
            var frontage=bot.MoatWallFrontage(patch.X,patch.Y);
            MoatRequire(frontage!=null,"Native water drifted away from its confirmed wall frontage.");
            MoatRequire(dry.Contains((patch.X-3*frontage.OutX)*800+patch.Y-3*frontage.OutY),"Native moat lost the dry work bank's route home.");
        }
        var planned=bot.frontierMoat.OrderBy(p=>p.X).ThenBy(p=>p.Y).ToList();
        var direction=bot.MoatWallFrontage(planned[0].X,planned[0].Y);
        var endpoints=new[]{new[]{planned[0].X-2*direction.AlongX,planned[0].Y-2*direction.AlongY},
            new[]{planned.Last().X+2*direction.AlongX,planned.Last().Y+2*direction.AlongY}};
        for(int side=0;side<2;side++) {
            var endpoint=endpoints[side];
            // A reloaded save can retain the next partially dug native patch
            // without any controller ledger. Follow that real continuation.
            for(int step=0;step<32 && (bot.moatTerrain(endpoint[0],endpoint[1]).logic_layer&(MoatFlag|PlannedMoatFlag))!=0;step++) {
                endpoint[0]+=(side==0?-3:3)*direction.AlongX;endpoint[1]+=(side==0?-3:3)*direction.AlongY;
            }
            MoatRequire(TeamEnclosure.NaturalBarrier(bot.moatTerrain(endpoint[0],endpoint[1])) || dry.Contains(endpoint[0]*800+endpoint[1]),
                "A native moat endpoint stranded its approach instead of meeting terrain or a dry escape.");
        }
        Console.WriteLine("Native continuous frontage: "+complete.Count+" adjoining patches, "+complete.Count*9+" water tiles, defended span >="+complete.Count*3+
            "; five-tile wall standoff and dry bank connected home.");
    }

    internal static void CheckMoatGeometry()
    {
        Func<Captain> create=()=>{
            var bot=new Captain(1,"geometry",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
            bot.home=new Building{Id=1,Owner=1,Type=41,X=300,Y=300};bot.enemy=new Building{Id=2,Owner=2,Type=41,X=500,Y=300};
            bot.curtain=new List<Site>();return bot;
        };
        var test=create();var sites=new List<Building>{test.home,test.enemy};
        test.moatTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=8,height_layer=8};
        test.curtain.Add(new Site{Mapper=110,X=330,Y=320,Confirmed=true});test.SurveyFrontierMoat(1000,sites,true);
        MoatRequire(test.frontierMoat.Count==0,"A tower plan created unrelated moat pools.");
        test.curtain.Clear();test.nextMoatSurvey=0;
        test.moatTerrain=(x,y)=>y==330 && x>=335 && x<=339 ? new E.LogicDebugInfo{path_connection_layer=1,height_layer=98,default_height_layer=8,wall_gfx_layer=1} :
            new E.LogicDebugInfo{path_connection_layer=1,height_layer=8,default_height_layer=8};
        test.SurveyFrontierMoat(1000,sites,true);MoatRequire(test.frontierMoat.Count==0,"A tiny wall produced an isolated starter patch.");
        Func<int,int,E.LogicDebugInfo> frontage=(x,y)=>y==330 && x>=335 && x<=380 ?
            new E.LogicDebugInfo{path_connection_layer=1,height_layer=98,default_height_layer=8,wall_gfx_layer=1} :
            new E.LogicDebugInfo{path_connection_layer=1,height_layer=8,default_height_layer=8};
        test.nextMoatSurvey=0;test.moatTerrain=frontage;test.SurveyFrontierMoat(1000,sites);
        MoatRequire(test.frontierMoat.Count>=3 && test.frontierMoat.Count<=4 &&
            MoatComponent(test.frontierMoat[0],test.frontierMoat).Count==test.frontierMoat.Count &&
            test.frontierMoat.All(p=>p.Y==336 && test.MoatWallFrontage(p.X,p.Y)!=null),"Starter did not form a useful continuous defended frontage.");
        var abandoned=test.frontierMoat.ToList();test.frontierMoat[1].MarkAttempts=4;test.nextMoatSurvey=0;
        test.SurveyFrontierMoat(3000,sites);
        MoatRequire(test.frontierMoat.All(p=>abandoned.All(old=>SupportDistance(p.X,p.Y,old.X,old.Y)>=3)) &&
            (test.frontierMoat.Count==0 || MoatComponent(test.frontierMoat[0],test.frontierMoat).Count>=3),
            "A rejected middle patch left disconnected pending pools or immediately retried the same rejected ground.");
        var anchored=create();anchored.moatTerrain=(x,y)=>x<=335 && y>=332 ? new E.LogicDebugInfo{logic_layer=0x100000} : frontage(x,y);
        anchored.SurveyFrontierMoat(1000,new List<Building>{anchored.home,anchored.enemy});
        var first=anchored.frontierMoat.OrderBy(p=>p.X).FirstOrDefault();
        MoatRequire(first!=null && TeamEnclosure.NaturalBarrier(anchored.moatTerrain(first.X-2,first.Y)),"A useful impassable endpoint lost priority to a detached strip.");
        var plateau=create();plateau.moatTerrain=(x,y)=>y==330 && x>=335 && x<=380 ?
            new E.LogicDebugInfo{path_connection_layer=1,height_layer=220,default_height_layer=130,wall_gfx_layer=1} :
            new E.LogicDebugInfo{path_connection_layer=1,height_layer=130,default_height_layer=130};
        plateau.SurveyFrontierMoat(1000,new List<Building>{plateau.home,plateau.enemy},true);
        MoatRequire(plateau.frontierMoat.Count==0,"Dry plateau received moat excavation requests.");
        var choke=create();choke.home.X=354;choke.home.Y=290;
        choke.moatTerrain=(x,y)=>x>=351 && x<=362 && y>=280 && y<=380 ? new E.LogicDebugInfo{path_connection_layer=1} : new E.LogicDebugInfo{logic_layer=0x100000};
        var farm=new Building{Id=3,Owner=1,Type=32,X=355,Y=360};var accessSites=new List<Building>{choke.home,choke.enemy,farm};
        var across=Enumerable.Range(0,4).Select(i=>new MoatFrontage{X=352+3*i,Y=326,AlongX=1,OutY=1}).ToList();
        var dry=choke.MoatDryGround(accessSites,Enumerable.Empty<MoatFrontage>());
        MoatRequire(MoatReaches(dry,farm) && !choke.MoatDryAccess(across,accessSites,dry),"The completed chain severed the only farm return route.");
        var saved=create();var water=new HashSet<int>();
        foreach(int x in new[]{337,340,343,346,349})for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)water.Add((x+dx)*800+336+dy);
        saved.moatTerrain=(x,y)=>water.Contains(x*800+y)?new E.LogicDebugInfo{logic_layer=MoatFlag}:frontage(x,y);
        saved.SurveyFrontierMoat(1000,new List<Building>{saved.home,saved.enemy});
        MoatRequire(saved.frontierMoat.Count==5 && saved.frontierMoat.All(p=>p.Completed),"A saved native frontage was not recognized without the old planning ledger.");
        var pools=create();water.Clear();
        foreach(int x in new[]{337,343,349})for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)water.Add((x+dx)*800+336+dy);
        pools.moatTerrain=(x,y)=>water.Contains(x*800+y)?new E.LogicDebugInfo{logic_layer=MoatFlag}:frontage(x,y);
        pools.SurveyFrontierMoat(1000,new List<Building>{pools.home,pools.enemy},true);
        MoatRequire(!pools.frontierMoat.Any(p=>p.Completed) && pools.frontierMoat.Count>=3 &&
            MoatComponent(pools.frontierMoat[0],pools.frontierMoat).Count==pools.frontierMoat.Count,"Unrelated legacy pools became moat extension anchors.");
        Console.WriteLine("Moat geometry: planned towers/tiny walls skipped; continuous frontage, natural endpoint, dry plateau, full-chain farm route and saved-water compatibility passed.");
    }

    internal static void CheckReloadedMoat(string work)
    {
        var board=new Battlefield();var bot=new Captain(1,"reload",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        bot.curtain=new List<Site>();
        var saved=File.ReadAllLines(Path.Combine(work,"moat-chain-water.txt")).Select(line=>line.Split(',')).Select(p=>new MoatCell{X=Int32.Parse(p[0]),Y=Int32.Parse(p[1])}).ToList();
        MoatRequire(saved.Count>=3 && saved.All(p=>bot.MoatPatchWater(p)==9),"Native save reload changed completed moat water.");
        bot.SurveyFrontierMoat(1000,board.Buildings());
        MoatRequire(bot.frontierMoat.Count(p=>p.Completed)>=3 && saved.All(p=>bot.frontierMoat.Any(m=>m.Completed && m.X==p.X && m.Y==p.Y)),"Fresh controller failed to recover an old save's physical frontage.");
        CheckNativeMoatChain(bot,board.Buildings(),3);
        Console.WriteLine("Native saved match reloaded with the same completed water, confirmed wall frontage and dry routes; no prior controller ledger required.");
    }

    internal static void CheckNativeMoatPlateau(string data,string work)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();E.RegisterMPPlayer(1,"Dry plateau",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(data,"StreamingAssets","Maps","Crater Lake.map"),281);
        var simulation=OfflineSimulation.Start(281);var board=new Battlefield();for(int i=0;i<100;i++)simulation.Step(-1,-1,(hud,selected)=>{});
        var bot=new Captain(1,"plateau",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};bot.curtain=new List<Site>();
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        var player=new PlayerOrders(1);
        for(int radius=10;radius<=40 && !board.Buildings().Any(b=>b.Owner==1 && b.Type==26);radius+=10)
            foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                if(board.Buildings().Any(b=>b.Owner==1 && b.Type==26))continue;
                player.Build(BuildOption.Find("market"),bot.home.X+dx,bot.home.Y+dy);
                for(int tick=0;tick<4;tick++)simulation.Step(-1,-1,(hud,selected)=>{});
            }
        MoatRequire(board.Buildings().Any(b=>b.Owner==1 && b.Type==26),"Could not purchase the plateau fixture's market.");
        for(int i=0;i<12;i++) {player.Buy(Enums.Goods.STORED_STONE_BLOCKS);for(int tick=0;tick<3;tick++)simulation.Step(-1,-1,(hud,selected)=>{});}
        var wall=new List<Site>();
        for(int dx=-60;dx<=60 && wall.Count==0;dx+=3)for(int dy=-60;dy<=60 && wall.Count==0;dy+=3) {
            int sx=bot.home.X+dx,sy=bot.home.Y+dy;bool clear=true;
            for(int along=0;along<22;along++) {
                var tile=Terrain(sx+along,sy);
                if(tile.default_height_layer!=130 || tile.path_connection_layer<=0 || tile.structure_layer!=0 || tile.town_oasis>0 || tile.town_iron>0 || tile.town_stone_value>0)clear=false;
            }
            if(clear)for(int along=0;along<22;along++)wall.Add(new Site{X=sx+along,Y=sy,Mapper=25});
        }
        MoatRequire(wall.Count==22,"Native Crater Lake plateau run was not found.");
        foreach(var site in wall) {
            E.DLL_StartMapAction(25);bot.drawing=site;bot.drawPhase=0;bot.MouseX=site.X;bot.MouseY=site.Y;
            while(bot.drawing!=null)simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>bot.DrawWall());
        }
        for(int i=0;i<10;i++)simulation.Step(-1,-1,(hud,selected)=>{});
        MoatRequire(wall.All(p=>bot.MoatStandingWall(p.X,p.Y)),"Dry-plateau probe failed to purchase a confirmed wall.");
        bot.curtain=wall;bot.SurveyFrontierMoat(1000,board.Buildings(),true);
        MoatRequire(bot.frontierMoat.Count==0 && bot.markingMoat==null,"Native plateau received moat requests despite the dry-ground rule.");
        Console.WriteLine("Native Crater Lake height130 plateau: 22 paid standing wall tiles, zero moat patches/orders; plateau remains dry.");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void CheckNativeMoatExtension(string data,string work,bool wallStart=false)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Moat extension probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"moat.map"),281);
        var simulation=OfflineSimulation.Start(281);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{});};
        wait(100);
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};bot.SetPeaceMinutes(30);
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        var player=new PlayerOrders(1);
        foreach(string key in new[]{"market","granary"}) {
            var option=BuildOption.Find(key);
            for(int radius=10;radius<=40 && !board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure);radius+=10)
                foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                    if(board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure))break;
                    player.Build(option,bot.home.X+dx,bot.home.Y+dy);wait(3);
                }
            MoatRequire(board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure),"Could not build extension fixture "+key);
        }
        for(int i=0;i<35;i++){player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
        for(int i=0;i<30;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(3);}
        bot.curtain=new List<Site>();
        var geometry=BuildNativeMoatWall(bot,simulation,board);
        int startX=geometry[0],startY=geometry[1],ox=geometry[2],oy=geometry[3];bool horizontal=geometry[4]!=0;
        if(!wallStart)for(int i=0;i<4;i++)bot.frontierMoat.Add(new MoatCell{X=startX+(horizontal?i*3:0)+ox*6,Y=startY+(horizontal?0:i*3)+oy*6});
        int maxPending=0,selectedDiggers=0,food=0,clock=0;
        for(int tick=1000;tick<24000 && bot.moatCompleted<(wallStart?3:5);tick++) {
            int now=tick;
            simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                food=hud->total_food;clock=hud->game_time;
                maxPending=Math.Max(maxPending,bot.frontierMoat.Count(p=>!p.Completed));
                if(bot.AdvanceFrontierMoat(now))return;
                if(bot.activeOrder!=null) {
                    if(bot.activeOrder.NextPhase==5)selectedDiggers+=hud->numSelectedChimps;
                    bot.AdvanceOrder(now,hud,selected);return;
                }
                if(now%1000==0 && hud->total_food<80)player.Buy(Enums.Goods.STORED_FOOD_BREAD);
                if(now%50==0)bot.RunFrontierMoat(now,hud,board.Army(),board.Buildings());
            });
        }
        MoatRequire(bot.moatCompleted>=(wallStart?3:5) && bot.moatWetTiles>=(wallStart?27:45),"Native wall moat did not reach its requested excavation count; food="+food+", completed="+bot.moatCompleted);
        MoatRequire(maxPending<=4,"Wall extension exceeded the bounded pending excavation queue.");
        var water=new HashSet<int>();
        foreach(var patch in bot.frontierMoat)for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
            int x=patch.X+dx,y=patch.Y+dy;
            if((Terrain(x,y).logic_layer&MoatFlag)!=0)MoatRequire(water.Add(x*800+y),"Moat extension double-counted water shared by two patches.");
        }
        MoatRequire(water.Count==bot.moatWetTiles,"The native water total disagreed with the excavation ledger.");
        if(!wallStart) {
            var extended=bot.frontierMoat.Skip(4).First(p=>p.Completed);
            MoatRequire(bot.frontierMoat.Take(4).Any(p=>p.Completed &&
                (p.X==extended.X && Math.Abs(p.Y-extended.Y)==3 || p.Y==extended.Y && Math.Abs(p.X-extended.X)==3)),"Extension did not join an existing strip end-to-end.");
        }
        CheckNativeMoatChain(bot,board.Buildings(),wallStart?3:5);
        int remaining;MoatRequire(simulation.TryReadPeaceTimer(out remaining) && remaining>0,"Extension fixture exhausted the native truce.");
        Console.WriteLine("Native standing-wall moat "+(wallStart?"start":"extension")+": "+bot.moatCompleted+" completed patches, "+water.Count+
            " distinct water tiles, max pending="+maxPending+", selected="+selectedDiggers+", clock="+clock+", peace="+remaining+".");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void CheckNativeMoat(string data,string work,bool engineers)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Moat probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"moat.map"),281);
        var simulation=OfflineSimulation.Start(281);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selected)=>{});};
        wait(100);
        var troops=board.Army().Where(u=>u.Owner==1 && u.Type==(engineers?30:24)).ToList();
        MoatRequire(troops.Count>=4,"Fixture spearmen missing.");
        var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        Console.WriteLine("Keep "+keep.X+","+keep.Y);
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=keep;bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);bot.SetPeaceMinutes(30);
        bot.curtain=new List<Site>{new Site{Mapper=110,X=keep.X-24,Y=keep.Y-16,Confirmed=true}};
        bot.SurveyFrontierMoat(1000,board.Buildings());
        MoatRequire(bot.frontierMoat.Count==0,"An unbuilt tower still produced isolated starter pools.");
        bot.curtain.Clear();
        var player=new PlayerOrders(1);
        for(int gx=-30;gx<=30 && !board.Buildings().Any(b=>b.Owner==1 && b.Type==26);gx+=10)
            for(int gy=-30;gy<=30 && !board.Buildings().Any(b=>b.Owner==1 && b.Type==26);gy+=10) {
                player.Build(BuildOption.Find("market"),keep.X+gx,keep.Y+gy);wait(3);
            }
        MoatRequire(board.Buildings().Any(b=>b.Owner==1 && b.Type==26),"Could not build the gate fixture's market.");
        for(int i=0;i<35;i++){player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
        for(int i=0;i<12;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(3);}
        simulation.Step(-1,-1,(hud,selected)=>Console.WriteLine("Gate fixture gold="+hud->gold+", stone="+hud->resources[4]+", wood="+hud->resources[2]));
        Building realGate=null;
        for(int gx=-24;gx<=24 && realGate==null;gx+=8)for(int gy=-24;gy<=24 && realGate==null;gy+=8) {
            if(Math.Max(Math.Abs(gx),Math.Abs(gy))<16)continue;
            int px=keep.X+gx,py=keep.Y+gy;
            E.DLL_StartMapAction(144);E.DLL_MapAction(144,px,py,0,1,true,false,1);wait(3);
            E.DLL_MapAction(144,px,py,0,1,true,false,3);wait(3);
            realGate=board.Buildings().FirstOrDefault(b=>b.Owner==1 && TeamEnclosure.Gate(b.Type));
        }
        MoatRequire(realGate!=null,"Could not place a paid gate for access verification.");
        bot.curtain.Add(new Site{Mapper=144,X=realGate.X,Y=realGate.Y});
        BuildNativeMoatWall(bot,simulation,board);bot.nextMoatSurvey=0;
        bot.SurveyFrontierMoat(1000,board.Buildings());
        Console.WriteLine("Production moat plan patches="+bot.frontierMoat.Count);
        MoatRequire(bot.frontierMoat.Count>=3,"Production planner found no useful wall frontage in the native fixture.");
        int selectedDiggers=0,clock=0;
        for(int tick=1000;tick<18000 && bot.moatCompleted<3;tick++) {
            int now=tick;
            simulation.Step(bot.MouseX,bot.MouseY,(hud,selected)=>{
                clock=hud->game_time;
                if(bot.AdvanceFrontierMoat(now))return;
                if(bot.activeOrder!=null) {
                    if(bot.activeOrder.NextPhase==5)selectedDiggers+=hud->numSelectedChimps;
                    bot.AdvanceOrder(now,hud,selected);return;
                }
                if(now%50==0)bot.RunFrontierMoat(now,hud,board.Army().Where(u=>u.Type!=24 || !engineers).Where(u=>u.Type!=30 || engineers).ToList(),board.Buildings());
            });
        }
        MoatRequire(bot.moatCompleted>=3 && selectedDiggers>0,"Production controller did not excavate a continuous three-patch frontage.");
        int remaining;bool timer=simulation.TryReadPeaceTimer(out remaining);
        Console.WriteLine("Native "+(engineers?"engineers":"spearmen")+" excavated "+bot.moatCompleted+" production flank patches ("+bot.moatWetTiles+" water tiles) at clock="+clock+", peace remaining="+remaining+", selected="+selectedDiggers);
        MoatRequire(timer && remaining>0,"Native moat check outlasted the peace timer.");
        var score=GameWorld.ReadScore();
        MoatRequire(score.troops_produced[1]==0,"The moat fixture recruited troops during peace.");
        CheckNativeMoatChain(bot,board.Buildings(),3);
        var gate=bot.curtain.First(s=>s.Mapper==144);
        int gateDry=0;
        for(int dx=-7;dx<=7;dx++)for(int dy=-7;dy<=7;dy++) {
            var ground=Terrain(gate.X+dx,gate.Y+dy);
            MoatRequire((ground.logic_layer&MoatFlag)==0,"The gate access corridor was excavated.");
            if(ground.path_connection_layer>0)gateDry++;
        }
        MoatRequire(gateDry>60,"The paid gate lost its dry approach.");
        int gatePassage=0;
        for(int dx=0;dx<8;dx++)for(int dy=0;dy<8;dy++) {
            var ground=Terrain(gate.X+dx,gate.Y+dy);
            if(ground.structure_layer==realGate.Id && ground.path_connection_layer>0)gatePassage++;
        }
        MoatRequire(gatePassage>0,"The paid gate had no traversable passage after excavation.");
        Console.WriteLine("Paid gate "+realGate.Type+" at "+gate.X+","+gate.Y+" retained "+gateDry+" walkable dry approach tiles.");
        if(!engineers) {
            byte[] save=Encoding.Unicode.GetBytes(Path.Combine(work,"moat-chain.sav"));
            fixed(byte* p=save)MoatRequire(E.DLL_SaveSaveGame(p,save.Length,400,400,400,400,false,false,false)>0,"Could not save the excavated native frontage.");
            File.WriteAllLines(Path.Combine(work,"moat-chain-water.txt"),bot.frontierMoat.Where(p=>p.Completed).Select(p=>p.X+","+p.Y));
        }
        CheckMoatReservations();
    }

    private static void CheckMoatReservations()
    {
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=new Building{Owner=1,Id=1,Type=41,X=300,Y=300};
        bot.enemy=new Building{Owner=2,Id=2,Type=41,X=500,Y=300};
        bot.curtain=new List<Site>();
        bot.moatTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,logic_layer=PlannedMoatFlag};
        bot.nextMoatSurvey=Int32.MaxValue; // Crew policy uses an already assigned excavation job.
        bot.frontierMoat.Add(new MoatCell{X=350,Y=320});
        var troops=new List<Soldier>();
        for(int i=1;i<=6;i++)troops.Add(new Soldier{Id=i,Serial=(uint)i,Owner=1,Type=30,X=i<=2?305:320,Y=305,Health=100,MaxHealth=100});
        troops.Add(new Soldier{Id=7,Serial=7,Owner=1,Type=MountedBallista,X=305,Y=305,Health=100,MaxHealth=100});
        var hud=new E.PlayStateReturnData();
        MoatRequire(bot.RunFrontierMoat(1000,&hud,troops,new List<Building>{bot.home}),"Surplus engineers were not assigned.");
        MoatRequire(bot.frontierDiggers.Count==4 && !bot.frontierDiggers.Contains(1) && !bot.frontierDiggers.Contains(2),"Excavation commandeered the ballista's two nearest crew.");
        bot.activeOrder=null;
        troops.Add(new Soldier{Id=20,Serial=20,Owner=2,Type=27,X=310,Y=300,Health=100,MaxHealth=100});
        MoatRequire(bot.RunFrontierMoat(1050,&hud,troops,new List<Building>{bot.home}) &&
            bot.frontierDiggers.Count==0 && bot.orderName=="Recall moat diggers","An approaching enemy did not recall the diggers.");
        bot.peaceActive=true;hud.gold=5000;hud.total_food=100;hud.peasants_available_for_troops=10;
        MoatRequire(!bot.RecruitFrontierMoat(1100,&hud),"Recruitment was attempted during a truce.");
        var gate=new Site{Mapper=144,X=320,Y=300};
        MoatRequire(!bot.SafeMoatCell(340,300,new List<Building>{bot.home},new List<Site>{gate}),"Moat plan blocked a future gate lane.");
        var wall=new Site{Mapper=25,X=350,Y=320};
        MoatRequire(!bot.SafeMoatCell(353,320,new List<Building>{bot.home},new List<Site>{wall}),"Moat plan consumed space reserved for wall widening.");
        bot.moatTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,town_iron=x==351 && y==320?1:0};
        MoatRequire(!bot.SafeMoatPatch(350,320,new List<Building>{bot.home},new List<Site>()),"The native three-by-three brush could cover an adjacent resource.");
        bot.moatTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,height_layer=130,default_height_layer=130};
        MoatRequire(!bot.SafeMoatPatch(350,320,new List<Building>{bot.home},new List<Site>()),"Known native moat-refusing plateau ground was accepted.");
        bot.moatTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,logic_layer=PlannedMoatFlag};
        MoatRequire(!bot.SafeMoatPatch(350,320,new List<Building>{bot.home},new List<Site>()),"Someone else's existing moat plan was adopted as new work.");
        bot.moatTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=0,logic_layer=MoatFlag};
        MoatRequire(!bot.SafeMoatPatch(350,320,new List<Building>{bot.home},new List<Site>()),"Someone else's existing water was adopted as a new excavation.");
        bot.activeOrder=null;bot.SetPeaceMinutes(1,true);bot.markingMoat=bot.frontierMoat[0];
        MoatRequire(!bot.RunFrontierMoat(1200,&hud,troops,new List<Building>{bot.home}) && !bot.AdvanceFrontierMoat(1200) &&
            !bot.RecruitFrontierMoat(1200,&hud) && bot.activeOrder==null,"Online peace allowed moat orders or recruitment.");
        Console.WriteLine("Moat crew reservation, enemy recall, truce recruitment and gate/masonry exclusion checks passed.");
    }
}
