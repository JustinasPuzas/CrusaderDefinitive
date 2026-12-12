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
        Console.WriteLine("PASS: 10x10 exact terrain/oasis suitability, worker-linked/gatehouse/detour routing, timeout rotation, readback, inn 5x5/20-wood gate, pop-scaled bread/service recovery and equipment food floor.");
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
        // (1) Every tile in [x-5..x+4, y-5..y+4] must have exact logic2 in {0x01, 0x10, 0x80}
        //     (reject bare sand, gravel, and combined bit flags such as 0x11, 0x81, 0x90, 0x91).
        stand[OrchardCell(601,443)]=sand;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject a single bare-sand tile in the 10x10 plot");
        var gravel=fertile;
        gravel.logic2_layer=0x08;
        stand[OrchardCell(601,443)]=gravel;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject non-grass logic2 tile in the 10x10 plot");
        foreach(int combined in new[]{0x11, 0x81, 0x90, 0x91}) {
            var mixed=fertile;
            mixed.logic2_layer=combined;
            stand[OrchardCell(601,443)]=mixed;
            CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject combined logic2 flag 0x"+combined.ToString("X2"));
        }
        stand.Clear();

        // (1b) Cursor requires town_oasis > 0 (all-zero sites fail natively), while an individual
        //      0x01 grass-edge cell with town_oasis == 0 is natively accepted (5/5 mixed paid clicks).
        var zeroOasisEdge=grassEdge;
        zeroOasisEdge.town_oasis=0;
        stand[OrchardCell(601,443)]=zeroOasisEdge;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept clear 0x01 grass-edge tile with town_oasis == 0 when cursor has town_oasis > 0");
        stand.Clear();
        var zeroOasisCursor=fertile;
        zeroOasisCursor.town_oasis=0;
        stand[OrchardCell(597,439)]=zeroOasisCursor;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject cursor with town_oasis == 0");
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

        var keep=new Building { Id=3, Owner=1, Type=41, X=26, Y=46 };
        var keepDoor=new Building { Id=5, Owner=1, Type=73, X=29, Y=50 };
        var granary=new Building { Id=191, Owner=1, Type=19, X=30, Y=50 };
        var routes=new Dictionary<int,E.LogicDebugInfo>();
        routes[OrchardCell(29,49)]=new E.LogicDebugInfo { structure_layer=3, path_connection_layer=1, path_linkage_layer=0, height_layer=220, default_height_layer=8 };
        routes[OrchardCell(29,50)]=new E.LogicDebugInfo { structure_layer=5, path_connection_layer=1, path_linkage_layer=255, height_layer=8, default_height_layer=8 };
        routes[OrchardCell(29,51)]=fertile;
        routes[OrchardCell(30,51)]=fertile;
        routes[OrchardCell(31,51)]=fertile;
        routes[OrchardCell(30,50)]=new E.LogicDebugInfo { structure_layer=191, path_connection_layer=1, path_linkage_layer=0, height_layer=8, default_height_layer=8 };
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
        var routeWorld=new List<Building>{keep,keepDoor,granary};
        var noClosed=new int[0];
        var timeouts=new Dictionary<int,int>();
        int distance;
        CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)==18 && distance==28,
            "follow the dry detour to the reachable alternative");
        CheckOrchard(FindLinkedOrchard(keep,11,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)<0,"honor the route bound");
        var oneWay=fertile;
        oneWay.path_linkage_layer=4;
        routes[OrchardCell(37,40)]=oneWay;
        CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)<0,"require reciprocal links");

        // Detached granary rim (not connected to keep worker ingress): even if an open tile
        // sits directly north of the granary and links to an orchard exit, it must not be seeded.
        var nsOnly=new E.LogicDebugInfo { town_oasis=25, height_layer=8, default_height_layer=8,
            path_connection_layer=1, path_linkage_layer=1|16, logic_layer=0x8000, logic2_layer=0x80 }; // N/S only, detached from x=31
        routes[OrchardCell(30,49)]=nsOnly;
        routes[OrchardCell(30,48)]=nsOnly;
        var detachedCandidates=new Dictionary<int,int> { {OrchardCell(30,48), 99} };
        CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,detachedCandidates,timeouts,read,out distance)<0,
            "reject orchard seeded only from a detached granary rim disconnected from keep worker ingress");
        routes.Remove(OrchardCell(30,49));
        routes.Remove(OrchardCell(30,48));

        // Replay the native rejection order on a synthetic linked strip. The
        // furthest candidate uses the cursor from the paid native control.
        int[] cursors={OrchardCell(622,392),OrchardCell(617,387),OrchardCell(622,393),
            OrchardCell(621,392),OrchardCell(597,439)};
        int[] nativeTimeouts={451,611,841,1231};
        candidates.Clear();
        for(int i=0;i<cursors.Length;i++)candidates[OrchardCell(31,49-i)]=cursors[i];
        for(int i=0;i<nativeTimeouts.Length;i++) {
            CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)==cursors[i],
                "follow the native order until the first repeat");
            timeouts[cursors[i]]=nativeTimeouts[i];
        }
        var retry=new Crusader.Game.EstateRetry();
        foreach(int timeout in nativeTimeouts)retry.Fail(timeout);
        CheckOrchard(retry.Next==1831 && FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)==cursors[4],
            "continue to the paid control cursor at the first historical repeat");
        retry.Fail(1911);
        CheckOrchard(retry.Next==3111 && FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)==cursors[4],
            "keep untried sites ahead when the estate retry reaches its cap");
        int sharedExit=OrchardCell(31,49);
        AddOrchardExit(candidates,sharedExit,cursors[4],timeouts,terrain);
        CheckOrchard(candidates[sharedExit]==cursors[4],"a timed-out cursor cannot hide an untried shared exit");
        candidates[sharedExit]=cursors[0];
        timeouts[cursors[4]]=1911;
        CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)==cursors[0],
            "retry the oldest cursor after exhausting eligible alternatives");
        timeouts[cursors[0]]=3191;
        CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,candidates,timeouts,read,out distance)==cursors[1],
            "rotate again when the oldest candidate times out at the cap");

        // Full selector checks: detached granary rim, legal detour around an eastern blocker
        // (5 tiles east of cursor, outside 10x10), and open vs closed owned gatehouse traversal.
        var selKeep=new Building { Id=3, Owner=1, Type=41, X=120, Y=120 };
        var selDoor=new Building { Id=5, Owner=1, Type=73, X=123, Y=127 };
        var selCamp=new Building { Id=7, Owner=1, Type=55, X=122, Y=128 };
        var selGranary=new Building { Id=191, Owner=1, Type=19, X=130, Y=120 };
        var selGate=new Building { Id=301, Owner=1, Type=46, X=115, Y=120 };
        var selOwn=new List<Building>{selKeep,selDoor,selCamp,selGranary,selGate};
        var selTiles=new Dictionary<int,E.LogicDebugInfo>();
        var drySand=new E.LogicDebugInfo { height_layer=8, default_height_layer=8, path_connection_layer=1,
            path_linkage_layer=255, logic_layer=0x8000, logic2_layer=0x00 };
        var wallBlock=new E.LogicDebugInfo { height_layer=220, default_height_layer=8, wall_gfx_layer=1,
            path_connection_layer=0, path_linkage_layer=0, logic_layer=0x0100 };
        // Keep body (120..126, 120..126), attached door (123,127), ground-level campfire (123,128).
        for(int kx=120;kx<=126;kx++)for(int ky=120;ky<=126;ky++)
            selTiles[OrchardCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        selTiles[OrchardCell(123,127)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        selTiles[OrchardCell(123,128)]=new E.LogicDebugInfo { structure_layer=7, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        // Granary (130..133, 120..123) with native link=0.
        for(int gx=130;gx<=133;gx++)for(int gy=120;gy<=123;gy++)
            selTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        // Place a solid north-south curtain wall at x=115 (y=90..155) with gatehouse 301 at (115,120).
        // Put the ONLY fertile 10x10 orchard west of the wall at cursor (105,120) -> plot [100..109, 115..124].
        // Also place a blocker at (110,120) — 5 tiles east of cursor (105,120) toward the due-east granary (130,120),
        // which used to trip the straight-lane EstateApproach check despite a clear detour around (110,120).
        for(int wy=90;wy<=155;wy++)selTiles[OrchardCell(115,wy)]=wallBlock;
        // Close top/bottom so the ONLY crossing across x=115 is gatehouse 301 at (115,120).
        for(int wx=90;wx<=115;wx++) { selTiles[OrchardCell(wx,90)]=wallBlock; selTiles[OrchardCell(wx,155)]=wallBlock; }
        for(int wy=90;wy<=155;wy++)selTiles[OrchardCell(90,wy)]=wallBlock;
        selTiles[OrchardCell(115,120)]=new E.LogicDebugInfo { structure_layer=301, height_layer=220, default_height_layer=8,
            wall_gfx_layer=1, path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000 };
        selTiles[OrchardCell(110,120)]=wallBlock; // 5 tiles east of cursor (105,120), outside 10x10 [100..109]
        for(int ox=100;ox<110;ox++)for(int oy=115;oy<125;oy++)selTiles[OrchardCell(ox,oy)]=fertile;
        // Also seal off the granary's north rim (130..133, 119) into an isolated pocket containing a closer orchard at (136,113)
        // [131..140, 108..117] that has NO connection back to the keep worker ingress.
        for(int wx=129;wx<=145;wx++)selTiles[OrchardCell(wx,105)]=wallBlock;
        for(int wy=105;wy<=119;wy++) { selTiles[OrchardCell(129,wy)]=wallBlock; selTiles[OrchardCell(145,wy)]=wallBlock; }
        for(int wx=134;wx<=145;wx++)selTiles[OrchardCell(wx,120)]=wallBlock;
        for(int ox=131;ox<141;ox++)for(int oy=108;oy<118;oy++)selTiles[OrchardCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> selRead=(x,y)=>{
            E.LogicDebugInfo c;
            return selTiles.TryGetValue(OrchardCell(x,y),out c) ? c : drySand;
        };
        int sx, sy, sdist;
        var selTimeouts=new Dictionary<int,int>();
        CheckOrchard(SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,noClosed,selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==120,
            "selector must reject the closer detached-granary-rim orchard and reach the legal detour orchard through an open gatehouse");
        CheckOrchard(!SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,new[]{301},selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist),
            "selector must reject the orchard when the only gatehouse passage is closed");
        // If a granary cell explicitly carries directional linkage that excludes its adjacent open tile,
        // that non-linked side must not seed delivery even inside the keep component.
        routes[OrchardCell(30,50)]=new E.LogicDebugInfo { structure_layer=191, path_connection_layer=1, path_linkage_layer=1, height_layer=8, default_height_layer=8 }; // N only, excludes E(4) and S(16)
        var nonRecipCandidates=new Dictionary<int,int> { {OrchardCell(31,50), 77} };
        CheckOrchard(FindLinkedOrchard(keep,16,stores,routeWorld,noClosed,nonRecipCandidates,new Dictionary<int,int>(),read,out distance)<0,
            "reject granary rim with no reciprocal link when granary carries directional linkage");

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
        // Live bread purchase decision above population 80 (pop 95, food 80, gold 1000).
        CheckOrchard(FrontierBreadTarget("The Copper Rider",80,95)==100 &&
            FrontierBreadTarget("Bellfounder",80,95)==80,
            "scale Copper bread target to population + 5 above 80 while preserving other lords");
        CheckOrchard(ShouldBuyFrontierBread("The Copper Rider",false,80,80,95,1000) &&
            ShouldBuyFrontierBread("The Copper Rider",false,99,80,95,1000) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,100,80,95,1000) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,80,80,95,200) &&
            !ShouldBuyFrontierBread("The Copper Rider",true,80,80,95,1000) &&
            !ShouldBuyFrontierBread("Bellfounder",false,80,80,95,1000),
            "buy Copper bread past 80 food up to population + 5 while respecting cash and granary gates");
        // Live food service decision: stalled local producer, staffed zero-delivery producer with
        // demonstrated PaidSupply recovery, and workforce reserve enforcement.
        CheckOrchard(!FoodSupplyServed(true,true,true,true,10000,-1,-1,1000,80,95) &&
            FoodSupplyServed(true,true,true,true,10000,-1,-1,1000,95,95),
            "require food >= population when local deliveries stall");
        CheckOrchard(FoodSupplyServed(true,false,false,true,10000,8000,9500,1000,100,95),
            "allow demonstrated paid supply to serve a staffed producer with zero deliveries yet");
        CheckOrchard(!FoodSupplyServed(true,false,false,true,10000,8000,9500,150,100,95) &&
            !FoodSupplyServed(true,false,false,true,10000,8000,9500,1000,94,95) &&
            !FoodSupplyServed(true,false,false,true,10000,-1,9500,1000,100,95) &&
            !FoodSupplyServed(true,false,false,false,10000,8000,9500,1000,100,95),
            "reject paid-supply recovery when cash, food stock, purchase recency, or market/granary is missing");
        var wf=new Crusader.Game.WorkforceBudget();
        wf.Observe(3,0,1,1);
        wf.Observe(32,0,0,1); // core vacancy
        CheckOrchard(!wf.MayHireRegular(20,0,true,true),"demonstrated food service cannot bypass core vacancies");
        var wfReady=new Crusader.Game.WorkforceBudget();
        wfReady.Observe(3,0,1,1);
        wfReady.Observe(32,0,1,1);
        CheckOrchard(!wfReady.MayHireRegular(2,0,true,true) && wfReady.MayHireRegular(3,0,true,true),
            "demonstrated food service still honors worker reserve");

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
