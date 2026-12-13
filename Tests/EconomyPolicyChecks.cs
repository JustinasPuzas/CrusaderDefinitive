using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class EconomyPolicyChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: EconomyPolicy, FrontierEconomy, hunting, variety, GoodBuyQuote, and food-mix checks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckEconomyPolicyAll(); }
}

public sealed unsafe partial class Captain
{
    private sealed class EconRecordingOrderSink : INativeOrderSink
    {
        public readonly List<string> Actions = new List<string>();
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<int> Rations = new List<int>();
        public readonly List<int> Taxes = new List<int>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.SetRationing)
            {
                Rations.Add(value);
                Actions.Add("ration:" + value);
            }
            else if (cmd == Enums.GameActionCommand.BuyGoods)
            {
                Bought.Add((Enums.Goods)value);
                Actions.Add("buy:" + value);
            }
            else if (cmd == Enums.GameActionCommand.SellGoods)
            {
                Sold.Add((Enums.Goods)value);
                Actions.Add("sell:" + value);
            }
            else if (cmd == Enums.GameActionCommand.SetTaxRate)
            {
                Taxes.Add(value);
                Actions.Add("tax:" + value);
            }
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    private static void RequireEcon(bool condition, string message)
    {
        if (!condition) throw new Exception("EconomyPolicy check failed: " + message);
    }

