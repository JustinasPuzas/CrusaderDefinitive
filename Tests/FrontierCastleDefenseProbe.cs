using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

internal static class FrontierCastleDefenseProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
        Check(args[0],args[1]);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        Captain.CheckCastleDefense();
        Console.WriteLine("Castle strength, reserve, access, flank staging, recall and release checks passed.");
    }
}

public sealed unsafe partial class Captain
{
    private static void CastleRequire(bool ok,string reason) {if(!ok)throw new Exception(reason);}
    private static Soldier CastleUnit(int id,int owner,int type,int x,int y)
    {return new Soldier{Id=id,Serial=(uint)id,Owner=owner,Type=type,X=x,Y=y,Health=100,MaxHealth=100};}
    private static E.LogicDebugInfo CastleGround(int x,int y)
    {return new E.LogicDebugInfo{path_connection_layer=1};}
    private static Captain CastleBot()
    {
        var bot=new Captain(1,"test",false,new[]{2});
        bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=new Building{Id=1,Owner=1,Type=41,X=300,Y=300,Health=1000};
        bot.enemy=new Building{Id=2,Owner=2,Type=41,X=550,Y=300,Health=1000};
        bot.castleTerrain=CastleGround;return bot;
    }
    private static void ClearCastleOrder(Captain bot) {bot.activeOrder=null;}

