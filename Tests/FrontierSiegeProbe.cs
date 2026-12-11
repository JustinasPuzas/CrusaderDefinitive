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

internal static class FrontierSiegeProbe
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
        if(args[2]=="fixture")SiegeFixture.Write(args[0],args[1]);
        else if(args[2]=="decisions") {
            E.sendPath(Path.Combine(args[0],"StreamingAssets"),Path.Combine(args[1],"auto.sav"),args[1]);
            Captain.CheckSiegeDecisions();
        } else Captain.CheckNativeSiege(args[0],args[1],args[2]=="build",args[2]=="forward");
    }
}

internal sealed unsafe class SiegeFixture : NativeMapSession
{
    internal static void Write(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var writer=new SiegeFixture();var map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Fixture load failed.");
        writer.Tick();E.DLL_SetEditorPlayer(2);E.DLL_StartMapAction(113);
        E.DLL_MapAction(113,310,390,0,2,false,false,1);writer.Tick();
        E.DLL_SetEditorPlayer(1);
        for(int i=0;i<2;i++)writer.Person((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,259,392+i);
        for(int i=0;i<12;i++)writer.Person((int)Enums.eMappers.MAPPER_PEOPLE_SWORDSMEN,270+i,391);
        Save(work,"siege-build.map");
        writer.Person((int)Enums.eMappers.MAPPER_PEOPLE_CATAPULTS,260,393);
        Save(work,"siege.map");
        writer.Person((int)Enums.eMappers.MAPPER_PEOPLE_ENGINEERS,259,395);
        Save(work,"forward.map");
    }
    private static void Save(string work,string name)
    {
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,name));
        fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Fixture save failed.");
    }
    private void Person(int mapper,int x,int y)
    {
        E.DLL_StartMapAction(mapper);E.DLL_MapAction(mapper,x,y,0,1,false,false,1);
        E.DLL_MapAction(mapper,x,y,0,1,false,false,3);Tick();
    }
}

