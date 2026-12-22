using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Goods = Enums.Goods;

public sealed unsafe partial class Captain
{
    private const int PreQuarryFirstRingStoneCap=25;
    private const int QuarryOpeningStallClock=24000;
    private const int QuarryHaulStallTicks=6000;
    private const int QuarryStartupStallTicks=8000;
    private Plan[] frontierProduction;
    private int frontierStoneTarget=20,stoneShortSince,nextStoneReview,nextStoneTrade,lastStoneTradeLog;
    private int frontierQuarryGoal,frontierOxGoal,nextStoneSiteRefresh,lastStoneSurvey;
    private int preQuarryFirstRingStoneBought,quarrySurveyMisses;
    private bool hasFirstQuarry,quarryStoneDelivered,stoneSupplySurveyed;
    private int firstQuarryClock,lastQuarryStoneClock,observedStoneProduced;
    private readonly Dictionary<int,int> stoneSiteTries=new Dictionary<int,int>();
    private readonly Dictionary<int,int> mineralRetryAfter=new Dictionary<int,int>();
    private Func<int,int,E.LogicDebugInfo> mineralTerrain=Terrain;

    private static int StoneRequirement(int pendingCost,bool repairs,int engines)
    {
        return Math.Min(140,20+Math.Min(80,Math.Max(0,pendingCost))+(repairs?20:0)+(engines>0?20:0));
    }

    private static int StoneCashReserve(bool peaceful,int population,int food,int pressure)
    {
        int foodMoney=food<40 ? 500 : 200;
        int military=peaceful ? 350 : 700+Math.Min(500,pressure*15);
        return Math.Max(foodMoney,military)+Math.Max(0,population-80)*2;
    }

    private int ComputeFrontierStoneTarget(out int pending)
    {
        pending=curtain==null ? 0 : curtain.Where(p=>!p.Confirmed)
            .Sum(p=>CurtainSiteStoneCost(p.Mapper));
        pending+=LayerRepairWork().Where(p=>!p.Confirmed && LayerRepairSite(p) &&
            (p.Mapper==WallMapper && !p.TowerAccess || IsStoneGateMapper(p.Mapper)))
            .Sum(p=>IsStoneGateMapper(p.Mapper) ? CurtainSiteStoneCost(p.Mapper) : 1);
        pending+=FrontierResourceStoneDemand;
        if(frontierEarlyPost!=null)pending+=frontierEarlyPost.Where(p=>!p.Confirmed)
            .Sum(p=>p.Mapper==SquareTowerMapper ? 35 : p.Mapper==StairMapper ? 6 : 1);
        bool repairs=layerBreachObserved || allyDefenses!=null && allyDefenses.Values.Any(a=>a.Helping);
        int engines=frontierRoster==null ? 0 : Count(frontierRoster,FieldCatapult)+Count(frontierRoster,FieldTrebuchet);
        return StoneRequirement(pending,repairs,engines);
    }

    private void SurveyStoneSupply(int tick,E.PlayStateReturnData* hud,List<Building> own)
    {
        if(frontierName==null || tick<nextStoneReview)return;
        lastStoneSurvey=tick;
        nextStoneReview=tick+1200;
        int pending;
        frontierStoneTarget=ComputeFrontierStoneTarget(out pending);
        if(curtain!=null && curtain.Count>0 || shared!=null || frontierEarlyPost!=null && frontierEarlyPost.Count>0)
            stoneSupplySurveyed=true;
        if(hud->resources[GoodStone]<frontierStoneTarget/2 && pending>0) {
            if(stoneShortSince==0)stoneShortSince=tick;
        } else stoneShortSince=0;
        int extra=stoneShortSince>0 && tick-stoneShortSince>=6000 ? 2 : 0;
        int capacity=Math.Max(frontierStone && hud->population>=24 ? 2 : 1, hud->population/22);
        int basic=specialty==FrontierLords.Specialty.Siege ? 4 : 3;
        frontierQuarryGoal=Math.Min(capacity,basic+extra+2*growthStage);
        var quarries=own.Where(b=>b.Type==Quarry).ToList();
        var oxService=QuarryOxService(own);
        frontierOxGoal=own.Count(b=>b.Type==OxTether)+quarries.Sum(b=>Math.Max(0,QuarryOxNeed(b,own)-Count(oxService,b.Id)));
        if(tick>=nextStoneSiteRefresh) {
            stoneSiteTries.Clear();nextStoneSiteRefresh=tick+24000;
        }
        Log(tick,"Stone supply "+hud->resources[GoodStone]+"/"+frontierStoneTarget+
            ", quarries "+quarries.Count+", ox tethers "+own.Count(b=>b.Type==OxTether)+".");
    }

    private Building ownGranary;
    private int foodProdSampleClock = -1, foodProdSampleTotal, nextVarietyBuy;
    private double foodProdMo;
    private bool foodProdSeeded;
    private const int FrontierBaseWoodcutterCap = 8;
    private const int FrontierMaxWoodcutterCap = 10;
    private const int FrontierExpansionCashReserve = 450;
    private const int FrontierHeavyExpansionCashReserve = 700;
    private int observedPopulation, observedHousingCap, observedRationing = 2, observedGold = -1, observedClock;
    private int observedWood, observedBows, observedCrossbows, observedIron, observedPikes, observedMetalArmour;
    private FoodMixTarget frontierFoodMix;
    private ManufacturingModeDecision frontierBreadPlan;
    private DoubleRationsDecision lastDoubleRationsDecision;
    private AleModeDecision frontierAleDecision;
    private HybridTopUpDecision lastWoodTopUp, lastWheatTopUp, lastFlourTopUp, lastHopsTopUp, lastIronTopUp, lastLeatherTopUp;
    private RationTaxDecision lastEconomyDecision;
    private RangedCompositionDecision frontierRangedComp;
    private LeatherSupplyDecision frontierLeatherSupply;
    private IronCashCropDecision frontierIronCrop;
    private WeaponOrderDecision lastWeaponOrder;
    private FearPostureDecision frontierFearDecision;
    private FearPosture frontierActiveFearTarget;
    private int nextFearActionTick, lastFearPostureSwitchClock, lastWartimeCombatSurgeExitClock;
    private int lastBadFearDemolishClock, lastGoodFearDemolishClock, frontierFearSpendGold;
    private bool hasFearSwitchClock, hasWartimeCombatSurgeExitClock, lastFearSwitchWasForcedBoomExit;
    private bool hasBadFearDemolishClock, hasGoodFearDemolishClock, lastGoodFearDemolishWasWartime;
    private Dictionary<uint, int> pendingFearDeletes;
    private Dictionary<uint, int> fearDeleteAttempts;
    private HashSet<uint> unDeletableFearStructures;
    private Dictionary<int, int> fearSiteRefusalCounts, fearSiteRetryAfter;
    private HashSet<int> fearBlacklistedSites;
    private ReligionColdStartDecision frontierReligionDecision;
    private int lastReligionMeasuredReach, lastReligionSiteX, lastReligionSiteY, nextReligionCheckTick;
    private Dictionary<int, int> religionSiteRefusalCounts, religionSiteRetryAfter;
    private HashSet<int> religionBlacklistedSites;
    private Func<int, List<int>> readCivilianPositions = null;
    private List<Building> lastSurveyOwn;
    private bool frontierBuyingWood;
    private bool hasObservedWheatFarm, hasObservedHopsFarm, hasObservedDairyFarm, hasObservedIronMine;
    private int firstWheatFarmClock, firstHopsFarmClock, firstDairyFarmClock, firstIronMineClock;
    private int nextFlourPurchase, nextAlePurchase, nextHopsPurchase, nextWoodTopUp, nextIronTopUp, nextLeatherTopUp;
    private const int HopsTradeCooldownTicks = 1200;
    private AleSupplyMode lastAleMode;
    private bool hasLastAleMode, hasHopsBuyClock, hasHopsSellClock, hasHopsNeededClock;
    private int lastHopsBuyClock, lastHopsSellClock, lastHopsNeededClock;

    private void ObserveFoodProduction(int clock, int foodProduced)
    {
        if (foodProdSampleClock < 0 || foodProduced < foodProdSampleTotal) {
            if (foodProdSampleClock >= 0 && foodProduced < foodProdSampleTotal) {
                foodProdMo = 0.0;
                foodProdSeeded = false;
            }
            foodProdSampleClock = clock;
            foodProdSampleTotal = foodProduced;
            return;
        }
        int deltaClock = clock - foodProdSampleClock;
        if (deltaClock < EconomyPolicy.TicksPerMonth) return;
        double rate = (foodProduced - foodProdSampleTotal) * (double)EconomyPolicy.TicksPerMonth / deltaClock;
        if (clock < 2 * EconomyPolicy.TicksPerMonth || !foodProdSeeded) {
            foodProdMo = rate;
            foodProdSeeded = true;
        } else {
            foodProdMo = 0.5 * foodProdMo + 0.5 * rate;
        }
        foodProdSampleClock = clock;
        foodProdSampleTotal = foodProduced;
    }

    private void ObserveProductionRampClocks(int clock)
    {
        if (counts == null) return;
        ObserveSingleRampClock(WheatFarm, clock, ref hasObservedWheatFarm, ref firstWheatFarmClock);
        ObserveSingleRampClock(HopsFarm, clock, ref hasObservedHopsFarm, ref firstHopsFarmClock);
        ObserveSingleRampClock(DairyFarm, clock, ref hasObservedDairyFarm, ref firstDairyFarmClock);
        ObserveSingleRampClock(IronMine, clock, ref hasObservedIronMine, ref firstIronMineClock);
    }

    private void ObserveSingleRampClock(int structureType, int clock, ref bool observed, ref int firstClock)
    {
        if (Count(counts, structureType) <= 0)
        {
            observed = false;
            firstClock = 0;
        }
        else if (!observed)
        {
            observed = true;
            firstClock = clock;
        }
    }

    private bool IsStructureRamped(int structureType, int clock, double rampMonths, bool observed, int firstClock)
    {
        if (counts == null || Count(counts, structureType) <= 0 || !observed) return false;
        int rampTicks = (int)Math.Ceiling(rampMonths * EconomyPolicy.TicksPerMonth);
        return clock - firstClock >= rampTicks;
    }

    private bool IsWheatFarmRamped(int clock)
    {
        return IsStructureRamped(WheatFarm, clock, 4.0, hasObservedWheatFarm, firstWheatFarmClock);
    }

    private bool IsHopsFarmRamped(int clock)
    {
        return IsStructureRamped(HopsFarm, clock, EconomyPolicy.HopsRampMonths, hasObservedHopsFarm, firstHopsFarmClock);
    }

    private bool IsDairyFarmRamped(int clock)
    {
        return IsStructureRamped(DairyFarm, clock, 2.0, hasObservedDairyFarm, firstDairyFarmClock);
    }

    private bool IsIronMineRamped(int clock)
    {
        return IsStructureRamped(IronMine, clock, 1.0, hasObservedIronMine, firstIronMineClock);
    }

    private int FrontierEffectiveOasisTiles()
    {
        int existingFarmOasis = counts == null ? 0
            : Count(counts, WheatFarm) * EconomyPolicy.WheatFarmOasisTiles
            + Count(counts, HopsFarm) * EconomyPolicy.HopsFarmOasisTiles
            + Count(counts, DairyFarm) * EconomyPolicy.DairyFarmOasisTiles
            + Count(counts, Orchard) * EconomyPolicy.OrchardOasisTiles;
        int surveyed = frontierFarmland > 0 ? frontierFarmland * 16 : 0;
        return Math.Max(surveyed, existingFarmOasis);
    }

    private double FrontierEconomyHorizonMonths(E.PlayStateReturnData* hud)
    {
        if (hud == null)
        {
            double fallback = peaceActive ? Math.Max(6.0, peaceMinutes * 3.0) : 6.0;
            return fallback > 24.0 ? 24.0 : fallback;
        }
        if (peaceActive)
        {
            if (peaceEndClock > 0)
            {
                int remTicks = peaceEndClock - hud->game_time;
                if (remTicks <= 0) return 0.5;
                double remMo = (double)remTicks / EconomyPolicy.TicksPerMonth;
                return remMo > 24.0 ? 24.0 : remMo;
            }
            double fallback = peaceMinutes > 0 ? peaceMinutes * 3.0 : 12.0;
            return fallback > 24.0 ? 24.0 : fallback;
        }
        if (frontierThreat >= 6 || closeWorkforceThreat >= 5) return 3.0;
        return 6.0;
    }

    private bool FrontierBakeryAllowedWithoutMill()
    {
        if (counts == null || Count(counts, Market) == 0) return false;
        return frontierBreadPlan.Mode == ManufacturingMode.BuyFlourAndBake ||
            lastDoubleRationsDecision.FoodSourceMode == ManufacturingMode.BuyFlourAndBake;
    }

    private bool FrontierMillAllowedByBreadPlan()
    {
        if (counts == null || Count(counts, Market) == 0) return false;
        if (frontierBreadPlan.DemandUnits > 0)
            return frontierBreadPlan.TargetMills > 0 ||
                frontierBreadPlan.Mode == ManufacturingMode.BuyRawAndCraft ||
                frontierBreadPlan.Mode == ManufacturingMode.Hybrid;
        return frontierFoodMix.ImportWheat;
    }

    private int FrontierSustainableTargetRation(E.PlayStateReturnData* hud)
    {
        int hudRat = Math.Max(2, Math.Min(4, hud != null ? hud->rationing : observedRationing));
        if (lastEconomyDecision.Ration < 2 || lastEconomyDecision.Ration > 4) return hudRat;
        if (lastEconomyDecision.Ration <= hudRat || hud == null) return lastEconomyDecision.Ration;
        int peaceRem = peaceActive && peaceEndClock > hud->game_time ? peaceEndClock - hud->game_time : 0;
        bool warOrThreat = !peaceActive || frontierThreat >= 5 || (peaceActive && peaceEndClock > 0 && peaceRem <= 2400);
        int resFlr = EconomyPolicy.ComputeReserveFloor(hud->population, lastEconomyDecision.Ration, warOrThreat, 0);
        return hud->total_food >= resFlr ? lastEconomyDecision.Ration : hudRat;
    }

