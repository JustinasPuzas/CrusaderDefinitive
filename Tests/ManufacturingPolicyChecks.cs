using System;
using Crusader.Game;

internal static class ManufacturingPolicyChecks
{
    internal static int Main(string[] args)
    {
        CheckDoubleRationsAndFear3Way();
        CheckAleLot5Pulses();
        CheckAll9ChainsLot5();
        CheckReligionReachColdStart();
        CheckZeroGcBoundary();
        Console.WriteLine("PASS: ManufacturingPolicyChecks (Fear3Way+DoubleRations, AleLot5 F1a..F5, All9ChainsLot5, ReligionReachColdStart, ZeroGc10k).");
        return 0;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("ManufacturingPolicy check failed: " + message);
    }

    private static void RequireNear(double actual, double expected, double tol, string message)
    {
        if (Math.Abs(actual - expected) > tol)
            throw new Exception("ManufacturingPolicy check failed: " + message +
                " (expected " + expected + ", got " + actual + ")");
    }

    // ---------------------------------------------------------------------------------------------
    // 1. CheckDoubleRationsAndFear3Way
    // ---------------------------------------------------------------------------------------------
    private static void CheckDoubleRationsAndFear3Way()
    {
        // Exact DE 2.8.2 Skirmish yield multipliers.
        RequireNear(EconomyPolicy.FearYieldMultiplier(FearPosture.EconomyBoom, false), 2.0, 1e-9, "-5 standard must be 200%");
        RequireNear(EconomyPolicy.FearYieldMultiplier(FearPosture.EconomyBoom, true), 1.5, 1e-9, "-5 wheat/bakery must be 150%");
        RequireNear(EconomyPolicy.FearYieldMultiplier(FearPosture.Neutral, false), 1.0, 1e-9, "0 standard must be 100%");
        RequireNear(EconomyPolicy.FearYieldMultiplier(FearPosture.Neutral, true), 1.0, 1e-9, "0 grain must be 100%");
        RequireNear(EconomyPolicy.FearYieldMultiplier(FearPosture.CombatSurge, false), 0.579, 1e-9, "+5 standard slack must be 57.9%");
        RequireNear(EconomyPolicy.FearYieldMultiplier(FearPosture.CombatSurge, true), 2.0 / 3.0, 1e-9, "+5 grain slack must be 66.7%");

        // Exact capex scaling: 40g Bad vs 20g Good * (P // 16 + 1).
        Require(EconomyPolicy.FearBuildingCount(0) == 1 && EconomyPolicy.FearBuildingCount(15) == 1 &&
            EconomyPolicy.FearBuildingCount(16) == 2 && EconomyPolicy.FearBuildingCount(100) == 7 &&
            EconomyPolicy.FearBuildingCount(200) == 13,
            "FearBuildingCount must follow (P // 16) + 1");
        Require(EconomyPolicy.FearCapex(FearPosture.EconomyBoom, 100) == 280 &&
            EconomyPolicy.FearCapex(FearPosture.Neutral, 100) == 0 &&
            EconomyPolicy.FearCapex(FearPosture.CombatSurge, 100) == 140 &&
            EconomyPolicy.FearCapex(FearPosture.EconomyBoom, 200) == 520 &&
            EconomyPolicy.FearCapex(FearPosture.CombatSurge, 200) == 260 &&
            EconomyPolicy.FearCapex(FearPosture.EconomyBoom, 100, 3, 0) == 160 &&
            EconomyPolicy.FearCapex(FearPosture.CombatSurge, 100, 0, 7) == 0,
            "FearCapex must follow 40g Bad vs 20g Good * max(0, (P//16+1) - existing)");

        // 1a. Heavy industry peace boom -> EconomyBoom (-5) beats Neutral (0) and CombatSurge (+5).
        var boomSnap = new FearEconomySnapshot
        {
            Population = 100,
            Popularity = 100,
            BaseNonTaxPop25 = 200, // Inn +8 -> at -5 still +3 -> Low Tax (+0.6g/p/mo = 60g/mo)
            Gold = 2000,
            OperatingCashReserve = 200,
            EnforceCashReserve = true,
            HorizonMonths = 15.0,
            PeaceActive = true,
            PeaceRemainingMonths = 15.0,
            GrainProdMo = 16.0,
            GrainDemandMo = 16.0,
            IronProdMo = 4.0,
            IronDemandMo = 0.0,
            WorkshopProdMo = 4.0,
            WorkshopDemandMo = 4.0
        };
        var boomDec = EconomyPolicy.SelectFearPosture3Way(boomSnap);
        // Verify exact NetCash components (unmet @BUY / surplus @SELL):
        // Neutral(0): tax(t=7: 120) + grain(0) + iron(4*23=92) + ws(0) = 212g/mo
        // Boom(-5):   tax(t=4: 60)  + grain(+8*4=32) + iron(8*23=184) + ws(+4*30=120) = 396g/mo
        // Combat(+5): tax(t=8: 140) + grain(-5.333*8=-42.667) + iron(2.316*23=53.268) + ws(-1.684*58=-97.672) = 52.929g/mo
        RequireNear(boomDec.NetCashNeutralMo, 212.0, 1e-4, "Neutral NetCashMo mismatch");
        RequireNear(boomDec.NetCashBoomMo, 396.0, 1e-4, "Boom NetCashMo mismatch");
        RequireNear(boomDec.NetCashCombatMo, 140.0 - (16.0 / 3.0) * 8.0 + (4.0 * 0.579) * 23.0 - (4.0 * (1.0 - 0.579)) * 58.0,
            1e-3, "CombatSurge NetCashMo slack+BUY valuation mismatch");
        Require(boomDec.Posture == FearPosture.EconomyBoom && !boomDec.EconomyBoomForbidden &&
            boomDec.CapexBoom == 280 && boomDec.ScoreBoom > boomDec.ScoreNeutral && boomDec.ScoreNeutral > boomDec.ScoreCombat,
            "Heavy industry peace boom must pick EconomyBoom (-5)");

        // 1b. Short horizon H=1.0m where capex (280g) > H * deltaCash (184g) -> Neutral (0).
        var shortSnap = boomSnap;
        shortSnap.HorizonMonths = 1.0;
        var shortDec = EconomyPolicy.SelectFearPosture3Way(shortSnap);
        Require(shortDec.Posture == FearPosture.Neutral,
            "Short horizon (1m) must pick Neutral (0) when Boom capex exceeds H * deltaCash");

        // 1c. Raw supply cap prevents Boom (-5) from crediting phantom workshop output.
        var rawCappedSnap = new FearEconomySnapshot
        {
            Population = 100,
            Popularity = 100,
            BaseNonTaxPop25 = 200, // +8 -> -5 drops tax from 120g/mo (t=7) to 60g/mo (t=4) (-60g/mo)
            Gold = 2000,
            HorizonMonths = 10.0,
            WorkshopProdMo = 10.0,
            HasWorkshopRawCap = true,
            WorkshopRawCapMo = 4.0,
            WorkshopRawCapFixed = true, // Fixed stock cap: -5 yields 0 extra workshop output!
            WorkshopDemandMo = 4.0
        };
        var rawCapDec = EconomyPolicy.SelectFearPosture3Way(rawCappedSnap);
        RequireNear(rawCapDec.NetCashBoomMo, 60.0, 1e-4, "Fixed raw cap must block phantom -5 workshop surplus");
        Require(rawCapDec.Posture != FearPosture.EconomyBoom,
            "Raw-capped workshops must NOT pick EconomyBoom (-5)");

        // 1d. High-pop tax economy with tiny industry -> CombatSurge (+5) beats Neutral (0) & EconomyBoom (-5).
        var taxSnap = new FearEconomySnapshot
        {
            Population = 200,
            Popularity = 100,
            BaseNonTaxPop25 = 75, // +3 -> Neutral t=4 (120g/mo), +5 -> +8 t=7 (240g/mo: +120g/mo!), capex 260g!
            Gold = 2000,
            HorizonMonths = 10.0,
            WoodProdMo = 4.0,
            WoodDemandMo = 2.0
        };
        var taxDec = EconomyPolicy.SelectFearPosture3Way(taxSnap);
        Require(taxDec.Posture == FearPosture.CombatSurge && taxDec.CapexCombat == 260 &&
            taxDec.ScoreCombat > taxDec.ScoreNeutral,
            "Large-pop low-industry tax town must pick CombatSurge (+5) when +5 tax boost outweighs slack & 20g*(P//16+1) capex");

        // 1e. Neutralize-to-0 before fights: imminent fight or <= 1.0m peace remaining forbids EconomyBoom (-5).
        var fightSnap = boomSnap;
        fightSnap.CurrentPosture = FearPosture.EconomyBoom;
        fightSnap.ExistingBadBuildings = 7;
        fightSnap.FightImminent = true;
        fightSnap.CombatSurgeBonusGold = 0.0;
        var fightNeutral = EconomyPolicy.SelectFearPosture3Way(fightSnap);
        Require(fightNeutral.EconomyBoomForbidden && fightNeutral.NeutralizeBeforeFight &&
            fightNeutral.Posture == FearPosture.Neutral,
            "FightImminent without CombatSurge justification must neutralize EconomyBoom (-5) to Neutral (0)");

        var preWarSnap = boomSnap;
        preWarSnap.CurrentPosture = FearPosture.EconomyBoom;
        preWarSnap.PeaceActive = true;
        preWarSnap.PeaceRemainingMonths = 0.75; // <= FearNeutralizeLeadMonths (1.0m)
        var preWarDec = EconomyPolicy.SelectFearPosture3Way(preWarSnap);
        Require(preWarDec.EconomyBoomForbidden && preWarDec.NeutralizeBeforeFight &&
            preWarDec.Posture == FearPosture.Neutral,
            "PeaceRemainingMonths <= 1.0m must neutralize EconomyBoom (-5) to Neutral (0) before war");

        var postPeaceSnap = boomSnap;
        postPeaceSnap.PeaceActive = false;
        postPeaceSnap.PeaceRemainingMonths = 0.0;
        postPeaceSnap.FightImminent = false;
        var postPeaceDec = EconomyPolicy.SelectFearPosture3Way(postPeaceSnap);
        Require(postPeaceDec.EconomyBoomForbidden && postPeaceDec.NeutralizeBeforeFight &&
            postPeaceDec.Posture != FearPosture.EconomyBoom,
            "PeaceActive == false must strictly forbid EconomyBoom (-5) even with FightImminent == false");

        var surgeFightSnap = fightSnap;
        surgeFightSnap.HorizonMonths = 2.0;
        surgeFightSnap.CombatSurgeBonusGold = 900.0; // Decisive combat value of +25% troop attack
        var surgeFightDec = EconomyPolicy.SelectFearPosture3Way(surgeFightSnap);
        Require(surgeFightDec.Posture == FearPosture.CombatSurge,
            "Active decisive fight with CombatSurgeBonusGold > slack+capex must select CombatSurge (+5)");

        // 1f. Popularity stability: BaseNonTaxPop25 = 0 refuses -5 (would crash popularity < 50).
        var unstableSnap = boomSnap;
        unstableSnap.BaseNonTaxPop25 = 0;
        var unstableDec = EconomyPolicy.SelectFearPosture3Way(unstableSnap);
        Require(!unstableDec.TargetMetBoom && unstableDec.TargetMetNeutral &&
            unstableDec.Posture != FearPosture.EconomyBoom,
            "EconomyBoom (-5) with BaseNonTaxPop25=0 must be rejected for unmet popularity target");

        // 1g. Discrete Double Rations (EvaluateDoubleRations):
        // P=100, base=0 (no Inns), localFood=16/mo (matches Normal), H=4m, totalFood=150, gold=1500:
        //   - Bought finished Bread (40g/5): Extra beats Double!
        var drBread = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 0, 150, 1500, 2, 16.0, 4.0, false, 80, false, false, 0, 0);
        Require(drBread.BestRation == 3 && !drBread.UseDoubleRations &&
            drBread.FoodSourceMode == ManufacturingMode.BuyFinished,
            "P=100 buying finished Bread (8g/u) must pick Extra (3) over Double (4), got rat=" + drBread.BestRation);

