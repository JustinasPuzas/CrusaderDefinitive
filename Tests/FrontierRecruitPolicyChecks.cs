using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class FrontierRecruitPolicyChecksEntry
{
    public static int Main(string[] args)
    {
        string managedDir = args.Length > 0 ? args[0] : null;
        if (!string.IsNullOrEmpty(managedDir)) {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, eventArgs) => {
                string simple = new AssemblyName(eventArgs.Name).Name + ".dll";
                string candidate = Path.Combine(managedDir, simple);
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            };
        }
        return Run(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        return Captain.RunFrontierRecruitPolicyChecksMain(args);
    }
}

internal sealed class PolicyTestOrderSink : INativeOrderSink
{
    public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();

    public int GameAction(int action, int structureId, int value, int value2)
    {
        if ((Enums.GameActionCommand)action == Enums.GameActionCommand.MakeTroop)
            Recruited.Add((Enums.eChimps)value);
        return 1;
    }

    public int StartMapAction(int mapper) { return 1; }
    public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
    public void SetAppMode(int appMode, int appSubMode) { }
    public void Clear() { Recruited.Clear(); }
}

internal sealed class ParityCaseInput
{
    public int funds { get; set; }
    public int totalGold { get; set; }
    public int food { get; set; }
    public int stockedCrossbowPairs { get; set; }
    public int stockedBows { get; set; }
    public int fighters { get; set; }
    public int guard { get; set; }
    public int shooters { get; set; }
    public int melee { get; set; }
    public int horses { get; set; }
    public int camelLancers { get; set; }
    public int activeHomeThreat { get; set; }
    public int enemyCount { get; set; }
    public int heavyEnemies { get; set; }
    public int rangedEnemies { get; set; }
    public int enemySiegeEngines { get; set; }
    public int enemyForts { get; set; }
    public double postureAggression { get; set; }
    public string focus { get; set; }
    public string specialty { get; set; }
    public int paidSupplyReserve { get; set; }
    public bool hasCrossbows { get; set; }
    public bool hasBows { get; set; }
    public bool hasMercenaryPost { get; set; }
    public bool hasBedouinStockade { get; set; }
    public bool allowFieldSiegePrep { get; set; }
    public bool assassinOpening { get; set; }
    public bool peaceActive { get; set; }
    public int tick { get; set; }
    public int sapperCount { get; set; }
    public int demolisherCount { get; set; }
    public int assassinCount { get; set; }
    public float[] weights { get; set; }
}

public sealed unsafe partial class Captain
{
    private static void RequirePolicy(bool cond, string message)
    {
        if (!cond) throw new Exception("FrontierRecruitPolicyChecks FAIL: " + message);
    }

    private static FrontierLords.Specialty ParseSpecialtyName(string name)
    {
        switch (name) {
            case "Armour": return FrontierLords.Specialty.Armour;
            case "Cavalry": return FrontierLords.Specialty.Cavalry;
            case "Siege": return FrontierLords.Specialty.Siege;
            case "Food": return FrontierLords.Specialty.Food;
            default: return FrontierLords.Specialty.General;
        }
    }

