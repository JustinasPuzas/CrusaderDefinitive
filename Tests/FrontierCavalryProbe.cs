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

internal static class FrontierCavalryProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(
                Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
            if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
            Run(args);return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Run(string[] args)
    {
        int gap=args.Length>3 ? Int32.Parse(args[3]) : 7;
        if(args[2]=="fixture") {CavalryFixture.Write(args[0],args[1],gap);return;}
        if(args[2]=="native") {Captain.CheckNativeCavalry(args[0],args[1],gap);return;}
        E.sendPath(Path.Combine(args[0],"StreamingAssets"),Path.Combine(args[1],"auto.sav"),args[1]);
        Captain.CheckCavalryPolicy();
    }
}

public sealed unsafe partial class Captain
{
    private static void RiderRequire(bool ok,string reason) {if(!ok)throw new InvalidDataException(reason);}
    private static Soldier RiderUnit(int id,int type,int x,int y,int owner=1)
    {return new Soldier{Owner=owner,Id=id,Serial=(uint)id,Type=type,X=x,Y=y,Health=100,MaxHealth=100};}
    private static Captain RiderBot()
    {
        var bot=new Captain(1,"cavalry test",false,new[]{2});
        bot.home=new Building{Id=1,Owner=1,Type=40,X=280,Y=300};
        bot.enemy=new Building{Id=2,Owner=2,Type=40,X=500,Y=300};
        bot.frontierBuilders=new[]{1};
        bot.riderTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255};
        return bot;
    }

    internal static void CheckCavalryPolicy()
    {
        var horses=new List<Soldier>{RiderUnit(1,Horse,300,300),RiderUnit(2,Horse,301,300),RiderUnit(3,Horse,380,300)};
        var foes=new List<Soldier>{RiderUnit(100,22,303,300,2),RiderUnit(101,27,307,300,2)};
        var bot=RiderBot();
        RiderRequire(bot.Riders(1000,horses,foes) && bot.orderName=="Mounted retreat",
            "A nearer ranged enemy hid the local melee threat.");
        RiderRequire(bot.orderSerials.Count==2 && !bot.orderSerials.ContainsKey(3),"Retreat dragged in a distant squad.");
        RiderRequire(RiderGap(bot.orderX,bot.orderY,foes)>=10,"Retreat failed to increase melee separation.");
        RiderRequire(!bot.riderMoves[0].Measured,"A click was counted as actual movement.");
        bot.ObserveRiders(1050,horses);
        RiderRequire(!bot.riderMoves[0].Measured,"Unmoved horses were counted as moving.");
        int ox=bot.orderX,oy=bot.orderY;
        foreach(var horse in horses.Take(2)) {horse.X+=Math.Sign(ox-horse.X)*4;horse.Y+=Math.Sign(oy-horse.Y)*4;}
        bot.ObserveRiders(1100,horses);
        RiderRequire(bot.riderMoves[0].Measured,"Observed squad progress was not recorded.");
        bot.activeOrder=null;
        RiderRequire(!bot.Riders(1150,horses,foes),"A progressing retreat was interrupted by another click.");

        horses=new List<Soldier>{RiderUnit(1,Horse,300,300),RiderUnit(2,Horse,301,300)};
        foes=new List<Soldier>{RiderUnit(101,27,307,300,2)};
        bot=RiderBot();bot.Riders(1000,horses,foes);ox=bot.orderX;oy=bot.orderY;
        bot.activeOrder=null;bot.ObserveRiders(1301,horses);
        RiderRequire(bot.riderRejected.Count==1 && bot.riderMoves.Count==0,"A stalled route was retained indefinitely.");
        RiderRequire(bot.Riders(1301,horses,foes) && SupportDistance(ox,oy,bot.orderX,bot.orderY)>4,
            "A stalled route was immediately replayed.");
        bot=RiderBot();bot.Riders(1000,horses,foes);
        var replacement=RiderUnit(1,Horse,bot.orderX,bot.orderY);replacement.Serial=999;
        bot.ObserveRiders(1100,new List<Soldier>{replacement});
        RiderRequire(bot.riderMoves.Count==0,"A reused native unit slot became movement evidence for the dead rider.");

        // Open destinations beyond a closed ring are not reachable corridors.
        bot=RiderBot();bot.riderTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=
            SupportDistance(300,300,x,y)==3 ? 0 : 1,path_linkage_layer=255};
        RiderRequire(!bot.Riders(1000,new List<Soldier>{horses[0]},foes),"Retreat crossed an intermediate obstruction.");
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        bot.riderTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=x==301 && y==300 ? 0 : 1,path_linkage_layer=255};
        RiderRequire(!bot.RiderRoute(horses[0],306,306,new List<Soldier>(),cache),"Retreat cut through a blocked diagonal corner.");
        bot.riderTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=17};cache.Clear();
        RiderRequire(!bot.RiderRoute(horses[0],306,300,new List<Soldier>(),cache),
            "Individually open tiles were mistaken for connected native path links.");
        bot.riderTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255,logic_layer=MoatFlag};
        RiderRequire(!bot.Riders(1000,horses,foes),"Horse archers were ordered onto a moat.");
        bot.riderTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255,logic_layer=WallFlag,height_layer=98,wall_gfx_layer=1};
        RiderRequire(!bot.Riders(1000,horses,foes),"Horse archers were ordered onto a wall.");
        bot=RiderBot();bot.riderTerrain=(x,y)=>{
            RiderRequire(GameWorld.ContainsCoordinate(x,y),"Terrain was queried outside native coordinates.");
            return new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255};};
        RiderRequire(bot.Riders(1000,new List<Soldier>{RiderUnit(1,Horse,1,400)},
            new List<Soldier>{RiderUnit(101,27,8,400,2)}),"A map-edge horse did not find an in-bounds escape.");

        bot=RiderBot();
        var assigned=Enumerable.Range(10,11).Select(i=>RiderUnit(i,Horse,300,300)).ToList();
        bot.frontierHomeGuard.Add(10);bot.frontierColumn.Add(11);bot.castleFlank.Add(12);bot.castlePosting.Add(13);
        bot.towerWatch.Add(14);bot.reliefParty.Add(15);bot.reliefHomeGuard.Add(16);bot.gateCompany.Add(17);
        bot.raidTroops.Add(18);bot.batteryScreen.Add(19);bot.resourcePatrol.Add(20);
        var all=assigned.Concat(horses).Concat(new[]{RiderUnit(30,30,299,300),RiderUnit(31,60,299,300),
            RiderUnit(32,39,299,300),RiderUnit(40,Horse,300,300,3)}).ToList();
        RiderRequire(bot.Riders(1000,all,foes) && bot.orderSerials.Count==2 && bot.orderSerials.Keys.All(id=>id<=2),
            "Cavalry borrowed assigned defenders, allies, a shield, artillery or its crew.");

        bot=RiderBot();
        var reserves=Enumerable.Range(200,8).Select(i=>RiderUnit(i,25,282,318)).Concat(horses).ToList();
        RiderRequire(bot.Riders(1000,horses,foes,reserves) && bot.orderY>300,
            "Retreat ignored a friendly reserve on an otherwise equivalent flank.");
        bot=RiderBot();
        var train=horses.Concat(new[]{RiderUnit(30,30,282,282),RiderUnit(31,39,282,282)}).ToList();
        var closeFoes=new List<Soldier>{RiderUnit(101,78,307,300,2),RiderUnit(102,27,280,294,2)};
        RiderRequire(bot.Riders(1000,horses,closeFoes,train) && SupportDistance(bot.orderX,bot.orderY,282,282)>8,
            "Retreat pulled pursuing melee through the protected siege train.");

        bot=RiderBot();
        var missiles=Enumerable.Range(100,8).Select(i=>RiderUnit(i,23,315,300,2)).ToList();
        RiderRequire(bot.Riders(1000,horses,missiles) && bot.orderName=="Mounted retreat" && bot.orderX<300,
            "Outnumbered cavalry charged the enemy firing line.");
        bot=RiderBot();
        var grenadiers=Enumerable.Range(100,8).Select(i=>RiderUnit(i,76,311,300,2)).ToList();
        RiderRequire(RiderReach(grenadiers[0])>10 && !RiderMelee(grenadiers[0]) &&
            bot.Riders(1000,horses,grenadiers) && bot.orderName=="Mounted retreat",
            "Fire thrower ranged pressure was classified as ordinary melee.");
        RiderRequire(RiderReach(RiderUnit(100,82,330,300,2))==32,"Skirmisher threat buffer disagrees with gate approach policy.");
        bot=RiderBot();
        var guns=new List<Soldier>{RiderUnit(100,61,280,280,2),RiderUnit(101,27,307,300,2)};
        RiderRequire(bot.Riders(1000,horses,guns) && RiderPressure(bot.orderX,bot.orderY,guns)<RiderPressure(282,282,guns),
            "Melee retreat ignored a covering enemy ballista.");
        bot=RiderBot();
        var other=horses.Concat(new[]{RiderUnit(3,Horse,400,400)}).ToList();
        var two=foes.Concat(new[]{RiderUnit(102,27,407,400,2)}).ToList();
        RiderRequire(bot.Riders(1000,other,two),"First squad did not retreat.");bot.activeOrder=null;
        RiderRequire(bot.Riders(1001,other,two) && bot.orderSerials.Count==1 && bot.orderSerials.ContainsKey(3),
            "One squad's cooldown suppressed another endangered squad.");
        bot=RiderBot();bot.peaceActive=true;
        RiderRequire(!bot.Riders(1000,horses,foes),"Cavalry ignored peacetime.");
        bot=RiderBot();bot.frontierName="The Copper Rider";bot.threatCount=20;
        E.PlayStateReturnData budget=new E.PlayStateReturnData();
        bot.Maneuver(1000,horses,foes,new List<Building>{bot.home,bot.enemy},&budget);
        RiderRequire(bot.orderName=="Mounted retreat","Global castle threat suppressed a free local squad's emergency retreat.");
        bot.activeOrder=null;bot.threatCount=0;bot.frontierThreat=0;
        bot.enemyLord=RiderUnit(500,55,503,303,2);
        var infantry=Enumerable.Range(600,36).Select(i=>RiderUnit(i,Sapper,310,310)).ToList();
        bot.Maneuver(1010,horses.Concat(infantry).ToList(),foes,new List<Building>{bot.home,bot.enemy},&budget);
        RiderRequire(bot.orderSerials.Count==infantry.Count && bot.orderSerials.Values.All(id=>id>=600),
            "The next army maneuver interrupted an active cavalry retreat or withheld the infantry.");
        bot=RiderBot();bot.frontierName="The Copper Rider";bot.frontierLord=RiderUnit(500,55,300,300);
        var gun=RiderUnit(600,MountedBallista,280,300);
        var guards=Enumerable.Range(700,3).Select(i=>RiderUnit(i,Bow,300,300)).Concat(horses).Concat(new[]{gun}).ToList();
        var tower=new Building{Id=4,Owner=1,Type=(int)Enums.eStructs.STRUCT_TOWER4,X=277,Y=297};
        bot.Maneuver(1000,guards,foes.Concat(new[]{RiderUnit(800,FieldCatapult,315,300,2)}).ToList(),
            new List<Building>{bot.home,bot.enemy,tower},&budget);
        RiderRequire(bot.orderName=="Castle close volley" && bot.orderSerials.Values.OrderBy(id=>id).SequenceEqual(new uint[]{700,701,702}) && bot.observedMounts.Count==0,
            "Tower retargeting consumed the emergency lord-defense turn.");
        Console.WriteLine("Cavalry policy: local mixed threats, routes/links/corners/moat/walls/edge, duties and crews, reserves, ranged/siege fire, independent cooldowns, observed progress, stalled route, serial reuse and lord priority passed.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)] internal static void CheckNativeCavalry(string data,string work,int fixtureGap)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;
        setup.autosave=0;setup.advopt_pre_build=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Mounted disengagement",1,true,-1);E.RegisterSkirmishUser(2,0,0,2);
        OfflineSimulation.LoadMap(Path.Combine(work,"cavalry-gap"+fixtureGap+".map"),419);
        var sim=OfflineSimulation.Start(419);var board=new Battlefield();
        for(int i=0;i<2;i++)sim.Step(-1,-1,(hud,selected)=>{});
        var bot=RiderBot();bot.frontierName="The Copper Rider";bot.riderTerrain=Terrain;
        bot.home=board.Buildings().Single(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=board.Buildings().Single(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        var ours=board.Army().Where(u=>u.Owner==1 && u.Type==Horse).ToList();
        var foes=board.Army().Where(u=>u.Owner==2 && RiderMelee(u)).ToList();
        RiderRequire(ours.Count==4 && foes.Count==4,"Native fixture lacks four mounted archers and four melee pursuers.");
        var starts=ours.ToDictionary(u=>u.Serial);var enemies=foes.Select(u=>u.Serial).ToArray();
        int startGap=ours.Min(u=>RiderGap(u.X,u.Y,foes));
        uint initialEnemyHealth=(uint)foes.Sum(u=>(long)u.Health),minimumEnemyHealth=initialEnemyHealth;
        var enemyStarts=foes.ToDictionary(u=>u.Serial);
        RiderRequire(bot.Riders(1000,ours,foes),"Production Riders did not request a native disengagement.");
        int x=bot.orderX,y=bot.orderY,selectedCount=0,maxMoved=0,maxGap=startGap,disengagedAt=-1,foesMoved=0,orders=1,lastGap=startGap;
        var frames=new List<object>();
        for(int tick=0;tick<600;tick++) {
            sim.Step(bot.MouseX,bot.MouseY,(hud,selection)=>{
                if(bot.activeOrder!=null) {
                    if(bot.activeOrder.NextPhase==5)selectedCount=Math.Max(selectedCount,hud->numSelectedChimps);
                    bot.AdvanceOrder(1000+tick,hud,selection);
                } else if(tick%50==0) {
                    var troops=board.Army();
                    if(bot.Riders(1000+tick,troops.Where(u=>u.Owner==1).ToList(),troops.Where(u=>u.Owner==2).ToList()))orders++;
                }
            });
            if(tick%4!=0)continue;
            var army=board.Army();var living=army.Where(u=>starts.ContainsKey(u.Serial)).ToList();
            var enemy=army.Where(u=>enemies.Contains(u.Serial)).ToList();
            int moved=living.Count(u=>starts[u.Serial].Distance(x,y)-u.Distance(x,y)>=3);
            int gap=living.Select(u=>RiderGap(u.X,u.Y,enemy)).DefaultIfEmpty(0).Min();
            lastGap=gap;
            maxMoved=Math.Max(maxMoved,moved);maxGap=Math.Max(maxGap,gap);
            foesMoved=Math.Max(foesMoved,enemy.Count(u=>enemyStarts[u.Serial].Distance(u.X,u.Y)>=3));
            minimumEnemyHealth=Math.Min(minimumEnemyHealth,(uint)enemy.Sum(u=>(long)u.Health));
            bot.ObserveRiders(1000+tick,living);
            if(moved==4 && gap>=startGap+3 && disengagedAt<0)disengagedAt=tick;
            frames.Add(new{tick,moved,gap,ours=living.Select(u=>new{u.Serial,u.X,u.Y,u.Health}).ToArray(),
                foes=enemy.Select(u=>new{u.Serial,u.X,u.Y,u.Health}).ToArray(),bot.orderName,bot.orderX,bot.orderY});
        }
        var finalArmy=board.Army();
        var survivors=finalArmy.Where(u=>starts.ContainsKey(u.Serial)).ToList();
        var finalEnemy=finalArmy.Where(u=>enemies.Contains(u.Serial)).ToList();
        lastGap=survivors.Select(u=>RiderGap(u.X,u.Y,finalEnemy)).DefaultIfEmpty(0).Min();
        minimumEnemyHealth=Math.Min(minimumEnemyHealth,(uint)finalEnemy.Sum(u=>(long)u.Health));
        var result=new{nativeBuild=GameBuild.NativeSha256,seed=419,ticks=600,sampleEveryTicks=4,startGap,maxGap,lastGap,maxMoved,
            firstQualifyingSampleTick=disengagedAt,selectedCount,orders,foesMoved,survivors=survivors.Count,
            firstDestination=new{x,y},initialEnemyHealth,minimumEnemyHealth,frames};
        File.WriteAllText(Path.Combine(work,"cavalry-measurements-gap"+fixtureGap+".json"),new JavaScriptSerializer().Serialize(result));
        Console.WriteLine("Native cavalry: selected "+selectedCount+", moved >=3 tiles "+maxMoved+"/4; melee gap "+
            startGap+" to peak "+maxGap+"; first full-squad disengagement sample tick "+disengagedAt+"; survivors "+survivors.Count+
            "/4 at 600 ticks; final gap "+lastGap+"; enemy health "+initialEnemyHealth+" to "+minimumEnemyHealth+
            "; melee moved >=3 tiles "+foesMoved+"/4; controller orders "+orders+".");
        RiderRequire(selectedCount==4 && maxMoved==4 && disengagedAt>=0,"Native squad did not measurably disengage.");
        RiderRequire(survivors.Count==4,"Native retreat lost a mounted archer.");
        RiderRequire(foesMoved==4 && orders>=2 && lastGap>=10,"Sustained cavalry maneuvers failed against moving melee.");
        RiderRequire(minimumEnemyHealth<initialEnemyHealth,"Skirmishing cavalry inflicted no native ranged damage.");
    }
}

internal sealed unsafe class CavalryFixture : NativeMapSession
{
    [MethodImpl(MethodImplOptions.NoInlining)] internal static void Write(string data,string work,int gap)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var writer=new CavalryFixture();E.LoadMapReturnData map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);writer.Tick();
        writer.Stamp(60,340,400,1);writer.Stamp(60,460,400,2);
        int horseMapper=(int)Enums.eMappers.MAPPER_PEOPLE_ARAB_HORSEMAN;
        int swordMapper=(int)Enums.eMappers.MAPPER_PEOPLE_SWORDSMEN;
        for(int n=0;n<4;n++)writer.Stamp(horseMapper,396+(n%2)*4,396+(n/2)*4,1);
        for(int n=0;n<4;n++)writer.Stamp(swordMapper,400+gap+n,400,2);
        var units=new Battlefield().Army();
        Console.WriteLine("Native fixture: "+String.Join("; ",units.Select(u=>u.Owner+":"+u.Type+"@"+u.X+","+u.Y)));
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"cavalry-gap"+gap+".map"));
        fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)
            throw new IOException("Could not save the cavalry fixture.");
    }
    private void Stamp(int tool,int x,int y,int seat)
    {
        E.DLL_SetEditorPlayer(seat);E.DLL_StartMapAction(tool);
        E.DLL_MapAction(tool,x,y,0,seat,false,false,1);E.DLL_MapAction(tool,x,y,0,seat,false,false,3);Tick();
    }
}
