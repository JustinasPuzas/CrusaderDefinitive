using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

internal static class FrontierGateApproachProbe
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
        Captain.CheckGateApproach();
        Console.WriteLine("Gate route, exposure, bounded detachment, arrival, drawbridge and capture checks passed.");
    }
}

public sealed unsafe partial class Captain
{
    private static void GateRequire(bool ok,string reason) {if(!ok)throw new Exception(reason);}
    private static Soldier GateUnit(int id,int owner,int type,int x,int y)
    {return new Soldier{Id=id,Serial=(uint)id,Owner=owner,Type=type,X=x,Y=y,Health=100,MaxHealth=100};}
    private static E.LogicDebugInfo GateGround(int x,int y) {return new E.LogicDebugInfo{path_connection_layer=1};}
    internal static void CheckGateApproach()
    {
        var bot=new Captain(1,"test",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=new Building{Id=1,Owner=1,Type=41,X=300,Y=300};
        bot.enemy=new Building{Id=2,Owner=2,Type=41,X=500,Y=300};
        bot.enemyLord=GateUnit(900,2,55,506,305);
        bot.gateTerrain=GateGround;
        var gate=new Building{Id=3,Owner=2,Type=45,X=500,Y=280};
        var bridge=new Building{Id=4,Owner=2,Type=49,X=501,Y=274};
        var tower=new Building{Id=5,Owner=2,Type=77,X=510,Y=330};
        var sites=new List<Building>{bot.home,bot.enemy,gate,bridge,tower};
        var forts=new List<Building>{gate,tower};
        var roof=GateUnit(800,2,61,513,333);
        GateRequire(bot.BatteryApproachRisk(513,370,forts,new List<Soldier>{roof})>
            bot.BatteryApproachRisk(503,220,forts,new List<Soldier>{roof}),"Occupied tower fire was ignored by battery exposure.");
        var army=Enumerable.Range(10,36).Select(i=>GateUnit(i,1,23,303,303)).ToList();
        army.AddRange(Enumerable.Range(100,12).Select(i=>GateUnit(i,1,73,305,303)));
        var post=new Building{Id=6,Owner=2,Type=8,X=505,Y=305};
        sites.Add(post);
        var industry=Enumerable.Range(10,6).Select(i=>new Building{Id=i,Owner=2,Type=5,X=550+i,Y=303}).ToList();
        sites.AddRange(industry);
        bot.SurveyAssassinOpening(100,army,sites);bot.SurveyAssassinOpening(1500,army,sites);
        GateRequire(!bot.assassinOpening,"An empty keep with a working hiring post drew assassin spending.");
        var forward=army.Concat(Enumerable.Range(300,12).Select(i=>GateUnit(i,1,25,495,301))).ToList();
        sites.RemoveAll(b=>industry.Take(4).Contains(b));
        bot.SurveyAssassinOpening(1600,forward,sites);
        bot.SurveyAssassinOpening(2900,forward,sites);
        GateRequire(bot.assassinOpening,"Sustained siege damage and a thin garrison did not open a gate opportunity.");
        var defenders=Enumerable.Range(400,5).Select(i=>GateUnit(i,2,27,501,305)).ToList();
        bot.SurveyAssassinOpening(3000,forward.Concat(defenders).ToList(),sites);
        GateRequire(!bot.assassinOpening,"Returning defenders failed to cancel the opening.");
        sites.Remove(post);
        bot.SurveyAssassinOpening(3100,army,sites);bot.SurveyAssassinOpening(4400,army,sites);
        GateRequire(bot.assassinOpening,"A persistently empty castle with no hiring site did not create an opening.");
        GateRequire(bot.RunGateApproach(1000,army,new List<Soldier>(),sites),"An eligible assassin company failed to plan an approach.");
        GateRequire(bot.orderName=="Gate approach" && bot.gateCompany.Count==12 && bot.gateCompany.Count<=army.Count/3,"Gate detachment exceeded its army share.");
        GateRequire(bot.gateCompany.All(id=>army.Any(u=>u.Serial==id && u.Type==73)),"Gate detachment commandeered defensive shooters.");
        GateRequire(bot.gateRoute.Count>=2 && bot.gateRoute.All(p=>GameWorld.ContainsCoordinate(p[0],p[1])),"Approach route was missing or outside the map.");
        bot.activeOrder=null;
        bot.RunGateApproach(1600,army,new List<Soldier>(),sites);
        GateRequire(bot.gateStage==1 && bot.gateWaypoint==0,"Issued movement was mistaken for actual arrival.");
        int tick=2000;
        while(bot.gateStage==1) {
            var destination=bot.gateRoute[bot.gateWaypoint];
            foreach(var soldier in army.Where(u=>bot.GateApproachReserved(u))) {soldier.X=destination[0];soldier.Y=destination[1];}
            bot.activeOrder=null;bot.RunGateApproach(tick,army,new List<Soldier>(),sites);tick+=600;
            GateRequire(tick<15000,"Approach failed to finish its verified waypoint sequence.");
        }
        GateRequire(bot.gateStage==2,"Outer arrival did not enter gate inspection.");
        bot.gateTerrain=(x,y)=>y>=273 && y<=277 && x>=501 && x<=505 ? new E.LogicDebugInfo{structure_layer=4,path_connection_layer=0}:GateGround(x,y);
        bot.activeOrder=null;bot.RunGateApproach(tick,army,new List<Soldier>(),sites);
        GateRequire(bot.activeOrder==null && bot.gateStage==2,"Assassins were ordered onto a raised drawbridge.");
        bot.gateTerrain=(x,y)=>y>=273 && y<=277 && x>=501 && x<=505 ? new E.LogicDebugInfo{structure_layer=4,path_connection_layer=1}:GateGround(x,y);
        bot.activeOrder=null;bot.RunGateApproach(tick+200,army,new List<Soldier>(),sites);
        GateRequire(bot.orderName=="Gate capture" && bot.gateStage==2,"An open bridge did not permit a gate capture attempt.");
        bot.activeOrder=null;bot.RunGateApproach(tick+1700,army,new List<Soldier>(),sites);
        GateRequire(bot.orderName!="Gate assault enemy lord","Uncaptured gate was treated as a safe lord passage.");
        gate.Owner=1;
        bot.activeOrder=null;bot.RunGateApproach(tick+3100,army,new List<Soldier>(),sites);
        GateRequire(bot.gateStage==3 && bot.orderName=="Gate assault enemy lord","Verified gate ownership failed to release the lord assault.");
        var incoming=Enumerable.Range(500,8).Select(i=>GateUnit(i,2,27,330,300)).ToList();
        bot.activeOrder=null;bot.RunGateApproach(tick+3200,army,incoming,sites);
        GateRequire(bot.gateStage==4 && bot.orderName=="Gate retreat","Pressure on home did not recall the gate detachment.");

        var blocked=new Captain(1,"test",false,new[]{2});blocked.frontierName="The Copper Rider";blocked.frontierBuilders=new[]{1};blocked.home=bot.home;blocked.enemy=bot.enemy;
        blocked.gateTerrain=(x,y)=>x>=380 && x<=420 ? new E.LogicDebugInfo():GateGround(x,y);
        GateRequire(blocked.FindGateRoute(303,303,503,260,forts,new List<Soldier>(),sites)==null,"Path survey crossed a continuous impassable barrier.");
        blocked.peaceActive=true;
        GateRequire(!blocked.RunGateApproach(1000,army,new List<Soldier>(),sites),"Gate operation started during peace.");
    }
}