    private static Captain CreatePolicyCaptain(string lord, out PolicyTestOrderSink sink)
    {
        sink = new PolicyTestOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("matchId", Guid.NewGuid().ToString("N"));
        set("wireJson", new JavaScriptSerializer());
        set("seat", 1);
        set("opponents", new HashSet<int>(new[] { 2 }));
        set("alliedLords", new HashSet<int>());
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierLeader", true);
        set("frontierAdviser", "local");
        set("frontierTeam", 1);
        set("frontierMilestone", "automatic");
        set("posture", "balanced");
        set("focus", "balanced");
        set("adviceTick", -1);
        set("lastSnapshot", -1000);
        set("advicePlans", new List<object>());
        set("frontierBuilders", new[] { 1 });
        set("home", new Building { Id = 1, Owner = 1, Type = (int)Enums.eStructs.STRUCT_KEEP_TWO, X = 180, Y = 200 });
        set("enemy", new Building { Id = 2, Owner = 2, Type = (int)Enums.eStructs.STRUCT_KEEP_TWO, X = 320, Y = 200 });
        set("playerOrders", new PlayerOrders(1, sink));
        set("counts", new Dictionary<int, int>());
        set("events", new List<object>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("trackedEnemyForts", new Dictionary<int, int[]>());
        set("frontierMoat", new List<MoatCell>());
        set("ownMix", new int[5]);
        set("curtain", new List<Site>());
        set("supportCounts", new Dictionary<int, int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        cap.peaceActive = false;
        cap.counts[MercenaryPost] = 1;
        cap.counts[BedouinStockade] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[EngineersGuild] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(18000, 10, true);
        cap.timberOutput.Observe(19500, 40, true);
        cap.foodOutput.Observe(18000, 10, true);
        cap.foodOutput.Observe(19500, 60, true);
        return cap;
    }

    private static E.PlayStateReturnData MakeHealthyHud()
    {
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.gold = 600;
        hud.total_food = 65;
        hud.resources[GoodWood] = 40;
        hud.peasants_available_for_troops = 12;
        return hud;
    }

    private static void CheckValidationAndTieBreaking()
    {
        bool threw = false;
        try { FrontierRecruitPolicy.ValidateAndClone(new float[51]); } catch (ArgumentException) { threw = true; }
        RequirePolicy(threw, "Expected ArgumentException for 51 weights");

        threw = false;
        try { FrontierRecruitPolicy.ValidateAndClone(new float[53]); } catch (ArgumentException) { threw = true; }
        RequirePolicy(threw, "Expected ArgumentException for 53 weights");

        float[] bad = FrontierRecruitPolicy.CloneDefaultWeights();
        bad[7] = float.NaN;
        threw = false;
        try { FrontierRecruitPolicy.ValidateAndClone(bad); } catch (ArgumentException) { threw = true; }
        RequirePolicy(threw, "Expected ArgumentException for NaN weight");

        bad[7] = float.PositiveInfinity;
        threw = false;
        try { FrontierRecruitPolicy.ValidateAndClone(bad); } catch (ArgumentException) { threw = true; }
        RequirePolicy(threw, "Expected ArgumentException for +Infinity weight");

        // Negative zero normalization must yield identical SHA-256 to +0.0f.
        float[] zPos = new float[FrontierRecruitPolicy.WeightCount];
        float[] zNeg = new float[FrontierRecruitPolicy.WeightCount];
        zNeg[0] = -0.0f;
        zNeg[51] = -0.0f;
        RequirePolicy(
            FrontierRecruitPolicy.ComputeWeightsSha256(zPos) == FrontierRecruitPolicy.ComputeWeightsSha256(zNeg),
            "-0.0f must canonicalize to +0.0f for SHA-256 parity");

        // Exact tie-breaking: with all-zero weights, lowest legal action index wins.
        FrontierRecruitFeatures f;
        FrontierRecruitPolicy.ExtractFeatures(
            200, 60, 4, 4, 30, 12, 16, 8, 4, 4, 0, 20, 5, 5, 1, 2,
            0.5, FrontierRecruitFocus.Balanced, false, false, 20000, out f);
        uint maskAll = (1u << FrontierRecruitPolicy.ActionCount) - 1u;
        RequirePolicy(
            FrontierRecruitPolicy.SelectAction(ref f, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, maskAll, zPos)
                == FrontierRecruitAction.Hold,
            "All-zero exact tie with Hold legal must pick Hold (index 0)");
        uint maskNoHold = maskAll & ~1u;
        RequirePolicy(
            FrontierRecruitPolicy.SelectAction(ref f, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, maskNoHold, zPos)
                == FrontierRecruitAction.Crossbowman,
            "All-zero exact tie without Hold must pick Crossbowman (index 1)");
        uint maskSwordAndCamel = (1u << (int)FrontierRecruitAction.Sword) | (1u << (int)FrontierRecruitAction.CamelLancer);
        RequirePolicy(
            FrontierRecruitPolicy.SelectAction(ref f, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, maskSwordAndCamel, zPos)
                == FrontierRecruitAction.Sword,
            "Exact tie between Sword (6) and CamelLancer (7) must pick Sword (6)");
        RequirePolicy(
            FrontierRecruitPolicy.SelectAction(ref f, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, 0u, zPos)
                == FrontierRecruitAction.Hold,
            "Empty legal mask must safely fall back to Hold");
    }

    private static void CheckUpstreamGuardrailsAndDiscretionarySeam()
    {
        PolicyTestOrderSink sink;
        var cap = CreatePolicyCaptain("The Salt Widow", out sink);
        var hud = MakeHealthyHud();

        // Adversarial weights: huge bias on Hold (+5.0) and Sapper (+4.9) to verify upstream guardrails CANNOT be overridden.
        float[] holdBias = new float[FrontierRecruitPolicy.WeightCount];
        holdBias[(int)FrontierRecruitAction.Hold] = 5.0f;
        holdBias[(int)FrontierRecruitAction.Sapper] = 4.9f;
        holdBias[(int)FrontierRecruitAction.Assassin] = 4.8f;

        // 1. Upstream guardrail: Workforce peasant reserve still blocks even when policy wants Sword/Horse.
        float[] swordBias = new float[FrontierRecruitPolicy.WeightCount];
        swordBias[(int)FrontierRecruitAction.Sword] = 5.0f;
        cap.SetFrontierRecruitPolicyWeights(swordBias);
        cap.frontierRoster[Crossbowman] = 20;
        cap.frontierRoster[Pikeman] = 10;
        hud.peasants_available_for_troops = 1; // <= workforce.Reserve
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20000, &hud);
        RequirePolicy(sink.Recruited.Count == 0, "Workforce reserve must block recruitment even with policy active");

        // 2. Upstream guardrail: Heavy melee screen still recruits upstream even with +5.0 Hold bias.
        hud.peasants_available_for_troops = 12;
        cap.SetFrontierRecruitPolicyWeights(holdBias);
        cap.frontierRoster.Clear();
        cap.frontierRoster[Crossbowman] = 10; // melee = 0 -> NeedHeavyMeleeScreen == true!
        hud.resources[GoodPikes] = 4;
        hud.resources[GoodMetalArmour] = 4;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20010, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_PIKEMAN,
            "NeedHeavyMeleeScreen must stay upstream of FrontierRecruitPolicy");

        // 3. Upstream guardrail: Keep ranged guard (shooters < guard) recruits upstream even with +5.0 Hold bias.
        cap.frontierRoster.Clear();
        cap.frontierRoster[Pikeman] = 10;
        cap.frontierRoster[Crossbowman] = 4; // < guard (12)
        hud.resources[GoodPikes] = 0;
        hud.resources[GoodMetalArmour] = 0;
        hud.resources[GoodCrossbows] = 5;
        hud.resources[GoodLeatherArmour] = 5;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20020, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "Ranged guard floor must stay upstream of FrontierRecruitPolicy");