    private ManufacturingModeDecision EvaluateFrontierBreadPlan(E.PlayStateReturnData* hud)
    {
        int pop = hud != null ? hud->population : observedPopulation;
        if (pop <= 0) pop = 16;
        int targetRat = FrontierSustainableTargetRation(hud);
        double horizonMo = FrontierEconomyHorizonMonths(hud);
        double totalFoodMo = EconomyPolicy.FoodPerMonth(pop, targetRat);
        double otherFoodMo = counts == null ? 0.0
            : Count(counts, DairyFarm) * EconomyPolicy.DairyCheesePerMo
            + Count(counts, Orchard) * EconomyPolicy.OrchardApplesPerMo
            + (localDeer > 0 ? Count(counts, Hunter) * EconomyPolicy.HunterMeatPerMo : 0.0);
        double breadDemandMo = Math.Max(0.0, totalFoodMo - otherFoodMo);
        int oasisTiles = FrontierEffectiveOasisTiles();
        int existWheat = counts == null ? 0 : Count(counts, WheatFarm);
        int maxWheat = Math.Min(12, Math.Max(existWheat, oasisTiles / EconomyPolicy.WheatFarmOasisTiles));
        int existMills = counts == null ? 0 : Count(counts, Mill);
        int existBakeries = counts == null ? 0 : Count(counts, Bakery);
        int clock = hud != null ? hud->game_time : observedClock;
        int totalFood = hud != null ? hud->total_food : 0;
        int peaceRem = hud != null && peaceActive && peaceEndClock > hud->game_time ? peaceEndClock - hud->game_time : 0;
        bool warOrThreat = !peaceActive || frontierThreat >= 5 || (peaceActive && peaceEndClock > 0 && peaceRem <= 2400);
        int resFlr = EconomyPolicy.ComputeReserveFloor(pop, targetRat, warOrThreat, 0);
        int spareBread = Math.Max(0, totalFood - resFlr);
        int pendingDebits = hud != null ? PendingGoldDebits(hud->game_time) : 0;
        int availGold = hud != null ? Math.Max(0, hud->gold - pendingDebits) : 0;

        var input = new ManufacturingPolicyInput
        {
            Chain = ManufacturingChain.Bread,
            DemandPerMonth = breadDemandMo,
            HorizonMonths = horizonMo,
            StockFinished = spareBread,
            StockRaw = hud != null ? hud->resources[GoodWheat] : 0,
            StockIntermediate = hud != null ? hud->resources[GoodFlour] : 0,
            ExistingWorkshops = existBakeries,
            ExistingMills = existMills,
            ExistingRawProducers = existWheat,
            ExistingRawProducersRamped = IsWheatFarmRamped(clock),
            MaxRawProducers = maxWheat,
            MaxWorkshops = 18,
            AvailWood = hud != null ? hud->resources[GoodWood] : 0,
            FreeHousing = hud != null ? Math.Max(0, hud->housing_cap - hud->population) : 0,
            AvailableGold = availGold,
            OperatingCashReserve = WorkforceBudget.OperatingCashReserve,
            EnforceCashReserve = false,
            BuyingWood = frontierBuyingWood,
            Fear = ActiveObservedFearPosture(hud),
            FinishedBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_FOOD_BREAD) : EconomyPolicy.DefaultBreadBuyLot,
            RawBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_RAW_WHEAT) : EconomyPolicy.DefaultWheatBuyLot,
            IntermediateBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_FLOUR) : EconomyPolicy.DefaultFlourBuyLot,
            WoodBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_WOOD_PLANKS) : EconomyPolicy.DefaultWoodBuyLot,
            WoodSellUnit = EconomyPolicy.DefaultWoodSellUnit
        };
        return EconomyPolicy.SelectManufacturingModeLot5(input);
    }

    private AleModeDecision EvaluateFrontierAleMode(E.PlayStateReturnData* hud)
    {
        int openInns = counts == null ? 0 : Count(counts, Inn);
        if (openInns <= 0)
        {
            return new AleModeDecision
            {
                Mode = AleSupplyMode.LocalOnly,
                Feasible = true,
                Affordable = true,
                TargetBreweries = counts == null ? 0 : Count(counts, Brewer),
                TargetHopsFarms = counts == null ? 0 : Count(counts, HopsFarm)
            };
        }

        int clock = hud != null ? hud->game_time : observedClock;
        int oasisTiles = FrontierEffectiveOasisTiles();
        int wheatOasis = (frontierFoodMix.TotalDemandMo > 0.0 ? frontierFoodMix.WheatFarms : 0) * EconomyPolicy.WheatFarmOasisTiles;
        int spareOasis = Math.Max(0, oasisTiles - wheatOasis);
        int existHops = Count(counts, HopsFarm);
        int existBrew = Count(counts, Brewer);
        int maxHops = Math.Min(6, Math.Max(existHops, spareOasis / EconomyPolicy.HopsFarmOasisTiles));
        int pendingDebits = hud != null ? PendingGoldDebits(hud->game_time) : 0;
        int availGold = hud != null ? Math.Max(0, hud->gold - pendingDebits) : 0;

        var input = new AlePolicyInput
        {
            DemandAleMo = openInns * EconomyPolicy.DefaultInnAleDemandPerMo,
            HorizonMonths = FrontierEconomyHorizonMonths(hud),
            OpenInns = openInns,
            StockAle = hud != null ? hud->resources[GoodAle] : 0,
            StockHops = hud != null ? hud->resources[GoodHops] : 0,
            ExistingBreweries = existBrew,
            ExistingHopsFarms = existHops,
            ExistingHopsRamped = IsHopsFarmRamped(clock),
            MaxHopsFarms = maxHops,
            MaxBreweries = 6,
            AvailWood = hud != null ? hud->resources[GoodWood] : 0,
            FreeHousing = hud != null ? Math.Max(0, hud->housing_cap - hud->population) : 0,
            AvailableGold = availGold,
            OperatingCashReserve = WorkforceBudget.OperatingCashReserve,
            EnforceCashReserve = false,
            BuyingWood = frontierBuyingWood,
            Fear = ActiveObservedFearPosture(hud),
            AleBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_FOOD_ALE) : EconomyPolicy.DefaultAleBuyLot,
            HopsBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_RAW_HOPS) : EconomyPolicy.DefaultHopsBuyLot,
            WoodBuyLot = hud != null ? GoodBuyQuote(hud, Goods.STORED_WOOD_PLANKS) : EconomyPolicy.DefaultWoodBuyLot,
            WoodSellUnit = EconomyPolicy.DefaultWoodSellUnit,
            HopsSellUnit = EconomyPolicy.DefaultHopsSellUnit
        };
        return EconomyPolicy.SelectAleModeLot5(input);
    }

    private void RefreshFrontierFoodMix(E.PlayStateReturnData* hud)
    {
        if (hud == null) return;
        observedPopulation = hud->population;
        observedHousingCap = hud->housing_cap;
        observedRationing = hud->rationing;
        observedWood = hud->resources[GoodWood];
        observedBows = hud->resources[GoodBows];
        observedCrossbows = hud->resources[GoodCrossbows];
        observedIron = hud->resources[GoodIron];
        observedPikes = hud->resources[GoodPikes];
        observedMetalArmour = hud->resources[GoodMetalArmour];
        ObserveProductionRampClocks(hud->game_time);
        int housingTarget = Math.Max(hud->population, hud->housing_cap);
        int targetPop = Math.Max(24, Math.Min(housingTarget, hud->population + 16));
        int targetRat = FrontierSustainableTargetRation(hud);
        int oasisTiles = FrontierEffectiveOasisTiles();
        frontierFoodMix = EconomyPolicy.EvaluateFoodMix(targetPop, targetRat, oasisTiles, localDeer);
        frontierBreadPlan = EvaluateFrontierBreadPlan(hud);
        bool prevRequiredHops = hasLastAleMode &&
            (lastAleMode == AleSupplyMode.BuyRawHopsAndBrew || lastAleMode == AleSupplyMode.Hybrid);
        frontierAleDecision = EvaluateFrontierAleMode(hud);
        bool curRequiresHops = frontierAleDecision.Mode == AleSupplyMode.BuyRawHopsAndBrew ||
            frontierAleDecision.Mode == AleSupplyMode.Hybrid;
        if (curRequiresHops)
        {
            lastAleMode = frontierAleDecision.Mode;
            hasLastAleMode = true;
            lastHopsNeededClock = hud->game_time;
            hasHopsNeededClock = true;
        }
        else if (!prevRequiredHops || !hasHopsNeededClock ||
            hud->game_time - lastHopsNeededClock >= HopsTradeCooldownTicks ||
            counts == null || Count(counts, Inn) == 0)
        {
            if (counts != null && Count(counts, Inn) > 0)
            {
                lastAleMode = frontierAleDecision.Mode;
                hasLastAleMode = true;
            }
            else if (!hasHopsNeededClock || hud->game_time - lastHopsNeededClock >= HopsTradeCooldownTicks)
            {
                lastAleMode = frontierAleDecision.Mode;
                hasLastAleMode = false;
            }
        }
        frontierRangedComp = EvaluateFrontierRangedComposition(hud);
        frontierLeatherSupply = EvaluateFrontierLeatherSupply(hud, frontierRangedComp);
        frontierIronCrop = EvaluateFrontierIronCashCrop(hud);
        EvaluateFrontierFearPosture(observedClock, hud, lastSurveyOwn);
    }

    private int FrontierPeaceRemainingTicks(E.PlayStateReturnData* hud)
    {
        if (!peaceActive || peaceEndClock <= 0 || hud == null) return 0;
        return Math.Max(0, peaceEndClock - hud->game_time);
    }

    private int FrontierPriorityTowerCount()
    {
        if (counts == null) return 0;
        return Count(counts, LookoutTower) + Count(counts, SquareTower) + Count(counts, RoundTower);
    }

    private WeaponOrderDecision EvaluateFrontierWeaponOrder(WeaponWorkshopKind kind, E.PlayStateReturnData* hud,
        int orderQuantity = 0, int walkDistanceTiles = 25)
    {
        int q = orderQuantity > 0
            ? orderQuantity
            : (kind == WeaponWorkshopKind.Poleturner ? EconomyPolicy.Policy4APoleturnerMinOrder
                : kind == WeaponWorkshopKind.Armourer ? EconomyPolicy.Policy4AArmourerMinOrder : 20);
        int availWood = hud != null ? hud->resources[GoodWood] : 0;
        int availIron = hud != null ? hud->resources[GoodIron] : 0;
        int freeHousing = hud != null ? Math.Max(0, hud->housing_cap - hud->population) : 0;
        int pendingDebits = hud != null ? PendingGoldDebits(hud->game_time) : 0;
        int availGold = hud != null ? Math.Max(0, hud->gold - pendingDebits) : 0;
        int reserve = peaceActive ? Math.Max(WorkforceBudget.OperatingCashReserve, 200) : Math.Max(WorkforceBudget.OperatingCashReserve, 240);
        if (hud != null) {
            int paidReserve = CopperPaidSupplyReserve(hud);
            if (paidReserve > reserve) reserve = paidReserve;
        }
        int woodQuote = hud != null ? GoodBuyQuote(hud, Goods.STORED_WOOD_PLANKS) : EconomyPolicy.DefaultWoodBuyLot;
        int ironQuote = hud != null ? GoodBuyQuote(hud, Goods.STORED_IRON_INGOTS) : EconomyPolicy.DefaultIronBuyLot;
        Goods weaponGood = kind == WeaponWorkshopKind.Poleturner ? Goods.STORED_PIKES
            : kind == WeaponWorkshopKind.Armourer ? Goods.STORED_METAL_ARMOUR : Goods.STORED_SWORDS;
        int weaponQuote = hud != null ? GoodBuyQuote(hud, weaponGood) : EconomyPolicy.DefaultBuyQuote((int)weaponGood);
        return EconomyPolicy.EvaluateWeaponOrder(
            kind, q, 1, walkDistanceTiles, peaceActive, FrontierPeaceRemainingTicks(hud),
            frontierBuyingWood, availWood, availIron, freeHousing, availGold, reserve, frontierIron,
            woodQuote, EconomyPolicy.DefaultWoodSellUnit, ironQuote, EconomyPolicy.DefaultIronSellUnit, weaponQuote);
    }

    private IronCashCropDecision EvaluateFrontierIronCashCrop(E.PlayStateReturnData* hud)
    {
        bool needsHousing = hud != null && SettlementBuildPolicy.NeedsHousing(hud->population, hud->housing_cap);
        int foodProducers = counts == null ? 0 : Count(counts, WheatFarm) + Count(counts, Orchard) + Count(counts, DairyFarm) + Count(counts, Hunter);
        bool needsCoreFood = counts == null || Count(counts, Granary) == 0 || foodProducers < 2 || (hud != null && hud->total_food < 25);
        bool needsQuarry = frontierStone && (counts == null || Count(counts, Quarry) == 0);
        bool needsOxTether = frontierStone && counts != null && Count(counts, Quarry) > 0 && Count(counts, OxTether) < Count(counts, Quarry);
        int extraWoodFloor = hud != null && frontierName == "The Copper Rider" &&
            (CopperTimberProtected(hud->game_time) || (timberOutput != null && timberOutput.Stalled(hud->game_time)))
            ? CopperTimberFloor : 0;
        int armourers = counts == null ? 0 : Count(counts, Armourer);
        int blacksmiths = counts == null ? 0 : Count(counts, Blacksmith);
        int countedForges = armourers + blacksmiths;
        int effArmourers = forgeCount > countedForges ? armourers + (forgeCount - countedForges) : armourers;
        int extraIron = (forgingForTeam ? Math.Max(0, 10 - EconomyPolicy.ForgingIronPerWorkshop * (effArmourers + blacksmiths)) : 0)
            + allyIronBuffer + (marketRequests != null ? marketRequests[GoodIron] : 0);
        int maxMines = specialty == FrontierLords.Specialty.Armour ? 10 : 8;
        int batch = hud != null ? MarketBatch(hud, GoodIron) : EconomyPolicy.IronSellLotSize;
        return EconomyPolicy.EvaluateIronCashCrop(
            frontierIron, counts == null ? 0 : Count(counts, IronMine), maxMines,
            hud != null ? hud->resources[GoodWood] : 0, frontierBuyingWood,
            needsHousing, needsCoreFood, needsQuarry, needsOxTether,
            hud != null ? hud->resources[GoodIron] : 0, effArmourers, blacksmiths,
            hud != null ? hud->total_food : 0, hud != null ? hud->peasants_available_for_troops : 0,
            frontierThreat, extraWoodFloor, extraIron, batch);
    }

    private RangedCompositionDecision EvaluateFrontierRangedComposition(E.PlayStateReturnData* hud)
    {
        int oasisTiles = FrontierEffectiveOasisTiles();
        int wheatNeeded = frontierFoodMix.TotalDemandMo > 0.0
            ? frontierFoodMix.WheatFarms
            : (oasisTiles > 0 ? Math.Min(3, oasisTiles / EconomyPolicy.WheatFarmOasisTiles) : 0);
        int pop = hud != null ? hud->population : observedPopulation;
        int targetRanged = Math.Max(12, Math.Min(32, pop / 3));
        int curXbows = frontierRoster == null ? 0 : Count(frontierRoster, Crossbowman);
        int pendingDebits = hud != null ? PendingGoldDebits(hud->game_time) : 0;
        int availGold = hud != null ? Math.Max(0, hud->gold - pendingDebits) : 0;
        bool runningDairyTanner = counts != null && Count(counts, DairyFarm) >= EconomyPolicy.MinDairiesPerTanner && Count(counts, Tanner) > 0;
        return EconomyPolicy.EvaluateRangedComposition(
            oasisTiles, wheatNeeded, targetRanged, FrontierPriorityTowerCount(), curXbows, availGold,
            EconomyPolicy.DefaultTowerCrossbowGoldRichFloor, runningDairyTanner);
    }

    private LeatherSupplyDecision EvaluateFrontierLeatherSupply(E.PlayStateReturnData* hud, RangedCompositionDecision rangedComp,
        int leatherOverride = -1, int availableGoldBonus = 0)
    {
        int oasisTiles = FrontierEffectiveOasisTiles();
        int wheatNeeded = frontierFoodMix.TotalDemandMo > 0.0 ? frontierFoodMix.WheatFarms : 0;
        int fletchers = counts == null ? 0 : Count(counts, Fletcher);
        int dairies = counts == null ? 0 : Count(counts, DairyFarm);
        int tanners = counts == null ? 0 : Count(counts, Tanner);
        int xbows = hud != null ? hud->resources[GoodCrossbows] : 0;
        int leather = leatherOverride >= 0 ? leatherOverride : (hud != null ? hud->resources[GoodLeatherArmour] : 0);
        int pop = hud != null ? hud->population : observedPopulation;
        int foodTarget = FrontierBreadTarget(frontierName, 60, pop);
        int targetRat = FrontierSustainableTargetRation(hud);
        int peaceRem = hud != null && peaceActive && peaceEndClock > hud->game_time ? peaceEndClock - hud->game_time : 0;
        bool warOrThreat = !peaceActive || frontierThreat >= 5 || (peaceActive && peaceEndClock > 0 && peaceRem <= 2400);
        int reserveFloor = lastEconomyDecision.ResFlr > 0
            ? lastEconomyDecision.ResFlr
            : EconomyPolicy.ComputeReserveFloor(pop, targetRat, warOrThreat, 0);
        int leatherFood = FrontierLeatherFoodFloor(frontierName, peaceActive, foodTarget, pop, xbows, leather, reserveFloor);
        int pendingDebits = hud != null ? PendingGoldDebits(hud->game_time) : 0;
        int availGold = hud != null ? Math.Max(0, hud->gold - pendingDebits + availableGoldBonus) : Math.Max(0, availableGoldBonus);
        int leatherQuote = hud != null ? GoodBuyQuote(hud, Goods.STORED_LEATHER_ARMOUR) : EconomyPolicy.LeatherBuyLotGold;
        bool preferCrossbows = rangedComp.ScaleDairyTanner || rangedComp.AllowGoldRichTowerCrossbows;
        int goal = rangedComp.Mode == RangedCompositionMode.MajorityArchers
            ? (rangedComp.AllowGoldRichTowerCrossbows ? rangedComp.PriorityTowerCrossbowSlots : xbows)
            : (peaceActive ? Math.Max(15, pop / 4) : 10);
        int totalFood = hud != null ? hud->total_food : 0;
        int cashReserve = xbows > leather
            ? Math.Max(WorkforceBudget.OperatingCashReserve, totalFood < 40 ? 225 : 160)
            : (peaceActive ? Math.Max(WorkforceBudget.OperatingCashReserve, 300) : (totalFood < 50 ? 240 : 160));
        if (hud != null) {
            int paidReserve = CopperPaidSupplyReserve(hud);
            if (paidReserve > cashReserve) cashReserve = paidReserve;
        }
        return EconomyPolicy.EvaluateLeatherSupply(
            oasisTiles, wheatNeeded, peaceActive, FrontierPeaceRemainingTicks(hud),
            fletchers, dairies, tanners, xbows, leather, goal, availGold, cashReserve,
            totalFood, leatherFood, leatherQuote,
            counts != null && Count(counts, Armoury) > 0,
            counts != null && Count(counts, StoneBarracks) > 0,
            preferCrossbows);
    }

    private int FrontierFoodBuildPriority(int type, E.PlayStateReturnData* hud)
    {
        if (!FrontierEconomyActive || hud == null || Count(counts, Granary) == 0) return 1;
        if (type == Hunter && localDeer > 0 && Count(counts, Hunter) == 0 && hud->resources[GoodMeat] == 0)
            return 0;
        if ((type == WheatFarm || type == Mill || type == Bakery) &&
            Count(counts, Bakery) < Math.Min(4, Math.Max(1, frontierFoodMix.Bakeries)))
            return 0;
        return 1;
    }

    private bool RangedWeaponsDepleted(int bows, int crossbows)
    {
        if (bows < 5 && crossbows < 5) return true;
        return frontierRangedComp.FletcherMakesBows ? bows < 5 : crossbows < 5;
    }

    private bool RangedWeaponsDepleted(E.PlayStateReturnData* hud)
    {
        if (hud == null) return RangedWeaponsDepleted(observedBows, observedCrossbows);
        return RangedWeaponsDepleted(hud->resources[GoodBows], hud->resources[GoodCrossbows]);
    }

    private int WoodSurplusFletcherGoal(int baseGoal, int wood, int bows, int crossbows, int population)
    {
        if (wood < 80 || !RangedWeaponsDepleted(bows, crossbows)) return baseGoal;
        int desired = wood >= 160 ? 8 : wood >= 120 ? 6 : 4;
        int popCap = population > 0 ? Math.Max(4, Math.Min(8, population / 10)) : 6;
        int scaled = Math.Min(desired, popCap);
        return Math.Max(baseGoal, scaled);
    }

    private int FrontierSupplyGoal(Plan plan, int normal)
    {
        return FrontierSupplyGoal(plan, normal, null);
    }

    private int FrontierSupplyGoal(Plan plan, int normal, E.PlayStateReturnData* hud)
    {
        if(frontierName==null)return normal;
        int wood = hud != null ? hud->resources[GoodWood] : observedWood;
        int bows = hud != null ? hud->resources[GoodBows] : observedBows;
        int crossbows = hud != null ? hud->resources[GoodCrossbows] : observedCrossbows;
        int iron = hud != null ? hud->resources[GoodIron] : observedIron;
        int pikes = hud != null ? hud->resources[GoodPikes] : observedPikes;
        int metalArmour = hud != null ? hud->resources[GoodMetalArmour] : observedMetalArmour;
        int pop = hud != null && hud->population > 0 ? hud->population : observedPopulation;
        if(plan.Type==Fletcher) {
            return WoodSurplusFletcherGoal(normal, wood, bows, crossbows, pop);
        }
        if(plan.Type==Poleturner && wood>=100 && pikes<5 && Count(counts,Armoury)>0) {
            return Math.Max(normal, wood>=150 ? 3 : 2);
        }
        if(plan.Type==Armourer && frontierIron && iron>=15 && wood>=80 && metalArmour<5 && Count(counts,Armoury)>0) {
            return Math.Max(normal, iron>=25 ? 4 : 3);
        }
        if(plan.Type==Woodcutter) {
            if(ShouldCapStalledZeroWoodWoodcutters(observedClock))
                return Math.Min(normal,WoodcutterZeroWoodStalledCap);
            bool timberHealthy=workforce!=null && workforce.TimberStaffed &&
                timberOutput!=null && timberOutput.Delivered &&
                (observedClock<=0 || !timberOutput.Stalled(observedClock));
            int cap=timberHealthy && !frontierBuyingWood && observedGold>=800
                ? FrontierMaxWoodcutterCap : FrontierBaseWoodcutterCap;
            return Math.Min(normal,cap);
        }
        if(plan.Type==Inn && FrontierEconomyActive)return EconomyPolicy.InnGoal(observedPopulation);
        if(plan.Type==Hunter) {
            int cap=FrontierEconomyActive && frontierFoodMix.Hunters>0 ? Math.Max(normal,frontierFoodMix.Hunters) : normal;
            return EconomyPolicy.HunterGoal(cap,localDeer,hunterAvailable,frontierThreat);
        }
        if(FrontierEconomyActive && frontierFoodMix.TotalDemandMo>0.0) {
            bool aridBreadLadder = frontierFoodMix.WheatFarms == 0 && Count(counts, WheatFarm) == 0 && frontierBreadPlan.DemandUnits > 0;
            if(plan.Type==WheatFarm)return Math.Max(frontierFoodMix.WheatFarms,frontierBreadPlan.TargetRawProducers);
            if(plan.Type==Mill) {
                if(aridBreadLadder && (frontierBreadPlan.Mode==ManufacturingMode.BuyFinished || frontierBreadPlan.Mode==ManufacturingMode.BuyFlourAndBake))
                    return frontierBreadPlan.TargetMills;
                return Math.Max(frontierFoodMix.Mills,frontierBreadPlan.TargetMills);
            }
            if(plan.Type==Bakery) {
                if(aridBreadLadder && frontierBreadPlan.Mode==ManufacturingMode.BuyFinished)
                    return frontierBreadPlan.TargetWorkshops;
                if(aridBreadLadder && frontierBreadPlan.Mode==ManufacturingMode.BuyFlourAndBake)
                    return Math.Max(1,frontierBreadPlan.TargetWorkshops);
                return Math.Max(frontierFoodMix.Bakeries,frontierBreadPlan.TargetWorkshops);
            }
            if(plan.Type==DairyFarm)return Math.Max(frontierFoodMix.DairyFarms,frontierLeatherSupply.TargetDairies);
            if(plan.Type==Orchard)return frontierFoodMix.Orchards;
        } else if(FrontierEconomyActive && plan.Type==DairyFarm && frontierLeatherSupply.TargetDairies>0) {
            return frontierLeatherSupply.TargetDairies;
        } else if(!FrontierEconomyActive) {
            if(plan.Type==Orchard)return Math.Min(normal,8);
            if(plan.Type==WheatFarm)return Math.Min(normal,6);
        }
        if(FrontierEconomyActive && plan.Type==Brewer)
            return Count(counts,Inn)>0 ? Math.Min(normal,frontierAleDecision.TargetBreweries) : 0;
        if(FrontierEconomyActive && plan.Type==HopsFarm)
            return Count(counts,Inn)>0 ? Math.Min(normal,frontierAleDecision.TargetHopsFarms) : 0;
        if(FrontierEconomyActive && plan.Type==Tanner)
            return Math.Min(normal,frontierLeatherSupply.TargetTanners);
        if(FrontierEconomyActive && plan.Type==IronMine && frontierIron)
            return Math.Min(normal,Math.Max(frontierIronCrop.TargetIronMines,2));
        if(plan.Type==Quarry)return frontierStone ? Math.Max(frontierQuarryGoal,Math.Min(normal,1)) : frontierQuarryGoal;
        if(plan.Type==OxTether) {
            int quarries=Count(counts,Quarry);
            if(quarries==0)return 0;
            return Math.Max(frontierOxGoal,Math.Min(normal,quarries*3));
        }
        return normal;
    }

    private static int EarlyQuarryBuildPriority(bool isFrontier,bool hasStoneDeposit,int type,
        int granaries,int markets,int stockpiles,int woodcutters,int foodProducers,
        int quarries,int oxTethers,int wood,int idlePeasants,int tick,int lastTrialTick)
    {
        if(!isFrontier || !hasStoneDeposit || granaries==0 || markets==0 || stockpiles==0 ||
            woodcutters==0 || foodProducers==0)
            return 2;
        if(type==OxTether && quarries>0 && oxTethers<Math.Min(quarries*2,4) &&
            wood>=5 && idlePeasants>=3 && (lastTrialTick==0 || tick-lastTrialTick>=120))
            return 0;
        if(type==Quarry && quarries==0 && wood>=20 && idlePeasants>=5 &&
            (lastTrialTick==0 || tick-lastTrialTick>=120))
            return 0;
        if(type==Quarry && quarries==1 && oxTethers>=1 && woodcutters>=2 && foodProducers>=2 &&
            wood>=25 && idlePeasants>=5 && (lastTrialTick==0 || tick-lastTrialTick>=180))
            return 1;
        return 2;
    }

    private bool StoneIndustryAffordable(Plan plan,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || plan.Type!=Quarry && plan.Type!=OxTether && plan.Type!=IronMine)return true;
        if(frontierThreat>=6)return false;
        // Establish the first export chain before imposing the expansion budget.
        // Workers arrive over time, so a temporarily empty peasant pool cannot
        // prevent the settlement from constructing its first productive industry.
        if(plan.Type==Quarry && hud->resources[GoodWood]<20)return false;
        if(plan.Type==OxTether && hud->resources[GoodWood]<5)return false;
        if(plan.Type==IronMine && hud->resources[GoodWood]<20)return false;
        if(plan.Type==Quarry && Count(counts,Quarry)<2)return hud->gold>60;
        if(plan.Type==OxTether && Count(counts,OxTether)<2*Count(counts,Quarry))return hud->gold>20;
        if(plan.Type==IronMine && Count(counts,IronMine)<2)return true;
        if(plan.Type==IronMine)return hud->total_food>=20 && hud->peasants_available_for_troops>=2;
        return hud->total_food>=20 && hud->gold>(plan.Type==Quarry?300:100) &&
            hud->peasants_available_for_troops>=(plan.Type==Quarry?3:1);
    }

    private struct QuarryCandidate
    {
        public int X, Y, Distance, HeightSpread, Score;
    }

    private StoneHaulSurvey SurveyStoneHaul(List<Building> buildings,HashSet<int> stockpileReserve=null)
    {
        var stores=buildings.Where(b=>b.Owner==seat && b.Type==Stockpile).ToList();
        var gates=buildings.Where(b=>TeamEnclosure.Gate(b.Type) &&
            (b.Owner==seat || alliedLords.Contains(b.Owner)) && !closedWorkerGates.ContainsKey(b.Id)).ToList();
        var quarries=buildings.Where(b=>b.Owner==seat && b.Type==Quarry).ToList();
        var tethers=buildings.Where(b=>b.Owner==seat && b.Type==OxTether).ToList();
        var stockReserve=stockpileReserve ?? StockpileExpansionReserve(buildings,InnerLayer,mineralTerrain);
        return new StoneHaulSurvey(mineralTerrain,
            (x,y)=>Reserved(x,y) || reservedOuter!=null && reservedOuter.Reserved(x,y) ||
                stockReserve.Contains(EstateCell(x,y)),
            stores,gates,quarries,tethers);
    }

    private static int StoneSiteKey(int type,int x,int y)
    {
        return (type*GameWorld.NativeWidth+x)*GameWorld.NativeWidth+y;
    }

    private bool StoneHaulCandidate(Plan plan,List<Building> buildings,int x,int y,HashSet<int> stockpileReserve=null)
    {
        return Count(stoneSiteTries,StoneSiteKey(plan.Type,x,y))<2 &&
            WithinKeepEstate(home,buildings,x,y) &&
            !StockpileExpansionBlocked(plan.Type,x,y,buildings,stockpileReserve) &&
            LayerPlacement(plan,buildings,ref x,ref y,null,stockpileReserve);
    }

    private bool StoneHaulPreSubmitValid(Plan plan,List<Building> own,List<Building> buildings,
        int x,int y,E.LogicDebugInfo ground,out string why)
    {
        why="outside the keep's estate";
        if(!WithinKeepEstate(home,buildings,x,y))return false;
        var stockpileReserve=StockpileExpansionReserve(buildings,InnerLayer,mineralTerrain);
        why="site outside buildable bounds or reserved";
        if(!GameWorld.ContainsCoordinate(x,y) || Reserved(x,y) ||
            reservedOuter!=null && reservedOuter.Reserved(x,y) ||
            StockpileExpansionBlocked(plan.Type,x,y,buildings,stockpileReserve))return false;
        why="site occupied or reserved for minerals";
        if(ground.structure_layer!=0 || TeamEnclosure.Wall(ground) ||
            (ground.logic_layer&(MoatFlag|PlannedMoatFlag))!=0 || FrontierMineralReserved(plan.Type,x,y))return false;
        why="no owned stockpile for stone haul";
        var store=own.Where(b=>b.Type==Stockpile).OrderBy(b=>SupportDistance(x,y,b.X,b.Y)).FirstOrDefault();
        if(store==null)return false;
        if(plan.Type==Quarry) {
            int stoneTiles;
            why="quarry footprint unbuildable, reserved, or insufficient stone rock";
            if(!SurveyStoneHaul(buildings,stockpileReserve).QuarryFootprint(x,y,out stoneTiles))
                return false;
        }
        if(plan.Type==IronMine) {
            int ironTiles;
            why="iron mine footprint unbuildable, reserved, or insufficient iron ore";
            if(!SurveyStoneHaul(buildings,stockpileReserve).IronMineFootprint(x,y,out ironTiles))
                return false;
        }
        int distance=SupportDistance(home.X,home.Y,x,y);
        why="keep distance "+distance+", stockpile "+store.Id+" at distance "+SupportDistance(x,y,store.X,store.Y)+
            (plan.Type==Quarry ? ", mineral deposit, surveyed quarry footprint and haul route" :
             plan.Type==IronMine ? ", mineral deposit, surveyed iron mine footprint and haul route" :
                ", surveyed ox tether footprint and haul route");
        return true;
    }

    private static bool SelectQuarrySite(Building keep,IEnumerable<int> cells,StoneHaulSurvey survey,
        Func<int,int,bool> candidateAllowed,out int x,out int y)
    {
        x=y=0;
        var ranked=new List<QuarryCandidate>();
        foreach(int cell in cells) {
            int px=cell/GameWorld.NativeWidth,py=cell%GameWorld.NativeWidth,stoneTiles,heightSpread;
            bool cursorOnStone;
            if(!survey.QuarryFootprint(px,py,out stoneTiles,out heightSpread,out cursorOnStone) ||
                candidateAllowed!=null && !candidateAllowed(px,py))continue;
            int distance=Math.Abs(px-keep.X)+Math.Abs(py-keep.Y);
            ranked.Add(new QuarryCandidate {
                X=px, Y=py, Distance=distance, HeightSpread=heightSpread,
                Score=distance+(StoneHaulSurvey.QuarryArea-stoneTiles)*2+(cursorOnStone ? 0 : 4)
            });
        }
        ranked.Sort((a,b)=>{
            int cmp=a.HeightSpread.CompareTo(b.HeightSpread);
            if(cmp!=0)return cmp;
            cmp=a.Score.CompareTo(b.Score);
            if(cmp!=0)return cmp;
            cmp=a.Distance.CompareTo(b.Distance);
            if(cmp!=0)return cmp;
            cmp=a.X.CompareTo(b.X);
            return cmp!=0 ? cmp : a.Y.CompareTo(b.Y);
        });
        foreach(var candidate in ranked) {
            if(!survey.QuarryRoute(candidate.X,candidate.Y))continue;
            x=candidate.X;y=candidate.Y;
            return true;
        }
        return false;
    }

    private static bool SelectIronMineSite(Building keep,IEnumerable<int> cells,StoneHaulSurvey survey,
        Func<int,int,bool> candidateAllowed,out int x,out int y)
    {
        x=y=0;
        var ranked=new List<QuarryCandidate>();
        foreach(int cell in cells) {
            int px=cell/GameWorld.NativeWidth,py=cell%GameWorld.NativeWidth,ironTiles,heightSpread;
            bool cursorOnIron;
            if(!survey.IronMineFootprint(px,py,out ironTiles,out heightSpread,out cursorOnIron) ||
                candidateAllowed!=null && !candidateAllowed(px,py))continue;
            int distance=Math.Abs(px-keep.X)+Math.Abs(py-keep.Y);
            ranked.Add(new QuarryCandidate {
                X=px, Y=py, Distance=distance,
                Score=distance+(StoneHaulSurvey.IronMineArea-ironTiles)*4+(cursorOnIron ? 0 : 8)+heightSpread*2
            });
        }
        ranked.Sort((a,b)=>{
            int cmp=a.Score.CompareTo(b.Score);
            if(cmp!=0)return cmp;
            cmp=a.Distance.CompareTo(b.Distance);
            if(cmp!=0)return cmp;
            cmp=a.X.CompareTo(b.X);
            return cmp!=0 ? cmp : a.Y.CompareTo(b.Y);
        });
        foreach(var candidate in ranked) {
            if(!survey.IronMineRoute(candidate.X,candidate.Y))continue;
            x=candidate.X;y=candidate.Y;
            return true;
        }
        return false;
    }

    private bool FrontierMineralSite(Plan plan,List<int> cells,List<Building> buildings,ref int x,ref int y)
    {
        int tick=Count(lastTrial,plan.Type);
        if(tick<Count(mineralRetryAfter,plan.Type))return false;
        var stockpileReserve=StockpileExpansionReserve(buildings,InnerLayer,mineralTerrain);
        var survey=SurveyStoneHaul(buildings,stockpileReserve);
        if(plan.Type==Quarry) {
            int qx,qy;
            if(SelectQuarrySite(home,cells,survey,(px,py)=>StoneHaulCandidate(plan,buildings,px,py,stockpileReserve),out qx,out qy)) {
                quarrySurveyMisses=0;
                x=qx;y=qy;
                return true;
            }
            if(Count(counts,Quarry)==0)quarrySurveyMisses++;
            mineralRetryAfter[plan.Type]=tick+1200;
            return false;
        }
        if(plan.Type==IronMine) {
            int ix,iy;
            if(SelectIronMineSite(home,cells,survey,(px,py)=>StoneHaulCandidate(plan,buildings,px,py,stockpileReserve),out ix,out iy)) {
                x=ix;y=iy;
                return true;
            }
        }
        // Exhausted deposits need a fresh survey after demolition or combat, but
        // rescanning every construction decision stalls every independent helper.
        mineralRetryAfter[plan.Type]=tick+1200;
        return false;
    }

    private int QuarryOxNeed(Building quarry,List<Building> own)
    {
        int distance=own.Where(b=>b.Type==Stockpile).Select(b=>SupportDistance(b.X,b.Y,quarry.X,quarry.Y))
            .DefaultIfEmpty(SupportDistance(home.X,home.Y,quarry.X,quarry.Y)).Min();
        // Native 30,000-tick trials delivered192/180 stone with three handlers
        // versus144/120 with two at short/long haul distances. The fourth had a
        // small gain, so only a sustained distant shortage requests that worker.
        bool delayed=distance>50 && stoneShortSince>0 && lastStoneSurvey-stoneShortSince>=6000;
        return delayed?4:3;
    }

    private static Building NearestServedQuarry(List<Building> quarries,int originX,int originY)
    {
        return quarries.Where(b=>SupportDistance(originX,originY,b.X,b.Y)<=16)
            .OrderBy(b=>SupportDistance(originX,originY,b.X,b.Y)).ThenBy(b=>b.Id).FirstOrDefault();
    }

    private Dictionary<int,int> QuarryOxService(List<Building> own)
    {
        var result=new Dictionary<int,int>();
        var quarries=own.Where(b=>b.Type==Quarry).ToList();
        foreach(var tether in own.Where(b=>b.Type==OxTether)) {
            var nearest=NearestServedQuarry(quarries,tether.X,tether.Y);
            if(nearest!=null)result[nearest.Id]=Count(result,nearest.Id)+1;
        }
        return result;
    }

    private bool FrontierMineralReserved(int type,int x,int y)
    {
        if(frontierName==null || type==IronMine || type==Quarry)return false;
        // Leave the resource patch and its building footprint available to mines.
        for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++) {
            if(!GameWorld.ContainsCoordinate(x+dx,y+dy))continue;
            var tile=mineralTerrain(x+dx,y+dy);
            if(tile.structure_layer==0 && (tile.town_iron>0 || tile.town_stone_value>0))return true;
        }
        return false;
    }

    private struct OxTetherCandidate
    {
        public int X, Y, RingSideTier, HubSideTier, EdgeDist, HubDist;
    }

    private static int QuarryFootprintEdgeDistance(int originX,int originY,Building quarry)
    {
        int tRight=originX+StoneHaulSurvey.TetherSize-1;
        int tBottom=originY+StoneHaulSurvey.TetherSize-1;
        int qRight=quarry.X+StoneHaulSurvey.QuarrySize-1;
        int qBottom=quarry.Y+StoneHaulSurvey.QuarrySize-1;
        int dx=tRight<quarry.X ? quarry.X-tRight : (originX>qRight ? originX-qRight : 0);
        int dy=tBottom<quarry.Y ? quarry.Y-tBottom : (originY>qBottom ? originY-qBottom : 0);
        return Math.Max(dx,dy);
    }

    private static int OxTetherSideTier(int px,int py,int qcx,int qcy,int hubX,int hubY)
    {
        int vx=hubX-qcx, vy=hubY-qcy;
        if(vx==0 && vy==0)return 0;
        int dot=(px-qcx)*vx+(py-qcy)*vy;
        return dot>0 ? 0 : (dot==0 ? 1 : 2);
    }

    private bool SelectOxTetherSite(List<Building> own,StoneHaulSurvey survey,
        Func<int,int,bool> mineralReserved,Func<int,int,bool> reserved,
        Func<int,int,bool> candidateAllowed,Func<Building,int> oxNeed,out int x,out int y)
    {
        x=y=0;
        var allQuarries=own.Where(b=>b.Type==Quarry).ToList();
        var service=QuarryOxService(own);
        var quarries=allQuarries
            .Select(b=>new {site=b,served=Count(service,b.Id),need=oxNeed(b)})
            .Where(b=>b.served<b.need).OrderBy(b=>(double)b.served/b.need).ThenBy(b=>b.site.Id).ToList();
        var ownStockpiles=own.Where(b=>b.Type==Stockpile).ToList();
        var activeRing2=Ring2Layer ?? (shared!=null && shared.PlanStage>=2 ? shared : reservedOuter);
        foreach(var quarry in quarries) {
            int qcx=quarry.site.X+StoneHaulSurvey.QuarrySize/2;
            int qcy=quarry.site.Y+StoneHaulSurvey.QuarrySize/2;
            Building hub=ownStockpiles
                .OrderBy(b=>SupportDistance(qcx,qcy,b.X+2,b.Y+2)).ThenBy(b=>b.Id).FirstOrDefault() ?? home;
            int hubX=hub!=null ? hub.X+(hub.Type==Stockpile ? 2 : 3) : qcx;
            int hubY=hub!=null ? hub.Y+(hub.Type==Stockpile ? 2 : 3) : qcy;
            bool checkRingSide=activeRing2!=null;
            bool quarryInRing=checkRingSide && activeRing2.ContainsInterior(qcx,qcy,0);
            var candidates=new List<OxTetherCandidate>();
            for(int dx=-13;dx<=16;dx++)for(int dy=-13;dy<=16;dy++) {
                int px=quarry.site.X+dx, py=quarry.site.Y+dy;
                int originX=px-StoneHaulSurvey.TetherOriginOffset, originY=py-StoneHaulSurvey.TetherOriginOffset;
                if(!GameWorld.ContainsCoordinate(px,py) || !GameWorld.ContainsCoordinate(originX,originY))continue;
                int edgeDist=QuarryFootprintEdgeDistance(originX,originY,quarry.site);
                if(edgeDist<1 || SupportDistance(originX,originY,quarry.site.X,quarry.site.Y)>14)continue;
                if(mineralReserved(px,py) || reserved(px,py))continue;
                var nearest=NearestServedQuarry(allQuarries,originX,originY);
                if(nearest==null || nearest.Id!=quarry.site.Id)continue;
                int ringSideTier=checkRingSide && activeRing2.ContainsInterior(px,py,0)!=quarryInRing ? 1 : 0;
                int hubSideTier=OxTetherSideTier(px,py,qcx,qcy,hubX,hubY);
                int hubDist=Math.Abs(px-hubX)+Math.Abs(py-hubY);
                candidates.Add(new OxTetherCandidate {
                    X=px, Y=py, RingSideTier=ringSideTier, HubSideTier=hubSideTier,
                    EdgeDist=edgeDist, HubDist=hubDist
                });
            }
            candidates.Sort((a,b)=>{
                int cmp=a.RingSideTier.CompareTo(b.RingSideTier);
                if(cmp!=0)return cmp;
                cmp=a.HubSideTier.CompareTo(b.HubSideTier);
                if(cmp!=0)return cmp;
                cmp=a.EdgeDist.CompareTo(b.EdgeDist);
                if(cmp!=0)return cmp;
                cmp=a.HubDist.CompareTo(b.HubDist);
                if(cmp!=0)return cmp;
                cmp=a.X.CompareTo(b.X);
                return cmp!=0 ? cmp : a.Y.CompareTo(b.Y);
            });
            for(int i=0;i<candidates.Count;i++) {
                int px=candidates[i].X, py=candidates[i].Y;
                var nearest=quarry.site;
                if(candidateAllowed!=null && !candidateAllowed(px,py) || !survey.Tether(px,py,nearest))continue;
                x=px; y=py; return true;
            }
        }
        return false;
    }

    private bool FrontierOxSite(Plan plan,List<Building> own,List<Building> buildings,ref int x,ref int y)
    {
        var stockpileReserve=StockpileExpansionReserve(buildings,InnerLayer,mineralTerrain);
        var survey=SurveyStoneHaul(buildings,stockpileReserve);
        int ox,oy;
        if(!SelectOxTetherSite(own,survey,
            (px,py)=>FrontierMineralReserved(OxTether,px,py),
            (px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
                stockpileReserve.Contains(EstateCell(px,py)),
            (px,py)=>StoneHaulCandidate(plan,buildings,px,py,stockpileReserve),
            q=>QuarryOxNeed(q,own),out ox,out oy))return false;
        x=ox;y=oy;
        return true;
    }

    private const int FrontierWoodReserve=200;
    private int forgeCount,allyIronBuffer;
    private readonly int[] marketRequests=new int[(int)Goods.Count];

    private void SurveyFrontierMarket(List<Building> own,E.PlayStateReturnData* hud)
    {
        if(frontierName==null)return;
        forgeCount=own.Count(b=>b.Type==Armourer || b.Type==Blacksmith);
        Array.Clear(marketRequests,0,marketRequests.Length);
        foreach(int id in alliedLords) {
            if(hud->lord_alive[id-1]==0 || hud->teams[seat-1]<=0 || hud->teams[id-1]!=hud->teams[seat-1])continue;
            int good=hud->skirmish_player_requesting_type[id];
            if(good>(int)Goods.STORED_NULL && good<(int)Goods.Count)marketRequests[good]+=Math.Max(0,Math.Min(25,(int)hud->skirmish_player_requesting_amount[id]));
        }
    }

    private int FrontierIronReserve()
    {
        int forges=5*forgeCount;
        if(forgingForTeam)forges=Math.Max(10,forges);
        return forges+allyIronBuffer+marketRequests[GoodIron];
    }

    private int MarketBatch(E.PlayStateReturnData* hud,int good)
    {return hud->trade_sell_amounts[good]>0 ? hud->trade_sell_amounts[good] : 5;}

    private int MarketBuyBatch(E.PlayStateReturnData* hud,int good)
    {return hud->trade_buy_amounts[good]>0 ? hud->trade_buy_amounts[good] : MarketBatch(hud,good);}

    private bool CanExport(E.PlayStateReturnData* hud,int good,int reserve)
    {return hud->resources[good]>=reserve+MarketBatch(hud,good);}

    private int SurplusFood(E.PlayStateReturnData* hud, int sellFloorOverride = -1)
    {
        int baseTarget=specialty==FrontierLords.Specialty.Food ? 120 : 80;
        int foodFloor=Math.Max(FrontierBreadTarget(frontierName,baseTarget,hud->population),hud->population);
        if(frontierThreat>=5)foodFloor+=Math.Max(20,hud->population/3);
        if(sellFloorOverride>=0)foodFloor=sellFloorOverride;
        int request=0,best=0,surplus=0;
        for(int good=GoodBread;good<=GoodFruit;good++)request+=marketRequests[good];
        for(int good=GoodBread;good<=GoodFruit;good++) {
            int free=hud->resources[good]-marketRequests[good]-5;
            int batch=MarketBatch(hud,good);
            if(free>=batch && free>surplus && hud->total_food>=foodFloor+request+batch) {best=good;surplus=free;}
        }
        return best;
    }

    private int stockpileIronReliefUntil, lastStockpileRelievedGood;

    private static int GoodsYardSlotsUsed(E.PlayStateReturnData* hud)
    {
        if (hud == null) return 0;
        int wood = hud->resources[GoodWood];
        int stone = hud->resources[GoodStone];
        int iron = hud->resources[GoodIron];
        int wheat = hud->resources[GoodWheat];
        int flour = hud->resources[GoodFlour];
        int hops = hud->resources[GoodHops];
        int ale = hud->resources[GoodAle];
        int pitch = hud->resources[(int)Goods.STORED_PITCH_RAW];
        return (wood > 0 ? (wood + 47) / 48 : 0)
            + (stone > 0 ? (stone + 23) / 24 : 0)
            + (iron > 0 ? (iron + 15) / 16 : 0)
            + (wheat > 0 ? (wheat + 15) / 16 : 0)
            + (flour > 0 ? (flour + 15) / 16 : 0)
            + (hops > 0 ? (hops + 15) / 16 : 0)
            + (ale > 0 ? (ale + 15) / 16 : 0)
            + (pitch > 0 ? (pitch + 15) / 16 : 0);
    }

    private bool StockpileSaturatedForIron(E.PlayStateReturnData* hud)
    {
        if (hud == null || counts == null || Count(counts, IronMine) <= 0) return false;
        int totalSlots = Count(counts, Stockpile);
        if (totalSlots <= 0) return false;
        return GoodsYardSlotsUsed(hud) >= totalSlots && (hud->resources[GoodIron] % 16) == 0;
    }

    private bool StockpileIronSlotReserved(E.PlayStateReturnData* hud)
    {
        if (hud == null || counts == null || Count(counts, IronMine) <= 0) return false;
        int totalSlots = Count(counts, Stockpile);
        if (totalSlots <= 0) return false;
        return hud->game_time < stockpileIronReliefUntil && hud->resources[GoodIron] == 0 &&
            GoodsYardSlotsUsed(hud) + 1 >= totalSlots;
    }

    private bool StockpileBlockedForStoneBuy(E.PlayStateReturnData* hud, int buyBatch)
    {
        if (hud == null || counts == null) return false;
        if (StockpileSaturatedForIron(hud) || StockpileIronSlotReserved(hud)) return true;
        int totalSlots = Count(counts, Stockpile);
        if (totalSlots <= 0) return false;
        int usedSlots = GoodsYardSlotsUsed(hud);
        if (usedSlots >= totalSlots) return true;
        int curStone = hud->resources[GoodStone];
        int curStoneSlots = curStone > 0 ? (curStone + 23) / 24 : 0;
        int nextStone = curStone + Math.Max(1, buyBatch);
        int nextStoneSlots = (nextStone + 23) / 24;
        int postBuySlots = usedSlots - curStoneSlots + nextStoneSlots;
        if (postBuySlots > totalSlots) return true;
        if (Count(counts, IronMine) > 0 && (hud->resources[GoodIron] % 16) == 0 && postBuySlots >= totalSlots)
            return true;
        return false;
    }

    private int TryRelieveSaturatedStockpileForIron(E.PlayStateReturnData* hud, bool ironExported, bool woodExported,
        bool boughtHopsThisTick = false)
    {
        lastStockpileRelievedGood = 0;
        if (frontierName == null || hud == null || counts == null || Count(counts, Market) == 0) return 0;
        if (ironExported || !StockpileSaturatedForIron(hud)) return 0;
        bool expansionConstrained = lastStockpileExpansionFailed || Count(counts, Stockpile) <= 4 ||
            (stockpileSiteRetryAfter != null && stockpileSiteRetryAfter.Count > 0) ||
            (estateRetries != null && estateRetries.ContainsKey(Stockpile));
        if (!expansionConstrained) return 0;

        int wood = hud->resources[GoodWood];
        int stone = hud->resources[GoodStone];
        int wheat = hud->resources[GoodWheat];
        int flour = hud->resources[GoodFlour];
        int hops = hud->resources[GoodHops];
        int ale = hud->resources[GoodAle];
        int pitch = hud->resources[(int)Goods.STORED_PITCH_RAW];

        int woodSlots = wood > 0 ? (wood + 47) / 48 : 0;
        int stoneSlots = stone > 0 ? (stone + 23) / 24 : 0;
        int wheatSlots = wheat > 0 ? (wheat + 15) / 16 : 0;
        int flourSlots = flour > 0 ? (flour + 15) / 16 : 0;
        int hopsSlots = hops > 0 ? (hops + 15) / 16 : 0;
        int pitchSlots = pitch > 0 ? (pitch + 15) / 16 : 0;

        int pendingStone;
        ComputeFrontierStoneTarget(out pendingStone);
        int stoneFloor = layerBreachObserved
            ? Math.Max(24, Math.Min(48, pendingStone))
            : Math.Max(CastleServicePolicy.StoneReserve(Count(counts, StoneBarracks) > 0), Math.Min(20, pendingStone));
        bool hopsProtected = RawHopsProtectedFromSale(hud, boughtHopsThisTick);
        bool hopsUnused = !hopsProtected;
        int openInns = Count(counts, Inn);
        int aleCapForHopsRelief = Math.Max(10, openInns * 4);
        bool hopsReliefSafe = !boughtHopsThisTick &&
            (!hasHopsBuyClock || hud->game_time - lastHopsBuyClock >= HopsTradeCooldownTicks) &&
            (openInns == 0 || (!hopsProtected && ale >= 4) || ale >= aleCapForHopsRelief);
        bool foodSafe = hud->total_food >= 25;

        int pitchBatch = MarketBatch(hud, (int)Goods.STORED_PITCH_RAW);
        int hopsBatch = MarketBatch(hud, GoodHops);
        int woodBatch = MarketBatch(hud, GoodWood);
        int stoneBatch = MarketBatch(hud, GoodStone);
        int flourBatch = MarketBatch(hud, GoodFlour);
        int wheatBatch = MarketBatch(hud, GoodWheat);

        // Pass 1: Liquidate unused junk that releases a tile immediately, then strictly prefer
        // liquidating surplus Wood (wood > 48, 2+ tiles) ahead of Stone so stone is never dumped
        // while wood occupies multiple tiles. While Tier 1 perimeter is unsealed / CurtainWallStartDeferred,
        // also prefer freeing a surplus flour/wheat tile ahead of dipping into pre-seal stone (< 60).
        bool woodSurplusMultiTile = wood > 48 && wood - woodBatch >= CopperTimberFloor;
        bool curtainWallStarted = CurtainWallStarted(layerTerrain);
        bool preSealStoneProtected = !layerBreachObserved &&
            (FrontierCurtainStartDeferred(hud, curtainWallStarted) ||
             (FirstRingNeedsStoneSeal(shared != null, ringStage, enclosed, previousPerimeters.Count) &&
              (ringStage >= 1 || pendingStone > 0 || (curtain != null && curtain.Count > 0))));
        bool stoneCanRelieveNow = wood <= 48 && stone > 24 && !layerBreachObserved &&
            stone - stoneBatch >= stoneFloor && ((stone - stoneBatch + 23) / 24) < stoneSlots;
        int pick = 0;
        if (pitch > 0 && pitch <= pitchBatch)
            pick = (int)Goods.STORED_PITCH_RAW;
        else if (hopsUnused && hops > 0 && hops <= hopsBatch)
            pick = GoodHops;
        else if (!woodExported && woodSurplusMultiTile)
            pick = GoodWood;
        else if (woodExported && wood > 48)
            return 0;
        else if (stoneCanRelieveNow && (!preSealStoneProtected || stone >= 60 + stoneBatch))
            pick = GoodStone;
        else if (foodSafe && flour > 0 && (flour <= flourBatch || ((flour - flourBatch + 15) / 16) < flourSlots))
            pick = GoodFlour;
        else if (foodSafe && wheat > 0 && (wheat <= wheatBatch || ((wheat - wheatBatch + 15) / 16) < wheatSlots))
            pick = GoodWheat;
        else if (stoneCanRelieveNow)
            pick = GoodStone;
        else if (hops > 0 && hops <= hopsBatch && hopsReliefSafe)
            pick = GoodHops;

        // Pass 2: Drain the multi-tile stack closest to releasing its extra tile, or else the smallest
        // non-critical 1-tile stack (flour/wheat/unused hops/pitch) when 4 distinct 1-tile goods fill the yard.
        if (pick == 0) {
            if (pitch > 0) pick = (int)Goods.STORED_PITCH_RAW;
            else if (hopsUnused && hops > 0) pick = GoodHops;
            else if (!woodExported && woodSurplusMultiTile) pick = GoodWood;
            else {
                int bestGood = 0, bestRem = int.MaxValue;
                if (wood <= 48 && stone > 24 && !layerBreachObserved && stone - stoneBatch >= stoneFloor) {
                    int rem = ((stone - 1) % 24) + 1;
                    if (rem < bestRem) { bestRem = rem; bestGood = GoodStone; }
                }
                if (foodSafe && flourSlots >= 2) {
                    int rem = ((flour - 1) % 16) + 1;
                    if (rem < bestRem) { bestRem = rem; bestGood = GoodFlour; }
                }
                if (foodSafe && wheatSlots >= 2) {
                    int rem = ((wheat - 1) % 16) + 1;
                    if (rem < bestRem) { bestRem = rem; bestGood = GoodWheat; }
                }
                if (bestGood != 0) {
                    pick = bestGood;
                } else if (foodSafe) {
                    if (flour > 0 && (wheat <= 0 || flour <= wheat)) pick = GoodFlour;
                    else if (wheat > 0) pick = GoodWheat;
                }
                if (pick == 0 && hopsSlots > 0 && hopsReliefSafe)
                    pick = GoodHops;
                if (pick == 0 && pitchSlots > 0)
                    pick = (int)Goods.STORED_PITCH_RAW;
            }
        }

        if (pick == 0) return 0;
        playerOrders.Sell((Goods)pick);
        lastStockpileRelievedGood = pick;
        stockpileIronReliefUntil = hud->game_time + 400;
        if (pick == GoodHops) {
            lastHopsSellClock = hud->game_time;
            hasHopsSellClock = true;
        }
        return pick;
    }

    private bool ExportFrontierSurplus(E.PlayStateReturnData* hud, int sellFloorOverride = -1,
        bool allowFoodExport = true, int buyTriggerFloor = -1, int breadBuyTarget = -1, int breadPendingDebits = 0,
        bool boughtHopsThisTick = false)
    {
        if(frontierName==null || Count(counts,Market)==0)return false;
        frontierIronCrop=EvaluateFrontierIronCashCrop(hud);
        bool ironExported=false;
        if(frontierIronCrop.ShouldSellIron) {
            playerOrders.Sell(Goods.STORED_IRON_INGOTS);
            ironExported=true;
        }
        bool woodExported=false;
        bool emergencyWoodSale=ShouldEmergencySellWoodForFood(
            frontierName!=null, Count(counts,Market)>0,
            hud->total_food, hud->gold, hud->resources[GoodWood], MarketBatch(hud,GoodWood));
        if(CanExport(hud,GoodWood,FrontierWoodReserve+marketRequests[GoodWood]) || emergencyWoodSale) {
            playerOrders.Sell(Goods.STORED_WOOD_PLANKS);
            woodExported=true;
        }
        TryRelieveSaturatedStockpileForIron(hud,ironExported,woodExported,boughtHopsThisTick);
        if(!allowFoodExport)return false;
        int effectiveSellFloor=sellFloorOverride;
        if(buyTriggerFloor>=0) {
            int safeFloor=EconomyPolicy.ComputeSafeFoodSellFloor(effectiveSellFloor>=0 ? effectiveSellFloor : 0,buyTriggerFloor);
            if(effectiveSellFloor<safeFloor)effectiveSellFloor=safeFloor;
        }
        int food=SurplusFood(hud,effectiveSellFloor);
        if(food!=0) {
            int batch=MarketBatch(hud,food);
            int postSellFood=hud->total_food-batch;
            if(effectiveSellFloor>=0 && postSellFood<effectiveSellFloor)return false;
            if(buyTriggerFloor>=0) {
                int breadQuote=GoodBuyQuote(hud,Goods.STORED_FOOD_BREAD);
                int target=breadBuyTarget>=0 ? breadBuyTarget : (specialty==FrontierLords.Specialty.Food ? 120 : 80);
                if(ShouldBuyFrontierBread(frontierName,false,postSellFood,target,hud->population,hud->gold,
                    breadQuote,breadPendingDebits,buyTriggerFloor))
                    return false;
            }
            playerOrders.Sell((Goods)food);
            return true;
        }
        return false;
    }

    private void ObserveQuarryStoneOutput(int clock,int stoneProduced,int quarries)
    {
        if(quarries>0) {
            quarrySurveyMisses=0;
            if(!hasFirstQuarry) {
                hasFirstQuarry=true;
                firstQuarryClock=clock;
            }
        } else {
            hasFirstQuarry=false;
        }
        if(stoneProduced>observedStoneProduced) {
            observedStoneProduced=stoneProduced;
            quarryStoneDelivered=true;
            lastQuarryStoneClock=clock;
        } else if(stoneProduced<observedStoneProduced) {
            observedStoneProduced=stoneProduced;
            quarryStoneDelivered=false;
        }
    }

    private static bool QuarrySupplyViable(bool hasStoneDeposit,bool quarryDepositScanned,int quarryDepositCount,
        int quarries,bool quarryBuildPending,int quarrySurveyMisses,bool hasFirstQuarry,int firstQuarryClock,
        bool quarryStoneDelivered,int lastQuarryStoneClock,int clock)
    {
        bool hasQuarrySite=quarries>0 || quarryBuildPending ||
            (quarryDepositScanned ? quarryDepositCount>0 : hasStoneDeposit);
        if(!hasQuarrySite)return false;
        if(quarries==0) {
            if(quarryBuildPending)return true;
            if(quarrySurveyMisses>=2)return false;
            return clock<QuarryOpeningStallClock;
        }
        if(clock<QuarryOpeningStallClock)return true;
        if(quarryStoneDelivered) {
            int referenceClock=hasFirstQuarry ? Math.Max(firstQuarryClock,lastQuarryStoneClock) : lastQuarryStoneClock;
            return clock-referenceClock<QuarryHaulStallTicks;
        }
        return !hasFirstQuarry || clock-firstQuarryClock<QuarryStartupStallTicks;
    }

    private static bool StoneFoodEconomyReady(int bakeries,int orchards,int food,int population)
    {
        if(bakeries>=2)return true;
        return orchards>=3 && food>=Math.Max(35,population);
    }

    private static bool FirstRingNeedsStoneSeal(bool hasShared,int ringStage,bool enclosed,int previousPerimeterCount)
    {
        return hasShared && ringStage<=1 && !enclosed && previousPerimeterCount==0;
    }

    private static int FrontierStoneImportReserve(bool peaceful,int population,int food,int pressure,
        int inns,int bakeries,int orchards,bool hasShared,int ringStage,bool enclosed,
        int previousPerimeterCount,bool postPaid,int peaceEndClock,int clock,
        bool resourceStoneDemand,int resourceArmyReserve,bool quarrySupplyViable=false)
    {
        int reserve=StoneCashReserve(peaceful,population,food,pressure);
        bool firstRingNeedsSeal=FirstRingNeedsStoneSeal(hasShared,ringStage,enclosed,previousPerimeterCount);
        bool firstRingRescue=firstRingNeedsSeal && !quarrySupplyViable;
        bool foodReady=StoneFoodEconomyReady(bakeries,orchards,food,population);
        if(peaceful && (!foodReady || (inns==0 && !firstRingRescue)))
            reserve=Math.Max(reserve,900);
        if(peaceful && hasShared && ringStage>0 && !firstRingRescue) {
            // Once the first perimeter is sealed, expanding to outer rings, or backed by
            // viable quarry supply, finance long curtains from quarries until there is also
            // money for opening infrastructure and the army.
            reserve=Math.Max(reserve,1500+population*6);
        }
        if(peaceful && peaceEndClock>clock && peaceEndClock-clock<=9000 && postPaid)
            reserve=Math.Max(reserve,1500+population*8);
        if(resourceStoneDemand && pressure==0)
            reserve=Math.Max(reserve,resourceArmyReserve);
        return reserve;
    }

    private static bool RecentQuarryStoneDelivery(int quarries,bool quarryStoneDelivered,
        int lastQuarryStoneClock,int clock)
    {
        return quarries>0 && quarryStoneDelivered &&
            clock>=lastQuarryStoneClock && clock-lastQuarryStoneClock<QuarryHaulStallTicks;
    }

    private bool FrontierCurtainStartDeferred(E.PlayStateReturnData* hud, bool curtainWallStarted)
    {
        if (frontierName == null || hud == null || curtain == null || curtain.Count == 0) return false;
        var read = layerTerrain ?? Terrain;
        var stairCells = CurtainStairCells();
        int unbuiltGates = curtain.Count(s => IsStoneGateMapper(s.Mapper) && !s.Confirmed &&
            (lastSurveyBuildings == null || !LayerGatePresent(s, lastSurveyBuildings)));
        int unbuiltWalls = curtain.Count(s => s.Mapper == WallMapper && !s.TowerAccess && !s.Confirmed &&
            !stairCells.Contains(s.X * GameWorld.NativeWidth + s.Y) &&
            !StandingWall(read(s.X, s.Y)) && !TeamEnclosure.NaturalBarrier(read(s.X, s.Y)));
        int remainingPeace = peaceActive && peaceEndClock > hud->game_time ? peaceEndClock - hud->game_time : 0;
        int baseReserve = !layerBreachObserved ? CastleServicePolicy.StoneReserve(Count(counts, StoneBarracks) > 0) : 0;
        int availableStone = Math.Max(0, hud->resources[GoodStone] - baseReserve);
        return CurtainWallStartDeferred(true, peaceActive, remainingPeace, layerBreachObserved,
            curtainWallStarted, availableStone, unbuiltGates, unbuiltWalls, Count(counts, Stockpile));
    }

    private static int PreWallStoneExportReserve(bool peaceful,int peaceEndClock,int clock,
        int threat,bool hasBreach,bool curtainWallStarted,int quarries,bool quarryStoneDelivered,
        int lastQuarryStoneClock,bool hasBarracks,int gold,int marketRequest)
    {
        if(!peaceful || threat>0 || hasBreach || curtainWallStarted ||
            !RecentQuarryStoneDelivery(quarries,quarryStoneDelivered,lastQuarryStoneClock,clock) ||
            gold>=1000)
            return int.MaxValue;
        if(peaceEndClock>0 && peaceEndClock-clock<=24000)
            return int.MaxValue;
        // Preserve at least the 60-stone CurtainWallStartDeferred seal threshold plus barracks
        // stone reserve so early quarries finish walls before converting true excess into gold.
        return CastleServicePolicy.StoneReserve(hasBarracks)+60+marketRequest;
    }

    private bool HasFundedUnbuiltCurtainBlockingTower(E.PlayStateReturnData* hud,List<Building> own)
    {
        if(curtain==null || hud==null || own==null)return false;
        bool hasBarracks=own.Any(b=>b.Type==StoneBarracks);
        bool hasArmoury=own.Any(b=>b.Type==Armoury);
        int reserve=CastleServicePolicy.StoneReserve(hasBarracks);
        for(int i=0;i<curtain.Count;i++) {
            var s=curtain[i];
            if(!CastleTowerMapper(s.Mapper) || s.Confirmed || s.Tries>=6)continue;
            if(!IsCurtainBlockingTower(s) || IsTowerStanding(s,own))continue;
            bool basic=IsBasicLookoutDefenseSite(s,own);
            bool funded=CastleServicePolicy.OptionalDefenseFunded(hasBarracks,hasArmoury,hud->gold,hud->total_food,basic) ||
                (hasBarracks && hasArmoury && hud->gold>=200 && hud->total_food>=20);
            if(funded && hud->resources[GoodStone]<CurtainSiteStoneCost(s.Mapper)+reserve)
                return true;
        }
        return false;
    }

    private bool TradeFrontierStone(int tick,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || Count(counts,Market)==0 || tick<nextStoneTrade)return false;
        var peacePhase=CurrentPeacePhase(hud);
        bool peaceBoomP0=PeacePhasePolicy.IsStoneBuyFrozen(peacePhase);
        int pendingStone;
        int stone=hud->resources[GoodStone],target=Math.Max(frontierStoneTarget,ComputeFrontierStoneTarget(out pendingStone));
        int quarries=Count(counts,Quarry);
        bool foodEmergency=hud->total_food<25 && hud->gold<160;
        int liquidReserve=target+marketRequests[GoodStone];
        int exportReserve=liquidReserve+(foodEmergency ? 0 : 10);
        bool curtainWallStarted=CurtainWallStarted(layerTerrain);
        bool curtainDeferred=FrontierCurtainStartDeferred(hud,curtainWallStarted);
        bool firstRingNeedsSeal=FirstRingNeedsStoneSeal(shared!=null,ringStage,enclosed,previousPerimeters.Count);
        bool tier1Unsealed=firstRingNeedsSeal && (ringStage>=1 || pendingStone>0 || (curtain!=null && curtain.Count>0));
        bool recentPreWallQuarry=peaceActive && frontierThreat==0 && !layerBreachObserved &&
            !curtainWallStarted && !curtainDeferred && !tier1Unsealed &&
            RecentQuarryStoneDelivery(quarries,quarryStoneDelivered,lastQuarryStoneClock,hud->game_time) &&
            (peaceEndClock<=0 || peaceEndClock-hud->game_time>24000);
        int barracksStoneReserve=CastleServicePolicy.StoneReserve(Count(counts,StoneBarracks)>0);
        bool p0QuarrySurplusSale=false;
        if(peaceBoomP0 && !foodEmergency && !layerBreachObserved && !curtainWallStarted &&
            shared!=null && !enclosed && RecentQuarryStoneDelivery(quarries,quarryStoneDelivered,lastQuarryStoneClock,hud->game_time)) {
            // Peace Boom (P0): keep the pre-bell Ring 1 + priority-tower stone reserve (~95 stone,
            // or current R1 target) ready for P1 while exporting excess quarry stone (+35g / 5) to snowball eco!
            int r1Target=shared.Ring1Info!=null
                ? Math.Max(shared.Ring1Info.BaseWallStone,shared.Ring1Info.PriorityTowerStone)
                : target;
            int p0Reserve=PeacePhasePolicy.ComputeP0StoneExportReserve(r1Target,Count(counts,StoneBarracks)>0,marketRequests[GoodStone]);
            exportReserve=p0Reserve;
            p0QuarrySurplusSale=true;
        } else if(!foodEmergency && (curtainDeferred || tier1Unsealed)) {
            // Protect at least the 60+ stone curtain-start reserve and full wall/tower target
            // while Tier 1 perimeter is unsealed or CurtainWallStartDeferred is active.
            int sealProtectedReserve=barracksStoneReserve+60+marketRequests[GoodStone];
            if(sealProtectedReserve>exportReserve)exportReserve=sealProtectedReserve;
        } else {
            int preWallReserve=PreWallStoneExportReserve(peaceActive,peaceEndClock,hud->game_time,
                frontierThreat,layerBreachObserved,curtainWallStarted,quarries,quarryStoneDelivered,
                lastQuarryStoneClock,Count(counts,StoneBarracks)>0,hud->gold,marketRequests[GoodStone]);
            if(preWallReserve<exportReserve)exportReserve=preWallReserve;
        }
        bool allowStoneExport=foodEmergency || p0QuarrySurplusSale || (!curtainDeferred && (recentPreWallQuarry || stoneSupplySurveyed));
        if(allowStoneExport && CanExport(hud,GoodStone,exportReserve)) {
            playerOrders.Sell(Goods.STORED_STONE_BLOCKS);nextStoneTrade=tick+300;return true;
        }
        // Peace Boom (P0): freeze stone purchases (0 gold spent buying stone while rem > FortifyLead).
        if(peaceBoomP0 && !layerBreachObserved)return false;
        // Wartime Bread emergency cash floor: never spend gold on non-critical stone buys while Market stands and food <= 20.
        if(WartimeBreadEmergencyCashFloor(hud)>0)return false;
        if(!layerBreachObserved && IsSharedUnionCurtainThrottled(tick,hud,false))return false;
        if(!layerBreachObserved && IsRing2CurtainThrottled(hud,false,false))return false;
        if(!layerBreachObserved && IsRing3CurtainThrottled(hud,false,false))return false;
        if(quarries>0) {
            quarrySurveyMisses=0;
            if(!hasFirstQuarry) {
                hasFirstQuarry=true;
                firstQuarryClock=hud->game_time;
            }
        } else {
            hasFirstQuarry=false;
        }
        List<int> quarryDeposits=null;
        bool quarryDepositScanned=deposits!=null && deposits.TryGetValue(Quarry,out quarryDeposits);
        bool quarryBuildPending=settlementRequests!=null && settlementRequests.ContainsKey(Quarry);
        bool quarrySupplyViable=QuarrySupplyViable(frontierStone,quarryDepositScanned,
            quarryDeposits==null ? 0 : quarryDeposits.Count,quarries,quarryBuildPending,
            quarrySurveyMisses,hasFirstQuarry,firstQuarryClock,quarryStoneDelivered,
            lastQuarryStoneClock,hud->game_time);
        bool postPaid=peaceActive && frontierEarlyPost!=null && frontierEarlyPost.All(site=>site.Confirmed);
        bool firstRingRescue=firstRingNeedsSeal && !quarrySupplyViable;
        int buyBatch=MarketBuyBatch(hud,GoodStone);
        // Use quarried stone for the next curtain once the first firing post is paid and
        // the initial perimeter is sealed or backed by viable quarry supply.
        bool breachStoneEmergency=layerBreachObserved && stone<15 && hud->total_food>=25 && hud->popularity>=50;
        if(!breachStoneEmergency && (stone>=target-5 || hud->total_food<30 || hud->popularity<50) ||
            StockpileBlockedForStoneBuy(hud,buyBatch) ||
            !breachStoneEmergency && postPaid && !firstRingRescue && stone>=15 && hud->gold<1500)return false;
        bool preQuarryCapActive=peaceActive && firstRingNeedsSeal && quarrySupplyViable && !quarryStoneDelivered;
        bool fundingBlockingTower=!enclosed && HasFundedUnbuiltCurtainBlockingTower(hud,lastSurveyOwn);
        if(preQuarryCapActive && !(peacePhase==PeaceMacroPhase.P1_PreBellFortify && fundingBlockingTower) &&
            preQuarryFirstRingStoneBought+buyBatch>PreQuarryFirstRingStoneCap)return false;
        bool resourceDemand=resourcePerimeter!=null && FrontierResourceStoneDemand>0;
        int resourceReserve=resourceDemand ? ResourceArmyCashReserve(hud) : 0;
        int reserve=FrontierStoneImportReserve(peaceActive,hud->population,hud->total_food,frontierThreat,
            Count(counts,Inn),Count(counts,Bakery),Count(counts,Orchard),shared!=null,ringStage,enclosed,
            previousPerimeters.Count,postPaid,peaceEndClock,hud->game_time,resourceDemand,resourceReserve,
            quarrySupplyViable);
        if(fundingBlockingTower && !recentPreWallQuarry && peacePhase==PeaceMacroPhase.P1_PreBellFortify)
            reserve=Math.Min(reserve,350);
        if(breachStoneEmergency)reserve=Math.Min(reserve,250);
        // Keep pre-wall stone exports (gold < 1000) and stone imports strictly disjoint while
        // quarries are actively delivering pre-wall stone, preventing sell-buy-sell ping-pong.
        if(recentPreWallQuarry)reserve=Math.Max(reserve,1200);
        int stoneQuote=GoodBuyQuote(hud,Goods.STORED_STONE_BLOCKS);
        int availableGold=hud->gold-PendingGoldDebits(hud->game_time);
        if(availableGold>reserve+Math.Max(100,stoneQuote) &&
            TryBuyFrontierGoods(hud,Goods.STORED_STONE_BLOCKS,reserve)) {
            if(preQuarryCapActive)preQuarryFirstRingStoneBought+=buyBatch;
            nextStoneTrade=tick+300;
            if(tick-lastStoneTradeLog>=2400) {
                Log(tick,"Buying stone for unfinished defenses while preserving "+reserve+" gold.");
                lastStoneTradeLog=tick;
            }
            return true;
        }
        // The ordinary market pass can liquidate surplus for the next stone purchase.
        return false;
    }

    private bool frontierIron, frontierStone;
    private int frontierFarmland,nextWorkshopAudit,workshopOpened,workshopAuditType;
    private HashSet<int> ownFletchers=new HashSet<int>();
    private HashSet<int> ownPoleturners=new HashSet<int>();

    private bool RunWorkshopOrder(int tick,E.PlayStateReturnData* hud)
    {
        if(workshopOpened==0)return false;
        int age=tick-workshopOpened;
        if(age==3 && workshopAuditType==Fletcher && hud->in_structure_type==Fletcher &&
            ownFletchers!=null && ownFletchers.Contains(hud->in_structure)) {
            Goods targetWeapon=frontierRangedComp.FletcherMakesBows ? Goods.STORED_BOWS : Goods.STORED_CROSSBOWS;
            if(hud->weapon_being_made_next!=(int)targetWeapon)
                playerOrders.SetNextWeaponMade(hud->in_structure,targetWeapon);
        } else if(age==3 && workshopAuditType==Poleturner && hud->in_structure_type==Poleturner &&
            ownPoleturners!=null && ownPoleturners.Contains(hud->in_structure) &&
            hud->weapon_being_made_next!=GoodPikes) {
            playerOrders.SetNextWeaponMade(hud->in_structure,Goods.STORED_PIKES);
        }
        if(age>=6) {
            playerOrders.CloseBuilding();
            workshopOpened=0;
            workshopAuditType=0;
        }
        return true;
    }

    private bool CheckFletcher(int tick,List<Building> own,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || tick<nextWorkshopAudit || orderPhase!=0 || drawing!=null || closeKeep!=0 ||
            frontierThreat>=6)return false;
        nextWorkshopAudit=tick+2200;
        ownFletchers=new HashSet<int>(own.Where(b=>b.Type==Fletcher).Select(b=>b.Id));
        ownPoleturners=new HashSet<int>(own.Where(b=>b.Type==Poleturner).Select(b=>b.Id));
        bool needFletcher=ownFletchers.Count>0 &&
            (frontierRangedComp.FletcherMakesBows ? hud->resources[GoodBows]<20 : hud->resources[GoodCrossbows]<20);
        if(needFletcher) {
            playerOrders.OpenBuilding(Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP,Enums.InBuildingModes.INSIDE_FLETCHERS_WORKSHOP);
            workshopAuditType=Fletcher;
            workshopOpened=tick;return true;
        }
        if(ownPoleturners.Count>0 && hud->resources[GoodPikes]<15) {
            playerOrders.OpenBuilding(Enums.eStructs.STRUCT_POLETURNERS_WORKSHOP,Enums.InBuildingModes.INSIDE_POLETURNERS_WORKSHOP);
            workshopAuditType=Poleturner;
            workshopOpened=tick;return true;
        }
        return false;
    }


    private bool FrontierEconomyActive {
        get {return frontierName!=null && peaceMinutes>=10;}
    }

    private Plan[] FrontierBuildPlans(List<Building> buildings = null)
    {
        if(frontierProduction!=null) return frontierProduction;
        // Read the actual deposits before choosing a supply chain. Sampling at four
        // tiles keeps this initial survey small enough for each independent helper,
        // and filtering oasis samples by reachable keep ground excludes cross-lake
        // unreachable farmland from inflating ImportWheat / MajorityArchers thresholds.
        var baseRead=layerTerrain ?? Terrain;
        var tileCache=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=EstateCell(px,py);
            E.LogicDebugInfo cached;
            if(!tileCache.TryGetValue(cell,out cached))tileCache[cell]=cached=baseRead(px,py);
            return cached;
        };
        var world=buildings ?? lastSurveyBuildings;
        var closedGates=closedWorkerGates!=null ? (IEnumerable<int>)closedWorkerGates.Keys : null;
        var innerOasis=new HashSet<int>();
        int maxInnerDist=0;
        for(int dx=-96;dx<=96;dx+=4) for(int dy=-96;dy<=96;dy+=4) {
            int px=home.X+dx, py=home.Y+dy;
            if(!GameWorld.ContainsCoordinate(px,py))continue;
            var tile=read(px,py);
            frontierIron|=tile.town_iron>0 || (tile.logic_layer & StoneHaulSurvey.IronFlag)!=0;
            frontierStone|=tile.town_stone_value>0 || (tile.logic_layer & StoneHaulSurvey.StoneFlag)!=0;
            if(tile.town_oasis>0 && tile.path_connection_layer>0 &&
                (world==null || WithinKeepEstate(home,world,px,py))) {
                innerOasis.Add(EstateCell(px,py));
                int d=Math.Max(Math.Abs(dx),Math.Abs(dy));
                if(d>maxInnerDist)maxInnerDist=d;
            }
        }
        if(innerOasis.Count>0) {
            int bfsRadius=Math.Min(180,Math.Max(120,maxInnerDist+48));
            var reachable=ReachableKeepGroundWithinSteps(home,bfsRadius,MaxFarmWalkSteps,world,closedGates,read,innerOasis);
            foreach(int cell in innerOasis) {
                if(reachable.Contains(cell)) frontierFarmland++;
            }
        }
        // On arid/river maps where reachable fertile oasis clusters sit past 96 tiles, widen
        // the farmland survey outward while still requiring keep-connected ground reachability.
        if(frontierFarmland<8) {
            var outerOasis=new HashSet<int>();
            for(int dx=-180;dx<=180;dx+=4) for(int dy=-180;dy<=180;dy+=4) {
                if(Math.Abs(dx)<=96 && Math.Abs(dy)<=96)continue;
                int px=home.X+dx, py=home.Y+dy;
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                var tile=read(px,py);
                if(tile.town_oasis>0 && tile.path_connection_layer>0 &&
                    (world==null || WithinKeepEstate(home,world,px,py))) {
                    outerOasis.Add(EstateCell(px,py));
                }
            }
            if(outerOasis.Count>0) {
                var reachableOuter=ReachableKeepGroundWithinSteps(home,180,MaxFarmWalkSteps,world,closedGates,read,outerOasis);
                foreach(int cell in outerOasis) {
                    if(reachableOuter.Contains(cell)) frontierFarmland++;
                }
            }
        }
        bool orchard=specialty==FrontierLords.Specialty.Food;
        int iron=frontierIron ? (specialty==FrontierLords.Specialty.Armour ? 10 : 8) : 0;
        int stone=frontierStone ? frontierIron ? (specialty==FrontierLords.Specialty.Siege ? 6 : 4) : 8 : 0;
        // Bread is the primary food backbone (~13x more food per oasis tile than Orchards);
        // dry-ground Mills and Bakeries remain planned even on zero-grass maps for Raw Wheat imports.
        int wheat=frontierFarmland>=24 ? (orchard ? 9 : 8) : frontierFarmland>0 ? 3 : 0;
        int apples=frontierFarmland>=24 ? (orchard ? 16 : 9) : frontierFarmland>0 ? 8 : 0;
        int dairies=frontierFarmland>=24 ? 12 : frontierFarmland>=8 ? 3 : 0;
        var production=new List<Plan> {
            new Plan("granary",1,16),new Plan("market",1,20),new Plan("inn",EconomyPolicy.MaxInns,30),
            new Plan("post",1,22),new Plan("stockade",1,22),
            new Plan("stockpile",12,24),new Plan("hovel",30,50),
            new Plan("woodcutter",FrontierMaxWoodcutterCap,60),
            new Plan("iron",iron,100),new Plan("quarry",stone,95),new Plan("ox",2*stone,40),
            new Plan("wheat",wheat,85),new Plan("mill",Math.Max(2,wheat>=6 ? 2 : 1),30),
            new Plan("bakery",Math.Max(8,3*wheat),34),
            new Plan("hops",frontierFarmland>0 ? 4 : 0,85),new Plan("brewer",4,32),
            new Plan("hunter",EconomyPolicy.MaxHunters,48),
            new Plan("dairy",dairies,80),
            new Plan("tanner",frontierFarmland>=28 ? EconomyPolicy.MaxLeatherTanners : frontierFarmland>=16 ? 2 : frontierFarmland>=8 ? 1 : 0,34),
            new Plan("orchard",apples,85)
        };
        production.AddRange(new[]{new Plan("armoury",1,26),new Plan("barracks",1,22)});
        production.Add(new Plan("fletcher",specialty==FrontierLords.Specialty.Armour ? 4 : 2,30));
        if(specialty==FrontierLords.Specialty.Armour) {
            production.Add(new Plan("poleturner",1,33));
            production.Add(new Plan("armourer",2,33));
        }
        frontierProduction=production.ToArray();
        Log(0,frontierName+" production survey: iron "+frontierIron+", stone "+frontierStone+
            ", fertile samples "+frontierFarmland+", wheat farms "+wheat+".");
        return frontierProduction;
    }

    private const int CopperTimberFloor = 40;
    private bool lastCopperProvisionBread;

    private static int MapperWoodCost(Enums.eMappers mapper)
    {
        int wood=0,stone=0,iron=0,pitch=0,gold=0;
        GameData.getStructureMapperCosts((int)mapper,ref wood,ref stone,ref iron,ref pitch,ref gold);
        return Math.Max(0,wood);
    }

    private static int MapperGoldCost(Enums.eMappers mapper)
    {
        int wood=0,stone=0,iron=0,pitch=0,gold=0;
        GameData.getStructureMapperCosts((int)mapper,ref wood,ref stone,ref iron,ref pitch,ref gold);
        return Math.Max(0,gold);
    }

    private static int CopperMissingRecruitWoodCost(bool needsFirstPost)
    {
        return needsFirstPost ? MapperWoodCost(Enums.eMappers.MAPPER_BARRACKS_WOOD) : 0;
    }

    private static int CopperTimberWoodTarget(bool needsFirstPost)
    {
        return Math.Max(CopperTimberFloor+6,CopperTimberFloor+CopperMissingRecruitWoodCost(needsFirstPost));
    }

    private static bool InnResourcesReady(bool first,int population,int gold,int wood)
    {
        return population>=(first?22:55) && gold>=(first?250:600) && wood>=20;
    }

    private static bool FrontierInnResourcesReady(int existingInns,int population,int gold,int wood)
    {
        if(existingInns>=EconomyPolicy.InnGoal(population))return false;
        return gold>=(existingInns==0 ? 250 : 400) && wood>=20;
    }

    private static bool CopperTimberProtectionWindow(int peaceEndClock,int clock,bool firstRegularHireObserved)
    {
        // Keep Copper's opening timber protection active from 6,000 ticks before the peace bell
        // straight across the bell until the first paid ordinary hire completes.
        return peaceEndClock>0 && !firstRegularHireObserved && clock>=peaceEndClock-6000;
    }

    private bool CopperTimberProtected(int clock)
    {
        return CopperTimberProtectionWindow(peaceEndClock,clock,firstRegularHireObserved);
    }

    private static bool CopperTimberBuildAllowed(string lord,int type,int woodCost,int existingCount,
        bool timberDelivered,bool timberStalled,bool protectedWindow,int wood,bool needsFirstPost=false)
    {
        if(lord!="The Copper Rider" || !timberDelivered || (!timberStalled && !protectedWindow))return true;
        if(woodCost<=0)return true;
        // Rebuilding a missing sole woodcutter, granary, or market stays unblocked for recovery;
        // every other timber-consuming build (ordinary or castle-service) must leave >= 40 wood,
        // and while Copper still lacks its first mercenary post before first hire, non-recruiting
        // builds also preserve the post's native wood cost so recovery reaches a legal build.
        if(existingCount==0 && (type==Woodcutter || type==Granary || type==Market))return true;
        // Outside the pre-bell/pre-first-hire protection window, if local timber has stalled and
        // wood is already below the 40-wood reserve floor (e.g., 0m-peace open-desert grove depletion),
        // allow spending 3 wood on another woodcutter hut to restore timber production.
        if(!protectedWindow && timberStalled && type==Woodcutter && wood<CopperTimberFloor && wood>=woodCost)return true;
        int floor=CopperTimberFloor;
        if(needsFirstPost && !(existingCount==0 && (type==MercenaryPost || type==BedouinStockade)))
            floor+=CopperMissingRecruitWoodCost(true);
        return wood-woodCost>=floor;
    }

    private bool CopperTimberBuildAllowed(Plan plan,E.PlayStateReturnData* hud)
    {
        if(frontierName!="The Copper Rider")return true;
        bool protectedWindow=CopperTimberProtected(hud->game_time);
        bool needsFirstPost=!firstRegularHireObserved && Count(counts,MercenaryPost)==0;
        return CopperTimberBuildAllowed(frontierName,plan.Type,MapperWoodCost(plan.Building.Mapper),
            Count(counts,plan.Type),timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            protectedWindow,hud->resources[GoodWood],needsFirstPost);
    }

    private static bool FrontierEstateExpansionAllowed(int type, int existingCount, int totalFood, int population,
        int gold, int wood, bool hasDefenseBuildings, bool localTimberHealthy, bool buyingWood, bool peaceActive,
        bool zeroPeace = false, bool zeroWoodStalled = false)
    {
        if (type == Woodcutter) {
            if (zeroWoodStalled && existingCount >= WoodcutterZeroWoodStalledCap) return false;
            if (existingCount >= FrontierMaxWoodcutterCap) return false;
            if (existingCount >= FrontierBaseWoodcutterCap)
                return localTimberHealthy && !buyingWood && hasDefenseBuildings && gold >= 800 && wood < 40;
            int baseWoodGate = zeroPeace ? 6 : 4;
            if (existingCount >= baseWoodGate && gold < FrontierExpansionCashReserve && (localTimberHealthy || wood >= 15))
                return false;
            return true;
        }
        bool foodTight = totalFood < Math.Max(30, population);
        int cashFloor = peaceActive ? FrontierExpansionCashReserve : 500;
        if (type == Orchard) {
            int baseOrchardGate = zeroPeace ? 5 : 3;
            if (existingCount < baseOrchardGate || (foodTight && existingCount < 4)) return true;
            if (gold < cashFloor) return false;
            if (existingCount >= 5)
                return gold >= FrontierHeavyExpansionCashReserve && hasDefenseBuildings && !buyingWood;
            return true;
        }
        if (type == WheatFarm) {
            if (existingCount < 2 || (foodTight && existingCount < 3)) return true;
            if (gold < cashFloor) return false;
            if (existingCount >= 4)
                return gold >= FrontierHeavyExpansionCashReserve && hasDefenseBuildings && !buyingWood;
            return true;
        }
        if (type == DairyFarm) {
            if (existingCount < 2 || (foodTight && existingCount < 3)) return true;
            if (gold < cashFloor) return false;
            if (existingCount >= 4)
                return gold >= FrontierHeavyExpansionCashReserve && hasDefenseBuildings && !buyingWood;
            return true;
        }
        if (type == Bakery) {
            if (existingCount < 3 || (foodTight && existingCount < 4)) return true;
            if (gold < cashFloor) return false;
            if (existingCount >= 8)
                return gold >= FrontierHeavyExpansionCashReserve && hasDefenseBuildings && !buyingWood;
            return true;
        }
        if (type == Mill && existingCount >= 1)
            return foodTight || gold >= cashFloor;
        if (type == Brewer && existingCount >= 2)
            return gold >= cashFloor;
        if (type == HopsFarm && existingCount >= 1)
            return gold >= cashFloor;
        if (type == Garden)
            return gold >= FrontierHeavyExpansionCashReserve && hasDefenseBuildings;
        return true;
    }

    private Plan[] ActiveBuildPlanTable()
    {
        if (frontierProduction != null && frontierProduction.Length > 0) return frontierProduction;
        if (!FrontierEconomyActive) return BuildForRush ? openingPlans : StockCrossbows ? armedPlans : plans;
        return null;
    }

    private bool HasBuildPlanGoal(int type)
    {
        var activePlans = ActiveBuildPlanTable();
        if (activePlans == null || activePlans.Length == 0) return false;
        for (int i = 0; i < activePlans.Length; i++) {
            if (activePlans[i].Type == type && activePlans[i].Goal > 0) return true;
        }
        return false;
    }

    private bool HasActiveOpeningFarmPlan()
    {
        if (frontierFarmland <= 0) return false;
        var activePlans = ActiveBuildPlanTable();
        if (activePlans == null || activePlans.Length == 0) return true;
        return HasBuildPlanGoal(WheatFarm) || HasBuildPlanGoal(Orchard);
    }

    private static bool OpeningFarmWoodReserveBlocks(int type, int existingCount, int activeFarms,
        bool hasFarmPlan, int wood)
    {
        if (activeFarms > 0 || !hasFarmPlan || wood > 30) return false;
        return (type == Hovel || type == Woodcutter) && existingCount >= 3;
    }

    private bool NeedsEssentialOpeningWoodBuilding(E.PlayStateReturnData* hud)
    {
        var activePlans = ActiveBuildPlanTable();
        bool hasPlans = activePlans != null && activePlans.Length > 0;
        if (frontierFarmland > 0 && Count(counts, WheatFarm) + Count(counts, Orchard) == 0 &&
            (!hasPlans || HasBuildPlanGoal(WheatFarm) || HasBuildPlanGoal(Orchard)))
            return true;
        bool fletcherRelevant = Count(counts, Armoury) > 0 || !peaceActive ||
            FrontierPeaceRemainingTicks(hud) <= PriorityFirstFletcherPeaceLeadTicks ||
            (hud != null && hud->game_time >= 2400);
        if (fletcherRelevant && Count(counts, Fletcher) == 0 && (!hasPlans || HasBuildPlanGoal(Fletcher)))
            return true;
        if (Count(counts, Mill) == 0 && (!hasPlans || HasBuildPlanGoal(Mill)) &&
            (Count(counts, WheatFarm) > 0 || FrontierMillAllowedByBreadPlan()))
            return true;
        if (Count(counts, Bakery) == 0 && (!hasPlans || HasBuildPlanGoal(Bakery)) &&
            (Count(counts, Mill) > 0 || FrontierBakeryAllowedWithoutMill()))
            return true;
        if (hud != null && hud->resources[GoodWood] < 10 &&
            SettlementBuildPolicy.NeedsHousing(hud->population, hud->housing_cap))
            return true;
        return false;
    }

    private bool FrontierBuildAllowed(Plan plan,E.PlayStateReturnData* hud)
    {
        if(frontierName!=null) {
            int activeOpeningFarms = Count(counts, WheatFarm) + Count(counts, Orchard);
            if(OpeningFarmWoodReserveBlocks(plan.Type, Count(counts, plan.Type), activeOpeningFarms,
                HasActiveOpeningFarmPlan(), hud->resources[GoodWood]))
                return false;
            bool hasDefense=Count(counts,StoneBarracks)>0 || Count(counts,MercenaryPost)>0 || Count(counts,BedouinStockade)>0;
            bool localTimberHealthy=workforce!=null && workforce.TimberStaffed &&
                timberOutput!=null && timberOutput.Delivered && !timberOutput.Stalled(hud->game_time);
            if(!FrontierEstateExpansionAllowed(plan.Type,Count(counts,plan.Type),hud->total_food,hud->population,
                hud->gold,hud->resources[GoodWood],hasDefense,localTimberHealthy,frontierBuyingWood,peaceActive,
                peaceMinutes==0,ShouldCapStalledZeroWoodWoodcutters(hud->game_time)))
                return false;
        }
        if(!FrontierEconomyActive) return true;
        if(plan.Goal==0) return false;
        if(closeWorkforceThreat>=7 && (plan.Type==MercenaryPost || plan.Type==BedouinStockade) && Count(counts,plan.Type)==0)return true;
        if(!CopperTimberBuildAllowed(plan,hud))return false;
        if(plan.Type==Inn) {
            if(!FrontierInnResourcesReady(Count(counts,Inn),hud->population,hud->gold,hud->resources[GoodWood]))return false;
        }
        if(plan.Type==Brewer) {
            if(Count(counts,Inn)==0 || frontierAleDecision.TargetBreweries<=Count(counts,Brewer) ||
                hud->total_food<25 || (Count(counts,Market)==0 && Count(counts,HopsFarm)==0))
                return false;
        }
        if(plan.Type==HopsFarm) {
            if(Count(counts,Inn)==0 || frontierAleDecision.TargetHopsFarms<=Count(counts,HopsFarm) ||
                hud->total_food<25 || frontierThreat>=6)
                return false;
        }
        if(plan.Type==Mill && Count(counts,WheatFarm)==0 && hud->resources[GoodWheat]==0 && !FrontierMillAllowedByBreadPlan())
            return false;
        if(plan.Type==Bakery && Count(counts,Mill)==0 && hud->resources[GoodFlour]<=3 && !FrontierBakeryAllowedWithoutMill())
            return false;
        if(!peaceActive && hud->total_food<20 && plan.Type!=Granary && plan.Type!=Market &&
            plan.Type!=Orchard && plan.Type!=WheatFarm && plan.Type!=Mill && plan.Type!=Bakery &&
            plan.Type!=Hunter && plan.Type!=Stockpile &&
            !workforce.FirstFoodOrTimber(plan.Type) &&
            !(plan.Type==Hovel && SettlementBuildPolicy.NeedsHousing(hud->population,hud->housing_cap)))return false;
        // Core IronMine #1 for military/economy supply is allowed when deposit & wood (20w) cover the mine,
        // even while buyingWood is active; strict wood-surplus gating stays on IronMine #2+ and cash-crop export.
        if(plan.Type==IronMine) {
            frontierIronCrop=EvaluateFrontierIronCashCrop(hud);
            bool coreMine1=EconomyPolicy.CanBuildCoreIronMine(frontierIron,Count(counts,IronMine),
                hud->resources[GoodWood],hud->total_food,frontierThreat);
            if(!coreMine1 && !frontierIronCrop.ShouldBuildIronMine)return false;
        }
        // Let the food and export workers earn the workshops' construction budget,
        // and coordinate Dairy Farm + Tanner scaling with oasis availability & Dairy-to-Tanner ratio.
        if(plan.Type==DairyFarm || plan.Type==Tanner) {
            frontierRangedComp=EvaluateFrontierRangedComposition(hud);
            frontierLeatherSupply=EvaluateFrontierLeatherSupply(hud,frontierRangedComp);
            if(plan.Type==DairyFarm) {
                bool foodNeedsDairy=frontierFoodMix.DairyFarms>Count(counts,DairyFarm);
                if((!foodNeedsDairy && !frontierLeatherSupply.AllowBuildDairy) || hud->population<30 || hud->total_food<25)
                    return false;
            } else if(!frontierLeatherSupply.AllowBuildTanner || hud->total_food<35) {
                return false;
            }
        }
        // Policy 4A no-iron workshop sourcing gate via single-GoodWood EvaluateWeaponOrder:
        // Poleturner (Q>=10) & Armourer (Q>=15) allowed in peace (!buyingWood) when horizon/upfront/Full<Buy pass;
        // Blacksmith skipped on no-iron maps in favor of 80g Arab Swordsmen; War/Short Peace prefers Merc+buy.
        if(plan.Type==Poleturner || (!frontierIron && (plan.Type==Armourer || plan.Type==Blacksmith))) {
            if(Count(counts,Armoury)==0 || hud->total_food<35 || hud->population<35)return false;
            WeaponWorkshopKind kind=plan.Type==Poleturner ? WeaponWorkshopKind.Poleturner
                : plan.Type==Armourer ? WeaponWorkshopKind.Armourer : WeaponWorkshopKind.Blacksmith;
            lastWeaponOrder=EvaluateFrontierWeaponOrder(kind,hud);
            if(lastWeaponOrder.Action!=WeaponSourceAction.Forge)return false;
        }
        // The first armoury and barracks must be affordable in a settlement
        // that never banks 1,400 gold. Barracks construction consumes stone.
        // Schedule Fletcher #1 (and missing Armoury #1) during early peace (<= 14,000t) or 0m peace
        // as soon as baseline food + stockpile + woodcutters are online, without waiting for 600g/45pop.
        // When wood stock is high (>= 80) and ranged weapon stocks are depleted,
        // scale Fletchers in P0/P1/P2 without waiting for 600g peacetime cash.
        bool priorityFirstFletcher=IsPriorityFirstFletcherWindow(hud) &&
            (plan.Type==Fletcher || (plan.Type==Armoury && Count(counts,Armoury)==0));
        bool woodSurplusFletcher=plan.Type==Fletcher && hud->resources[GoodWood]>=80 && RangedWeaponsDepleted(hud);
        bool militarySite=plan.Type==Armoury || plan.Type==StoneBarracks || plan.Type==Fletcher ||
            (frontierIron && (plan.Type==Armourer || plan.Type==Blacksmith));
        int operatingCash=priorityFirstFletcher ? 150
            : plan.Type==StoneBarracks ? 200
            : plan.Type==Armoury ? 300
            : woodSurplusFletcher ? (!peaceActive && hud->resources[GoodWood]>=100 ? 200 : 250)
            : 600;
        int minFood=(priorityFirstFletcher || woodSurplusFletcher) ? 20 : 35;
        int minPop=priorityFirstFletcher ? 16 : woodSurplusFletcher ? 28 : 45;
        if(militarySite && (hud->gold<operatingCash || hud->total_food<minFood || hud->population<minPop))return false;
        if(plan.Type==Bakery && hud->resources[GoodFlour]<8) {
            bool allowAridFlour=frontierBreadPlan.Mode==ManufacturingMode.BuyFlourAndBake && Count(counts,Market)>0;
            bool allowAridWheat=(frontierBreadPlan.Mode==ManufacturingMode.BuyRawAndCraft ||
                frontierBreadPlan.Mode==ManufacturingMode.Hybrid || frontierFoodMix.ImportWheat) &&
                Count(counts,Market)>0 && Count(counts,Mill)>0;
            int maxBakeries=allowAridFlour
                ? Math.Max(1,frontierBreadPlan.TargetWorkshops)
                : allowAridWheat
                    ? Math.Max(2,Math.Max(frontierFoodMix.Bakeries,frontierBreadPlan.TargetWorkshops))
                    : Math.Max(2,Math.Max(frontierFoodMix.Bakeries,3*Count(counts,WheatFarm)));
            if(Count(counts,Bakery)>=maxBakeries)return false;
        }
        return true;
    }

    private bool FrontierGrowthReady(E.PlayStateReturnData* hud)
    {
        if(!FrontierEconomyActive)return true;
        // Expand when the town can pay for new workplaces after setting aside
        // defense and supplies. An unclosed curtain already throttles outer rings.
        int reserve=StoneCashReserve(peaceActive,hud->population,hud->total_food,frontierThreat);
        int investment=450+150*growthStage;
        return hud->gold>=reserve+investment && hud->total_food>=65;
    }

    private int nextWheatPurchase;
    private const int EmergencyFoodTriggerAtOrBelow = 10;
    private const int EmergencyFoodDoubleBuyMinGold = 100;
    private const int WartimeBreadEmergencyFoodAtOrBelow = 30;
    private const int WartimeBreadEmergencyMinGoldFloor = 55;
    private const int EmergencyWoodSellFoodAtOrBelow = 25;
    private const int EmergencyWoodSellGoldBelow = 60;
    private const int EmergencyWoodSellAbove = 45;
    private const int EmergencyWoodSellMinRemaining = 35;
    private const int WartimeLiquidityTaxMinPopularity = 95;
    private const int WartimeLiquidityTaxMaxGold = 100;
    private const int PriorityFirstFletcherPeaceLeadTicks = 14000;
    private bool hasEmergencyFoodBuyTick;
    private int lastEmergencyFoodBuyTick;
    private int lastEmergencyFoodSpentGold;

    private static bool ShouldEmergencySellWoodForFood(bool isFrontier, bool hasMarket,
        int food, int gold, int wood, int woodBatch = 5)
    {
        if (!isFrontier || !hasMarket || food > EmergencyWoodSellFoodAtOrBelow ||
            gold >= EmergencyWoodSellGoldBelow || wood <= EmergencyWoodSellAbove)
            return false;
        int batch = woodBatch > 0 ? woodBatch : 5;
        return wood - batch >= EmergencyWoodSellMinRemaining;
    }

    private static int WartimeLiquidityTaxFloor(bool isFrontier, bool peaceActive,
        int popularity, int gold, int food, int currentTax)
    {
        if (!isFrontier || peaceActive || popularity < WartimeLiquidityTaxMinPopularity ||
            gold >= WartimeLiquidityTaxMaxGold)
            return 0;
        int clampedCurrent = Math.Max(0, Math.Min(11, currentTax));
        int desired = (popularity >= 98 && (food <= WartimeBreadEmergencyFoodAtOrBelow || gold < 60)) ? 5 : 4;
        int stepped = EconomyPolicy.StepTaxRate(clampedCurrent, desired);
        return Math.Max(4, Math.Min(desired, stepped));
    }

    private static int WartimeBreadEmergencyCashFloor(bool isFrontier, bool peaceActive,
        bool hasMarket, int food, int breadQuote)
    {
        if (!isFrontier || peaceActive || !hasMarket || food > WartimeBreadEmergencyFoodAtOrBelow)
            return 0;
        return Math.Max(WartimeBreadEmergencyMinGoldFloor, Math.Max(0, breadQuote));
    }

    private int WartimeBreadEmergencyCashFloor(E.PlayStateReturnData* hud)
    {
        if (hud == null || counts == null) return 0;
        return WartimeBreadEmergencyCashFloor(frontierName != null, peaceActive,
            Count(counts, Market) > 0, hud->total_food, GoodBuyQuote(hud, Goods.STORED_FOOD_BREAD));
    }

    private static bool IsPriorityFirstFletcherWindow(bool isFrontier, int fletchers,
        int stockpiles, int granaries, int woodcutters, int foodBuildings,
        int totalFood, bool peaceActive, int peaceRemainingTicks)
    {
        if (!isFrontier || fletchers > 0) return false;
        if (stockpiles <= 0 || granaries <= 0 || woodcutters <= 0) return false;
        bool baselineFood = foodBuildings > 0 || totalFood >= 20;
        if (!baselineFood) return false;
        return !peaceActive || peaceRemainingTicks <= PriorityFirstFletcherPeaceLeadTicks;
    }

    private bool IsPriorityFirstFletcherWindow(E.PlayStateReturnData* hud)
    {
        int foodBuildings = Count(counts, Orchard) + Count(counts, WheatFarm) +
            Count(counts, DairyFarm) + Count(counts, Hunter) + Count(counts, Bakery);
        return IsPriorityFirstFletcherWindow(frontierName != null, Count(counts, Fletcher),
            Count(counts, Stockpile), Count(counts, Granary), Count(counts, Woodcutter),
            foodBuildings, hud != null ? hud->total_food : 0, peaceActive,
            FrontierPeaceRemainingTicks(hud));
    }

    // The native HUD expresses one displayed monthly happiness point in
    // units of 25. Delegate tax bracket selection to EconomyPolicy.
    private static readonly int[] TaxHappiness = EconomyPolicy.TaxHappiness;

    private static int FrontierTax(E.PlayStateReturnData* hud)
    {
        int current=Math.Max(0,Math.Min(11,(int)hud->tax_rate));
        int nonTax25=hud->upcoming_total_popularity-hud->tax_popularity;
        int target;
        bool targetMet;
        int fc25;
        EconomyPolicy.SolveTaxForNonTaxHappiness(hud->population,hud->popularity,nonTax25,hud->gold,
            out target,out targetMet,out fc25);
        return EconomyPolicy.StepTaxRate(current,target);
    }

    private void SetFrontierTax(int tick,E.PlayStateReturnData* hud,RationTaxDecision? decision=null)
    {
        if(tick<nextTax || home==null || orderPhase!=0 || drawing!=null)return;
        int current=Math.Max(0,Math.Min(11,(int)hud->tax_rate));
        int tax=FrontierTax(hud);
        if(decision.HasValue) {
            var dec=decision.Value;
            int decStep=EconomyPolicy.StepTaxRate(current,dec.TaxRate);
            if(dec.Ration<hud->rationing) {
                tax=Math.Min(tax,decStep);
            } else if(dec.Ration==hud->rationing) {
                tax=decStep;
            }
        }
        // Wartime liquidity tax: when popularity >= 95 and gold < 100, never sit at taxRate=3 (0% tax)
        // while starving for Bread/economy cash; apply a modest positive tax step (-2 / -4).
        int liquidityTax=WartimeLiquidityTaxFloor(frontierName!=null,peaceActive,hud->popularity,hud->gold,hud->total_food,current);
        if(liquidityTax>tax) tax=liquidityTax;
        // P1 Pre-Bell Readiness: ensure enough free peasants arrive before war bell for instant roof garrison recruitment.
        if(IsPeacePreBellFortify(hud) && hud->peasants_available_for_troops<PeacePhasePolicy.PeaceReadinessMinPeasants &&
            hud->popularity<85 && tax>3)
            tax=3;
        if(hud->tax_rate==tax)return;
        playerOrders.OpenKeep(home);
        proposedTax=tax;closeKeep=tick+5;
        nextTax=tick+(tax>hud->tax_rate ? 1200 : 300);
    }


    private static int FrontierEquipmentFoodFloor(string lord,bool peaceful,int foodTarget,int population)
    {
        return peaceful && lord=="The Copper Rider" ? Math.Max(foodTarget,population) : 35;
    }

    private static int FrontierLeatherFoodFloor(string lord,bool peaceful,int foodTarget,int population,
        int crossbows,int leather,int reserveFloor)
    {
        int standard=FrontierEquipmentFoodFloor(lord,peaceful,foodTarget,population);
        if(crossbows>leather) {
            int strandedFloor=Math.Max(35,reserveFloor);
            if(strandedFloor<standard)return strandedFloor;
        }
        return standard;
    }

    private static int FrontierBreadTarget(string lord,int foodTarget,int population)
    {
        return lord=="The Copper Rider" ? Math.Max(foodTarget,population+5) : foodTarget;
    }

    private static int FrontierBreadBudget(string lord,int food,int population)
    {
        // Keep Copper's operating bread buffer slightly above population so a long haul
        // gap cannot pin stock below FrontierFoodServed's population floor at any town size.
        int buffer=lord=="The Copper Rider" ? Math.Max(40,population+5) : 40;
        return food<20 ? 40 : food<buffer ? 200 : 2200;
    }

    private static int GoodBuyQuote(E.PlayStateReturnData* hud,Goods good)
    {
        int quote=hud==null ? 0 : (int)hud->trade_buy_costs[(int)good];
        if(quote>0)return quote;
        return EconomyPolicy.DefaultBuyQuote((int)good);
    }

    private bool TryBuyFrontierGoods(E.PlayStateReturnData* hud,Goods good,int operatingFloor=0,bool allowEmergency=false)
    {
        if(!Food((int)good)) {
            int wartimeBreadFloor=WartimeBreadEmergencyCashFloor(hud);
            if(wartimeBreadFloor>0) {
                int quote=GoodBuyQuote(hud,good);
                int available=hud->gold-PendingGoldDebits(hud->game_time);
                if(available-quote<wartimeBreadFloor)return false;
                if(wartimeBreadFloor>operatingFloor)operatingFloor=wartimeBreadFloor;
            }
        }
        if(frontierName=="The Copper Rider" &&
            !CopperCanSpend(hud,GoodBuyQuote(hud,good),operatingFloor,allowEmergency))
            return false;
        playerOrders.Buy(good);
        return true;
    }

    private static bool ShouldEmergencyBuyFrontierFood(bool hasMarket,bool hasGranary,
        int food,int gold,int breadQuote,int pendingGoldDebits)
    {
        if(!hasMarket || !hasGranary)return false;
        if(food>EmergencyFoodTriggerAtOrBelow)return false;
        int quote=Math.Max(0,breadQuote);
        int available=gold-Math.Max(0,pendingGoldDebits);
        return available>=Math.Max(40,quote) && available-quote>=0;
    }

    private bool TryEmergencyBuyFrontierFood(int tick,E.PlayStateReturnData* hud,
        int basePendingDebits,ref int runSpentGold)
    {
        if(frontierName==null || hud==null || (hasEmergencyFoodBuyTick && lastEmergencyFoodBuyTick==tick))return false;
        bool missingGranary=hadGranary && Count(counts,Granary)==0;
        bool hasGranary=Count(counts,Granary)>0 && !missingGranary;
        if(Count(counts,Market)==0 || !hasGranary)return false;
        int breadQuote=GoodBuyQuote(hud,Goods.STORED_FOOD_BREAD);
        int pendingDebits=Math.Max(PendingGoldDebits(hud->game_time),basePendingDebits+runSpentGold);
        if(!ShouldEmergencyBuyFrontierFood(true,true,hud->total_food,hud->gold,breadQuote,pendingDebits))
            return false;
        int spentHere=0;
        if(!TryBuyFrontierGoods(hud,Goods.STORED_FOOD_BREAD,0,true))return false;
        spentHere+=breadQuote;
        runSpentGold+=breadQuote;
        // When food <= 10 with gold >= 100 (e.g. sparse/raided farms on Bow Ridge), pair Bread
        // with a 2nd distinct food lot (Cheese/Fruit) so food recovers immediately above 10
        // and popularity/recruitment never collapses to 0 food.
        if(hud->gold-Math.Max(0,pendingDebits)>=EmergencyFoodDoubleBuyMinGold) {
            Goods secondFood=hud->resources[GoodCheese]<=hud->resources[GoodFruit]
                ? Goods.STORED_FOOD_CHEESE : Goods.STORED_FOOD_FRUIT;
            int secondQuote=GoodBuyQuote(hud,secondFood);
            int availAfterBread=LiveAvailableGold(hud,basePendingDebits,runSpentGold);
            if(secondQuote>0 && availAfterBread>=Math.Max(40,secondQuote) &&
                TryBuyFrontierGoods(hud,secondFood,0,true)) {
                spentHere+=secondQuote;
                runSpentGold+=secondQuote;
            }
        }
        hasEmergencyFoodBuyTick=true;
        lastEmergencyFoodBuyTick=tick;
        lastEmergencyFoodSpentGold=spentHere;
        return true;
    }

    private static bool ShouldBuyFrontierBread(string lord,bool missingGranary,int food,int foodTarget,
        int population,int gold,int breadQuote=40,int pendingGoldDebits=0,int maxBuyFood=-1)
    {
        int target=FrontierBreadTarget(lord,foodTarget,population);
        if(maxBuyFood>=0 && maxBuyFood<target)target=maxBuyFood;
        if(missingGranary || food>=target)return false;
        int budget=FrontierBreadBudget(lord,food,population);
        if(lord!="The Copper Rider")
            return food<=EmergencyFoodTriggerAtOrBelow
                ? gold-Math.Max(0,pendingGoldDebits)>=Math.Max(budget,Math.Max(0,breadQuote))
                : gold>budget;
        int quote=Math.Max(0,breadQuote);
        if(food<20) {
            // Deliberate famine emergency policy: allow bread below the 200-gold operating
            // reserve while still respecting pending debits and the native purchase quote.
            return gold-pendingGoldDebits>=Math.Max(budget,quote) &&
                gold-pendingGoldDebits-quote>=0;
        }
        return gold-pendingGoldDebits-quote>=budget;
    }

    private static bool ShouldBuyFrontierWood(string lord,bool missingGranary,bool hasStockpile,
        bool timberStaffed,bool timberDelivered,bool timberStalled,bool protectedWindow,
        int wood,int gold,int food,int population,bool needsFirstPost=false,
        int woodQuote=20,int pendingGoldDebits=0,bool openingTimberStartup=false,bool needCoreIronMineWood=false)
    {
        int quote=Math.Max(0,woodQuote);
        if(wood<5 && missingGranary) {
            if(lord!="The Copper Rider")return gold>=30;
            return gold-pendingGoldDebits>=Math.Max(30,quote) && gold-pendingGoldDebits-quote>=0;
        }
        // Recover Copper's stockpile above FrontierTimberServed's 40-wood stall floor (with margin for
        // hovels/orchards, or for Copper's missing first mercenary post) once staffed woodcutters have
        // delivered and either stall or enter the pre-bell/pre-first-hire window, keeping food service
        // and the 200-gold post-debit operating cash reserve ahead of wood.
        bool foodSafe=food>=Math.Max(25,population);
        if(lord=="The Copper Rider" && hasStockpile && timberStaffed && timberDelivered &&
            (timberStalled || protectedWindow) && foodSafe) {
            int target=CopperTimberWoodTarget(needsFirstPost);
            int operatingFloor=wood<CopperTimberFloor || needsFirstPost ? WorkforceBudget.OperatingCashReserve : 230;
            return wood<target && gold-pendingGoldDebits-quote>=operatingFloor;
        }
        // Align wood purchasing with OpeningTimberStartupBuildAllowed's and core IronMine #1's 20-wood floor
        // while local timber has not yet established flowing supply, preventing a wood=15..19 deadband.
        int buyFloor=(openingTimberStartup || needCoreIronMineWood) && hasStockpile && !missingGranary ? 20 : 15;
        if(lord=="The Copper Rider")
            return wood<buyFloor && gold-pendingGoldDebits-quote>=280;
        return wood<buyFloor && gold-pendingGoldDebits>300;
    }

    private static bool ShouldEmergencyBuyFrontierWood(bool hasMarket,bool hasStockpile,bool missingGranary,
        int wood,int gold,int food,int breadQuote,int woodQuote,int pendingGoldDebits,
        bool essentialOpeningBuildingNeeded,bool woodStagnant,bool topUpActive)
    {
        if(!hasMarket || !hasStockpile || missingGranary)return false;
        if(!essentialOpeningBuildingNeeded || !woodStagnant)return false;
        int triggerFloor=topUpActive ? EmergencyWoodRecoverTarget : EmergencyWoodTriggerBelow;
        if(wood>=triggerFloor)return false;
        int quote=Math.Max(0,woodQuote);
        int available=gold-Math.Max(0,pendingGoldDebits);
        int starvationReserve=food<20 ? Math.Max(40,Math.Max(0,breadQuote)) : 0;
        int minCash=Math.Max(EmergencyWoodMinGold+starvationReserve,quote+starvationReserve);
        return available>=minCash && available-quote>=starvationReserve;
    }

    private static void SelectFrontierProvisionOrders(string lord,bool wantWood,bool wantBread,
        int food,int population,ref bool lastProvisionBread,out bool buyWood,out bool buyBread)
    {
        if(lord!="The Copper Rider") {
            buyWood=wantWood;
            buyBread=wantBread;
            return;
        }
        if(wantWood && wantBread) {
            // Stagger Copper's wood and bread buys across separate 50-tick economy turns so
            // receipts stay isolated and cash cannot double-spend below the operating reserve.
            bool pickBread=food<Math.Max(25,population) || !lastProvisionBread;
            buyBread=pickBread;
            buyWood=!pickBread;
            lastProvisionBread=pickBread;
            return;
        }
        buyWood=wantWood;
        buyBread=wantBread;
        if(buyBread || buyWood)lastProvisionBread=buyBread;
    }

    private int LiveAvailableGold(E.PlayStateReturnData* hud, int basePendingDebits, int runSpentGold)
    {
        if (hud == null) return 0;
        int livePending = PendingGoldDebits(hud->game_time);
        int committed = Math.Max(livePending, basePendingDebits + runSpentGold);
        return Math.Max(0, hud->gold - committed);
    }

    private bool TryBuyManufacturingLot(E.PlayStateReturnData* hud, Goods good, int reserveFloor,
        int basePendingDebits, ref int runSpentGold)
    {
        if (hud == null) return false;
        int quote = GoodBuyQuote(hud, good);
        int floor = Math.Max(WorkforceBudget.OperatingCashReserve, reserveFloor);
        int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
        if (quote <= 0 || avail - quote < floor) return false;
        if (!TryBuyFrontierGoods(hud, good, floor, false)) return false;
        runSpentGold += quote;
        return true;
    }

    private double FrontierLocalFarmFoodMo(E.PlayStateReturnData* hud)
    {
        if (counts == null) return foodProdMo;
        if (Count(counts, WheatFarm) > 0) return foodProdMo;
        // On zero-WheatFarm arid maps, live ObserveFoodProduction includes Bread baked from
        // imported Flour/Wheat; exclude that imported Bread so Double Rations prices it honestly.
        if (!foodProdSeeded && foodProdMo > 1e-9) return foodProdMo;
        return Count(counts, DairyFarm) * EconomyPolicy.DairyCheesePerMo
            + Count(counts, Orchard) * EconomyPolicy.OrchardApplesPerMo
            + (localDeer > 0 ? Count(counts, Hunter) * EconomyPolicy.HunterMeatPerMo : 0.0);
    }

    private DoubleRationsDecision EvaluateFrontierDoubleRations(
        E.PlayStateReturnData* hud, int base25, int availableGold, bool warOrThreat,
        int legW, int allyFoodReq, int copperFloor, int breadQuote, int breadSellLot,
        int flourQuote, int wheatQuote)
    {
        double horizonMo = FrontierEconomyHorizonMonths(hud);
        double drHorizon = Math.Max(1.0, Math.Min(6.0, horizonMo));
        int mills = Count(counts, Mill);
        int bakeries = Count(counts, Bakery);
        double localFoodMo = FrontierLocalFarmFoodMo(hud);
        return EconomyPolicy.EvaluateDoubleRations(
            hud->population, hud->popularity, base25, hud->total_food, availableGold,
            hud->rationing, localFoodMo, drHorizon, warOrThreat, legW,
            mills > 0, bakeries > 0, bakeries, mills, allyFoodReq, copperFloor,
            WorkforceBudget.OperatingCashReserve, breadQuote, breadSellLot,
            flourQuote, wheatQuote, ActiveObservedFearPosture(hud));
    }

    private bool RawHopsProtectedFromSale(E.PlayStateReturnData* hud, bool boughtHopsThisTick)
    {
        if (boughtHopsThisTick) return true;
        if (hud != null && hasHopsBuyClock && hud->game_time - lastHopsBuyClock < HopsTradeCooldownTicks)
            return true;
        if (hud != null && hasHopsNeededClock && hud->game_time - lastHopsNeededClock < HopsTradeCooldownTicks)
            return true;
        if (counts != null && Count(counts, Brewer) > 0) return true;
        if (frontierAleDecision.TargetBreweries > 0) return true;
        if (settlementRequests != null && settlementRequests.ContainsKey(Brewer)) return true;
        if (frontierAleDecision.Mode == AleSupplyMode.BuyRawHopsAndBrew ||
            frontierAleDecision.Mode == AleSupplyMode.Hybrid)
            return true;
        if (hasLastAleMode &&
            (lastAleMode == AleSupplyMode.BuyRawHopsAndBrew || lastAleMode == AleSupplyMode.Hybrid) &&
            counts != null && Count(counts, Inn) > 0)
            return true;
        if (counts != null && Count(counts, HopsFarm) > 0 && Count(counts, Inn) > 0)
            return true;
        return false;
    }

    private bool CanSellFrontierRawHops(E.PlayStateReturnData* hud, bool boughtHopsThisTick)
    {
        if (hud == null || hud->resources[GoodHops] <= 0) return false;
        if (boughtHopsThisTick) return false;
        if (hasHopsBuyClock && hud->game_time - lastHopsBuyClock < HopsTradeCooldownTicks)
            return false;
        if (!RawHopsProtectedFromSale(hud, boughtHopsThisTick))
            return true;
        bool localOnlyStable = frontierAleDecision.Mode == AleSupplyMode.LocalOnly &&
            (!hasLastAleMode || lastAleMode == AleSupplyMode.LocalOnly);
        if (localOnlyStable && counts != null &&
            CanExport(hud, GoodHops, Math.Max(15, Count(counts, Brewer) * 5) + marketRequests[GoodHops]))
            return true;
        return false;
    }

    private bool RunFrontierAleSupply(int tick, E.PlayStateReturnData* hud,
        int basePendingDebits, ref int runSpentGold)
    {
        bool boughtHopsThisTick = false;
        if (hud != null && hud->total_food <= EmergencyFoodTriggerAtOrBelow) return false;
        int openInns = Count(counts, Inn);
        if (openInns <= 0) return false;

        AleModeDecision aleDec = frontierAleDecision;
        int stockAle = hud->resources[GoodAle];
        int stockHops = hud->resources[GoodHops];
        int breweries = Count(counts, Brewer);
        int hopsFarms = Count(counts, HopsFarm);
        double demandAleMo = openInns * EconomyPolicy.DefaultInnAleDemandPerMo;
        int hopsQuote = GoodBuyQuote(hud, Goods.STORED_RAW_HOPS);

        // 1. Bridging / Direct Ale: NEVER let open Inns run dry during the 1.245m Brewery lead
        //    or 8.0m Hops Farm ramp (or while waiting for Brewery #1 to finish construction).
        bool needBridgeAle = aleDec.NeedsBridgingAleLot ||
            ((aleDec.Mode == AleSupplyMode.BuyRawHopsAndBrew || aleDec.Mode == AleSupplyMode.Hybrid) &&
                breweries == 0 && stockAle < Math.Max(2, openInns));
        bool needBuyAleMode = aleDec.Mode == AleSupplyMode.BuyAle && stockAle < Math.Max(3, openInns * 2);
        if ((needBridgeAle || needBuyAleMode) && tick >= nextAlePurchase)
        {
            if (TryBuyManufacturingLot(hud, Goods.STORED_FOOD_ALE, WorkforceBudget.OperatingCashReserve,
                basePendingDebits, ref runSpentGold))
            {
                nextAlePurchase = tick + (stockAle == 0 ? 150 : 250);
            }
        }

        // 2. Raw Hops lot-5 (75g/5) top-ups for standing Breweries in BuyRawHopsAndBrew (B) or Hybrid (C).
        if (breweries > 0 && (aleDec.Mode == AleSupplyMode.BuyRawHopsAndBrew || aleDec.Mode == AleSupplyMode.Hybrid))
        {
            bool hopsRamped = IsHopsFarmRamped(hud->game_time);
            double localHopsMo = hopsRamped ? hopsFarms * EconomyPolicy.DefaultHopsPerFarmMo : 0.0;
            double hopsDeficitMo = Math.Max(0.0, demandAleMo - localHopsMo);
            bool needHopsForMode = aleDec.Mode == AleSupplyMode.BuyRawHopsAndBrew ||
                aleDec.HopsLotsToBuy > 0 || stockAle <= Math.Max(2, openInns);
            int aleStockCap = Math.Max(10, openInns * 4);
            bool hopsCooldownBlocked = hasHopsSellClock && hud->game_time - lastHopsSellClock < HopsTradeCooldownTicks;
            bool hopsSlotHeldForIron = lastStockpileRelievedGood == GoodHops || StockpileIronSlotReserved(hud) ||
                (StockpileSaturatedForIron(hud) && stockHops == 0 && stockAle >= Math.Max(2, openInns));
            if (needHopsForMode && hopsDeficitMo > 1e-9 && stockAle < aleStockCap &&
                !hopsCooldownBlocked && !hopsSlotHeldForIron)
            {
                int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
                lastHopsTopUp = EconomyPolicy.ComputeHybridDeficitTopUpLot5(
                    stockHops, breweries, 1.0, hopsDeficitMo, hopsQuote, avail, WorkforceBudget.OperatingCashReserve);
                if (lastHopsTopUp.ShouldBuy && tick >= nextHopsPurchase &&
                    TryBuyManufacturingLot(hud, Goods.STORED_RAW_HOPS, WorkforceBudget.OperatingCashReserve,
                        basePendingDebits, ref runSpentGold))
                {
                    nextHopsPurchase = tick + 250;
                    lastHopsBuyClock = hud->game_time;
                    hasHopsBuyClock = true;
                    boughtHopsThisTick = true;
                }
            }
        }
        return boughtHopsThisTick;
    }

    private HybridTopUpDecision EvaluateFrontierLeatherHybridTopUp(
        E.PlayStateReturnData* hud, int leatherStock, int foodTarget, int availGold,
        out int hybridLeatherGoal, out bool hybridEligible)
    {
        hybridLeatherGoal = peaceActive ? Math.Max(15, hud != null ? hud->population / 4 : 0) : 10;
        hybridEligible = false;
        if (hud == null || counts == null || Count(counts, Armoury) == 0 || Count(counts, StoneBarracks) == 0)
            return default(HybridTopUpDecision);
        int hybridLeatherFood = FrontierLeatherFoodFloor(frontierName, peaceActive, foodTarget, hud->population,
            hud->resources[GoodCrossbows], leatherStock, lastEconomyDecision.ResFlr);
        if (hud->total_food < hybridLeatherFood || frontierRangedComp.FletcherMakesBows ||
            !(frontierRangedComp.ScaleDairyTanner || frontierRangedComp.AllowGoldRichTowerCrossbows))
            return default(HybridTopUpDecision);
        int xbowFletchers = Count(counts, Fletcher);
        if (xbowFletchers <= 0)
            return default(HybridTopUpDecision);
        double localLeatherMo = Count(counts, Tanner) > 0
            ? Math.Min(Count(counts, Tanner) * EconomyPolicy.DefaultTannerLeatherPerMo,
                IsDairyFarmRamped(hud->game_time) ? Count(counts, DairyFarm) * EconomyPolicy.DefaultDairyLeatherPerMo : 0.0)
            : 0.0;
        double leatherDeficitMo = Math.Max(0.0, xbowFletchers * 1.5 - localLeatherMo);
        if (leatherDeficitMo <= 1e-9)
            return default(HybridTopUpDecision);
        hybridEligible = true;
        int leatherQuote = GoodBuyQuote(hud, Goods.STORED_LEATHER_ARMOUR);
        return EconomyPolicy.ComputeHybridDeficitTopUpLot5(
            leatherStock, xbowFletchers, 1.0, leatherDeficitMo, leatherQuote, availGold, WorkforceBudget.OperatingCashReserve);
    }

    private bool CanExportFrontierLeather(E.PlayStateReturnData* hud, int bowReserve, bool famine, int foodTarget, int availGold)
    {
        if (hud == null) return false;
        int leather = hud->resources[GoodLeatherArmour];
        int crossbows = hud->resources[GoodCrossbows];
        int sellBatch = MarketBatch(hud, GoodLeatherArmour);
        int postSaleLeather = leather - sellBatch;
        if (postSaleLeather < 0) return false;

        int supplyGoal = frontierRangedComp.Mode == RangedCompositionMode.MajorityArchers
            ? (frontierRangedComp.AllowGoldRichTowerCrossbows ? frontierRangedComp.PriorityTowerCrossbowSlots : crossbows)
            : (peaceActive ? Math.Max(15, hud->population / 4) : 10);
        int sellRevenue = hud->trade_sell_costs[GoodLeatherArmour] > 0 ? hud->trade_sell_costs[GoodLeatherArmour] : 60;
        int hybridGoal;
        bool hybridEligible;
        HybridTopUpDecision postSaleHybrid = EvaluateFrontierLeatherHybridTopUp(
            hud, postSaleLeather, foodTarget, availGold + sellRevenue, out hybridGoal, out hybridEligible);

        int activeBuyThreshold = crossbows;
        if (counts != null && Count(counts, Armoury) > 0 && Count(counts, StoneBarracks) > 0)
        {
            if (frontierRangedComp.ScaleDairyTanner || frontierRangedComp.AllowGoldRichTowerCrossbows)
                activeBuyThreshold = Math.Max(activeBuyThreshold, supplyGoal);
            if (hybridEligible)
                activeBuyThreshold = Math.Max(activeBuyThreshold, Math.Min(hybridGoal, postSaleHybrid.TriggerThreshold));
        }

        int reserve = famine
            ? 5
            : Math.Max(bowReserve, Math.Max(crossbows + 10, activeBuyThreshold + 5));
        if (!CanExport(hud, GoodLeatherArmour, reserve + marketRequests[GoodLeatherArmour]))
            return false;

        if (frontierLeatherSupply.ShouldBuyLeather) return false;
        LeatherSupplyDecision postSaleSupply = EvaluateFrontierLeatherSupply(hud, frontierRangedComp, postSaleLeather, sellRevenue);
        if (postSaleSupply.ShouldBuyLeather) return false;
        if (hybridEligible && postSaleLeather < hybridGoal && postSaleHybrid.ShouldBuy) return false;
        return true;
    }

    private void RunFrontierHybridTopUps(
        int tick, E.PlayStateReturnData* hud, bool missingGranary, bool soldFood, bool buyWood,
        bool localTimberFlowing, bool useWheatImport, bool useFlourImport, bool boughtLeatherThisTick,
        int sellFloor, int foodTarget, int equipmentFood, int basePendingDebits, ref int runSpentGold)
    {
        int reserve = WorkforceBudget.OperatingCashReserve;
        int pop = hud->population > 0 ? hud->population : 16;
        int targetRat = lastEconomyDecision.Ration >= 2 && lastEconomyDecision.Ration <= 4
            ? lastEconomyDecision.Ration : Math.Max(2, Math.Min(4, hud->rationing));
        double totalFoodMo = EconomyPolicy.FoodPerMonth(pop, targetRat);
        double otherFoodMo = Count(counts, DairyFarm) * EconomyPolicy.DairyCheesePerMo
            + Count(counts, Orchard) * EconomyPolicy.OrchardApplesPerMo
            + (localDeer > 0 ? Count(counts, Hunter) * EconomyPolicy.HunterMeatPerMo : 0.0);
        double breadDemandMo = Math.Max(0.0, totalFoodMo - otherFoodMo);
        double localWheatMo = IsWheatFarmRamped(hud->game_time)
            ? Count(counts, WheatFarm) * (EconomyPolicy.WheatFarmBreadPerMo / EconomyPolicy.BreadPerWheatUnit)
            : 0.0;
        bool structuralWheatDeficit = frontierFoodMix.ImportWheat ||
            frontierBreadPlan.Mode == ManufacturingMode.BuyRawAndCraft ||
            Count(counts, WheatFarm) < frontierFoodMix.WheatFarms;
        int wheatFoodCap = structuralWheatDeficit
            ? Math.Max(sellFloor + 40, foodTarget + 60)
            : Math.Max(lastEconomyDecision.ResFlr + EconomyPolicy.FoodTradeHysteresisBand, sellFloor);

        bool holdSlotForIron = (lastStockpileRelievedGood != 0 || StockpileIronSlotReserved(hud)) && hud->total_food >= 25;

        // 1. Bread chain: Raw Wheat (115g/5 -> 40 Bread) for Mill + Bakery in BuyRawAndCraft / Hybrid mode.
        if (!soldFood && !missingGranary && useWheatImport && hud->total_food < wheatFoodCap &&
            lastStockpileRelievedGood != GoodWheat && !holdSlotForIron)
        {
            int activeMills = Math.Max(1, Count(counts, Mill));
            int flourBacklogCap = Math.Max(8, Count(counts, Bakery) * 2);
            double wheatDeficitMo = Math.Max(0.0, breadDemandMo / EconomyPolicy.BreadPerWheatUnit - localWheatMo);
            if (wheatDeficitMo > 1e-9 && hud->resources[GoodFlour] < flourBacklogCap)
            {
                int wheatQuote = GoodBuyQuote(hud, Goods.STORED_RAW_WHEAT);
                int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
                lastWheatTopUp = EconomyPolicy.ComputeHybridDeficitTopUpLot5(
                    hud->resources[GoodWheat], activeMills, 1.0, wheatDeficitMo, wheatQuote, avail, reserve);
                if (lastWheatTopUp.ShouldBuy && tick >= nextWheatPurchase &&
                    TryBuyManufacturingLot(hud, Goods.STORED_RAW_WHEAT, reserve, basePendingDebits, ref runSpentGold))
                {
                    nextWheatPurchase = tick + (frontierFoodMix.ImportWheat || frontierBreadPlan.Mode == ManufacturingMode.BuyRawAndCraft ? 300 : 600);
                }
            }
        }

        // 2. Bread arid intermediate: Raw Flour (160g/5 -> 40 Bread) for Bakeries without a Mill.
        if (!soldFood && !missingGranary && useFlourImport && hud->total_food < wheatFoodCap &&
            lastStockpileRelievedGood != GoodFlour && !holdSlotForIron)
        {
            int activeBakeries = Math.Max(1, Count(counts, Bakery));
            double localFlourMo = Count(counts, Mill) > 0 ? localWheatMo : 0.0;
            double flourDeficitMo = Math.Max(0.0, breadDemandMo / EconomyPolicy.BreadPerWheatUnit - localFlourMo);
            if (flourDeficitMo > 1e-9)
            {
                int flourQuote = GoodBuyQuote(hud, Goods.STORED_FLOUR);
                int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
                lastFlourTopUp = EconomyPolicy.ComputeHybridDeficitTopUpLot5(
                    hud->resources[GoodFlour], activeBakeries, 1.0, flourDeficitMo, flourQuote, avail, reserve);
                if (lastFlourTopUp.ShouldBuy && tick >= nextFlourPurchase &&
                    TryBuyManufacturingLot(hud, Goods.STORED_FLOUR, reserve, basePendingDebits, ref runSpentGold))
                {
                    nextFlourPurchase = tick + 250;
                }
            }
        }

        // 3. Wood weapon chains (Crossbow, Bow, Pike, Spear): Raw Wood (20g/5) top-ups for Fletchers / Poleturners.
        if (Count(counts, Stockpile) > 0 && hud->total_food >= 20)
        {
            int xbowGoal = peaceActive ? Math.Max(15, hud->population / 4) : 15;
            int bowGoal = Math.Max(20, frontierRangedComp.BowStockReserve);
            int fletchersNeeding = Count(counts, Fletcher) > 0 &&
                (frontierRangedComp.FletcherMakesBows ? hud->resources[GoodBows] < bowGoal : hud->resources[GoodCrossbows] < xbowGoal)
                ? Count(counts, Fletcher) : 0;
            int poleturnersNeeding = Count(counts, Poleturner) > 0 &&
                (hud->resources[GoodPikes] < 15 || hud->resources[GoodSpears] < 10)
                ? Count(counts, Poleturner) : 0;
            int activeWoodWS = fletchersNeeding + poleturnersNeeding;
            if (activeWoodWS > 0)
            {
                double woodDemandMo = fletchersNeeding * 1.5 + poleturnersNeeding * 1.0;
                double localWoodMo = localTimberFlowing ? Count(counts, Woodcutter) * EconomyPolicy.DefaultWoodcutterWoodPerMo : 0.0;
                double woodDeficitMo = Math.Max(0.0, woodDemandMo - localWoodMo);
                if (woodDeficitMo > 1e-9)
                {
                    int woodQuote = GoodBuyQuote(hud, Goods.STORED_WOOD_PLANKS);
                    int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
                    lastWoodTopUp = EconomyPolicy.ComputeHybridDeficitTopUpLot5(
                        hud->resources[GoodWood], activeWoodWS, 1.0, woodDeficitMo, woodQuote, avail, reserve);
                    if (!buyWood && lastWoodTopUp.ShouldBuy && tick >= nextWoodTopUp &&
                        TryBuyManufacturingLot(hud, Goods.STORED_WOOD_PLANKS, reserve, basePendingDebits, ref runSpentGold))
                    {
                        nextWoodTopUp = tick + 150;
                    }
                }
            }
        }

        // 4. Iron weapon chains (Metal Armour, Mace, Sword): Raw Iron (225g/5) top-ups for Armourers / Blacksmiths.
        if (Count(counts, Armoury) > 0 && hud->total_food >= equipmentFood)
        {
            int activeArmourers = Count(counts, Armourer) > 0 && hud->resources[GoodMetalArmour] < 15
                ? Count(counts, Armourer) : 0;
            int activeBlacksmiths = Count(counts, Blacksmith) > 0 &&
                (hud->resources[GoodSwords] < 15 || hud->resources[GoodMaces] < 15)
                ? Count(counts, Blacksmith) : 0;
            int activeIronWS = activeArmourers + activeBlacksmiths;
            if (activeIronWS > 0)
            {
                double localIronMo = frontierIron && Count(counts, IronMine) > 0 && IsIronMineRamped(hud->game_time)
                    ? Count(counts, IronMine) * EconomyPolicy.DefaultIronMineIronPerMo : 0.0;
                double ironDeficitMo = Math.Max(0.0, activeIronWS * 1.0 - localIronMo);
                if (ironDeficitMo > 1e-9)
                {
                    int ironQuote = GoodBuyQuote(hud, Goods.STORED_IRON_INGOTS);
                    int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
                    lastIronTopUp = EconomyPolicy.ComputeHybridDeficitTopUpLot5(
                        hud->resources[GoodIron], activeIronWS, 1.0, ironDeficitMo, ironQuote, avail, reserve);
                    if (lastIronTopUp.ShouldBuy && tick >= nextIronTopUp &&
                        TryBuyManufacturingLot(hud, Goods.STORED_IRON_INGOTS, reserve, basePendingDebits, ref runSpentGold))
                    {
                        nextIronTopUp = tick + 250;
                    }
                }
            }
        }

        // 5. Leather chain (BuyRaw infeasible -> Hybrid = Local Dairy+Tanner + BuyFinished Leather 125g/5).
        if (!boughtLeatherThisTick)
        {
            int leatherGoal;
            bool hybridEligible;
            int avail = LiveAvailableGold(hud, basePendingDebits, runSpentGold);
            HybridTopUpDecision leatherTopUp = EvaluateFrontierLeatherHybridTopUp(
                hud, hud->resources[GoodLeatherArmour], foodTarget, avail, out leatherGoal, out hybridEligible);
            if (hybridEligible && hud->resources[GoodLeatherArmour] < leatherGoal)
            {
                lastLeatherTopUp = leatherTopUp;
                if (lastLeatherTopUp.ShouldBuy && tick >= nextLeatherTopUp &&
                    TryBuyManufacturingLot(hud, Goods.STORED_LEATHER_ARMOUR, reserve, basePendingDebits, ref runSpentGold))
                {
                    nextLeatherTopUp = tick + 250;
                }
            }
        }
    }

    private bool RunFrontierEconomy(int tick,E.PlayStateReturnData* hud)
    {
        if(!FrontierEconomyActive) return false;
        if(Count(counts,Market)==0) return true;
        lastWoodTopUp = default(HybridTopUpDecision);
        lastWheatTopUp = default(HybridTopUpDecision);
        lastFlourTopUp = default(HybridTopUpDecision);
        lastHopsTopUp = default(HybridTopUpDecision);
        lastIronTopUp = default(HybridTopUpDecision);
        lastLeatherTopUp = default(HybridTopUpDecision);

        var score=(readScore ?? GameWorld.ReadScore)();
        ObserveFoodProduction(hud->game_time,score.food_produced[seat]);
        ObserveLocalWoodProduction(hud->game_time,score.wood_produced[seat]);
        RefreshFrontierFoodMix(hud);

        int wood=hud->resources[GoodWood],gold=hud->gold;
        int basePendingDebits=PendingGoldDebits(hud->game_time);
        int runSpentGold=(hasEmergencyFoodBuyTick && lastEmergencyFoodBuyTick==tick) ? lastEmergencyFoodSpentGold : 0;
        int pendingDebits=frontierName=="The Copper Rider" ? basePendingDebits : 0;
        int availableGold=LiveAvailableGold(hud,basePendingDebits,runSpentGold);
        int foodTarget=specialty==FrontierLords.Specialty.Food ? 120 : 80;
        int legW=Math.Max(FrontierBreadTarget(frontierName,foodTarget,hud->population),hud->population);
        if(frontierThreat>=5)legW+=Math.Max(20,hud->population/3);
        int copperFloor=frontierName=="The Copper Rider" ? hud->population+5 : 0;
        int peaceRem=peaceActive && peaceEndClock>hud->game_time ? peaceEndClock-hud->game_time : 0;
        bool warOrThreat=!peaceActive || frontierThreat>=5 || (peaceActive && peaceEndClock>0 && peaceRem<=2400);
        int allyFoodReq=0;
        for(int g=GoodBread;g<=GoodFruit;g++)allyFoodReq+=marketRequests[g];
        int base25=hud->upcoming_total_popularity-hud->tax_popularity-hud->rationing_popularity;
        int breadQuote=GoodBuyQuote(hud,Goods.STORED_FOOD_BREAD);
        int breadBuyBatch=MarketBuyBatch(hud,GoodBread);
        int breadSellBatch=MarketBatch(hud,GoodBread);
        int breadSellLot=hud->trade_sell_costs[GoodBread]>0 ? hud->trade_sell_costs[GoodBread] : EconomyPolicy.DefaultBreadSellLot;
        int flourQuote=GoodBuyQuote(hud,Goods.STORED_FLOUR);
        int wheatQuote=GoodBuyQuote(hud,Goods.STORED_RAW_WHEAT);
        double foodBuyUnit=breadQuote>0 && breadBuyBatch>0 ? (double)breadQuote/breadBuyBatch : 8.0;
        double foodSellUnit=hud->trade_sell_costs[GoodBread]>0 && breadSellBatch>0
            ? (double)hud->trade_sell_costs[GoodBread]/breadSellBatch : 4.0;
        int hybridCashFloor=StoneCashReserve(peaceActive,hud->population,hud->total_food,frontierThreat);

        RationTaxDecision dec=EconomyPolicy.EvaluateRationAndTax(
            hud->population,hud->popularity,base25,hud->total_food,availableGold,
            hud->rationing,foodProdMo,warOrThreat,legW,allyFoodReq,copperFloor,
            hybridCashFloor,foodBuyUnit,foodSellUnit,hud->population);
        DoubleRationsDecision drDec=EvaluateFrontierDoubleRations(
            hud,base25,availableGold,warOrThreat,legW,allyFoodReq,copperFloor,
            breadQuote,breadSellLot,flourQuote,wheatQuote);
        lastDoubleRationsDecision=drDec;

        bool aridOrScarceGrass=frontierFoodMix.ImportWheat ||
            frontierBreadPlan.Mode==ManufacturingMode.BuyFinished ||
            frontierBreadPlan.Mode==ManufacturingMode.BuyFlourAndBake ||
            frontierBreadPlan.Mode==ManufacturingMode.BuyRawAndCraft ||
            frontierBreadPlan.Mode==ManufacturingMode.Hybrid;
        if(aridOrScarceGrass) {
            double localFoodMo=FrontierLocalFarmFoodMo(hud);
            dec.Ration=drDec.BestRation;
            dec.TaxRate=drDec.TaxRate;
            dec.TargetMet=drDec.TargetMet;
            dec.Fc25=drDec.Fc25;
            dec.ResFlr=drDec.ReserveFloor;
            dec.SellFlr=drDec.SellFloor;
            dec.Mode=drDec.FoodLotsToBuy>0
                ? (localFoodMo>1e-9 ? FoodTradeMode.Hybrid : FoodTradeMode.Buy)
                : FoodTradeMode.Sell;
        }
        int prevRation=lastEconomyDecision.Ration;
        lastEconomyDecision=dec;
        if(dec.Ration!=prevRation) frontierBreadPlan=EvaluateFrontierBreadPlan(hud);

        // Apply SetRationing BEFORE SurplusFood so rat_b = max(hud->rationing, dec.Ration)
        // and SellFlr protect both pending ration upgrades and in-flight downgrades.
        if(hud->rationing!=dec.Ration && Count(counts,Granary)>0 && ownGranary!=null)
            playerOrders.SetRationing(ownGranary,dec.Ration);
        int ratBound=Math.Max(Math.Max(0,hud->rationing),dec.Ration);
        int sellFloor=EconomyPolicy.ComputeSellFloor(hud->population,ratBound,warOrThreat,legW,copperFloor);
        int buyTriggerFloor=EconomyPolicy.ComputeFoodBuyTriggerFloor(dec.ResFlr,copperFloor);
        int effectiveSellFloor=EconomyPolicy.ComputeSafeFoodSellFloor(sellFloor,buyTriggerFloor);
        if(effectiveSellFloor>dec.SellFlr) {
            dec.SellFlr=effectiveSellFloor;
            lastEconomyDecision=dec;
        }

        // Emergency food recovery (food <= 10, Market + Granary, gold >= 40 / double lot at >= 100)
        // runs ahead of Ale/Hops, wood, and equipment buys so raided/sparse maps never collapse to 0 food.
        bool emergencyFoodBought=(hasEmergencyFoodBuyTick && lastEmergencyFoodBuyTick==tick) ||
            TryEmergencyBuyFrontierFood(tick,hud,basePendingDebits,ref runSpentGold);

        // 4-Way Ale / Brewery switcher (A: LocalOnly, B: BuyRawHops+Brew, C: Hybrid, D: BuyAle)
        // with bridging Ale protection so Inns never run dry during the 8m Hops Farm ramp.
        bool boughtHopsThisTick=RunFrontierAleSupply(tick,hud,basePendingDebits,ref runSpentGold);

        bool famine=hud->total_food<15;
        bool missingGranary=hadGranary && Count(counts,Granary)==0;
        bool needsFirstPost=frontierName=="The Copper Rider" && !firstRegularHireObserved && Count(counts,MercenaryPost)==0;
        int woodQuote=GoodBuyQuote(hud,Goods.STORED_WOOD_PLANKS);
        bool localTimberFlowing=workforce.TimberStaffed && timberOutput.Delivered && !timberOutput.Stalled(hud->game_time);
        bool openingTimberStartup=!FrontierCoreReady(hud) && !localTimberFlowing;
        bool needCoreIronMineWood=frontierIron && Count(counts,IronMine)==0 && !localTimberFlowing &&
            hud->total_food>=20 && frontierThreat<6;
        int woodPendingDebits=Math.Max(PendingGoldDebits(hud->game_time),basePendingDebits+runSpentGold);
        bool essentialWoodBuildingNeeded=NeedsEssentialOpeningWoodBuilding(hud);
        bool woodStagnant=IsLocalWoodStagnant(hud->game_time,wood);
        if(wood>=EmergencyWoodRecoverTarget || !woodStagnant || !essentialWoodBuildingNeeded)
            emergencyWoodTopUpActive=false;
        bool emergencyWoodPre=ShouldEmergencyBuyFrontierWood(
            Count(counts,Market)>0,Count(counts,Stockpile)>0,missingGranary,
            wood,gold,hud->total_food,breadQuote,woodQuote,woodPendingDebits,
            essentialWoodBuildingNeeded,woodStagnant,emergencyWoodTopUpActive);
        frontierBuyingWood=emergencyWoodPre || ShouldBuyFrontierWood(frontierName,missingGranary,Count(counts,Stockpile)>0,
            workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            CopperTimberProtected(hud->game_time),wood,gold,hud->total_food,hud->population,
            needsFirstPost,woodQuote,woodPendingDebits,openingTimberStartup,needCoreIronMineWood);
        bool soldFood=ExportFrontierSurplus(hud,effectiveSellFloor,dec.Mode==FoodTradeMode.Sell,buyTriggerFloor,foodTarget,pendingDebits,boughtHopsThisTick);

        // After the granary is destroyed there is nowhere to store purchased bread.
        // The replacement costs five wood. The market and stockpile can still work.

        // Cheap 5-unit (40g) 2nd/3rd food variety purchases when 1-2 popularity points short of a tax bracket (<= r7).
        if(!soldFood && !missingGranary && tick>=nextVarietyBuy) {
            int varietyCashFloor=Math.Max(WorkforceBudget.OperatingCashReserve+50,hybridCashFloor/2);
            int varietyGold=LiveAvailableGold(hud,basePendingDebits,runSpentGold);
            VarietyBuyDecision varBuy=EconomyPolicy.EvaluateVarietyBuy(
                dec,hud->population,hud->popularity,hud->total_food,
                hud->resources[GoodBread],hud->resources[GoodCheese],
                hud->resources[GoodMeat],hud->resources[GoodFruit],
                hud->foodsEaten_popularity,varietyGold,varietyCashFloor,breadQuote);
            if(varBuy.ShouldBuy && TryBuyFrontierGoods(hud,(Goods)varBuy.SuggestedGoodId,varietyCashFloor)) {
                runSpentGold+=GoodBuyQuote(hud,(Goods)varBuy.SuggestedGoodId);
                nextVarietyBuy=tick+200;
            }
        }

        int currentAvailGold=LiveAvailableGold(hud,basePendingDebits,runSpentGold);
        int provisionPendingDebits=Math.Max(PendingGoldDebits(hud->game_time),basePendingDebits+runSpentGold);
        bool emergencyWood=ShouldEmergencyBuyFrontierWood(
            Count(counts,Market)>0,Count(counts,Stockpile)>0,missingGranary,
            wood,gold,hud->total_food,breadQuote,woodQuote,provisionPendingDebits,
            essentialWoodBuildingNeeded,woodStagnant,emergencyWoodTopUpActive);
        if(emergencyWood)emergencyWoodTopUpActive=true;
        bool wantWood=emergencyWood || ShouldBuyFrontierWood(frontierName,missingGranary,Count(counts,Stockpile)>0,
            workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            CopperTimberProtected(hud->game_time),wood,gold,hud->total_food,hud->population,
            needsFirstPost,woodQuote,provisionPendingDebits,openingTimberStartup,needCoreIronMineWood);
        bool wantBread=emergencyFoodBought ? false
            : ShouldBuyFrontierBread(frontierName,missingGranary,hud->total_food,foodTarget,
                hud->population,gold,breadQuote,pendingDebits,buyTriggerFloor);
        // Enforce strict non-overlapping buy/sell hysteresis across peace, war, and all FoodTradeModes.
        if(soldFood || hud->total_food>=effectiveSellFloor ||
            (hud->total_food>=sellFloor && dec.Mode==FoodTradeMode.Sell && hud->total_food>=EconomyPolicy.EmergencyFoodBuyFloor))
            wantBread=false;
        // In Hybrid mode on Extra/Double rations, top up food when drifting near ResFlr if cash allows.
        bool hybridFoodTopUp=!soldFood && !missingGranary && dec.Mode==FoodTradeMode.Hybrid &&
            dec.Ration>2 && hud->total_food<dec.ResFlr+10 && hud->total_food<effectiveSellFloor &&
            currentAvailGold>=hybridCashFloor+breadQuote;

        // Arid / Scarce-Grass Bread Ladder: BuyBread (<=20) -> BuyFlour + Bakery (30..40) -> BuyWheat + Mill + Bakery (>=80).
        bool hasWorkingMillBakery=!missingGranary && Count(counts,Mill)>0 && Count(counts,Bakery)>=1;
        bool hasWorkingBakeryOnly=!missingGranary && Count(counts,Bakery)>=1;
        bool useWheatImport=hasWorkingMillBakery &&
            (frontierBreadPlan.Mode==ManufacturingMode.BuyRawAndCraft ||
             frontierBreadPlan.Mode==ManufacturingMode.Hybrid ||
             drDec.FoodSourceMode==ManufacturingMode.BuyRawAndCraft ||
             frontierFoodMix.ImportWheat);
        bool useFlourImport=!useWheatImport && hasWorkingBakeryOnly &&
            (frontierBreadPlan.Mode==ManufacturingMode.BuyFlourAndBake ||
             drDec.FoodSourceMode==ManufacturingMode.BuyFlourAndBake ||
             (Count(counts,Mill)==0 && (frontierBreadPlan.Mode==ManufacturingMode.BuyRawAndCraft || frontierFoodMix.ImportWheat)));
        int rawBreadReserve=WorkforceBudget.OperatingCashReserve;
        bool canFeedMillWithWheat=hud->resources[GoodWheat]>0 || hud->resources[GoodFlour]>0 || currentAvailGold>=rawBreadReserve+wheatQuote;
        bool canFeedBakeryWithFlour=hud->resources[GoodFlour]>0 || currentAvailGold>=rawBreadReserve+flourQuote;
        int minFoodForRaw=Math.Max(25,frontierName=="The Copper Rider" ? hud->population : 25);
        bool preferWheatOverBread=useWheatImport && canFeedMillWithWheat &&
            hud->total_food>=minFoodForRaw &&
            (hud->resources[GoodWheat]>0 || hud->resources[GoodFlour]>0 || Count(counts,Bakery)>=2);
        bool preferFlourOverBread=useFlourImport && canFeedBakeryWithFlour &&
            hud->total_food>=minFoodForRaw;
        if((preferWheatOverBread || preferFlourOverBread) && hud->total_food>=25)
            wantBread=false;
        else if(hybridFoodTopUp && !preferWheatOverBread && !preferFlourOverBread)
            wantBread=true;

        bool buyWood, buyBread;
        SelectFrontierProvisionOrders(frontierName,wantWood,wantBread,hud->total_food,hud->population,
            ref lastCopperProvisionBread,out buyWood,out buyBread);
        frontierBuyingWood=wantWood || buyWood;
        if(buyWood) {
            bool woodEmergency=emergencyWood || (missingGranary && wood<5);
            int starvationReserve=hud->total_food<20 ? Math.Max(40,breadQuote) : 0;
            int woodFloor=emergencyWood ? starvationReserve
                : (wood<CopperTimberFloor || needsFirstPost ? WorkforceBudget.OperatingCashReserve : 230);
            if(TryBuyFrontierGoods(hud,Goods.STORED_WOOD_PLANKS,woodEmergency ? starvationReserve : woodFloor,woodEmergency))
                runSpentGold+=woodQuote;
        }
        frontierRangedComp=EvaluateFrontierRangedComposition(hud);
        frontierLeatherSupply=EvaluateFrontierLeatherSupply(hud,frontierRangedComp);
        bool armed=specialty==FrontierLords.Specialty.Armour || specialty==FrontierLords.Specialty.Siege || forgingForTeam;
        bool hasPoleOrArmour=armed || Count(counts,Poleturner)>0 || Count(counts,Armourer)>0;
        bool hasBlacksmith=Count(counts,Blacksmith)>0;
        bool soldLeatherThisTick=false;
        int leatherAvailGold=LiveAvailableGold(hud,basePendingDebits,runSpentGold);
        for(int good=GoodBows;good<=GoodMetalArmour;good++) {
            bool crossbowSupply=good==GoodCrossbows || good==GoodLeatherArmour;
            int bowReserve=peaceActive ? Math.Max(20,hud->population/4) : 20;
            if(good==GoodLeatherArmour) {
                if(CanExportFrontierLeather(hud,bowReserve,famine,foodTarget,leatherAvailGold)) {
                    playerOrders.Sell(Goods.STORED_LEATHER_ARMOUR);
                    soldLeatherThisTick=true;
                }
                continue;
            }
            int earlyTowerBowReserve=0;
            if(good==GoodBows && Count(counts,Armoury)>0) {
                int towerSlots=StandingTowerGarrisonSlots();
                if(towerSlots>0 && (frontierRoster==null || Count(frontierRoster,Crossbowman)<towerSlots))
                    earlyTowerBowReserve=towerSlots;
            }
            int reserve;
            if(famine)
                reserve=(crossbowSupply || (good==GoodBows && (frontierRangedComp.BowStockReserve>0 || earlyTowerBowReserve>0))) ? 5 : 0;
            else if(crossbowSupply)
                reserve=bowReserve;
            else if(good==GoodBows && (frontierRangedComp.BowStockReserve>0 || earlyTowerBowReserve>0))
                reserve=Math.Max(Math.Max(frontierRangedComp.BowStockReserve,earlyTowerBowReserve),armed && Count(counts,Armoury)>0 ? 15 : 0);
            else if((good==GoodPikes || good==GoodMetalArmour) && hasPoleOrArmour && Count(counts,Armoury)>0)
                reserve=15;
            else if((good==GoodSwords || good==GoodMaces) && hasBlacksmith && Count(counts,Armoury)>0)
                reserve=15;
            else
                reserve=armed && Count(counts,Armoury)>0 ? 15 : 0;
            if(CanExport(hud,good,reserve+marketRequests[good])) playerOrders.Sell((Goods)good);
        }
        // Leave Copper's opening cash available for food until the granary has a buffer,
        // while allowing peace Leather top-ups at Math.Max(35, ResFlr) whenever crossbows are stranded.
        int crossbows=hud->resources[GoodCrossbows],leather=hud->resources[GoodLeatherArmour];
        int equipmentFood=FrontierEquipmentFoodFloor(frontierName,peaceActive,foodTarget,hud->population);
        int leatherFood=FrontierLeatherFoodFloor(frontierName,peaceActive,foodTarget,hud->population,
            crossbows,leather,dec.ResFlr);
        bool boughtLeatherThisTick=false;
        if(Count(counts,Armoury)>0 && Count(counts,StoneBarracks)>0) {
            // Route Leather Armor buying (125g / 5) through EvaluateLeatherSupply so stranded crossbows
            // (crossbows > leather) are never left stalled at 0 leather while cash/food reserves stay respected.
            if(!soldLeatherThisTick && hud->total_food>=leatherFood && frontierLeatherSupply.ShouldBuyLeather &&
                TryBuyManufacturingLot(hud,Goods.STORED_LEATHER_ARMOUR,frontierLeatherSupply.BuyCashReserve,basePendingDebits,ref runSpentGold)) {
                boughtLeatherThisTick=true;
            } else if(hud->total_food>=equipmentFood) {
                int goal=peaceActive ? Math.Max(15,hud->population/4) : 10;
                int reserve=peaceActive ? 650 : hud->total_food<50 ? 240 : 160;
                int xbowQuote=GoodBuyQuote(hud,Goods.STORED_CROSSBOWS);
                int equipAvail=LiveAvailableGold(hud,basePendingDebits,runSpentGold);
                if(frontierRangedComp.ScaleDairyTanner && crossbows<goal && crossbows<=leather &&
                    equipAvail>reserve+xbowQuote && (Count(counts,Fletcher)==0 || crossbows<5 || peaceActive && gold>1600)) {
                    if(TryBuyFrontierGoods(hud,Goods.STORED_CROSSBOWS,reserve)) runSpentGold+=xbowQuote;
                } else if(frontierRangedComp.Mode==RangedCompositionMode.MajorityArchers &&
                    frontierRangedComp.AllowGoldRichTowerCrossbows &&
                    crossbows<frontierRangedComp.PriorityTowerCrossbowSlots && crossbows<=leather &&
                    equipAvail>reserve+xbowQuote) {
                    if(TryBuyFrontierGoods(hud,Goods.STORED_CROSSBOWS,reserve)) runSpentGold+=xbowQuote;
                } else if(!frontierIron && hasPoleOrArmour) {
                    WeaponOrderDecision armOrder=EvaluateFrontierWeaponOrder(WeaponWorkshopKind.Armourer,hud);
                    WeaponOrderDecision pikeOrder=EvaluateFrontierWeaponOrder(WeaponWorkshopKind.Poleturner,hud);
                    lastWeaponOrder=armOrder;
                    int armourQuote=GoodBuyQuote(hud,Goods.STORED_METAL_ARMOUR);
                    int pikeQuote=GoodBuyQuote(hud,Goods.STORED_PIKES);
                    int weaponReserve=peaceActive ? Math.Max(WorkforceBudget.OperatingCashReserve,300) : reserve;
                    if(armOrder.Action!=WeaponSourceAction.Forge && Count(counts,Armourer)==0 &&
                        hud->resources[GoodMetalArmour]<10 && equipAvail>=weaponReserve+armourQuote) {
                        if(TryBuyFrontierGoods(hud,Goods.STORED_METAL_ARMOUR,weaponReserve)) runSpentGold+=armourQuote;
                    } else if(pikeOrder.Action!=WeaponSourceAction.Forge && Count(counts,Poleturner)==0 &&
                        hud->resources[GoodMetalArmour]>0 && hud->resources[GoodPikes]<5 &&
                        equipAvail>=weaponReserve+pikeQuote) {
                        if(TryBuyFrontierGoods(hud,Goods.STORED_PIKES,weaponReserve)) runSpentGold+=pikeQuote;
                    }
                }
            }
        }
        // Guard raw hops liquidation against BuyRawHopsAndBrew / Hybrid / standing or planned Brewery /
        // lastAleMode / same-tick & cooldown buy hysteresis so raw hops never buy/sell ping-pong.
        if(CanSellFrontierRawHops(hud,boughtHopsThisTick)) {
            playerOrders.Sell(Goods.STORED_RAW_HOPS);
            lastHopsSellClock=hud->game_time;
            hasHopsSellClock=true;
        }
        if(hud->resources[(int)Goods.STORED_PITCH_RAW]>0) playerOrders.Sell(Goods.STORED_PITCH_RAW);
        if(buyBread) {
            if(TryBuyFrontierGoods(hud,Goods.STORED_FOOD_BREAD,
                FrontierBreadBudget(frontierName,hud->total_food,hud->population),hud->total_food<20))
                runSpentGold+=breadQuote;
        }

        // All-9-chain Hybrid Make+Buy raw-material top-ups via ComputeHybridDeficitTopUpLot5
        // (Raw Wheat, Raw Flour, Wood for Fletchers/Poleturners, Raw Iron for Armourers/Blacksmiths,
        // and Hybrid Leather for Crossbowmen) strictly guarded by OperatingCashReserve + PendingGoldDebits.
        RunFrontierHybridTopUps(tick,hud,missingGranary,soldFood,buyWood,localTimberFlowing,
            useWheatImport,useFlourImport,boughtLeatherThisTick || soldLeatherThisTick,effectiveSellFloor,foodTarget,equipmentFood,
            basePendingDebits,ref runSpentGold);

        SetFrontierTax(tick,hud,dec);
        if(!hasEconomy && hud->population>=15 && Count(counts,Woodcutter)>=2 && hud->total_food>0) {
            hasEconomy=true;
            Log(tick,"Food and export economy established with a military reserve.");
        }
        return true;
    }

    // -----------------------------------------------------------------------------------------
    // 3-Way Dynamic Fear Factor (-5 EconomyBoom / 0 Neutral / +5 CombatSurge) &
    // Manhattan <= 40 Reach-Gated Religion (Chapel 36 / Church 37 / Cathedral 38)
    // -----------------------------------------------------------------------------------------

    private const int CivicSiteCooldownTicks = 1200;
    private const int CivicSiteBlacklistThreshold = 2;
    private const int FearPostureDwellTicks = 1600;
    private const int WartimeCombatSurgeDwellTicks = 4800;
    private const int FearBuildCadenceTicks = 80;
    private const int FearDeleteSettleTicks = 40;
    private const int MaxFearDeleteRetries = 6;
    private const int MaxFearMatchSpendGold = 1200;
    private const int ReligionCheckCadenceTicks = 200;
    private const double FearSwitchHysteresisGold = 40.0;

    private static FearPosture ActiveObservedFearPosture(E.PlayStateReturnData* hud)
    {
        if (hud == null) return FearPosture.Neutral;
        if (hud->fear_factor < 0) return FearPosture.EconomyBoom;
        if (hud->fear_factor > 0) return FearPosture.CombatSurge;
        return FearPosture.Neutral;
    }

    private bool FrontierPeaceBoomBlocked(E.PlayStateReturnData* hud)
    {
        if (!peaceActive) return true;
        if (hud != null && peaceEndClock > 0 && peaceEndClock - hud->game_time <= EconomyPolicy.TicksPerMonth)
            return true;
        return false;
    }

    private bool IsFearSiteRejected(int x, int y, int clock)
    {
        int key = EstateCell(x, y);
        if (fearBlacklistedSites != null && fearBlacklistedSites.Contains(key)) return true;
        int until;
        return fearSiteRetryAfter != null && fearSiteRetryAfter.TryGetValue(key, out until) && clock < until;
    }

    private void RecordFearSiteRefusal(int x, int y, int clock)
    {
        int key = EstateCell(x, y);
        if (fearSiteRefusalCounts == null) fearSiteRefusalCounts = new Dictionary<int, int>();
        if (fearSiteRetryAfter == null) fearSiteRetryAfter = new Dictionary<int, int>();
        if (fearBlacklistedSites == null) fearBlacklistedSites = new HashSet<int>();
        int count;
        fearSiteRefusalCounts.TryGetValue(key, out count);
        count++;
        fearSiteRefusalCounts[key] = count;
        if (count >= CivicSiteBlacklistThreshold)
        {
            fearBlacklistedSites.Add(key);
            fearSiteRetryAfter[key] = int.MaxValue;
        }
        else
        {
            fearSiteRetryAfter[key] = clock + CivicSiteCooldownTicks;
        }
    }

    private void ClearFearSiteRefusal(int x, int y)
    {
        int key = EstateCell(x, y);
        if (fearSiteRefusalCounts != null) fearSiteRefusalCounts.Remove(key);
        if (fearSiteRetryAfter != null) fearSiteRetryAfter.Remove(key);
        if (fearBlacklistedSites != null) fearBlacklistedSites.Remove(key);
    }

    private bool IsReligionSiteRejected(int x, int y, int clock)
    {
        int key = EstateCell(x, y);
        if (religionBlacklistedSites != null && religionBlacklistedSites.Contains(key)) return true;
        int until;
        return religionSiteRetryAfter != null && religionSiteRetryAfter.TryGetValue(key, out until) && clock < until;
    }

    private void RecordReligionSiteRefusal(int x, int y, int clock)
    {
        int key = EstateCell(x, y);
        if (religionSiteRefusalCounts == null) religionSiteRefusalCounts = new Dictionary<int, int>();
        if (religionSiteRetryAfter == null) religionSiteRetryAfter = new Dictionary<int, int>();
        if (religionBlacklistedSites == null) religionBlacklistedSites = new HashSet<int>();
        int count;
        religionSiteRefusalCounts.TryGetValue(key, out count);
        count++;
        religionSiteRefusalCounts[key] = count;
        if (count >= CivicSiteBlacklistThreshold)
        {
            religionBlacklistedSites.Add(key);
            religionSiteRetryAfter[key] = int.MaxValue;
        }
        else
        {
            religionSiteRetryAfter[key] = clock + CivicSiteCooldownTicks;
        }
    }

    private void ClearReligionSiteRefusal(int x, int y)
    {
        int key = EstateCell(x, y);
        if (religionSiteRefusalCounts != null) religionSiteRefusalCounts.Remove(key);
        if (religionSiteRetryAfter != null) religionSiteRetryAfter.Remove(key);
        if (religionBlacklistedSites != null) religionBlacklistedSites.Remove(key);
    }

    private bool WartimeLeanGoodFearEligible(E.PlayStateReturnData* hud)
    {
        return !peaceActive && hud != null && hud->total_food >= 20 && CountFrontierCombatTroops(hud) >= 20;
    }

    private int GoodFearCashReserve(E.PlayStateReturnData* hud)
    {
        return WartimeLeanGoodFearEligible(hud)
            ? WorkforceBudget.OperatingCashReserve / 2
            : WorkforceBudget.OperatingCashReserve;
    }

    private FearEconomySnapshot BuildFrontierFearSnapshot(int tick, E.PlayStateReturnData* hud, List<Building> own)
    {
        FearEconomySnapshot snap = default(FearEconomySnapshot);
        if (hud == null || hud->population <= 0) return snap;

        int pop = hud->population;
        int clock = hud->game_time;
        int pendingDebits = PendingGoldDebits(clock);
        int availGold = Math.Max(0, hud->gold - pendingDebits);
        double horizonMo = FrontierEconomyHorizonMonths(hud);
        int peaceRemTicks = peaceActive
            ? (peaceEndClock > 0
                ? Math.Max(0, peaceEndClock - clock)
                : Math.Max(0, peaceMinutes * EconomyPolicy.TicksPerPeaceMinute))
            : 0;
        double peaceRemMo = peaceRemTicks / (double)EconomyPolicy.TicksPerMonth;

        int ownBad = own != null ? own.Count(b => IsBadFearStructure(b.Type)) : 0;
        int ownGood = own != null ? own.Count(b => IsGoodFearStructure(b.Type)) : 0;
        int existBad = Math.Max(Math.Max(0, hud->bad_things), ownBad);
        int existGood = Math.Max(Math.Max(0, hud->good_things), ownGood);

        FearPosture currentPosture = ActiveObservedFearPosture(hud);
        if (currentPosture == FearPosture.Neutral)
        {
            int req = EconomyPolicy.FearBuildingCount(pop);
            if ((existBad >= req || (frontierActiveFearTarget == FearPosture.EconomyBoom && existBad > 0)) && existGood == 0)
                currentPosture = FearPosture.EconomyBoom;
            else if ((existGood >= req || (frontierActiveFearTarget == FearPosture.CombatSurge && existGood > 0)) && existBad == 0)
                currentPosture = FearPosture.CombatSurge;
        }

        bool fightImminent = FrontierCombatImminent(tick, hud);
        double combatSurgeBonus = fightImminent ? FrontierCombatSurgeBonusGold(tick, hud) : 0.0;

        int baseNonTax25 = hud->upcoming_total_popularity - hud->tax_popularity - hud->fearFactor_popularity;
        int targetRat = FrontierSustainableTargetRation(hud);
        double totalFoodMo = EconomyPolicy.FoodPerMonth(pop, targetRat);
        bool hasMarket = counts != null && Count(counts, Market) > 0;
        bool localTimberHealthy = workforce != null && workforce.TimberStaffed &&
            timberOutput != null && timberOutput.Delivered && !timberOutput.Stalled(clock);

        int woodcutters = counts != null ? Count(counts, Woodcutter) : 0;
        int quarries = counts != null ? Count(counts, Quarry) : 0;
        int oxTethers = counts != null ? Count(counts, OxTether) : 0;
        int ironMines = counts != null ? Count(counts, IronMine) : 0;
        int wheatFarms = counts != null ? Count(counts, WheatFarm) : 0;
        int mills = counts != null ? Count(counts, Mill) : 0;
        int bakeries = counts != null ? Count(counts, Bakery) : 0;
        int dairies = counts != null ? Count(counts, DairyFarm) : 0;
        int orchards = counts != null ? Count(counts, Orchard) : 0;
        int hunters = counts != null ? Count(counts, Hunter) : 0;
        int hopsFarms = counts != null ? Count(counts, HopsFarm) : 0;
        int breweries = counts != null ? Count(counts, Brewer) : 0;
        int inns = counts != null ? Count(counts, Inn) : 0;
        int fletchers = counts != null ? Count(counts, Fletcher) : 0;
        int poleturners = counts != null ? Count(counts, Poleturner) : 0;
        int armourers = counts != null ? Count(counts, Armourer) : 0;
        int blacksmiths = counts != null ? Count(counts, Blacksmith) : 0;
        int tanners = counts != null ? Count(counts, Tanner) : 0;

        int breadBuyLot = GoodBuyQuote(hud, Goods.STORED_FOOD_BREAD);
        int breadSellLot = hud->trade_sell_costs[GoodBread] > 0 ? hud->trade_sell_costs[GoodBread] : EconomyPolicy.DefaultBreadSellLot;
        double foodBuyUnit = breadBuyLot > 0 ? breadBuyLot / 5.0 : 8.0;
        double foodSellUnit = breadSellLot > 0 ? breadSellLot / 5.0 : 4.0;

        double otherFoodProdMo = dairies * EconomyPolicy.DairyCheesePerMo
            + orchards * EconomyPolicy.OrchardApplesPerMo
            + (localDeer > 0 ? hunters * EconomyPolicy.HunterMeatPerMo : 0.0);
        double otherFoodDemandMo = Math.Min(totalFoodMo, otherFoodProdMo);
        double grainDemandMo = Math.Max(0.0, totalFoodMo - otherFoodProdMo);
        double grainProdMo = bakeries * EconomyPolicy.BakeryBreadPerMo;
        bool hasGrainRawCap = false;
        double grainRawCapMo = 0.0;
        bool grainRawCapFixed = false;
        if (bakeries > 0)
        {
            if (mills > 0)
            {
                bool marketWheat = hasMarket && (availGold >= WorkforceBudget.OperatingCashReserve + GoodBuyQuote(hud, Goods.STORED_RAW_WHEAT) ||
                    hud->resources[GoodWheat] > 0 || hud->resources[GoodFlour] > 0);
                double millCap = mills * EconomyPolicy.MillBreadPerMo;
                if (marketWheat)
                {
                    hasGrainRawCap = true;
                    grainRawCapMo = millCap;
                    grainRawCapFixed = false;
                }
                else if (wheatFarms > 0)
                {
                    hasGrainRawCap = true;
                    grainRawCapMo = Math.Min(millCap, wheatFarms * EconomyPolicy.WheatFarmBreadPerMo);
                    grainRawCapFixed = false;
                }
                else
                {
                    hasGrainRawCap = true;
                    grainRawCapMo = (hud->resources[GoodWheat] + hud->resources[GoodFlour]) * EconomyPolicy.BreadPerWheatUnit / Math.Max(1.0, horizonMo);
                    grainRawCapFixed = true;
                }
            }
            else
            {
                bool marketFlour = hasMarket && (frontierBreadPlan.Mode == ManufacturingMode.BuyFlourAndBake ||
                    lastDoubleRationsDecision.FoodSourceMode == ManufacturingMode.BuyFlourAndBake ||
                    hud->resources[GoodFlour] > 0);
                if (!marketFlour)
                {
                    hasGrainRawCap = true;
                    grainRawCapMo = hud->resources[GoodFlour] * EconomyPolicy.BreadPerWheatUnit / Math.Max(1.0, horizonMo);
                    grainRawCapFixed = true;
                }
            }
        }

        double woodProdMo = localTimberHealthy
            ? woodcutters * EconomyPolicy.DefaultWoodcutterWoodPerMo
            : (woodcutters > 0 && (timberOutput == null || !timberOutput.Stalled(clock)) ? woodcutters * 2.0 : 0.0);
        double woodDemandMo = fletchers * 1.5 + poleturners * 1.0 + (frontierBuyingWood ? 6.0 : (woodcutters > 0 ? 2.0 : 0.0));
        double woodBuyUnit = GoodBuyQuote(hud, Goods.STORED_WOOD_PLANKS) / 5.0;
        double woodSellUnit = hud->trade_sell_costs[GoodWood] > 0 ? hud->trade_sell_costs[GoodWood] / 5.0 : 1.0;

        double stoneProdMo = quarries > 0 && oxTethers > 0
            ? Math.Min(quarries * 4.0, oxTethers * 2.0) : 0.0;
        int stoneShort = Math.Max(0, frontierStoneTarget - hud->resources[GoodStone]);
        double stoneDemandMo = stoneShort > 0 ? Math.Min(8.0, stoneShort / Math.Max(1.0, horizonMo)) : 0.0;
        double stoneBuyUnit = GoodBuyQuote(hud, Goods.STORED_STONE_BLOCKS) / 5.0;
        double stoneSellUnit = hud->trade_sell_costs[GoodStone] > 0 ? hud->trade_sell_costs[GoodStone] / 5.0 : 7.0;

        double ironProdMo = ironMines * EconomyPolicy.DefaultIronMineIronPerMo;
        double ironDemandMo = (armourers + blacksmiths) * 1.0;
        double ironBuyUnit = GoodBuyQuote(hud, Goods.STORED_IRON_INGOTS) / 5.0;
        double ironSellUnit = hud->trade_sell_costs[GoodIron] > 0 ? hud->trade_sell_costs[GoodIron] / 5.0 : 23.0;

        // Primary weapon / leather workshops: only credit -5 boom output when raw inputs are supplied.
        double wsProdMo = 0.0, wsSuppliedCapMo = 0.0, wsBuyWeighted = 0.0, wsSellWeighted = 0.0;
        bool wsAnyFixedCap = false;
        if (fletchers > 0)
        {
            double outMo = fletchers * 1.5;
            bool woodSupplied = woodProdMo > 1e-6 || hasMarket;
            double buyU = frontierRangedComp.FletcherMakesBows ? 31.0 : 58.0;
            double sellU = frontierRangedComp.FletcherMakesBows ? 15.0 : 30.0;
            wsProdMo += outMo;
            wsSuppliedCapMo += woodSupplied ? outMo : Math.Min(outMo, hud->resources[GoodWood] / Math.Max(1.0, horizonMo));
            if (!woodSupplied) wsAnyFixedCap = true;
            wsBuyWeighted += outMo * buyU;
            wsSellWeighted += outMo * sellU;
        }
        if (poleturners > 0)
        {
            double outMo = poleturners * 1.0;
            bool woodSupplied = woodProdMo > 1e-6 || hasMarket;
            wsProdMo += outMo;
            wsSuppliedCapMo += woodSupplied ? outMo : Math.Min(outMo, hud->resources[GoodWood] / Math.Max(1.0, horizonMo));
            if (!woodSupplied) wsAnyFixedCap = true;
            wsBuyWeighted += outMo * 36.0;
            wsSellWeighted += outMo * 18.0;
        }
        int ironWorkshops = armourers + blacksmiths;
        if (ironWorkshops > 0)
        {
            double outMo = ironWorkshops * 1.0;
            bool ironSupplied = ironMines > 0 || hasMarket;
            wsProdMo += outMo;
            wsSuppliedCapMo += ironSupplied ? outMo : Math.Min(outMo, hud->resources[GoodIron] / Math.Max(1.0, horizonMo));
            if (!ironSupplied) wsAnyFixedCap = true;
            wsBuyWeighted += outMo * 58.0;
            wsSellWeighted += outMo * 30.0;
        }
        if (tanners > 0)
        {
            double outMo = tanners * EconomyPolicy.DefaultTannerLeatherPerMo;
            double dairyCap = dairies * EconomyPolicy.DefaultDairyLeatherPerMo;
            wsProdMo += outMo;
            wsSuppliedCapMo += Math.Min(outMo, dairyCap);
            if (dairies == 0) wsAnyFixedCap = true;
            wsBuyWeighted += outMo * 25.0;
            wsSellWeighted += outMo * 12.0;
        }

        double ws2ProdMo = breweries * EconomyPolicy.DefaultBreweryAlePerMo;
        double ws2DemandMo = inns * EconomyPolicy.DefaultInnAleDemandPerMo;
        bool ws2HasCap = false, ws2FixedCap = false;
        double ws2CapMo = 0.0;
        if (breweries > 0 && hopsFarms == 0 && !hasMarket)
        {
            ws2HasCap = true;
            ws2FixedCap = true;
            ws2CapMo = hud->resources[GoodHops] / Math.Max(1.0, horizonMo);
        }

        snap.Population = pop;
        snap.Popularity = hud->popularity;
        snap.BaseNonTaxPop25 = baseNonTax25;
        snap.Gold = availGold;
        snap.OperatingCashReserve = GoodFearCashReserve(hud);
        snap.EnforceCashReserve = true;
        snap.HorizonMonths = horizonMo;
        snap.CurrentPosture = currentPosture;
        snap.ExistingBadBuildings = existBad;
        snap.ExistingGoodBuildings = existGood;
        snap.FightImminent = fightImminent;
        snap.PeaceActive = peaceActive;
        snap.PeaceRemainingMonths = peaceRemMo;
        snap.CombatSurgeBonusGold = combatSurgeBonus;

        snap.GrainProdMo = grainProdMo;
        snap.HasGrainRawCap = hasGrainRawCap;
        snap.GrainRawCapMo = grainRawCapMo;
        snap.GrainRawCapFixed = grainRawCapFixed;
        snap.GrainDemandMo = grainDemandMo;
        snap.GrainBuyUnit = foodBuyUnit;
        snap.GrainSellUnit = foodSellUnit;

        snap.OtherFoodProdMo = otherFoodProdMo;
        snap.OtherFoodDemandMo = otherFoodDemandMo;
        snap.OtherFoodBuyUnit = foodBuyUnit;
        snap.OtherFoodSellUnit = foodSellUnit;

        snap.WoodProdMo = woodProdMo;
        snap.WoodDemandMo = woodDemandMo;
        snap.WoodBuyUnit = woodBuyUnit;
        snap.WoodSellUnit = woodSellUnit;

        snap.StoneProdMo = stoneProdMo;
        snap.StoneDemandMo = stoneDemandMo;
        snap.StoneBuyUnit = stoneBuyUnit;
        snap.StoneSellUnit = stoneSellUnit;

        snap.IronProdMo = ironProdMo;
        snap.IronDemandMo = ironDemandMo;
        snap.IronBuyUnit = ironBuyUnit;
        snap.IronSellUnit = ironSellUnit;

        snap.WorkshopProdMo = wsProdMo;
        snap.HasWorkshopRawCap = wsProdMo > 1e-9 && (wsAnyFixedCap || wsSuppliedCapMo + 1e-6 < wsProdMo);
        snap.WorkshopRawCapMo = snap.HasWorkshopRawCap ? wsSuppliedCapMo : 0.0;
        snap.WorkshopRawCapFixed = wsAnyFixedCap;
        snap.WorkshopDemandMo = wsProdMo;
        snap.WorkshopBuyUnit = wsProdMo > 1e-9 ? wsBuyWeighted / wsProdMo : 58.0;
        snap.WorkshopSellUnit = wsProdMo > 1e-9 ? wsSellWeighted / wsProdMo : 30.0;

        snap.SecondaryWorkshopProdMo = ws2ProdMo;
        snap.HasSecondaryWorkshopRawCap = ws2HasCap;
        snap.SecondaryWorkshopRawCapMo = ws2CapMo;
        snap.SecondaryWorkshopRawCapFixed = ws2FixedCap;
        snap.SecondaryWorkshopDemandMo = ws2DemandMo;
        snap.SecondaryWorkshopBuyUnit = GoodBuyQuote(hud, Goods.STORED_FOOD_ALE) / 5.0;
        snap.SecondaryWorkshopSellUnit = hud->trade_sell_costs[GoodAle] > 0 ? hud->trade_sell_costs[GoodAle] / 5.0 : 10.0;
        return snap;
    }

    private FearPostureDecision EvaluateFrontierFearPosture(int tick, E.PlayStateReturnData* hud, List<Building> own = null)
    {
        FearEconomySnapshot snap = BuildFrontierFearSnapshot(tick, hud, own ?? lastSurveyOwn);
        FearPostureDecision dec = EconomyPolicy.SelectFearPosture3Way(snap);
        frontierFearDecision = dec;
        int clock = hud != null ? hud->game_time : tick;
        bool boomBlocked = dec.EconomyBoomForbidden || dec.NeutralizeBeforeFight || FrontierPeaceBoomBlocked(hud);

        // Emergency 1: Immediately exit Negative Fear (EconomyBoom) whenever forbidden (post-peace, <=800t peace left, or combat).
        if (boomBlocked && frontierActiveFearTarget == FearPosture.EconomyBoom)
        {
            FearPosture exitTarget = (snap.FightImminent && snap.CombatSurgeBonusGold > 0.0 && dec.Posture == FearPosture.CombatSurge)
                ? FearPosture.CombatSurge
                : FearPosture.Neutral;
            frontierActiveFearTarget = exitTarget;
            if (exitTarget == FearPosture.Neutral)
            {
                // Forced peace-end/combat neutralization of EconomyBoom -> Neutral must NOT impose
                // WartimeCombatSurgeDwellTicks against the first post-peace entry into CombatSurge (+5).
                hasFearSwitchClock = false;
                lastFearSwitchWasForcedBoomExit = true;
            }
            else
            {
                lastFearPostureSwitchClock = clock;
                hasFearSwitchClock = true;
                lastFearSwitchWasForcedBoomExit = false;
            }
            return dec;
        }

        // Emergency 2: Decisive battle CombatSurge (+5) immediately preempts Neutral when justified by combat bonus,
        // unless we recently tore down Good Fear structures in wartime or exited wartime CombatSurge within the dwell window.
        bool recentWartimeCombatSurgeChurn = !peaceActive &&
            ((hasGoodFearDemolishClock && lastGoodFearDemolishWasWartime && clock - lastGoodFearDemolishClock < WartimeCombatSurgeDwellTicks) ||
             (hasWartimeCombatSurgeExitClock && frontierActiveFearTarget == FearPosture.Neutral &&
              clock - lastWartimeCombatSurgeExitClock < WartimeCombatSurgeDwellTicks));
        if (!recentWartimeCombatSurgeChurn && snap.FightImminent && snap.CombatSurgeBonusGold > 0.0 &&
            dec.Posture == FearPosture.CombatSurge && frontierActiveFearTarget != FearPosture.CombatSurge)
        {
            frontierActiveFearTarget = FearPosture.CombatSurge;
            lastFearPostureSwitchClock = clock;
            hasFearSwitchClock = true;
            lastFearSwitchWasForcedBoomExit = false;
            return dec;
        }

        // Hard safety gate: never enter EconomyBoom once peace ends or within 800 ticks of peace end.
        if (dec.Posture == FearPosture.EconomyBoom && boomBlocked)
            return dec;

        if (dec.Posture != frontierActiveFearTarget)
        {
            double curScore = frontierActiveFearTarget == FearPosture.EconomyBoom ? dec.ScoreBoom
                : frontierActiveFearTarget == FearPosture.CombatSurge ? dec.ScoreCombat : dec.ScoreNeutral;
            double newScore = dec.Posture == FearPosture.EconomyBoom ? dec.ScoreBoom
                : dec.Posture == FearPosture.CombatSurge ? dec.ScoreCombat : dec.ScoreNeutral;
            bool curMet = frontierActiveFearTarget == FearPosture.EconomyBoom ? dec.TargetMetBoom
                : frontierActiveFearTarget == FearPosture.CombatSurge ? dec.TargetMetCombat : dec.TargetMetNeutral;
            bool newMet = dec.Posture == FearPosture.EconomyBoom ? dec.TargetMetBoom
                : dec.Posture == FearPosture.CombatSurge ? dec.TargetMetCombat : dec.TargetMetNeutral;
            int requiredDwell;
            if (!peaceActive && frontierActiveFearTarget == FearPosture.CombatSurge)
            {
                // Hold wartime CombatSurge (+5) through brief battle lulls before tearing down Good Fear.
                requiredDwell = WartimeCombatSurgeDwellTicks;
            }
            else if (!peaceActive && dec.Posture == FearPosture.CombatSurge)
            {
                // Enforce WartimeCombatSurgeDwellTicks strictly for wartime CombatSurge -> Neutral -> CombatSurge
                // anti-churn oscillations, never on the first post-peace entry after a forced EconomyBoom -> Neutral exit.
                requiredDwell = (hasWartimeCombatSurgeExitClock || (hasGoodFearDemolishClock && lastGoodFearDemolishWasWartime))
                    ? WartimeCombatSurgeDwellTicks
                    : (lastFearSwitchWasForcedBoomExit ? 0 : FearPostureDwellTicks);
            }
            else
            {
                requiredDwell = FearPostureDwellTicks;
            }
            bool dwellPassed = !hasFearSwitchClock || clock - lastFearPostureSwitchClock >= requiredDwell;
            if (!peaceActive && dec.Posture == FearPosture.CombatSurge &&
                hasWartimeCombatSurgeExitClock && clock - lastWartimeCombatSurgeExitClock < WartimeCombatSurgeDwellTicks)
            {
                dwellPassed = false;
            }
            bool popularityEmergency = !curMet && newMet && hud != null && hud->popularity < 65;

            bool allowSwitch = false;
            if (popularityEmergency)
            {
                allowSwitch = true;
            }
            else if (dwellPassed)
            {
                int goodRebuildCooldown = (!peaceActive && lastGoodFearDemolishWasWartime) ? WartimeCombatSurgeDwellTicks : FearPostureDwellTicks;
                bool rebuildBlocked =
                    (dec.Posture == FearPosture.EconomyBoom && hasBadFearDemolishClock && clock - lastBadFearDemolishClock < FearPostureDwellTicks) ||
                    (dec.Posture == FearPosture.CombatSurge && hasGoodFearDemolishClock && clock - lastGoodFearDemolishClock < goodRebuildCooldown);
                if (!rebuildBlocked)
                {
                    bool curLosingPopularity = !curMet && newMet && (hud == null || hud->popularity < 75);
                    if (curLosingPopularity || newScore > curScore + FearSwitchHysteresisGold)
                        allowSwitch = true;
                }
            }

            if (allowSwitch)
            {
                if (!peaceActive && frontierActiveFearTarget == FearPosture.CombatSurge && dec.Posture == FearPosture.Neutral)
                {
                    lastWartimeCombatSurgeExitClock = clock;
                    hasWartimeCombatSurgeExitClock = true;
                }
                frontierActiveFearTarget = dec.Posture;
                lastFearPostureSwitchClock = clock;
                hasFearSwitchClock = true;
                lastFearSwitchWasForcedBoomExit = false;
            }
        }
        return dec;
    }

    private void ResolveDeleteTile(Building target, out int tx, out int ty)
    {
        ResolveDeleteTile(target, 0, out tx, out ty);
    }

    private void ResolveDeleteTile(Building target, int attempt, out int tx, out int ty)
    {
        tx = target.X;
        ty = target.Y;
        var read = layerTerrain ?? Terrain;
        if (read == null || !GameWorld.ContainsCoordinate(target.X, target.Y)) return;

        var candidates = new List<int>();
        var seen = new HashSet<int>();
        Action<int, int> addCandidate = (px, py) => {
            if (!GameWorld.ContainsCoordinate(px, py)) return;
            if (Math.Abs(px - target.X) > 5 || Math.Abs(py - target.Y) > 5) return;
            int cell = EstateCell(px, py);
            if (seen.Add(cell)) candidates.Add(cell);
        };

        // Scan [-3..4, -3..4] around native origin (covers 1x1..5x5 footprints including Dancing Bear 103 and Dungeon).
        var solidMatches = new List<int>();
        var otherMatches = new List<int>();
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        for (int dx = -3; dx <= 4; dx++)
        {
            for (int dy = -3; dy <= 4; dy++)
            {
                int px = target.X + dx, py = target.Y + dy;
                if (!GameWorld.ContainsCoordinate(px, py)) continue;
                var info = read(px, py);
                if (info.structure_layer != target.Id) continue;
                if (px < minX) minX = px;
                if (px > maxX) maxX = px;
                if (py < minY) minY = py;
                if (py > maxY) maxY = py;
                int cell = EstateCell(px, py);
                if (info.path_connection_layer == 0) solidMatches.Add(cell);
                else otherMatches.Add(cell);
            }
        }

        if (solidMatches.Count > 0 || otherMatches.Count > 0)
        {
            int midX = (minX + maxX) / 2;
            int midY = (minY + maxY) / 2;
            bool preferCenter = target.Type == DancingBear || target.Type == Maypole || target.Type == Dungeon;
            Comparison<int> rankCell = (a, b) => {
                int ax = a / GameWorld.NativeWidth, ay = a % GameWorld.NativeWidth;
                int bx = b / GameWorld.NativeWidth, by = b % GameWorld.NativeWidth;
                if (preferCenter)
                {
                    int da = Math.Abs(ax - midX) + Math.Abs(ay - midY);
                    int db = Math.Abs(bx - midX) + Math.Abs(by - midY);
                    if (da != db) return da.CompareTo(db);
                }
                else
                {
                    bool aOrigin = ax == target.X && ay == target.Y;
                    bool bOrigin = bx == target.X && by == target.Y;
                    if (aOrigin != bOrigin) return aOrigin ? -1 : 1;
                }
                int distA = Math.Abs(ax - midX) + Math.Abs(ay - midY);
                int distB = Math.Abs(bx - midX) + Math.Abs(by - midY);
                if (distA != distB) return distA.CompareTo(distB);
                return ax != bx ? ax.CompareTo(bx) : ay.CompareTo(by);
            };
            solidMatches.Sort(rankCell);
            otherMatches.Sort(rankCell);
            if (preferCenter && solidMatches.Count > 0)
            {
                // Probe center first, then distinct inner/origin/corner tiles within the bounded retry budget.
                addCandidate(solidMatches[0] / GameWorld.NativeWidth, solidMatches[0] % GameWorld.NativeWidth);
                if (solidMatches.Contains(EstateCell(target.X + 1, target.Y + 1)))
                    addCandidate(target.X + 1, target.Y + 1);
                if (solidMatches.Contains(EstateCell(target.X, target.Y)))
                    addCandidate(target.X, target.Y);
                if (solidMatches.Contains(EstateCell(maxX, maxY)))
                    addCandidate(maxX, maxY);
            }
            for (int i = 0; i < solidMatches.Count; i++)
                addCandidate(solidMatches[i] / GameWorld.NativeWidth, solidMatches[i] % GameWorld.NativeWidth);
            for (int i = 0; i < otherMatches.Count; i++)
                addCandidate(otherMatches[i] / GameWorld.NativeWidth, otherMatches[i] % GameWorld.NativeWidth);
        }

        int[][] fallbackOffsets = target.Type == DancingBear
            ? new[] {
                new[] { 2, 2 }, new[] { 1, 1 }, new[] { 0, 0 },
                new[] { 2, 1 }, new[] { 1, 2 }, new[] { 1, 0 },
                new[] { 0, 1 }, new[] { -1, -1 }, new[] { 3, 3 }
            }
            : target.Type == Maypole || target.Type == Dungeon
            ? new[] {
                new[] { 1, 1 }, new[] { 2, 2 }, new[] { 0, 0 },
                new[] { 1, 0 }, new[] { 0, 1 }, new[] { -1, -1 }
            }
            : new[] {
                new[] { 0, 0 }, new[] { 1, 1 }, new[] { 1, 0 },
                new[] { 0, 1 }, new[] { 2, 2 }, new[] { -1, -1 }
            };
        for (int i = 0; i < fallbackOffsets.Length; i++)
            addCandidate(target.X + fallbackOffsets[i][0], target.Y + fallbackOffsets[i][1]);

        if (candidates.Count == 0) return;
        int idx = attempt >= 0 ? attempt % candidates.Count : 0;
        tx = candidates[idx] / GameWorld.NativeWidth;
        ty = candidates[idx] % GameWorld.NativeWidth;
    }

    private bool TryDemolishFearBuilding(int tick, int clock, List<Building> candidates, string reason)
    {
        if (candidates == null || candidates.Count == 0 || playerOrders == null) return false;
        if (pendingFearDeletes == null) pendingFearDeletes = new Dictionary<uint, int>();
        if (fearDeleteAttempts == null) fearDeleteAttempts = new Dictionary<uint, int>();
        if (unDeletableFearStructures == null) unDeletableFearStructures = new HashSet<uint>();

        // Pass 1: Prefer a building never yet sent a delete command so every structure gets a turn before any retry.
        // Pass 2: Otherwise retry the oldest expired pending delete up to MaxFearDeleteRetries, rotating footprint offsets
        // and blacklisting un-deletable serials so failed deletes never loop forever.
        Building chosen = null;
        int chosenAttempt = 0;
        int oldestExpiry = int.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            Building b = candidates[i];
            if (b == null || b.Owner != seat || IsKeep(b.Type)) continue;
            if (unDeletableFearStructures.Contains(b.Serial)) continue;
            int attempts;
            fearDeleteAttempts.TryGetValue(b.Serial, out attempts);
            int exp;
            if (!pendingFearDeletes.TryGetValue(b.Serial, out exp))
            {
                if (attempts >= MaxFearDeleteRetries)
                {
                    unDeletableFearStructures.Add(b.Serial);
                    Log(tick, "Fear posture: blacklisting un-deletable structure " + b.Type +
                        " (id " + b.Id + ", serial " + b.Serial + ") after " + attempts + " attempts.");
                    continue;
                }
                chosen = b;
                chosenAttempt = attempts;
                break;
            }
            if (clock >= exp)
            {
                if (attempts >= MaxFearDeleteRetries)
                {
                    unDeletableFearStructures.Add(b.Serial);
                    Log(tick, "Fear posture: blacklisting un-deletable structure " + b.Type +
                        " (id " + b.Id + ", serial " + b.Serial + ") after " + attempts + " attempts.");
                    continue;
                }
                if (exp < oldestExpiry)
                {
                    oldestExpiry = exp;
                    chosen = b;
                    chosenAttempt = attempts;
                }
            }
        }
        if (chosen == null) return false;

        int tx, ty;
        ResolveDeleteTile(chosen, chosenAttempt, out tx, out ty);
        playerOrders.DeleteBuilding(chosen, tx, ty);
        pendingFearDeletes[chosen.Serial] = clock + FearDeleteSettleTicks;
        fearDeleteAttempts[chosen.Serial] = chosenAttempt + 1;
        Log(tick, "Fear posture: demolishing structure " + chosen.Type + " (id " + chosen.Id + ") at " +
            tx + "," + ty + " (attempt " + (chosenAttempt + 1) + "/" + MaxFearDeleteRetries + ") for " + reason + ".");
        return true;
    }

    private bool NeutralizeFrontierNegativeFear(int tick, E.PlayStateReturnData* hud, List<Building> own, List<Building> buildings)
    {
        if (frontierName == null || home == null || own == null) return false;
        bool economyBoomBlocked = FrontierPeaceBoomBlocked(hud);
        bool combatImminent = FrontierCombatImminent(tick, hud);
        if (hud != null)
        {
            EvaluateFrontierFearPosture(tick, hud, own);
            combatImminent |= frontierFearDecision.NeutralizeBeforeFight || frontierFearDecision.EconomyBoomForbidden;
        }
        if (!combatImminent && !economyBoomBlocked) return false;

        var ownBad = own.Where(b => IsBadFearStructure(b.Type)).OrderBy(b => b.Id).ToList();
        if (frontierActiveFearTarget == FearPosture.EconomyBoom)
        {
            frontierActiveFearTarget = hud != null && frontierFearDecision.Posture == FearPosture.CombatSurge &&
                FrontierCombatImminent(tick, hud)
                ? FearPosture.CombatSurge
                : FearPosture.Neutral;
            if (frontierActiveFearTarget == FearPosture.Neutral)
            {
                hasFearSwitchClock = false;
                lastFearSwitchWasForcedBoomExit = true;
            }
        }
        if (ownBad.Count == 0) return false;
        int clock = hud != null ? hud->game_time : tick;
        return TryDemolishFearBuilding(tick, clock, ownBad, "imminent battle neutralization (prevent -25% combat penalty)");
    }

    private BuildOption SelectCostOptimalFearOption(FearPosture posture)
    {
        var check = mapperAvailable ?? E.IsMapperAvailable;
        string[] keys = posture == FearPosture.EconomyBoom
            ? new[] { "cesspit", "dunkingstool", "dungeon", "gallows" }
            : new[] { "dancingbear", "maypole", "garden" };
        for (int i = 0; i < keys.Length; i++)
        {
            BuildOption opt = BuildOption.Find(keys[i]);
            if (opt != null && check((int)opt.Mapper)) return opt;
        }
        return null;
    }

    private static void FearFootprintBounds(int structureType, out int minOff, out int maxOff)
    {
        // Verified DE 2.8.2 (CrusaderDE.dll 0x6a190):
        //   - Dungeon (307), Cess Pit (301..304), Dancing Bear (324): 5x5 [-2..+2]
        //   - Maypole (175): 3x3 [-1..+1]
        //   - Garden (160): 2x2 [-1..0]
        if (structureType == Dungeon || structureType == DancingBear || IsBadFearStructure(structureType))
        {
            minOff = -2;
            maxOff = 2;
            return;
        }
        if (structureType == Garden)
        {
            minOff = -1;
            maxOff = 0;
            return;
        }
        minOff = -1;
        maxOff = 1;
    }

    private static int CombatSurgeGoodTarget(int population, int currentFearFactor)
    {
        int baseNeeded = EconomyPolicy.FearBuildingCount(population);
        if (currentFearFactor >= 1) return baseNeeded;
        // DE 2.8.2 requires enough Good Fear structures relative to population to cross hud->fear_factor >= +1
        // (1-2 Dancing Bears leave fear_factor == 0!). Expand target boundedly until +1 registers live.
        int minForPlusOne = Math.Max(baseNeeded + 3, (population > 0 ? population / 12 : 0) + 3);
        return Math.Min(14, minForPlusOne);
    }

    private List<BuildOption> OrderedFearOptions(FearPosture posture)
    {
        var check = mapperAvailable ?? E.IsMapperAvailable;
        string[] keys = posture == FearPosture.EconomyBoom
            ? new[] { "cesspit", "dunkingstool", "dungeon", "gallows" }
            : new[] { "dancingbear", "maypole", "garden" };
        var result = new List<BuildOption>();
        for (int i = 0; i < keys.Length; i++)
        {
            BuildOption opt = BuildOption.Find(keys[i]);
            if (opt != null && check((int)opt.Mapper)) result.Add(opt);
        }
        return result;
    }

    private static void ReligionFootprintBounds(ReligionTier tier, out int minOff, out int maxOff)
    {
        switch (tier)
        {
            case ReligionTier.Cathedral:
                minOff = -6;
                maxOff = 6;
                return;
            case ReligionTier.Church:
                minOff = -4;
                maxOff = 4;
                return;
            default:
                minOff = -3;
                maxOff = 2;
                return;
        }
    }

    private static BuildOption ReligionBuildOption(ReligionTier tier)
    {
        switch (tier)
        {
            case ReligionTier.Chapel: return BuildOption.Find("chapel");
            case ReligionTier.Church: return BuildOption.Find("church");
            case ReligionTier.Cathedral: return BuildOption.Find("cathedral");
            default: return null;
        }
    }

    private bool IsCivicTileBlockedByProtection(int type, int px, int py, HashSet<int> stockpileReserve)
    {
        if (!GameWorld.ContainsCoordinate(px, py)) return true;
        if (curtain != null)
        {
            if (Reserved(px, py)) return true;
        }
        else if (frontierEarlyPost != null && frontierEarlyPost.Any(s => Math.Abs(s.X - px) <= 3 && Math.Abs(s.Y - py) <= 3))
        {
            return true;
        }
        if (reservedOuter != null && reservedOuter.Reserved(px, py)) return true;
        if (InnerLayer != null && (InnerLayer.Reserved(px, py) || InnerLayer.BlocksGateOutlet(px, py, true))) return true;
        if (shared != null && (shared.Reserved(px, py) || shared.BlocksGateOutlet(px, py, true))) return true;
        if (previousPerimeters != null)
        {
            for (int i = 0; i < previousPerimeters.Count; i++)
            {
                var p = previousPerimeters[i];
                if (p != null && (p.Reserved(px, py) || p.BlocksGateOutlet(px, py, true))) return true;
            }
        }
        if (FrontierResourceReserved(px, py) || FrontierMoatGroundReserved(px, py) || FrontierMineralReserved(type, px, py))
            return true;
        if (stockpileReserve != null && stockpileReserve.Contains(EstateCell(px, py))) return true;
        if (TileBlockedByInFlightSettlement(px, py)) return true;
        return false;
    }

    private bool IsCivicFootprintSafeAndClear(
        int type, int sx, int sy, int minOff, int maxOff,
        List<Building> buildings,
        List<TeamEnclosure.CapacitySite> corePads,
        List<Building> gates,
        HashSet<int> stockpileReserve,
        Func<int, int, E.LogicDebugInfo> read)
    {
        if (home == null || !GameWorld.ContainsCoordinate(sx, sy)) return false;
        if (buildings != null && !WithinKeepEstate(home, buildings, sx, sy)) return false;

        int halfExtent = Math.Max(-minOff, maxOff);
        // Never clog the keep doorway or keep perimeter.
        if (Math.Abs(sx - (home.X + 3)) <= 5 + halfExtent && Math.Abs(sy - (home.Y + 3)) <= 5 + halfExtent)
            return false;

        // Never block reserved core castle pads or in-flight castle service attempts.
        int padClearance = Math.Max(7, halfExtent + 5);
        if (corePads != null)
        {
            for (int i = 0; i < corePads.Count; i++)
            {
                var pad = corePads[i];
                if (Math.Abs(pad.X - sx) < padClearance && Math.Abs(pad.Y - sy) < padClearance)
                    return false;
            }
        }
        if (layerServiceAttempts != null)
        {
            for (int i = 0; i < layerServiceAttempts.Count; i++)
            {
                var a = layerServiceAttempts[i];
                if (Math.Abs(a.X - sx) < padClearance && Math.Abs(a.Y - sy) < padClearance)
                    return false;
            }
        }
        if (FootprintOverlapsInFlightSettlement(type, sx, sy))
            return false;

        // Never block standing gatehouses (keeps worker/troop gate approaches open).
        int gateClearance = 5 + halfExtent;
        if (gates != null)
        {
            for (int i = 0; i < gates.Count; i++)
            {
                var g = gates[i];
                if (Math.Abs(sx - (g.X + 2)) <= gateClearance && Math.Abs(sy - (g.Y + 2)) <= gateClearance)
                    return false;
            }
        }

        // Never overlap standing civic/fear/religion structures even if synthetic terrain did not paint structure_layer.
        if (buildings != null)
        {
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                if (b == null || b.Owner != seat) continue;
                if (IsFearStructure(b.Type) || IsReligionStructure(b.Type))
                {
                    int bHalf = b.Type == Cathedral ? 6 : b.Type == Church ? 4 : b.Type == Chapel ? 3 : b.Type == Dungeon ? 2 : 1;
                    if (Math.Abs(sx - b.X) <= halfExtent + bHalf + 1 && Math.Abs(sy - b.Y) <= halfExtent + bHalf + 1)
                        return false;
                }
            }
        }

        // Never place within enemy combat reach.
        if (observedEnemyTroops != null)
        {
            for (int i = 0; i < observedEnemyTroops.Count; i++)
            {
                if (observedEnemyTroops[i].Distance(sx, sy) <= 28) return false;
            }
        }

        // Reject any footprint or 1-tile walking border colliding with Stockpile #2, walls, gates, or moats.
        for (int dx = minOff - 1; dx <= maxOff + 1; dx++)
        {
            for (int dy = minOff - 1; dy <= maxOff + 1; dy++)
            {
                int px = sx + dx, py = sy + dy;
                if (IsCivicTileBlockedByProtection(type, px, py, stockpileReserve))
                    return false;
            }
        }

        // Verify the entire building footprint is flat, clear, dry, non-oasis, and non-mineral.
        int baseHeight = -1;
        for (int dx = minOff; dx <= maxOff; dx++)
        {
            for (int dy = minOff; dy <= maxOff; dy++)
            {
                int px = sx + dx, py = sy + dy;
                var t = read(px, py);
                if (t.structure_layer != 0 || t.path_connection_layer <= 0 || TeamEnclosure.Wall(t) ||
                    t.occupancy_layer != 0 || EstateTree(t) ||
                    t.height_layer != t.default_height_layer ||
                    t.town_iron > 0 || t.town_stone_value > 0 || t.town_oasis > 0 ||
                    (t.logic_layer & WoodcutterBlockedLogic) != 0)
                    return false;
                if (baseHeight < 0) baseHeight = t.default_height_layer;
                else if (t.default_height_layer != baseHeight) return false;
            }
        }

        // Require at least one clear walkable rim tile so no building boxes itself or a narrow aisle in.
        bool hasWalkableRim = false;
        for (int off = minOff; off <= maxOff && !hasWalkableRim; off++)
        {
            int[][] rim = {
                new[] { sx + off, sy + minOff - 1 },
                new[] { sx + off, sy + maxOff + 1 },
                new[] { sx + minOff - 1, sy + off },
                new[] { sx + maxOff + 1, sy + off }
            };
            for (int i = 0; i < rim.Length; i++)
            {
                int rx = rim[i][0], ry = rim[i][1];
                if (!GameWorld.ContainsCoordinate(rx, ry)) continue;
                var rt = read(rx, ry);
                if (rt.structure_layer == 0 && rt.path_connection_layer > 0 && !TeamEnclosure.Wall(rt) &&
                    rt.height_layer == rt.default_height_layer &&
                    (rt.logic_layer & WoodcutterBlockedLogic) == 0)
                {
                    hasWalkableRim = true;
                    break;
                }
            }
        }
        return hasWalkableRim;
    }

    private List<TeamEnclosure.CapacitySite> CollectProtectedCorePads(List<Building> buildings)
    {
        var pads = new List<TeamEnclosure.CapacitySite>();
        if (InnerLayer != null && buildings != null)
            pads.AddRange(LayerSlots(InnerLayer, buildings, 1));
        if (layerCapacity != null)
        {
            foreach (var list in layerCapacity.Values)
            {
                if (list != null) pads.AddRange(list);
            }
        }
        return pads;
    }

    private bool FindSafeFearPlacementSite(BuildOption option, int clock, List<Building> own, List<Building> buildings,
        out int x, out int y, out string why)
    {
        x = y = 0;
        why = "no safe protected fear structure site available";
        if (option == null || home == null) return false;
        var baseRead = layerTerrain ?? Terrain;
        if (baseRead == null) return false;

        var tileCache = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            int cell = EstateCell(px, py);
            E.LogicDebugInfo cached;
            if (!tileCache.TryGetValue(cell, out cached)) tileCache[cell] = cached = baseRead(px, py);
            return cached;
        };

        int type = (int)option.Structure;
        int minOff, maxOff;
        FearFootprintBounds(type, out minOff, out maxOff);
        var stockpileReserve = StockpileExpansionReserve(buildings, InnerLayer, read);
        var corePads = CollectProtectedCorePads(buildings);
        var gates = buildings == null ? new List<Building>()
            : buildings.Where(b => TeamEnclosure.Gate(b.Type) && (b.Owner == seat || (alliedLords != null && alliedLords.Contains(b.Owner)))).ToList();
        var protectedEnclosure = shared ?? InnerLayer;

        int exDx = enemy != null ? enemy.X - home.X : 0;
        int exDy = enemy != null ? enemy.Y - home.Y : 0;

        bool found = false;
        int bestTier = int.MaxValue;
        int bestScore = int.MaxValue;
        int bestX = 0, bestY = 0;
        bool bestProtected = false;

        for (int radius = 8; radius <= 34; radius += 2)
        {
            for (int dx = -radius; dx <= radius; dx += 2)
            {
                for (int dy = -radius; dy <= radius; dy += 2)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius) continue;
                    int sx = home.X + dx, sy = home.Y + dy;
                    if (!GameWorld.ContainsCoordinate(sx, sy) || IsFearSiteRejected(sx, sy, clock)) continue;

                    bool inProtected = protectedEnclosure != null && protectedEnclosure.ContainsInterior(sx, sy, 3);
                    if (!inProtected && InnerLayer != null && InnerLayer.ContainsInterior(sx, sy, 3))
                        inProtected = true;

                    bool awayFromEnemy = enemy == null || (long)dx * exDx + (long)dy * exDy <= 0;
                    int tier = inProtected ? 0 : (awayFromEnemy ? 1 : 2);
                    if (found && tier > bestTier) continue;

                    if (!IsCivicFootprintSafeAndClear(type, sx, sy, minOff, maxOff, buildings, corePads, gates, stockpileReserve, read))
                        continue;

                    int dist = Math.Abs(dx) + Math.Abs(dy);
                    int score = dist;
                    if (!found || tier < bestTier || (tier == bestTier && (score < bestScore ||
                        (score == bestScore && (sx < bestX || (sx == bestX && sy < bestY))))))
                    {
                        found = true;
                        bestTier = tier;
                        bestScore = score;
                        bestX = sx;
                        bestY = sy;
                        bestProtected = inProtected;
                    }
                }
            }
            if (found && bestTier == 0) break;
        }

        if (!found) return false;
        x = bestX;
        y = bestY;
        why = (bestProtected ? "protected interior" : "safe back-of-keep") + " fear site clear of core pads, stockpile #2, gates, and walls";
        return true;
    }

    private bool ManageFrontierFearPosture(int tick, E.PlayStateReturnData* hud, List<Building> own, List<Building> buildings, Battlefield board)
    {
        if (frontierName == null || home == null || hud == null || own == null) return false;
        if (hud->population <= 0) return false;

        FearPostureDecision dec = EvaluateFrontierFearPosture(tick, hud, own);
        FearPosture target = frontierActiveFearTarget;
        int clock = hud->game_time;
        int needed = EconomyPolicy.FearBuildingCount(hud->population);
        var ownBad = own.Where(b => IsBadFearStructure(b.Type)).OrderBy(b => b.Id).ToList();
        var ownGood = own.Where(b => IsGoodFearStructure(b.Type)).OrderBy(b => b.Id).ToList();
        int effectiveBad = Math.Max(ownBad.Count, Math.Max(0, hud->bad_things));
        int effectiveGood = Math.Max(ownGood.Count, Math.Max(0, hud->good_things));
        bool boomBlocked = dec.NeutralizeBeforeFight || dec.EconomyBoomForbidden ||
            FrontierPeaceBoomBlocked(hud) || FrontierCombatImminent(tick, hud);

        // Hard safety invariant: never allow Bad Fear structures post-peace, during imminent battle, or <=800t peace-end window.
        if (boomBlocked)
        {
            if (ownBad.Count > 0)
                return TryDemolishFearBuilding(tick, clock, ownBad, "imminent battle neutralization (prevent -25% combat penalty)");
            if (target == FearPosture.EconomyBoom)
            {
                target = frontierActiveFearTarget = FearPosture.Neutral;
                hasFearSwitchClock = false;
                lastFearSwitchWasForcedBoomExit = true;
            }
        }

        if (target == FearPosture.Neutral)
        {
            if (ownBad.Count > 0 && (boomBlocked || tick >= nextFearActionTick))
            {
                if (TryDemolishFearBuilding(tick, clock, ownBad, "switching Fear posture to Neutral (0)"))
                {
                    if (!boomBlocked)
                    {
                        nextFearActionTick = tick + FearBuildCadenceTicks;
                        lastBadFearDemolishClock = clock;
                        hasBadFearDemolishClock = true;
                    }
                    return true;
                }
            }
            if (FrontierEconomyActive && ownGood.Count > 0 && tick >= nextFearActionTick)
            {
                if (TryDemolishFearBuilding(tick, clock, ownGood, "removing +5 slack penalty for Neutral (0)"))
                {
                    nextFearActionTick = tick + FearBuildCadenceTicks;
                    lastGoodFearDemolishClock = clock;
                    hasGoodFearDemolishClock = true;
                    lastGoodFearDemolishWasWartime = !peaceActive;
                    return true;
                }
            }
            return false;
        }

        if (target == FearPosture.EconomyBoom)
        {
            if (ownGood.Count > 0 && tick >= nextFearActionTick)
            {
                if (TryDemolishFearBuilding(tick, clock, ownGood, "clearing Good structures before -5 EconomyBoom"))
                {
                    nextFearActionTick = tick + FearBuildCadenceTicks;
                    return true;
                }
            }
            bool badRebuildCooling = hasBadFearDemolishClock && clock - lastBadFearDemolishClock < FearPostureDwellTicks;
            if (!boomBlocked && !badRebuildCooling && dec.Posture == FearPosture.EconomyBoom &&
                ownGood.Count == 0 && effectiveBad < needed &&
                hud->fear_factor > -5 && tick >= nextFearActionTick)
            {
                BuildOption opt = SelectCostOptimalFearOption(FearPosture.EconomyBoom);
                if (opt == null) return false;
                int structType = (int)opt.Structure;
                if (settlementRequests != null && settlementRequests.ContainsKey(structType)) return false;
                int cost = MapperGoldCost(opt.Mapper);
                if (frontierFearSpendGold + cost > MaxFearMatchSpendGold) return false;
                int availGold = LiveAvailableGold(hud, PendingGoldDebits(clock), 0);
                if (availGold - cost < WorkforceBudget.OperatingCashReserve) return false;
                int x, y;
                string why;
                if (!FindSafeFearPlacementSite(opt, clock, own, buildings, out x, out y, out why))
                {
                    nextFearActionTick = tick + 300;
                    return false;
                }
                var plan = new Plan(opt.Name, needed, 34);
                if (TryFrontierSettlementBuild(plan, tick, hud, own, board, x, y, why))
                {
                    frontierFearSpendGold += cost;
                    nextFearActionTick = tick + FearBuildCadenceTicks;
                    return true;
                }
            }
            return false;
        }

        // target == FearPosture.CombatSurge (+5)
        if (ownBad.Count > 0)
        {
            if (TryDemolishFearBuilding(tick, clock, ownBad, "clearing Bad structures before +5 CombatSurge"))
            {
                if (!boomBlocked) nextFearActionTick = tick + FearBuildCadenceTicks;
                return true;
            }
        }
        int goodRebuildCooldown = (!peaceActive && lastGoodFearDemolishWasWartime) ? WartimeCombatSurgeDwellTicks : FearPostureDwellTicks;
        bool goodRebuildCooling = hasGoodFearDemolishClock && clock - lastGoodFearDemolishClock < goodRebuildCooldown;
        int goodTarget = CombatSurgeGoodTarget(hud->population, hud->fear_factor);
        bool keepBuildingGood = dec.Posture == FearPosture.CombatSurge || (hud->fear_factor < 1 && ownBad.Count == 0);
        if (!goodRebuildCooling && keepBuildingGood &&
            ownBad.Count == 0 && effectiveGood < goodTarget &&
            hud->fear_factor < 5 && tick >= nextFearActionTick)
        {
            var options = OrderedFearOptions(FearPosture.CombatSurge);
            if (options.Count == 0) return false;
            int availGold = LiveAvailableGold(hud, PendingGoldDebits(clock), 0);
            int cashReserve = GoodFearCashReserve(hud);
            bool anyInFlight = false;
            for (int oi = 0; oi < options.Count; oi++)
            {
                BuildOption opt = options[oi];
                int structType = (int)opt.Structure;
                if (settlementRequests != null && settlementRequests.ContainsKey(structType))
                {
                    anyInFlight = true;
                    continue;
                }
                int cost = MapperGoldCost(opt.Mapper);
                if (frontierFearSpendGold + cost > MaxFearMatchSpendGold) continue;
                if (availGold - cost < cashReserve) continue;
                int x, y;
                string why;
                if (!FindSafeFearPlacementSite(opt, clock, own, buildings, out x, out y, out why))
                    continue;
                var plan = new Plan(opt.Name, goodTarget, 34);
                if (TryFrontierSettlementBuild(plan, tick, hud, own, board, x, y, why))
                {
                    frontierFearSpendGold += cost;
                    nextFearActionTick = tick + FearBuildCadenceTicks;
                    return true;
                }
            }
            if (!anyInFlight) nextFearActionTick = tick + 300;
        }
        return false;
    }

    // -----------------------------------------------------------------------------------------
    // Manhattan <= 40 Reach-Gated Religion Placement (Chapel 36, Church 37, Cathedral 38)
    // -----------------------------------------------------------------------------------------

    private double FrontierReligionHorizonMonths(E.PlayStateReturnData* hud)
    {
        if (hud == null)
            return peaceActive ? Math.Min(36.0, Math.Max(6.0, peaceMinutes * 3.0)) : 6.0;
        if (peaceActive)
        {
            if (peaceEndClock > 0)
            {
                int remTicks = peaceEndClock - hud->game_time;
                if (remTicks <= 0) return 0.5;
                double remMo = (double)remTicks / EconomyPolicy.TicksPerMonth;
                return remMo > 36.0 ? 36.0 : remMo;
            }
            double fallback = peaceMinutes > 0 ? peaceMinutes * 3.0 : 12.0;
            return fallback > 36.0 ? 36.0 : fallback;
        }
        if (frontierThreat > 0 || closeWorkforceThreat > 0 || castleDefenseStarted > 0 || frontierMarching)
            return 3.0;
        // Stable, wealthy late-game towns without active combat pressure can amortize permanent Church/Cathedral over 30m.
        if (hud->population >= 120 && hud->total_food >= 60 && hud->gold >= 1200)
            return 30.0;
        return 6.0;
    }

    private List<int> ReadLiveCivilianPositions(Battlefield board)
    {
        if (readCivilianPositions != null) return readCivilianPositions(seat);
        if (board == null) return null;
        return board.CivilianPositions(seat);
    }

    private static int CountCiviliansWithinReligionReach(int siteX, int siteY, List<int> civilianCells)
    {
        if (civilianCells == null) return -1;
        int count = 0;
        for (int i = 0; i < civilianCells.Count; i++)
        {
            int cell = civilianCells[i];
            int cx = cell / GameWorld.NativeWidth;
            int cy = cell % GameWorld.NativeWidth;
            if (EconomyPolicy.IsWithinReligionReach(siteX, siteY, cx, cy))
                count++;
        }
        return count;
    }

    private bool SelectFrontierReligionPlanAndSite(
        int tick, E.PlayStateReturnData* hud, List<Building> own, List<Building> buildings, Battlefield board,
        out ReligionColdStartDecision bestDecision, out int bestX, out int bestY, out int measuredReach, out string why)
    {
        bestDecision = default(ReligionColdStartDecision);
        bestX = bestY = 0;
        measuredReach = -1;
        why = "religion cold-start gates not met";
        if (frontierName == null || home == null || hud == null || own == null) return false;
        if (hud->population <= 0) return false;

        int existingCathedrals = own.Count(b => b.Type == Cathedral);
        if (existingCathedrals > 0)
        {
            why = "cathedral already standing";
            return false;
        }
        int existingChurches = own.Count(b => b.Type == Church);
        int existingChapels = own.Count(b => b.Type == Chapel);
        int existingTotal = existingChapels + existingChurches + existingCathedrals;
        ReligionTier existingMaxTier = existingChurches > 0 ? ReligionTier.Church
            : existingChapels > 0 ? ReligionTier.Chapel : ReligionTier.None;

        double horizonMo = FrontierReligionHorizonMonths(hud);
        if (horizonMo < EconomyPolicy.MinReligionHorizonMonths - 1e-9)
        {
            frontierReligionDecision = default(ReligionColdStartDecision);
            why = "cold-start religion horizon below 11m";
            return false;
        }

        int clock = hud->game_time;
        int availGold = LiveAvailableGold(hud, PendingGoldDebits(clock), 0);
        int nonTax25 = hud->upcoming_total_popularity - hud->tax_popularity;
        int baseNonTaxPop = nonTax25 >= 0 ? nonTax25 / 25 : (nonTax25 - 24) / 25;

        List<int> civilians = ReadLiveCivilianPositions(board);
        bool hasMeasuredCivilians = civilians != null && civilians.Count > 0;
        // When upgrading from an existing Chapel/Church, evaluate permanent base only (R = -1)
        // so we never double-count blessings or build a duplicate Chapel.
        bool evaluateBlessingReach = existingTotal == 0 && hasMeasuredCivilians;

        var baseRead = layerTerrain ?? Terrain;
        if (baseRead == null) return false;
        var tileCache = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            int cell = EstateCell(px, py);
            E.LogicDebugInfo cached;
            if (!tileCache.TryGetValue(cell, out cached)) tileCache[cell] = cached = baseRead(px, py);
            return cached;
        };

        var stockpileReserve = StockpileExpansionReserve(buildings, InnerLayer, read);
        var corePads = CollectProtectedCorePads(buildings);
        var gates = buildings == null ? new List<Building>()
            : buildings.Where(b => TeamEnclosure.Gate(b.Type) && (b.Owner == seat || (alliedLords != null && alliedLords.Contains(b.Owner)))).ToList();
        var checkMapper = mapperAvailable ?? E.IsMapperAvailable;
        var protectedEnclosure = shared ?? InnerLayer;

        // Build deterministic candidate sites: civilian centroid (if measured) + concentric rings around keep.
        var candidateCells = new List<int>();
        var seen = new HashSet<int>();
        Action<int, int> addCandidate = (cx, cy) => {
            if (!GameWorld.ContainsCoordinate(cx, cy)) return;
            int cell = EstateCell(cx, cy);
            if (seen.Add(cell)) candidateCells.Add(cell);
        };

        if (evaluateBlessingReach)
        {
            long sumX = 0, sumY = 0;
            for (int i = 0; i < civilians.Count; i++)
            {
                sumX += civilians[i] / GameWorld.NativeWidth;
                sumY += civilians[i] % GameWorld.NativeWidth;
            }
            int centX = (int)(sumX / civilians.Count);
            int centY = (int)(sumY / civilians.Count);
            for (int r = 0; r <= 18; r += 3)
            {
                for (int dx = -r; dx <= r; dx += 3)
                {
                    for (int dy = -r; dy <= r; dy += 3)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                        addCandidate(centX + dx, centY + dy);
                    }
                }
            }
        }

        for (int r = 10; r <= 46; r += 3)
        {
            for (int dx = -r; dx <= r; dx += 3)
            {
                for (int dy = -r; dy <= r; dy += 3)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    addCandidate(home.X + dx, home.Y + dy);
                }
            }
        }

        bool found = false;
        ReligionColdStartDecision winningDec = default(ReligionColdStartDecision);
        int winX = 0, winY = 0, winReach = -1;
        bool winProtected = false;
        int winDist = int.MaxValue;

        // Pre-check unmeasured permanent-base fallback quickly if no live civilians are available.
        ReligionColdStartDecision unmeasuredFallback = default(ReligionColdStartDecision);
        if (!evaluateBlessingReach)
        {
            unmeasuredFallback = EconomyPolicy.EvaluateReligionColdStart(
                hud->population, hud->popularity, baseNonTaxPop, -1, horizonMo, availGold,
                WorkforceBudget.OperatingCashReserve, EconomyPolicy.DefaultReligionWorkerWagePerMonth, 0);
            if (!unmeasuredFallback.ShouldBuild || unmeasuredFallback.Tier <= existingMaxTier)
            {
                frontierReligionDecision = unmeasuredFallback;
                lastReligionMeasuredReach = -1;
                why = "unmeasured reach rejects Chapel and permanent Church/Cathedral threshold not met";
                return false;
            }
        }

        for (int i = 0; i < candidateCells.Count; i++)
        {
            int sx = candidateCells[i] / GameWorld.NativeWidth;
            int sy = candidateCells[i] % GameWorld.NativeWidth;
            if (IsReligionSiteRejected(sx, sy, clock)) continue;

            int reach = evaluateBlessingReach ? CountCiviliansWithinReligionReach(sx, sy, civilians) : -1;
            ReligionColdStartDecision dec = evaluateBlessingReach
                ? EconomyPolicy.EvaluateReligionColdStart(
                    hud->population, hud->popularity, baseNonTaxPop, reach, horizonMo, availGold,
                    WorkforceBudget.OperatingCashReserve, EconomyPolicy.DefaultReligionWorkerWagePerMonth, 0)
                : unmeasuredFallback;

            if (!dec.ShouldBuild || dec.Tier == ReligionTier.None || dec.Tier <= existingMaxTier)
                continue;

            BuildOption opt = ReligionBuildOption(dec.Tier);
            if (opt == null || !checkMapper((int)opt.Mapper)) continue;

            int minOff, maxOff;
            ReligionFootprintBounds(dec.Tier, out minOff, out maxOff);
            if (!IsCivicFootprintSafeAndClear((int)opt.Structure, sx, sy, minOff, maxOff, buildings, corePads, gates, stockpileReserve, read))
                continue;

            bool inProtected = (protectedEnclosure != null && protectedEnclosure.ContainsInterior(sx, sy, 3)) ||
                (InnerLayer != null && InnerLayer.ContainsInterior(sx, sy, 3));
            int dist = Math.Abs(sx - home.X) + Math.Abs(sy - home.Y);

            bool better = !found;
            if (!better)
            {
                if (dec.NetProfitGold > winningDec.NetProfitGold + 1e-6) better = true;
                else if (Math.Abs(dec.NetProfitGold - winningDec.NetProfitGold) <= 1e-6)
                {
                    if (reach > winReach) better = true;
                    else if (reach == winReach)
                    {
                        if (inProtected != winProtected) better = inProtected;
                        else if (dist < winDist) better = true;
                        else if (dist == winDist && (sx < winX || (sx == winX && sy < winY))) better = true;
                    }
                }
            }
            if (better)
            {
                found = true;
                winningDec = dec;
                winX = sx;
                winY = sy;
                winReach = reach;
                winProtected = inProtected;
                winDist = dist;
            }
        }

        if (!found)
        {
            frontierReligionDecision = default(ReligionColdStartDecision);
            lastReligionMeasuredReach = evaluateBlessingReach ? 0 : -1;
            why = evaluateBlessingReach
                ? "no safe religion site reached ceil(0.25*P) civilians within Manhattan<=40 or met permanent Church/Cathedral fallback"
                : "no safe flat footprint available for permanent Church/Cathedral";
            return false;
        }

        bestDecision = winningDec;
        bestX = winX;
        bestY = winY;
        measuredReach = winReach;
        frontierReligionDecision = winningDec;
        lastReligionMeasuredReach = winReach;
        lastReligionSiteX = winX;
        lastReligionSiteY = winY;
        why = winningDec.BlessingCredited
            ? "reach-gated " + winningDec.Tier + " reaching " + winReach + "/" + hud->population + " civilians within Manhattan<=40"
            : "permanent-base " + winningDec.Tier + " fallback (+" + winningDec.PermanentBaseBonus + " base, reach " +
                (winReach < 0 ? "unmeasured" : winReach + "/" + hud->population + " dispersed") + ")";
        return true;
    }

    private bool ManageFrontierReligion(int tick, E.PlayStateReturnData* hud, List<Building> own, List<Building> buildings, Battlefield board)
    {
        if (frontierName == null || home == null || hud == null || own == null) return false;
        if (tick < nextReligionCheckTick) return false;
        if (FrontierCombatImminent(tick, hud) || hud->total_food < 35) return false;
        if (settlementRequests != null &&
            (settlementRequests.ContainsKey(Chapel) || settlementRequests.ContainsKey(Church) || settlementRequests.ContainsKey(Cathedral)))
            return false;

        int clock = hud->game_time;
        if (workforce != null && !workforce.MayOpen(Chapel, 1, hud->peasants_available_for_troops, PendingWorkplace(clock), false))
            return false;

        nextReligionCheckTick = tick + ReligionCheckCadenceTicks;
        ReligionColdStartDecision dec;
        int x, y, reach;
        string why;
        if (!SelectFrontierReligionPlanAndSite(tick, hud, own, buildings, board, out dec, out x, out y, out reach, out why))
            return false;

        BuildOption opt = ReligionBuildOption(dec.Tier);
        if (opt == null) return false;
        var plan = new Plan(opt.Name, 1, 40);
        return TryFrontierSettlementBuild(plan, tick, hud, own, board, x, y, why);
    }
}