    private static Captain CreateEconomyCaptain(string lord, out EconRecordingOrderSink sink, Func<int, int, E.LogicDebugInfo> terrain = null)
    {
        sink = new EconRecordingOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, value) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, value);
        };
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("alliedLords", new HashSet<int>());
        set("events", new List<object>());
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("pendingTrades", new List<ReplayTrade>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("frontierRoster", new Dictionary<int, int>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("ownFletchers", new HashSet<int>());
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        Func<int, int, E.LogicDebugInfo> read = terrain ?? ((x, y) => new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255, default_height_layer = 8, height_layer = 8
        });
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("home", new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 });
        set("enemy", new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 });
        set("ownGranary", new Building { Id = 19, Owner = 1, Type = Granary, X = 206, Y = 206 });
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        cap.SetPeaceMinutes(30);
        return cap;
    }

    internal static void CheckEconomyPolicyAll()
    {
        CheckFoodTicksTableAndZeroAlloc();
        CheckHybridCrossoversAndInnFlip();
        CheckBribeVsBestEffortAndTaxRamp();
        CheckReserveGatedUpgradesAndFloors();
        CheckVarietyBuyTriggerAndQuotes();
        CheckRunFrontierEconomyOrderingAndEwma();
        CheckDeerAwareHuntingAndVarietySynergy();
        CheckBreadBackboneWheatImportAndRoundRobinMix();
    }

    private static void CheckFoodTicksTableAndZeroAlloc()
    {
        RequireEcon(EconomyPolicy.FoodTicksPerUnit.Length == 301 * 5,
            "FoodTicksPerUnit must contain 301 * 5 = 1505 entries");
        for (int rat = 0; rat < 5; rat++)
            RequireEcon(EconomyPolicy.FoodTicks(0, rat) == 0, "pop=0 must yield 0 ticks");
        RequireEcon(EconomyPolicy.FoodTicks(1, 1) == 15001, "P=1 Half must be 15001");
        RequireEcon(EconomyPolicy.FoodTicks(1, 2) == 5001, "P=1 Normal must be 5001");
        RequireEcon(EconomyPolicy.FoodTicks(1, 3) == 3751, "P=1 Extra (r=4) must be 3751");
        RequireEcon(EconomyPolicy.FoodTicks(1, 4) == 2501, "P=1 Double (r=6) must be 2501");

        RequireEcon(EconomyPolicy.FoodTicks(100, 0) == 0, "P=100 No Rations must be 0");
        RequireEcon(EconomyPolicy.FoodTicks(100, 1) == 101, "P=100 Half must be 101");
        RequireEcon(EconomyPolicy.FoodTicks(100, 2) == 51, "P=100 Normal must be 51");
        RequireEcon(EconomyPolicy.FoodTicks(100, 3) == 34, "P=100 Extra must be 34");
        RequireEcon(EconomyPolicy.FoodTicks(100, 4) == 26, "P=100 Double must be 26");

        RequireEcon(EconomyPolicy.FoodTicks(200, 2) == 26, "P=200 Normal must be 26");
        RequireEcon(EconomyPolicy.FoodTicks(200, 3) == 17, "P=200 Extra must be 17");
        RequireEcon(EconomyPolicy.FoodTicks(200, 4) == 13, "P=200 Double must be 13");
        RequireEcon(EconomyPolicy.FoodTicks(300, 4) == 9, "P=300 Double must be 9");
        RequireEcon(EconomyPolicy.FoodTicks(400, 2) == 13, "P=400 (>300) Normal fallback must be 13");

        // Warm up JIT, then verify 50,000 policy evaluations trigger zero Gen0 collections.
        var warm = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 120, 1500, 2, 28.0, false, 80);
        var warmVar = EconomyPolicy.EvaluateVarietyBuy(warm, 100, 80, 120, 100, 0, 0, 0, 0, 1000, 250, 40);
        var warmMix = EconomyPolicy.EvaluateFoodMix(100, 2, 2800, 12);
        RequireEcon(warm.Ration >= 2 && warmMix.TargetVarieties == 4 && !warmVar.ShouldBuy, "warmup sanity");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int gen0Before = GC.CollectionCount(0);
        int checksum = 0;
        for (int i = 0; i < 50000; i++)
        {
            var d = EconomyPolicy.EvaluateRationAndTax(100, 90, (i & 3) * 25, 120, 1500, 2, 22.0 + (i & 15), false, 80);
            var v = EconomyPolicy.EvaluateVarietyBuy(d, 100, 80, 120, 100, 0, 0, 0, 0, 1000, 250, 40);
            var m = EconomyPolicy.EvaluateFoodMix(100, 2, (i & 7) * 400, i & 15);
            checksum += d.Ration + d.TaxRate + (v.ShouldBuy ? 1 : 0) + m.Bakeries;
        }
        int gen0After = GC.CollectionCount(0);
        RequireEcon(gen0After == gen0Before && checksum > 0,
            "50,000 EconomyPolicy calls triggered Gen0 GC (" + (gen0After - gen0Before) + "), violating 0-alloc");
    }

    private static void CheckHybridCrossoversAndInnFlip()
    {
        double normal100 = EconomyPolicy.FoodPerMonth(100, 2); // 800/51 = 15.6863
        double crossover34 = EconomyPolicy.HybridCrossoverSurplus(100, 3, 80.0, 4, 120.0, 8.0, 4.0);
        RequireEcon(crossover34 > 12.0 && crossover34 < 12.6,
            "P=100 Extra->Double hybrid crossover should be ~12.32, got " + crossover34);

        // P=100, no Inns (base=0), surp=7 -> Extra (rat=3, Hybrid), both at popu=100 (wanted=0) and popu=80 (wanted=+1).
        var dSurp7Popu100 = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 120, 1500, 2, normal100 + 7.0, false, 80);
        RequireEcon(dSurp7Popu100.Ration == 3 && dSurp7Popu100.TaxRate == 5 && dSurp7Popu100.TargetMet &&
            dSurp7Popu100.Mode == FoodTradeMode.Hybrid,
            "P=100 surp=7 popu=100 must select Extra+Hybrid/tax5, got rat=" + dSurp7Popu100.Ration + " mode=" + dSurp7Popu100.Mode);

        var dSurp7Popu80 = EconomyPolicy.EvaluateRationAndTax(100, 80, 0, 120, 1500, 2, normal100 + 7.0, false, 80);
        RequireEcon(dSurp7Popu80.Ration == 3 && dSurp7Popu80.TaxRate == 4 && dSurp7Popu80.TargetMet &&
            dSurp7Popu80.Mode == FoodTradeMode.Hybrid,
            "P=100 surp=7 popu=80 must select Extra+Hybrid/tax4, got rat=" + dSurp7Popu80.Ration);

        // P=100, no Inns (base=0), surp=13 -> Double (rat=4, Hybrid), both at popu=100 and popu=80.
        var dSurp13Popu100 = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 120, 1500, 2, normal100 + 13.0, false, 80);
        RequireEcon(dSurp13Popu100.Ration == 4 && dSurp13Popu100.TaxRate == 7 && dSurp13Popu100.TargetMet &&
            dSurp13Popu100.Mode == FoodTradeMode.Hybrid,
            "P=100 surp=13 popu=100 must select Double+Hybrid/tax7, got rat=" + dSurp13Popu100.Ration + " mode=" + dSurp13Popu100.Mode);

        var dSurp13Popu80 = EconomyPolicy.EvaluateRationAndTax(100, 80, 0, 120, 1500, 2, normal100 + 13.0, false, 80);
        RequireEcon(dSurp13Popu80.Ration == 4 && dSurp13Popu80.TaxRate == 6 && dSurp13Popu80.TargetMet &&
            dSurp13Popu80.Mode == FoodTradeMode.Hybrid,
            "P=100 surp=13 popu=80 must select Double+Hybrid/tax6, got rat=" + dSurp13Popu80.Ration);

        // Cash floor blocks Hybrid Double when gold < hybridCashFloor + batch, falling back to self-sufficient Extra+Sell.
        var dCashGated = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 120, 250, 2, normal100 + 13.0, false, 80, 0, 0, 350);
        RequireEcon(dCashGated.Ration == 3 && dCashGated.Mode == FoodTradeMode.Sell,
            "low gold below cash floor must block Hybrid Double and pick self-sufficient Extra+Sell, got rat=" + dCashGated.Ration);

        // Inn flip: once Inns supply +8 popularity (base25=+200), both P=100 and P=200 automatically flip to Normal + Sell!
        var dInn100 = EconomyPolicy.EvaluateRationAndTax(100, 100, 200, 200, 2000, 4, normal100 + 13.0, false, 80);
        RequireEcon(dInn100.Ration == 2 && dInn100.TaxRate == 7 && dInn100.TargetMet && dInn100.Mode == FoodTradeMode.Sell,
            "P=100 with Inns (+8) must flip from Double to Normal+Sell/tax7, got rat=" + dInn100.Ration + " tax=" + dInn100.TaxRate);

        double normal200 = EconomyPolicy.FoodPerMonth(200, 2);
        var dInn200 = EconomyPolicy.EvaluateRationAndTax(200, 100, 200, 400, 3000, 4, normal200 + 25.0, false, 200);
        RequireEcon(dInn200.Ration == 2 && dInn200.TaxRate == 7 && dInn200.TargetMet && dInn200.Mode == FoodTradeMode.Sell,
            "P=200 with Inns (+8) must flip from Double to Normal+Sell/tax7, got rat=" + dInn200.Ration + " tax=" + dInn200.TaxRate);

        // Inn scaling: 1 / 30 pop when P >= 24.
        RequireEcon(EconomyPolicy.InnGoal(0) == 0 && EconomyPolicy.InnGoal(23) == 0 &&
            EconomyPolicy.InnGoal(24) == 1 && EconomyPolicy.InnGoal(30) == 1 &&
            EconomyPolicy.InnGoal(31) == 2 && EconomyPolicy.InnGoal(60) == 2 &&
            EconomyPolicy.InnGoal(61) == 3 && EconomyPolicy.InnGoal(100) == 4 &&
            EconomyPolicy.InnGoal(200) == 7,
            "InnGoal must scale at 1 per 30 pop starting at P >= 24");
    }

    private static void CheckBribeVsBestEffortAndTaxRamp()
    {
        // base=-2 (base25=-50), P=100, food=40 (blocks upgrade to Extra/Double so rat=2 Normal).
        double normal100 = EconomyPolicy.FoodPerMonth(100, 2);
        var dBribe50 = EconomyPolicy.EvaluateRationAndTax(100, 50, -50, 40, 500, 2, normal100, false, 80);
        RequireEcon(dBribe50.Ration == 2 && dBribe50.TaxRate == 2 && dBribe50.TargetMet && dBribe50.Fc25 == 25,
            "base=-2 at popu=50 with 500g must select affordable Small Bribe (tax=2, TargetMet=true), got tax=" +
            dBribe50.TaxRate + " met=" + dBribe50.TargetMet);

        var dBribe55 = EconomyPolicy.EvaluateRationAndTax(100, 55, -50, 40, 500, 2, normal100, false, 80);
        RequireEcon(dBribe55.TaxRate == 2 && dBribe55.TargetMet,
            "base=-2 at boundary popu=55 must still allow affordable bribe");

        // popu=56 (>55): bribe disallowed -> TargetMet=false best-effort at No Tax (tax=3).
        var dUnmet56 = EconomyPolicy.EvaluateRationAndTax(100, 56, -50, 40, 500, 2, normal100, false, 80);
        RequireEcon(dUnmet56.Ration == 2 && dUnmet56.TaxRate == 3 && !dUnmet56.TargetMet && dUnmet56.Fc25 == -25,
            "base=-2 at popu=56 (>55) must refuse bribe and return TargetMet=false best-effort tax=3, got tax=" +
            dUnmet56.TaxRate + " met=" + dUnmet56.TargetMet);

        // popu=50 but gold=80 (< 60 bribe + 40 cushion): unaffordable bribe -> TargetMet=false best-effort tax=3.
        var dPoorBribe = EconomyPolicy.EvaluateRationAndTax(100, 50, -50, 40, 80, 2, normal100, false, 80);
        RequireEcon(dPoorBribe.TaxRate == 3 && !dPoorBribe.TargetMet && dPoorBribe.Fc25 == -25,
            "base=-2 at popu=50 with 80g (unaffordable bribe) must return TargetMet=false tax=3");

        // FrontierTax 1-step upward ramp, immediate drop, and direct exit from bribe to No Tax.
        var hud = default(E.PlayStateReturnData);
        hud.population = 100; hud.popularity = 100; hud.gold = 500;
        hud.tax_rate = 3; hud.tax_popularity = 25; hud.upcoming_total_popularity = 225; // nonTax25=+200 -> target=7
        RequireEcon(FrontierTax(&hud) == 4, "FrontierTax must ramp upward 1 bracket at a time (3 -> 4)");
        hud.tax_rate = 7; hud.tax_popularity = -200; hud.upcoming_total_popularity = -250; // nonTax25=-50, popu=100 -> target=3
        RequireEcon(FrontierTax(&hud) == 3, "FrontierTax must drop immediately on TargetMet=false (7 -> 3)");
        hud.popularity = 50; hud.tax_rate = 3; hud.tax_popularity = 25; hud.upcoming_total_popularity = -25; // nonTax25=-50 -> bribe=2
        RequireEcon(FrontierTax(&hud) == 2, "FrontierTax must drop immediately into affordable bribe at popu<=55 (3 -> 2)");
        hud.popularity = 80; hud.tax_rate = 2; hud.tax_popularity = 75; hud.upcoming_total_popularity = 275; // nonTax25=+200 -> target=6
        RequireEcon(FrontierTax(&hud) == 3, "FrontierTax must exit unneeded bribe directly to No Tax (2 -> 3)");
    }

    private static void CheckReserveGatedUpgradesAndFloors()
    {
        double normal100 = EconomyPolicy.FoodPerMonth(100, 2);
        // Reserve-gated upgrade: food=40 at P=100 blocks jump to Double (ResFlr(100,4)=77, hyst=8 -> req 85) and Extra (req 63).
        var dBlocked = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 40, 2000, 2, normal100 + 13.0, false, 80);
        RequireEcon(dBlocked.Ration == 2, "food=40 at P=100 must block jump to Double/Extra, got rat=" + dBlocked.Ration);

        // Hysteresis boundary for Double at P=100: ResFlr(100,4,2.5)=77, hyst=ceil(0.5*15.083)=8 -> 85 required to upgrade.
        RequireEcon(EconomyPolicy.ComputeReserveFloor(100, 4, false, 80) == 77 &&
            EconomyPolicy.UpgradeHysteresis(100, 4) == 8,
            "P=100 Double Peace ResFlr must be 77 and hysteresis 8");
        var dAt84 = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 84, 2000, 2, normal100 + 13.0, false, 80);
        RequireEcon(dAt84.Ration == 3, "food=84 (< 77+8) from curRat=2 must hold back Double and pick Extra, got rat=" + dAt84.Ration);
        var dAt85 = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 85, 2000, 2, normal100 + 13.0, false, 80);
        RequireEcon(dAt85.Ration == 4, "food=85 (>= 77+8) from curRat=2 must unlock Double, got rat=" + dAt85.Ration);

        // Hysteresis holds curRat=4 at food=80 (>= 77, < 85), and steps down at food=76 (< 77).
        var dHold80 = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 80, 2000, 4, normal100 + 13.0, false, 80);
        RequireEcon(dHold80.Ration == 4, "hysteresis must retain Double at food=80 (>=77), got rat=" + dHold80.Ration);
        var dDrop76 = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 76, 2000, 4, normal100 + 13.0, false, 80);
        RequireEcon(dDrop76.Ration == 3, "food=76 (<77) must step down from Double to Extra, got rat=" + dDrop76.Ration);

        // Ally request reserves extra food before upgrading.
        var dAllyBlocked = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 90, 2000, 2, normal100 + 13.0, false, 80, 10);
        RequireEcon(dAllyBlocked.Ration == 3, "allyFoodReq=10 must require 85+10=95 food for Double upgrade");
        var dAllyOk = EconomyPolicy.EvaluateRationAndTax(100, 100, 0, 95, 2000, 2, normal100 + 13.0, false, 80, 10);
        RequireEcon(dAllyOk.Ration == 4, "food=95 must satisfy ResFlr+hyst+allyReq for Double upgrade");

        // +1 NE floor: even at rat=0 (0 consumption), ResFlr >= 1 NE (16 at P=100), and Peace SellFlr = ResFlr + 1 NE.
        int oneNe100 = EconomyPolicy.NormalEquivalentMonth(100);
        RequireEcon(oneNe100 == 16, "1 NE at P=100 must be 16, got " + oneNe100);
        RequireEcon(EconomyPolicy.ComputeReserveFloor(100, 0, false, 80) == 16,
            "rat=0 ResFlr must enforce +1 NE floor (16)");
        RequireEcon(EconomyPolicy.ComputeReserveFloor(100, 2, false, 80) == 40 &&
            EconomyPolicy.ComputeSellFloor(100, 2, false, 80, 0) == 56,
            "Peace Normal P=100 must have ResFlr=40 (2.5m) and SellFlr=56 (+1 NE)");

        // War / threat>=5 / peaceRem<=2400t: max(6.0m NE, LegW), and Copper pop+5 preserved.
        RequireEcon(EconomyPolicy.ComputeSellFloor(100, 2, true, 80, 0) == 95,
            "War P=100 with legW=80 must elevate to 6.0m NE = 95");
        RequireEcon(EconomyPolicy.ComputeSellFloor(100, 2, true, 133, 0) == 133,
            "War P=100 with legW=133 must preserve max(6.0m NE, LegW) = 133");
        RequireEcon(EconomyPolicy.ComputeSellFloor(100, 2, false, 80, 105) == 105,
            "Copper Peace SellFlr must preserve pop+5 (105)");
    }

    private static void CheckVarietyBuyTriggerAndQuotes()
    {
        // P=100, Inns (+8), popu=80 (wanted=+1) -> tax=6 (-6), Fc25=+50.
        // Next tax=7 (-8) gives Fc25=0 -> 1 popularity point short of r7 -> buy 2nd variety (Cheese, 40g)!
        double normal100 = EconomyPolicy.FoodPerMonth(100, 2);
        var decAtR6 = EconomyPolicy.EvaluateRationAndTax(100, 80, 200, 100, 1000, 2, normal100 + 5.0, false, 80);
        RequireEcon(decAtR6.Ration == 2 && decAtR6.TaxRate == 6 && decAtR6.Fc25 == 50,
            "precondition: P=100 Inns popu=80 sits at r6, 1 point short of r7");

        var vb1 = EconomyPolicy.EvaluateVarietyBuy(decAtR6, 100, 80, 100, 100, 0, 0, 0, 0, 1000, 250, 40);
        RequireEcon(vb1.ShouldBuy && vb1.ShortfallPoints == 1 && vb1.SuggestedGoodId == EconomyPolicy.GoodIdCheese,
            "1 point short of r7 with 1 food stocked must trigger 2nd variety buy (Cheese)");

        // Negative: already at r7 -> nextTax=8 (> r7) must NOT trigger variety buy.
        var decAtR7 = EconomyPolicy.EvaluateRationAndTax(100, 100, 200, 100, 1000, 2, normal100 + 5.0, false, 80);
        RequireEcon(decAtR7.TaxRate == 7, "precondition: popu=100 Inns sits at r7");
        var vbR7 = EconomyPolicy.EvaluateVarietyBuy(decAtR7, 100, 100, 100, 100, 0, 0, 0, 0, 1000, 250, 40);
        RequireEcon(!vbR7.ShouldBuy, "tax >= r7 must not trigger variety buy");

        // Negative: already 3 varieties stocked -> no 4th variety buy.
        var vb3 = EconomyPolicy.EvaluateVarietyBuy(decAtR6, 100, 80, 100, 80, 10, 0, 10, 50, 1000, 250, 40);
        RequireEcon(!vb3.ShouldBuy, "3 already-stocked varieties must not trigger 4th variety buy");

        // Negative: 2nd variety just bought (stocked=2, foodsEatenPop25=0 pending tick) covers 1-pt shortfall -> no duplicate buy.
        var vbPending = EconomyPolicy.EvaluateVarietyBuy(decAtR6, 100, 80, 100, 95, 5, 0, 0, 0, 1000, 250, 40);
        RequireEcon(!vbPending.ShouldBuy, "pending 2nd variety must suppress duplicate variety buy");

        // 2 points short of r7 with 1 food stocked -> triggers 2nd variety buy, then 3rd once 2nd registers.
        var decGap2 = EconomyPolicy.EvaluateRationAndTax(100, 80, 175, 100, 1000, 2, normal100 + 5.0, false, 80);
        RequireEcon(decGap2.TaxRate == 6 && decGap2.Fc25 == 25, "precondition: base=+7 popu=80 is 2 pts short of r7");
        var vbGap2First = EconomyPolicy.EvaluateVarietyBuy(decGap2, 100, 80, 100, 100, 0, 0, 0, 0, 1000, 250, 40);
        RequireEcon(vbGap2First.ShouldBuy && vbGap2First.ShortfallPoints == 2 && vbGap2First.SuggestedGoodId == EconomyPolicy.GoodIdCheese,
            "2 points short of r7 with 1 food stocked must trigger 2nd variety buy");
        var vbGap2Second = EconomyPolicy.EvaluateVarietyBuy(decGap2, 100, 80, 100, 95, 5, 0, 0, 0, 1000, 250, 40);
        RequireEcon(vbGap2Second.ShouldBuy && vbGap2Second.SuggestedGoodId == EconomyPolicy.GoodIdFruit,
            "2 points short of r7 with 2 foods stocked (1 pending) must trigger 3rd variety buy (Fruit)");

        // Verified DE 2.8.2 GoodBuyQuote fallbacks (Xbow fixed 100 -> 290 + Iron + weapons).
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_CROSSBOWS) == 290, "Xbow quote must be 290");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_IRON_INGOTS) == 225, "Iron quote must be 225");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_SWORDS) == 290, "Sword quote must be 290");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_MACES) == 290, "Mace quote must be 290");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_METAL_ARMOUR) == 290, "Metal Armour quote must be 290");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_PIKES) == 180, "Pike quote must be 180");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_BOWS) == 155, "Bow quote must be 155");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_LEATHER_ARMOUR) == 125, "Leather quote must be 125");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_SPEARS) == 100, "Spear quote must be 100");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_RAW_WHEAT) == 115, "Raw Wheat quote must be 115");
        RequireEcon(GoodBuyQuote(null, Enums.Goods.STORED_FOOD_BREAD) == 40 &&
            GoodBuyQuote(null, Enums.Goods.STORED_FOOD_CHEESE) == 40 &&
            GoodBuyQuote(null, Enums.Goods.STORED_FOOD_MEAT) == 40 &&
            GoodBuyQuote(null, Enums.Goods.STORED_FOOD_FRUIT) == 40, "Food quotes must be 40");

        var liveHud = default(E.PlayStateReturnData);
        liveHud.trade_buy_costs[GoodCrossbows] = 310;
        RequireEcon(GoodBuyQuote(&liveHud, Enums.Goods.STORED_CROSSBOWS) == 310,
            "live positive trade_buy_costs must override fallback quote");
    }

    private static void CheckRunFrontierEconomyOrderingAndEwma()
    {
        EconRecordingOrderSink sink;
        var cap = CreateEconomyCaptain("The Salt Widow", out sink);
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4;
        cap.counts[WheatFarm] = 3;
        cap.counts[Mill] = 1;
        cap.counts[Bakery] = 8;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(500, 40, true);
        cap.foodOutput.Observe(500, 40, true);
        cap.nextTax = int.MaxValue;

        // Verify 800-tick delta EWMA: direct seed < 1600t, EWMA 0.5 >= 1600t.
        int fakeFoodProduced = 0;
        cap.readScore = () => {
            var s = default(E.multiplayer_stats_export);
            s.food_produced[1] = fakeFoodProduced;
            return s;
        };
        cap.ObserveFoodProduction(100, 0);
        cap.ObserveFoodProduction(900, 29); // delta=800t, clock=900 (<1600t) -> seeded directly to 29.0
        RequireEcon(Math.Abs(cap.foodProdMo - 29.0) < 1e-6,
            "foodProdMo < 1600t must seed directly to 29.0, got " + cap.foodProdMo);
        cap.ObserveFoodProduction(1700, 29 + 25); // delta=800t, clock=1700 (>=1600t) -> EWMA 0.5*(29+25)=27.0
        RequireEcon(Math.Abs(cap.foodProdMo - 27.0) < 1e-6,
            "foodProdMo >= 1600t must apply 0.5 EWMA (27.0), got " + cap.foodProdMo);
        // Set foodProdMo to normal100 + 13 (~28.69) so Double wins, and test SetRationing BEFORE SurplusFood!
        cap.foodProdMo = EconomyPolicy.FoodPerMonth(100, 2) + 13.0;
        cap.foodProdSampleClock = 2000;
        fakeFoodProduced = 54;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2050;
        hud.population = 100;
        hud.housing_cap = 104;
        hud.popularity = 100;
        hud.gold = 2000;
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.tax_popularity = 25;
        hud.rationing_popularity = 0;
        hud.upcoming_total_popularity = 25; // base25 = 0
        hud.resources[GoodWood] = 60;
        hud.trade_buy_costs[GoodBread] = 40;
        hud.trade_sell_costs[GoodBread] = 20;
        hud.trade_buy_amounts[GoodBread] = 5;
        hud.trade_sell_amounts[GoodBread] = 5;

        // Food = 105: >= SellFlr(100, 4) + 5 = 93 + 5 = 98, so BOTH SetRationing(4) AND SellGoods(Bread) fire!
        hud.total_food = 105;
        hud.resources[GoodBread] = 105;
        cap.RunFrontierEconomy(2050, &hud);
        int rationIdx = sink.Actions.IndexOf("ration:4");
        int sellIdx = sink.Actions.IndexOf("sell:" + GoodBread);
        RequireEcon(rationIdx >= 0 && sellIdx > rationIdx,
            "SetRationing(4) must execute strictly BEFORE SurplusFood SellGoods (actions=" + string.Join(",", sink.Actions.ToArray()) + ")");

        // Now food = 90 (above SellFlr(2)=56, BELOW SellFlr(4)=93!): rat_b = max(2, 4) = 4 MUST protect food from being sold!
        sink.Actions.Clear(); sink.Sold.Clear(); sink.Rations.Clear();
        hud.total_food = 90;
        hud.resources[GoodBread] = 90;
        cap.RunFrontierEconomy(2100, &hud);
        RequireEcon(sink.Rations.Contains(4) && !sink.Sold.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "rat_b = max(hud->rationing, dec.Ration) must protect SellFlr(4)=93 during pending upgrade at food=90");

        // Downgrade protection: hud.rationing=4, Inns flip dec.Ration -> 2, food=90 -> rat_b = max(4, 2) = 4 MUST still block sell!
        sink.Actions.Clear(); sink.Sold.Clear(); sink.Rations.Clear();
        hud.rationing = 4;
        hud.rationing_popularity = 200;
        hud.upcoming_total_popularity = 425; // base25 = 425 - 25 - 200 = +200 (Inns!)
        hud.total_food = 90;
        hud.resources[GoodBread] = 90;
        cap.RunFrontierEconomy(2150, &hud);
        RequireEcon(sink.Rations.Contains(2) && !sink.Sold.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "rat_b = max(4, 2) = 4 must protect food=90 until downgrade settles on native HUD");

        // Once settled at hud.rationing=2 with food=90 (>= SellFlr(2)+5 = 61), SurplusFood sells bread and preserves -5/variety!
        sink.Actions.Clear(); sink.Sold.Clear(); sink.Bought.Clear();
        hud.rationing = 2;
        hud.rationing_popularity = 0;
        hud.upcoming_total_popularity = 225; // base25 = +200
        hud.total_food = 90;
        hud.resources[GoodBread] = 90;
        cap.RunFrontierEconomy(2200, &hud);
        RequireEcon(sink.Sold.Contains(Enums.Goods.STORED_FOOD_BREAD) && !sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "settled Normal+Sell at food=90 must sell bread without sell-buy ping-pong");

        // -5/variety preservation: 9 bread + 81 cheese = 90 food -> bread has free=4 < 5, cheese has free=76 -> sells cheese, keeps >=5 bread.
        sink.Sold.Clear();
        hud.resources[GoodBread] = 9;
        hud.resources[GoodCheese] = 81;
        cap.RunFrontierEconomy(2250, &hud);
        RequireEcon(sink.Sold.Contains(Enums.Goods.STORED_FOOD_CHEESE) && !sink.Sold.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "SurplusFood must preserve -5 per food variety");

        // End-to-end variety buy in RunFrontierEconomy: popu=80, Inns (+8), r6, 1 variety (Bread only) -> buys Cheese!
        sink.Bought.Clear(); sink.Sold.Clear();
        hud.popularity = 80;
        hud.total_food = 55; // below SellFlr(2)=56 so no food sold
        hud.resources[GoodBread] = 55;
        hud.resources[GoodCheese] = 0;
        hud.resources[GoodMeat] = 0;
        hud.resources[GoodFruit] = 0;
        hud.foodsEaten_popularity = 0;
        cap.nextVarietyBuy = 0;
        cap.RunFrontierEconomy(2300, &hud);
        RequireEcon(sink.Bought.Contains(Enums.Goods.STORED_FOOD_CHEESE),
            "RunFrontierEconomy must buy 5-unit 2nd variety (Cheese) when 1 point short of r7");

        // Late-peace transition (peaceRem <= 2400t) elevates SellFlr to War max(6.0m NE, LegW) = 100 and blocks sell at food=90.
        sink.Sold.Clear(); sink.Bought.Clear();
        cap.peaceActive = true;
        cap.peaceEndClock = 72001;
        hud.game_time = 69601; // peaceRem = 2400t
        hud.popularity = 100;
        hud.total_food = 90;
        hud.resources[GoodBread] = 90;
        cap.nextVarietyBuy = int.MaxValue;
        cap.RunFrontierEconomy(69601, &hud);
        RequireEcon(cap.lastEconomyDecision.SellFlr >= 100 && !sink.Sold.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "peaceRem <= 2400t must switch to War floor max(6.0m NE, LegW)=100 and halt Peace food exports at food=90");
    }

    private static void CheckDeerAwareHuntingAndVarietySynergy()
    {
        // Deer-absent suppression vs deer-present proportional cap.
        RequireEcon(EconomyPolicy.HunterGoal(6, 0, true, 0) == 0,
            "deer-absent map must suppress Hunter's Posts completely (0 huts)");
        RequireEcon(EconomyPolicy.HunterGoal(6, 3, false, 0) == 0,
            "unavailable hunter mapper must suppress Hunter's Posts");
        RequireEcon(EconomyPolicy.HunterGoal(6, 9, true, 6) == 0,
            "heavy enemy threat >= 6 must pause new Hunter's Posts");
        RequireEcon(EconomyPolicy.HunterGoal(6, 1, true, 0) == 1 &&
            EconomyPolicy.HunterGoal(6, 6, true, 0) == 2 &&
            EconomyPolicy.HunterGoal(6, 9, true, 0) == 3 &&
            EconomyPolicy.HunterGoal(6, 12, true, 0) == 4 &&
            EconomyPolicy.HunterGoal(6, 30, true, 0) == 6 &&
            EconomyPolicy.HunterGoal(3, 12, true, 0) == 3,
            "deer-present HunterGoal must scale proportionally (deer/3, bounded by MaxHunters and planned cap)");

        // Safe estate & enemy threat zone exclusion for wild deer.
        int[] otherKeepX = { 320 };
        int[] otherKeepY = { 200 };
        int[] enemyX = { 230 };
        int[] enemyY = { 210 };
        RequireEcon(EconomyPolicy.IsSafeDeerPoint(180, 200, 200, 200, 75, otherKeepX, otherKeepY, 1, enemyX, enemyY, 1),
            "deer on safe side of own keep must be accepted");
        RequireEcon(!EconomyPolicy.IsSafeDeerPoint(270, 200, 200, 200, 75, otherKeepX, otherKeepY, 1, enemyX, enemyY, 1),
            "deer closer to enemy keep (dist 50 vs 70) must be excluded");
        RequireEcon(!EconomyPolicy.IsSafeDeerPoint(220, 205, 200, 200, 75, otherKeepX, otherKeepY, 1, enemyX, enemyY, 1),
            "deer within 18 tiles of enemy combat troops must be excluded");
        RequireEcon(!EconomyPolicy.IsSafeDeerPoint(110, 200, 200, 200, 75, otherKeepX, otherKeepY, 1, enemyX, enemyY, 1),
            "deer outside hunting radius must be excluded");

        // Captain-level safe deer check & FrontierSupplyGoal suppression/eligibility.
        EconRecordingOrderSink sink;
        var cap = CreateEconomyCaptain("The Copper Rider", out sink);
        cap.hunterAvailable = true;
        cap.observedEnemyTroops = new List<Soldier> { new Soldier { Id = 10, Owner = 2, Type = Archer, X = 230, Y = 210 } };
        var world = new List<Building> { cap.home, cap.enemy };
        RequireEcon(cap.IsSafeDeerLocation(180, 200, world) && !cap.IsSafeDeerLocation(220, 205, world),
            "Captain.IsSafeDeerLocation must filter out deer in active enemy threat zones");
        var hunterPlan = new Plan("hunter", 6, 48);
        cap.localDeer = 0;
        RequireEcon(cap.FrontierSupplyGoal(hunterPlan, 6) == 0,
            "FrontierSupplyGoal must return 0 hunters on deer-less maps");
        cap.localDeer = 9;
        RequireEcon(cap.FrontierSupplyGoal(hunterPlan, 6) == 3,
            "FrontierSupplyGoal must cap hunters to 3 for 9 safe deer");

        // Meat food-variety popularity synergy feeding straight into EvaluateRationAndTax higher tax bracket:
        // P=100, popu=80, Inns (+8 = 200), without Meat (V=1 -> base25=200) -> r6 (100g/mo);
        // with Meat from hunters (V=2 -> +1 pop -> base25=225) -> r7 (120g/mo, +20g/mo free tax revenue!).
        double normal100 = EconomyPolicy.FoodPerMonth(100, 2);
        var noMeat = EconomyPolicy.EvaluateRationAndTax(100, 80, 200, 120, 1500, 2, normal100 + 6.0, false, 80);
        var withMeat = EconomyPolicy.EvaluateRationAndTax(100, 80, 225, 120, 1500, 2, normal100 + 6.0, false, 80);
        RequireEcon(noMeat.Ration == 2 && noMeat.TaxRate == 6 && withMeat.Ration == 2 && withMeat.TaxRate == 7 &&
            EconomyPolicy.TaxGoldPerMonth(100, withMeat.TaxRate) - EconomyPolicy.TaxGoldPerMonth(100, noMeat.TaxRate) >= 20.0 - 1e-6,
            "meat food-variety +1 bonus must lift P=100 Inns popu=80 from tax=6 (100g/mo) to tax=7 (120g/mo)");
    }

    private static void CheckBreadBackboneWheatImportAndRoundRobinMix()
    {
        double demand100 = EconomyPolicy.FoodPerMonth(100, 2);
        double target100 = demand100 * EconomyPolicy.FoodSafetyFactor;

        // 1. Zero-grass map: 0 Wheat Farms, dry-ground 1 Mill + 8 Bakeries, ImportWheat = true (~2.45 wheat/mo).
        var zeroGrass = EconomyPolicy.EvaluateFoodMix(100, 2, 0, 0);
        RequireEcon(zeroGrass.TargetVarieties == 1 && zeroGrass.WheatFarms == 0 &&
            zeroGrass.Mills == 1 && zeroGrass.Bakeries == 8 &&
            zeroGrass.DairyFarms == 0 && zeroGrass.Orchards == 0 && zeroGrass.Hunters == 0 &&
            zeroGrass.ImportWheat && zeroGrass.WheatImportMo > 2.4 && zeroGrass.WheatImportMo < 2.6,
            "zero-grass P=100 Normal must plan 0 Wheat + 1 Mill + 8 Bakeries + Raw Wheat import");

        // 2. Scarce grass (162 tiles = 2 Wheat Farms): all oasis to Wheat Farms, 0 Orchards/Dairies, ImportWheat = true.
        var scarceGrass = EconomyPolicy.EvaluateFoodMix(100, 2, 162, 0);
        RequireEcon(scarceGrass.TargetVarieties == 1 && scarceGrass.WheatFarms == 2 &&
            scarceGrass.Mills == 1 && scarceGrass.Bakeries == 8 &&
            scarceGrass.DairyFarms == 0 && scarceGrass.Orchards == 0 && scarceGrass.ImportWheat &&
            scarceGrass.WheatImportMo > 0.5 && scarceGrass.WheatImportMo < 0.7,
            "scarce-grass P=100 Normal must spend all oasis on 2 Wheat Farms and import the remaining Raw Wheat");

        // 3. Medium grass (260 tiles = 3 Wheat Farms): exact 8ab911ff verified 3 Wheat + 1 Mill + 8 Bakeries, no import.
        var medGrass = EconomyPolicy.EvaluateFoodMix(100, 2, 260, 0);
        RequireEcon(medGrass.TargetVarieties == 1 && medGrass.WheatFarms == 3 &&
            medGrass.Mills == 1 && medGrass.Bakeries == 8 &&
            medGrass.DairyFarms == 0 && medGrass.Orchards == 0 && !medGrass.ImportWheat &&
            medGrass.WheatImportMo == 0.0,
            "medium-grass P=100 Normal must match 8ab911ff verified 3 Wheat + 1 Mill + 8 Bakeries with 0 Orchards");

        // 4. Zero grass + safe wild deer at P=60: V=2 (Bread via Wheat import + Meat via Hunters) with 0 oasis!
        var aridDeer = EconomyPolicy.EvaluateFoodMix(60, 2, 0, 12);
        RequireEcon(aridDeer.TargetVarieties == 2 && aridDeer.WheatFarms == 0 && aridDeer.Hunters == 4 &&
            aridDeer.Mills == 1 && aridDeer.Bakeries >= 2 && aridDeer.ImportWheat,
            "zero-grass P=60 with 12 deer must achieve V=2 (Imported-Wheat Bread + 4 Hunters)");

        // 5. Plentiful grass V=2 (2200 tiles, 0 deer, P=100 Normal): Bread + Cheese round-robin (1/2 each, 1.25x total).
        var mixV2 = EconomyPolicy.EvaluateFoodMix(100, 2, 2200, 0);
        RequireEcon(mixV2.TargetVarieties == 2 && mixV2.WheatFarms == 2 && mixV2.Mills == 1 &&
            mixV2.Bakeries == 4 && mixV2.DairyFarms == 17 && mixV2.Orchards == 0 && !mixV2.ImportWheat,
            "plentiful-grass (2200 tiles) P=100 Normal must size V=2 Bread+Cheese (2 Wheat, 1 Mill, 4 Bakeries, 17 Dairies)");
        double v2BreadOut = mixV2.Bakeries * EconomyPolicy.BakeryBreadPerMo;
        double v2CheeseOut = mixV2.DairyFarms * EconomyPolicy.DairyCheesePerMo;
        RequireEcon(v2BreadOut >= target100 / 2.0 && v2CheeseOut >= target100 / 2.0 && v2BreadOut + v2CheeseOut >= target100,
            "V=2 round-robin mix must cover 1/2 demand per variety and 1.25x total demand");

        // 6. Plentiful grass V=3 (2800 tiles, 0 deer, P=100 Normal): Bread + Cheese + Apples round-robin (1/3 each).
        var mixV3 = EconomyPolicy.EvaluateFoodMix(100, 2, 2800, 0);
        RequireEcon(mixV3.TargetVarieties == 3 && mixV3.WheatFarms == 1 && mixV3.Mills == 1 &&
            mixV3.Bakeries == 3 && mixV3.DairyFarms == 11 && mixV3.Orchards == 14 && !mixV3.ImportWheat,
            "plentiful-grass (2800 tiles) P=100 Normal must size V=3 Bread+Cheese+Apples (1 Wheat, 1 Mill, 3 Bakeries, 11 Dairies, 14 Orchards)");
        double v3BreadOut = mixV3.Bakeries * EconomyPolicy.BakeryBreadPerMo;
        double v3CheeseOut = mixV3.DairyFarms * EconomyPolicy.DairyCheesePerMo;
        double v3AppleOut = mixV3.Orchards * EconomyPolicy.OrchardApplesPerMo;
        RequireEcon(v3BreadOut >= target100 / 3.0 && v3CheeseOut >= target100 / 3.0 && v3AppleOut >= target100 / 3.0 &&
            v3BreadOut + v3CheeseOut + v3AppleOut >= target100,
            "V=3 round-robin mix must cover 1/3 demand per variety and 1.25x total demand");

        // 7. Plentiful grass + wild deer V=4 (2200 tiles, 12 deer, P=100 Normal): Bread + Meat + Cheese + Apples (1/4 each).
        var mixV4 = EconomyPolicy.EvaluateFoodMix(100, 2, 2200, 12);
        RequireEcon(mixV4.TargetVarieties == 4 && mixV4.Hunters == 4 && mixV4.WheatFarms == 1 &&
            mixV4.Mills == 1 && mixV4.Bakeries == 2 && mixV4.DairyFarms == 9 && mixV4.Orchards == 10 && !mixV4.ImportWheat,
            "plentiful-grass + 12 deer P=100 Normal must achieve V=4 with fewer oasis tiles than V=3 without deer");

        // 8. End-to-end zero-grass Raw Wheat import in RunFrontierEconomy (buys Raw Wheat at 115g, NOT finished Bread at 40g!).
        EconRecordingOrderSink sink;
        var cap = CreateEconomyCaptain("The Bellfounder", out sink);
        cap.frontierFarmland = 0; // zero grass!
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4;
        cap.counts[Mill] = 1;
        cap.counts[Bakery] = 2;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(500, 40, true);
        cap.foodOutput.Observe(500, 40, true);
        cap.nextTax = int.MaxValue;
        cap.nextVarietyBuy = int.MaxValue;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2500;
        hud.population = 100;
        hud.housing_cap = 104;
        hud.popularity = 100;
        hud.gold = 1000;
        hud.total_food = 35; // above famine (<20), below SellFlr -> needs cheap food via Raw Wheat!
        hud.resources[GoodBread] = 35;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodWheat] = 0;
        hud.resources[GoodFlour] = 0;
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.tax_popularity = 25;
        hud.upcoming_total_popularity = 25;
        hud.trade_buy_costs[GoodBread] = 40;
        hud.trade_buy_costs[GoodWheat] = 115;

        cap.RunFrontierEconomy(2500, &hud);
        RequireEcon(cap.frontierFoodMix.ImportWheat &&
            sink.Bought.Contains(Enums.Goods.STORED_RAW_WHEAT) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "zero-grass Mill+Bakeries at 35 food must import Raw Wheat (2.88g/bread) instead of finished Bread (8g/unit)");

        // Dry-ground Bakery build allowance on zero-grass map (WheatFarm=0, Mill=1, ImportWheat=true) must allow up to 8 bakeries!
        RequireEcon(cap.FrontierBuildAllowed(new Plan("bakery", 8, 34), &hud),
            "zero-grass Wheat Import must allow expanding Bakeries past 2 even with 0 Wheat Farms");
    }
}
