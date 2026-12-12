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
        Console.WriteLine("PASS: 10x10 exact terrain/oasis suitability, post-placement shed/apple-tree/wild-tree/gatehouse/detour routing, timeout rotation, readback, inn 5x5/20-wood gate, pop-scaled bread/Copper-scoped timber+food service recovery and equipment food floor.");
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

        // Full selector checks: detached granary rim, legal detour around an eastern blocker
        // (5 tiles east of cursor, outside 10x10), route radius bound, reciprocal links,
        // directional granary linkage, and open vs closed owned gatehouse traversal.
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
        var openGateTile=new E.LogicDebugInfo { structure_layer=301, height_layer=220, default_height_layer=8,
            wall_gfx_layer=1, path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000 };
        selTiles[OrchardCell(115,120)]=openGateTile;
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
        var noClosed=new int[0];
        int sx, sy, sdist;
        var selTimeouts=new Dictionary<int,int>();
        CheckOrchard(SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,noClosed,selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==120,
            "selector must reject the closer detached-granary-rim orchard and reach the legal detour orchard through an open gatehouse");
        CheckOrchard(!SelectCopperOrchardSite(selKeep,10,selOwn,selOwn,noClosed,selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist),
            "selector must honor the scan radius bound");
        CheckOrchard(!SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,new[]{301},selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist),
            "selector must reject the orchard when the only gatehouse passage is closed");
        var oneWayGate=openGateTile;
        oneWayGate.path_linkage_layer=4; // East only; missing reciprocal West link
        selTiles[OrchardCell(115,120)]=oneWayGate;
        CheckOrchard(!SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,noClosed,selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist),
            "selector must require reciprocal links across passages");
        selTiles[OrchardCell(115,120)]=openGateTile;
        // Directional granary linkage pointing only into the detached north pocket must not seed keep-side delivery.
        for(int gx=130;gx<=133;gx++)for(int gy=120;gy<=123;gy++)
            selTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=1 };
        CheckOrchard(!SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,noClosed,selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist),
            "reject granary rim with no reciprocal link when granary carries directional linkage");

        // Replay the historical Crater Lake timeout rotation and capped retry order directly through
        // SelectCopperOrchardSite on real non-overlapping coordinates (including paid control (597,439)).
        var rotKeep=new Building { Id=3, Owner=1, Type=41, X=635, Y=380 };
        var rotDoor=new Building { Id=5, Owner=1, Type=73, X=638, Y=387 };
        var rotGranary=new Building { Id=191, Owner=1, Type=19, X=628, Y=380 };
        var rotOwn=new List<Building>{rotKeep,rotDoor,rotGranary};
        var rotTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=635;kx<=641;kx++)for(int ky=380;ky<=386;ky++)
            rotTiles[OrchardCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        rotTiles[OrchardCell(638,387)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=628;gx<=631;gx++)for(int gy=380;gy<=383;gy++)
            rotTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        int[] cursors={OrchardCell(622,392),OrchardCell(617,387),OrchardCell(622,393),
            OrchardCell(621,392),OrchardCell(597,439)};
        var oasisByCursor=new Dictionary<int,int> {
            {cursors[0],25}, {cursors[1],30}, {cursors[2],25}, {cursors[3],20}, {cursors[4],25}
        };
        foreach(var kv in oasisByCursor) {
            var t=fertile; t.town_oasis=kv.Value; rotTiles[kv.Key]=t;
        }
        var rotAllowed=new HashSet<int>(cursors);
        Func<int,int,E.LogicDebugInfo> rotRead=(x,y)=>{
            E.LogicDebugInfo c;
            return rotTiles.TryGetValue(OrchardCell(x,y),out c) ? c : fertile;
        };
        Func<int,int,bool> rotAllow=(x,y)=>rotAllowed.Contains(OrchardCell(x,y));
        var timeouts=new Dictionary<int,int>();
        int[] nativeTimeouts={451,611,841,1231};
        for(int i=0;i<nativeTimeouts.Length;i++) {
            CheckOrchard(SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
                OrchardCell(sx,sy)==cursors[i],
                "follow the native cursor order until the first repeat");
            timeouts[cursors[i]]=nativeTimeouts[i];
        }
        var retry=new Crusader.Game.EstateRetry();
        foreach(int timeout in nativeTimeouts)retry.Fail(timeout);
        CheckOrchard(retry.Next==1831 &&
            SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            OrchardCell(sx,sy)==cursors[4],
            "continue to the paid control cursor at the first historical repeat");
        retry.Fail(1911);
        CheckOrchard(retry.Next==3111 &&
            SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            OrchardCell(sx,sy)==cursors[4],
            "keep untried sites ahead when the estate retry reaches its cap");
        timeouts[cursors[4]]=1911;
        CheckOrchard(SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            OrchardCell(sx,sy)==cursors[0],
            "retry the oldest cursor after exhausting eligible alternatives");
        timeouts[cursors[0]]=3191;
        CheckOrchard(SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            OrchardCell(sx,sy)==cursors[1],
            "rotate again when the oldest candidate times out at the cap");

        // Post-placement route-sealing regression: the 3x3 shed [100..102, 115..117] of cursor (105,120)
        // plugs the sole 3-tile-wide corridor between keep (west) and granary rim (110,116) (east).
        // Before placement the 7-step route appears open, but occupying the nine shed cells severs keep
        // ingress from the granary approach. Selector must reject (105,120) until an alternate bypass exists.
        var sealKeep=new Building { Id=3, Owner=1, Type=41, X=88, Y=113 };
        var sealDoor=new Building { Id=5, Owner=1, Type=73, X=95, Y=116 };
        var sealGranary=new Building { Id=191, Owner=1, Type=19, X=111, Y=115 };
        var sealOwn=new List<Building>{sealKeep,sealDoor,sealGranary};
        var sealTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=88;kx<=94;kx++)for(int ky=113;ky<=119;ky++)
            sealTiles[OrchardCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        sealTiles[OrchardCell(95,116)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=111;gx<=114;gx++)for(int gy=115;gy<=118;gy++)
            sealTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        // Build a sealed canyon enclosing the keep (x=86..99) on the west and the granary (x=103..116) on the east,
        // with the ONLY bridge across x=100..102 at y=115..117 (exact 3x3 shed of cursor (105,120)).
        for(int wx=85;wx<=117;wx++) { sealTiles[OrchardCell(wx,110)]=wallBlock; sealTiles[OrchardCell(wx,126)]=wallBlock; }
        for(int wy=110;wy<=126;wy++) { sealTiles[OrchardCell(85,wy)]=wallBlock; sealTiles[OrchardCell(117,wy)]=wallBlock; }
        for(int wy=110;wy<=114;wy++)for(int wx=100;wx<=102;wx++)sealTiles[OrchardCell(wx,wy)]=wallBlock;
        for(int wy=118;wy<=126;wy++)sealTiles[OrchardCell(99,wy)]=wallBlock;
        // Put the fertile 10x10 plot [100..109, 115..124] (cursor (105,120), shed [100..102, 115..117]).
        for(int ox=100;ox<110;ox++)for(int oy=115;oy<125;oy++)sealTiles[OrchardCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> sealRead=(x,y)=>{
            E.LogicDebugInfo c;
            return sealTiles.TryGetValue(OrchardCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(!SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor whose 3x3 shed severs the sole keep-to-granary corridor");
        // Opening a separate north bypass at y=112 restores keep-to-granary reachability with the shed occupied.
        for(int wx=100;wx<=102;wx++)sealTiles.Remove(OrchardCell(wx,112));
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==120 && sdist==7,
            "accept orchard cursor once an alternate bypass preserves keep-to-granary reachability");
        // Re-close the bypass and extend the fertile strip 1 tile south to y=125 so cursor (105,121)
        // [shed 100..102, 116..118] leaves y=115 open above the shed, while higher-oasis cursor (105,120)
        // [shed 100..102, 115..117] still plugs the sole corridor (y=115..117 between walls at y=114 and (99,118..126)).
        // Both cursors share exits (103,116) and (103,117); the sealing cursor must not shadow the valid sibling.
        for(int wx=100;wx<=102;wx++)sealTiles[OrchardCell(wx,112)]=wallBlock;
        for(int ox=100;ox<110;ox++)sealTiles[OrchardCell(ox,125)]=fertile;
        var highOasis=fertile; highOasis.town_oasis=40;
        sealTiles[OrchardCell(105,120)]=highOasis;
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==121,
            "reject higher-oasis sealing cursor (105,120) and select non-sealing sibling (105,121) leaving y=115 open");
        // Wild forest trees with open path_linkage_layer are natively walkable (and off-shed plot trees are
        // cleared by mapper 72): a live tree at (100,115) on the sole surviving route outside (105,121)'s
        // shed must still admit (105,121), whereas an impassable trunk (link==0) must reject it.
        var liveWildTree=fertile;
        liveWildTree.logic_layer=0x9000;
        liveWildTree.organism_layer=2916;
        sealTiles[OrchardCell(100,115)]=liveWildTree;
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==121 && sdist==7,
            "admit orchard cursor when a natively walkable wild tree sits on the sole surviving approach outside the shed");
        var offShedWildTree=fertile;
        offShedWildTree.logic_layer=0xb000;
        offShedWildTree.organism_layer=3091;
        sealTiles[OrchardCell(103,116)]=offShedWildTree;
        sealTiles[OrchardCell(100,119)]=offShedWildTree;
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==121 && sdist==7,
            "admit orchard cursor when natively cleared off-shed trees sit on exits or approach tiles");
        var impassableTrunk=fertile;
        impassableTrunk.logic_layer=0x400b004;
        impassableTrunk.organism_layer=74;
        impassableTrunk.path_linkage_layer=0;
        sealTiles[OrchardCell(100,115)]=impassableTrunk;
        CheckOrchard(!SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor when an impassable link=0 trunk blocks the sole surviving approach");

        // Planted apple-tree corridor sealing regression: mapper 72 plants 8 impassable apple tree trunks
        // (link=0) at relative (1,5),(1,9),(5,1),(5,5),(5,9),(9,1),(9,5),(9,9). If (ox+5,oy+9)=(315,304)
        // plugs the sole crossing between the north keep/orchard half and the south granary half, the
        // selector must reject cursor (315,300) even though the 3x3 shed [310..312,295..297] sits clear.
        var appleKeep=new Building { Id=3, Owner=1, Type=41, X=298, Y=294 };
        var appleDoor=new Building { Id=5, Owner=1, Type=73, X=305, Y=297 };
        var appleGranary=new Building { Id=191, Owner=1, Type=19, X=314, Y=308 };
        var appleOwn=new List<Building>{appleKeep,appleDoor,appleGranary};
        var appleTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=298;kx<=304;kx++)for(int ky=294;ky<=300;ky++)
            appleTiles[OrchardCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        appleTiles[OrchardCell(305,297)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=314;gx<=317;gx++)for(int gy=308;gy<=311;gy++)
            appleTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        for(int wx=295;wx<=325;wx++) {
            appleTiles[OrchardCell(wx,290)]=wallBlock;
            appleTiles[OrchardCell(wx,305)]=wallBlock;
            appleTiles[OrchardCell(wx,315)]=wallBlock;
        }
        for(int wy=290;wy<=315;wy++) {
            appleTiles[OrchardCell(295,wy)]=wallBlock;
            appleTiles[OrchardCell(325,wy)]=wallBlock;
        }
        appleTiles.Remove(OrchardCell(315,305)); // sole crossing directly south of apple tree (315,304) = (ox+5,oy+9)
        for(int ox=310;ox<320;ox++)for(int oy=295;oy<305;oy++)appleTiles[OrchardCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> appleRead=(x,y)=>{
            E.LogicDebugInfo c;
            return appleTiles.TryGetValue(OrchardCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(!SelectCopperOrchardSite(appleKeep,35,appleOwn,appleOwn,noClosed,new Dictionary<int,int>(),appleRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor whose newly planted apple tree trunk (ox+5,oy+9) severs the sole keep-to-granary crossing");
        appleTiles.Remove(OrchardCell(316,305)); // open adjacent tile south of non-apple tile (316,304)
        CheckOrchard(SelectCopperOrchardSite(appleKeep,35,appleOwn,appleOwn,noClosed,new Dictionary<int,int>(),appleRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==315 && sy==300,
            "accept orchard cursor once an adjacent crossing avoids the planted apple tree trunk");
        // Verify exact post-placement detour distance when planted apple trees (ox+5,oy+1) and (ox+9,oy+1)
        // lie directly on the straight line between a granary rim and the shed exit (preDist=7 -> postDist=8).
        var detKeep=new Building { Id=3, Owner=1, Type=41, X=390, Y=300 };
        var detDoor=new Building { Id=5, Owner=1, Type=73, X=397, Y=303 };
        var detGranary=new Building { Id=191, Owner=1, Type=19, X=411, Y=299 };
        var detOwn=new List<Building>{detKeep,detDoor,detGranary};
        var detTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=390;kx<=396;kx++)for(int ky=300;ky<=306;ky++)
            detTiles[OrchardCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        detTiles[OrchardCell(397,303)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=411;gx<=414;gx++) {
            detTiles[OrchardCell(gx,298)]=wallBlock;
            for(int gy=299;gy<=302;gy++)
                detTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=1 };
        }
        // Sole valid granary approach is West from (411,301) -> (410,301); plot is [400..409, 300..309] (cursor (405,305)).
        // Planted apple trees at (405,301) and (409,301) block y=301; wall along y=299..300 north of the plot? Keep plot clear:
        // shed is [400..402, 300..302], so exit (403,301) has preDist 7 from (410,301) along y=301, while sidestepping
        // via y=300 reaches exit (403,300) in 8 steps (exact postDist == 8, not stale preDist == 7).
        detTiles[OrchardCell(411,301)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=64 };
        for(int ox=400;ox<410;ox++)for(int oy=300;oy<310;oy++)detTiles[OrchardCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> detRead=(x,y)=>{
            E.LogicDebugInfo c;
            return detTiles.TryGetValue(OrchardCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(SelectCopperOrchardSite(detKeep,30,detOwn,detOwn,noClosed,new Dictionary<int,int>(),detRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==405 && sy==305 && sdist==8,
            "compute exact post-placement distance when planted apple trees force a sidestep off the straight pre-placement line");

        // Shed overlapping the granary's sole walkable rim tile must be rejected even though the rim tile is open pre-placement.
        var rimKeep=new Building { Id=3, Owner=1, Type=41, X=196, Y=200 };
        var rimDoor=new Building { Id=5, Owner=1, Type=73, X=203, Y=203 };
        var rimGranary=new Building { Id=191, Owner=1, Type=19, X=210, Y=196 };
        var rimOwn=new List<Building>{rimKeep,rimDoor,rimGranary};
        var rimTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=196;kx<=202;kx++)for(int ky=200;ky<=206;ky++)
            rimTiles[OrchardCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        rimTiles[OrchardCell(203,203)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=209;gx<=214;gx++)rimTiles[OrchardCell(gx,195)]=wallBlock;
        for(int gy=195;gy<=200;gy++) { rimTiles[OrchardCell(209,gy)]=wallBlock; rimTiles[OrchardCell(214,gy)]=wallBlock; }
        // Granary at (210..213, 196..199) with directional link South ONLY from (211,199) -> (211,200),
        // which lies inside the 3x3 shed [210..212, 200..202] of cursor (215,205).
        for(int gx=210;gx<=213;gx++)for(int gy=196;gy<=199;gy++)
            rimTiles[OrchardCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=1 };
        rimTiles[OrchardCell(211,199)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=16 };
        for(int ox=210;ox<220;ox++)for(int oy=200;oy<210;oy++)rimTiles[OrchardCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> rimRead=(x,y)=>{
            E.LogicDebugInfo c;
            return rimTiles.TryGetValue(OrchardCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(!SelectCopperOrchardSite(rimKeep,35,rimOwn,rimOwn,noClosed,new Dictionary<int,int>(),rimRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor whose 3x3 shed occupies the granary's sole valid approach tile");
        // Opening a second valid granary approach at (213,199) -> (213,200) outside the 3x3 shed [210..212, 200..202] admits (215,205).
        rimTiles[OrchardCell(213,199)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=16 };
        CheckOrchard(SelectCopperOrchardSite(rimKeep,35,rimOwn,rimOwn,noClosed,new Dictionary<int,int>(),rimRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==215 && sy==205 && sdist==0,
            "accept orchard cursor when a second valid granary approach remains open beside the shed");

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
        // Live food service decision: stalled local producer, Copper-only staffed zero-delivery
        // PaidSupply recovery, unchanged baseline for other lords (e.g., Bellfounder), and workforce reserve checks.
        CheckOrchard(!FoodSupplyServed("The Copper Rider",true,true,true,true,10000,-1,-1,1000,80,95) &&
            FoodSupplyServed("The Copper Rider",true,true,true,true,10000,-1,-1,1000,95,95),
            "require food >= population when Copper local deliveries stall");
        CheckOrchard(FoodSupplyServed("The Copper Rider",true,false,false,true,10000,8000,9500,1000,100,95),
            "allow demonstrated paid supply to serve Copper's staffed producer with zero deliveries yet");
        CheckOrchard(!FoodSupplyServed("The Bellfounder",true,false,false,true,10000,8000,9500,1000,100,95) &&
            !FoodSupplyServed("Bellfounder",true,false,false,true,10000,8000,9500,1000,100,95),
            "keep staffed zero-delivery paid fallback scoped to Copper without changing other Frontier lords");
        CheckOrchard(FoodSupplyServed("The Bellfounder",false,false,false,true,10000,8000,9500,1000,100,95) &&
            FoodSupplyServed("The Bellfounder",true,true,false,true,10000,-1,-1,1000,40,95) &&
            !FoodSupplyServed("The Bellfounder",true,true,true,true,10000,-1,-1,1000,80,95) &&
            FoodSupplyServed("The Bellfounder",true,true,true,true,10000,-1,-1,1000,95,95),
            "preserve baseline unstaffed paid supply and delivered/stalled food service for other Frontier lords");
        CheckOrchard(!FoodSupplyServed("The Copper Rider",true,false,false,true,10000,8000,9500,150,100,95) &&
            !FoodSupplyServed("The Copper Rider",true,false,false,true,10000,8000,9500,1000,94,95) &&
            !FoodSupplyServed("The Copper Rider",true,false,false,true,10000,-1,9500,1000,100,95) &&
            !FoodSupplyServed("The Copper Rider",true,false,false,false,10000,8000,9500,1000,100,95),
            "reject Copper paid-supply recovery when cash, food stock, purchase recency, or market/granary is missing");
        var wf=new Crusader.Game.WorkforceBudget();
        wf.Observe(3,0,1,1);
        wf.Observe(32,0,0,1); // core vacancy
        CheckOrchard(!wf.MayHireRegular(20,0,true,true),"demonstrated food service cannot bypass core vacancies");
        var wfReady=new Crusader.Game.WorkforceBudget();
        wfReady.Observe(3,0,1,1);
        wfReady.Observe(32,0,1,1);
        CheckOrchard(!wfReady.MayHireRegular(2,0,true,true) && wfReady.MayHireRegular(3,0,true,true),
            "demonstrated food service still honors worker reserve");
        bool bellfounderFood=FoodSupplyServed("The Bellfounder",true,false,false,true,10000,8000,9500,1000,100,95);
        bool copperFood=FoodSupplyServed("The Copper Rider",true,false,false,true,10000,8000,9500,1000,100,95);
        CheckOrchard(!wfReady.CoreReady(true,bellfounderFood) && !wfReady.MayHireRegular(8,0,true,bellfounderFood) &&
            wfReady.CoreReady(true,copperFood) && wfReady.MayHireRegular(8,0,true,copperFood),
            "staffed zero-delivery paid supply keeps Bellfounder blocked while serving Copper with reserve intact");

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

        // Copper-scoped timber haul-stall recovery and late-peace expansion protection (reproducing cand_1234_r2:
        // wood=19, gold=985, food=64, pop=56, staffed timber delivered & stalled -> recovers wood to >=46 so
        // FrontierTimberServed stays true through the peace bell and first ordinary hire without affecting other lords).
        CheckOrchard(ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,19,985,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,45,985,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,46,985,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,false,true,39,985,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,false,true,46,985,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,false,true,false,19,985,64,56),
            "recover Copper wood stock up to 46 only after woodcutters have delivered and either stall or enter late peace");
        CheckOrchard(!ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,19,250,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,19,251,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,19,985,55,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,false,true,true,true,false,19,985,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",true,true,false,false,false,false,4,30,10,20),
            "enforce Copper wood recovery cash, food-priority, stockpile and missing-granary guards");
        CheckOrchard(!ShouldBuyFrontierWood("The Bellfounder",false,true,true,true,true,true,19,985,64,56) &&
            !ShouldBuyFrontierWood("Bellfounder",false,true,true,true,true,true,19,985,64,56) &&
            ShouldBuyFrontierWood("The Bellfounder",false,true,true,true,true,true,14,301,64,56) &&
            !ShouldBuyFrontierWood("The Bellfounder",false,true,true,true,true,true,14,300,64,56),
            "keep staffed-stall wood recovery strictly Copper-scoped without altering other Frontier lords");
        CheckOrchard(!CopperTimberBuildAllowed("The Copper Rider",12,false,true,true,false,59) &&
            CopperTimberBuildAllowed("The Copper Rider",12,false,true,true,false,60) &&
            !CopperTimberBuildAllowed("The Copper Rider",22,false,true,false,true,59) &&
            CopperTimberBuildAllowed("The Copper Rider",22,false,true,false,true,60) &&
            CopperTimberBuildAllowed("The Copper Rider",22,true,true,true,true,20) &&
            CopperTimberBuildAllowed("The Copper Rider",32,false,true,true,true,46) &&
            CopperTimberBuildAllowed("The Copper Rider",Hovel,false,true,true,true,46) &&
            CopperTimberBuildAllowed("The Copper Rider",9,false,true,true,true,40) &&
            CopperTimberBuildAllowed("The Copper Rider",11,false,true,true,true,46) &&
            CopperTimberBuildAllowed("The Copper Rider",12,false,true,false,false,25) &&
            CopperTimberBuildAllowed("The Bellfounder",12,false,true,true,true,25),
            "preserve Copper's 40-wood timber floor against late 20-wood non-core builds while allowing core builds and leaving other lords unchanged");
        bool timberBlocked=TimberSupplyServed(true,true,true,true,72001,-1,-1,985,19);
        bool timberRecovered=TimberSupplyServed(true,true,true,true,72001,-1,-1,985,46);
        CheckOrchard(!timberBlocked && !wfReady.MayHireRegular(24,0,timberBlocked,true) &&
            timberRecovered && wfReady.MayHireRegular(24,0,timberRecovered,true) &&
            !wfReady.MayHireRegular(2,0,timberRecovered,true) &&
            !wf.MayHireRegular(24,0,timberRecovered,true),
            "recovering stalled wood to 46 restores TimberSupplyServed and regular hiring while keeping workforce reserve and vacancy gates intact");
    }

    private static void CheckOrchard(bool passed,string context)
    {
        if(!passed)throw new InvalidOperationException(context);
    }
}
