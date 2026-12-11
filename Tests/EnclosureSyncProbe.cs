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
        var plan=TeamEnclosure.Outer(group,foe,buildings,(x,y)=>open,null,22,true);
        Require(plan!=null,"Open nearby keeps received no common enclosure.");
        Require(plan.Sites.Any(p=>p.Mapper==110 && !p.KeepPost) && plan.Sites.Any(p=>p.Mapper==113),
            "The shared perimeter must offer both lookout and artillery sites on open land.");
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
        CheckWorkerGates(home,ally,foe,open);
        Captain.CheckPublishedEnclosure(folder,group,foe,buildings,plan);
        Console.WriteLine("Shared blueprint, tower assignments, roads, physical closure and peer adoption checks passed.");
    }

    private static void CheckWorkerGates(Building home,Building ally,Building foe,E.LogicDebugInfo open)
    {
        var group=new List<Building>{home,ally};
        var workplaces=new List<Building>{home,ally,foe,
            new Building{Id=10,Owner=1,Type=5,X=250,Y=300},
            new Building{Id=11,Owner=2,Type=20,X=390,Y=309},
            new Building{Id=12,Owner=1,Type=30,X=300,Y=250},
            new Building{Id=13,Owner=2,Type=32,X=332,Y=380}};
        var legacy=TeamEnclosure.Outer(group,foe,workplaces,(x,y)=>open,null,22,true);
        Require(legacy.Sites.Count(p=>p.Mapper==144 || p.Mapper==145)==1,"Legacy callers unexpectedly received extra gates.");
        var plan=TeamEnclosure.Outer(group,foe,workplaces,(x,y)=>open,null,22,true,true);
        var gates=plan.Sites.Where(p=>p.Mapper==144 || p.Mapper==145).ToList();
        Console.WriteLine("Worker gates "+String.Join("; ",gates.Select(g=>g.X+","+g.Y+" mapper "+g.Mapper)));
        Require(gates.Count==4,"Four reachable workplace directions failed to receive four gates.");
        Require(plan.Sites.Any(p=>p.Mapper==110) && plan.Sites.Any(p=>p.Mapper==113),"Extra gates displaced all firing posts.");
        Require(gates.All(g=>plan.Reserved(g.X,g.Y)),"A worker gate lost its road reservation.");
        foreach(var exit in gates) {
            int dx,dy;plan.GateDirection(exit,out dx,out dy);
            Require(Math.Abs(dx)+Math.Abs(dy)==1 && plan.Reserved(exit.X+8*dx,exit.Y+8*dy),
                "A gate lost its dry outward approach.");
        }
        Require(plan.Export()==TeamEnclosure.Import(plan.Export(),group).Export(),"Multiple gates changed during peer adoption.");
        var early=TeamEnclosure.Outer(group,foe,new List<Building>{home,ally,foe},(x,y)=>open,null,22,true,true);
        Require(early.Sites.Count(p=>p.Mapper==144 || p.Mapper==145)>=2,"The initial survey has no alternative exit.");
        Require(early.WithWorkerGates(foe,workplaces,(x,y)=>open).Sites.Count(p=>p.Mapper==144 || p.Mapper==145)==4,
            "The reserved ring could not refresh routes when workplaces appeared.");

        var physical=new Dictionary<int,E.LogicDebugInfo>();
        foreach(var wall in plan.Sites.Where(p=>p.Mapper==25 && !p.TowerAccess))
            physical[wall.X*800+wall.Y]=new E.LogicDebugInfo{logic_layer=256,height_layer=98,default_height_layer=8,wall_owner_layer=0};
        int id=100;
        foreach(var site in gates) {
            var building=new Building{Id=id++,Owner=1,Type=site.Mapper==145?46:45,X=site.X,Y=site.Y};
            workplaces.Add(building);
            for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++)
                physical[(site.X+dx)*800+site.Y+dy]=new E.LogicDebugInfo{structure_layer=building.Id,path_connection_layer=1};
        }
        Func<int,int,E.LogicDebugInfo> read=(x,y)=>physical.ContainsKey(x*800+y)?physical[x*800+y]:open;
        Require(plan.IsClosed(workplaces,read),"Four paid gate footprints failed physical enclosure validation.");
        var outer=TeamEnclosure.Outer(group,foe,workplaces,read,plan,35,true,true);
        Require(outer!=null && outer.Sites.Count(p=>p.Mapper==144 || p.Mapper==145)>=2,
            "The next ring failed to retain multiple routes through standing inner gates.");
        Func<int,int,E.LogicDebugInfo> blocked=(x,y)=>{
            var tile=read(x,y);
            if(tile.structure_layer>=100 && tile.structure_layer<id)tile.path_connection_layer=0;
            return tile;
        };
        Require(TeamEnclosure.Outer(group,foe,workplaces,blocked,plan,35,true,true)==null,
            "Reaching the outside of a blocked inner gate counted as reaching its keep.");
        var peninsula=new List<Building>{home,foe};
        var water=new E.LogicDebugInfo{logic_layer=0x100000};
        var constrained=TeamEnclosure.Outer(new List<Building>{home},foe,peninsula,
            (x,y)=>x<=278 || x>=322 || y<=278?water:open,null,22,false,true);
        Require(constrained!=null && constrained.Sites.Count(p=>p.Mapper==144 || p.Mapper==145)==1,
            "A single viable land side produced unusable water gates.");
        Console.WriteLine("Worker gates serve four directions, refresh early surveys, preserve inner access and accept a single viable land exit.");
    }
}

public sealed unsafe partial class Captain
{
    internal static void CheckPublishedEnclosure(string folder,List<Building> group,Building foe,
        List<Building> buildings,TeamEnclosure plan)
    {
        var captain=new Captain(2,"Observer",false,new[]{3},new[]{1});
        captain.frontierName="The Copper Rider";
        captain.frontierBuilders=new[]{1,2};
        captain.sharedDistance=64;
        captain.home=group.Single(k=>k.Owner==2);
        captain.councilFile=Path.Combine(folder,"team");
        string path=captain.FrontierWallPath(group);
        Publish(path,"0\n"+Guid.NewGuid().ToString("N")+"\n"+plan.Export());
        var adopted=captain.FrontierWallPlan(group,foe,buildings,null,12,0);
        EnclosureSyncProbe.Require(adopted.Export()==plan.Export(),"The follower recalculated the architect's plan.");
        captain.shared=adopted;
        captain.curtain=captain.CurtainWork().Select(LocalSite).ToList();
        Publish(path,"1\n"+Guid.NewGuid().ToString("N")+"\n"+plan.Export());
        captain.SyncFrontierWalls(60,buildings);
        EnclosureSyncProbe.Require(captain.ringStage==1 && captain.previousPerimeters.Count==1 &&
            captain.shared.Export()==plan.Export(),"The follower did not adopt a new team ring while saving the inner roads.");
        string before=captain.shared.Export();
        var blocked=captain.shared.Sites.First(s=>s.Mapper==25 && !s.TowerAccess);
        captain.BypassCurtain(blocked.X,blocked.Y,buildings);
        EnclosureSyncProbe.Require(captain.shared.Export()==before && File.Exists(path+".request-2"),
            "The follower privately changed the team's bypass route.");
    }
}
