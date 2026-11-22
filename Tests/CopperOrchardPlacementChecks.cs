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
        Console.WriteLine("PASS: rejected native cursors, paid orchard footprint, reserve, dry detour, timeout rotation and delayed readback.");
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
            path_connection_layer=1, path_linkage_layer=255 };
        Func<int,int,E.LogicDebugInfo> terrain=(x,y)=>{
            if(x==607 && y==451)return firstCliff;
            if(x==611 && y==453)return secondCliff;
            return fertile;
        };
        Func<int,int,bool> unreserved=(x,y)=>false;
        CheckOrchard(!OrchardFootprintClear(607,451,terrain,unreserved),"reject native 911 cursor");
        CheckOrchard(!OrchardFootprintClear(611,453,terrain,unreserved),"reject native 5111 cursor");
        CheckOrchard(OrchardFootprintClear(597,439,terrain,unreserved),"accept funded orchard geometry");
        CheckOrchard(!OrchardFootprintClear(597,439,terrain,(x,y)=>x==592 && y==434),"honor reservation at actual origin");
        CheckOrchard(!OrchardFootprintClear(4,4,terrain,unreserved),"reject a footprint outside the map");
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
    }

    private static void CheckOrchard(bool passed,string context)
    {
        if(!passed)throw new InvalidOperationException(context);
    }
}
