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
        Captain.CheckPhase3UnionSync(folder);
        Console.WriteLine("Shared blueprint, tower assignments, roads, physical closure, Phase 3 union sync and peer adoption checks passed.");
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

    internal static void CheckPhase3UnionSync(string folder)
    {
        var keepA = new Building { Id = 11, Owner = 1, Type = 41, X = 260, Y = 260 };
        var keepB = new Building { Id = 12, Owner = 2, Type = 41, X = 306, Y = 260 };
        var foeC = new Building { Id = 13, Owner = 3, Type = 41, X = 540, Y = 260 };
        var group = new List<Building> { keepA, keepB };
        var buildings = new List<Building> { keepA, keepB, foeC };
        var open = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
        };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Action<int, int, int> paintKeep = (id, kx, ky) => {
            for (int dx = 0; dx < 8; dx++)
                for (int dy = 0; dy < 8; dy++)
                    tiles[(kx + dx) * GameWorld.NativeWidth + (ky + dy)] = new E.LogicDebugInfo {
                        structure_layer = id, path_connection_layer = 1, path_linkage_layer = 255,
                        height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
                    };
        };
        paintKeep(keepA.Id, keepA.X, keepA.Y);
        paintKeep(keepB.Id, keepB.X, keepB.Y);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(x * GameWorld.NativeWidth + y, out t) ? t : open;
        };

        var r1A = TeamEnclosure.PlanRing1(new List<Building> { keepA }, foeC, buildings, read, 800);
        var r1B = TeamEnclosure.PlanRing1(new List<Building> { keepB }, foeC, buildings, read, 800);
        EnclosureSyncProbe.Require(r1A != null && r1B != null, "Phase 3 sync probe failed to plan per-keep Ring 1.");
        var scratch = new CastlePlanScratch();
        var r2Union = TeamEnclosure.PlanAlliedUnionRing2(group, foeC, buildings, read, new[] { r1A, r1B }, scratch, 800);
        EnclosureSyncProbe.Require(r2Union != null && r2Union.IsAlliedUnion && r2Union.HasDivider &&
            r2Union.PlanStage == 2 && r2Union.UnionGroup == "union-1-2" && r2Union.DividerTag == "div-s2-1-2",
            "Phase 3 sync probe expected fused Ring 2 union with stage=2, unionGroup, and dividerTag (null=" +
            (r2Union == null) + (r2Union == null ? "" : ", stage=" + r2Union.PlanStage + ", ug=" + r2Union.UnionGroup + ", dt=" + r2Union.DividerTag) + ").");
        var r3Union = TeamEnclosure.PlanAlliedUnionRing3(group, foeC, buildings, read, new[] { r1A, r1B }, r2Union, scratch, 800);
        EnclosureSyncProbe.Require(r3Union != null && r3Union.IsAlliedUnion && r3Union.HasDivider &&
            r3Union.PlanStage == 3 && r3Union.UnionGroup == "union-1-2" && r3Union.DividerTag == "div-s3-1-2",
            "Phase 3 sync probe expected fused Ring 3 union with stage=3, unionGroup, and dividerTag.");

        // 1. Verify Export/Import v3 exact round-trip including stage 1..3, unionGroup, dividerTag,
        //    DividerSite, AssignedOwner, and missing mappers 26, 105, 114, 146, 147.
        var roundTripR3 = TeamEnclosure.Import(r3Union.Export(), group.AsEnumerable().Reverse().ToList());
        EnclosureSyncProbe.Require(roundTripR3.Export() == r3Union.Export(),
            "Phase 3 union Ring 3 did not round-trip bit-for-bit through Export/Import v3.");
        EnclosureSyncProbe.Require(roundTripR3.PlanStage == 3 && roundTripR3.UnionGroup == "union-1-2" &&
            roundTripR3.DividerTag == "div-s3-1-2" && roundTripR3.HasDivider,
            "Phase 3 Import v3 lost PlanStage, UnionGroup, DividerTag, or DividerSite metadata.");
        for (int seat = 1; seat <= 2; seat++)
            EnclosureSyncProbe.Require(
                r3Union.WorkFor(seat, new[] { 1, 2 }).Select(s => s.X + "," + s.Y + "," + s.Mapper + "," + s.DividerSite)
                    .SequenceEqual(roundTripR3.WorkFor(seat, new[] { 1, 2 }).Select(s => s.X + "," + s.Y + "," + s.Mapper + "," + s.DividerSite)),
                "Phase 3 WorkFor diverged across Import v3 for seat " + seat);

        // Verify all newly allowed mappers {26, 105, 114, 146, 147} round-trip cleanly
        var mapperProbe = TeamEnclosure.Import(r2Union.Export(), group);
        mapperProbe.Sites.Add(new TeamEnclosure.Site { X = keepA.X + 18, Y = keepA.Y, Mapper = 26 });
        mapperProbe.Sites.Add(new TeamEnclosure.Site { X = keepA.X + 19, Y = keepA.Y, Mapper = 105 });
        mapperProbe.Sites.Add(new TeamEnclosure.Site { X = keepA.X + 20, Y = keepA.Y, Mapper = 114 });
        mapperProbe.Sites.Add(new TeamEnclosure.Site { X = keepA.X + 21, Y = keepA.Y, Mapper = 146, DividerSite = true, AssignedOwner = 1 });
        mapperProbe.Sites.Add(new TeamEnclosure.Site { X = keepA.X + 22, Y = keepA.Y, Mapper = 147, DividerSite = true, AssignedOwner = 2 });
        var mapperRt = TeamEnclosure.Import(mapperProbe.Export(), group);
        foreach (int m in new[] { 26, 105, 114, 146, 147 })
            EnclosureSyncProbe.Require(mapperRt.Sites.Any(s => s.Mapper == m), "Import v3 lost allowed mapper " + m);

        // 2. Verify FrontierWallPath + PublishFrontierWall + SyncFrontierWalls across stages 1 -> 2 -> 3
        var architect = new Captain(1, "Observer", false, new[] { 3 }, new[] { 2 });
        architect.frontierName = "The Salt Widow";
        architect.frontierBuilders = new[] { 1, 2 };
        architect.sharedDistance = TeamEnclosure.AlliedUnionMaxKeepDistance;
        architect.home = keepA;
        architect.councilFile = Path.Combine(folder, "p3-union-team");

        var follower = new Captain(2, "Observer", false, new[] { 3 }, new[] { 1 });
        follower.frontierName = "The Copper Rider";
        follower.frontierBuilders = new[] { 1, 2 };
        follower.sharedDistance = TeamEnclosure.AlliedUnionMaxKeepDistance;
        follower.home = keepB;
        follower.councilFile = architect.councilFile;
        follower.shared = r1B;
        follower.ringStage = 1;
        follower.curtain = follower.CurtainWork().Select(LocalSite).ToList();

        string canonicalPath = architect.FrontierWallPath(group);
        string stage2Path = architect.FrontierWallPath(group, 2, r2Union.UnionGroup, r2Union.DividerTag);
        string stage3Path = architect.FrontierWallPath(group, 3, r3Union.UnionGroup, r3Union.DividerTag);
        EnclosureSyncProbe.Require(stage2Path.Contains(".s2.union-1-2.div-s2-1-2") && stage3Path.Contains(".s3.union-1-2.div-s3-1-2"),
            "FrontierWallPath must encode stage, unionGroup, and dividerTag deterministically.");

        // Stage 2 publish & follower adoption
        architect.wallPlanPath = canonicalPath;
        architect.wallPlanStage = 2;
        architect.shared = r2Union;
        architect.PublishFrontierWall();