    internal static void CheckCastleDefense()
    {
        var bow=CastleUnit(1,1,23,300,300);var weak=CastleUnit(2,2,72,300,300);
        CastleRequire(CastleUnitStrength(bow)>CastleUnitStrength(weak)*4,"Crossbows and slingers had the same combat strength.");
        weak.Type=27;weak.Health=5;
        CastleRequire(CastleUnitStrength(weak)<CastleUnitStrength(bow),"Heavily wounded troops retained full combat value.");

        var bot=CastleBot();
        var sites=new List<Building>{bot.home,bot.enemy,new Building{Id=3,Owner=1,Type=45,X=320,Y=300}};
        var own=Enumerable.Range(10,18).Select(i=>CastleUnit(i,1,23,303,303)).ToList();
        own.AddRange(Enumerable.Range(40,10).Select(i=>CastleUnit(i,1,78,310,310)));
        var foes=Enumerable.Range(100,30).Select(i=>CastleUnit(i,2,27,340,300)).ToList();
        foes.Add(CastleUnit(150,2,39,365,300));
        CastleRequire(bot.DefendFrontierCastle(1000,own,foes,sites),"A strong attack failed to engage castle defense.");
        CastleRequire(bot.frontierMarching==false && bot.castleFlank.Count==0,"A stronger screened army caused an exposed flank.");
        CastleRequire(bot.activeOrder==null || !bot.orderName.Contains("Intercept"),"Castle defense intercepted outside the walls.");
        ClearCastleOrder(bot);
        CastleRequire(bot.DefendFrontierCastle(1050,own,foes,sites),"Castle engagement relinquished orders on an idle tick.");
        CastleRequire(bot.activeOrder==null,"Castle defense reissued an order before its cooldown.");
        CastleRequire(!bot.DefendFrontierCastle(8000,own,new List<Soldier>(),sites),"Cleared approaches held the whole field reserve indefinitely.");

        var inner=CastleBot();
        var swords=Enumerable.Range(800,10).Select(i=>CastleUnit(i,1,27,319,302)).ToList();
        var targetGate=new Building{Id=203,Owner=1,Type=45,X=330,Y=300};
        CastleRequire(inner.DefendFrontierCastle(1200,swords,foes,new List<Building>{inner.home,targetGate}) &&
            inner.orderName=="Castle protect inner keep" && inner.orderSerials.Count==4 &&
            inner.orderX==inner.home.X+3 && inner.orderY==inner.home.Y+3,"An outer siege left no inner bodyguard.");
        inner=CastleBot();inner.frontierLord=CastleUnit(997,1,55,303,303);
        var melee=CastleUnit(998,2,27,310,304);
        CastleRequire(inner.ProtectFrontierLord(500,swords,new List<Soldier>{melee},new List<Building>{inner.home}) &&
            inner.orderSerials.Count==swords.Count,"Heavy infantry in range failed to protect its lord.");

        // Multiple threats on the stair must not draw the entire shooting line or cavalry into melee.
        var close=CastleBot();close.frontierLord=CastleUnit(910,1,55,300,300);
        var archers=Enumerable.Range(1000,40).Select(i=>CastleUnit(i,1,23,302,300)).ToList();
        var cavalry=CastleUnit(1199,1,Horse,302,300);archers.Add(cavalry);
        var pike=CastleUnit(1200,2,25,305,300);var blade=CastleUnit(1201,2,27,307,300);
        var attackers=new List<Soldier>{pike,blade};
        CastleRequire(close.ProtectFrontierLord(1000,archers,attackers,sites) && close.orderSerials.Count==8 &&
            !close.orderSerials.ContainsKey(cavalry.Id) && close.orderX==pike.X,"A single invader drew too many shooters or a mounted archer.");
        var firstVolley=new HashSet<uint>(close.orderSerials.Values);ClearCastleOrder(close);
        CastleRequire(close.ProtectFrontierLord(1150,archers,attackers,sites) && close.orderX==blade.X &&
            !firstVolley.Overlaps(close.orderSerials.Values),"The second volley interrupted the first or ignored the other invader.");
        // Ground shooters on the other side of the keep already cover a push. They
        // should fire in packets, rather than walking to the generic reserve point.
        var gateWatch=CastleBot();
        var cross=Enumerable.Range(1300,38).Select(i=>CastleUnit(i,1,23,289,300)).ToList();
        var keepLine=Enumerable.Range(1400,12).Select(i=>CastleUnit(i,1,27,302,302)).ToList();
        var push=Enumerable.Range(1500,12).Select(i=>CastleUnit(i,2,25,280,301)).ToList();
        var watchUnits=keepLine.Concat(cross).ToList();
        gateWatch.formationNextOrder=9000;
        CastleRequire(gateWatch.DefendFrontierCastle(1000,watchUnits,push,new List<Building>{gateWatch.home}) &&
            gateWatch.orderName=="Castle defensive fire" && gateWatch.orderSerials.Count==8,
            "Ground crossbows abandoned available targets or focused the entire line.");
        var firstFire=new HashSet<uint>(gateWatch.orderSerials.Values);ClearCastleOrder(gateWatch);
        CastleRequire(gateWatch.DefendFrontierCastle(1150,watchUnits,push,new List<Building>{gateWatch.home}) &&
            gateWatch.orderName=="Castle defensive fire" && !firstFire.Overlaps(gateWatch.orderSerials.Values),
            "The next reserve volley interrupted the shooters already firing.");
        var roster=CastleBot();roster.batteryScreen.Add(1400);roster.frontierColumn.Add(1401);
        roster.SelectHomeGuard(watchUnits);
        CastleRequire(roster.frontierHomeGuard.Count(id=>keepLine.Any(u=>u.Serial==id))==4 &&
            !roster.frontierHomeGuard.Contains(1400) && !roster.frontierHomeGuard.Contains(1401) &&
            roster.frontierHomeGuard.Count(id=>cross.Any(u=>u.Serial==id))==12,
            "The siege muster left a bow-only keep or commandeered its existing field escort.");
        var quiet=CastleBot();
        var distant=Enumerable.Range(200,30).Select(i=>CastleUnit(i,2,27,550,300)).ToList();
        CastleRequire(!quiet.DefendFrontierCastle(1000,own,distant,sites),"An army at the enemy keep pinned the home defense.");
        quiet.peaceActive=true;
        CastleRequire(!quiet.DefendFrontierCastle(1200,own,foes,sites),"Castle defense moved troops during peace.");

        var sortie=CastleBot();
        var army=Enumerable.Range(300,44).Select(i=>CastleUnit(i,1,23,303,303)).ToList();
        army.AddRange(Enumerable.Range(400,16).Select(i=>CastleUnit(i,1,74,305,303)));
        foreach(var unit in army.Where(u=>u.Type==23))sortie.frontierHomeGuard.Add(unit.Serial);
        var committed=Enumerable.Range(500,6).Select(i=>CastleUnit(i,2,25,325,300)).ToList();
        var engine=CastleUnit(520,2,39,355,300);committed.Add(engine);
        CastleRequire(sortie.DefendFrontierCastle(2000,army,committed,sites),"A committed army did not engage the castle defense.");
        CastleRequire(sortie.orderName=="Flank staging" && sortie.castleFlank.Count>=5 && sortie.castleFlank.Count<=army.Count/4,
            "The flank did not respect a bounded reserve.");
        CastleRequire(!sortie.castleFlank.Overlaps(sortie.frontierHomeGuard),"The flank commandeered defensive crossbowmen.");
        var lateral=army.Where(u=>sortie.castleFlank.Contains(u.Serial)).ToList();
        CastleRequire(lateral.All(u=>u.Type==Horse),"The mobile flank selected stationary crossbow guards.");
        CastleRequire(sortie.castleFlankPhase==1,"The flank attacked before reaching its lateral position.");
        ClearCastleOrder(sortie);
        sortie.DefendFrontierCastle(2050,army,committed,sites);
        CastleRequire(sortie.orderName!="Castle flank siege engine","The flank treated an issued move as arrival.");
        foreach(var unit in lateral) {unit.X=sortie.castleFlankX;unit.Y=sortie.castleFlankY;}
        ClearCastleOrder(sortie);
        sortie.DefendFrontierCastle(3100,army,committed,sites);
        CastleRequire(sortie.castleFlankPhase==2 && sortie.orderName=="Flank staging","A verified lateral arrival did not approach the exposed engine's side.");
        foreach(var unit in lateral) {unit.X=sortie.castleFlankX;unit.Y=sortie.castleFlankY;}
        ClearCastleOrder(sortie);
        sortie.DefendFrontierCastle(3700,army,committed,sites);
        CastleRequire(sortie.castleFlankPhase==3 && sortie.orderName=="Castle flank siege engine","A verified side arrival failed to attack the vulnerable engine.");
        var screened=committed.Concat(Enumerable.Range(600,12).Select(i=>CastleUnit(i,2,25,355,300))).ToList();
        ClearCastleOrder(sortie);
        sortie.DefendFrontierCastle(3800,army,screened,sites);
        CastleRequire(sortie.castleFlankPhase==4 && sortie.orderName=="Recall castle flank","A newly screened engine did not recall its flank.");
        CastleRequire(sortie.orderSerials.Values.All(id=>lateral.Any(u=>u.Serial==id)),"A flank recall consumed the home garrison.");

        var posting=CastleBot();var tower=new Building{Id=30,Owner=1,Type=74,X=314,Y=300,Health=1000};
        var towerSites=sites.Concat(new[]{tower}).ToList();
        posting.curtain=new List<Site>{new Site{Mapper=27,TowerAccess=true,X=312,Y=302}};
        var marksmen=Enumerable.Range(700,24).Select(i=>CastleUnit(i,1,23,303,303)).ToList();
        CastleRequire(!posting.CastleHasStairs(tower),"A planned staircase was accepted before it existed.");
        posting.castleTerrain=(x,y)=>x==312 && y==302 ? new E.LogicDebugInfo{height_layer=2,default_height_layer=0,wall_gfx_layer=1,path_connection_layer=1}:CastleGround(x,y);
        CastleRequire(posting.CastleHasStairs(tower),"Physical tower access was rejected.");
        CastleRequire(posting.StationCastleShooters(1000,marksmen,committed,towerSites,new List<Building>{tower}),"Reachable tower received no shooters.");
        CastleRequire(posting.orderName=="Castle occupy firing tower" && posting.castlePosting.Count>=3,"Tower assignment failed to produce a concrete order.");
        ClearCastleOrder(posting);
        CastleRequire(posting.StationCastleShooters(3000,marksmen,committed,towerSites,new List<Building>{tower}),"A blocked tower assignment never fell back.");
        CastleRequire(posting.castleRejectedPosts.ContainsKey(tower.Id) && posting.orderName=="Castle recall tower guard", "A failed tower access was treated as successful.");
        CastleRequire(posting.castlePosting.Count==0,"Failed tower access permanently reserved the shooters.");

        var truce=CastleBot();
        var backup=new Building{Id=31,Owner=1,Type=77,X=304,Y=300,Health=1000};
        truce.curtain=posting.curtain.Concat(new[]{new Site{Mapper=110,X=tower.X,Y=tower.Y}}).ToList();
        truce.castleTerrain=posting.castleTerrain;
        var choices=new List<Building>{backup,tower};
        CastleRequire(truce.StationCastleShooters(1000,marksmen.Take(5).ToList(),new List<Soldier>(),choices,choices,true) &&
            truce.castlePostId==tower.Id && truce.castlePosting.Count==3,"The truce watch failed to prefer its outer lookout and retain two ground shooters.");
        ClearCastleOrder(truce);truce.castlePosting.Clear();truce.castleRejectedPosts[tower.Id]=10000;
        CastleRequire(truce.StationCastleShooters(2000,marksmen.Take(5).ToList(),new List<Soldier>(),choices,choices,true) &&
            truce.castlePostId==backup.Id,"A blocked outer lookout left the watch idle while a second tower was available.");

        var online=CastleBot();
        online.SetPeaceMinutes(1,true);
        online.curtain=truce.curtain;online.castleTerrain=truce.castleTerrain;
        var five=marksmen.Take(5).ToList();var noEnemies=new List<Soldier>();
        CastleRequire(online.OnlineBuildUp && !online.DefendFrontierCastle(2000,five,noEnemies,towerSites),
            "Online defenders were dispatched while peace was active.");
        online.peaceActive=false;online.peaceEndTick=2400;
        CastleRequire(online.DefendFrontierCastle(2500,five,noEnemies,towerSites) && online.castlePosting.Count==3,
            "The small online garrison failed to post three shooters and retain two after peace.");

        var calm=CastleBot();calm.curtain=posting.curtain;calm.castleTerrain=posting.castleTerrain;
        CastleRequire(calm.DefendFrontierCastle(1000,marksmen,new List<Soldier>(),towerSites),"Quiet castle did not post spare shooters on an accessible tower.");
        CastleRequire(calm.castleDefenseStarted==0 && calm.orderName=="Castle occupy firing tower","Routine tower posting created a false defensive emergency.");
        var catapult=CastleUnit(850,2,39,320,303);var swordsman=CastleUnit(851,2,27,310,303);swordsman.Health=1;
        CastleRequire(CastleFireTarget(marksmen,new List<Soldier>{swordsman,catapult})==catapult,"Shooters ignored an in-range catapult in favor of injured infantry.");
        catapult.X=380;
        CastleRequire(CastleFireTarget(marksmen,new List<Soldier>{swordsman,catapult})==swordsman,"Catapult priority pulled shooters beyond their firing distance.");
        var posted=new HashSet<uint>(marksmen.Select(u=>u.Serial));
        catapult.X=marksmen[0].X+40;catapult.Y=marksmen[0].Y;
        CastleRequire(CastleFireTarget(marksmen,new List<Soldier>{swordsman,catapult},posted)==catapult,"Stationary tower crossbows ignored a target beyond the ground reserve leash.");

        var construction=CastleBot();
        var large=new Site{Mapper=113,X=325,Y=325};
        var shortWall=new Site{Mapper=25,TowerAccess=true,X=325,Y=321};
        var stairs=new Site{Mapper=27,X=325,Y=320,EndX=325,EndY=315};
        var perimeter=new Site{Mapper=25,X=340,Y=340};
        construction.curtain=new List<Site>{perimeter,new Site{Mapper=145,X=320,Y=300}};
        construction.frontierEarlyPost=new List<Site>{large,shortWall,stairs};
        CastleRequire(construction.FrontierCurtainWork(new List<Building>()).Take(3).SequenceEqual(new[]{large,shortWall,stairs}),
            "Perimeter construction ran ahead of the early tower and its access.");
        var lookout=new Site{Mapper=110,X=335,Y=314};
        construction.curtain.Add(lookout);
        CastleRequire(construction.FrontierCurtainWork(new List<Building>(),6000).First()==lookout,
            "A perimeter lookout was left behind an optional artillery purchase before peace expired.");
        CastleRequire(construction.WallCoursePassage(300,300),"A wide open plain was rejected for masonry.");
        construction.castleTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=y==300?(short)1:(short)0};
        CastleRequire(!construction.WallCoursePassage(300,300),"A thicker wall severed a one-tile worker route.");
        CastleRequire(NearGateRoad(320,301,313,300,true) && !NearGateRoad(320,307,313,300,true),
            "Extra masonry failed to preserve the gate approach.");
        large.Tries=6;
        CastleRequire(construction.FrontierCurtainWork(new List<Building>()).First()!=large,"An impossible large tower blocked all remaining castle construction.");
    }
}
