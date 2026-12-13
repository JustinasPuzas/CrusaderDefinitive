using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

internal static class EnclosureSyncProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>
            Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"))) throw new IOException("Missing native engine directory.");
        Check(args[0],args[1]);
    }

    internal static void Require(bool condition,string message)
    {
        if(!condition) throw new Exception(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Check(string data,string folder)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(folder,"auto.sav"),folder);
        var home=new Building{Id=1,Owner=1,Type=40,X=300,Y=300};
        var ally=new Building{Id=2,Owner=2,Type=40,X=332,Y=309};
        var foe=new Building{Id=3,Owner=3,Type=40,X=500,Y=420};
        var group=new List<Building>{home,ally};
        var buildings=new List<Building>{home,ally,foe};
        var open=new E.LogicDebugInfo{path_connection_layer=1};
        var plan=TeamEnclosure.Outer(group,foe,buildings,(x,y)=>open,null,12);
        Require(plan!=null,"Open nearby keeps received no common enclosure.");
        var copy=TeamEnclosure.Import(plan.Export(),group.AsEnumerable().Reverse().ToList());
        Require(plan.Export()==copy.Export(),"The team blueprint did not round-trip exactly.");
        for(int seat=1;seat<=2;seat++)
            Require(plan.WorkFor(seat,new[]{1,2}).Select(s=>s.X+","+s.Y+","+s.Mapper)
                .SequenceEqual(copy.WorkFor(seat,new[]{1,2}).Select(s=>s.X+","+s.Y+","+s.Mapper)),
                "A teammate received different tower or stair work.");
        for(int x=270;x<=365;x++) for(int y=270;y<=345;y++)
            Require(plan.Reserved(x,y)==copy.Reserved(x,y),"A keep-to-gate road reservation was lost.");
        var tiles=new Dictionary<string,E.LogicDebugInfo>();
        Func<int,int,string> key=(x,y)=>x+","+y;
        Func<int,int,E.LogicDebugInfo> read=(x,y)=>tiles.ContainsKey(key(x,y))?tiles[key(x,y)]:open;
        Require(!copy.IsClosed(buildings,read),"A planned wall counted as a completed wall.");
        foreach(var site in copy.Sites.Where(s=>s.Mapper==25 && !s.TowerAccess))
            tiles[key(site.X,site.Y)]=new E.LogicDebugInfo{logic_layer=256,height_layer=98,default_height_layer=8,
                wall_owner_layer=(byte)(copy.WorkFor(1,new[]{1,2}).Contains(site)?0:1)};
        var gateSite=copy.Sites.First(s=>s.Mapper==144 || s.Mapper==145);
        var gate=new Building{Id=4,Owner=1,Type=45,X=gateSite.X,Y=gateSite.Y};
        buildings.Add(gate);
        Require(copy.IsClosed(buildings,read),"A physically closed allied curtain was rejected.");
        var other=copy.WorkFor(2,new[]{1,2}).First(s=>s.Mapper==25 && !s.TowerAccess);
        tiles.Remove(key(other.X,other.Y));
        Require(!copy.IsClosed(buildings,read),"A gap on the other helper's side counted as enclosed.");
        tiles[key(other.X,other.Y)]=new E.LogicDebugInfo{logic_layer=256,height_layer=98,default_height_layer=8,wall_owner_layer=2};
        Require(!copy.IsClosed(buildings,read),"An enemy wall counted as our enclosing wall.");
        tiles[key(other.X,other.Y)]=new E.LogicDebugInfo{logic_layer=0x200000,path_connection_layer=1};
        Require(!copy.IsClosed(buildings,read),"A ford counted as closed terrain.");
        tiles[key(other.X,other.Y)]=new E.LogicDebugInfo{logic_layer=0x100000};
        Require(copy.IsClosed(buildings,read),"Impassable water did not close the curtain.");
        gate.Owner=3;
        Require(!copy.IsClosed(buildings,read),"An enemy gate counted as our gate.");
        Captain.CheckPublishedEnclosure(folder,group,foe,buildings,plan,true);
#if HEADLESS_LOCKSTEP
        Captain.CheckPublishedEnclosure(folder,group,foe,buildings,plan,false);
#endif
        Console.WriteLine("Shared blueprint, tower assignments, roads, physical closure and peer adoption checks passed.");
    }
}

public sealed unsafe partial class Captain
{
    internal static void CheckPublishedEnclosure(string folder,List<Building> group,Building foe,
        List<Building> buildings,TeamEnclosure plan,bool publishFirst)
    {
        var captain=new Captain(2,"Observer",false,new[]{3},new[]{1});
        captain.frontierName="The Copper Rider";
        captain.frontierBuilders=new[]{1,2};
        captain.sharedDistance=64;
        captain.home=group.Single(k=>k.Owner==2);
        captain.councilFile=Path.Combine(folder,"team-"+publishFirst);
        string path=captain.FrontierWallPath(group);
        Publish(path,"0\n"+Guid.NewGuid().ToString("N")+"\n"+plan.Export());
        var adopted=captain.FrontierWallPlan(group,foe,buildings,null,12,0);
        EnclosureSyncProbe.Require(adopted.Export()==plan.Export(),"The follower recalculated the architect's plan.");
        captain.shared=adopted;
        captain.curtain=captain.CurtainWork().Select(LocalSite).ToList();
        var architect=new Captain(1,"Observer",false,new[]{3},new[]{2});
        architect.wallPlanPath=path;
        architect.wallPlanStage=1;
        architect.shared=plan;
        if(publishFirst) architect.PublishFrontierWall();
        captain.SyncFrontierWalls(1200,buildings);
        if(!publishFirst) architect.PublishFrontierWall();
#if HEADLESS_LOCKSTEP
        EnclosureSyncProbe.Require(captain.ringStage==0 && captain.previousPerimeters.Count==0,
            "A same-frame wall update reached the follower before the frame barrier.");
        architect.FlushFrontierWalls(1201);
        captain.SyncFrontierWalls(1260,buildings);
#endif
        EnclosureSyncProbe.Require(captain.ringStage==1 && captain.previousPerimeters.Count==1 &&
            captain.shared.Export()==plan.Export(),"The follower did not adopt a new team ring while saving the inner roads.");
        string before=captain.shared.Export();
        var blocked=captain.shared.Sites.First(s=>s.Mapper==25 && !s.TowerAccess);
        captain.BypassCurtain(blocked.X,blocked.Y,buildings);
#if HEADLESS_LOCKSTEP
        EnclosureSyncProbe.Require(!File.Exists(path+".request-2"),"A same-frame bypass request escaped.");
        captain.FlushFrontierWalls(1261);
#endif
        EnclosureSyncProbe.Require(captain.shared.Export()==before && File.Exists(path+".request-2"),
            "The follower privately changed the team's bypass route.");
    }
}
