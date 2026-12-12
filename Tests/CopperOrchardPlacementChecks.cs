using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using E = EngineInterface;

internal static class CopperOrchardPlacementChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0],new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: 10x10 oasis suitability, farm/obstacle guards, dry route, timeout rotation, readback, inn 5x5/wood gate, bread buffer and equipment food floor.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckCopperOrchardPlacement(); }
}

public sealed unsafe partial class Captain
{
    internal static void CheckCopperOrchardPlacement()
    {
        var firstCliff=new E.LogicDebugInfo { town_oasis=6, logic_layer=32896, height_layer=8, default_height_layer=8 };
        var secondCliff=new E.LogicDebugInfo { town_oasis=3, logic_layer=128, height_layer=130, default_height_layer=130 };
        var fertile=new E.LogicDebugInfo { town_oasis=25, height_layer=8, default_height_layer=8,
            path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000, logic2_layer=0x80 };
        var lush=fertile;
        lush.logic2_layer=0x10;
        var grassEdge=fertile;
        grassEdge.logic2_layer=0x01;
        var sand=fertile;
        sand.logic2_layer=0x00;
        var stand=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> terrain=(x,y)=>{
            E.LogicDebugInfo cell;
            if(stand.TryGetValue(OrchardCell(x,y),out cell))return cell;
            if(x==607 && y==451)return firstCliff;
            if(x==611 && y==453)return secondCliff;
            return fertile;
        };
        Func<int,int,bool> unreserved=(x,y)=>false;
        CheckOrchard(!OrchardFootprintClear(607,451,terrain,unreserved),"reject native 911 cursor");
        CheckOrchard(!OrchardFootprintClear(611,453,terrain,unreserved),"reject native 5111 cursor");
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept funded orchard geometry");
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,(x,y)=>x==592 && y==434),"honor reservation at actual origin");
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,(x,y)=>x==601 && y==443),"honor reservation at southeast 10x10 corner");
        CheckOrchard(!OrchardFootprintClear(4,4,terrain,unreserved),"reject a footprint outside the map");

        // Native 10x10 plot fertility & obstacle laws proven by multi-map paid clicks:
        // (1) Every tile in [x-5..x+4, y-5..y+4] must have logic2 in {0x01, 0x10, 0x80} (zero bare sand/rock).
        stand[OrchardCell(601,443)]=sand;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject a single bare-sand tile in the 10x10 plot");
        var gravel=fertile;
        gravel.logic2_layer=0x08;
        stand[OrchardCell(601,443)]=gravel;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject non-grass logic2 tile in the 10x10 plot");
        stand.Clear();

        // (2) At least 50 of the 100 tiles in the 10x10 must be true oasis grass (0x10 or 0x80).
        for(int dx=0;dx<10;dx++)for(int dy=0;dy<10;dy++)
            stand[OrchardCell(592+dx,434+dy)]=(dx*10+dy)<50 ? grassEdge : lush;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept exact 50-oasis / 50-grass-edge 10x10 boundary");
        stand[OrchardCell(592+5,434+0)]=grassEdge; // now 49 oasis / 51 grass-edge
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject 49-oasis / 51-grass-edge 10x10 plot");
        stand.Clear();

        // (3) Reject existing farm-plot flag (0x0004), marsh/water (0x20000000), slope (0x0008), and height mismatch.
        var existingFarm=fertile;
        existingFarm.logic_layer=0x8004;
        stand[OrchardCell(598,440)]=existingFarm;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject overlap with an existing farm plot");
        var shallowWater=fertile;
        shallowWater.logic_layer=0x20008000;
        stand[OrchardCell(598,440)]=shallowWater;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject shallow water or marsh inside the 10x10 plot");
        var raised=fertile;
        raised.height_layer=16;
        raised.default_height_layer=16;
        stand[OrchardCell(598,440)]=raised;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject uneven ground inside the 10x10 plot");
        stand.Clear();

        // Flat elevated plateau (all 100 cells at height 130) is natively accepted.
        var plateau=fertile;
        plateau.height_layer=130;
        plateau.default_height_layer=130;
        for(int dx=0;dx<10;dx++)for(int dy=0;dy<10;dy++)stand[OrchardCell(592+dx,434+dy)]=plateau;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept flat elevated oasis plateau");
        stand.Clear();

        // (4) Native orchard placement clears trees/shrubs (0x1000/0x2000) across the 10x10, including the shed,
        // while reservations, occupancy, and unlinked ground still block placement.
        var marked=fertile;
        marked.town_oasis=19;
        marked.logic_layer=0x9000;
        stand[OrchardCell(592,435)]=marked;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept the paid edge with a flag alone");
        marked.organism_layer=2993;
        stand[OrchardCell(592,435)]=marked;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"admit a clear tree-marked edge tile to native placement");
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,(x,y)=>x==592 && y==435),"a tree tile cannot bypass a reservation");
        var occupied=marked;
        occupied.occupancy_layer=1;
        stand[OrchardCell(592,435)]=occupied;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"a tree tile cannot bypass occupancy");
        var unlinked=marked;
        unlinked.path_linkage_layer=0;
        stand[OrchardCell(592,435)]=unlinked;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"a tree tile still requires dry linked ground");
        stand[OrchardCell(592,435)]=marked;
        stand[OrchardCell(593,435)]=marked;
        stand[OrchardCell(594,435)]=marked;
        var shrub=fertile;
        shrub.logic_layer=0xb000;
        stand[OrchardCell(598,439)]=shrub;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"admit natively cleared trees and shrubs across the 10x10 plot");
        CheckOrchard(!OrchardGround(marked),"keep the dry route tree guard");
        stand.Clear();
        var exits=new HashSet<int>(OrchardExits(597,439,terrain));
        CheckOrchard(exits.Count==12 && exits.Contains(OrchardCell(595,435)) && !exits.Contains(OrchardCell(597,439)),
            "use the perimeter of the occupied footprint");

        var granary=new Building { Id=191, X=30, Y=50 };
        var routes=new Dictionary<int,E.LogicDebugInfo>();
        routes[OrchardCell(30,50)]=new E.LogicDebugInfo { structure_layer=191 };
        for(int y=40;y<=50;y++)routes[OrchardCell(31,y)]=fertile;
        for(int x=31;x<=38;x++)routes[OrchardCell(x,40)]=fertile;
        for(int y=40;y<=51;y++)routes[OrchardCell(38,y)]=fertile;
        int near=OrchardCell(34,51), far=OrchardCell(38,51);
        routes[near]=fertile;
        var candidates=new Dictionary<int,int> { {near,17}, {far,18} };
        Func<int,int,E.LogicDebugInfo> read=(x,y)=>{
            E.LogicDebugInfo tile;
            return routes.TryGetValue(OrchardCell(x,y),out tile) ? tile : new E.LogicDebugInfo();
        };
        var stores=new List<Building>{granary};
        var timeouts=new Dictionary<int,int>();
        int distance;
        CheckOrchard(FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)==18 && distance==28,
            "follow the dry detour to the reachable alternative");
        CheckOrchard(FindLinkedOrchard(30,50,9,stores,candidates,timeouts,read,out distance)<0,"honor the route bound");
        var oneWay=fertile;
        oneWay.path_linkage_layer=4;
        routes[OrchardCell(37,40)]=oneWay;
        CheckOrchard(FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)<0,"require reciprocal links");

        // Replay the native rejection order on a synthetic linked strip. The
        // furthest candidate uses the cursor from the paid native control.
        int[] cursors={OrchardCell(622,392),OrchardCell(617,387),OrchardCell(622,393),
            OrchardCell(621,392),OrchardCell(597,439)};
        int[] nativeTimeouts={451,611,841,1231};
        candidates.Clear();
        for(int i=0;i<cursors.Length;i++)candidates[OrchardCell(31,49-i)]=cursors[i];
        for(int i=0;i<nativeTimeouts.Length;i++) {
            CheckOrchard(FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)==cursors[i],
                "follow the native order until the first repeat");
            timeouts[cursors[i]]=nativeTimeouts[i];
        }
        var retry=new Crusader.Game.EstateRetry();
        foreach(int timeout in nativeTimeouts)retry.Fail(timeout);
        CheckOrchard(retry.Next==1831 && FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)==cursors[4],
            "continue to the paid control cursor at the first historical repeat");
        retry.Fail(1911);
        CheckOrchard(retry.Next==3111 && FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)==cursors[4],
            "keep untried sites ahead when the estate retry reaches its cap");
        int sharedExit=OrchardCell(31,49);
        AddOrchardExit(candidates,sharedExit,cursors[4],timeouts,terrain);
        CheckOrchard(candidates[sharedExit]==cursors[4],"a timed-out cursor cannot hide an untried shared exit");
        candidates[sharedExit]=cursors[0];
        timeouts[cursors[4]]=1911;
        CheckOrchard(FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)==cursors[0],
            "retry the oldest cursor after exhausting eligible alternatives");
        timeouts[cursors[0]]=3191;
        CheckOrchard(FindLinkedOrchard(30,50,12,stores,candidates,timeouts,read,out distance)==cursors[1],
            "rotate again when the oldest candidate times out at the cap");

        var request=new SettlementRequest {
            CopperOrchard=true, RawStatus=-1, X=597, Y=439, Existing=new HashSet<uint>{5}
        };
        CheckOrchard(request.Matches(new Building { Type=32, X=592, Y=434, Serial=7332642 },32),"match paid offset after raw -1");
        CheckOrchard(!request.Matches(new Building { Type=32, X=592, Y=434, Serial=5 },32),"ignore an old serial");
        CheckOrchard(!request.Matches(new Building { Type=32, X=596, Y=438, Serial=6 },32),"ignore an unrelated nearby orchard");
        request.CopperOrchard=false;
        CheckOrchard(request.Matches(new Building { Type=32, X=596, Y=438, Serial=6 },32),"retain the usual readback for other lords");

        CheckOrchard(FrontierEquipmentFoodFloor("The Copper Rider",true,80,32)==80,
            "defer the baseline's early equipment purchase with 41 food");
        CheckOrchard(FrontierEquipmentFoodFloor("The Copper Rider",true,80,95)==95,
            "cover the town population before peaceful equipment imports");
        CheckOrchard(FrontierEquipmentFoodFloor("The Copper Rider",false,80,32)==35 &&
            FrontierEquipmentFoodFloor("Bellfounder",true,80,32)==35,
            "retain the regular equipment food floor after peace and for other lords");
        CheckOrchard(FrontierBreadBudget("The Copper Rider",19,47)==40 &&
            FrontierBreadBudget("The Copper Rider",44,47)==200 &&
            FrontierBreadBudget("The Copper Rider",51,47)==200 &&
            FrontierBreadBudget("The Copper Rider",52,47)==2200,
            "keep Copper bread purchases funding a buffer above population for stalled-route service");
        CheckOrchard(FrontierBreadBudget("Bellfounder",44,47)==2200,
            "retain the regular 40-food bread threshold for other lords");

        // Copper opening inn placement: 5x5 flat clear linked ground and 20-wood affordability.
        var innGround=new E.LogicDebugInfo { height_layer=8, default_height_layer=8,
            path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000 };
        var innBlocked=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> innRead=(x,y)=>{
            E.LogicDebugInfo c;
            return innBlocked.TryGetValue(OrchardCell(x,y),out c) ? c : innGround;
        };
        CheckOrchard(InnFootprintClear(650,440,innRead,unreserved),"accept flat clear 5x5 inn footprint");
        CheckOrchard(!InnFootprintClear(650,440,innRead,(x,y)=>x==652 && y==442),"honor reservation inside 5x5 inn footprint");
        var innWall=innGround; innWall.structure_layer=3;
        innBlocked[OrchardCell(648,438)]=innWall;
        CheckOrchard(!InnFootprintClear(650,440,innRead,unreserved),"reject occupied tile inside 5x5 inn footprint");
        innBlocked.Clear();
        var innSlope=innGround; innSlope.height_layer=16; innSlope.default_height_layer=16;
        innBlocked[OrchardCell(652,440)]=innSlope;
        CheckOrchard(!InnFootprintClear(650,440,innRead,unreserved),"reject uneven ground inside 5x5 inn footprint");
        innBlocked.Clear();
        CheckOrchard(!InnResourcesReady(true,30,300,19) && InnResourcesReady(true,30,300,20),
            "require 20 wood before requesting the first inn");
        CheckOrchard(!InnResourcesReady(true,21,300,20) && !InnResourcesReady(true,30,249,20),
            "keep first-inn population and gold floors");
        CheckOrchard(!InnResourcesReady(false,54,600,20) && InnResourcesReady(false,55,600,20),
            "keep second-inn population, gold and 20-wood floors");
        var innRequest=new SettlementRequest {
            CopperInn=true, RawStatus=-1, X=648, Y=445, Existing=new HashSet<uint>{12}
        };
        CheckOrchard(innRequest.Matches(new Building { Type=22, X=646, Y=443, Serial=7338907 },22),"match paid inn offset after raw -1");
        CheckOrchard(!innRequest.Matches(new Building { Type=22, X=646, Y=443, Serial=12 },22),"ignore an existing inn serial");
        CheckOrchard(!innRequest.Matches(new Building { Type=22, X=648, Y=445, Serial=99 },22),"ignore an unshifted inn coordinate");
    }

    private static void CheckOrchard(bool passed,string context)
    {
        if(!passed)throw new InvalidOperationException(context);
    }
}
