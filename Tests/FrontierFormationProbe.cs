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

internal static class FrontierFormationProbe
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
        if(args[2]=="fixture") {FormationFixture.Write(args[0],args[1],args[3]);return;}
        if(args[2]=="native") {Captain.CheckNativeFormation(args[0],args[1],args[3]);return;}
        E.sendPath(Path.Combine(args[0],"StreamingAssets"),Path.Combine(args[1],"auto.sav"),args[1]);
        Captain.CheckFormationPolicy();
    }
}

public sealed unsafe partial class Captain
{
    private static void FormRequire(bool ok,string message) {if(!ok)throw new InvalidDataException(message);}
    private static Soldier FormUnit(int id,int type,int x,int y,int owner=1)
    {return new Soldier{Id=id,Serial=(uint)id,Owner=owner,Type=type,X=x,Y=y,Health=100,MaxHealth=100};}
    private static E.LogicDebugInfo FormGround(int x,int y)
    {return new E.LogicDebugInfo{path_connection_layer=1,path_linkage_layer=255};}
    private static Captain FormBot(string name="The Copper Rider")
    {
        var bot=new Captain(1,"formation",false,new[]{2});bot.frontierName=name;bot.frontierBuilders=new[]{1};
        bot.home=new Building{Id=1,Owner=1,Type=40,X=280,Y=300};
        bot.enemy=new Building{Id=2,Owner=2,Type=40,X=500,Y=300};
        bot.formationTerrain=FormGround;bot.castleTerrain=FormGround;return bot;
    }

