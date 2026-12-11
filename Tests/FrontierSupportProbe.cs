using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

internal static class FrontierSupportProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
        Check(args[0],args[1]);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string data,string temp)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(temp,"auto.sav"),temp);
        Captain.CheckFrontierSupport();
        Console.WriteLine("Support election, home reserve, raid persistence, damage and retreat checks passed.");
    }
}

public sealed unsafe partial class Captain
{
    private static void SupportRequire(bool ok,string message) {if(!ok)throw new Exception(message);}
    private static Soldier SupportUnit(int owner,int id,int type,int x,int y)
    {return new Soldier{Owner=owner,Id=id,Serial=(uint)id,Type=type,X=x,Y=y,Health=100,MaxHealth=100};}

    internal static void CheckFrontierSupport()
    {
        var h1=new Building{Id=1,Owner=1,Type=40,X=300,Y=300};
        var h2=new Building{Id=2,Owner=2,Type=40,X=320,Y=300};
        var h3=new Building{Id=3,Owner=3,Type=40,X=340,Y=340};
        var target=new Building{Id=4,Owner=4,Type=40,X=550,Y=350};
        var keeps=new List<Building>{h1,h2,h3};
        var gun=SupportUnit(2,1,40,500,350);
        var forces=new List<Soldier>{gun};
        forces.AddRange(Enumerable.Range(10,30).Select(i=>SupportUnit(1,i,74,300,300)));
        forces.AddRange(Enumerable.Range(50,30).Select(i=>SupportUnit(3,i,70,340,340)));
        var foes=new List<Soldier>();
        int commander=SelectSiegeCover(gun,target,keeps,forces,foes);
        SupportRequire(commander==3,"Nearest equal cover army was not selected.");
        SupportRequire(SelectSiegeCover(gun,target,keeps.AsEnumerable().Reverse().ToList(),forces.AsEnumerable().Reverse().ToList(),foes)==commander,
            "Cover election depended on census ordering.");
        foes.AddRange(Enumerable.Range(100,6).Select(i=>SupportUnit(4,i,75,340,340)));
        SupportRequire(SelectSiegeCover(gun,target,keeps,forces,foes)==1,"Threatened cover keep volunteered its army.");
        SupportRequire(SelectSiegeCover(gun,target,keeps,forces.Where(u=>u.Owner==2).ToList(),foes)==0,"An empty allied army volunteered.");

        var bot=new Captain(1,"opponent",false,new[]{4},new[]{2,3});
        bot.frontierName="The Copper Rider";bot.home=h1;bot.enemy=target;bot.frontierBuilders=new[]{1,2,3};
        var own=Enumerable.Range(200,12).Select(i=>SupportUnit(1,i,70,300,300)).ToList();
        own.AddRange(Enumerable.Range(220,18).Select(i=>SupportUnit(1,i,71,308,305)));
        own.AddRange(Enumerable.Range(250,6).Select(i=>SupportUnit(1,i,74,309,306)));
        var surplus=bot.SupportSurplus(own);
        SupportRequire(own.Count-surplus.Count>=12,"Raid removed the one-third home reserve.");
        bot.reliefParty.Add(220);
        SupportRequire(!bot.SupportSurplus(own).Any(u=>u.Serial==220),"Raid stole an active relief soldier.");
        var farm=new Building{Id=10,Owner=4,Type=30,X=455,Y=355,Health=100};
        var buildings=keeps.Concat(new[]{target,farm}).ToList();
        bot.raidDemand=71;
        E.PlayStateReturnData hud=new E.PlayStateReturnData();hud.total_food=100;hud.gold=1000;
        bool launched=bot.RunFrontierSupport(1000,own,new List<Soldier>(),buildings,&hud,false);
        SupportRequire(launched && bot.raidTargetId==10 && bot.raidTroops.Count>=10,"Exposed farm raid did not start.");
        SupportRequire(bot.activeOrder!=null && bot.orderName=="Raid exposed economy","Raid did not produce a concrete native gesture.");
        SupportRequire(!bot.raidTroops.Overlaps(new HashSet<uint>(own.Where(u=>u.Distance(h1.X,h1.Y)==0).Select(u=>u.Serial))),
            "Raid consumed the nearest ranged home guard.");
        bot.activeOrder=null;
        bot.raidScreen.Clear();
        SupportRequire(!bot.RunFrontierSupport(1050,own,new List<Soldier>(),buildings,&hud,false),"Raid restarted an uninterrupted march.");
        farm.Health=70;
        bot.TrackRaid(1600,own,buildings);
        SupportRequire(bot.raidDamaged && bot.raidHealth==70,"Raid did not observe actual target damage.");
        var remnants=own.Where(u=>!bot.raidTroops.Contains(u.Serial) || u.Serial==221).ToList();
        SupportRequire(bot.RunFrontierSupport(1800,remnants,new List<Soldier>(),buildings,&hud,false),"Lossy raid did not withdraw.");
        SupportRequire(bot.raidTargetId==0 && bot.orderName=="Withdraw raid","Lossy raid kept its attack assignment.");
        bot.activeOrder=null;
        bot.raidDemand=71;
        SupportRequire(!bot.RunFrontierSupport(1850,own,new List<Soldier>(),buildings,&hud,false),"Raid ignored its recovery interval.");
        bot.nextRaidOpportunity=0;bot.raidDemand=71;
        SupportRequire(!bot.RunFrontierSupport(8000,own,new List<Soldier>(),buildings,&hud,true),"A committed siege launched a separate raid.");
        bot.frontierBuilders=new[]{1,2}; bot.nextSupportSurvey=0;
        var trainBoard=own.Concat(new[]{gun}).ToList();
        var attackers=new List<Soldier>{SupportUnit(4,500,75,508,350)};
        bot.SurveyFrontierSupport(9000,trainBoard.Concat(attackers).ToList(),buildings);
        SupportRequire(bot.coverOwner==2,"Forward allied train received no cover assignment.");
        SupportRequire(bot.RunFrontierSupport(9000,own,attackers,buildings,&hud,false),"Siege cover did not engage a nearby attacker.");
        SupportRequire(bot.orderName=="Protect allied siege seat 2" && bot.siegeCoverTroops.Count==6,
            "Cover did not use the six mounted shooters left after reserving the home guard.");
        SupportRequire(bot.orderSerials.Values.All(id=>own.Any(u=>u.Serial==id)),"Cover commandeered another player's troops.");
        bot.activeOrder=null;
        SupportRequire(!bot.RunFrontierSupport(9050,own,attackers,buildings,&hud,false),"Cover interrupted its own current orders.");
        var reinforced=own.Concat(Enumerable.Range(600,16).Select(i=>SupportUnit(1,i,25,310,310))).ToList();
        var cavalry=new List<Soldier>{SupportUnit(4,700,78,508,350)};
        bot.nextCoverOrder=0;
        SupportRequire(bot.CoverSiege(10000,reinforced,cavalry,buildings),"Cover failed to react to approaching cavalry.");
        SupportRequire(bot.orderSerials.Values.Any(id=>reinforced.Any(u=>u.Serial==id && u.Type==25)) &&
            bot.orderSerials.Values.Any(id=>reinforced.Any(u=>u.Serial==id && u.Type==Horse)),
            "Cover omitted either the anti-cavalry screen or the mounted shooters.");
        var large=new Captain(1,"test",false,new[]{4});
        large.frontierName="The Orchard Keeper"; large.frontierBuilders=new[]{1};large.home=h1;large.enemy=target;
        large.enemyLord=SupportUnit(4,1100,55,target.X+3,target.Y+3);
        var reserve=Enumerable.Range(1200,165).Select(i=>SupportUnit(1,i,23,h1.X+3,h1.Y+3)).ToList();
        var host=Enumerable.Range(1800,650).Select(i=>SupportUnit(1,i,73,h1.X+10,h1.Y+10)).ToList();
        var largeArmy=reserve.Concat(host).ToList();
        large.SurveyFrontierArmy(9000,largeArmy,buildings);
        large.Maneuver(9000,largeArmy,new List<Soldier>(),new List<Building>{h1,target},&hud);
        SupportRequire(large.frontierHomeGuard.Count>=163 && large.frontierHomeGuard.All(id=>reserve.Any(u=>u.Serial==id)),
            "Large siege did not retain the defensive crossbows.");
        SupportRequire(large.orderSerials.Count>=650 && host.All(u=>large.orderSerials.ContainsKey(u.Id)),
            "Frontier siege truncated an affordable field army at 500.");
        SupportRequire(!large.frontierHomeGuard.Overlaps(large.orderSerials.Values),"Large siege consumed the garrison.");
        bot.peaceActive=true;
        SupportRequire(bot.FrontierSupportRecruitType(&hud)==0,"Support recruited during peace.");
    }
}