        // 4. Upstream guardrail: Injured lord recruits BedouinHealer upstream even with +5.0 Hold bias.
        cap.frontierRoster[Crossbowman] = 20;
        cap.frontierLord = new Soldier { Id = 55, Serial = 55, Owner = 1, Type = LordChimp, Health = 60000, MaxHealth = 120000 };
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20030, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEALER,
            "Injured lord healer must stay upstream of FrontierRecruitPolicy");
        cap.frontierLord.Health = 120000;

        // 5. Upstream guardrail: Field siege engineers stay upstream even with +5.0 Hold bias.
        cap.posture = "counterpush";
        cap.focus = "siege";
        cap.freeFieldEngineers = 1;
        cap.nextEngineerHire = 0;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20040, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "Field siege engineer prep must stay upstream of FrontierRecruitPolicy");
        cap.freeFieldEngineers = 6;

        // 6. Upstream guardrail: Stocked barracks melee (Swordsman) stays upstream even with +5.0 Hold bias.
        hud.resources[GoodSwords] = 3;
        hud.resources[GoodMetalArmour] = 3;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20050, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_SWORDSMAN,
            "Stocked barracks Swordsman must stay upstream of FrontierRecruitPolicy");
        hud.resources[GoodSwords] = 0;
        hud.resources[GoodMetalArmour] = 0;

        // 7. Legality guardrail INSIDE discretionary seam: under defend/fortify, Sapper/Demolisher/Assassin are illegal!
        float[] siegeOnlyBias = new float[FrontierRecruitPolicy.WeightCount];
        siegeOnlyBias[(int)FrontierRecruitAction.Sapper] = 5.0f;
        siegeOnlyBias[(int)FrontierRecruitAction.BedouinDemolisher] = 5.0f;
        siegeOnlyBias[(int)FrontierRecruitAction.Assassin] = 5.0f;
        siegeOnlyBias[(int)FrontierRecruitAction.CamelLancer] = 1.0f;
        cap.SetFrontierRecruitPolicyWeights(siegeOnlyBias);
        cap.posture = "defend";
        cap.focus = "fortify";
        cap.assassinOpening = true;
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20060, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "Defend posture must mask out Sapper/Demolisher/Assassin so policy picks legal CamelLancer");

        // 8. Discretionary seam active: with counterpush + Hold bias, policy holds treasury cleanly!
        cap.SetFrontierRecruitPolicyWeights(holdBias);
        cap.posture = "counterpush";
        cap.focus = "army";
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20070, &hud);
        RequirePolicy(sink.Recruited.Count == 0,
            "Discretionary Hold action must preserve treasury when home is safe and guard is met");

        // 9. Discretionary seam active: policy selects Horse cleanly when biased toward Horse!
        float[] horseBias = new float[FrontierRecruitPolicy.WeightCount];
        horseBias[(int)FrontierRecruitAction.Horse] = 4.0f;
        cap.SetFrontierRecruitPolicyWeights(horseBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20080, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "Discretionary policy with Horse bias must recruit Horse");

        // 10. Default policy=off restores baseline discretionary logic cleanly.
        cap.SetFrontierRecruitPolicyWeights(null);
        RequirePolicy(cap.GetFrontierRecruitPolicyWeights() == null, "Passing null must disable policy");
        cap.posture = "raid";
        cap.focus = "army";
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20020, &hud); // 20020 % 30 == 10 -> baseline raid selects CamelLancer
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "policy=off must preserve exact baseline raid discretionary recruitment");
    }

    private static void RunPerfAndZeroAllocBenchmark()
    {
        AppDomain.MonitoringIsEnabled = true;
        float[] weights = FrontierRecruitPolicy.CloneDefaultWeights();
        double[] scores = new double[FrontierRecruitPolicy.ActionCount];
        FrontierRecruitFeatures f;
        int sinkSum = 0;

        // JIT warm-up
        for (int i = 0; i < 20000; i++) {
            FrontierRecruitPolicy.ExtractFeatures(
                100 + (i & 511), 40 + (i & 63), i & 7, i & 3,
                20 + (i & 63), 14, 16, 8, i & 15, i & 7,
                i & 7, 30, i & 15, i & 15, i & 3, i & 7,
                0.5, (FrontierRecruitFocus)(i & 7), (i & 31) == 0, false, 15000 + i,
                out f);
            uint mask = FrontierRecruitPolicy.BuildLegalMask(
                100 + (i & 511), 300 + (i & 511), 0, 16, 14, i & 7,
                true, true, true, true, true, (i & 31) == 0,
                (FrontierLords.Specialty)(i % 5), i & 15, 2, 1, 0,
                20, 12, 75, 12, 80, 80, 40, 25, 50, 80, 60);
            FrontierRecruitAction act = FrontierRecruitPolicy.SelectAction(
                ref f, (FrontierLords.Specialty)(i % 5), (FrontierRecruitFocus)(i & 7), mask, weights);
            FrontierRecruitPolicy.ScoreAll(
                ref f, (FrontierLords.Specialty)(i % 5), (FrontierRecruitFocus)(i & 7), mask, weights, scores);
            sinkSum += (int)act + (scores[(int)act] > 0.0 ? 1 : 0);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        const int iterations = 200000;
        Stopwatch sw = new Stopwatch();
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        sw.Start();
        for (int i = 0; i < iterations; i++) {
            FrontierRecruitPolicy.ExtractFeatures(
                100 + (i & 511), 40 + (i & 63), i & 7, i & 3,
                20 + (i & 63), 14, 16, 8, i & 15, i & 7,
                i & 7, 30, i & 15, i & 15, i & 3, i & 7,
                0.5, (FrontierRecruitFocus)(i & 7), (i & 31) == 0, false, 15000 + i,
                out f);
            uint mask = FrontierRecruitPolicy.BuildLegalMask(
                100 + (i & 511), 300 + (i & 511), 0, 16, 14, i & 7,
                true, true, true, true, true, (i & 31) == 0,
                (FrontierLords.Specialty)(i % 5), i & 15, 2, 1, 0,
                20, 12, 75, 12, 80, 80, 40, 25, 50, 80, 60);
            FrontierRecruitAction act = FrontierRecruitPolicy.SelectAction(
                ref f, (FrontierLords.Specialty)(i % 5), (FrontierRecruitFocus)(i & 7), mask, weights);
            sinkSum += (int)act;
        }
        sw.Stop();
        long allocAfter = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        int gen0After = GC.CollectionCount(0);

        long allocDelta = allocAfter - allocBefore;
        double avgUs = (sw.Elapsed.TotalMilliseconds * 1000.0) / iterations;
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "BENCHMARK_JSON:{{\"iterations\":{0},\"avg_us\":{1:F6},\"alloc_bytes\":{2},\"gen0_delta\":{3},\"sink\":{4}}}",
            iterations, avgUs, allocDelta, gen0After - gen0Before, sinkSum));
        RequirePolicy(allocDelta == 0, "Expected 0 B GC allocations across 200k policy calls, got " + allocDelta + " B");
        RequirePolicy(gen0After == gen0Before, "Expected 0 Gen0 collections during benchmark");
        RequirePolicy(avgUs < 50.0, "Expected < 50 us per decision, got " + avgUs.ToString("F4", CultureInfo.InvariantCulture) + " us");
    }

    private static void RunParityBatch(string jsonPath)
    {
        var serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        var cases = serializer.Deserialize<ParityCaseInput[]>(File.ReadAllText(jsonPath));
        var results = new List<object>(cases.Length);
        double[] scores = new double[FrontierRecruitPolicy.ActionCount];
        for (int i = 0; i < cases.Length; i++) {
            ParityCaseInput c = cases[i];
            FrontierLords.Specialty spec = ParseSpecialtyName(c.specialty);
            FrontierRecruitFocus focus = FrontierRecruitPolicy.ParseFocus(c.focus);
            FrontierRecruitFeatures f;
            FrontierRecruitPolicy.ExtractFeatures(
                c.funds, c.food, c.stockedCrossbowPairs, c.stockedBows,
                c.fighters, c.guard, c.shooters, c.melee, c.horses, c.camelLancers,
                c.activeHomeThreat, c.enemyCount, c.heavyEnemies, c.rangedEnemies,
                c.enemySiegeEngines, c.enemyForts, c.postureAggression,
                focus, c.assassinOpening, c.peaceActive, c.tick, out f);
            uint mask = FrontierRecruitPolicy.BuildLegalMask(
                c.funds, c.totalGold, c.paidSupplyReserve, c.shooters, c.guard, c.activeHomeThreat,
                c.hasCrossbows, c.hasBows, c.hasMercenaryPost, c.hasBedouinStockade,
                c.allowFieldSiegePrep, c.assassinOpening, spec, c.horses,
                c.sapperCount, c.demolisherCount, c.assassinCount,
                20, 12, 75, 12, 80, 80, 40, 25, 50, 80, 60);
            float[] validated = FrontierRecruitPolicy.ValidateAndClone(c.weights);
            FrontierRecruitPolicy.ScoreAll(ref f, spec, focus, mask, validated, scores);
            FrontierRecruitAction selected = FrontierRecruitPolicy.SelectAction(ref f, spec, focus, mask, validated);
            object[] outScores = new object[FrontierRecruitPolicy.ActionCount];
            for (int a = 0; a < FrontierRecruitPolicy.ActionCount; a++) {
                outScores[a] = double.IsNegativeInfinity(scores[a]) ? (object)null : (object)scores[a];
            }
            double[] featArray = new double[] {
                f.FundsLevel, f.FoodSecurity, f.StockedRanged, f.TreasuryTight,
                f.GuardDeficit, f.ArmySize, f.RangedShare, f.MeleeShare, f.MobileShare,
                f.HomeThreat, f.EnemyHeavyShare, f.EnemyRangedShare, f.EnemyFortPressure,
                f.PostureAggression, f.SiegeOpportunity, f.MatchTempo
            };
            results.Add(new {
                legalMask = mask,
                selected = (int)selected,
                scores = outScores,
                features = featArray,
                weightsSha256 = FrontierRecruitPolicy.ComputeWeightsSha256(validated)
            });
        }
        Console.WriteLine("PARITY_JSON:" + serializer.Serialize(results));
    }

    internal static int RunFrontierRecruitPolicyChecksMain(string[] args)
    {
        string mode = args.Length > 1 ? args[1] : "--checks";
        if (mode == "--parity") {
            RunParityBatch(args[2]);
            return 0;
        }
        CheckValidationAndTieBreaking();
        CheckUpstreamGuardrailsAndDiscretionarySeam();
        RunPerfAndZeroAllocBenchmark();
        Console.WriteLine("PASS: FrontierRecruitPolicyChecks (validation, tie-breaking, upstream guardrails, discretionary seam, 0 B alloc, < 50 us perf).");
        return 0;
    }
}