    internal static void CheckFormationPolicy()
    {
        foreach(string lord in new[]{"The Salt Widow","The Copper Rider","The Bellfounder","The Orchard Keeper"}) {
            var bot=FormBot(lord);
            var heavy=Enumerable.Range(10,10).Select(i=>FormUnit(i,25,300,300)).ToList();
            var bows=Enumerable.Range(100,4).Select(i=>FormUnit(i,23,300,300)).ToList();
            var army=heavy.Concat(bows).ToList();
            var foes=Enumerable.Range(200,4).Select(i=>FormUnit(i,27,330,300,2)).ToList();
            var bodyguard=new HashSet<uint>{10,11};var sites=new List<Building>{bot.home,bot.enemy};
            FormRequire(bot.RunFrontierFormation(1000,army,foes,sites,bodyguard),lord+" did not form a heavy line.");
            FormRequire(bot.formationPosts.Count==8 && !bot.formationPosts.Keys.Any(bodyguard.Contains),"Formation took the inner bodyguard.");
            FormRequire(bot.formationPosts.Values.All(p=>p.X>300 && p.X<330 && FormationCovered(p.X,p.Y,bot.FormationShooters(army,sites))),
                "Ground line was not between actual shooters and enemy within firing cover.");
            FormRequire(bot.formationPosts.Values.Select(p=>p.Y).Distinct().Count()==8,"Formation collapsed into one clump.");
            var ordered=new HashSet<uint>();
            for(int tick=1000;tick<1250;tick+=20) {
                if(bot.activeOrder!=null) {
                    foreach(var id in bot.orderSerials.Values) {
                        ordered.Add(id);var u=army.Single(a=>a.Serial==id);var post=bot.formationPosts[id];u.X=post.X;u.Y=post.Y;
                    }
                    bot.activeOrder=null;
                }
                bot.RunFrontierFormation(tick+20,army,foes,sites,bodyguard);
            }
            FormRequire(ordered.SetEquals(heavy.Where(u=>!bodyguard.Contains(u.Serial)).Select(u=>u.Serial)),"Line orders selected unrelated IDs or omitted heavy infantry.");
            FormRequire(bows.All(u=>u.X==300 && u.Y==300),"Formation moved the archers it was meant to protect.");
            FormRequire(bot.formationPosts.Values.All(p=>p.Observed),"Policy treated planned slots as observed positions.");
            bot.activeOrder=null;
            var north=Enumerable.Range(300,4).Select(i=>FormUnit(i,27,300,270,2)).ToList();
            bot.RunFrontierFormation(1400,army,north,sites,bodyguard);
            FormRequire(bot.formationDy==-1 && bot.formationPosts.Values.All(p=>p.Y<300),"Line failed to reform for a flank switch.");
            bot.activeOrder=null;
            var second=north.Concat(Enumerable.Range(350,10).Select(i=>FormUnit(i,27,300,318,2))).ToList();
            bot.RunFrontierFormation(1600,army,second,sites,bodyguard);
            FormRequire(bot.formationFallback && SupportDistance(bot.formationX,bot.formationY,300,300)<=4,
                "A second close column left the screen extended on one flank.");
            bot.activeOrder=null;
            var strong=Enumerable.Range(400,40).Select(i=>FormUnit(i,27,325,300,2)).ToList();
            bot.RunFrontierFormation(1800,army,strong,sites,bodyguard);
            FormRequire(bot.formationFallback && bot.formationX<=304,"A stronger enemy induced a pursuit outside close support.");
            bot.activeOrder=null;
            bot.RunFrontierFormation(2000,heavy,strong,sites,bodyguard);
            FormRequire(bot.formationFallback && bot.formationAnchor==0 && bot.formationX<300,"An isolated line did not fall back toward home.");
        }

        var duty=FormBot();var men=Enumerable.Range(10,20).Select(i=>FormUnit(i,75,300,300)).ToList();
        duty.frontierHomeGuard.Add(10);duty.frontierColumn.Add(11);duty.castleFlank.Add(12);duty.castlePosting.Add(13);
        duty.towerWatch.Add(14);duty.reliefParty.Add(15);duty.reliefHomeGuard.Add(16);duty.raidTroops.Add(17);
        duty.gateCompany.Add(18);duty.batteryScreen.Add(19);duty.resourcePatrol.Add(20);duty.frontierDiggers.Add(21);
        duty.assignedTowerCrew[22]=900;duty.assignedSiegeCrew[23]=901;duty.shieldOperators[902]=24;duty.breachParty.Add(25);
        var mixed=men.Concat(Enumerable.Range(100,4).Select(i=>FormUnit(i,22,300,300)))
            .Concat(new[]{FormUnit(40,Horse,300,300),FormUnit(41,30,300,300),FormUnit(42,60,300,300),FormUnit(43,Assassin,300,300)}).ToList();
        var incoming=new List<Soldier>{FormUnit(500,27,340,300,2)};
        var forts=new List<Building>{duty.home,duty.enemy};
        FormRequire(duty.RunFrontierFormation(1000,mixed,incoming,forts,new HashSet<uint>{26}) &&
            duty.formationPosts.Keys.OrderBy(x=>x).SequenceEqual(new uint[]{27,28,29}),"Formation borrowed a reserved duty or a horse/engineer/raider.");
        var tower=new Building{Id=5,Owner=1,Type=77,X=298,Y=298};forts.Add(tower);
        duty=FormBot();var towerArmy=Enumerable.Range(100,3).Select(i=>FormUnit(i,23,300,300)).Concat(men.Take(5)).ToList();
        FormRequire(duty.FormationShooters(towerArmy,forts).All(s=>!s.Tower && s.Reach==18),"An empty tower supplied imaginary firing cover.");
        duty.castlePosting.UnionWith(new uint[]{100,101,102});
        FormRequire(duty.FormationShooters(towerArmy,forts).Count==0,"Travelling tower archers were treated as a settled ground garrison.");
        duty.formationTerrain=(x,y)=>{var t=FormGround(x,y);if(x==300 && y==300)t.structure_layer=5;return t;};
        FormRequire(duty.FormationShooters(towerArmy,forts).Count(s=>s.Tower && s.Reach==40)==3,"Physical tower staffing did not supply the tested envelope.");
        duty.castlePosting.Clear();duty.towerWatch.UnionWith(new uint[]{100,101,102});
        FormRequire(duty.FormationShooters(towerArmy,forts).Count==3,"An actual tower watch was ignored because it retained its post duty.");
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        duty.formationTerrain=(x,y)=>{var t=FormGround(x,y);if(x==310)t.path_connection_layer=0;return t;};
        FormRequire(!duty.FormationRoute(men[0],320,300,forts,cache),"Formation route crossed an intermediate barrier.");
        duty.formationTerrain=FormGround;cache.Clear();
        var gate=new Building{Id=6,Owner=1,Type=46,X=310,Y=297};forts.Add(gate);
        FormRequire(!duty.FormationPostOpen(320,300,forts,cache),"Heavy line blocked a gate approach.");
        duty.formationTerrain=(x,y)=>{var t=FormGround(x,y);if(x==310)t.structure_layer=6;return t;};cache.Clear();
        FormRequire(duty.FormationRoute(men[0],325,300,forts,cache),"A traversable friendly gate could not be crossed.");
        duty.formationTerrain=(x,y)=>{var t=FormGround(x,y);if(x==310 && y!=312)t.path_connection_layer=0;
            if(x==310 && y==312)t.structure_layer=6;return t;};cache.Clear();
        FormRequire(duty.FormationRoute(men[0],325,300,forts,cache),"A safe gate detour was mistaken for an impassable straight line.");
        duty.formationTerrain=(x,y)=>{var t=FormGround(x,y);t.path_linkage_layer=17;return t;};cache.Clear();
        FormRequire(!duty.FormationRoute(men[0],325,300,forts,cache),"Formation crossed disconnected native links.");
        duty=FormBot();duty.peaceActive=true;
        FormRequire(!duty.RunFrontierFormation(1000,mixed,incoming,forts,new HashSet<uint>()),"Formation ignored peacetime.");
        foreach(int type in new[]{22,23,24,25,26,27,28,30,55,60,70,72,73,74,75,78,79,80,81,82,83,84,85})
            FormRequire(FormationHeavy(FormUnit(1,type,300,300))==(type==25 || type==27 || type==75 || type==80),"Heavy infantry eligibility mismatch for type "+type);
        foreach(bool roof in new[]{false,true})foreach(int gap in new[]{0,1,2,3,4,7}) {
            var close=FormBot();
            var guns=Enumerable.Range(100,4).Select(i=>FormUnit(i,23,300,300)).ToList();
            var heavies=Enumerable.Range(10,8).Select(i=>FormUnit(i,25,297,300)).ToList();
            var buildings=new List<Building>{close.home,close.enemy,tower};
            if(roof)close.formationTerrain=(x,y)=>{var t=FormGround(x,y);if(x==300 && y==300)t.structure_layer=5;return t;};
            close.RunFrontierFormation(1000,heavies.Concat(guns).ToList(),new List<Soldier>{FormUnit(500,27,300+gap,300,2)},buildings,new HashSet<uint>());
            FormRequire(close.formationPosts.Count>=3 && close.formationPosts.Values.All(p=>gap<=2 ? p.X<=300 : p.X<300+gap),
                "Close contact put a formation beyond the enemy at gap "+gap+" roof "+roof);
            FormRequire(gap>3 || close.formationFallback,"A breached firing line did not trigger fallback.");
        }
        var settled=FormBot();settled.home.X=300;
        var keepGuard=Enumerable.Range(10,4).Select(i=>FormUnit(i,25,303,303)).ToList();
        var screen=Enumerable.Range(20,6).Select(i=>FormUnit(i,25,305,303)).ToList();
        var fire=Enumerable.Range(100,6).Select(i=>FormUnit(i,23,303,303)).ToList();
        var defending=keepGuard.Concat(screen).Concat(fire).ToList();
        var attack=Enumerable.Range(200,5).Select(i=>FormUnit(i,27,325,303,2)).ToList();
        bool focused=false;
        for(int tick=1000;tick<1400;tick+=20) {
            settled.activeOrder=null;
            settled.DefendFrontierCastle(tick,defending,attack,new List<Building>{settled.home,settled.enemy});
            if(settled.orderName=="Castle defensive fire") {
                FormRequire(settled.orderSerials.Keys.All(id=>id>=100 && id<106),"Settled formation commandeered a bodyguard or omitted shooter duties.");
                focused=true;break;
            }
            foreach(var id in settled.orderSerials.Values) {
                FormationPost post;if(!settled.formationPosts.TryGetValue(id,out post))continue;
                var unit=defending.Single(u=>u.Serial==id);unit.X=post.X;unit.Y=post.Y;
            }
        }
        FormRequire(focused && keepGuard.All(u=>u.X==303 && u.Y==303),"Settled formation swallowed the castle's defensive-fire turns.");
        Console.WriteLine("Formation policy: all four lords, physical line and shooter cover, side switch, second column, stronger enemy, isolation, exact duty IDs, staffed roof, route/links and gate passage passed.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)] internal static void CheckNativeFormation(string data,string work,string scenario)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.starting_gamespeed=40;setup.starting_goods_level=3;setup.advanced_skirmish_options=1;setup.autosave=0;setup.advopt_pre_build=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Formation probe",1,true,-1);E.RegisterMPPlayer(2,"Formation opposition",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"formation-"+scenario+".map"),713);
        var sim=OfflineSimulation.Start(713);var board=new Battlefield();
        for(int i=0;i<2;i++)sim.Step(-1,-1,(hud,selected)=>{});
        var bot=FormBot();bot.formationTerrain=Terrain;bot.castleTerrain=Terrain;
        bot.home=board.Buildings().Single(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=board.Buildings().Single(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        // Establish a stationary garrison using the native selection/stance API.
        // Stop after selection; no right-click or movement order is submitted.
        var initial=board.Army();
        var selectGarrison=new TroopOrder(1,initial.Where(u=>u.Owner==1),390,390);
        for(int i=0;i<4;i++)sim.Step(selectGarrison.MouseX,selectGarrison.MouseY,(hud,chosen)=>selectGarrison.Advance(true,false));
        E.DLL_GameAction((int)Enums.GameActionCommand.Troops_ChangeStance,-1,(int)Enums.eMappers.MAPPER_STANCE_STAND,0);
        sim.Step(-1,-1,(hud,chosen)=>{});E.DLL_GameAction((int)Enums.GameActionCommand.CloseTroopsPanel,0,0,0);
        initial=board.Army();var bodies=new HashSet<uint>(initial.Where(u=>u.Owner==1 && FormationHeavy(u) && u.X<370).Select(u=>u.Serial));
        var supports=initial.Where(u=>u.Owner==1 && (u.Type==22 || u.Type==23 || u.Type==Bow)).Select(u=>u.Serial).ToArray();
        var line=initial.Where(u=>u.Owner==1 && FormationHeavy(u) && !bodies.Contains(u.Serial)).ToDictionary(u=>u.Serial);
        var foeIds=initial.Where(u=>u.Owner==2 && u.Type==27).Select(u=>u.Serial).ToArray();
        FormRequire(bodies.Count==4 && line.Count==8 && supports.Length==4 && foeIds.Length==4,"Native formation fixture has incorrect unit counts.");
        var shooters=bot.FormationShooters(initial.Where(u=>u.Owner==1).ToList(),board.Buildings());
        Console.WriteLine("Native supports: "+String.Join(";",shooters.Select(s=>s.Unit.Id+"@"+s.Unit.X+","+s.Unit.Y+
            " elevation "+s.Unit.Elevation+" structure "+Terrain(s.Unit.X,s.Unit.Y).structure_layer+" height "+Terrain(s.Unit.X,s.Unit.Y).height_layer+" tower "+s.Tower)));
        FormRequire(shooters.Count(s=>s.Tower)==(scenario=="tower"?4:0),"Native shooters were not physically staffed as requested.");
        long enemyStart=initial.Where(u=>foeIds.Contains(u.Serial)).Sum(u=>(long)u.Health),minimum=enemyStart;
        int selectionCount=0,orders=0,observedLine=0,maxWidth=0,coveredFrames=0,betweenFrames=0,damageFrames=0,rangedDamageFrames=0;
        double furthestRangedHit=0;long priorHealth=enemyStart;
        var selectedIds=new HashSet<uint>();var frames=new List<object>();
        for(int tick=0;tick<2400;tick++) {
            sim.Step(bot.MouseX,bot.MouseY,(hud,selection)=>{
                if(bot.activeOrder!=null) {
                    if(bot.activeOrder.NextPhase==5) {
                        for(int i=0;i<hud->numSelectedChimps;i++) {
                            uint serial;int id=selection[2*i];
                            if(bot.orderSerials.TryGetValue(id,out serial)) {selectedIds.Add(serial);selectionCount++;}
                            FormRequire(bot.orderSerials.ContainsKey(id),"Native formation selected an unrelated unit.");
                        }
                    }
                    bot.AdvanceOrder(1000+tick,hud,selection);
                } else if(tick%20==0) {
                    var army=board.Army();
                    if(bot.RunFrontierFormation(1000+tick,army.Where(u=>u.Owner==1).ToList(),army.Where(u=>u.Owner==2).ToList(),board.Buildings(),bodies) && bot.activeOrder!=null)orders++;
                }
            });
            if(tick%10!=0)continue;
            var troops=board.Army();var own=troops.Where(u=>u.Owner==1).ToList();
            var pieces=own.Where(u=>line.ContainsKey(u.Serial)).ToList();
            var shots=bot.FormationShooters(own,board.Buildings());
            var enemy=troops.Where(u=>foeIds.Contains(u.Serial)).ToList();
            long previous=priorHealth;
            long health=enemy.Sum(u=>(long)u.Health);if(health<priorHealth)damageFrames++;priorHealth=health;minimum=Math.Min(minimum,health);
            if(health<previous && enemy.All(e=>pieces.All(p=>p.Distance(e.X,e.Y)>4))) {
                rangedDamageFrames++;
                foreach(var e in enemy)furthestRangedHit=Math.Max(furthestRangedHit,shots.Select(s=>Math.Sqrt(
                    (s.Unit.X-e.X)*(s.Unit.X-e.X)+(s.Unit.Y-e.Y)*(s.Unit.Y-e.Y))).DefaultIfEmpty(0).Min());
            }
            int arrived=pieces.Count(u=>bot.formationPosts.ContainsKey(u.Serial) && u.Distance(bot.formationPosts[u.Serial].X,bot.formationPosts[u.Serial].Y)<=1);
            observedLine=Math.Max(observedLine,arrived);
            int width=pieces.Count==0?0:pieces.Max(u=>u.Y)-pieces.Min(u=>u.Y);
            if(arrived==8)maxWidth=Math.Max(maxWidth,width);
            if(arrived==8 && pieces.All(u=>FormationCovered(u.X,u.Y,shots)))coveredFrames++;
            if(arrived==8 && enemy.Count>0 && shots.Count>=3) {
                double ax=shots.Average(s=>s.Unit.X),ay=shots.Average(s=>s.Unit.Y),ex=enemy.Average(e=>e.X)-ax,ey=enemy.Average(e=>e.Y)-ay;
                if(pieces.All(u=>(u.X-ax)*ex+(u.Y-ay)*ey>=0 && (u.X-ax)*ex+(u.Y-ay)*ey<ex*ex+ey*ey))betweenFrames++;
            }
            frames.Add(new{tick,arrived,width,enemyHealth=health,posts=bot.formationPosts.Select(p=>new{serial=p.Key,p.Value.X,p.Value.Y}).ToArray(),
                line=pieces.Select(u=>new{u.Id,u.Serial,u.X,u.Y,u.Health}).ToArray(),
                shooters=shots.Select(s=>new{s.Unit.Serial,s.Unit.X,s.Unit.Y,s.Unit.Elevation,s.Tower,s.Reach}).ToArray(),
                foes=enemy.Select(u=>new{u.Serial,u.X,u.Y,u.Health}).ToArray()});
        }
        var final=board.Army();
        FormRequire(selectedIds.IsSubsetOf(new HashSet<uint>(line.Keys)) && selectedIds.Count==8,"Native orders omitted line infantry or selected a protected duty.");
        FormRequire(observedLine==8 && orders>=8 && maxWidth>=10 && coveredFrames>0 && betweenFrames>0,"Native infantry did not physically form a covered line between shooters and enemies.");
        FormRequire(minimum<enemyStart && rangedDamageFrames>0,"No native damage was observed while the enemy was clear of the melee line.");
        FormRequire(furthestRangedHit>0 && furthestRangedHit<=(scenario=="tower"?47:23),"Native damage measurements exceeded the castle's established cover limits.");
        var finalSupports=bot.FormationShooters(final.Where(u=>u.Owner==1).ToList(),board.Buildings());
        FormRequire(final.Count(u=>supports.Contains(u.Serial))==4 && (scenario=="tower" ? finalSupports.Count(s=>s.Tower)==4 :
            final.Where(u=>supports.Contains(u.Serial)).All(u=>initial.Single(s=>s.Serial==u.Serial).Distance(u.X,u.Y)<=2)),"A supporting archer left its garrison duty.");
        FormRequire(final.Count(u=>bodies.Contains(u.Serial) && initial.Single(s=>s.Serial==u.Serial).Distance(u.X,u.Y)<=1)==4,"Formation pulled the inner bodyguard away.");
        var result=new{scenario,nativeBuild=GameBuild.NativeSha256,seed=713,ticks=2400,sampleEveryTicks=10,selectionCount,orders,
            selectedSerials=selectedIds.ToArray(),selectedUnitIds=initial.Where(u=>selectedIds.Contains(u.Serial)).Select(u=>u.Id).ToArray(),
            bodyguards=final.Where(u=>bodies.Contains(u.Serial)).Select(u=>new{u.Id,u.Serial,u.X,u.Y,u.Health}).ToArray(),
            observedLine,maxWidth,coveredFrames,betweenFrames,enemyStart,minimum,damageFrames,rangedDamageFrames,furthestRangedHit,frames};
        File.WriteAllText(Path.Combine(work,"formation-"+scenario+".json"),new JavaScriptSerializer().Serialize(result));
        Console.WriteLine("Native formation "+scenario+": selected "+selectedIds.Count+" line serials; observed "+observedLine+
            "/8 at posts; width "+maxWidth+" tiles; covered samples "+coveredFrames+"; enemy raw health "+enemyStart+" to "+minimum+
            "; damage samples "+damageFrames+", clear of melee "+rangedDamageFrames+" at up to "+furthestRangedHit.ToString("F1")+
            " tiles from nearest shooter; orders "+orders+"; bodyguards and shooters retained.");
    }
}

internal sealed unsafe class FormationFixture : NativeMapSession
{
    [MethodImpl(MethodImplOptions.NoInlining)] internal static void Write(string data,string work,string scenario)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var writer=new FormationFixture();var map=new E.LoadMapReturnData();E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);writer.Tick();
        writer.Stamp(60,350,430,1);writer.Stamp(60,480,400,2);
        if(scenario=="tower") {
            E.DLL_SetEditorPlayer(1);E.DLL_StartMapAction(113);E.DLL_MapAction(113,390,390,0,1,false,false,1);writer.Tick();
            Console.WriteLine("Editor towers: "+String.Join(";",new Battlefield().Buildings().Where(b=>TeamEnclosure.Tower(b.Type)).Select(b=>b.Id+":"+b.Type+"@"+b.X+","+b.Y)));
        }
        int mapper=(int)(scenario=="archer" ? Enums.eMappers.MAPPER_PEOPLE_ARCHERS : scenario=="bow" ? Enums.eMappers.MAPPER_PEOPLE_ARAB_BOW :
            Enums.eMappers.MAPPER_PEOPLE_XBOWMEN);
        for(int n=0;n<4;n++)writer.Stamp(mapper,(scenario=="tower"?389:391)+(n%2)*2,
            (scenario=="tower"?389:391)+(n/2)*2,1);
        for(int n=0;n<4;n++)writer.Stamp((int)Enums.eMappers.MAPPER_PEOPLE_PIKEMEN,350+n,404,1);
        for(int n=0;n<8;n++)writer.Stamp((int)Enums.eMappers.MAPPER_PEOPLE_PIKEMEN,400+(n%4),398+(n/4),1);
        int enemyX=scenario=="tower"?432:411;
        for(int n=0;n<4;n++)writer.Stamp((int)Enums.eMappers.MAPPER_PEOPLE_SWORDSMEN,enemyX,390+n,2);
        var army=new Battlefield().Army();
        Console.WriteLine("Formation fixture "+scenario+": "+String.Join(";",army.Select(u=>u.Owner+":"+u.Type+"@"+u.X+","+u.Y+" elevation "+u.Elevation)));
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"formation-"+scenario+".map"));
        fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Could not save formation fixture.");
    }
    private void Stamp(int mapper,int x,int y,int seat)
    {
        E.DLL_SetEditorPlayer(seat);E.DLL_StartMapAction(mapper);
        E.DLL_MapAction(mapper,x,y,0,seat,false,false,1);E.DLL_MapAction(mapper,x,y,0,seat,false,false,3);Tick();
    }
}
