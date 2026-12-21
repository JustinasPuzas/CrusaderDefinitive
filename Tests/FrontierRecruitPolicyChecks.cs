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
    public int towerGarrisonSlots { get; set; }
    public int baseReserve { get; set; }
    public bool needSiegeReserve { get; set; }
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

    private static void ResetRoster(Captain cap)
    {
        cap.frontierRoster.Clear();
        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
    }

    private static void CheckValidationAndTieBreaking()
    {
        int[] badLengths = new[] { 0, 51, 53, 55, 57 };
        for (int i = 0; i < badLengths.Length; i++) {
            bool threwBad = false;
            try { FrontierRecruitPolicy.ValidateAndClone(new float[badLengths[i]]); }
            catch (ArgumentException) { threwBad = true; }
            RequirePolicy(threwBad, "Expected ArgumentException for " + badLengths[i] + " weights");
        }

        // Legacy 52-float vector must be accepted and zero-padded to 56 floats with neutral w[52..55] = 0.0f.
        float[] legacy52 = new float[FrontierRecruitPolicy.LegacyWeightCount];
        for (int i = 0; i < legacy52.Length; i++) legacy52[i] = (i - 20) * 0.05f;
        float[] padded = FrontierRecruitPolicy.ValidateAndClone(legacy52);
        RequirePolicy(padded.Length == FrontierRecruitPolicy.WeightCount, "Legacy 52 weights must pad to 56");
        for (int i = 0; i < legacy52.Length; i++)
            RequirePolicy(padded[i] == legacy52[i], "Legacy weight mismatch at " + i);
        for (int i = FrontierRecruitPolicy.LegacyWeightCount; i < FrontierRecruitPolicy.WeightCount; i++)
            RequirePolicy(padded[i] == 0.0f, "Expected neutral 0.0f pad at index " + i);
        RequirePolicy(
            FrontierRecruitPolicy.ComputeWeightsSha256(legacy52) == FrontierRecruitPolicy.ComputeWeightsSha256(padded),
            "Legacy 52-float SHA-256 must match zero-padded 56-float SHA-256");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ComputeReserveScale(padded) - 1.0) < 1e-12,
            "Neutral w[52]=0 must give ReserveScale=1.0");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ComputeSiegeReserveBias(padded) - 1.0) < 1e-12,
            "Neutral w[53]=0 must give SiegeReserveBias=1.0");

        float[] bad = FrontierRecruitPolicy.CloneDefaultWeights();
        bad[7] = float.NaN;
        bool threw = false;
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
        zNeg[55] = -0.0f;
        RequirePolicy(
            FrontierRecruitPolicy.ComputeWeightsSha256(zPos) == FrontierRecruitPolicy.ComputeWeightsSha256(zNeg),
            "-0.0f must canonicalize to +0.0f for SHA-256 parity");

        // ReserveScale & SiegeReserveBias bounds and starvation floor clamping.
        float[] modHigh = new float[FrontierRecruitPolicy.WeightCount];
        modHigh[FrontierRecruitPolicy.WeightReserveScaleIndex] = 5.0f;
        modHigh[FrontierRecruitPolicy.WeightSiegeReserveBiasIndex] = 5.0f;
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ComputeReserveScale(modHigh) - 1.40) < 1e-12,
            "w[52]=+5.0 must clamp ReserveScale to 1.40");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ComputeSiegeReserveBias(modHigh) - 1.25) < 1e-12,
            "w[53]=+5.0 must clamp SiegeReserveBias to 1.25");

        float[] modLow = new float[FrontierRecruitPolicy.WeightCount];
        modLow[FrontierRecruitPolicy.WeightReserveScaleIndex] = -5.0f;
        modLow[FrontierRecruitPolicy.WeightSiegeReserveBiasIndex] = -5.0f;
        double lowReserveScale = FrontierRecruitPolicy.ComputeReserveScale(modLow);
        double lowSiegeBias = FrontierRecruitPolicy.ComputeSiegeReserveBias(modLow);
        RequirePolicy(lowReserveScale >= 0.35 && lowReserveScale < 0.51,
            "w[52]=-5.0 must reduce ReserveScale smoothly within [0.35, 0.51)");
        RequirePolicy(lowSiegeBias >= 0.0 && lowSiegeBias < 0.51,
            "w[53]=-5.0 must reduce SiegeReserveBias smoothly within [0.0, 0.51)");
        RequirePolicy(FrontierRecruitPolicy.ModulateReserve(35, false, 25, modLow) == 35,
            "ModulateReserve must respect >=35g floor when food >= 20");
        RequirePolicy(FrontierRecruitPolicy.ModulateReserve(200, false, 15, modLow) == 150,
            "ModulateReserve must respect >=150g starvation floor when food < 20");
        RequirePolicy(FrontierRecruitPolicy.ModulateReserve(160, true, 60, null) == 400,
            "ModulateReserve with null weights must return exact legacy baseReserve+240");

        // TowerGarrisonDeficit & HeavyScreenDeficit feature extraction + targeted action boosts.
        FrontierRecruitFeatures fd;
        FrontierRecruitPolicy.ExtractFeatures(
            200, 60, 4, 4, 24, 12, 3, 4, 2, 2, 0, 20, 12, 4, 0, 0,
            0.5, FrontierRecruitFocus.Balanced, false, false, 20000, 12, out fd);
        RequirePolicy(Math.Abs(fd.TowerGarrisonDeficit - 0.75) < 1e-12, "Expected TowerGarrisonDeficit=0.75");
        RequirePolicy(Math.Abs(fd.HeavyScreenDeficit - 0.50) < 1e-12, "Expected HeavyScreenDeficit=0.50 (min(12,8)=8, melee=4)");

        FrontierRecruitFeatures fdNone;
        FrontierRecruitPolicy.ExtractFeatures(
            200, 60, 4, 4, 24, 12, 14, 4, 2, 2, 0, 20, 5, 4, 0, 0,
            0.5, FrontierRecruitFocus.Balanced, false, false, 20000, 12, out fdNone);
        RequirePolicy(fdNone.TowerGarrisonDeficit == 0.0, "Expected TowerGarrisonDeficit=0 when shooters >= slots");
        RequirePolicy(fdNone.HeavyScreenDeficit == 0.0, "Expected HeavyScreenDeficit=0 when heavyEnemies < 6");

        float[] towerOnly = new float[FrontierRecruitPolicy.WeightCount];
        towerOnly[FrontierRecruitPolicy.WeightTowerGarrisonUrgencyIndex] = 2.0f;
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Crossbowman, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, towerOnly) - 1.5) < 1e-12,
            "w[54] must boost Crossbowman by w[54]*TowerGarrisonDeficit");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Archer, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, towerOnly) - 1.5) < 1e-12,
            "w[54] must boost Archer by w[54]*TowerGarrisonDeficit");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Bow, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, towerOnly) - 1.5) < 1e-12,
            "w[54] must boost Bow by w[54]*TowerGarrisonDeficit");
        RequirePolicy(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Sling, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, towerOnly) == 0.0,
            "w[54] must not boost non-tower Sling");
        RequirePolicy(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Sword, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, towerOnly) == 0.0,
            "w[54] must not boost non-tower Sword");

        float[] meleeOnly = new float[FrontierRecruitPolicy.WeightCount];
        meleeOnly[FrontierRecruitPolicy.WeightMeleeScreenUrgencyIndex] = 2.0f;
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Sword, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, meleeOnly) - 1.0) < 1e-12,
            "w[55] must boost Sword by w[55]*HeavyScreenDeficit");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.CamelLancer, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, meleeOnly) - 1.0) < 1e-12,
            "w[55] must boost CamelLancer by w[55]*HeavyScreenDeficit");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.BedouinSkirmisher, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, meleeOnly) - 1.0) < 1e-12,
            "w[55] must boost BedouinSkirmisher by w[55]*HeavyScreenDeficit");
        RequirePolicy(Math.Abs(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Assassin, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, meleeOnly) - 1.0) < 1e-12,
            "w[55] must boost Assassin by w[55]*HeavyScreenDeficit");
        RequirePolicy(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Crossbowman, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, meleeOnly) == 0.0,
            "w[55] must not boost Crossbowman");
        RequirePolicy(FrontierRecruitPolicy.ScoreAction((int)FrontierRecruitAction.Horse, ref fd, FrontierLords.Specialty.General, FrontierRecruitFocus.Balanced, meleeOnly) == 0.0,
            "w[55] must not boost Horse");

        // Exact tie-breaking: with all-zero weights, lowest legal action index wins.
        FrontierRecruitFeatures f;
        FrontierRecruitPolicy.ExtractFeatures(
            200, 60, 4, 4, 30, 12, 16, 8, 4, 4, 0, 20, 5, 5, 1, 2,
            0.5, FrontierRecruitFocus.Balanced, false, false, 20000, 0, out f);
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

        // 3. Upstream guardrail: Minimal tower-garrison safety floor (shooters < Min(4, towerGarrisonSlots))
        // still hard-forces stocked Crossbowman/Archer upstream even with +5.0 Hold bias.
        cap.counts[LookoutTower] = 4; // 12 standing tower slots -> minimal safety floor = 4
        cap.frontierRoster.Clear();
        cap.frontierRoster[Pikeman] = 10;
        cap.frontierRoster[Crossbowman] = 2; // < Min(4, 12)
        hud.resources[GoodPikes] = 0;
        hud.resources[GoodMetalArmour] = 0;
        hud.resources[GoodCrossbows] = 5;
        hud.resources[GoodLeatherArmour] = 5;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20020, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "Minimal tower safety floor (< Min(4, towerGarrisonSlots)) must stay upstream for stocked Crossbowman");

        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        hud.resources[GoodBows] = 5;
        cap.frontierRoster[Crossbowman] = 2;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20025, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "Minimal tower safety floor (< Min(4, towerGarrisonSlots)) must stay upstream for stocked Archer");
        hud.resources[GoodBows] = 0;
        cap.counts.Remove(LookoutTower);

        // 4. Upstream guardrail: Injured lord recruits BedouinHealer upstream even with +5.0 Hold bias.
        cap.frontierRoster[Crossbowman] = 20;
        cap.frontierLord = new Soldier { Id = 55, Serial = 55, Owner = 1, Type = LordChimp, Health = 60000, MaxHealth = 120000 };
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20030, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEALER,
            "Injured lord healer must stay upstream of FrontierRecruitPolicy");
        cap.frontierLord.Health = 120000;

        // 5. Upstream guardrail: Tower-mount engineer crew stays upstream even with +5.0 Hold bias.
        cap.frontierRoster[MountedBallista] = 1;
        cap.frontierHomeGuard.Clear();
        for (uint u = 1; u <= 4; u++) cap.frontierHomeGuard.Add(u);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20035, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "Tower-mount engineer crew must stay upstream of FrontierRecruitPolicy");
        cap.frontierRoster.Remove(MountedBallista);

        // 6. Upstream guardrail: Tier A 1:1 patrol pairing stays upstream even with +5.0 Hold bias.
        cap.tierAPatrolActive = true;
        cap.lastTierAPatrolSurvey = 20000;
        cap.TierAPatrolRidersNeeded = 1;
        cap.TierAPatrolEngineersNeeded = 1;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20038, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "Tier A 1:1 patrol pairing must stay upstream of FrontierRecruitPolicy");
        cap.tierAPatrolActive = false;
        cap.TierAPatrolRidersNeeded = 0;
        cap.TierAPatrolEngineersNeeded = 0;

        // 7. Upstream guardrail: Field siege engineers stay upstream even with +5.0 Hold bias.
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

        // 8. Upstream guardrail: Stocked barracks melee (Swordsman) stays upstream even with +5.0 Hold bias.
        hud.resources[GoodSwords] = 3;
        hud.resources[GoodMetalArmour] = 3;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20050, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_SWORDSMAN,
            "Stocked barracks Swordsman must stay upstream of FrontierRecruitPolicy");
        hud.resources[GoodSwords] = 0;
        hud.resources[GoodMetalArmour] = 0;

        // 9. Legality guardrail INSIDE discretionary seam: under defend/fortify, Sapper/Demolisher/Assassin are illegal!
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

        // 10. Discretionary seam active: with counterpush + Hold bias, policy holds treasury cleanly!
        cap.SetFrontierRecruitPolicyWeights(holdBias);
        cap.posture = "counterpush";
        cap.focus = "army";
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20070, &hud);
        RequirePolicy(sink.Recruited.Count == 0,
            "Discretionary Hold action must preserve treasury when home is safe and guard is met");

        // 11. Discretionary seam active: policy selects Horse cleanly when biased toward Horse!
        float[] horseBias = new float[FrontierRecruitPolicy.WeightCount];
        horseBias[(int)FrontierRecruitAction.Horse] = 4.0f;
        cap.SetFrontierRecruitPolicyWeights(horseBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(20080, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "Discretionary policy with Horse bias must recruit Horse");

        // 12. Default policy=off restores baseline discretionary logic cleanly.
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

    private static void CheckWidenedSeamPolicyOffVsPolicyOnRegressions()
    {
        // A. Reserve modulation (w[52] ReserveScale, w[53] SiegeReserveBias, starvation floors, CopperPaidSupplyReserve)
        PolicyTestOrderSink sink;
        var cap = CreatePolicyCaptain("The Salt Widow", out sink);
        var hud = MakeHealthyHud();
        cap.posture = "balanced";
        cap.focus = "balanced";
        cap.freeFieldEngineers = 0;

        // policy=off exact legacy reserves
        cap.SetFrontierRecruitPolicyWeights(null);
        RequirePolicy(cap.FrontierRecruitReserve(&hud, 20, 12, 6) == 160, "policy=off healthy reserve must stay 160");
        hud.total_food = 15;
        RequirePolicy(cap.FrontierRecruitReserve(&hud, 20, 12, 6) == 300, "policy=off low-food reserve must stay 300");
        hud.total_food = 65;
        cap.posture = "boom";
        cap.focus = "economy";
        RequirePolicy(cap.FrontierRecruitReserve(&hud, 20, 12, 6) == 320, "policy=off boom+economy reserve must stay 320");
        cap.posture = "balanced";
        cap.focus = "balanced";
        cap.freeFieldEngineers = 3;
        RequirePolicy(cap.FrontierRecruitReserve(&hud, 20, 12, 6) == 400, "policy=off field-siege reserve must stay 160+240=400");

        // policy=on modulates base reserve via w[52] and siege reserve via w[53]
        float[] lowReserve = new float[FrontierRecruitPolicy.WeightCount];
        lowReserve[FrontierRecruitPolicy.WeightReserveScaleIndex] = -3.0f;
        lowReserve[FrontierRecruitPolicy.WeightSiegeReserveBiasIndex] = 0.0f;
        lowReserve[(int)FrontierRecruitAction.CamelLancer] = 4.0f;
        cap.SetFrontierRecruitPolicyWeights(lowReserve);
        cap.freeFieldEngineers = 0;
        int modLowRes = cap.FrontierRecruitReserve(&hud, 20, 12, 6);
        RequirePolicy(modLowRes < 100 && modLowRes >= 35,
            "w[52]=-3.0 must drop 160g reserve below 100g while staying >=35g, got " + modLowRes);
        hud.total_food = 15;
        int lowFoodMod = cap.FrontierRecruitReserve(&hud, 20, 12, 6);
        RequirePolicy(lowFoodMod >= 150 && lowFoodMod < 200,
            "w[52]=-3.0 with food<20 must keep starvation floor >=150g, got " + lowFoodMod);
        hud.total_food = 65;

        // End-to-end RecruitFrontier with gold=150: policy=off has funds=-10 (blocked), policy=on lowers reserve to ~80 (hires CamelLancer!)
        ResetRoster(cap);
        cap.frontierRoster[Crossbowman] = 16;
        cap.frontierRoster[Pikeman] = 6;
        hud.gold = 150;
        cap.SetFrontierRecruitPolicyWeights(null);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21000, &hud);
        RequirePolicy(sink.Recruited.Count == 0, "policy=off with 150g < 160g reserve must not regular-hire");
        cap.SetFrontierRecruitPolicyWeights(lowReserve);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21000, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "policy=on with negative w[52] must unlock funds to hire policy-chosen CamelLancer");

        // SiegeReserveBias (w[53]) scales the +240g siege reserve independently
        cap.freeFieldEngineers = 3;
        float[] lowSiege = new float[FrontierRecruitPolicy.WeightCount];
        lowSiege[FrontierRecruitPolicy.WeightSiegeReserveBiasIndex] = -3.0f;
        cap.SetFrontierRecruitPolicyWeights(lowSiege);
        int resLowSiege = cap.FrontierRecruitReserve(&hud, 20, 12, 6);
        float[] highSiege = new float[FrontierRecruitPolicy.WeightCount];
        highSiege[FrontierRecruitPolicy.WeightSiegeReserveBiasIndex] = 3.0f;
        cap.SetFrontierRecruitPolicyWeights(highSiege);
        int resHighSiege = cap.FrontierRecruitReserve(&hud, 20, 12, 6);
        RequirePolicy(resLowSiege < 300 && resHighSiege == 460,
            "w[53] must scale +240g siege reserve smoothly (got low=" + resLowSiege + ", high=" + resHighSiege + ")");
        cap.freeFieldEngineers = 0;

        // CopperPaidSupplyReserve guardrail: even with w[52]=-5.0f, Copper Rider with active paid supply NEVER breaches OperatingCashReserve!
        PolicyTestOrderSink copperSink;
        var copper = CreatePolicyCaptain("The Copper Rider", out copperSink);
        typeof(Captain).GetField("timberOutput", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(copper, new WorkforceOutput());
        typeof(Captain).GetField("lastWoodBuy", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(copper, 19500);
        typeof(Captain).GetField("previousWoodBuy", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(copper, 18000);
        var cHud = MakeHealthyHud();
        cHud.gold = 210; // Paid supply reserve is OperatingCashReserve (200), so funds=10 < 12 -> cannot buy 40g CamelLancer!
        copper.frontierRoster[Crossbowman] = 16;
        copper.frontierRoster[Pikeman] = 6;
        RequirePolicy(copper.CopperPaidSupplyReserve(&cHud) >= WorkforceBudget.OperatingCashReserve,
            "Copper paid supply test setup must have active paid supply reserve");
        float[] aggressiveLowReserve = new float[FrontierRecruitPolicy.WeightCount];
        aggressiveLowReserve[FrontierRecruitPolicy.WeightReserveScaleIndex] = -5.0f;
        aggressiveLowReserve[(int)FrontierRecruitAction.CamelLancer] = 5.0f;
        copper.SetFrontierRecruitPolicyWeights(aggressiveLowReserve);
        copper.nextFrontierHire = 0;
        copperSink.Clear();
        copper.RecruitFrontier(21010, &cHud);
        RequirePolicy(copperSink.Recruited.Count == 0,
            "policy=on with w[52]=-5.0 must NEVER violate CopperPaidSupplyReserve");

        // B. Cavalry (WantCavalryHorseArcher) policy=off vs policy=on
        PolicyTestOrderSink cavSink;
        var cav = CreatePolicyCaptain("The Copper Rider", out cavSink);
        var cavHud = MakeHealthyHud();
        cavHud.gold = 450; // funds = 290 (<= 420 engineer overflow, >= 80g Horse cost)
        cav.freeFieldEngineers = 6;
        cav.frontierRoster[FieldCatapult] = 2; // field siege target met -> reserve = 160
        cav.frontierRoster[Crossbowman] = 16;
        cav.frontierRoster[Pikeman] = 6;
        cav.frontierRoster[Horse] = 2;
        cav.posture = "balanced";
        cav.focus = "balanced";
        cav.SetFrontierRecruitPolicyWeights(null);
        cav.nextFrontierHire = 0;
        cavSink.Clear();
        cav.RecruitFrontier(21020, &cavHud);
        RequirePolicy(cavSink.Recruited.Count == 1 && cavSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "policy=off Copper Rider must preserve WantCavalryHorseArcher hard-buy");

        float[] camelBias = new float[FrontierRecruitPolicy.WeightCount];
        camelBias[(int)FrontierRecruitAction.CamelLancer] = 4.0f;
        cav.SetFrontierRecruitPolicyWeights(camelBias);
        cav.nextFrontierHire = 0;
        cavSink.Clear();
        cav.RecruitFrontier(21020, &cavHud);
        RequirePolicy(cavSink.Recruited.Count == 1 && cavSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "policy=on must bypass WantCavalryHorseArcher and route cavalry choice through FrontierRecruitPolicy");

        // C. Tower Garrison (StandingTowerGarrisonSlots) policy=off vs policy=on
        hud = MakeHealthyHud();
        hud.gold = 450;
        cap.freeFieldEngineers = 6;
        cap.posture = "balanced";
        cap.focus = "balanced";
        cap.counts[LookoutTower] = 4; // 12 standing tower slots
        ResetRoster(cap);
        cap.frontierRoster[FieldCatapult] = 2; // field siege target met -> reserve = 160
        cap.frontierRoster[Pikeman] = 10;
        cap.frontierRoster[Crossbowman] = 2; // < 4 AND < 12, NO stocked crossbows/bows!
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        hud.resources[GoodBows] = 0;

        cap.SetFrontierRecruitPolicyWeights(null);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21030, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_BOW,
            "policy=off with standing towers and no stocked weapons must preserve 75g Arab Bow tower garrison buy");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        float[] slingBias = new float[FrontierRecruitPolicy.WeightCount];
        slingBias[(int)FrontierRecruitAction.Sling] = 4.0f;
        cap.SetFrontierRecruitPolicyWeights(slingBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21030, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER,
            "policy=on must NEVER hard-buy 75g Arab Bow pre-policy; must route through FrontierRecruitPolicy");

        // Above minimal floor (shooters=6 >= 4, < towerGarrisonSlots=12) with stocked crossbows:
        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        cap.frontierRoster[Crossbowman] = 6;
        hud.resources[GoodCrossbows] = 5;
        hud.resources[GoodLeatherArmour] = 5;
        cap.SetFrontierRecruitPolicyWeights(null);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21040, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "policy=off must preserve Crossbowman pre-policy buy up to towerGarrisonSlots");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        cap.SetFrontierRecruitPolicyWeights(camelBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21040, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "policy=on above minimal tower floor (shooters>=4) must route tower staffing through policy");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        float[] towerUrgencyWeights = new float[FrontierRecruitPolicy.WeightCount];
        towerUrgencyWeights[(int)FrontierRecruitAction.CamelLancer] = 0.5f;
        towerUrgencyWeights[FrontierRecruitPolicy.WeightTowerGarrisonUrgencyIndex] = 4.0f; // +2.0 for tower-eligible Crossbowman/Archer/Bow
        cap.SetFrontierRecruitPolicyWeights(towerUrgencyWeights);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21040, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "policy=on with high w[54] TowerGarrisonUrgency must staff standing towers via Crossbowman");
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        cap.counts.Remove(LookoutTower);

        // D. heavyEnemies >= 6 & shooters < guard pre-policy branches: policy=off vs policy=on
        ResetRoster(cap);
        cap.frontierRoster[FieldCatapult] = 2;
        cap.frontierRoster[Crossbowman] = 20;
        cap.frontierRoster[Pikeman] = 4; // >=4 (passes NeedHeavyMeleeScreen) but < min(10, 24/3=8)
        cap.heavyEnemies = 10;
        cap.enemyCount = 14;
        cap.SetFrontierRecruitPolicyWeights(null);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21041, &hud); // 21041 % 30 != 0
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN,
            "policy=off with heavyEnemies>=6 must preserve legacy hard-coded Sword buy");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        float[] bowBias = new float[FrontierRecruitPolicy.WeightCount];
        bowBias[(int)FrontierRecruitAction.Bow] = 4.0f;
        cap.SetFrontierRecruitPolicyWeights(bowBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21041, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_BOW,
            "policy=on must bypass hard-coded heavyEnemies Sword branch and follow policy");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        float[] meleeUrgencyWeights = new float[FrontierRecruitPolicy.WeightCount];
        meleeUrgencyWeights[(int)FrontierRecruitAction.Bow] = 0.5f;
        meleeUrgencyWeights[FrontierRecruitPolicy.WeightMeleeScreenUrgencyIndex] = 4.0f; // +2.0 for Sword/CamelLancer/Skirmisher/Assassin
        cap.SetFrontierRecruitPolicyWeights(meleeUrgencyWeights);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21041, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN,
            "policy=on with high w[55] MeleeScreenUrgency must respond to heavy enemy deficit");

        // shooters < guard branch: policy=off vs policy=on
        cap.heavyEnemies = 0;
        ResetRoster(cap);
        cap.frontierRoster[FieldCatapult] = 2;
        cap.frontierRoster[Crossbowman] = 6; // < guard (12)
        cap.frontierRoster[Pikeman] = 8;
        cap.SetFrontierRecruitPolicyWeights(null);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21041, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_BOW,
            "policy=off with shooters<guard and high funds must preserve legacy Bow buy");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        cap.SetFrontierRecruitPolicyWeights(camelBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21041, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "policy=on must bypass legacy shooters<guard branch and follow policy");

        // Hold must still be masked out when shooters < guard!
        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        float[] onlyHoldBias = new float[FrontierRecruitPolicy.WeightCount];
        onlyHoldBias[(int)FrontierRecruitAction.Hold] = 5.0f;
        onlyHoldBias[(int)FrontierRecruitAction.Sling] = 1.0f;
        cap.SetFrontierRecruitPolicyWeights(onlyHoldBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21041, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER,
            "policy=on with shooters<guard must mask Hold and hire legal policy unit");

        // E. funds >= 12 cheap unit evaluation (no hardcoded TryRecruitDefensiveFallback hijack, including without MercenaryPost)
        ResetRoster(cap);
        cap.frontierRoster[FieldCatapult] = 2;
        cap.frontierRoster[Crossbowman] = 16;
        cap.frontierRoster[Pikeman] = 8;
        hud.gold = 172; // reserve = 160 -> funds = 12!
        hud.resources[GoodBows] = 4;
        float[] archerBias = new float[FrontierRecruitPolicy.WeightCount];
        archerBias[(int)FrontierRecruitAction.Archer] = 4.0f;
        cap.SetFrontierRecruitPolicyWeights(archerBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21050, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "policy=on with funds==12 must evaluate cheap 12g Archer cleanly");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        cap.SetFrontierRecruitPolicyWeights(slingBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21050, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER,
            "policy=on with funds==12 must evaluate cheap 12g Sling cleanly");

        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        cap.SetFrontierRecruitPolicyWeights(onlyHoldBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21050, &hud);
        RequirePolicy(sink.Recruited.Count == 0,
            "policy=on with funds==12 and Hold bias must hold treasury instead of falling into TryRecruitDefensiveFallback");

        // Without MercenaryPost, policy=on still evaluates 12g Archer vs Hold cleanly!
        cap.counts[MercenaryPost] = 0;
        cap.SetFrontierRecruitPolicyWeights(archerBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21055, &hud);
        RequirePolicy(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "policy=on without MercenaryPost at funds==12 must still evaluate Archer via FrontierRecruitPolicy");
        cap.frontierHireFloor.Clear();
        cap.frontierHireTick.Clear();
        cap.SetFrontierRecruitPolicyWeights(onlyHoldBias);
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(21055, &hud);
        RequirePolicy(sink.Recruited.Count == 0,
            "policy=on without MercenaryPost at funds==12 and Hold bias must hold cleanly");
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
                (i & 3) * 6, out f);
            int res = FrontierRecruitPolicy.ModulateReserve(160, (i & 1) == 0, 40 + (i & 63), weights);
            uint mask = FrontierRecruitPolicy.BuildLegalMask(
                100 + (i & 511), 300 + (i & 511), 0, 16, 14, i & 7,
                true, true, true, true, true, (i & 31) == 0,
                (FrontierLords.Specialty)(i % 5), i & 15, 2, 1, 0,
                20, 12, 75, 12, 80, 80, 40, 25, 50, 80, 60);
            FrontierRecruitAction act = FrontierRecruitPolicy.SelectAction(
                ref f, (FrontierLords.Specialty)(i % 5), (FrontierRecruitFocus)(i & 7), mask, weights);
            FrontierRecruitPolicy.ScoreAll(
                ref f, (FrontierLords.Specialty)(i % 5), (FrontierRecruitFocus)(i & 7), mask, weights, scores);
            sinkSum += (int)act + res + (scores[(int)act] > 0.0 ? 1 : 0);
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
                (i & 3) * 6, out f);
            int res = FrontierRecruitPolicy.ModulateReserve(160, (i & 1) == 0, 40 + (i & 63), weights);
            uint mask = FrontierRecruitPolicy.BuildLegalMask(
                100 + (i & 511), 300 + (i & 511), 0, 16, 14, i & 7,
                true, true, true, true, true, (i & 31) == 0,
                (FrontierLords.Specialty)(i % 5), i & 15, 2, 1, 0,
                20, 12, 75, 12, 80, 80, 40, 25, 50, 80, 60);
            FrontierRecruitAction act = FrontierRecruitPolicy.SelectAction(
                ref f, (FrontierLords.Specialty)(i % 5), (FrontierRecruitFocus)(i & 7), mask, weights);
            sinkSum += (int)act + (res & 1);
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
                focus, c.assassinOpening, c.peaceActive, c.tick, c.towerGarrisonSlots, out f);
            uint mask = FrontierRecruitPolicy.BuildLegalMask(
                c.funds, c.totalGold, c.paidSupplyReserve, c.shooters, c.guard, c.activeHomeThreat,
                c.hasCrossbows, c.hasBows, c.hasMercenaryPost, c.hasBedouinStockade,
                c.allowFieldSiegePrep, c.assassinOpening, spec, c.horses,
                c.sapperCount, c.demolisherCount, c.assassinCount,
                20, 12, 75, 12, 80, 80, 40, 25, 50, 80, 60);
            float[] validated = FrontierRecruitPolicy.ValidateAndClone(c.weights);
            FrontierRecruitPolicy.ScoreAll(ref f, spec, focus, mask, validated, scores);
            FrontierRecruitAction selected = FrontierRecruitPolicy.SelectAction(ref f, spec, focus, mask, validated);
            double reserveScale = FrontierRecruitPolicy.ComputeReserveScale(validated);
            double siegeReserveBias = FrontierRecruitPolicy.ComputeSiegeReserveBias(validated);
            int modulatedReserve = FrontierRecruitPolicy.ModulateReserve(c.baseReserve, c.needSiegeReserve, c.food, validated);
            object[] outScores = new object[FrontierRecruitPolicy.ActionCount];
            for (int a = 0; a < FrontierRecruitPolicy.ActionCount; a++) {
                outScores[a] = double.IsNegativeInfinity(scores[a]) ? (object)null : (object)scores[a];
            }
            double[] featArray = new double[] {
                f.FundsLevel, f.FoodSecurity, f.StockedRanged, f.TreasuryTight,
                f.GuardDeficit, f.ArmySize, f.RangedShare, f.MeleeShare, f.MobileShare,
                f.HomeThreat, f.EnemyHeavyShare, f.EnemyRangedShare, f.EnemyFortPressure,
                f.PostureAggression, f.SiegeOpportunity, f.MatchTempo,
                f.TowerGarrisonDeficit, f.HeavyScreenDeficit
            };
            results.Add(new {
                legalMask = mask,
                selected = (int)selected,
                scores = outScores,
                features = featArray,
                reserveScale = reserveScale,
                siegeReserveBias = siegeReserveBias,
                modulatedReserve = modulatedReserve,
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
        if (mode == "--default-sha") {
            Console.WriteLine("DEFAULT_SHA:" + FrontierRecruitPolicy.ComputeWeightsSha256(FrontierRecruitPolicy.CloneDefaultWeights()));
            return 0;
        }
        CheckValidationAndTieBreaking();
        CheckUpstreamGuardrailsAndDiscretionarySeam();
        CheckWidenedSeamPolicyOffVsPolicyOnRegressions();
        RunPerfAndZeroAllocBenchmark();
        Console.WriteLine("PASS: FrontierRecruitPolicyChecks (56-float validation, legacy pad, tie-breaking, upstream guardrails, widened policy=off/on seam, 0 B alloc, < 50 us perf).");
        return 0;
    }
}