public sealed unsafe partial class Captain
{
    private static void SiegeRequire(bool condition,string reason) {if(!condition)throw new InvalidDataException(reason);}
    private static Soldier SiegeUnit(int id,int type,int x,int y)
    {return new Soldier{Id=id,Serial=(uint)id,Owner=1,Type=type,X=x,Y=y,Health=100,MaxHealth=100};}
    private static Captain SiegeBot()
    {
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Bellfounder";bot.frontierBuilders=new[]{1};
        bot.home=new Building{Id=1,Owner=1,Type=41,X=300,Y=300};bot.enemy=new Building{Id=2,Owner=2,Type=41,X=500,Y=300};
        bot.enemyLord=new Soldier{Id=900,Serial=900,Owner=2,Type=55,X=503,Y=303};
        bot.siegeTerrain=bot.gateTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1};return bot;
    }
    internal static void CheckSiegeDecisions()
    {
        var bot=SiegeBot();var fort=new Building{Id=3,Owner=2,Type=77,X=480,Y=300,Health=1000};
        var sites=new List<Building>{bot.home,bot.enemy,fort};var foes=new List<Soldier>();
        SiegeRequire(bot.ChooseBattery(100,bot.enemy,foes,sites),"No battery site.");int bx=bot.batteryX,by=bot.batteryY;
        int distance=ShotDistance(bx,by,fort.X+3,fort.Y+3);
        SiegeRequire(distance>=68 && distance<=78,"A square tower was approached inside its danger zone or outside trebuchet range.");
        SiegeRequire(ShotDistance(100,100,155,155)>58,"A diagonal well outside catapult range was treated as a valid shot.");
        bot.batteryScreen.Add(10);bot.ChooseBattery(50000,bot.enemy,foes,sites);
        SiegeRequire(bot.batteryX==bx && bot.batteryY==by,"Battery moved under a marching escort.");
        var hud=new E.PlayStateReturnData();hud.gold=2000;hud.total_food=100;hud.resources[4]=100;
        var army=Enumerable.Range(10,12).Select(i=>SiegeUnit(i,23,303,303)).ToList();
        army.AddRange(new[]{SiegeUnit(40,30,303,303),SiegeUnit(41,30,303,303),SiegeUnit(42,30,303,303)});
        bot.batteryScreen.Clear();bot.nextBattery=999999;bot.OperateBattery(500,army,foes,sites,&hud);
        var engineer=SiegeUnit(1500,30,440,300);var crowded=new List<Soldier>{engineer,SiegeUnit(1501,30,439,300),SiegeUnit(1502,30,440,301)};
        var clear=bot.ForwardSiegePad(engineer,crowded,foes,440,300);
        SiegeRequire(clear!=null && crowded.All(u=>u.Distance(clear[0],clear[1])>=3),
            "A forward siege engine was placed on tiles occupied by its crew.");
        SiegeRequire(bot.ForwardSiegePad(engineer,crowded,new List<Soldier>{SiegeUnit(1600,27,440,300)},440,300)==null,
            "Forward construction proceeded in contact with enemy infantry.");
        var members=bot.batteryScreen.ToArray();SiegeRequire(members.Length>=4,"Missing escort.");
        bot.activeOrder=null;army.Add(SiegeUnit(43,23,bot.batteryX,bot.batteryY));
        bot.OperateBattery(2200,army,foes,sites,&hud);
        SiegeRequire(bot.batteryScreen.SetEquals(members),"Escort membership changed during transit.");
        bot.activeOrder=null;bot.OperateBattery(7200,army,foes,sites,&hud);
        bot.activeOrder=null;bot.OperateBattery(8200,army,foes,sites,&hud);
        bot.activeOrder=null;bot.OperateBattery(14800,army,foes,sites,&hud);
        SiegeRequire(bot.orderName=="Regroup siege column" && bot.batteryScreen.Count==0,"Stalled screen retried forever.");
        var breach=SiegeBot();breach.batteryX=550;breach.batteryY=303;
        breach.breachX=503;breach.breachY=303;breach.breachDx=1;breach.breachDy=0;breach.breachOuter=50;breach.breachTick=999999;
        breach.siegeTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=0,
            height_layer=(short)(x==530 || x==520?1:0),wall_gfx_layer=(short)(x==530 || x==520?1:0)};
        var party=Enumerable.Range(100,8).Select(i=>SiegeUnit(i,25,550,303)).ToList();
        party.Add(SiegeUnit(200,23,550,303));party.Add(SiegeUnit(201,Horse,550,303));party.Add(SiegeUnit(202,30,550,303));
        SiegeRequire(!breach.WorkBreach(1000,party,foes) && breach.activeOrder==null,"Intact double wall caused a storm.");
        breach.siegeTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,height_layer=(short)(x==520?1:0),wall_gfx_layer=(short)(x==520?1:0)};
        SiegeRequire(!breach.WorkBreach(2000,party,foes),"One damaged course counted as a breach.");
        breach.siegeTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1,logic_layer=x==515?MoatFlag:0};
        SiegeRequire(!breach.WorkBreach(3000,party,foes),"Unfilled moat counted as a breach.");
        breach.siegeTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=(short)(x==515?0:1)};
        SiegeRequire(!breach.WorkBreach(4000,party,foes),"Impassable terrain counted as a breach.");
        breach.siegeTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=1};
        SiegeRequire(breach.WorkBreach(5000,party,foes) && breach.orderName=="Castle cross verified breach","Clear passage not used.");
        SiegeRequire(breach.orderSerials.Count==8 && !breach.orderSerials.ContainsKey(200) && !breach.orderSerials.ContainsKey(201) && !breach.orderSerials.ContainsKey(202),"Unsuitable units entered breach.");
        breach.activeOrder=null;foreach(var u in party.Where(BreachInfantry)){u.X=506;u.Y=303;}
        breach.WorkBreach(7000,party,foes);SiegeRequire(breach.activeOrder==null,"Landing had no hold verification.");
        SiegeRequire(breach.WorkBreach(8000,party,foes) && breach.orderName=="Exploit verified breach","Verified landing did not advance.");
        breach.activeOrder=null;
        SiegeRequire(!breach.WorkBreach(16000,party,foes) && breach.activeOrder==null,"An exploiting detachment was recalled as a stalled crossing.");
        var formation=SiegeBot();formation.batteryX=450;formation.batteryY=303;
        var artillery=SiegeUnit(500,39,450,303);
        var front=Enumerable.Range(510,6).Select(i=>SiegeUnit(i,25,442,303)).ToList();
        var bows=Enumerable.Range(520,6).Select(i=>SiegeUnit(i,23,440,303)).ToList();
        var company=front.Concat(bows).ToList();
        var threat=new Soldier{Id=600,Serial=600,Owner=2,Type=27,X=475,Y=303,Health=100,MaxHealth=100};
        SiegeRequire(formation.FormBatteryScreen(1000,artillery,company,new List<Soldier>{threat}) &&
            formation.orderName=="Castle battery ranged line" && formation.orderSerials.Values.All(id=>bows.Any(u=>u.Serial==id)),
            "Heavy line advanced before shooters established cover.");
        formation.activeOrder=null;foreach(var u in bows){u.X=formation.batteryRangedX;u.Y=formation.batteryRangedY;}
        SiegeRequire(formation.FormBatteryScreen(1700,artillery,company,new List<Soldier>{threat}) &&
            formation.orderName=="Castle battery heavy line" && formation.orderSerials.Count==4 &&
            formation.orderSerials.Values.All(id=>front.Any(u=>u.Serial==id)),"Heavy infantry did not take the threatened side with a bounded reserve.");
        SiegeRequire(formation.batteryFrontX>formation.batteryRangedX && formation.batteryReserveX<artillery.X &&
            SupportDistance(formation.batteryFrontX,formation.batteryFrontY,formation.batteryRangedX,formation.batteryRangedY)<=14,
            "Battery screen placed heavies behind shooters or beyond cover.");
        foreach(var u in front.Take(4)){u.X=formation.batteryFrontX;u.Y=formation.batteryFrontY;}
        formation.activeOrder=null;foreach(var u in front.Skip(4)){u.X=430;}
        SiegeRequire(formation.FormBatteryScreen(2400,artillery,company,new List<Soldier>{threat}) &&
            formation.orderName=="Castle battery reserve" && formation.orderSerials.Count==2,"Battery screen lost its rear reserve.");
        foreach(var u in front.Skip(4)){u.X=formation.batteryReserveX;u.Y=formation.batteryReserveY;}
        formation.activeOrder=null;formation.FormBatteryScreen(3100,artillery,company,new List<Soldier>{threat});
        SiegeRequire(formation.batteryFormationReady && formation.activeOrder==null,"Formation was accepted before actual cover and reserve arrival.");
        threat.Y=325;formation.FormBatteryScreen(3800,artillery,company,new List<Soldier>{threat});
        SiegeRequire(formation.batteryFrontY>formation.batteryRangedY && formation.batteryFrontX-artillery.X<=8,
            "Heavy line failed to shadow the threat within shooter cover.");
        formation.activeOrder=null;foreach(var u in front){u.Health=5;}
        SiegeRequire(formation.FormBatteryScreen(4500,artillery,company,new List<Soldier>{threat}) &&
            formation.orderName=="Castle battery regroup","A depleted heavy screen did not regroup behind artillery.");
        var foundations=SiegeBot();foundations.batteryX=550;foundations.batteryY=303;
        foundations.siegeTerrain=(x,y)=>new E.LogicDebugInfo{path_connection_layer=(short)(Math.Abs(x-503)<=6 && Math.Abs(y-303)<=6?0:1),
            structure_layer=(short)(Math.Abs(x-503)<=6 && Math.Abs(y-303)<=6?2:0)};
        SiegeRequire(foundations.FindBreach(1000,foes) && foundations.breachInner>=12 && foundations.breachPassable,
            "The enemy keep's own foundations made every clear curtain approach impassable.");
        var stalled=SiegeBot();var immobile=SiegeUnit(700,39,450,303);
        stalled.MoveBatteryPiece(1000,immobile,500,303);stalled.activeOrder=null;
        stalled.MoveBatteryPiece(7100,immobile,500,303);stalled.activeOrder=null;
        SiegeRequire(!stalled.MoveBatteryPiece(13200,immobile,500,303) && stalled.activeOrder==null && stalled.nextBattery>13200,
            "A stuck mobile catapult received endless ineffective moves.");
        var peace=SiegeBot();peace.peaceActive=true;
        SiegeRequire(!peace.RunFrontierSiege(1000,army,foes,sites,&hud) && !peace.OperateBattery(1000,army,foes,sites,&hud),"Peace launched a siege.");
        Console.WriteLine("Stable site/company, bounded stalls, layered wall/moat/terrain hold, suitable infantry and landing checks passed.");
    }
    internal static void CheckNativeSiege(string data,string work,bool construction,bool forward)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.starting_gamespeed=40;setup.starting_goods_level=3;setup.advanced_skirmish_options=1;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();E.RegisterMPPlayer(1,"Siege drill",1,true,-1);E.RegisterMPPlayer(2,"Target",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,forward?"forward.map":construction?"siege-build.map":"siege.map"),1234);
        var sim=OfflineSimulation.Start(1234);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)sim.Step(-1,-1,(hud,selected)=>{});};wait(100);
        var tower=board.Buildings().Single(b=>b.Owner==2 && b.Type==77);
        var gun=board.Army().SingleOrDefault(u=>u.Owner==1 && u.Type==39);
        var bot=new Captain(1,"drill",false,new[]{2});bot.frontierName="The Bellfounder";bot.frontierBuilders=new[]{1};
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=new Building{Id=3999,Owner=2,Type=41,X=322,Y=390};
        bot.enemyLord=new Soldier{Id=9999,Serial=9999,Owner=2,Type=55,X=330,Y=393};
        bot.batteryChosen=999999;bot.batteryX=construction?350:260;bot.batteryY=393;bot.nextBattery=construction?0:999999;
        bot.breachX=325;bot.breachY=389;bot.breachDx=-1;bot.breachDy=0;bot.breachOuter=50;bot.breachInner=3;bot.breachTick=999999;
        bot.siegeTerrain=Terrain;
        var player=new PlayerOrders(1);
        foreach(string key in new[]{"market","granary"})for(int radius=10;radius<=30;radius+=10)
            foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                var option=BuildOption.Find(key);
                if(board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure))continue;
                player.Build(option,bot.home.X+dx,bot.home.Y+dy);wait(4);
            }
        for(int i=0;i<30;i++){player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
        for(int i=0;i<30;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(3);}
        if(forward) {
            bool ordered=false,seen=false;
            for(int tick=1000;tick<4500 && !seen;tick++)sim.Step(bot.MouseX,bot.MouseY,(hud,selection)=>{
                if(bot.AdvanceSiegePlacement(tick) || tick%50!=0)return;
                var units=board.Army().Where(u=>u.Owner==1).ToList();
                seen=units.Any(u=>u.Type==FieldTrebuchet && u.Distance(bot.siegeX,bot.siegeY)<=3);
                if(seen || ordered)return;
                var builders=units.Where(u=>u.Type==30).OrderBy(u=>u.Serial).Take(3).ToList();
                SiegeRequire(builders.Count==3,"Missing engineer in the forward construction fixture.");
                var pad=bot.ForwardSiegePad(builders[0],units,new List<Soldier>(),builders[0].X,builders[0].Y);
                SiegeRequire(pad!=null,"No usable vacant pad for the engineers.");
                bot.siegeCrew=builders.Select(u=>u.Id).ToArray();bot.siegeX=pad[0];bot.siegeY=pad[1];
                bot.placementTick=tick;bot.siegeBuild=Enums.GameActionCommand.EngBuild_Trebuchet;
                bot.AdvanceSiegePlacement(tick);ordered=true;
            });
            SiegeRequire(seen,"The actual forward trebuchet failed to appear beside its crew.");
            Console.WriteLine("Native forward trebuchet confirmed on the vacant pad.");return;
        }
        int start=tower.Health,minimum=start,selectedCount=0,arrived=0;bool closedHold=false,passable=false,stagingSent=false,pieceMoved=false;
        for(int tick=1000;tick<=26000;tick++)sim.Step(bot.MouseX,bot.MouseY,(hud,selection)=>{
            var troops=board.Army();var ours=troops.Where(u=>u.Owner==1).ToList();var sites=board.Buildings();
            var target=sites.FirstOrDefault(b=>b.Id==tower.Id);minimum=Math.Min(minimum,target==null?0:target.Health);
            if(gun==null)gun=ours.FirstOrDefault(u=>u.Type==39);
            if(gun!=null && ours.Any(u=>u.Serial==gun.Serial && u.Distance(gun.X,gun.Y)>=3))pieceMoved=true;
            if(gun!=null && bot.siegeCrew!=null && bot.siegeBuild==Enums.GameActionCommand.Troops_AttackHere)
                for(int i=0;i<hud->numSelectedChimps;i++)if(selection[2*i]==gun.Id)selectedCount++;
            if(bot.AdvanceSiegePlacement(tick))return;
            if(bot.activeOrder!=null){bot.AdvanceOrder(tick,hud,selection);return;}
            if(tick%50!=0)return;
            var foot=ours.Where(u=>u.Type==27 && !bot.batteryScreen.Contains(u.Serial)).ToList();
            if(target!=null && target.Health>0) {
                bot.WorkBreach(tick,foot,new List<Soldier>());
                SiegeRequire(bot.activeOrder==null,"Native intact target allowed infantry through.");closedHold=true;
            } else {
                passable=bot.BreachLaneClear(bot.breachOuter);
                if(!passable && tick>=8500) {
                    // Native tower ruins retain blocked path cells. Verify that
                    // hold first, then use a separately measured opening beside it.
                    for(int yy=tower.Y-12;yy<=tower.Y+12;yy++) {
                        bot.breachY=yy;
                        if(bot.BreachLaneClear(bot.breachOuter)){passable=true;break;}
                    }
                }
                bot.breachTick=999999;
                if(construction && passable && !stagingSent) {
                    bot.Order(tick,"Castle rally outside fire",foot,300,bot.breachY,new int[0]);stagingSent=true;return;
                }
                if(passable)bot.WorkBreach(tick,foot,new List<Soldier>());
                arrived=Math.Max(arrived,foot.Count(u=>u.Distance(322,bot.breachY)<=7));
                if(arrived>=4)return;
            }
            bot.OperateBattery(tick,ours,new List<Soldier>(),sites,hud);
        });
        File.WriteAllText(Path.Combine(work,construction?"siege-build.json":"siege.json"),new JavaScriptSerializer().Serialize(new{start,minimum,damage=start-minimum,selected=selectedCount,closedHold,passable,arrived,pieceMoved}));
        Console.WriteLine("Native "+(construction?"constructed catapult":"editor catapult")+" attack-here: target health "+start+" to "+minimum+"; confirmed selections "+selectedCount+"; closed hold "+closedHold+"; passable "+passable+"; infantry arrived "+arrived+".");
        SiegeRequire(minimum<start && selectedCount>0,"Native bombardment failed to damage selected target.");
        SiegeRequire(closedHold && passable && arrived>=4,"Native breach/hold/arrival verification failed.");
        if(construction)SiegeRequire(pieceMoved && bot.staffedSiegePieces.Contains(gun.Serial) && bot.assignedSiegeCrew.Count==2,
            "A constructed mobile piece lost its native builder crew.");
    }
}