        //   - Flour-backed Bakeries (160g/5 -> 40 Bread = 4g/u) at H=5m -> Double (4) wins!
        var drFlour = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 0, 150, 1500, 2, 16.0, 5.0, false, 80, false, true, 8, 0);
        Require(drFlour.BestRation == 4 && drFlour.UseDoubleRations &&
            drFlour.FoodSourceMode == ManufacturingMode.BuyFlourAndBake,
            "P=100 with Flour-backed Bakeries (4g/u) at H=5m must pick Double (4), got rat=" + drFlour.BestRation);

        //   - Raw Wheat-backed Mill+Bakeries (115g/5 -> 40 Bread = 2.875g/u) -> Double (4) wins strongly!
        var drWheat = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 0, 150, 1500, 2, 16.0, 4.0, false, 80, true, true, 8, 1);
        Require(drWheat.BestRation == 4 && drWheat.UseDoubleRations && drWheat.TaxRate == 7 &&
            drWheat.FoodSourceMode == ManufacturingMode.BuyRawAndCraft && drWheat.FoodLotsToBuy == 2,
            "P=100 with Raw Wheat Mill+Bakeries (2.875g/u) must pick Double (4) via BuyRawAndCraft, got rat=" + drWheat.BestRation);

        //   - Local surplus (35/mo, base=0) -> Double (4) wins via LocalOnly!
        var drLocal = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 0, 150, 1500, 2, 35.0, 4.0, false, 80, true, true, 8, 1);
        Require(drLocal.BestRation == 4 && drLocal.UseDoubleRations &&
            drLocal.FoodSourceMode == ManufacturingMode.LocalOnly,
            "P=100 with 35/mo local food surplus and no Inns must pick Double (4) via LocalOnly");

        //   - Inn flip (base=+8 -> baseNonTaxPop25=+200): even with Wheat or 35/mo surplus, reverts to Normal (2)!
        var drInnWheat = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 200, 200, 1500, 4, 16.0, 4.0, false, 80, true, true, 8, 1);
        var drInnLocal = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 200, 200, 1500, 4, 35.0, 4.0, false, 80, true, true, 8, 1);
        Require(drInnWheat.BestRation == 2 && !drInnWheat.UseDoubleRations &&
            drInnLocal.BestRation == 2 && !drInnLocal.UseDoubleRations,
            "Once Inns supply +8 popularity, Double Rations must flip back to Normal (2)");

        //   - War / reserve floor & OperatingCashReserve block unsafe Double upgrade!
        var drWarBlocked = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 0, 90, 1500, 2, 16.0, 4.0, true, 80, true, true, 8, 1);
        var drCashBlocked = EconomyPolicy.EvaluateDoubleRations(
            100, 100, 0, 150, 350, 2, 16.0, 4.0, false, 80, true, true, 8, 1, 0, 0, 200); // 2 Wheat lots = 230g > 350-200=150g
        Require(!drWarBlocked.UseDoubleRations && !drCashBlocked.UseDoubleRations,
            "War reserve floor and OperatingCashReserve must gate off unsafe Double Rations upgrades");
    }

    // ---------------------------------------------------------------------------------------------
    // 2. CheckAleLot5Pulses (F1a..F5)
    // ---------------------------------------------------------------------------------------------
    private static void CheckAleLot5Pulses()
    {
        // F1a: Cold start from empty (stockAle=0, openInns=1), short horizon (H=6m < 8.0m, Q=3 <= 5):
        //      NEVER unbridged (A) from empty -> BuyAle (D) with 1 bridging lot!
        var f1a = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 0.5,
            HorizonMonths = 6.0,
            OpenInns = 1,
            StockAle = 0,
            StockHops = 0,
            ExistingBreweries = 0,
            ExistingHopsFarms = 0,
            MaxHopsFarms = 4,
            AvailWood = 40,
            FreeHousing = 8
        });
        Require(!f1a.LocalOnlyFeasible && f1a.NeedsBridgingAleLot &&
            f1a.Mode == AleSupplyMode.BuyAle && f1a.AleLotsToBuy == 1 && f1a.BridgingAleLots == 1 &&
            f1a.UpfrontGold == 100,
            "F1a: cold empty short horizon (Q=3) must forbid unbridged A and select BuyAle (D) with 1 lot");

        // F1a-lead: Horizon below BreweryLeadMonths (1.245m) makes BuyRawHopsAndBrew infeasible.
        var f1aLead = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 6.0,
            HorizonMonths = 1.2, // < 1.245m Brewery lead
            OpenInns = 4,
            StockAle = 0,
            MaxHopsFarms = 4,
            AvailWood = 60,
            FreeHousing = 8
        });
        Require(!f1aLead.LocalOnlyFeasible && !f1aLead.BuyRawHopsFeasible && !f1aLead.HybridFeasible &&
            f1aLead.Mode == AleSupplyMode.BuyAle,
            "F1a: H=1.2m < 1.245m Brewery lead must mark brewing modes infeasible and pick BuyAle (D)");

        // F1b: Cold start from empty (stockAle=0, openInns=1..4), long horizon H=20m (> 8.0m), fertile land available:
        //      NEVER unbridged (A) from empty -> Hybrid (C) with 1 bridging Ale lot!
        var f1bSmall = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 0.5,
            HorizonMonths = 20.0, // Q=10; ramp demand over 7.995m is 4 <= 5 (1 bridging Ale lot covers entire 8m ramp!)
            OpenInns = 1,
            StockAle = 0,
            StockHops = 0,
            MaxHopsFarms = 2,
            AvailWood = 40,
            FreeHousing = 8
        });
        Require(!f1bSmall.LocalOnlyFeasible && f1bSmall.NeedsBridgingAleLot &&
            f1bSmall.Mode == AleSupplyMode.Hybrid && f1bSmall.BridgingAleLots == 1 &&
            f1bSmall.HopsLotsToBuy == 0 && f1bSmall.TargetHopsFarms == 1 && f1bSmall.TargetBreweries == 1 &&
            f1bSmall.FullCostGold == 150 && f1bSmall.FullCostGold < f1bSmall.CostBuyRawHops &&
            f1bSmall.FullCostGold < f1bSmall.CostBuyAle,
            "F1b (1 Inn, H=20m): cold empty start must forbid A and pick Hybrid (C) with 1 bridge lot + 0 Hops lots");

        var f1bLarge = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 2.0,
            HorizonMonths = 20.0, // Q=40; 8m ramp needs 16 Ale -> 1 bridge lot (5) + 3 Hops lots (15) + 2 HopsFarms
            OpenInns = 4,
            StockAle = 0,
            StockHops = 0,
            MaxHopsFarms = 4,
            AvailWood = 100,
            FreeHousing = 16
        });
        Require(!f1bLarge.LocalOnlyFeasible && f1bLarge.Mode == AleSupplyMode.Hybrid &&
            f1bLarge.BridgingAleLots == 1 && f1bLarge.HopsLotsToBuy >= 3 && f1bLarge.TargetHopsFarms >= 2 &&
            f1bLarge.FullCostGold < f1bLarge.CostBuyRawHops && f1bLarge.FullCostGold < f1bLarge.CostBuyAle,
            "F1b (4 Inns, H=20m): cold empty start must pick Hybrid (C) with bridge + ramp Hops lots + local farms");

        // F1b-ramp boundary: H = 7.95m (< 7.995m FirstLocalAleMonths) yields 0 local Ale from new Hops Farms -> Hybrid infeasible!
        var f1bPreRamp = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 2.0,
            HorizonMonths = 7.95,
            OpenInns = 4,
            StockAle = 0,
            MaxHopsFarms = 4,
            AvailWood = 100,
            FreeHousing = 16
        });
        Require(!f1bPreRamp.LocalOnlyFeasible && !f1bPreRamp.HybridFeasible &&
            f1bPreRamp.Mode == AleSupplyMode.BuyRawHopsAndBrew,
            "F1b: H=7.95m < 7.995m (6.75m Hops + 1.245m Brewery) must produce 0 local Ale and reject Hybrid/LocalOnly");

        // F2: Arid map (maxHopsFarms=0) -> LocalOnly & Hybrid infeasible; flips BuyAle (D) -> BuyRawHopsAndBrew (B).
        var f2Short = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.0,
            HorizonMonths = 5.0, // Q=5 -> 1 Ale lot (100g) beats Brewery+bridge
            OpenInns = 2,
            StockAle = 0,
            MaxHopsFarms = 0,
            AvailWood = 0,
            FreeHousing = 8
        });
        var f2TwoBrewTooPricey = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.5,
            HorizonMonths = 10.0, // Q=15 in 8.755m brew window needs 2 Breweries (20w=80g) -> 330g > 300g -> BuyAle!
            OpenInns = 3,
            StockAle = 0,
            MaxHopsFarms = 0,
            AvailWood = 0,
            FreeHousing = 8
        });
        var f2Long = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.0,
            HorizonMonths = 15.0, // Q=15 in 13.755m brew window fits 1 Brewery (10w=40g) -> 100+150+40=290g < 300g!
            OpenInns = 2,
            StockAle = 0,
            MaxHopsFarms = 0,
            AvailWood = 0,
            FreeHousing = 8
        });
        Require(!f2Short.LocalOnlyFeasible && !f2Short.HybridFeasible && f2Short.Mode == AleSupplyMode.BuyAle &&
            f2TwoBrewTooPricey.Mode == AleSupplyMode.BuyAle && f2TwoBrewTooPricey.CostBuyRawHops == 330 &&
            !f2Long.LocalOnlyFeasible && !f2Long.HybridFeasible && f2Long.Mode == AleSupplyMode.BuyRawHopsAndBrew &&
            f2Long.BridgingAleLots == 1 && f2Long.HopsLotsToBuy == 2 && f2Long.TargetBreweries == 1 &&
            f2Long.FullCostGold == 290 && f2Long.FullCostGold < f2Long.CostBuyAle,
            "F2: arid map must forbid A/C, stay BuyAle when 2 Breweries exceed BuyAle, and flip to BuyRawHops+Brew (B) at 290g < 300g");

        // F3: Discrete lot-5 pulse steps, bridging elimination when stockAle covers 1.245m lead, and stock monotonicity.
        var f3Q5 = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput { DemandAleMo = 1.0, HorizonMonths = 5.0, OpenInns = 1, StockAle = 0, MaxHopsFarms = 0 });
        var f3Q6 = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput { DemandAleMo = 1.0, HorizonMonths = 6.0, OpenInns = 1, StockAle = 0, MaxHopsFarms = 0 });
        var f3Q10 = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput { DemandAleMo = 1.0, HorizonMonths = 10.0, OpenInns = 1, StockAle = 0, MaxHopsFarms = 0 });
        var f3Q11 = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput { DemandAleMo = 1.0, HorizonMonths = 11.0, OpenInns = 1, StockAle = 0, MaxHopsFarms = 0 });
        Require(f3Q5.CostBuyAle == 100 && f3Q6.CostBuyAle == 160 && f3Q10.CostBuyAle == 200 && f3Q11.CostBuyAle == 260,
            "F3: discrete lot-5 Ale pulse jumps must fire at Q=5->6 and Q=10->11");

        // Bridging Ale lot disappears as soon as stockAle >= ceil(demandMo * 1.245m)!
        var f3NoStock = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.0, HorizonMonths = 15.0, OpenInns = 2, StockAle = 0, MaxHopsFarms = 0, AvailWood = 20, FreeHousing = 8
        });
        var f3BridgedStock = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.0, HorizonMonths = 15.0, OpenInns = 2, StockAle = 2, MaxHopsFarms = 0, AvailWood = 20, FreeHousing = 8
        });
        Require(f3NoStock.Mode == AleSupplyMode.BuyRawHopsAndBrew && f3NoStock.BridgingAleLots == 1 &&
            f3BridgedStock.Mode == AleSupplyMode.BuyRawHopsAndBrew && f3BridgedStock.BridgingAleLots == 0 &&
            f3BridgedStock.FullCostGold < f3NoStock.FullCostGold,
            "F3: stockAle=2 (>= ceil(1.0*1.245)=2) must eliminate the bridging Ale lot");

        // Monotonicity sweep across AvailWood = 0..40 and StockHops = 0..20.
        int prevWoodCost = int.MaxValue;
        for (int aw = 0; aw <= 40; aw++)
        {
            var r = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
            {
                DemandAleMo = 1.5, HorizonMonths = 15.0, OpenInns = 3, StockAle = 0,
                MaxHopsFarms = 2, AvailWood = aw, FreeHousing = 8
            });
            Require(r.FullCostGold <= prevWoodCost, "F3: Ale FullCostGold must be non-increasing in AvailWood at aw=" + aw);
            prevWoodCost = r.FullCostGold;
        }
        int prevHopsCost = int.MaxValue;
        for (int sh = 0; sh <= 20; sh++)
        {
            var r = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
            {
                DemandAleMo = 1.5, HorizonMonths = 15.0, OpenInns = 3, StockAle = 2, StockHops = sh,
                MaxHopsFarms = 2, AvailWood = 40, FreeHousing = 8
            });
            Require(r.FullCostGold <= prevHopsCost, "F3: Ale FullCostGold must be non-increasing in StockHops at sh=" + sh);
            prevHopsCost = r.FullCostGold;
        }

        // F4: Steady-state ramped local chain with buffered stockAle -> LocalOnly (A) at 0 cost!
        var f4 = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.5,
            HorizonMonths = 15.0,
            OpenInns = 3,
            StockAle = 4,
            StockHops = 2,
            ExistingBreweries = 2,
            ExistingHopsFarms = 2,
            ExistingHopsRamped = true,
            MaxHopsFarms = 2,
            AvailWood = 20,
            FreeHousing = 8
        });
        Require(f4.Mode == AleSupplyMode.LocalOnly && f4.LocalOnlyFeasible &&
            f4.BridgingAleLots == 0 && f4.AleLotsToBuy == 0 && f4.HopsLotsToBuy == 0 && f4.FullCostGold == 0,
            "F4: steady-state ramped local chain with stockAle=4 must pick LocalOnly (A) at 0g cost");

        // F5: Exact tie-break ordering A > D > B > C, plus Fear scaling & cash reserve guard.
        //   Tie A == D (stockAle covers totalDemand -> both 0g) -> A wins!
        var tieAD = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.0, HorizonMonths = 5.0, OpenInns = 2, StockAle = 5,
            ExistingBreweries = 1, ExistingHopsFarms = 1, ExistingHopsRamped = true, MaxHopsFarms = 1
        });
        Require(tieAD.CostLocalOnly == tieAD.CostBuyAle && tieAD.Mode == AleSupplyMode.LocalOnly,
            "F5 tie-break: A == D must select LocalOnly (A)");

        //   Tie D == B (LocalOnly & Hybrid infeasible; Q=10, stockAle=0, availWood=10 (20g wood), HopsBuyLot=80 -> B=100+80+20=200 == D=200) -> D wins!
        var tieDB = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.0, HorizonMonths = 10.0, OpenInns = 2, StockAle = 0,
            MaxHopsFarms = 0, AvailWood = 10, FreeHousing = 8, HopsBuyLot = 80, AleBuyLot = 100
        });
        Require(!tieDB.LocalOnlyFeasible && tieDB.CostBuyAle == 200 && tieDB.CostBuyRawHops == 200 &&
            tieDB.Mode == AleSupplyMode.BuyAle,
            "F5 tie-break: D == B must select BuyAle (D), got " + tieDB.Mode);

        //   Tie B == C (LocalOnly infeasible, D=200; Q=10, stockAle=0, availWood=25, HopsBuyLot=30 ->
        //     B = 100 bridge + 30 hops + 20 brewWood = 150; C = 100 bridge + 0 hops + 50 (farm+brew wood) = 150) -> B wins!
        var tieBC = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 0.5, HorizonMonths = 20.0, OpenInns = 1, StockAle = 0,
            MaxHopsFarms = 1, AvailWood = 25, FreeHousing = 8, HopsBuyLot = 30, AleBuyLot = 100
        });
        Require(!tieBC.LocalOnlyFeasible && tieBC.CostBuyRawHops == 150 && tieBC.CostHybrid == 150 &&
            tieBC.CostBuyAle == 200 && tieBC.Mode == AleSupplyMode.BuyRawHopsAndBrew,
            "F5 tie-break: B == C must select BuyRawHopsAndBrew (B), got " + tieBC.Mode);

        //   Fear -5 (2.0x) halves Brewery requirement compared to Neutral (1.0x).
        var fearNeutral = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 2.0, HorizonMonths = 12.0, OpenInns = 4, StockAle = 3,
            MaxHopsFarms = 0, AvailWood = 40, FreeHousing = 8, Fear = FearPosture.Neutral
        });
        var fearBoom = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 2.0, HorizonMonths = 12.0, OpenInns = 4, StockAle = 3,
            MaxHopsFarms = 0, AvailWood = 40, FreeHousing = 8, Fear = FearPosture.EconomyBoom
        });
        Require(fearBoom.TargetBreweries < fearNeutral.TargetBreweries,
            "F5: Fear EconomyBoom (-5) 200% workshop yield must require fewer Breweries than Neutral");
    }

    // ---------------------------------------------------------------------------------------------
    // 3. CheckAll9ChainsLot5 (All 9 manufacturing chains + Bread arid ladder + Leather + Hybrid Top-Up)
    // ---------------------------------------------------------------------------------------------
    private static void CheckAll9ChainsLot5()
    {
        // Verify all 9 chain specs match verified DE 2.8.2 constants.
        for (int i = 0; i < 9; i++)
        {
            var spec = EconomyPolicy.GetManufacturingChainSpec((ManufacturingChain)i);
            Require(spec.FinishedBuyLot5 > 0 && spec.WorkshopWoodCost > 0, "Chain " + i + " spec missing");
            if (spec.Chain == ManufacturingChain.Leather)
                Require(!spec.BuyRawFeasible && spec.RawBuyLot5 == 0, "Leather BuyRaw must be infeasible");
            else
                Require(spec.BuyRawFeasible && spec.RawBuyLot5 > 0, "Chain " + spec.Chain + " BuyRaw must be feasible");
        }

        // Chain 1: BREAD — Arid ladder BF(<=20) -> BuyFlour(30..40) -> BuyWheat(>=80) + Fertile LocalOnly & Hybrid!
        var breadQ20 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 20, HorizonMonths = 20.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var breadQ30 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 30, HorizonMonths = 20.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var breadQ40 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 40, HorizonMonths = 20.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var breadQ80 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 80, HorizonMonths = 20.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        Require(breadQ20.Mode == ManufacturingMode.BuyFinished && breadQ20.FullCostGold == 160,
            "Bread arid Q=20 must select BuyFinished (160g), got " + breadQ20.Mode + " " + breadQ20.FullCostGold);
        Require(breadQ30.Mode == ManufacturingMode.BuyFlourAndBake && breadQ30.TargetMills == 0 && breadQ30.IntermediateLotsToBuy == 1,
            "Bread arid Q=30 must select BuyFlourAndBake (no Mill), got " + breadQ30.Mode);
        Require(breadQ40.Mode == ManufacturingMode.BuyFlourAndBake && breadQ40.TargetMills == 0 && breadQ40.FullCostGold == 200,
            "Bread arid Q=40 must select BuyFlourAndBake (200g < 235g Wheat), got " + breadQ40.Mode);
        Require(breadQ80.Mode == ManufacturingMode.BuyRawAndCraft && breadQ80.TargetMills == 1 && breadQ80.RawLotsToBuy == 2 &&
            breadQ80.FullCostGold == 390 && breadQ80.FullCostGold < breadQ80.CostBuyFlour,
            "Bread arid Q=80 must select BuyRawAndCraft (BuyWheat 390g < BuyFlour 400g), got " + breadQ80.Mode);

        var breadLocal = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 80, HorizonMonths = 15.0,
            ExistingRawProducers = 2, ExistingRawProducersRamped = true, MaxRawProducers = 2,
            ExistingMills = 1, ExistingWorkshops = 3, AvailWood = 20, FreeHousing = 8
        });
        var breadHybrid = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 160, HorizonMonths = 15.0,
            ExistingRawProducers = 1, ExistingRawProducersRamped = true, MaxRawProducers = 1,
            ExistingMills = 1, ExistingWorkshops = 5, AvailWood = 20, FreeHousing = 8
        });
        Require(breadLocal.Mode == ManufacturingMode.LocalOnly && breadLocal.RawLotsToBuy == 0 &&
            breadHybrid.Mode == ManufacturingMode.Hybrid && breadHybrid.RawLotsToBuy > 0 &&
            breadHybrid.FullCostGold < breadHybrid.CostBuyRaw,
            "Bread fertile must pick LocalOnly; partial fertile high demand must pick Hybrid");

        // Chain 2: CROSSBOW (290g/5 vs Fletcher 20w+100g + Wood 20g/5)
        var xbowQ5 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Crossbow, DemandUnits = 5, HorizonMonths = 10.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var xbowUrgent = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Crossbow, DemandUnits = 5, HorizonMonths = 0.2,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var xbowLocal = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Crossbow, DemandUnits = 10, HorizonMonths = 10.0,
            ExistingRawProducers = 2, ExistingRawProducersRamped = true, MaxRawProducers = 2, AvailWood = 20, FreeHousing = 8
        });
        Require(xbowQ5.Mode == ManufacturingMode.BuyRawAndCraft && xbowQ5.FullCostGold == 200 &&
            xbowUrgent.Mode == ManufacturingMode.BuyFinished &&
            xbowLocal.Mode == ManufacturingMode.LocalOnly,
            "Crossbow must craft at Q=5 (200<290), BuyFinished when H too short, and LocalOnly with Woodcutters");

        // Chain 3: BOW (155g/5 vs Fletcher 20w+100g + Wood 20g/5 -> BF at Q=5, BuyRaw at Q=10)
        var bowQ5 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bow, DemandUnits = 5, HorizonMonths = 10.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var bowQ10 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bow, DemandUnits = 10, HorizonMonths = 10.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        Require(bowQ5.Mode == ManufacturingMode.BuyFinished && bowQ5.FullCostGold == 155 &&
            bowQ10.Mode == ManufacturingMode.BuyRawAndCraft && bowQ10.FullCostGold == 220,
            "Bow must pick BuyFinished at Q=5 (155<200) and BuyRawAndCraft at Q=10 (220<310)");

        // Chain 4: PIKE (180g/5 vs Poleturner 10w+100g + Wood 20g/5; single GoodWood pool w/ hovel)
        var pikeQ5NoHouse = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Pike, DemandUnits = 5, HorizonMonths = 10.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 0
        });
        var pikeQ10NoHouse = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Pike, DemandUnits = 10, HorizonMonths = 12.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 0
        });
        Require(pikeQ5NoHouse.Mode == ManufacturingMode.BuyFinished &&
            pikeQ10NoHouse.Mode == ManufacturingMode.BuyRawAndCraft && pikeQ10NoHouse.FullCostGold < pikeQ10NoHouse.CostBuyFinished,
            "Pike (0 free housing) must pick BuyFinished at Q=5 and BuyRawAndCraft at Q=10");

        // Chain 5: SPEAR (100g/5 vs Poleturner 10w+100g + Wood 20g/5 -> BF at Q=5, BuyRaw at Q=10)
        var spearQ5 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Spear, DemandUnits = 5, HorizonMonths = 10.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var spearQ10 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Spear, DemandUnits = 10, HorizonMonths = 12.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        Require(spearQ5.Mode == ManufacturingMode.BuyFinished && spearQ5.FullCostGold == 100 &&
            spearQ10.Mode == ManufacturingMode.BuyRawAndCraft && spearQ10.FullCostGold == 180,
            "Spear must pick BuyFinished at Q=5 (100<160) and BuyRawAndCraft at Q=10 (180<200)");

        // Chain 6: METAL ARMOUR (290g/5 vs Armourer 20w+100g + Iron 225g/5 -> BF at Q=10, BuyRaw at Q=15)
        var metalQ10 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.MetalArmour, DemandUnits = 10, HorizonMonths = 15.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var metalQ15 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.MetalArmour, DemandUnits = 15, HorizonMonths = 20.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var metalHybrid = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.MetalArmour, DemandUnits = 30, HorizonMonths = 15.0,
            ExistingRawProducers = 1, ExistingRawProducersRamped = true, MaxRawProducers = 1,
            ExistingWorkshops = 2, AvailWood = 20, FreeHousing = 8
        });
        Require(metalQ10.Mode == ManufacturingMode.BuyFinished && metalQ10.FullCostGold == 580 && metalQ10.CostBuyRaw == 630 &&
            metalQ15.Mode == ManufacturingMode.BuyRawAndCraft && metalQ15.FullCostGold == 855 && metalQ15.CostBuyFinished == 870 &&
            metalHybrid.Mode == ManufacturingMode.Hybrid && metalHybrid.RawLotsToBuy > 0 && metalHybrid.FullCostGold < metalHybrid.CostBuyRaw,
            "MetalArmour must pick BF at Q=10 (580<630), BuyRaw at Q=15 (855<870), and Hybrid with 1 Iron Mine at Q=30");

        // Chain 7: MACE & Chain 8: SWORD (290g/5 vs Blacksmith 20w+200g + Iron 225g/5 -> BF at Q=20, BuyRaw at Q=25)
        var maceQ20 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Mace, DemandUnits = 20, HorizonMonths = 25.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var maceQ25 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Mace, DemandUnits = 25, HorizonMonths = 30.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var swordQ20 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Sword, DemandUnits = 20, HorizonMonths = 25.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var swordQ25 = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Sword, DemandUnits = 25, HorizonMonths = 30.0,
            MaxRawProducers = 0, AvailWood = 0, FreeHousing = 8
        });
        var swordLocal = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Sword, DemandUnits = 15, HorizonMonths = 15.0,
            ExistingRawProducers = 2, ExistingRawProducersRamped = true, MaxRawProducers = 2,
            AvailWood = 30, FreeHousing = 8
        });
        Require(maceQ20.Mode == ManufacturingMode.BuyFinished && maceQ20.FullCostGold == 1160 && maceQ20.CostBuyRaw == 1180 &&
            maceQ25.Mode == ManufacturingMode.BuyRawAndCraft && maceQ25.FullCostGold == 1405 && maceQ25.CostBuyFinished == 1450 &&
            swordQ20.Mode == ManufacturingMode.BuyFinished && swordQ25.Mode == ManufacturingMode.BuyRawAndCraft &&
            swordLocal.Mode == ManufacturingMode.LocalOnly,
            "Mace & Sword must pick BF at Q=20 (1160<1180), BuyRaw at Q=25 (1405<1450), and LocalOnly with Iron Mines");

        // Chain 9: LEATHER — BuyRaw strictly infeasible -> Hybrid = Local (Dairy+Tanner) + BuyFinished!
        var leatherArid = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Leather, DemandUnits = 15, HorizonMonths = 15.0,
            MaxRawProducers = 0, AvailWood = 30, FreeHousing = 8
        });
        var leatherHybrid = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Leather, DemandUnits = 25, HorizonMonths = 15.0,
            MaxRawProducers = 2, AvailWood = 40, FreeHousing = 8
        });
        var leatherLocal = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Leather, DemandUnits = 15, HorizonMonths = 15.0,
            ExistingRawProducers = 3, ExistingRawProducersRamped = true, MaxRawProducers = 3,
            ExistingWorkshops = 1, AvailWood = 30, FreeHousing = 8
        });
        Require(!leatherArid.BuyRawFeasible && leatherArid.CostBuyRaw == int.MaxValue &&
            leatherArid.Mode == ManufacturingMode.BuyFinished && leatherArid.FullCostGold == 375,
            "Leather on arid map must forbid BuyRaw and pick BuyFinished (375g for Q=15)");
        Require(!leatherHybrid.BuyRawFeasible && leatherHybrid.CostBuyRaw == int.MaxValue &&
            leatherHybrid.Mode == ManufacturingMode.Hybrid && leatherHybrid.HybridUsesBuyFinished &&
            leatherHybrid.RawLotsToBuy == 0 && leatherHybrid.FinishedLotsToBuy > 0 &&
            leatherHybrid.TargetRawProducers >= 2 * leatherHybrid.TargetWorkshops &&
            leatherHybrid.FullCostGold < leatherHybrid.CostBuyFinished,
            "Leather partial oasis must pick Hybrid = Local Dairy+Tanner + BuyFinished Leather lots");
        Require(!leatherLocal.BuyRawFeasible && leatherLocal.Mode == ManufacturingMode.LocalOnly &&
            leatherLocal.FinishedLotsToBuy == 0,
            "Leather oasis-rich running chain must pick LocalOnly");

        // Hybrid deficit top-up trigger: stock < ceil(activeWS * inCyc + def * 0.75) guarded by OperatingCashReserve.
        var topUpExactBelow = EconomyPolicy.ComputeHybridDeficitTopUpLot5(4, 2, 1.0, 4.0, 75, 500, 200); // ceil(2 + 3) = 5
        var topUpExactAt = EconomyPolicy.ComputeHybridDeficitTopUpLot5(5, 2, 1.0, 4.0, 75, 500, 200);
        var topUpFractional = EconomyPolicy.ComputeHybridDeficitTopUpLot5(2, 1, 1.0, 1.5, 75, 500, 200); // ceil(1 + 1.125) = 3
        var topUpFractionalAt = EconomyPolicy.ComputeHybridDeficitTopUpLot5(3, 1, 1.0, 1.5, 75, 500, 200);
        var topUpMultiLot = EconomyPolicy.ComputeHybridDeficitTopUpLot5(0, 3, 1.0, 6.0, 75, 500, 200); // ceil(3 + 4.5) = 8 -> 2 lots
        var topUpReserveBlock = EconomyPolicy.ComputeHybridDeficitTopUpLot5(0, 2, 1.0, 4.0, 75, 274, 200); // 274-75=199 < 200
        var topUpReserveExact = EconomyPolicy.ComputeHybridDeficitTopUpLot5(0, 2, 1.0, 4.0, 75, 275, 200); // 275-75=200 >= 200
        var topUpZeroDef = EconomyPolicy.ComputeHybridDeficitTopUpLot5(0, 2, 1.0, 0.0, 75, 500, 200);

        Require(topUpExactBelow.TriggerThreshold == 5 && topUpExactBelow.ShouldBuy && topUpExactBelow.LotsToBuy == 1 &&
            !topUpExactAt.ShouldBuy && !topUpExactAt.BelowTrigger,
            "Hybrid top-up must fire at stock=4 < 5 and hold at stock=5 == 5");
        Require(topUpFractional.TriggerThreshold == 3 && topUpFractional.ShouldBuy && !topUpFractionalAt.ShouldBuy,
            "Hybrid top-up must use ceiling on fractional activeWS*inCyc + def*0.75 (2.125 -> 3)");
        Require(topUpMultiLot.TriggerThreshold == 8 && topUpMultiLot.NeededLots == 2 && topUpMultiLot.LotsToBuy == 2 &&
            topUpMultiLot.TotalCostGold == 150 && topUpMultiLot.PostBuyGold == 350,
            "Hybrid top-up must size multi-lot shortfalls (shortfall=8 -> 2 lots)");
        Require(!topUpReserveBlock.ShouldBuy && topUpReserveBlock.BlockedByCashReserve &&
            topUpReserveExact.ShouldBuy && topUpReserveExact.LotsToBuy == 1 && topUpReserveExact.PostBuyGold == 200,
            "Hybrid top-up must strictly enforce OperatingCashReserve (274 blocked, 275 allowed)");
        Require(!topUpZeroDef.ShouldBuy, "Zero deficit must not trigger hybrid top-up");

        // Monotonicity sweeps across AvailWood (single GoodWood pool), StockRaw (Iron/Wheat), and StockIntermediate (Flour).
        int prevPike = int.MaxValue;
        for (int aw = 0; aw <= 40; aw++)
        {
            var r = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
            {
                Chain = ManufacturingChain.Pike, DemandUnits = 10, HorizonMonths = 12.0,
                MaxRawProducers = 0, AvailWood = aw, FreeHousing = 0
            });
            Require(r.FullCostGold <= prevPike, "Pike FullCostGold must be non-increasing in AvailWood at aw=" + aw);
            prevPike = r.FullCostGold;
        }
        int prevMetal = int.MaxValue;
        for (int ir = 0; ir <= 20; ir++)
        {
            var r = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
            {
                Chain = ManufacturingChain.MetalArmour, DemandUnits = 15, HorizonMonths = 20.0,
                MaxRawProducers = 1, AvailWood = 20, StockRaw = ir, FreeHousing = 8
            });
            Require(r.FullCostGold <= prevMetal, "MetalArmour FullCostGold must be non-increasing in StockRaw at ir=" + ir);
            prevMetal = r.FullCostGold;
        }
        int prevBreadFlour = int.MaxValue;
        for (int fl = 0; fl <= 12; fl++)
        {
            var r = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
            {
                Chain = ManufacturingChain.Bread, DemandUnits = 80, HorizonMonths = 20.0,
                ExistingRawProducers = 1, ExistingRawProducersRamped = true, MaxRawProducers = 2,
                AvailWood = 20, StockRaw = 2, StockIntermediate = fl, FreeHousing = 8
            });
            Require(r.FullCostGold <= prevBreadFlour, "Bread FullCostGold must be non-increasing in StockIntermediate at fl=" + fl);
            prevBreadFlour = r.FullCostGold;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // 4. CheckReligionReachColdStart
    // ---------------------------------------------------------------------------------------------
    private static void CheckReligionReachColdStart()
    {
        // Manhattan <= 40 reach helper and ceil(0.25 * P) blessing threshold.
        Require(EconomyPolicy.IsWithinReligionReach(100, 100, 120, 120) &&
            !EconomyPolicy.IsWithinReligionReach(100, 100, 121, 120) &&
            EconomyPolicy.IsWithinReligionReach(100, 100, 60, 100) &&
            !EconomyPolicy.IsWithinReligionReach(100, 100, 59, 100),
            "Religion reach must enforce Manhattan distance <= 40");
        Require(EconomyPolicy.ReligionMinReachableForBlessing(100) == 25 &&
            EconomyPolicy.ReligionMinReachableForBlessing(101) == 26 &&
            EconomyPolicy.ReligionBlessingBonus(100, 24) == 0 &&
            EconomyPolicy.ReligionBlessingBonus(100, 25) == 2 &&
            EconomyPolicy.ReligionBlessingBonus(100, 50) == 4 &&
            EconomyPolicy.ReligionBlessingBonus(100, 75) == 6 &&
            EconomyPolicy.ReligionBlessingBonus(100, 100) == 8,
            "Religion blessing tiers must step at 25%/50%/75%/100% -> +2/+4/+6/+8");

        // 4a. Unknown R < 0 credits permanent base ONLY:
        //     - Rejects Chapel everywhere
        //     - Church (+1) at P >= 150 on +11
        //     - Cathedral (+2) at P >= 200 on +10 / +4 / +0
        var unkChapelTest = EconomyPolicy.EvaluateReligionColdStart(100, 100, 0, -1, 30.0, 2000);
        var unkChurchLowPop = EconomyPolicy.EvaluateReligionColdStart(149, 100, 11, -1, 30.0, 2000);
        var unkChurchOk = EconomyPolicy.EvaluateReligionColdStart(150, 100, 11, -1, 25.0, 2000);
        var unkChurchBeatsCath = EconomyPolicy.EvaluateReligionColdStart(200, 100, 11, -1, 30.0, 2000);
        Require(unkChapelTest.Tier == ReligionTier.None && unkChapelTest.ReachUnknown && !unkChapelTest.BlessingCredited,
            "Unknown R<0 must reject Chapel and not credit blessings");
        Require(unkChurchLowPop.Tier == ReligionTier.None,
            "Unknown R<0 Church on +11 must require P >= 150");
        Require(unkChurchOk.Tier == ReligionTier.Church && unkChurchOk.ShouldBuild &&
            unkChurchOk.PermanentBaseBonus == 1 && unkChurchOk.SteadyBlessingBonus == 0 && !unkChurchOk.BlessingCredited,
            "Unknown R<0 at P=150 on +11 must pick Church (+1 permanent base only)");
        Require(unkChurchBeatsCath.Tier == ReligionTier.Church,
            "Unknown R<0 at P=200 on +11 must still pick Church over Cathedral (same t=8 bracket, half capex)");

        var unkCath10Low = EconomyPolicy.EvaluateReligionColdStart(199, 100, 10, -1, 35.0, 2000);
        var unkCath10Ok = EconomyPolicy.EvaluateReligionColdStart(200, 100, 10, -1, 30.0, 2000);
        var unkCath4Ok = EconomyPolicy.EvaluateReligionColdStart(200, 100, 4, -1, 30.0, 2000);
        var unkCath0Ok = EconomyPolicy.EvaluateReligionColdStart(200, 100, 0, -1, 15.0, 2000);
        Require(unkCath10Low.Tier == ReligionTier.None,
            "Unknown R<0 Cathedral on +10 must require P >= 200");
        Require(unkCath10Ok.Tier == ReligionTier.Cathedral && unkCath10Ok.PermanentBaseBonus == 2 && !unkCath10Ok.BlessingCredited &&
            unkCath4Ok.Tier == ReligionTier.Cathedral && unkCath0Ok.Tier == ReligionTier.Cathedral,
            "Unknown R<0 at P>=200 on +10/+4/+0 must pick Cathedral (+2 permanent base only)");

        // 4b. Measured R < ceil(0.25 * P) OR Manhattan > 40 must NOT credit blessings.
        var lowReach = EconomyPolicy.EvaluateReligionColdStart(100, 100, 4, 24, 20.0, 2000, 200, 6.0, 20);
        var lowReach101 = EconomyPolicy.EvaluateReligionColdStart(101, 100, 4, 25, 20.0, 2000, 200, 6.0, 20);
        var tooFar = EconomyPolicy.EvaluateReligionColdStart(100, 100, 4, 80, 20.0, 2000, 200, 6.0, 41);
        Require(!lowReach.BlessingCredited && lowReach.Tier == ReligionTier.None &&
            !lowReach101.BlessingCredited && lowReach101.Tier == ReligionTier.None &&
            !tooFar.BlessingCredited && tooFar.EffectiveReachable == 0 && tooFar.Tier == ReligionTier.None,
            "Measured R < ceil(0.25*P) or Manhattan > 40 must not credit blessing tiers and must reject Chapel");

        // 4c. Measured R >= ceil(0.25 * P) within Manhattan <= 40 + cold horizon gate H >= 11m & cumTax >= capex + w*H.
        var shortHorizon = EconomyPolicy.EvaluateReligionColdStart(100, 100, 4, 50, 10.9, 2000, 200, 6.0, 40);
        var exactHorizon = EconomyPolicy.EvaluateReligionColdStart(100, 100, 4, 50, 11.0, 2000, 200, 6.0, 40);
        var highWageReject = EconomyPolicy.EvaluateReligionColdStart(100, 100, 4, 50, 11.0, 2000, 200, 25.0, 40);
        var lowCashReject = EconomyPolicy.EvaluateReligionColdStart(100, 100, 4, 50, 15.0, 449, 200, 6.0, 40);
        Require(shortHorizon.Tier == ReligionTier.None &&
            exactHorizon.Tier == ReligionTier.Chapel && exactHorizon.ShouldBuild && exactHorizon.BlessingCredited &&
            exactHorizon.SteadyBlessingBonus == 4 && exactHorizon.CumulativeTaxGainGold >= exactHorizon.TotalCostGold &&
            highWageReject.Tier == ReligionTier.None &&
            lowCashReject.Tier == ReligionTier.None,
            "Reach-gated Religion must require H >= 11m, cumTax(H) >= capex + w*H, and OperatingCashReserve + capex");

        // 4d. Church beats Chapel when +1 permanent base combines with +2 blessing to cross t=7->t=8 (base=+9, R=25).
        var churchSynergy = EconomyPolicy.EvaluateReligionColdStart(150, 100, 9, 40, 30.0, 2000, 200, 6.0, 30);
        Require(churchSynergy.Tier == ReligionTier.Church && churchSynergy.BlessingCredited &&
            churchSynergy.PermanentBaseBonus == 1 && churchSynergy.SteadyBlessingBonus == 2,
            "On base=+9 with 25% reach, Church (+1 base + +2 blessing = +12 -> t=8) must beat Chapel (+11 -> t=7)");
    }

    // ---------------------------------------------------------------------------------------------
    // 5. CheckZeroGcBoundary (10,000-call strict zero-allocation boundary)
    // ---------------------------------------------------------------------------------------------
    private static void CheckZeroGcBoundary()
    {
        Require(EconomyPolicy.DefaultOperatingCashReserve == 200, "OperatingCashReserve mirror must equal 200");

        // Warm up JIT for every public entrypoint before sampling GC counters and managed heap bytes.
        var warmFear = new FearEconomySnapshot
        {
            Population = 100, Popularity = 100, BaseNonTaxPop25 = 200, Gold = 2000,
            HorizonMonths = 12.0, GrainProdMo = 16.0, GrainDemandMo = 16.0, IronProdMo = 3.0, WorkshopProdMo = 4.0, WorkshopDemandMo = 4.0
        };
        var wf = EconomyPolicy.SelectFearPosture3Way(warmFear);
        var wr = EconomyPolicy.EvaluateReligionColdStart(150, 100, 11, 50, 20.0, 2000, 200, 6.0, 30);
        var wa = EconomyPolicy.SelectAleModeLot5(new AlePolicyInput
        {
            DemandAleMo = 1.5, HorizonMonths = 15.0, OpenInns = 3, StockAle = 0, MaxHopsFarms = 2, AvailWood = 40, FreeHousing = 8
        });
        var wm = EconomyPolicy.SelectManufacturingModeLot5(new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread, DemandUnits = 40, HorizonMonths = 20.0, MaxRawProducers = 1, AvailWood = 20, FreeHousing = 8
        });
        var wt = EconomyPolicy.ComputeHybridDeficitTopUpLot5(3, 2, 1.0, 4.0, 75, 500, 200);
        var wd = EconomyPolicy.EvaluateDoubleRations(100, 100, 0, 150, 1500, 2, 16.0, 4.0, false, 80, true, true, 8, 1);
        Require(wf.RequiredBuildings == 7 && wr.ShouldBuild && wa.Feasible && wm.Feasible && wt.ShouldBuy && wd.UseDoubleRations,
            "Zero-GC warmup sanity failed");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int gen0Before = GC.CollectionCount(0);
        long memBefore = GC.GetTotalMemory(false);

        long checksum = 0;
        for (int i = 0; i < 10000; i++)
        {
            var fs = warmFear;
            fs.Population = 80 + (i & 127);
            fs.FightImminent = (i & 7) == 0;
            fs.WorkshopProdMo = 2.0 + (i & 7);
            var fDec = EconomyPolicy.SelectFearPosture3Way(fs);

            var rDec = EconomyPolicy.EvaluateReligionColdStart(
                100 + (i & 127), 100, i & 15, (i & 3) == 0 ? -1 : 40 + (i & 63),
                11.0 + (i & 15), 2000, 200, 6.0, i & 63);

            var aIn = default(AlePolicyInput);
            aIn.DemandAleMo = 0.5 + (i & 3) * 0.5;
            aIn.HorizonMonths = 5.0 + (i & 15);
            aIn.OpenInns = 1 + (i & 3);
            aIn.StockAle = i & 7;
            aIn.StockHops = i & 3;
            aIn.MaxHopsFarms = i & 3;
            aIn.AvailWood = (i & 7) * 10;
            aIn.FreeHousing = 8;
            var aDec = EconomyPolicy.SelectAleModeLot5(aIn);

            var mIn = default(ManufacturingPolicyInput);
            mIn.Chain = (ManufacturingChain)(i % 9);
            mIn.DemandUnits = 10 + (i & 7) * 10;
            mIn.HorizonMonths = 10.0 + (i & 15);
            mIn.MaxRawProducers = i & 3;
            mIn.AvailWood = (i & 7) * 5;
            mIn.FreeHousing = 8;
            var mDec = EconomyPolicy.SelectManufacturingModeLot5(mIn);

            var tDec = EconomyPolicy.ComputeHybridDeficitTopUpLot5(i & 7, 1 + (i & 3), 1.0, 1.0 + (i & 7), 75, 400 + (i & 255), 200);
            var dDec = EconomyPolicy.EvaluateDoubleRations(
                100, 100, (i & 1) * 200, 150, 1500, 2, 16.0 + (i & 15), 4.0, false, 80, true, true, 8, 1);

            checksum += (int)fDec.Posture + (int)rDec.Tier + (int)aDec.Mode + (int)mDec.Mode
                + tDec.LotsToBuy + dDec.BestRation + (EconomyPolicy.IsWithinReligionReach(100, 100, 100 + (i & 31), 100 + (i & 15)) ? 1 : 0);
        }

        int gen0After = GC.CollectionCount(0);
        long memAfter = GC.GetTotalMemory(false);
        Require(gen0After == gen0Before,
            "10,000 EconomyPolicy.Manufacturing calls triggered Gen0 GC (" + (gen0After - gen0Before) + ")");
        Require(memAfter == memBefore,
            "10,000 EconomyPolicy.Manufacturing calls allocated managed heap bytes (" + (memAfter - memBefore) + " bytes)");
        Require(checksum != 0, "Zero-GC checksum unexpectedly zero");
    }
}