#if HEADLESS_LOCKSTEP
        follower.SyncFrontierWalls(2400, buildings);
        EnclosureSyncProbe.Require(follower.ringStage == 1, "Lockstep stage 2 union leaked before frame barrier.");
        architect.FlushFrontierWalls(2401);
        follower.SyncFrontierWalls(2460, buildings);
#else
        follower.SyncFrontierWalls(2400, buildings);
#endif
        EnclosureSyncProbe.Require(File.Exists(stage2Path), "PublishFrontierWall did not mirror stage-2 union path.");
        EnclosureSyncProbe.Require(follower.ringStage == 2 && follower.previousPerimeters.Count == 1 &&
            follower.wallUnionGroup == "union-1-2" && follower.wallDividerTag == "div-s2-1-2" &&
            follower.shared.Export() == r2Union.Export(),
            "Follower failed to adopt Stage 2 allied union with unionGroup/dividerTag.");

        // Stage 3 publish & follower adoption
        architect.wallPlanStage = 3;
        architect.shared = r3Union;
        architect.PublishFrontierWall();
#if HEADLESS_LOCKSTEP
        follower.SyncFrontierWalls(3600, buildings);
        EnclosureSyncProbe.Require(follower.ringStage == 2, "Lockstep stage 3 union leaked before frame barrier.");
        architect.FlushFrontierWalls(3601);
        follower.SyncFrontierWalls(3660, buildings);
#else
        follower.SyncFrontierWalls(3600, buildings);
#endif
        EnclosureSyncProbe.Require(File.Exists(stage3Path), "PublishFrontierWall did not mirror stage-3 union path.");
        EnclosureSyncProbe.Require(follower.ringStage == 3 && follower.previousPerimeters.Count == 2 &&
            follower.wallUnionGroup == "union-1-2" && follower.wallDividerTag == "div-s3-1-2" &&
            follower.shared.Export() == r3Union.Export(),
            "Follower failed to adopt Stage 3 allied union with unionGroup/dividerTag.");

        // Tampered unionGroup in envelope MUST be rejected cleanly!
        string badPath = Path.Combine(folder, "p3-tampered-union");
        Publish(badPath, "3\n" + Guid.NewGuid().ToString("N") + "\nunion-1-4\ndiv-s3-1-2\n" + r3Union.Export());
        bool rejected = false;
        try
        {
            int st; string rev, ug, dt; TeamEnclosure badPlan;
            follower.ReadFrontierWall(badPath, group, out st, out rev, out ug, out dt, out badPlan);
        }
        catch (InvalidDataException) { rejected = true; }
        EnclosureSyncProbe.Require(rejected, "ReadFrontierWall failed to reject mismatched unionGroup.");
    }
}
