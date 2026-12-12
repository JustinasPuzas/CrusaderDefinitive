using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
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
        Console.WriteLine("PASS: 10x10 exact terrain/oasis suitability, post-placement shed/apple-tree/wild-tree/gatehouse/detour routing, timeout rotation, readback, inn 5x5/20-wood gate, missing-post timber recovery, paid-food hire cash guard, and grouped/transfer replay settlement.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckCopperOrchardPlacement(); }
}

public sealed unsafe partial class Captain
{
    internal static void CheckCopperOrchardPlacement()
    {
        CheckOrchardFootprintPredicate();
        CheckOrchardRoutingAndPostPlacement();
        CheckOrchardAndInnReadbackAndPlacement();
        CheckBreadAndPaidFoodService();
        CheckCopperTimberReserveAndMissingPost();
        CheckCopperPaidSupplyHireCashGuard();
        CheckReplayTradeSettlementMatching();
    }

    private static E.LogicDebugInfo FertileTile()
    {
        return new E.LogicDebugInfo {
            town_oasis=25, height_layer=8, default_height_layer=8,
            path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000, logic2_layer=0x80
        };
    }

    private static void CheckOrchardFootprintPredicate()
    {
        var firstCliff=new E.LogicDebugInfo { town_oasis=6, logic_layer=32896, height_layer=8, default_height_layer=8 };
        var secondCliff=new E.LogicDebugInfo { town_oasis=3, logic_layer=128, height_layer=130, default_height_layer=130 };
        var fertile=FertileTile();
        var lush=fertile;
        lush.logic2_layer=0x10;
        var grassEdge=fertile;
        grassEdge.logic2_layer=0x01;
        var sand=fertile;
        sand.logic2_layer=0x00;
        var stand=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> terrain=(x,y)=>{
            E.LogicDebugInfo cell;
            if(stand.TryGetValue(EstateCell(x,y),out cell))return cell;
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
        stand[EstateCell(601,443)]=sand;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject a single bare-sand tile in the 10x10 plot");
        var gravel=fertile;
        gravel.logic2_layer=0x08;
        stand[EstateCell(601,443)]=gravel;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject non-grass logic2 tile in the 10x10 plot");
        foreach(int combined in new[]{0x11, 0x81, 0x90, 0x91}) {
            var mixed=fertile;
            mixed.logic2_layer=combined;
            stand[EstateCell(601,443)]=mixed;
            CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject combined logic2 flag 0x"+combined.ToString("X2"));
        }
        stand.Clear();

        // (1b) Cursor requires town_oasis > 0 (all-zero sites fail natively), while an individual
        //      0x01 grass-edge cell with town_oasis == 0 is natively accepted (5/5 mixed paid clicks).
        var zeroOasisEdge=grassEdge;
        zeroOasisEdge.town_oasis=0;
        stand[EstateCell(601,443)]=zeroOasisEdge;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept clear 0x01 grass-edge tile with town_oasis == 0 when cursor has town_oasis > 0");
        stand.Clear();
        var zeroOasisCursor=fertile;
        zeroOasisCursor.town_oasis=0;
        stand[EstateCell(597,439)]=zeroOasisCursor;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject cursor with town_oasis == 0");
        stand.Clear();

        // (2) At least 50 of the 100 tiles in the 10x10 must be true oasis grass (0x10 or 0x80).
        for(int dx=0;dx<10;dx++)for(int dy=0;dy<10;dy++)
            stand[EstateCell(592+dx,434+dy)]=(dx*10+dy)<50 ? grassEdge : lush;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept exact 50-oasis / 50-grass-edge 10x10 boundary");
        stand[EstateCell(592+5,434+0)]=grassEdge; // now 49 oasis / 51 grass-edge
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject 49-oasis / 51-grass-edge 10x10 plot");
        stand.Clear();

        // (3) Reject existing farm-plot flag (0x0004), marsh/water (0x20000000), slope (0x0008), and height mismatch.
        var existingFarm=fertile;
        existingFarm.logic_layer=0x8004;
        stand[EstateCell(598,440)]=existingFarm;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject overlap with an existing farm plot");
        var shallowWater=fertile;
        shallowWater.logic_layer=0x20008000;
        stand[EstateCell(598,440)]=shallowWater;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject shallow water or marsh inside the 10x10 plot");
        var raised=fertile;
        raised.height_layer=16;
        raised.default_height_layer=16;
        stand[EstateCell(598,440)]=raised;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"reject uneven ground inside the 10x10 plot");
        stand.Clear();

        // Flat elevated plateau (all 100 cells at height 130) is natively accepted.
        var plateau=fertile;
        plateau.height_layer=130;
        plateau.default_height_layer=130;
        for(int dx=0;dx<10;dx++)for(int dy=0;dy<10;dy++)stand[EstateCell(592+dx,434+dy)]=plateau;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept flat elevated oasis plateau");
        stand.Clear();

        // (4) Native orchard placement clears trees/shrubs (0x1000/0x2000) across the 10x10, including the shed,
        // while reservations, occupancy, and unlinked ground still block placement.
        var marked=fertile;
        marked.town_oasis=19;
        marked.logic_layer=0x9000;
        stand[EstateCell(592,435)]=marked;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept the paid edge with a flag alone");
        marked.organism_layer=2993;
        stand[EstateCell(592,435)]=marked;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"admit a clear tree-marked edge tile to native placement");
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,(x,y)=>x==592 && y==435),"a tree tile cannot bypass a reservation");
        var occupied=marked;
        occupied.occupancy_layer=1;
        stand[EstateCell(592,435)]=occupied;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"a tree tile cannot bypass occupancy");
        var unlinked=marked;
        unlinked.path_linkage_layer=0;
        stand[EstateCell(592,435)]=unlinked;
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,unreserved),"a tree tile still requires dry linked ground");
        stand[EstateCell(592,435)]=marked;
        stand[EstateCell(593,435)]=marked;
        stand[EstateCell(594,435)]=marked;
        var shrub=fertile;
        shrub.logic_layer=0xb000;
        stand[EstateCell(598,439)]=shrub;
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"admit natively cleared trees and shrubs across the 10x10 plot");
        CheckOrchard(!OrchardGround(marked),"keep the dry route tree guard");
    }

    private static void CheckOrchardRoutingAndPostPlacement()
    {
        var fertile=FertileTile();
        Func<int,int,bool> unreserved=(x,y)=>false;
        var drySand=new E.LogicDebugInfo { height_layer=8, default_height_layer=8, path_connection_layer=1,
            path_linkage_layer=255, logic_layer=0x8000, logic2_layer=0x00 };
        var wallBlock=new E.LogicDebugInfo { height_layer=220, default_height_layer=8, wall_gfx_layer=1,
            path_connection_layer=0, path_linkage_layer=0, logic_layer=0x0100 };
        var noClosed=new int[0];
        int sx, sy, sdist;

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
        for(int kx=120;kx<=126;kx++)for(int ky=120;ky<=126;ky++)
            selTiles[EstateCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        selTiles[EstateCell(123,127)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        selTiles[EstateCell(123,128)]=new E.LogicDebugInfo { structure_layer=7, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=130;gx<=133;gx++)for(int gy=120;gy<=123;gy++)
            selTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        for(int wy=90;wy<=155;wy++)selTiles[EstateCell(115,wy)]=wallBlock;
        for(int wx=90;wx<=115;wx++) { selTiles[EstateCell(wx,90)]=wallBlock; selTiles[EstateCell(wx,155)]=wallBlock; }
        for(int wy=90;wy<=155;wy++)selTiles[EstateCell(90,wy)]=wallBlock;
        var openGateTile=new E.LogicDebugInfo { structure_layer=301, height_layer=220, default_height_layer=8,
            wall_gfx_layer=1, path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000 };
        selTiles[EstateCell(115,120)]=openGateTile;
        selTiles[EstateCell(110,120)]=wallBlock; // 5 tiles east of cursor (105,120), outside 10x10 [100..109]
        for(int ox=100;ox<110;ox++)for(int oy=115;oy<125;oy++)selTiles[EstateCell(ox,oy)]=fertile;
        // Seal granary's north rim (130..133, 119) into an isolated pocket with closer orchard (136,113).
        for(int wx=129;wx<=145;wx++)selTiles[EstateCell(wx,105)]=wallBlock;
        for(int wy=105;wy<=119;wy++) { selTiles[EstateCell(129,wy)]=wallBlock; selTiles[EstateCell(145,wy)]=wallBlock; }
        for(int wx=134;wx<=145;wx++)selTiles[EstateCell(wx,120)]=wallBlock;
        for(int ox=131;ox<141;ox++)for(int oy=108;oy<118;oy++)selTiles[EstateCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> selRead=(x,y)=>{
            E.LogicDebugInfo c;
            return selTiles.TryGetValue(EstateCell(x,y),out c) ? c : drySand;
        };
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
        selTiles[EstateCell(115,120)]=oneWayGate;
        CheckOrchard(!SelectCopperOrchardSite(selKeep,30,selOwn,selOwn,noClosed,selTimeouts,selRead,unreserved,null,out sx,out sy,out sdist),
            "selector must require reciprocal links across passages");
        selTiles[EstateCell(115,120)]=openGateTile;
        for(int gx=130;gx<=133;gx++)for(int gy=120;gy<=123;gy++)
            selTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=1 };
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
            rotTiles[EstateCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        rotTiles[EstateCell(638,387)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=628;gx<=631;gx++)for(int gy=380;gy<=383;gy++)
            rotTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        int[] cursors={EstateCell(622,392),EstateCell(617,387),EstateCell(622,393),
            EstateCell(621,392),EstateCell(597,439)};
        var oasisByCursor=new Dictionary<int,int> {
            {cursors[0],25}, {cursors[1],30}, {cursors[2],25}, {cursors[3],20}, {cursors[4],25}
        };
        foreach(var kv in oasisByCursor) {
            var t=fertile; t.town_oasis=kv.Value; rotTiles[kv.Key]=t;
        }
        var rotAllowed=new HashSet<int>(cursors);
        Func<int,int,E.LogicDebugInfo> rotRead=(x,y)=>{
            E.LogicDebugInfo c;
            return rotTiles.TryGetValue(EstateCell(x,y),out c) ? c : fertile;
        };
        Func<int,int,bool> rotAllow=(x,y)=>rotAllowed.Contains(EstateCell(x,y));
        var timeouts=new Dictionary<int,int>();
        int[] nativeTimeouts={451,611,841,1231};
        for(int i=0;i<nativeTimeouts.Length;i++) {
            CheckOrchard(SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
                EstateCell(sx,sy)==cursors[i],
                "follow the native cursor order until the first repeat");
            timeouts[cursors[i]]=nativeTimeouts[i];
        }
        var retry=new Crusader.Game.EstateRetry();
        foreach(int timeout in nativeTimeouts)retry.Fail(timeout);
        CheckOrchard(retry.Next==1831 &&
            SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            EstateCell(sx,sy)==cursors[4],
            "continue to the paid control cursor at the first historical repeat");
        retry.Fail(1911);
        CheckOrchard(retry.Next==3111 &&
            SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            EstateCell(sx,sy)==cursors[4],
            "keep untried sites ahead when the estate retry reaches its cap");
        timeouts[cursors[4]]=1911;
        CheckOrchard(SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            EstateCell(sx,sy)==cursors[0],
            "retry the oldest cursor after exhausting eligible alternatives");
        timeouts[cursors[0]]=3191;
        CheckOrchard(SelectCopperOrchardSite(rotKeep,85,rotOwn,rotOwn,noClosed,timeouts,rotRead,unreserved,rotAllow,out sx,out sy,out sdist) &&
            EstateCell(sx,sy)==cursors[1],
            "rotate again when the oldest candidate times out at the cap");

        // Post-placement 3x3 shed corridor-sealing, non-shadowing sibling, and wild-tree vs trunk traversal.
        var sealKeep=new Building { Id=3, Owner=1, Type=41, X=88, Y=113 };
        var sealDoor=new Building { Id=5, Owner=1, Type=73, X=95, Y=116 };
        var sealGranary=new Building { Id=191, Owner=1, Type=19, X=111, Y=115 };
        var sealOwn=new List<Building>{sealKeep,sealDoor,sealGranary};
        var sealTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=88;kx<=94;kx++)for(int ky=113;ky<=119;ky++)
            sealTiles[EstateCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        sealTiles[EstateCell(95,116)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=111;gx<=114;gx++)for(int gy=115;gy<=118;gy++)
            sealTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        for(int wx=85;wx<=117;wx++) { sealTiles[EstateCell(wx,110)]=wallBlock; sealTiles[EstateCell(wx,126)]=wallBlock; }
        for(int wy=110;wy<=126;wy++) { sealTiles[EstateCell(85,wy)]=wallBlock; sealTiles[EstateCell(117,wy)]=wallBlock; }
        for(int wy=110;wy<=114;wy++)for(int wx=100;wx<=102;wx++)sealTiles[EstateCell(wx,wy)]=wallBlock;
        for(int wy=118;wy<=126;wy++)sealTiles[EstateCell(99,wy)]=wallBlock;
        for(int ox=100;ox<110;ox++)for(int oy=115;oy<125;oy++)sealTiles[EstateCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> sealRead=(x,y)=>{
            E.LogicDebugInfo c;
            return sealTiles.TryGetValue(EstateCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(!SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor whose 3x3 shed severs the sole keep-to-granary corridor");
        for(int wx=100;wx<=102;wx++)sealTiles.Remove(EstateCell(wx,112));
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==120 && sdist==7,
            "accept orchard cursor once an alternate bypass preserves keep-to-granary reachability");
        for(int wx=100;wx<=102;wx++)sealTiles[EstateCell(wx,112)]=wallBlock;
        for(int ox=100;ox<110;ox++)sealTiles[EstateCell(ox,125)]=fertile;
        var highOasis=fertile; highOasis.town_oasis=40;
        sealTiles[EstateCell(105,120)]=highOasis;
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==121,
            "reject higher-oasis sealing cursor (105,120) and select non-sealing sibling (105,121) leaving y=115 open");
        var liveWildTree=fertile;
        liveWildTree.logic_layer=0x9000;
        liveWildTree.organism_layer=2916;
        sealTiles[EstateCell(100,115)]=liveWildTree;
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==121 && sdist==7,
            "admit orchard cursor when a natively walkable wild tree sits on the sole surviving approach outside the shed");
        var offShedWildTree=fertile;
        offShedWildTree.logic_layer=0xb000;
        offShedWildTree.organism_layer=3091;
        sealTiles[EstateCell(103,116)]=offShedWildTree;
        sealTiles[EstateCell(100,119)]=offShedWildTree;
        CheckOrchard(SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==105 && sy==121 && sdist==7,
            "admit orchard cursor when natively cleared off-shed trees sit on exits or approach tiles");
        var impassableTrunk=fertile;
        impassableTrunk.logic_layer=0x400b004;
        impassableTrunk.organism_layer=74;
        impassableTrunk.path_linkage_layer=0;
        sealTiles[EstateCell(100,115)]=impassableTrunk;
        CheckOrchard(!SelectCopperOrchardSite(sealKeep,35,sealOwn,sealOwn,noClosed,new Dictionary<int,int>(),sealRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor when an impassable link=0 trunk blocks the sole surviving approach");

        // Planted apple-tree corridor sealing & exact post-placement detour distance.
        var appleKeep=new Building { Id=3, Owner=1, Type=41, X=298, Y=294 };
        var appleDoor=new Building { Id=5, Owner=1, Type=73, X=305, Y=297 };
        var appleGranary=new Building { Id=191, Owner=1, Type=19, X=314, Y=308 };
        var appleOwn=new List<Building>{appleKeep,appleDoor,appleGranary};
        var appleTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=298;kx<=304;kx++)for(int ky=294;ky<=300;ky++)
            appleTiles[EstateCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        appleTiles[EstateCell(305,297)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=314;gx<=317;gx++)for(int gy=308;gy<=311;gy++)
            appleTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        for(int wx=295;wx<=325;wx++) {
            appleTiles[EstateCell(wx,290)]=wallBlock;
            appleTiles[EstateCell(wx,305)]=wallBlock;
            appleTiles[EstateCell(wx,315)]=wallBlock;
        }
        for(int wy=290;wy<=315;wy++) {
            appleTiles[EstateCell(295,wy)]=wallBlock;
            appleTiles[EstateCell(325,wy)]=wallBlock;
        }
        appleTiles.Remove(EstateCell(315,305));
        for(int ox=310;ox<320;ox++)for(int oy=295;oy<305;oy++)appleTiles[EstateCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> appleRead=(x,y)=>{
            E.LogicDebugInfo c;
            return appleTiles.TryGetValue(EstateCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(!SelectCopperOrchardSite(appleKeep,35,appleOwn,appleOwn,noClosed,new Dictionary<int,int>(),appleRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor whose newly planted apple tree trunk (ox+5,oy+9) severs the sole keep-to-granary crossing");
        appleTiles.Remove(EstateCell(316,305));
        CheckOrchard(SelectCopperOrchardSite(appleKeep,35,appleOwn,appleOwn,noClosed,new Dictionary<int,int>(),appleRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==315 && sy==300,
            "accept orchard cursor once an adjacent crossing avoids the planted apple tree trunk");

        var detKeep=new Building { Id=3, Owner=1, Type=41, X=390, Y=300 };
        var detDoor=new Building { Id=5, Owner=1, Type=73, X=397, Y=303 };
        var detGranary=new Building { Id=191, Owner=1, Type=19, X=411, Y=299 };
        var detOwn=new List<Building>{detKeep,detDoor,detGranary};
        var detTiles=new Dictionary<int,E.LogicDebugInfo>();
        for(int kx=390;kx<=396;kx++)for(int ky=300;ky<=306;ky++)
            detTiles[EstateCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        detTiles[EstateCell(397,303)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=411;gx<=414;gx++) {
            detTiles[EstateCell(gx,298)]=wallBlock;
            for(int gy=299;gy<=302;gy++)
                detTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=1 };
        }
        detTiles[EstateCell(411,301)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=64 };
        for(int ox=400;ox<410;ox++)for(int oy=300;oy<310;oy++)detTiles[EstateCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> detRead=(x,y)=>{
            E.LogicDebugInfo c;
            return detTiles.TryGetValue(EstateCell(x,y),out c) ? c : drySand;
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
            rimTiles[EstateCell(kx,ky)]=new E.LogicDebugInfo { structure_layer=3, height_layer=220, default_height_layer=8, path_connection_layer=1, path_linkage_layer=0 };
        rimTiles[EstateCell(203,203)]=new E.LogicDebugInfo { structure_layer=5, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=255 };
        for(int gx=209;gx<=214;gx++)rimTiles[EstateCell(gx,195)]=wallBlock;
        for(int gy=195;gy<=200;gy++) { rimTiles[EstateCell(209,gy)]=wallBlock; rimTiles[EstateCell(214,gy)]=wallBlock; }
        for(int gx=210;gx<=213;gx++)for(int gy=196;gy<=199;gy++)
            rimTiles[EstateCell(gx,gy)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=1 };
        rimTiles[EstateCell(211,199)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=16 };
        for(int ox=210;ox<220;ox++)for(int oy=200;oy<210;oy++)rimTiles[EstateCell(ox,oy)]=fertile;
        Func<int,int,E.LogicDebugInfo> rimRead=(x,y)=>{
            E.LogicDebugInfo c;
            return rimTiles.TryGetValue(EstateCell(x,y),out c) ? c : drySand;
        };
        CheckOrchard(!SelectCopperOrchardSite(rimKeep,35,rimOwn,rimOwn,noClosed,new Dictionary<int,int>(),rimRead,unreserved,null,out sx,out sy,out sdist),
            "reject orchard cursor whose 3x3 shed occupies the granary's sole valid approach tile");
        rimTiles[EstateCell(213,199)]=new E.LogicDebugInfo { structure_layer=191, height_layer=8, default_height_layer=8, path_connection_layer=1, path_linkage_layer=16 };
        CheckOrchard(SelectCopperOrchardSite(rimKeep,35,rimOwn,rimOwn,noClosed,new Dictionary<int,int>(),rimRead,unreserved,null,out sx,out sy,out sdist) &&
            sx==215 && sy==205 && sdist==0,
            "accept orchard cursor when a second valid granary approach remains open beside the shed");
    }

    private static void CheckOrchardAndInnReadbackAndPlacement()
    {
        Func<int,int,bool> unreserved=(x,y)=>false;
        var request=new SettlementRequest {
            CopperOrchard=true, RawStatus=-1, X=597, Y=439, Existing=new HashSet<uint>{5}
        };
        CheckOrchard(request.Matches(new Building { Type=32, X=592, Y=434, Serial=7332642 },32),"match paid offset after raw -1");
        CheckOrchard(!request.Matches(new Building { Type=32, X=592, Y=434, Serial=5 },32),"ignore an old serial");
        CheckOrchard(!request.Matches(new Building { Type=32, X=596, Y=438, Serial=6 },32),"ignore an unrelated nearby orchard");
        request.CopperOrchard=false;
        CheckOrchard(request.Matches(new Building { Type=32, X=596, Y=438, Serial=6 },32),"retain the usual readback for other lords");

        var innGround=new E.LogicDebugInfo { height_layer=8, default_height_layer=8,
            path_connection_layer=1, path_linkage_layer=255, logic_layer=0x8000 };
        var innBlocked=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> innRead=(x,y)=>{
            E.LogicDebugInfo c;
            return innBlocked.TryGetValue(EstateCell(x,y),out c) ? c : innGround;
        };
        CheckOrchard(InnFootprintClear(650,440,innRead,unreserved),"accept flat clear 5x5 inn footprint");
        CheckOrchard(!InnFootprintClear(650,440,innRead,(x,y)=>x==652 && y==442),"honor reservation inside 5x5 inn footprint");
        var innWall=innGround; innWall.structure_layer=3;
        innBlocked[EstateCell(648,438)]=innWall;
        CheckOrchard(!InnFootprintClear(650,440,innRead,unreserved),"reject occupied tile inside 5x5 inn footprint");
        innBlocked.Clear();
        var innSlope=innGround; innSlope.height_layer=16; innSlope.default_height_layer=16;
        innBlocked[EstateCell(652,440)]=innSlope;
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

    private static void CheckBreadAndPaidFoodService()
    {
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
        CheckOrchard(FrontierBreadTarget("The Copper Rider",80,95)==100 &&
            FrontierBreadTarget("Bellfounder",80,95)==80,
            "scale Copper bread target to population + 5 above 80 while preserving other lords");
        CheckOrchard(ShouldBuyFrontierBread("The Copper Rider",false,80,80,95,1000) &&
            ShouldBuyFrontierBread("The Copper Rider",false,99,80,95,1000) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,100,80,95,1000) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,80,80,95,200) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,50,80,50,201,40,0) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,50,80,50,239,40,0) &&
            ShouldBuyFrontierBread("The Copper Rider",false,50,80,50,240,40,0) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,50,80,50,260,40,40) &&
            ShouldBuyFrontierBread("The Copper Rider",false,50,80,50,280,40,40) &&
            ShouldBuyFrontierBread("The Copper Rider",false,19,80,50,120,40,0) &&
            ShouldBuyFrontierBread("The Copper Rider",false,19,80,50,40,40,0) &&
            !ShouldBuyFrontierBread("The Copper Rider",false,19,80,50,50,40,20) &&
            !ShouldBuyFrontierBread("The Copper Rider",true,80,80,95,1000) &&
            !ShouldBuyFrontierBread("Bellfounder",false,80,80,95,1000) &&
            ShouldBuyFrontierBread("Bellfounder",false,30,80,50,201,40,0),
            "buy Copper bread past 80 food up to population + 5 with post-debit cash floor, pending debits and emergency policy");
        // QA Finding 1 (Bram #2920) end-to-end: at 201 gold, 50 food, pop 50, 2 recent bread receipts
        // and staffed zero-delivery orchard, operating bread order must be blocked so gold stays >= 200.
        var capBread = CreateTestCaptain("The Copper Rider");
        capBread.counts[19] = 1; capBread.counts[26] = 1; capBread.counts[10] = 1;
        capBread.workforce.Observe(3, 0, 1, 1);
        capBread.workforce.Observe(32, 0, 1, 1);
        capBread.previousFoodBuy = 71802; capBread.lastFoodBuy = 71902;
        var breadHud = default(E.PlayStateReturnData);
        breadHud.game_time = 72001; breadHud.gold = 201; breadHud.population = 50; breadHud.total_food = 50;
        breadHud.trade_buy_costs[(int)Enums.Goods.STORED_FOOD_BREAD] = 40;
        breadHud.trade_buy_costs[(int)Enums.Goods.STORED_FOOD_ALE] = 100;
        CheckOrchard(capBread.FrontierFoodServed(&breadHud) &&
            !ShouldBuyFrontierBread(capBread.frontierName, false, breadHud.total_food, 80, breadHud.population,
                breadHud.gold, GoodBuyQuote(&breadHud, Enums.Goods.STORED_FOOD_BREAD), capBread.PendingGoldDebits(breadHud.game_time)) &&
            !capBread.TryBuyFrontierGoods(&breadHud, Enums.Goods.STORED_FOOD_BREAD,
                FrontierBreadBudget(capBread.frontierName, breadHud.total_food, breadHud.population), false) &&
            capBread.FrontierFoodServed(&breadHud) &&
            capBread.workforce.MayHireRegular(24, 0, true, capBread.FrontierFoodServed(&breadHud)),
            "block Copper operating bread order at 201 gold so paid food service stays true for ordinary recruitment");
        // At 240 gold with 0 pending debits bread is allowed (240 - 40 = 200); with a pending 100g ale order at 330g it is blocked.
        breadHud.gold = 240;
        CheckOrchard(capBread.CopperCanSpend(&breadHud, 40, 200, false),
            "allow Copper operating bread at exact 240 gold leaving 200 operating reserve");
        breadHud.gold = 330;
        capBread.pendingTrades.Add(new ReplayTrade { Kind="buy", Issued=72001, Good=(int)Enums.Goods.STORED_FOOD_ALE, Quantity=5, QuotedGold=-100 });
        CheckOrchard(!capBread.TryBuyFrontierGoods(&breadHud, Enums.Goods.STORED_FOOD_BREAD, 200, false),
            "account for same-tick pending ale debit before submitting Copper operating bread order");
        capBread.pendingTrades.Clear();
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
        wf.Observe(32,0,0,1);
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
    }

    private static void CheckCopperTimberReserveAndMissingPost()
    {
        CheckOrchard(MapperWoodCost(Enums.eMappers.MAPPER_FLETCHER)==20 &&
            MapperWoodCost(Enums.eMappers.MAPPER_MILL)==20 &&
            MapperWoodCost(Enums.eMappers.MAPPER_INN)==20 &&
            MapperWoodCost(Enums.eMappers.MAPPER_BAKER)==10 &&
            MapperWoodCost(Enums.eMappers.MAPPER_BARRACKS_WOOD)==10 &&
            MapperWoodCost(Enums.eMappers.MAPPER_BEDOUIN_STOCKADE)==10 &&
            MapperWoodCost(Enums.eMappers.MAPPER_WHEATFARM)==15 &&
            MapperWoodCost(Enums.eMappers.MAPPER_HOVEL)==6 &&
            MapperWoodCost(Enums.eMappers.MAPPER_APPLEFARM)==5 &&
            MapperWoodCost(Enums.eMappers.MAPPER_WOODSMAN)==3 &&
            MapperWoodCost(Enums.eMappers.MAPPER_BARRACKS_STONE)==0 &&
            MapperWoodCost(Enums.eMappers.MAPPER_STORES)==0,
            "read exact native wood costs from GameData.getStructureMapperCosts");
        CheckOrchard(MapperGoldCost(Enums.eMappers.MAPPER_INN)==100 &&
            MapperGoldCost(Enums.eMappers.MAPPER_FLETCHER)==100 &&
            MapperGoldCost(Enums.eMappers.MAPPER_ENGINEERS_GUILD)==100 &&
            MapperGoldCost(Enums.eMappers.MAPPER_BARRACKS_WOOD)==0 &&
            MapperGoldCost(Enums.eMappers.MAPPER_BARRACKS_STONE)==0,
            "read exact native gold costs from GameData.getStructureMapperCosts");
        CheckOrchard(CopperMissingRecruitWoodCost(true)==10 && CopperMissingRecruitWoodCost(false)==0 &&
            CopperTimberWoodTarget(true)==50 && CopperTimberWoodTarget(false)==46,
            "align Copper wood recovery target with missing mercenary post native wood cost");
        CheckOrchard(!CopperTimberProtectionWindow(72001,66000,false) &&
            CopperTimberProtectionWindow(72001,66001,false) &&
            CopperTimberProtectionWindow(72001,71991,false) &&
            CopperTimberProtectionWindow(72001,72001,false) &&
            CopperTimberProtectionWindow(72001,72100,false) &&
            !CopperTimberProtectionWindow(72001,72002,true) &&
            !CopperTimberProtectionWindow(0,72001,false),
            "keep Copper opening timber protection active from bell-6000 across the bell until first paid regular hire");
        CheckOrchard(ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,19,985,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,45,985,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,46,985,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,false,true,39,985,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,false,true,46,985,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,false,true,false,19,985,64,56),
            "recover Copper wood stock up to 46 only after woodcutters have delivered and either stall or enter protected window");
        CheckOrchard(!ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,39,219,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,39,220,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,39,240,64,56,false,20,21) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,39,240,64,56,false,20,20) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,40,249,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,40,250,64,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,true,false,19,985,55,56) &&
            !ShouldBuyFrontierWood("The Copper Rider",false,false,true,true,true,false,19,985,64,56) &&
            ShouldBuyFrontierWood("The Copper Rider",true,true,false,false,false,false,4,30,10,20) &&
            !ShouldBuyFrontierWood("The Copper Rider",true,true,false,false,false,false,4,30,10,20,false,20,20),
            "enforce Copper wood recovery post-debit cash, pending-debit, food-priority, stockpile and missing-granary guards");
        CheckOrchard(!ShouldBuyFrontierWood("The Bellfounder",false,true,true,true,true,true,19,985,64,56,true) &&
            !ShouldBuyFrontierWood("Bellfounder",false,true,true,true,true,true,34,985,64,56,true) &&
            ShouldBuyFrontierWood("The Bellfounder",false,true,true,true,true,true,14,301,64,56,true) &&
            !ShouldBuyFrontierWood("The Bellfounder",false,true,true,true,true,true,14,300,64,56,true),
            "keep staffed-stall and missing-post wood recovery strictly Copper-scoped without altering other Frontier lords");
        CheckOrchard(!CopperTimberBuildAllowed("The Copper Rider",12,20,0,true,true,false,59) &&
            CopperTimberBuildAllowed("The Copper Rider",12,20,0,true,true,false,60) &&
            !CopperTimberBuildAllowed("The Copper Rider",34,20,0,true,false,true,46) &&
            !CopperTimberBuildAllowed("The Copper Rider",17,10,0,true,false,true,49) &&
            CopperTimberBuildAllowed("The Copper Rider",17,10,0,true,false,true,50) &&
            !CopperTimberBuildAllowed("The Copper Rider",22,20,0,true,false,true,59) &&
            CopperTimberBuildAllowed("The Copper Rider",22,20,0,true,false,true,60) &&
            CopperTimberBuildAllowed("The Copper Rider",32,5,1,true,true,true,45) &&
            !CopperTimberBuildAllowed("The Copper Rider",32,5,1,true,true,true,44) &&
            CopperTimberBuildAllowed("The Copper Rider",Hovel,6,2,true,true,true,46) &&
            !CopperTimberBuildAllowed("The Copper Rider",Hovel,6,2,true,true,true,45) &&
            CopperTimberBuildAllowed("The Copper Rider",9,0,0,true,true,true,40) &&
            CopperTimberBuildAllowed("The Copper Rider",10,0,1,true,true,true,40) &&
            CopperTimberBuildAllowed("The Copper Rider",19,5,0,true,true,true,5) &&
            CopperTimberBuildAllowed("The Copper Rider",26,5,0,true,true,true,5) &&
            CopperTimberBuildAllowed("The Copper Rider",3,3,0,true,true,true,3) &&
            !CopperTimberBuildAllowed("The Copper Rider",3,3,1,true,true,true,42) &&
            CopperTimberBuildAllowed("The Copper Rider",12,20,0,true,false,false,25) &&
            CopperTimberBuildAllowed("The Bellfounder",12,20,0,true,true,true,25,true),
            "preserve Copper's 40-wood timber floor by actual wood cost across all builds while allowing zero-wood and missing survival structures");
        var wf=new Crusader.Game.WorkforceBudget();
        wf.Observe(3,0,1,1);
        wf.Observe(32,0,0,1);
        var wfReady=new Crusader.Game.WorkforceBudget();
        wfReady.Observe(3,0,1,1);
        wfReady.Observe(32,0,1,1);
        bool timberBlocked=TimberSupplyServed(true,true,true,true,72001,-1,-1,985,19);
        bool timberRecovered=TimberSupplyServed(true,true,true,true,72001,-1,-1,985,46);
        CheckOrchard(!timberBlocked && !wfReady.MayHireRegular(24,0,timberBlocked,true) &&
            timberRecovered && wfReady.MayHireRegular(24,0,timberRecovered,true) &&
            !wfReady.MayHireRegular(2,0,timberRecovered,true) &&
            !wf.MayHireRegular(24,0,timberRecovered,true),
            "recovering stalled wood to 46 restores TimberSupplyServed and regular hiring while keeping workforce reserve and vacancy gates intact");

        // Shared build boundary & castle-service guard at 71,991 and post-bell 72,001 before first paid regular hire.
        var cap = CreateTestCaptain("The Copper Rider");
        cap.SetPeaceMinutes(30);
        cap.counts[19] = 1; cap.counts[26] = 1; cap.counts[10] = 1;
        cap.counts[8] = 1; cap.counts[9] = 1; cap.counts[11] = 1; cap.counts[3] = 4; cap.counts[32] = 9;
        cap.workforce.Observe(3, 0, 1, 1);
        cap.workforce.Observe(32, 0, 1, 1);
        cap.timberOutput.Observe(69000, 100, true);
        cap.timberOutput.Observe(69500, 104, true); // delivered, stalled by 71,991
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 71991;
        hud.gold = 985;
        hud.total_food = 64;
        hud.population = 46;
        hud.resources[2] = 46;
        hud.peasants_available_for_troops = 24;
        var dummyOwn = new List<Building>();
        CheckOrchard(!cap.FrontierBuildAllowed(new Plan("fletcher", 2, 30), &hud) &&
            !cap.TryFrontierSettlementBuild(new Plan("fletcher", 2, 30), 71990, &hud, dummyOwn, null, 650, 440, "castle service") &&
            !cap.TryFrontierSettlementBuild(new Plan("mill", 1, 30), 71990, &hud, dummyOwn, null, 650, 440, "castle service") &&
            !cap.TryFrontierSettlementBuild(new Plan("bakery", 2, 30), 71990, &hud, dummyOwn, null, 650, 440, "castle service"),
            "block castle-service and ordinary builds from spending through Copper's 40-wood reserve at the shared submission boundary");
        cap.timberOutput.Observe(69700, 108, true);
        cap.peaceActive = false;
        hud.game_time = 72001;
        CheckOrchard(!cap.timberOutput.Stalled(72001) && cap.timberOutput.Stalled(72100) &&
            !cap.FrontierBuildAllowed(new Plan("fletcher", 2, 30), &hud) &&
            !cap.TryFrontierSettlementBuild(new Plan("fletcher", 2, 30), 72000, &hud, dummyOwn, null, 650, 440, "post-bell before hire") &&
            cap.FrontierTimberServed(&hud),
            "retain Copper timber reserve across bell 72,001 before first paid regular hire");
        CheckOrchard(ShouldBuyFrontierWood("The Copper Rider",false,true,true,true,false,
                cap.CopperTimberProtected(72001),35,500,64,46),
            "keep Copper wood market recovery active across the bell until first paid regular hire");
        cap.ObserveRegularHireCompletion(72002, 1);
        CheckOrchard(!cap.firstRegularHireObserved && cap.CopperTimberProtected(72002),
            "do not clear opening protection on an emergency hire without a regular hire request");
        cap.ObserveRegularHireRequest(72001, 1);
        cap.ObserveRegularHireCompletion(72002, 1);
        CheckOrchard(!cap.firstRegularHireObserved && cap.CopperTimberProtected(72002),
            "do not clear opening protection before native troops_produced confirms the paid regular hire");
        cap.ObserveRegularHireCompletion(72002, 2);
        hud.game_time = 72002;
        CheckOrchard(cap.firstRegularHireObserved && !cap.CopperTimberProtected(72002) &&
            cap.FrontierBuildAllowed(new Plan("fletcher", 2, 30), &hud),
            "release opening-window build restriction once the first paid regular hire settles while timber is fresh");
        hud.game_time = 72100;
        CheckOrchard(cap.timberOutput.Stalled(72100) &&
            !cap.TryFrontierSettlementBuild(new Plan("fletcher", 2, 30), 72100, &hud, dummyOwn, null, 650, 440, "stalled post-hire") &&
            cap.FrontierTimberServed(&hud) &&
            cap.workforce.MayHireRegular(24, 0, cap.FrontierTimberServed(&hud), true),
            "continue protecting Copper's 40-wood floor whenever timber stalls after the bell");

        // QA Finding 1 regression: missing first mercenary post recovery path from 34 wood -> 54 wood -> post build -> first paid hire.
        var capPost = CreateTestCaptain("The Copper Rider");
        capPost.SetPeaceMinutes(30);
        capPost.counts[19] = 1; capPost.counts[26] = 1; capPost.counts[10] = 1;
        capPost.counts[3] = 2; capPost.counts[32] = 6; // counts[8]==0, counts[9]==0, counts[108]==0
        capPost.workforce.Observe(3, 0, 1, 1);
        capPost.workforce.Observe(32, 0, 1, 1);
        capPost.timberOutput.Observe(68000, 80, true);
        capPost.timberOutput.Observe(68500, 84, true); // previously productive, stalled in late peace
        capPost.foodOutput.Observe(68000, 60, true);
        capPost.foodOutput.Observe(71500, 68, true); // fresh local food service
        var postHud = default(E.PlayStateReturnData);
        postHud.game_time = 71800;
        postHud.gold = 985;
        postHud.total_food = 60;
        postHud.population = 56;
        postHud.resources[2] = 34;
        postHud.peasants_available_for_troops = 24;
        var postPlan = new Plan("post", 1, 30);
        var hovelPlan = new Plan("hovel", 8, 30);
        var orchardPlan = new Plan("orchard", 12, 30);
        var fletcherPlan = new Plan("fletcher", 1, 30);
        // Simulate 5-wood market recovery batches from 34: must advance 34 -> 39 -> 44 -> 49 -> 54 (not stall at 49).
        int[] expectedWood = { 39, 44, 49, 54 };
        for (int step = 0; step < expectedWood.Length; step++) {
            bool needsPost = !capPost.firstRegularHireObserved && Count(capPost.counts, 8) == 0;
            CheckOrchard(needsPost && ShouldBuyFrontierWood(capPost.frontierName, false, true, true, true,
                capPost.timberOutput.Stalled(postHud.game_time), capPost.CopperTimberProtected(postHud.game_time),
                postHud.resources[2], postHud.gold, postHud.total_food, postHud.population, needsPost),
                "continue buying 5-wood recovery batches until stock covers 40-wood floor plus 10-wood post cost");
            postHud.resources[2] += 5;
            postHud.gold -= 20;
            postHud.game_time += 50;
            CheckOrchard(postHud.resources[2] == expectedWood[step], "track 5-wood batch step " + expectedWood[step]);
            if (postHud.resources[2] == 49) {
                CheckOrchard(!capPost.FrontierBuildAllowed(postPlan, &postHud) &&
                    !capPost.TryFrontierSettlementBuild(postPlan, postHud.game_time, &postHud, dummyOwn, null, 650, 440, "post at 49") &&
                    !capPost.FrontierBuildAllowed(hovelPlan, &postHud) &&
                    !capPost.FrontierBuildAllowed(orchardPlan, &postHud),
                    "still block post and non-post builds at 49 wood while missing first post");
            }
        }
        // At 54 wood: recovery stops, non-post builds remain blocked from sawtoothing below 50,
        // and the missing first mercenary post IS allowed by both FrontierBuildAllowed and CopperTimberBuildAllowed.
        CheckOrchard(!ShouldBuyFrontierWood(capPost.frontierName, false, true, true, true,
                capPost.timberOutput.Stalled(postHud.game_time), capPost.CopperTimberProtected(postHud.game_time),
                postHud.resources[2], postHud.gold, postHud.total_food, postHud.population, true) &&
            !capPost.FrontierBuildAllowed(hovelPlan, &postHud) &&
            !capPost.TryFrontierSettlementBuild(hovelPlan, postHud.game_time, &postHud, dummyOwn, null, 650, 440, "hovel blocked for post") &&
            !capPost.FrontierBuildAllowed(orchardPlan, &postHud) &&
            !capPost.FrontierBuildAllowed(fletcherPlan, &postHud) &&
            capPost.CopperTimberBuildAllowed(postPlan, &postHud) &&
            capPost.FrontierBuildAllowed(postPlan, &postHud),
            "at 54 wood preserve 10 wood for the missing first mercenary post while blocking non-post builds");
        // Apply native 10-wood post debit (54 -> 44 >= 40) and observe post ownership: peace, stone, timber, food and workforce gates stay intact.
        postHud.resources[2] -= MapperWoodCost(postPlan.Building.Mapper);
        capPost.counts[8] = 1;
        CheckOrchard(postHud.resources[2] == 44 &&
            capPost.peaceActive && CastleServicePolicy.StoneReserve(Count(capPost.counts, 9) > 0) == 15 &&
            capPost.FrontierTimberServed(&postHud) && capPost.FrontierFoodServed(&postHud) &&
            capPost.workforce.MayHireRegular(24, 0, capPost.FrontierTimberServed(&postHud), capPost.FrontierFoodServed(&postHud)),
            "building the first mercenary post leaves >= 40 wood and qualifies timber, food and workforce while keeping peace and 15-stone reserve intact");
        // Cross peace bell and settle first paid regular hire -> protection releases cleanly.
        capPost.peaceActive = false;
        postHud.game_time = 72001;
        capPost.ObserveRegularHireRequest(72001, 0);
        capPost.ObserveRegularHireCompletion(72002, 1);
        postHud.game_time = 72002;
        postHud.gold -= UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, &postHud);
        postHud.peasants_available_for_troops -= 1;
        CheckOrchard(capPost.firstRegularHireObserved && !capPost.CopperTimberProtected(72002) &&
            capPost.FrontierTimberServed(&postHud) && capPost.FrontierFoodServed(&postHud) &&
            capPost.workforce.MayHireRegular(postHud.peasants_available_for_troops, 0,
                capPost.FrontierTimberServed(&postHud), capPost.FrontierFoodServed(&postHud)),
            "complete missing-post recovery through first paid regular hire and release opening protection");

        // End-to-end low-stock recovery timeline across the peace bell (71,750 -> 72,101) with zero local food deliveries.
        var capSim = CreateTestCaptain("The Copper Rider");
        capSim.SetPeaceMinutes(30);
        capSim.counts[19] = 1; capSim.counts[26] = 1; capSim.counts[10] = 1;
        capSim.counts[8] = 1; capSim.counts[9] = 1; capSim.counts[11] = 1; capSim.counts[3] = 4; capSim.counts[32] = 9;
        capSim.workforce.Observe(3, 0, 1, 1);
        capSim.workforce.Observe(32, 0, 1, 1); // staffed orchard, zero local deliveries
        capSim.timberOutput.Observe(68000, 100, true);
        capSim.timberOutput.Observe(68500, 104, true); // delivered and stalled
        var shud = default(E.PlayStateReturnData);
        shud.game_time = 71749;
        shud.gold = 985;
        shud.population = 56;
        shud.total_food = 56;
        shud.resources[10] = 56;
        shud.resources[2] = 20;
        shud.peasants_available_for_troops = 24;
        shud.trade_buy_amounts[10] = 5; shud.trade_buy_costs[10] = 40;
        shud.trade_buy_amounts[2] = 5; shud.trade_buy_costs[2] = 20;
        capSim.ObserveReplayEconomy(&shud);
        for (int t = 71750; t <= 72100; t += 50) {
            if (t > 71750) { shud.resources[10] -= 2; shud.total_food -= 2; }
            if (t > 72000) capSim.peaceActive = false;
            shud.game_time = t;
            capSim.ObserveReplayEconomy(&shud);
            CheckOrchard(!capSim.TryFrontierSettlementBuild(new Plan("fletcher", 2, 30), t, &shud, dummyOwn, null, 650, 440, "low-stock castle service"),
                "defer 20-wood fletcher while wood stock recovers from 20 across the bell");
            bool wWood = ShouldBuyFrontierWood(capSim.frontierName, false, true, true, true,
                capSim.timberOutput.Stalled(t), capSim.CopperTimberProtected(t), shud.resources[2], shud.gold, shud.total_food, shud.population);
            bool wBread = ShouldBuyFrontierBread(capSim.frontierName, false, shud.total_food, 80, shud.population, shud.gold);
            bool bWood, bBread;
            SelectFrontierProvisionOrders(capSim.frontierName, wWood, wBread, shud.total_food, shud.population,
                ref capSim.lastCopperProvisionBread, out bWood, out bBread);
            CheckOrchard(!(bWood && bBread), "never issue Copper wood and bread purchases on the same 50-tick update");
            if (bWood) capSim.RecordMarketOrder(Enums.Goods.STORED_WOOD_PLANKS, true);
            if (bBread) capSim.RecordMarketOrder(Enums.Goods.STORED_FOOD_BREAD, true);
            shud.game_time = t + 1;
            if (bWood) { shud.resources[2] += 5; shud.gold -= 20; }
            if (bBread) { shud.resources[10] += 5; shud.total_food += 5; shud.gold -= 40; }
            capSim.ObserveReplayEconomy(&shud);
        }
        CheckOrchard(shud.resources[2] >= 40 && shud.total_food >= shud.population &&
            capSim.previousFoodBuy > 0 && capSim.lastFoodBuy > capSim.previousFoodBuy &&
            capSim.FrontierTimberServed(&shud) && capSim.FrontierFoodServed(&shud) &&
            capSim.workforce.MayHireRegular(24, 0, capSim.FrontierTimberServed(&shud), capSim.FrontierFoodServed(&shud)) &&
            !capSim.TryFrontierSettlementBuild(new Plan("fletcher", 2, 30), 72101, &shud, dummyOwn, null, 650, 440, "bell pre-hire guard"),
            "recover low wood and paid bread receipts across the bell while guarding pre-hire construction");
    }

    private static void CheckCopperPaidSupplyHireCashGuard()
    {
        // Verify offline-safe native troop gold costs match GameData.getChimpGoldCost.
        CheckOrchard(UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER) == 12 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN) == 20 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_SPEARMAN) == 8 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_PIKEMAN) == 20 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_SWORDSMAN) == 40 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ENGINEER) == 30 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW) == 75 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SLAVE) == 5 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER) == 12 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN) == 80 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER) == 40 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEALER) == 100 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER) == 25 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH) == 100 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_LADDERMAN, 6, 120) == 6 &&
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH, 6, 120) == 120,
            "match exact native troop gold costs");

        // QA Finding 2 exact counterexample: Copper with zero local food deliveries, staffed orchard,
        // 2 qualifying bread receipts, food 60 at pop 56, 24 available workers, 0 fighters, and 200 gold.
        var cap = CreateTestCaptain("The Copper Rider");
        cap.SetPeaceMinutes(30);
        cap.peaceActive = false;
        cap.counts[8] = 1; cap.counts[19] = 1; cap.counts[26] = 1; cap.counts[10] = 1;
        cap.counts[3] = 2; cap.counts[32] = 4;
        cap.workforce.Observe(3, 0, 1, 1);
        cap.workforce.Observe(32, 0, 1, 1); // staffed orchard, ZERO local deliveries
        cap.timberOutput.Observe(69000, 100, true);
        cap.timberOutput.Observe(71500, 108, true); // fresh local timber
        cap.previousFoodBuy = 71802;
        cap.lastFoodBuy = 71902;
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 72001;
        hud.gold = 200;
        hud.population = 56;
        hud.total_food = 60;
        hud.resources[2] = 60;
        hud.peasants_available_for_troops = 24;

        CheckOrchard(cap.FrontierFoodServed(&hud) && cap.FrontierTimberServed(&hud) &&
            cap.workforce.MayHireRegular(24, 0, true, true) &&
            cap.CopperPaidSupplyActive(&hud) && cap.CopperPaidSupplyReserve(&hud) == 200,
            "detect active paid-food fallback requiring 200 operating cash reserve");

        // Real RecruitFrontier and RecruitFrontierUnit MUST refuse to issue any order at gold=200
        // (returning cleanly without P/Invoke or setting regularHireRequested), keeping food service true.
        cap.RecruitFrontier(72000, &hud);
        CheckOrchard(!cap.regularHireRequested && cap.nextFrontierHire == 0 && cap.FrontierFoodServed(&hud),
            "block low-garrison ordinary recruitment at 200 gold when Copper relies on paid food supply");
        CheckOrchard(!cap.RecruitFrontierUnit(72000, &hud, Enums.eChimps.CHIMP_TYPE_ARAB_BOW) &&
            !cap.RecruitFrontierUnit(72000, &hud, Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER) &&
            !cap.regularHireRequested && cap.FrontierFoodServed(&hud),
            "enforce paid-food operating reserve at the RecruitFrontierUnit order boundary");

        // Exact cash boundaries (Sling 12g: 211 rejected, 212 allowed; ArabBow 75g: 274 rejected, 275 allowed).
        hud.gold = 211;
        CheckOrchard(!cap.RecruitFrontierUnit(72000, &hud, Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER) &&
            !CopperRegularHirePreservesPaidSupply("The Copper Rider", false, true, 211, 0, 12) &&
            CopperRegularHirePreservesPaidSupply("The Copper Rider", false, true, 212, 0, 12) &&
            !CopperRegularHirePreservesPaidSupply("The Copper Rider", false, true, 274, 0, 75) &&
            CopperRegularHirePreservesPaidSupply("The Copper Rider", false, true, 275, 0, 75),
            "require post-hire cash >= 200 at exact unit gold cost boundaries");

        // Verify food service AND regular workforce eligibility remain true BOTH before and after 75g ArabBow debit.
        hud.gold = 275;
        CheckOrchard(cap.FrontierFoodServed(&hud) &&
            cap.workforce.MayHireRegular(hud.peasants_available_for_troops, 0, cap.FrontierTimberServed(&hud), cap.FrontierFoodServed(&hud)) &&
            CopperRegularHirePreservesPaidSupply(cap.frontierName, false, cap.CopperPaidSupplyActive(&hud),
                hud.gold, cap.PendingGoldDebits(hud.game_time), UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, &hud)),
            "approve 75-gold Arab bowman at 275 gold with paid food service active");
        cap.ObserveRegularHireRequest(72001, 0);
        hud.game_time = 72002;
        hud.gold -= UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, &hud); // 275 -> 200
        hud.peasants_available_for_troops -= 1; // 24 -> 23
        cap.ObserveRegularHireCompletion(72002, 1);
        CheckOrchard(hud.gold == 200 && cap.firstRegularHireObserved &&
            cap.FrontierFoodServed(&hud) && cap.FrontierTimberServed(&hud) &&
            cap.workforce.MayHireRegular(hud.peasants_available_for_troops, 0, cap.FrontierTimberServed(&hud), cap.FrontierFoodServed(&hud)),
            "keep paid food service and workforce eligibility intact after the 75-gold first ordinary hire settles");

        // Pending gold debits (same-tick pending bread buy -40g and pending inn build -100g) must be accounted for.
        hud.game_time = 72001;
        hud.gold = 275;
        cap.pendingTrades.Add(new ReplayTrade { Kind="buy", Issued=72001, Good=10, Quantity=5, QuotedGold=-40 });
        CheckOrchard(cap.PendingGoldDebits(72001) == 40 && cap.CopperPaidSupplyReserve(&hud) == 240 &&
            !cap.RecruitFrontierUnit(72000, &hud, Enums.eChimps.CHIMP_TYPE_ARAB_BOW) &&
            CopperRegularHirePreservesPaidSupply(cap.frontierName, false, cap.CopperPaidSupplyActive(&hud),
                hud.gold, cap.PendingGoldDebits(72001), UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER, &hud)),
            "subtract pending market buy debits before approving ordinary hires under paid food service");
        // Expired pending trade (> 16 ticks old) must not inflate PendingGoldDebits.
        CheckOrchard(cap.PendingGoldDebits(72020) == 0, "ignore expired pending trades in PendingGoldDebits");
        cap.pendingTrades.Clear();

        cap.settlementRequests[22] = new SettlementRequest {
            X=648, Y=445, Expires=72081, GoldCost=100, Name="inn", Existing=new HashSet<uint>()
        };
        CheckOrchard(cap.PendingGoldDebits(72001) == 100 && cap.CopperPaidSupplyReserve(&hud) == 300 &&
            !cap.RecruitFrontierUnit(72000, &hud, Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER),
            "subtract pending gold-costing building debits before approving ordinary hires under paid food service");
        cap.settlementRequests.Clear();

        // Gold-costing building (100g inn) at shared build boundary must not break active paid-food reserve at 250g.
        hud.gold = 250;
        CheckOrchard(!cap.TryFrontierSettlementBuild(new Plan("inn", 1, 30), 72000, &hud, new List<Building>(), null, 648, 445, "inn vs paid reserve"),
            "prevent a 100-gold building at the shared build boundary from breaking Copper's 200-gold paid-food reserve");

        // When local food production is healthy, CopperPaidSupplyActive is false so 200-gold reserve does not apply.
        cap.foodOutput.Observe(70000, 40, true);
        cap.foodOutput.Observe(71500, 48, true);
        hud.gold = 200;
        CheckOrchard(!cap.CopperPaidSupplyActive(&hud) && cap.CopperPaidSupplyReserve(&hud) == 0 &&
            CopperRegularHirePreservesPaidSupply(cap.frontierName, false, false, 200, 0, 75),
            "do not impose paid-supply 200-gold hire cap when local food delivery already serves Copper");

        // QA Finding 2 (Bram #2920): stalled local orchard with food == pop (50) and 230 gold
        // must keep paid-supply cash reserve active through the haul stall and reject 75g Arab bowman.
        var capStall = CreateTestCaptain("The Copper Rider");
        capStall.SetPeaceMinutes(30);
        capStall.peaceActive = false;
        capStall.counts[8] = 1; capStall.counts[19] = 1; capStall.counts[26] = 1; capStall.counts[10] = 1;
        capStall.counts[3] = 2; capStall.counts[32] = 4;
        capStall.workforce.Observe(3, 0, 1, 1);
        capStall.workforce.Observe(32, 0, 1, 1);
        capStall.timberOutput.Observe(69000, 100, true);
        capStall.timberOutput.Observe(71500, 108, true); // fresh timber
        capStall.foodOutput.Observe(68000, 40, true);
        capStall.foodOutput.Observe(69000, 44, true); // prior output, stalled by 72,001
        capStall.previousFoodBuy = 71802;
        capStall.lastFoodBuy = 71902;
        var stallHud = default(E.PlayStateReturnData);
        stallHud.game_time = 72001;
        stallHud.gold = 230;
        stallHud.population = 50;
        stallHud.total_food = 50;
        stallHud.resources[2] = 60;
        stallHud.peasants_available_for_troops = 24;
        stallHud.trade_buy_costs[(int)Enums.Goods.STORED_FOOD_BREAD] = 40;
        stallHud.trade_buy_costs[(int)Enums.Goods.STORED_WOOD_PLANKS] = 20;
        CheckOrchard(capStall.foodOutput.Stalled(72001) &&
            capStall.CopperPaidSupplyActive(&stallHud) &&
            capStall.CopperPaidSupplyReserve(&stallHud) == 200 &&
            !capStall.RecruitFrontierUnit(72000, &stallHud, Enums.eChimps.CHIMP_TYPE_ARAB_BOW),
            "keep Copper paid-supply cash guard active during local food haul stall even when stock == population");
        // Replenishing stock above population (50 -> 55) while orchard remains stalled must NOT disable the guard.
        stallHud.total_food = 55;
        CheckOrchard(capStall.CopperPaidSupplyActive(&stallHud) &&
            !capStall.RecruitFrontierUnit(72000, &stallHud, Enums.eChimps.CHIMP_TYPE_ARAB_BOW),
            "keep Copper paid-supply cash guard active after bread replenishment while local orchard remains stalled");
        // At 275 gold, 75g Arab bowman is allowed and its unsettled hire debit must guard concurrent spending through settlement.
        stallHud.gold = 275;
        CheckOrchard(CopperRegularHirePreservesPaidSupply(capStall.frontierName, false, capStall.CopperPaidSupplyActive(&stallHud),
            stallHud.gold, capStall.PendingGoldDebits(stallHud.game_time), UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, &stallHud)),
            "approve 75-gold hire at 275 gold during food haul stall");
        capStall.ObserveRegularHireRequest(72001, 0, UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, &stallHud));
        CheckOrchard(capStall.PendingGoldDebits(72001) == 75 &&
            capStall.CopperPaidSupplyReserve(&stallHud) == 275 &&
            !capStall.TryBuyFrontierGoods(&stallHud, Enums.Goods.STORED_FOOD_BREAD, 200, false) &&
            !capStall.TryBuyFrontierGoods(&stallHud, Enums.Goods.STORED_WOOD_PLANKS, 200, false) &&
            !capStall.TryFrontierSettlementBuild(new Plan("inn", 1, 30), 72001, &stallHud, new List<Building>(), null, 648, 445, "inn during pending hire") &&
            !capStall.RecruitFrontierUnit(72001, &stallHud, Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER),
            "include unsettled regular hire gold cost in PendingGoldDebits to guard concurrent spending through settlement");
        stallHud.game_time = 72002;
        stallHud.gold -= 75;
        stallHud.peasants_available_for_troops -= 1;
        capStall.ObserveRegularHireCompletion(72002, 1);
        CheckOrchard(capStall.firstRegularHireObserved && capStall.PendingGoldDebits(72002) == 0 &&
            stallHud.gold == 200 && capStall.FrontierFoodServed(&stallHud) &&
            capStall.workforce.MayHireRegular(stallHud.peasants_available_for_troops, 0,
                capStall.FrontierTimberServed(&stallHud), capStall.FrontierFoodServed(&stallHud)),
            "clear pending hire gold debit on native settlement while keeping paid food service and workforce intact");
        // Fresh local food output resumes -> stall guard releases cleanly (and stalled timber with wood >= 40 also activates guard).
        capStall.foodOutput.Observe(72100, 48, true);
        stallHud.game_time = 72101;
        CheckOrchard(!capStall.CopperPaidSupplyActive(&stallHud) && capStall.CopperPaidSupplyReserve(&stallHud) == 0,
            "release paid-supply cash guard once fresh local food and timber output both resume");
        stallHud.game_time = 74001; // timberOutput last at 71,500 -> stalled despite wood == 60
        CheckOrchard(capStall.timberOutput.Stalled(74001) && capStall.CopperPaidSupplyActive(&stallHud) &&
            capStall.CopperPaidSupplyReserve(&stallHud) == 200,
            "keep paid-supply cash guard active during a local timber haul stall even when wood >= 40");

        // Maintainability resilience: a replay recording failure (economyFailed=true) must not disable live
        // PendingGoldDebits or ObserveProvisionPurchase settlement tracking.
        var capResilient = CreateTestCaptain("The Copper Rider");
        capResilient.recordMatch = true;
        capResilient.economyFailed = true;
        var rhud = default(E.PlayStateReturnData);
        rhud.game_time = 1000; rhud.gold = 500; rhud.resources[10] = 40;
        rhud.trade_buy_amounts[10] = 5; rhud.trade_buy_costs[10] = 40;
        capResilient.ObserveReplayEconomy(&rhud);
        capResilient.RecordMarketOrder(Enums.Goods.STORED_FOOD_BREAD, true);
        CheckOrchard(capResilient.playerOrders.TradeSubmitted != null &&
            capResilient.PendingGoldDebits(1000) == 40,
            "keep live TradeSubmitted callback and PendingGoldDebits working even if replay sample recording fails");
        rhud.game_time = 1001; rhud.gold = 460; rhud.resources[10] = 45;
        capResilient.ObserveReplayEconomy(&rhud);
        CheckOrchard(capResilient.lastFoodBuy == 1001 && capResilient.PendingGoldDebits(1001) == 0 &&
            capResilient.economyLedger.Count == 0,
            "settle live provision receipts after replay recording failure without writing partial replay ledger");

        // Other Frontier lords (Bellfounder) remain completely unaffected.
        var capBell = CreateTestCaptain("The Bellfounder");
        capBell.counts[19] = 1; capBell.counts[26] = 1;
        capBell.previousFoodBuy = 71802; capBell.lastFoodBuy = 71902;
        CheckOrchard(!capBell.CopperPaidSupplyActive(&hud) && capBell.CopperPaidSupplyReserve(&hud) == 0 &&
            CopperRegularHirePreservesPaidSupply("The Bellfounder", false, true, 200, 0, 75),
            "keep paid-supply hire cash guard strictly Copper-scoped");
    }

    private static void CheckReplayTradeSettlementMatching()
    {
        // Provision scheduling: stagger Copper's simultaneous wood + bread orders across 50-tick economy updates
        // while keeping food urgent priority and leaving other Frontier lords unchanged.
        bool lastBread = false, buyWood, buyBread;
        SelectFrontierProvisionOrders("The Copper Rider", true, true, 56, 56, ref lastBread, out buyWood, out buyBread);
        CheckOrchard(buyBread && !buyWood && lastBread,
            "stagger Copper simultaneous wood and bread needs by prioritizing bread on the first turn");
        SelectFrontierProvisionOrders("The Copper Rider", true, true, 61, 56, ref lastBread, out buyWood, out buyBread);
        CheckOrchard(buyWood && !buyBread && !lastBread,
            "alternate to wood on the next Copper turn when both provisions remain needed and food is safe");
        SelectFrontierProvisionOrders("The Copper Rider", true, true, 50, 56, ref lastBread, out buyWood, out buyBread);
        CheckOrchard(buyBread && !buyWood && lastBread,
            "always prioritize Copper bread over wood when food drops below population");
        SelectFrontierProvisionOrders("The Bellfounder", true, true, 56, 56, ref lastBread, out buyWood, out buyBread);
        CheckOrchard(buyWood && buyBread,
            "leave provision scheduling unchanged for other Frontier lords");

        // Grouped settlement corroboration in ReplayEconomy: concurrent wood + bread on the same frame
        // must corroborate BOTH receipts without double-counting, restoring Copper's zero-local-delivery paid fallback
        // while preserving Bellfounder invariance.
        var capPay = CreateTestCaptain("The Copper Rider");
        capPay.SetPeaceMinutes(30);
        capPay.counts[19] = 1; capPay.counts[26] = 1; capPay.counts[10] = 1;
        capPay.workforce.Observe(3, 0, 1, 1);
        capPay.workforce.Observe(32, 0, 1, 1); // staffed orchard, ZERO local food deliveries
        capPay.timberOutput.Observe(68000, 100, true);
        capPay.timberOutput.Observe(68500, 104, true); // delivered and stalled by 71,800
        var phud = default(E.PlayStateReturnData);
        phud.game_time = 71800;
        phud.gold = 985;
        phud.population = 56;
        phud.total_food = 51;
        phud.resources[10] = 51;
        phud.resources[2] = 35;
        phud.trade_buy_amounts[10] = 5; phud.trade_buy_costs[10] = 40;
        phud.trade_buy_amounts[2] = 5; phud.trade_buy_costs[2] = 20;
        capPay.ObserveReplayEconomy(&phud);
        phud.game_time = 71801;
        capPay.ObserveReplayEconomy(&phud);
        capPay.RecordMarketOrder(Enums.Goods.STORED_WOOD_PLANKS, true);
        capPay.RecordMarketOrder(Enums.Goods.STORED_FOOD_BREAD, true);
        phud.game_time = 71802;
        phud.resources[2] += 5;
        phud.resources[10] += 5;
        phud.total_food += 5;
        phud.gold -= 60;
        capPay.ObserveReplayEconomy(&phud);
        CheckOrchard(capPay.lastFoodBuy == 71802 && capPay.lastWoodBuy == 71802 &&
            capPay.previousFoodBuy == -1 && capPay.pendingTrades.Count == 0,
            "corroborate first concurrent wood and bread settlement on a shared frame");
        var capLedger = CreateTestCaptain("The Copper Rider");
        capLedger.recordMatch = true;
        capLedger.economyClock = 71801;
        capLedger.economyGold = 985;
        capLedger.priorStocks[2] = 35;
        capLedger.priorStocks[10] = 51;
        capLedger.buyAmounts[2] = 5; capLedger.buyPrices[2] = 20;
        capLedger.buyAmounts[10] = 5; capLedger.buyPrices[10] = 40;
        capLedger.RecordMarketOrder(Enums.Goods.STORED_WOOD_PLANKS, true);
        capLedger.RecordMarketOrder(Enums.Goods.STORED_FOOD_BREAD, true);
        capLedger.SettleReplayOrders(&phud, false);
        CheckOrchard(capLedger.economyLedger.Count == 2 &&
            (int)capLedger.economyLedger[0].GetType().GetProperty("goldDelta").GetValue(capLedger.economyLedger[0], null) == -20 &&
            (int)capLedger.economyLedger[1].GetType().GetProperty("goldDelta").GetValue(capLedger.economyLedger[1], null) == -40,
            "record attributable per-trade gold deltas (-20 and -40) in economy ledger without double-counting aggregate -60");
        phud.game_time = 71900;
        capPay.ObserveReplayEconomy(&phud);
        phud.game_time = 71901;
        capPay.ObserveReplayEconomy(&phud);
        capPay.RecordMarketOrder(Enums.Goods.STORED_WOOD_PLANKS, true);
        capPay.RecordMarketOrder(Enums.Goods.STORED_FOOD_BREAD, true);
        phud.game_time = 71902;
        phud.resources[2] += 5;
        phud.resources[10] += 5;
        phud.total_food += 5;
        phud.gold -= 60;
        capPay.ObserveReplayEconomy(&phud);
        CheckOrchard(capPay.previousFoodBuy == 71802 && capPay.lastFoodBuy == 71902 &&
            capPay.previousWoodBuy == 71802 && capPay.lastWoodBuy == 71902 &&
            capPay.FrontierFoodServed(&phud) && capPay.FrontierTimberServed(&phud) &&
            capPay.workforce.MayHireRegular(24, 0, capPay.FrontierTimberServed(&phud), capPay.FrontierFoodServed(&phud)),
            "qualify Copper paid food fallback and timber recovery with zero local food deliveries across grouped settlements");
        capPay.frontierName = "The Bellfounder";
        CheckOrchard(!capPay.FrontierFoodServed(&phud) &&
            !capPay.workforce.MayHireRegular(24, 0, capPay.FrontierTimberServed(&phud), capPay.FrontierFoodServed(&phud)),
            "keep staffed zero-delivery paid fallback Copper-only even after grouped receipt confirmation");

        // Anti-double-counting, competing-explanation, and transfer preservation guards for MatchSettledReplayTrades:
        var dupBread = new List<ReplayTrade> {
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 },
            new ReplayTrade { Kind="buy", Issued=101, Good=10, Quantity=5, QuotedGold=-40 }
        };
        CheckOrchard(MatchSettledReplayTrades(dupBread, 102, true, false, -40, g => g == 10 ? 5 : 0).Count == 0,
            "reject duplicate same-good pending orders to prevent double-counting one stock delta");
        var ambigQuotes = new List<ReplayTrade> {
            new ReplayTrade { Kind="buy", Issued=100, Good=2, Quantity=5, QuotedGold=-20 },
            new ReplayTrade { Kind="buy", Issued=100, Good=11, Quantity=5, QuotedGold=-20 }
        };
        CheckOrchard(MatchSettledReplayTrades(ambigQuotes, 101, true, false, -20, g => (g == 2 || g == 11) ? 5 : 0).Count == 0,
            "reject ambiguous equal-quote subsets when only one trade's gold delta occurred");
        var noisyFrame = new List<ReplayTrade> {
            new ReplayTrade { Kind="buy", Issued=100, Good=2, Quantity=5, QuotedGold=-20 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 }
        };
        CheckOrchard(MatchSettledReplayTrades(noisyFrame, 101, true, false, -90, g => (g == 2 || g == 10) ? 5 : 0).Count == 0,
            "reject grouped orders when an unrelated gold debit confounds the frame total");
        var singleGift = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=2, OtherSeat=2, Quantity=5, QuotedGold=0 }
        };
        CheckOrchard(MatchSettledReplayTrades(singleGift, 101, true, false, 0, g => g == 2 ? -5 : 0).Count == 1,
            "preserve single transfer corroboration when unambiguous");
        // QA Finding 3a: outgoing grain transfer alongside failed-gold bread buy at goldDelta=0 must preserve transfer.
        var giftWithFailedBread = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=9, OtherSeat=2, Quantity=3, QuotedGold=0 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 }
        };
        var giftSettled = MatchSettledReplayTrades(giftWithFailedBread, 101, true, false, 0,
            g => g == 9 ? -3 : g == 10 ? 5 : 0);
        CheckOrchard(giftSettled.Count == 1 && giftSettled[0].Kind == "transfer" && giftSettled[0].Good == 9,
            "preserve corroborated outgoing transfer when an unrelated pending market buy fails its gold check");
        // QA Finding 3b: duplicate same-good bread buys must remain competing explanations against an equal-quote buy.
        var dupBreadAndEqualOther = new List<ReplayTrade> {
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 },
            new ReplayTrade { Kind="buy", Issued=101, Good=10, Quantity=5, QuotedGold=-40 },
            new ReplayTrade { Kind="buy", Issued=100, Good=2, Quantity=5, QuotedGold=-40 }
        };
        CheckOrchard(MatchSettledReplayTrades(dupBreadAndEqualOther, 102, true, false, -40,
            g => (g == 10 || g == 2) ? 5 : 0).Count == 0,
            "carry duplicate same-good market orders as competing explanations against equal-quote orders");
        // Duplicate same-good bread (-40) + distinct wood (-20): -20 uniquely confirms wood; -60 stays ambiguous (0).
        var dupBreadAndDistinctWood = new List<ReplayTrade> {
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 },
            new ReplayTrade { Kind="buy", Issued=101, Good=10, Quantity=5, QuotedGold=-40 },
            new ReplayTrade { Kind="buy", Issued=100, Good=2, Quantity=5, QuotedGold=-20 }
        };
        var distinctWoodSettled = MatchSettledReplayTrades(dupBreadAndDistinctWood, 102, true, false, -20,
            g => (g == 10 || g == 2) ? 5 : 0);
        CheckOrchard(distinctWoodSettled.Count == 1 && distinctWoodSettled[0].Good == 2 &&
            MatchSettledReplayTrades(dupBreadAndDistinctWood, 102, true, false, -60,
                g => (g == 10 || g == 2) ? 5 : 0).Count == 0,
            "allow a uniquely priced distinct-good order while rejecting ambiguous duplicate-good sums");
        // Same-good transfer vs market sell conflict: rejected at +30 (compatible sale) and +50 (unexplained
        // non-zero goldDelta), confirmed at 0 (zero goldDelta excludes the +30 sale), always keeping stone transfer.
        var sameGoodConflictWithStone = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=9, OtherSeat=2, Quantity=3, QuotedGold=0 },
            new ReplayTrade { Kind="sell", Issued=100, Good=9, Quantity=3, QuotedGold=30 },
            new ReplayTrade { Kind="transfer", Issued=100, Good=4, OtherSeat=3, Quantity=5, QuotedGold=0 }
        };
        var conflictAt30 = MatchSettledReplayTrades(sameGoodConflictWithStone, 101, true, false, 30,
            g => g == 9 ? -3 : g == 4 ? -5 : 0);
        var conflictAt50 = MatchSettledReplayTrades(sameGoodConflictWithStone, 101, true, false, 50,
            g => g == 9 ? -3 : g == 4 ? -5 : 0);
        var excludedAt0 = MatchSettledReplayTrades(sameGoodConflictWithStone, 101, true, false, 0,
            g => g == 9 ? -3 : g == 4 ? -5 : 0);
        CheckOrchard(conflictAt30.Count == 1 && conflictAt30[0].Good == 4 &&
            conflictAt50.Count == 1 && conflictAt50[0].Good == 4 &&
            excludedAt0.Count == 2 && excludedAt0.All(t => t.Kind == "transfer"),
            "reject same-good transfer/market conflicts when the sale is compatible or gold is confounded, confirm when excluded");
        // Distinct-good transfer + matching market buy settle together cleanly; multiple transfers survive failed bread buy.
        var giftAndValidBuy = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=9, OtherSeat=2, Quantity=3, QuotedGold=0 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 }
        };
        CheckOrchard(MatchSettledReplayTrades(giftAndValidBuy, 101, true, false, -40,
            g => g == 9 ? -3 : g == 10 ? 5 : 0).Count == 2,
            "corroborate distinct-good transfer and matching market buy settling on the same frame");
        var twoGiftsAndFailedBuy = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=9, OtherSeat=2, Quantity=3, QuotedGold=0 },
            new ReplayTrade { Kind="transfer", Issued=100, Good=4, OtherSeat=3, Quantity=5, QuotedGold=0 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 }
        };
        var twoGiftsSettled = MatchSettledReplayTrades(twoGiftsAndFailedBuy, 101, true, false, 0,
            g => g == 9 ? -3 : g == 4 ? -5 : g == 10 ? 5 : 0);
        CheckOrchard(twoGiftsSettled.Count == 2 && twoGiftsSettled.All(t => t.Kind == "transfer"),
            "preserve multiple distinct-good transfers when an unrelated market buy fails its gold check");
        // QA Finding 3 (Bram #2920): 5-wood gift + 5-wood sale (+20) + 5-bread buy (-40) at goldDelta=-40
        // uniquely corroborates both the bread buy and the wood gift because gold attribution rules out the wood sale.
        var giftWithExcludedSale = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=2, OtherSeat=2, Quantity=5, QuotedGold=0 },
            new ReplayTrade { Kind="sell", Issued=100, Good=2, Quantity=5, QuotedGold=20 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 }
        };
        var excludedSaleSettled = MatchSettledReplayTrades(giftWithExcludedSale, 101, true, false, -40,
            g => g == 2 ? -5 : g == 10 ? 5 : 0);
        CheckOrchard(excludedSaleSettled.Count == 2 &&
            excludedSaleSettled.Any(t => t.Kind == "buy" && t.Good == 10) &&
            excludedSaleSettled.Any(t => t.Kind == "transfer" && t.Good == 2),
            "confirm transfer when gold attribution rules out its same-good market competitor");
        // Retaining ambiguity: if a second compatible market assignment (+20 wood sell + -60 stone buy == -40)
        // uses wood, suppress both the ambiguous market orders AND the competing wood transfer.
        var giftWithCompetingCombo = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=2, OtherSeat=2, Quantity=5, QuotedGold=0 },
            new ReplayTrade { Kind="sell", Issued=100, Good=2, Quantity=5, QuotedGold=20 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-40 },
            new ReplayTrade { Kind="buy", Issued=100, Good=4, Quantity=5, QuotedGold=-60 }
        };
        CheckOrchard(MatchSettledReplayTrades(giftWithCompetingCombo, 101, true, false, -40,
            g => g == 2 ? -5 : (g == 10 || g == 4) ? 5 : 0).Count == 0,
            "suppress transfer when any compatible market assignment uses its same-good competitor");
        // Zero-sum market cancellation (+20 wood sell + -20 bread buy == 0) competes with wood transfer at goldDelta=0.
        var giftWithZeroSumPair = new List<ReplayTrade> {
            new ReplayTrade { Kind="transfer", Issued=100, Good=2, OtherSeat=2, Quantity=5, QuotedGold=0 },
            new ReplayTrade { Kind="sell", Issued=100, Good=2, Quantity=5, QuotedGold=20 },
            new ReplayTrade { Kind="buy", Issued=100, Good=10, Quantity=5, QuotedGold=-20 }
        };
        CheckOrchard(MatchSettledReplayTrades(giftWithZeroSumPair, 101, true, false, 0,
            g => g == 2 ? -5 : g == 10 ? 5 : 0).Count == 0,
            "suppress transfer and market orders when a zero-sum market pair competes at goldDelta 0");
    }

    private static Captain CreateTestCaptain(string lord)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        var orders = (PlayerOrders)FormatterServices.GetUninitializedObject(typeof(PlayerOrders));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("playerOrders", orders);
        set("seat", 1);
        set("frontierName", lord);
        set("home", new Building { Id = 1, Owner = 1, Type = 40, X = 100, Y = 100 });
        set("counts", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("supportCounts", new Dictionary<int, int>());
        set("frontierMoat", new List<MoatCell>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("ownMix", new int[5]);
        set("events", new List<object>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("economyLedger", new List<object>());
        set("economySamples", new List<object>());
        set("publicEconomySamples", new List<object>());
        set("priorStocks", new int[EconomyGoods]);
        set("buyAmounts", new int[EconomyGoods]);
        set("sellAmounts", new int[EconomyGoods]);
        set("buyPrices", new int[EconomyGoods]);
        set("sellPrices", new int[EconomyGoods]);
        set("economyClock", -1);
        set("sampleClock", -1);
        set("previousFoodBuy", -1);
        set("lastFoodBuy", -1);
        set("previousWoodBuy", -1);
        set("lastWoodBuy", -1);
        return cap;
    }

    private static void CheckOrchard(bool passed,string context)
    {
        if(!passed)throw new InvalidOperationException(context);
    }
}
