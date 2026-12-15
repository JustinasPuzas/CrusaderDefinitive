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
        Console.WriteLine("PASS: EconomyPolicy, FrontierEconomy, weapon/leather/iron/ranged gates, hunting, variety, GoodBuyQuote, and food-mix checks.");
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
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<Enums.Goods> WeaponsSet = new List<Enums.Goods>();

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
            else if (cmd == Enums.GameActionCommand.MakeTroop)
            {
                Recruited.Add((Enums.eChimps)value);
                Actions.Add("recruit:" + value);
            }
            else if (cmd == Enums.GameActionCommand.SetNextWeaponMade)
            {
                WeaponsSet.Add((Enums.Goods)value);
                Actions.Add("weapon:" + value);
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
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("ownMix", new int[5]);
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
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
        CheckWeaponOrderPolicy4AAndSharedGoodWood();
        CheckIronCashCropWoodAndForgeReserves();
        CheckLeatherSupplyDairyTannerAndStrandedCrossbows();
        CheckLowGrassMajorityArchersVsOasisRichCrossbows();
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
        var warmWep = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, 30000, false, 20, 0, 4, 1500, 200);
        var warmIron = EconomyPolicy.EvaluateIronCashCrop(true, 1, 8, 50, false, false, false, false, false, 15, 1, 0, 50, 6, 0);
        var warmRanged = EconomyPolicy.EvaluateRangedComposition(1200, 3, 20, 2, 0, 1200);
        var warmLeather = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, 30000, 2, 3, 0, 10, 0, 15, 800, 200, 50, 25);
        RequireEcon(warm.Ration >= 2 && warmMix.TargetVarieties == 4 && !warmVar.ShouldBuy &&
            warmWep.Action == WeaponSourceAction.Forge && warmIron.ShouldBuildIronMine &&
            warmRanged.Mode == RangedCompositionMode.CrossbowPrimary && warmLeather.ShouldBuyLeather,
            "warmup sanity");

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
            var w = EconomyPolicy.EvaluateWeaponOrder((WeaponWorkshopKind)(i % 3), 10 + (i % 3) * 5, 1, 25, true, 30000, false, i & 31, 0, 4, 2000, 200);
            var ir = EconomyPolicy.EvaluateIronCashCrop(true, i & 3, 8, 20 + (i & 31), false, (i & 1) == 0, false, false, false, i & 31, i & 1, 0, 50, 6, 0);
            var rg = EconomyPolicy.EvaluateRangedComposition((i & 7) * 200, 3, 20, i & 3, i & 7, 600 + (i & 1) * 800);
            var le = EconomyPolicy.EvaluateLeatherSupply((i & 7) * 200, 3, true, 30000, 2, i & 3, i & 1, 10, i & 7, 15, 700, 200, 50, 25);
            checksum += d.Ration + d.TaxRate + (v.ShouldBuy ? 1 : 0) + m.Bakeries
                + w.UpfrontGold + (ir.ShouldSellIron ? 1 : 0) + rg.ArcherTargetPercent + (le.ShouldBuyLeather ? 1 : 0);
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
        // Set foodProdMo to normal100 + 16 (~31.69, FoodTradeMode.Sell) so Double wins cleanly and SetRationing runs BEFORE SurplusFood!
        cap.foodProdMo = EconomyPolicy.FoodPerMonth(100, 2) + 16.0;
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

    private static void CheckWeaponOrderPolicy4AAndSharedGoodWood()
    {
        // 1. Arm Q=10 (BUY) vs Q=15 (FORGE) on no-iron map during peace (!buyingWood):
        //    Buy(10)=580g vs Full(aw=0)=630g / Full(aw=20)=590g -> BUY.
        //    Buy(15)=870g vs Full(aw=0)=855g / Full(aw=20)=815g -> FORGE.
        int peaceLong = 15 * EconomyPolicy.TicksPerPeaceMinute; // 36,000 ticks (15m)
        var arm10Empty = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 10, 1, 25, true, peaceLong, false, 0, 0, 4, 2000, 200);
        var arm10Stock = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 10, 1, 25, true, peaceLong, false, 20, 0, 4, 2000, 200);
        RequireEcon(arm10Empty.Action == WeaponSourceAction.Buy && arm10Empty.DirectBuyCost == 580 && arm10Empty.FullForgeCost == 630 &&
            arm10Stock.Action == WeaponSourceAction.Buy && arm10Stock.FullForgeCost == 590,
            "Arm Q=10 must choose BUY (Full=630/590 > Buy=580)");

        var arm15Empty = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 25, true, peaceLong, false, 0, 0, 4, 2000, 200);
        var arm15Stock = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 25, true, peaceLong, false, 20, 0, 4, 2000, 200);
        RequireEcon(arm15Empty.Action == WeaponSourceAction.Forge && arm15Empty.DirectBuyCost == 870 &&
            arm15Empty.UpfrontGold == 855 && arm15Empty.FullForgeCost == 855 &&
            arm15Stock.Action == WeaponSourceAction.Forge && arm15Stock.UpfrontGold == 775 && arm15Stock.FullForgeCost == 815,
            "Arm Q=15 must choose FORGE (Full=855/815 < Buy=870)");

        // Armourer delivery horizons: >= 10.3m @ 25t (24,720t >= 24,700t) and >= 5.8m @ 10t (13,920t >= 13,900t).
        var arm15At25Pass = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 25, true, (int)(10.3 * 2400), false, 20, 0, 4, 2000, 200);
        var arm15At25Fail = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 25, true, (int)(10.2 * 2400), false, 20, 0, 4, 2000, 200);
        var arm15At10Pass = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 10, true, (int)(5.8 * 2400), false, 20, 0, 4, 2000, 200);
        var arm15At10Fail = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 10, true, (int)(5.7 * 2400), false, 20, 0, 4, 2000, 200);
        RequireEcon(arm15At25Pass.Action == WeaponSourceAction.Forge && arm15At25Pass.DeliveryTicks == 24700 &&
            arm15At25Fail.Action == WeaponSourceAction.MercenaryOrBuy && !arm15At25Fail.MeetsDelivery &&
            arm15At10Pass.Action == WeaponSourceAction.Forge && arm15At10Pass.DeliveryTicks == 13900 &&
            arm15At10Fail.Action == WeaponSourceAction.MercenaryOrBuy && !arm15At10Fail.MeetsDelivery,
            "Arm Q=15 delivery horizon must hold at >= 10.3m @ 25t and >= 5.8m @ 10t");

        // 2. Swd Q=20 (BUY / skip Blacksmith on no-iron maps in favor of 80g Arab Swordsmen):
        var swd20Empty = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Blacksmith, 20, 1, 25, true, 60000, false, 0, 0, 4, 3000, 200, false);
        var swd20Stock = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Blacksmith, 20, 1, 25, true, 60000, false, 20, 0, 4, 3000, 200, false);
        RequireEcon(swd20Empty.Action == WeaponSourceAction.MercenaryOrBuy && swd20Empty.SkippedForArabSwordsman &&
            swd20Empty.DirectBuyCost == 1160 && swd20Empty.FullForgeCost == 1180 && !swd20Empty.FullCheaperThanBuy &&
            swd20Stock.Action == WeaponSourceAction.MercenaryOrBuy && swd20Stock.SkippedForArabSwordsman,
            "Swd Q=20 on no-iron map must skip Blacksmith in favor of 80g Arab Swordsmen / direct buy");

        // 3. Pike Q=10 single shared GoodWood pool: aw=0 -> 200g, aw=20 -> 120g, aw=24 -> 100g, monotonic Full(aw).
        var pikeAw0 = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 0, 0, 4, 1000, 200);
        var pikeAw20 = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 20, 0, 4, 1000, 200);
        var pikeAw23 = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 23, 0, 4, 1000, 200);
        var pikeAw24 = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 24, 0, 4, 1000, 200);
        RequireEcon(pikeAw0.Action == WeaponSourceAction.Forge && pikeAw0.WoodNeed == 24 && pikeAw0.WoodLots == 5 &&
            pikeAw0.WoodExcess == 1 && pikeAw0.UpfrontGold == 200 && pikeAw0.FullForgeCost == 198 && pikeAw0.DirectBuyCost == 360,
            "Pike Q=10 @ aw=0 must require 200g upfront (5 lots, excess=1, Full=198 < 360)");
        RequireEcon(pikeAw20.Action == WeaponSourceAction.Forge && pikeAw20.WoodLots == 1 &&
            pikeAw20.WoodExcess == 1 && pikeAw20.UpfrontGold == 120 && pikeAw20.FullForgeCost == 158,
            "Pike Q=10 @ aw=20 must require 120g upfront (1 lot, excess=1, Full=158)");
        RequireEcon(pikeAw23.UpfrontGold == 120 && pikeAw24.Action == WeaponSourceAction.Forge &&
            pikeAw24.WoodLots == 0 && pikeAw24.WoodExcess == 0 && pikeAw24.UpfrontGold == 100 && pikeAw24.FullForgeCost == 148,
            "Pike Q=10 @ aw>=24 must require 100g upfront (0 lots, Full=148)");

        // Monotonicity sweep across aw=0..40 AND single shared pool with hovelW (freeHousing=0 adds +6w once).
        int prevFull = int.MaxValue;
        int prevUpf = int.MaxValue;
        for (int aw = 0; aw <= 40; aw++)
        {
            var p = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, aw, 0, 4, 1000, 200);
            RequireEcon(p.FullForgeCost <= prevFull && p.UpfrontGold <= prevUpf,
                "single-GoodWood FullForgeCost and UpfrontGold must be monotonically non-increasing at aw=" + aw);
            prevFull = p.FullForgeCost;
            prevUpf = p.UpfrontGold;
        }
        var pikeNeedHovel = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 20, 0, 0, 1000, 200);
        RequireEcon(pikeNeedHovel.WoodNeed == 30 && pikeNeedHovel.WoodLots == 2 && pikeNeedHovel.WoodExcess == 0 && pikeNeedHovel.UpfrontGold == 140,
            "missing housing must debit hovelW=6 into the same single GoodWood pool (woodNeed=30, aw=20 -> 2 lots, 140g)");

        // Poleturner delivery horizons: >= 9.8m @ 25t (23,520t >= 23,470t) and >= 5.1m @ 10t (12,240t >= 12,220t).
        var pike25Pass = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, (int)(9.8 * 2400), false, 24, 0, 4, 1000, 200);
        var pike25Fail = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, (int)(9.7 * 2400), false, 24, 0, 4, 1000, 200);
        var pike10Pass = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 10, true, (int)(5.1 * 2400), false, 24, 0, 4, 1000, 200);
        var pike10Fail = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 10, true, (int)(5.0 * 2400), false, 24, 0, 4, 1000, 200);
        RequireEcon(pike25Pass.Action == WeaponSourceAction.Forge && pike25Pass.DeliveryTicks == 23470 &&
            pike25Fail.Action == WeaponSourceAction.MercenaryOrBuy &&
            pike10Pass.Action == WeaponSourceAction.Forge && pike10Pass.DeliveryTicks == 12220 &&
            pike10Fail.Action == WeaponSourceAction.MercenaryOrBuy,
            "Pike Q=10 delivery horizon must hold at >= 9.8m @ 25t and >= 5.1m @ 10t");

        // 4. !buyingWood block, upfront cash gate, and War / Short Peace Merc+buy fallback:
        var pikeBuyingWood = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, true, 24, 0, 4, 2000, 200);
        var armBuyingWood = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 25, true, peaceLong, true, 20, 0, 4, 2000, 200);
        RequireEcon(pikeBuyingWood.Action == WeaponSourceAction.Buy && armBuyingWood.Action == WeaponSourceAction.Buy,
            "buyingWood=true must block both Poleturner and Armourer forging");

        var pikeCashShort = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 0, 0, 4, 399, 200);
        var pikeCashExact = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 25, true, peaceLong, false, 0, 0, 4, 400, 200);
        RequireEcon(pikeCashShort.Action == WeaponSourceAction.Buy && !pikeCashShort.MeetsUpfront &&
            pikeCashExact.Action == WeaponSourceAction.Forge && pikeCashExact.MeetsUpfront,
            "gold - res >= upf must gate forging at exact upfront threshold (399-200 < 200 <= 400-200)");

        var pikeWar = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Poleturner, 10, 1, 10, false, 0, false, 30, 0, 4, 3000, 200);
        var armShortPeace = EconomyPolicy.EvaluateWeaponOrder(WeaponWorkshopKind.Armourer, 15, 1, 10, true, 5 * 2400, false, 30, 0, 4, 3000, 200);
        RequireEcon(pikeWar.Action == WeaponSourceAction.MercenaryOrBuy && armShortPeace.Action == WeaponSourceAction.MercenaryOrBuy,
            "War and Short Peace (5m) must fall back to Mercenary/Bedouin + direct market purchases");

        // 5. End-to-end FrontierEconomy wiring (FrontierBuildAllowed + RunFrontierEconomy):
        EconRecordingOrderSink sink;
        var cap = CreateEconomyCaptain("The Salt Widow", out sink);
        cap.frontierIron = false; // no-iron map
        cap.frontierBuyingWood = false;
        cap.counts[Market] = 1; cap.counts[Granary] = 1; cap.counts[Stockpile] = 2;
        cap.counts[Armoury] = 1; cap.counts[StoneBarracks] = 1;
        cap.counts[Woodcutter] = 4; cap.counts[Bakery] = 2;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(500, 40, true);
        cap.foodOutput.Observe(500, 40, true);
        cap.nextTax = int.MaxValue;
        cap.nextVarietyBuy = int.MaxValue;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2000; // 29m peace remaining out of 30m
        hud.population = 50;
        hud.housing_cap = 56;
        hud.popularity = 100;
        hud.gold = 1400;
        hud.total_food = 60;
        hud.resources[GoodWood] = 24;
        hud.resources[GoodBread] = 60;
        hud.rationing = 2;
        hud.tax_rate = 3;

        var polePlan = new Plan("poleturner", 1, 33);
        var armPlan = new Plan("armourer", 2, 33);
        var bsPlan = new Plan("blacksmith", 1, 33);

        RequireEcon(cap.FrontierBuildAllowed(polePlan, &hud) &&
            cap.FrontierBuildAllowed(armPlan, &hud) &&
            !cap.FrontierBuildAllowed(bsPlan, &hud),
            "FrontierBuildAllowed on no-iron long peace must allow Poleturner & Armourer and skip Blacksmith");

        cap.frontierBuyingWood = true;
        RequireEcon(!cap.FrontierBuildAllowed(polePlan, &hud) && !cap.FrontierBuildAllowed(armPlan, &hud),
            "FrontierBuildAllowed must block Poleturner & Armourer while buyingWood is true");

        cap.frontierBuyingWood = false;
        cap.peaceActive = false;
        RequireEcon(!cap.FrontierBuildAllowed(polePlan, &hud) && !cap.FrontierBuildAllowed(armPlan, &hud),
            "FrontierBuildAllowed must block no-iron Poleturner & Armourer during War");

        // During Peace with a forged Armourer standing on a no-iron map and 0 iron, RunFrontierEconomy buys Raw Iron (225g/5).
        sink.Bought.Clear();
        cap.peaceActive = true;
        cap.counts[Armourer] = 1;
        hud.resources[GoodIron] = 0;
        hud.resources[GoodMetalArmour] = 0;
        hud.resources[GoodCrossbows] = 15;
        hud.resources[GoodLeatherArmour] = 15;
        hud.gold = 1500;
        cap.RunFrontierEconomy(2150, &hud);
        RequireEcon(sink.Bought.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "Peace no-iron Armourer with 0 iron in RunFrontierEconomy must buy Raw Iron (225g/5) to keep forging");

        // Workshop audit switches Poleturner to STORED_PIKES.
        cap.ownPoleturners = new HashSet<int> { 91 };
        cap.workshopAuditType = Poleturner;
        cap.workshopOpened = 2200;
        hud.in_structure = 91;
        hud.in_structure_type = Poleturner;
        hud.weapon_being_made_next = GoodSpears;
        cap.RunWorkshopOrder(2203, &hud);
        RequireEcon(sink.WeaponsSet.Contains(Enums.Goods.STORED_PIKES),
            "RunWorkshopOrder must switch Poleturner to STORED_PIKES");

        cap.counts[Armourer] = 0;
        cap.peaceActive = false;
        sink.Bought.Clear();
        // During War on no-iron Armour lord with surplus gold and leather>=crossbows, RunFrontierEconomy buys Metal Armour directly.
        hud.resources[GoodCrossbows] = 10;
        hud.resources[GoodLeatherArmour] = 10;
        hud.resources[GoodMetalArmour] = 0;
        hud.gold = 1200;
        cap.RunFrontierEconomy(2300, &hud);
        RequireEcon(sink.Bought.Contains(Enums.Goods.STORED_METAL_ARMOUR),
            "War no-iron fallback in RunFrontierEconomy must buy finished Metal Armour directly when stock is 0");
    }

    private static void CheckIronCashCropWoodAndForgeReserves()
    {
        // (a) Wood scarce (wood < core wood reserve or buyingWood=true): BOTH Iron Mine build AND surplus iron export gated off!
        int coreReserve = EconomyPolicy.ComputeIronMineWoodReserve(true, true, true, false); // 6 + 15 + 20 = 41w
        RequireEcon(coreReserve == 41, "core wood reserve for housing(6)+food(15)+quarry(20) must equal 41w, got " + coreReserve);

        var scarceWood = EconomyPolicy.EvaluateIronCashCrop(
            true, 0, 8, 30, false, true, true, true, false, 20, 0, 0, 50, 6, 0);
        RequireEcon(!scarceWood.ShouldBuildIronMine && !scarceWood.ShouldSellIron &&
            !scarceWood.WoodSufficientForBuild && !scarceWood.WoodSufficientForExport &&
            scarceWood.RequiredWoodReserve == 41 && scarceWood.RequiredWoodToBuild == 61,
            "wood < core reserve (30 < 41) must gate off BOTH proactive Iron Mine build and iron-for-gold export");

        var buyingWoodGate = EconomyPolicy.EvaluateIronCashCrop(
            true, 0, 8, 80, true, false, false, false, false, 20, 0, 0, 50, 6, 0);
        RequireEcon(!buyingWoodGate.ShouldBuildIronMine && !buyingWoodGate.ShouldSellIron,
            "buyingWood=true must gate off iron cash-crop building and export");

        // Wood meets export reserve (15 >= 10) but below build reserve+20 (15 < 30): exports surplus iron but waits to build mine.
        var exportOnly = EconomyPolicy.EvaluateIronCashCrop(
            true, 1, 8, 15, false, false, false, false, false, 10, 0, 0, 50, 6, 0);
        RequireEcon(!exportOnly.ShouldBuildIronMine && exportOnly.ShouldSellIron &&
            exportOnly.SellableIronUnits == 10 && exportOnly.ExpectedGoldPerBatch == 115,
            "when wood meets export reserve (15>=10) but not build reserve (30), sell surplus iron (+115g/5) without spending wood on a new mine");

        // (b) Wood & forging reserves met with 0 active Armourers/Blacksmiths (proactive cash-crop lord):
        //     builds Iron Mines proactively AND exports raw iron freely (+115g / 5 iron) down to < 5.
        var cashCropOpen = EconomyPolicy.EvaluateIronCashCrop(
            true, 0, 8, 45, false, false, false, false, false, 5, 0, 0, 50, 6, 0);
        RequireEcon(cashCropOpen.ShouldBuildIronMine && cashCropOpen.TargetIronMines >= 2 &&
            cashCropOpen.ForgingIronReserve == 0 && cashCropOpen.ShouldSellIron &&
            cashCropOpen.ExpectedGoldPerBatch == 115,
            "proactive iron-for-gold lord with sufficient wood (45 >= 30) must build Iron Mines and sell 5-iron batches (+115g)");

        // (c) Preserves iron needed by active Armourers & Blacksmiths (5 iron per active forge):
        var forgeProtected = EconomyPolicy.EvaluateIronCashCrop(
            true, 2, 8, 60, false, false, false, false, false, 19, 2, 1, 50, 6, 0); // 3 forges -> 15 iron reserve; 19 < 15+5 -> hold!
        var forgeSurplus = EconomyPolicy.EvaluateIronCashCrop(
            true, 2, 8, 60, false, false, false, false, false, 20, 2, 1, 50, 6, 0);   // 20 >= 15+5 -> sell 5!
        RequireEcon(forgeProtected.ForgingIronReserve == 15 && !forgeProtected.ShouldSellIron &&
            forgeSurplus.ForgingIronReserve == 15 && forgeSurplus.ShouldSellIron && forgeSurplus.SellableIronUnits == 5,
            "active Armourers(2)+Blacksmith(1) must reserve 15 iron (hold at 19, sell surplus batch at 20)");

        // End-to-end FrontierEconomy wiring (non-Armour lord builds proactive Iron Mine & exports surplus iron cleanly).
        EconRecordingOrderSink sink;
        var cap = CreateEconomyCaptain("The Copper Rider", out sink);
        cap.frontierIron = true;
        cap.frontierStone = true;
        cap.counts[Market] = 1; cap.counts[Granary] = 1; cap.counts[Stockpile] = 2;
        cap.counts[Quarry] = 1; cap.counts[OxTether] = 1;
        cap.counts[Woodcutter] = 4; cap.counts[WheatFarm] = 2;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(WheatFarm, 0, 1, 1);
        cap.timberOutput.Observe(500, 40, true);
        cap.foodOutput.Observe(500, 40, true);

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2000;
        hud.population = 40;
        hud.housing_cap = 48;
        hud.total_food = 50;
        hud.peasants_available_for_troops = 6;
        hud.resources[GoodWood] = 8; // below MinIronCashCropWoodReserve=10
        hud.resources[GoodIron] = 10;

        var ironPlan = new Plan("iron", 8, 100);
        RequireEcon(!cap.FrontierBuildAllowed(ironPlan, &hud), "FrontierBuildAllowed must block IronMine when wood=8 < reserve+20");
        cap.ExportFrontierSurplus(&hud);
        RequireEcon(!sink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "ExportFrontierSurplus must not export iron when wood=8 < reserve");

        // Raise wood to 40 (above 10+20=30) with 0 forges -> proactive IronMine allowed AND 10 iron exports cleanly.
        hud.resources[GoodWood] = 40;
        RequireEcon(cap.FrontierBuildAllowed(ironPlan, &hud),
            "FrontierBuildAllowed must proactively allow IronMine for non-Armour lord when wood=40 >= 30");
        cap.ExportFrontierSurplus(&hud);
        RequireEcon(sink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "ExportFrontierSurplus must export surplus iron when wood & forge reserves are met");

        // Add 2 active Armourers -> 10 iron must be preserved (10 < 10+5 -> no export; 15 >= 10+5 -> export).
        sink.Sold.Clear();
        cap.counts[Armourer] = 2;
        cap.ExportFrontierSurplus(&hud);
        RequireEcon(!sink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "ExportFrontierSurplus must preserve 10 iron for 2 active Armourers");
        hud.resources[GoodIron] = 15;
        cap.ExportFrontierSurplus(&hud);
        RequireEcon(sink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "ExportFrontierSurplus must export surplus iron batch at 15 iron with 2 active Armourers");
    }

    private static void CheckLeatherSupplyDairyTannerAndStrandedCrossbows()
    {
        int peaceLong = 15 * EconomyPolicy.TicksPerPeaceMinute;

        // (a) Dairy-to-Tanner ratio gating: NEVER build a Tanner with 0 or 1 Dairy Farms!
        var zeroDairy = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 0, 0, 0, 0, 15, 800, 200, 50, 25);
        var oneDairy = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 1, 0, 0, 0, 15, 800, 200, 50, 25);
        var twoDairy = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 2, 0, 0, 0, 15, 800, 200, 50, 25);
        var secondTannerBlocked = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 4, 3, 1, 0, 0, 15, 800, 200, 50, 25);
        var secondTannerReady = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 4, 4, 1, 0, 0, 15, 800, 200, 50, 25);
        RequireEcon(zeroDairy.TargetDairies == 3 && zeroDairy.TargetTanners == 1 && zeroDairy.AllowBuildDairy && !zeroDairy.AllowBuildTanner,
            "must NEVER allow building Tanner with 0 Dairy Farms (target 3 Dairies per Tanner)");
        RequireEcon(oneDairy.AllowBuildDairy && !oneDairy.AllowBuildTanner,
            "must NEVER allow building Tanner with only 1 Dairy Farm");
        RequireEcon(twoDairy.AllowBuildDairy && twoDairy.AllowBuildTanner,
            "must allow 1st Tanner once >= 2 Dairy Farms exist while scaling to 3 Dairies for cheese variety");
        RequireEcon(!secondTannerBlocked.AllowBuildTanner && secondTannerReady.AllowBuildTanner && secondTannerReady.TargetTanners == 2,
            "2nd Tanner (for 4 Fletchers) must stay blocked at 3 Dairies and unlock at >= 4 Dairies");

        // (b) Stranded crossbows fix (Crater Lake: 10 crossbows in Armoury at 0 leather -> automatic 125g / 5 Leather buy!).
        var stranded = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 2, 1, 10, 0, 15, 450, 200, 50, 25);
        RequireEcon(stranded.StrandedCrossbows == 10 && stranded.ShouldBuyLeather && stranded.Mode == LeatherSupplyMode.ProduceAndBuy,
            "10 stranded crossbows at 0 leather must trigger automatic 125g/5 Leather purchase even when Tanner exists");

        // War / short peace or scarce oasis with stranded crossbows also triggers direct Leather buy.
        var warStranded = EconomyPolicy.EvaluateLeatherSupply(200, 3, false, 0, 2, 0, 0, 7, 0, 10, 400, 200, 45, 25);
        RequireEcon(warStranded.ShouldBuyLeather && warStranded.Mode == LeatherSupplyMode.BuyDirect && warStranded.TargetTanners == 0,
            "war/scarce-oasis with 7 stranded crossbows must buy Leather directly (125g/5)");

        // (c) Cash and food reserve protection:
        var lowGold = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 2, 1, 12, 0, 15, 324, 200, 50, 25); // 324 < 200+125
        var exactGold = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 2, 1, 12, 0, 15, 325, 200, 50, 25);
        var lowFood = EconomyPolicy.EvaluateLeatherSupply(1200, 3, true, peaceLong, 2, 2, 1, 12, 0, 15, 800, 200, 24, 25);
        RequireEcon(!lowGold.ShouldBuyLeather && exactGold.ShouldBuyLeather && !lowFood.ShouldBuyLeather,
            "EvaluateLeatherSupply must strictly respect cashReserve+125 and foodReserve");

        // End-to-end FrontierEconomy: Dairy-to-Tanner ratio gate + Crater Lake 12-crossbow/0-leather buy at 450g!
        EconRecordingOrderSink sink;
        var cap = CreateEconomyCaptain("The Bellfounder", out sink);
        cap.frontierFarmland = 80; // 1,280 oasis tiles (oasis-rich)
        cap.counts[Market] = 1; cap.counts[Granary] = 1; cap.counts[Stockpile] = 2;
        cap.counts[Armoury] = 1; cap.counts[StoneBarracks] = 1; cap.counts[Fletcher] = 2;
        cap.counts[Woodcutter] = 4; cap.counts[WheatFarm] = 3; cap.counts[Mill] = 1; cap.counts[Bakery] = 4;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(500, 40, true);
        cap.foodOutput.Observe(500, 40, true);
        cap.nextTax = int.MaxValue;
        cap.nextVarietyBuy = int.MaxValue;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2500;
        hud.population = 60;
        hud.housing_cap = 64;
        hud.popularity = 100;
        hud.gold = 500;
        hud.total_food = 50;
        hud.resources[GoodBread] = 50;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodCrossbows] = 12;
        hud.resources[GoodLeatherArmour] = 0; // Crater Lake 0-leather stall!
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.trade_buy_costs[GoodLeatherArmour] = 125;

        var tannerPlan = new Plan("tanner", 2, 34);
        var dairyPlan = new Plan("dairy", 6, 80);
        cap.counts[DairyFarm] = 0;
        RequireEcon(!cap.FrontierBuildAllowed(tannerPlan, &hud) && cap.FrontierBuildAllowed(dairyPlan, &hud),
            "FrontierBuildAllowed must block Tanner with 0 Dairy Farms while allowing Dairy Farm");
        cap.counts[DairyFarm] = 1;
        RequireEcon(!cap.FrontierBuildAllowed(tannerPlan, &hud),
            "FrontierBuildAllowed must still block Tanner with only 1 Dairy Farm");
        cap.counts[DairyFarm] = 2;
        RequireEcon(cap.FrontierBuildAllowed(tannerPlan, &hud),
            "FrontierBuildAllowed must unlock Tanner once >= 2 Dairy Farms exist");

        // RunFrontierEconomy at gold=450 (below old 650g peace wall!) MUST buy Leather Armor (125g / 5) to unstick 12 crossbows!
        hud.gold = 450;
        cap.RunFrontierEconomy(2500, &hud);
        RequireEcon(sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "RunFrontierEconomy must buy 125g/5 Leather Armor when 12 crossbows are stranded at 0 leather");

        // Verify food reserve stops leather buying during famine (food=15 < equipmentFood).
        sink.Bought.Clear();
        hud.total_food = 15;
        hud.resources[GoodBread] = 15;
        cap.RunFrontierEconomy(2550, &hud);
        RequireEcon(!sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "RunFrontierEconomy must not buy Leather Armor when total_food is below equipment food reserve");
    }

    private static void CheckLowGrassMajorityArchersVsOasisRichCrossbows()
    {
        // 1. Zero-oasis and low-grass maps shift to Majority Archers (zero leather dependency, Fletcher makes Bows, no Dairy+Tanner):
        var zeroOasisPoor = EconomyPolicy.EvaluateRangedComposition(0, 3, 20, 2, 0, 500);
        var lowGrassPoor = EconomyPolicy.EvaluateRangedComposition(300, 3, 20, 2, 0, 500);
        RequireEcon(zeroOasisPoor.Mode == RangedCompositionMode.MajorityArchers && zeroOasisPoor.GrassScarce &&
            zeroOasisPoor.FletcherMakesBows && !zeroOasisPoor.ScaleDairyTanner &&
            zeroOasisPoor.ArcherTargetPercent == 100 && zeroOasisPoor.CrossbowTargetPercent == 0 &&
            !zeroOasisPoor.AllowGoldRichTowerCrossbows && zeroOasisPoor.BowStockReserve >= 15,
            "zero-oasis map must shift 100% to Archers (zero leather dependency, Fletcher makes Bows, BowStockReserve>=15)");
        RequireEcon(lowGrassPoor.Mode == RangedCompositionMode.MajorityArchers && lowGrassPoor.GrassScarce &&
            lowGrassPoor.FletcherMakesBows && !lowGrassPoor.ScaleDairyTanner,
            "low-grass (300 tiles, 3 WheatFarms) must also shift to Majority Archers");

        // 2. Gold-rich low-grass map with priority towers reserves Crossbowmen ONLY for priority tower slots while keeping Majority Archers:
        var lowGrassRich = EconomyPolicy.EvaluateRangedComposition(160, 2, 24, 2, 0, 1400);
        RequireEcon(lowGrassRich.Mode == RangedCompositionMode.MajorityArchers && lowGrassRich.AllowGoldRichTowerCrossbows &&
            lowGrassRich.PriorityTowerCrossbowSlots == 8 && lowGrassRich.ArcherTargetPercent >= 75 && lowGrassRich.CrossbowTargetPercent > 0,
            "gold-rich low-grass map with 2 towers must reserve 8 priority tower crossbow slots while keeping >=75% Majority Archers");

        // 3. Oasis-rich map smoothly scales Dairy + Tanner -> Crossbowmen (Fletcher makes Crossbows):
        var oasisRich = EconomyPolicy.EvaluateRangedComposition(1200, 3, 24, 2, 0, 500);
        RequireEcon(oasisRich.Mode == RangedCompositionMode.CrossbowPrimary && !oasisRich.GrassScarce &&
            oasisRich.ScaleDairyTanner && !oasisRich.FletcherMakesBows && oasisRich.CrossbowTargetPercent == 75,
            "oasis-rich map must select CrossbowPrimary and scale Dairy+Tanner -> Crossbowmen");

        // 4. End-to-end low-grass test: preserves GoodBows, switches Fletcher to STORED_BOWS, and recruits ARCHER / ARAB_BOW with 0 leather!
        EconRecordingOrderSink sink;
        var lowCap = CreateEconomyCaptain("The Bellfounder", out sink);
        lowCap.frontierFarmland = 0; // zero oasis!
        lowCap.peaceActive = false;
        lowCap.counts[Market] = 1; lowCap.counts[Granary] = 1; lowCap.counts[Stockpile] = 2;
        lowCap.counts[Armoury] = 1; lowCap.counts[StoneBarracks] = 1; lowCap.counts[MercenaryPost] = 1;
        lowCap.counts[Fletcher] = 2; lowCap.counts[Woodcutter] = 4; lowCap.counts[Mill] = 1; lowCap.counts[Bakery] = 4;
        lowCap.workforce.Observe(Woodcutter, 0, 1, 1);
        lowCap.workforce.Observe(Bakery, 0, 1, 1);
        lowCap.timberOutput.Observe(500, 0, true);
        lowCap.timberOutput.Observe(2400, 40, true);
        lowCap.foodOutput.Observe(500, 0, true);
        lowCap.foodOutput.Observe(2400, 40, true);
        lowCap.nextTax = int.MaxValue;
        lowCap.nextVarietyBuy = int.MaxValue;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2500;
        hud.population = 60;
        hud.housing_cap = 68;
        hud.popularity = 100;
        hud.gold = 500;
        hud.total_food = 50;
        hud.peasants_available_for_troops = 16;
        hud.resources[GoodBread] = 50;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodBows] = 15;
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        hud.rationing = 2;
        hud.tax_rate = 3;

        lowCap.RunFrontierEconomy(2500, &hud);
        RequireEcon(lowCap.frontierRangedComp.Mode == RangedCompositionMode.MajorityArchers &&
            !sink.Sold.Contains(Enums.Goods.STORED_BOWS) &&
            !sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "low-grass RunFrontierEconomy must preserve GoodBows instead of selling them and skip unnecessary Leather purchases");

        // Workshop order on zero-grass map must switch Fletcher from Crossbows to STORED_BOWS!
        lowCap.ownFletchers = new HashSet<int> { 77 };
        lowCap.workshopAuditType = Fletcher;
        lowCap.workshopOpened = 2500;
        hud.in_structure = 77;
        hud.in_structure_type = Fletcher;
        hud.weapon_being_made_next = GoodCrossbows;
        lowCap.RunWorkshopOrder(2503, &hud);
        RequireEcon(sink.WeaponsSet.Contains(Enums.Goods.STORED_BOWS),
            "low-grass RunWorkshopOrder must switch Fletcher to STORED_BOWS (zero leather dependency)");

        // RecruitFrontier on zero-grass map with 15 Bows and 0 Leather (even WITH MercenaryPost=1!) recruits European ARCHER (12g)!
        lowCap.RecruitFrontier(2510, &hud);
        RequireEcon(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "low-grass RecruitFrontier with stocked Bows and 0 Leather must recruit European ARCHER even when MercenaryPost exists");

        // When Bows run out (0 Bows, 0 Crossbows, 0 Leather), recruits ARAB_BOW cleanly without stalling!
        sink.Recruited.Clear();
        hud.resources[GoodBows] = 0;
        hud.game_time = 2600;
        lowCap.nextFrontierHire = 0;
        lowCap.RecruitFrontier(2600, &hud);
        RequireEcon(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_BOW,
            "low-grass RecruitFrontier with 0 Bows and 0 Leather must recruit ARAB_BOW without stalling");

        // Gold-rich low-grass lord with priority towers unlocks 125g/5 Leather for tower Crossbowman slots!
        sink.Bought.Clear();
        lowCap.counts[SquareTower] = 2;
        hud.gold = 1400;
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        hud.game_time = 2650;
        lowCap.RunFrontierEconomy(2650, &hud);
        RequireEcon(lowCap.frontierRangedComp.AllowGoldRichTowerCrossbows &&
            sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "gold-rich low-grass lord with priority towers must unlock 125g/5 Leather purchase for tower Crossbowmen");

        // 5. End-to-end oasis-rich map: FrontierSupplyGoal scales Dairy>=3 & Tanner>=1 and switches Fletcher to STORED_CROSSBOWS!
        EconRecordingOrderSink richSink;
        var richCap = CreateEconomyCaptain("The Bellfounder", out richSink);
        richCap.frontierFarmland = 80; // 1,280 oasis tiles -> V=1 Bread in FoodMix, yet oasis-rich for Dairy+Tanner -> Crossbowmen!
        richCap.counts[Market] = 1; richCap.counts[Granary] = 1; richCap.counts[Stockpile] = 2;
        richCap.counts[Armoury] = 1; richCap.counts[StoneBarracks] = 1; richCap.counts[Fletcher] = 2;
        richCap.counts[Woodcutter] = 4; richCap.counts[WheatFarm] = 3; richCap.counts[Mill] = 1; richCap.counts[Bakery] = 4;
        richCap.workforce.Observe(Woodcutter, 0, 1, 1);
        richCap.workforce.Observe(Bakery, 0, 1, 1);
        richCap.timberOutput.Observe(500, 40, true);
        richCap.foodOutput.Observe(500, 40, true);
        hud.game_time = 2500;
        hud.resources[GoodBows] = 0;
        richCap.RefreshFrontierFoodMix(&hud);
        RequireEcon(richCap.frontierRangedComp.Mode == RangedCompositionMode.CrossbowPrimary &&
            richCap.FrontierSupplyGoal(new Plan("dairy", 12, 80), 12) >= 3 &&
            richCap.FrontierSupplyGoal(new Plan("tanner", 3, 34), 3) >= 1,
            "oasis-rich FrontierSupplyGoal must smoothly scale Dairy (>=3) + Tanner (>=1) -> Crossbowmen");

        richCap.ownFletchers = new HashSet<int> { 88 };
        richCap.workshopAuditType = Fletcher;
        richCap.workshopOpened = 2500;
        hud.in_structure = 88;
        hud.in_structure_type = Fletcher;
        hud.weapon_being_made_next = GoodBows;
        richCap.RunWorkshopOrder(2503, &hud);
        RequireEcon(richSink.WeaponsSet.Contains(Enums.Goods.STORED_CROSSBOWS),
            "oasis-rich RunWorkshopOrder must switch Fletcher to STORED_CROSSBOWS");
    }
}
