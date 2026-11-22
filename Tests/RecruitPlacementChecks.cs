using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using E = EngineInterface;

internal static class RecruitPlacementChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0],new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run(args[1]);
        Console.WriteLine("Passed native tile replay, clear fallback, dry keep access and settlement readback checks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string fixture)
    {
        Captain.CheckInitialRecruitPlacement(fixture);
    }
}

public sealed unsafe partial class Captain
{
    internal static void CheckInitialRecruitPlacement(string fixture)
    {
        var archived = File.ReadLines(fixture).Skip(1).Select(line => line.Split('\t').Select(Int32.Parse).ToArray())
            .GroupBy(row => row[0]).ToDictionary(attempt => attempt.Key, attempt => attempt.ToArray());
        foreach (var attempt in archived) {
            var grid = attempt.Value.ToDictionary(row => RecruitSiteKey(row[3],row[4]),row => new E.LogicDebugInfo {
                structure_layer = row[5], path_connection_layer = row[6],
                logic_layer = row[7], organism_layer = row[8]
            });
            int score = InitialRecruitRim(attempt.Value[0][1],attempt.Value[0][2],(x,y) => grid[RecruitSiteKey(x,y)],
                (x,y) => false);
            CheckRecruitPlacement(score == (attempt.Key == 3011 ? 6 : -1),
                "archived footprint and rim at native " + attempt.Key);
        }
        CheckRecruitPlacement(archived.Count == 4, "all four native requests were exercised");

        var keep = new Building { Id = 10, X = 100, Y = 100 };
        var occupied = new Dictionary<int,int>();
        for (int x = 100; x <= 106; x++)
            for (int y = 100; y <= 106; y++)
                occupied[RecruitSiteKey(x,y)] = keep.Id;
        occupied[RecruitSiteKey(92,103)] = 19;
        bool divide = false;
        Func<int,int,E.LogicDebugInfo> ground = (x,y) => {
            int structure;
            occupied.TryGetValue(RecruitSiteKey(x,y),out structure);
            return new E.LogicDebugInfo { structure_layer = structure, path_connection_layer = divide && x == 108 ? 0 : 1 };
        };
        Func<int,int,E.LogicDebugInfo,string> admissible = (x,y,tile) =>
            y == 103 && (x == 95 || x == 115) ? "fixture estate approval" : null;
        Func<int,int,bool> unreserved = (x,y) => false;
        var roomier = SelectInitialRecruitSite(keep,12,ground,unreserved,admissible);
        CheckRecruitPlacement(roomier != null && roomier.X == 115 && roomier.RimObstructions == 0,
            "roomier clear pad preferred over nearer crowded pad");
        occupied[RecruitSiteKey(97,103)] = 269;
        var alternative = SelectInitialRecruitSite(keep,12,ground,unreserved,admissible);
        CheckRecruitPlacement(alternative != null && alternative.X == 115, "reject a hovel inside the 5x5");
        occupied.Remove(RecruitSiteKey(97,103));
        var fallback = SelectInitialRecruitSite(keep,12,ground,(x,y) => x == 113 && y == 105,admissible);
        CheckRecruitPlacement(fallback != null && fallback.X == 95 && fallback.RimObstructions == 1,
            "a reserved footprint tile disqualifies the roomy pad while an adjacent building remains a preference");
        divide = true;
        var reachable = SelectInitialRecruitSite(keep,12,ground,unreserved,admissible);
        CheckRecruitPlacement(reachable != null && reachable.X == 95, "a dry pad across impassable ground is rejected");

        var request = new SettlementRequest {
            InitialRecruit = true, RawStatus = -1, X = 512, Y = 562, Expires = 6871,
            Existing = new HashSet<uint> { 1873 }
        };
        CheckRecruitPlacement(request.Matches(new Building { Type = 8, X = 510, Y = 560, Serial = 1874 },8),
            "new building resolves a negative response");
        CheckRecruitPlacement(!request.Matches(new Building { Type = 8, X = 510, Y = 560, Serial = 1873 },8),
            "pre-existing buildings cannot resolve the request");
        CheckRecruitPlacement(!request.Matches(new Building { Type = 8, X = 520, Y = 560, Serial = 1874 },8),
            "a remote building cannot resolve the request");
        var retry = new Crusader.Game.EstateRetry();
        retry.Fail(request.Expires);
        CheckRecruitPlacement(!retry.Ready(6945) && retry.Ready(6946), "bounded request window followed by estate backoff");
        var cooldowns = new Dictionary<int,int> { { RecruitSiteRetryKey(8,115,103), 3091 + RecruitSiteBackoff } };
        divide = false;
        var retryPad = SelectInitialRecruitSite(keep,12,ground,unreserved,(x,y,tile) =>
            InitialRecruitSiteCoolingDown(cooldowns,8,x,y,3166) ? null : admissible(x,y,tile));
        CheckRecruitPlacement(retryPad != null && retryPad.X == 95 &&
            !InitialRecruitSiteCoolingDown(cooldowns,8,115,103,4291),
            "unconfirmed site is bypassed during cooldown and can be reconsidered later");
        CheckRecruitPlacement(InitialRecruitStructure(8) && InitialRecruitStructure(9) && !InitialRecruitStructure(24),
            "scope limited to the first post or barracks");

        int outsideSearches = 0;
        Func<InitialRecruitSite> outside = () => {
            outsideSearches++;
            return fallback;
        };
        CheckRecruitPlacement(ResolveProtectedRecruitSite(8,roomier,outside) == roomier && outsideSearches == 0,
            "an eligible protected post takes precedence over the outside search");
        CheckRecruitPlacement(ResolveProtectedRecruitSite(9,null,outside) == null && outsideSearches == 0,
            "the outside exception does not apply to a barracks");
        CheckRecruitPlacement(ResolveProtectedRecruitSite(8,null,outside) == fallback && outsideSearches == 1,
            "the first post searches outside when protected sites are exhausted");
        CheckRecruitPlacement(InitialRecruitTouchesRoute(115,103,new HashSet<int> { RecruitSiteKey(118,104) }),
            "outside placement requires a reached walking tile beside the footprint");
        CheckRecruitPlacement(!InitialRecruitTouchesRoute(115,103,new HashSet<int> { RecruitSiteKey(115,103), RecruitSiteKey(119,103) }),
            "a path through the footprint or beyond the entrance does not make a post reachable");
    }

    private static void CheckRecruitPlacement(bool condition, string check)
    {
        if (!condition) throw new InvalidOperationException(check);
    }
}
