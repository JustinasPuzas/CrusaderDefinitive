using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

// Exercise the controller's decisions with a siege, retreat, and rebuild at known times.
public sealed unsafe partial class Captain
{
    internal static void CheckAllyRelief()
    {
        var bot=new Captain(4,"opponent",false,new[]{1,3},new[]{2});
        bot.home=new Building{Owner=4,X=550,Y=418};
        var keep=new Building{Owner=2,Type=40,X=550,Y=380,Health=100};
        var fort=new Building{Owner=2,Type=74,X=555,Y=378,Id=8};
        var buildings=new List<Building>{keep,fort};
        var keeps=new List<Building>{keep};
        var owners=new HashSet<int>{2,4};
        int wallOwner=2;
        Func<int,int,E.LogicDebugInfo> read=(x,y)=>x==540 && y==377 && wallOwner!=0
            ? new E.LogicDebugInfo{height_layer=9,wall_gfx_layer=1,wall_owner_layer=(byte)(wallOwner-1)}
            : new E.LogicDebugInfo{path_connection_layer=1};
        var defense=new AllyDefenses();
        bot.allyDefenses[2]=defense;
        defense.Survey(50,keep,buildings,false,false,read,owners);
        buildings.Remove(fort); wallOwner=0;
        defense.Survey(650,keep,buildings,true,true,read,owners);
        var ours=Enumerable.Range(1,24).Select(i=>new Soldier{Owner=4,Id=i,Serial=(uint)i,Type=22,X=550,Y=418}).ToList();
        var foes=Enumerable.Range(50,8).Select(i=>new Soldier{Owner=1,Id=i,Serial=(uint)i,Type=25,X=550,Y=374}).ToList();
        if(!bot.TeamRelief(650,ours,foes,keeps) || bot.reliefParty.Count!=12 ||
            bot.reliefParty.Any(s=>s<=8)) throw new Exception("Home guard or allied relief dispatch failed.");
        foes.Clear();
        defense.Survey(3050,keep,buildings,false,false,read,owners);
        if(!defense.Helping) throw new Exception("An open breach ended allied relief.");
        // Surviving field troops are still reserved after the old dispatch timer has expired.
        bot.TeamRelief(3050,ours,foes,keeps);
        if(bot.reliefParty.Count<5) throw new Exception("The repair guard was released early.");
        buildings.Add(fort); wallOwner=1;
        defense.Survey(3650,keep,buildings,false,false,read,owners);
        if(!defense.Helping) throw new Exception("An enemy wall was accepted as a repair.");
        wallOwner=4;
        defense.Survey(4250,keep,buildings,false,false,read,owners);
        bot.TeamRelief(4250,ours,foes,keeps);
        if(defense.Helping || bot.reliefParty.Count!=0) throw new Exception("A rebuilt ally retained the relief army.");
        CheckReliefBudget();
    }

    private static void CheckReliefBudget()
    {
        var bot=new Captain(4,"opponent",false,new[]{1},new[]{2});
        bot.home=new Building{Owner=4,X=400,Y=400};
        var keep=new Building{Owner=2,X=560,Y=400};
        var keeps=new List<Building>{keep};
        bot.allyDefenses[2]=new AllyDefenses{Helping=true};
        var army=Enumerable.Range(1,320).Select(i=>new Soldier{Owner=4,Id=i,Serial=(uint)i,Type=25,X=400,Y=400}).ToList();
        bot.towerWatch.UnionWith(army.Skip(300).Select(u=>u.Serial));
        var attackers=Enumerable.Range(400,80).Select(i=>new Soldier{Owner=1,Id=i,Serial=(uint)i,Type=25,X=560,Y=401}).ToList();
        bot.TeamRelief(100,army,attackers,keeps);
        if(bot.reliefParty.Count!=120 || bot.reliefHomeGuard.Count!=100 || bot.reliefParty.Overlaps(bot.towerWatch) ||
            bot.reliefParty.Overlaps(bot.reliefHomeGuard)) throw new Exception("Large relief force or reserve sized incorrectly.");

        // An approaching army increases the reserve before the ally's next scheduled order.
        var advancing=Enumerable.Range(500,80).Select(i=>new Soldier{Owner=1,Id=i,Serial=(uint)i,Type=25,X=360,Y=400}).ToList();
        attackers.AddRange(advancing);
        bot.TeamRelief(150,army,attackers,keeps);
        if(bot.reliefHomeGuard.Count!=168 || bot.reliefParty.Overlaps(bot.reliefHomeGuard))
            throw new Exception("Home pressure did not reclaim the reserve.");
        army.RemoveAll(u=>u.Serial>12);
        bot.TeamRelief(2000,army,attackers,keeps);
        if(bot.reliefParty.Count!=0 || bot.reliefHomeGuard.Count!=12)
            throw new Exception("An outnumbered keep sent troops away.");

        // When the whole army is away, the first order is a return to the keep.
        army.AddRange(Enumerable.Range(13,88).Select(i=>new Soldier{Owner=4,Id=i,Serial=(uint)i,Type=25,X=500,Y=400}));
        attackers.RemoveRange(80,80);
        bot.TeamRelief(3000,army,attackers,keeps);
        bot.TeamRelief(3050,army,attackers,keeps);
        if(bot.reliefParty.Count!=0 || bot.reliefHomeGuard.Count!=34) throw new Exception("Absent defenders counted as garrison.");

        foreach(var unit in army) unit.X=400;
        bot.TeamRelief(3600,army,attackers,keeps);
        if(bot.reliefParty.Count!=66) throw new Exception("A returned home guard did not free the surplus.");
        attackers.AddRange(advancing.Take(6).Select(u=>new Soldier{Owner=1,Id=u.Id,Serial=u.Serial,Type=25,X=410,Y=400}));
        bot.TeamRelief(3650,army,attackers,keeps);
        if(bot.reliefParty.Count!=0 || bot.reliefHomeGuard.Count!=100 || bot.orderName!="Defend home keep")
            throw new Exception("An attack on the home keep did not recall the relief force.");
    }
}
