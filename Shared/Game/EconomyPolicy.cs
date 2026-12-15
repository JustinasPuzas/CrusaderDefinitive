using System;

namespace Crusader.Game
{
    public enum FoodTradeMode
    {
        Sell = 0,
        Hybrid = 1,
        Buy = 2
    }

    public struct RationTaxDecision
    {
        public int Ration;
        public int TaxRate;
        public bool TargetMet;
        public int Fc25;
        public int ResFlr;
        public int SellFlr;
        public FoodTradeMode Mode;
    }

    public struct VarietyBuyDecision
    {
        public bool ShouldBuy;
        public int ShortfallPoints;
        public int StockedVarieties;
        public int SuggestedGoodId;
    }

    public struct FoodMixTarget
    {
        public int TargetVarieties;
        public int WheatFarms;
        public int Mills;
        public int Bakeries;
        public int DairyFarms;
        public int Orchards;
        public int Hunters;
        public bool ImportWheat;
        public double WheatImportMo;
        public double TotalDemandMo;
    }

    public enum WeaponWorkshopKind
    {
        Poleturner = 0,
        Armourer = 1,
        Blacksmith = 2
    }

    public enum WeaponSourceAction
    {
        Buy = 0,
        Forge = 1,
        MercenaryOrBuy = 2
    }

    public struct WeaponOrderDecision
    {
        public WeaponSourceAction Action;
        public int WorkshopCount;
        public int DeliveryTicks;
        public int WoodNeed;
        public int WoodLots;
        public int WoodExcess;
        public int IronNeed;
        public int IronLots;
        public int IronExcess;
        public int UpfrontGold;
        public int StockOpportunityCost;
        public int ExcessSellCredit;
        public int FullForgeCost;
        public int DirectBuyCost;
        public bool MeetsDelivery;
        public bool MeetsUpfront;
        public bool FullCheaperThanBuy;
        public bool SkippedForArabSwordsman;
    }

    public struct IronCashCropDecision
    {
        public bool ShouldBuildIronMine;
        public bool ShouldSellIron;
        public bool WoodSufficientForBuild;
        public bool WoodSufficientForExport;
        public int TargetIronMines;
        public int RequiredWoodReserve;
        public int RequiredWoodToBuild;
        public int ForgingIronReserve;
        public int SellableIronUnits;
        public int ExpectedGoldPerBatch;
    }

    public enum LeatherSupplyMode
    {
        None = 0,
        Produce = 1,
        BuyDirect = 2,
        ProduceAndBuy = 3
    }

    public struct LeatherSupplyDecision
    {
        public LeatherSupplyMode Mode;
        public int TargetDairies;
        public int TargetTanners;
        public bool AllowBuildDairy;
        public bool AllowBuildTanner;
        public bool ShouldBuyLeather;
        public int BuyCashReserve;
        public int StrandedCrossbows;
    }

    public enum RangedCompositionMode
    {
        MajorityArchers = 0,
        CrossbowPrimary = 1
    }

    public struct RangedCompositionDecision
    {
        public RangedCompositionMode Mode;
        public bool GrassScarce;
        public bool FletcherMakesBows;
        public int ArcherTargetPercent;
        public int CrossbowTargetPercent;
        public int PriorityTowerCrossbowSlots;
        public bool AllowGoldRichTowerCrossbows;
        public bool ScaleDairyTanner;
        public int BowStockReserve;
    }

    // Verified Crusader DE 2.8.2 O(1) food/ration/tax/sell, variety, hunting, weapon/leather sourcing,
    // iron-for-gold cash crop, and grass-aware ranged composition policy.
    // Pure C# 5 / .NET 4.x with zero per-call heap allocations.
    public static partial class EconomyPolicy
    {
        public const int MaxPopulation = 300;
        public const int RationLevels = 5;
        public const int TicksPerMonth = 800;
        public const int TicksPerPeaceMinute = 2400; // 40 TPS * 60s
        public const double PeaceReserveMonths = 2.5;
        public const double WarReserveMonthsNE = 6.0;
        public const int EmergencyFoodBuyFloor = 20;
        public const int FoodTradeHysteresisBand = 15;
        public const int BribeMaxPopularity = 55;
        public const int BribeEmergencyCashCushion = 40;
        public const int DeerEnemySafeRadius = 18;
        public const int MaxHunters = 6;
        public const int MaxInns = 10;

        // Verified DE 2.8.2 structure/market costs and Policy 4A weapon sourcing constants.
        public const int HovelWoodCost = 6;
        public const int HovelHousingSlots = 8;
        public const int QuarryWoodCost = 20;
        public const int OxTetherWoodCost = 5;
        public const int IronMineWoodCost = 20;
        public const int CoreFoodBuildWoodReserve = 15;
        public const int MinIronCashCropWoodReserve = 10;
        public const int ForgingIronPerWorkshop = 5;
        public const int IronSellLotSize = 5;
        public const int IronSellLotGold = 115; // 23g/unit (3.3x Stone's 7g/unit sell value)
        public const int DefaultWoodBuyLot = 20;
        public const int DefaultWoodSellUnit = 2;
        public const int DefaultIronBuyLot = 225;
        public const int DefaultIronSellUnit = 23;
        public const int WeaponOrderSetupTicks = 1000;
        // Policy 4A Poleturner baseline wood budget: 10w native MAPPER_POLETURNER build debit + 4w timber margin
        // so single-GoodWood Pike Q=10 (free housing) needs 24w -> 200g empty / 120g @ 20w / 100g @ >= 24w.
        public const int PoleturnerPolicyWoodCost = 14;
        public const int PoleturnerGoldCost = 100;
        public const int ArmourerWoodCost = 20;
        public const int ArmourerGoldCost = 100;
        public const int BlacksmithWoodCost = 20;
        public const int BlacksmithGoldCost = 200;
        public const int Policy4APoleturnerMinOrder = 10;
        public const int Policy4AArmourerMinOrder = 15;

        // Verified DE 2.8.2 Leather Armor supply and grass-scarce ranged composition constants.
        public const int TannerWoodCost = 10;
        public const int TannerGoldCost = 100;
        public const int DairyFarmWoodCost = 10;
        public const int LeatherBuyLotSize = 5;
        public const int LeatherBuyLotGold = 125; // 25g/unit
        public const int MinDairiesPerTanner = 2;
        public const int RecommendedDairiesPerTanner = 3;
        public const int MaxLeatherTanners = 3;
        public const int MinOasisForDairyTannerChain = 450;
        public const int MinPeaceTicksForLeatherChain = 12000; // 5.0m peace horizon
        public const int DefaultTowerCrossbowGoldRichFloor = 1000;
        public const int DefaultTowerCrossbowsPerTower = 4;
        public const int MaxPriorityTowerCrossbows = 12;

        // Verified DE 2.8.2 Goods enum IDs for pure data-only access without Assembly-CSharp references.
        public const int GoodIdWood = 2;
        public const int GoodIdRawHops = 3;
        public const int GoodIdStone = 4;
        public const int GoodIdIron = 6;
        public const int GoodIdRawWheat = 9;
        public const int GoodIdBread = 10;
        public const int GoodIdCheese = 11;
        public const int GoodIdMeat = 12;
        public const int GoodIdFruit = 13;
        public const int GoodIdAle = 14;
        public const int GoodIdFlour = 16;
        public const int GoodIdBows = 17;
        public const int GoodIdCrossbows = 18;
        public const int GoodIdSpears = 19;
        public const int GoodIdPikes = 20;
        public const int GoodIdMaces = 21;
        public const int GoodIdSwords = 22;
        public const int GoodIdLeatherArmour = 23;
        public const int GoodIdMetalArmour = 24;

        // Verified DE 2.8.2 monthly food-chain outputs (800 ticks/mo) and oasis plot footprints.
        // At P=100 Normal (15.69/mo, 1.25x = 19.61/mo): 3 Wheat + 1 Mill + 8 Bakeries vs 40 Orchards.
        public const double FoodSafetyFactor = 1.25;
        public const double WheatFarmBreadPerMo = 7.5;
        public const double MillBreadPerMo = 24.0;
        public const double BakeryBreadPerMo = 2.5;
        public const double DairyCheesePerMo = 0.60;
        public const double OrchardApplesPerMo = 0.50;
        public const double HunterMeatPerMo = 1.50;
        public const double BreadPerWheatUnit = 8.0;
        public const int WheatFarmOasisTiles = 81;
        public const int DairyFarmOasisTiles = 100;
        public const int OrchardOasisTiles = 100;

        // Precalculated 301 * 5 = 1,505 entries (~3 KB): ticks per 1 food unit consumed.
        // Verified DE 2.8.2 formula: r = {0, floor(1.5*P), 3*P, floor(4.5*P), 6*P}, T = floor(15000 / r) + 1.
        public static readonly ushort[] FoodTicksPerUnit = BuildFoodTicksPerUnit();

        public static readonly int[] RationHappiness = { -8, -4, 0, 4, 8 };
        public static readonly int[] TaxHappiness = { 7, 5, 3, 1, -2, -4, -6, -8, -12, -16, -20, -24 };
        // Monthly gold per peasant in tenths: -1.0 .. +2.0 gold/peasant/month.
        public static readonly int[] TaxGoldTenths = { -10, -8, -6, 0, 6, 8, 10, 12, 14, 16, 18, 20 };

        private static ushort[] BuildFoodTicksPerUnit()
        {
            var table = new ushort[(MaxPopulation + 1) * RationLevels];
            for (int p = 1; p <= MaxPopulation; p++)
            {
                int row = p * RationLevels;
                for (int rat = 1; rat < RationLevels; rat++)
                {
                    int r = ComputeFoodRateNumerator(p, rat);
                    table[row + rat] = r <= 0 ? (ushort)0 : (ushort)(15000 / r + 1);
                }
            }
            return table;
        }

        private static int ComputeFoodRateNumerator(int pop, int ration)
        {
            if (pop <= 0) return 0;
            switch (ration)
            {
                case 1: return (3 * pop) / 2;
                case 2: return 3 * pop;
                case 3: return (9 * pop) / 2;
                case 4: return 6 * pop;
                default: return 0;
            }
        }

        public static int FoodTicks(int pop, int ration)
        {
            if (pop <= 0 || ration <= 0) return 0;
            int clampedRat = ration > 4 ? 4 : ration;
            if (pop <= MaxPopulation)
                return FoodTicksPerUnit[pop * RationLevels + clampedRat];
            int r = ComputeFoodRateNumerator(pop, clampedRat);
            return r <= 0 ? 0 : (15000 / r + 1);
        }

        public static double FoodPerMonth(int pop, int ration)
        {
            int ticks = FoodTicks(pop, ration);
            return ticks <= 0 ? 0.0 : (double)TicksPerMonth / ticks;
        }

        public static int CeilMonthsFood(int pop, int ration, double months)
        {
            if (pop <= 0 || months <= 0.0) return 0;
            double rate = FoodPerMonth(pop, ration);
            if (rate <= 0.0) return 0;
            return (int)Math.Ceiling(rate * months);
        }

        public static int NormalEquivalentMonth(int pop)
        {
            return CeilMonthsFood(pop, 2, 1.0);
        }

        public static double TaxGoldPerMonth(int pop, int taxRate)
        {
            if (pop <= 0 || taxRate < 0 || taxRate >= TaxGoldTenths.Length) return 0.0;
            return (pop * TaxGoldTenths[taxRate]) / 10.0;
        }

        public static int BribeCostPerMonth(int pop, int taxRate)
        {
            if (pop <= 0 || taxRate < 0 || taxRate >= 3) return 0;
            int tenths = -TaxGoldTenths[taxRate];
            return (pop * tenths + 9) / 10;
        }

        public static bool IsBribeAllowed(int pop, int popularity, int taxRate, int gold)
        {
            if (taxRate < 0 || taxRate >= 3) return false;
            if (popularity > BribeMaxPopularity) return false;
            int cost = BribeCostPerMonth(pop, taxRate);
            return gold >= cost + BribeEmergencyCashCushion;
        }

        public static int DefaultBuyQuote(int goodId)
        {
            switch (goodId)
            {
                case GoodIdWood: return 20;
                case GoodIdRawHops: return 75;
                case GoodIdStone: return 70;
                case GoodIdIron: return 225;
                case GoodIdRawWheat: return 115;
                case GoodIdBread:
                case GoodIdCheese:
                case GoodIdMeat:
                case GoodIdFruit: return 40;
                case GoodIdAle: return 100;
                case GoodIdFlour: return 160;
                case GoodIdBows: return 155;
                case GoodIdCrossbows: return 290;
                case GoodIdSpears: return 100;
                case GoodIdPikes: return 180;
                case GoodIdMaces: return 290;
                case GoodIdSwords: return 290;
                case GoodIdLeatherArmour: return 125;
                case GoodIdMetalArmour: return 290;
                default: return 0;
            }
        }

        public static int ComputeReserveFloor(int popBound, int ration, bool warOrThreat, int legacyFloor)
        {
            int p = popBound < 0 ? 0 : popBound;
            int rat = ration < 0 ? 0 : (ration > 4 ? 4 : ration);
            int oneNe = NormalEquivalentMonth(p);
            int peaceRes = CeilMonthsFood(p, rat, PeaceReserveMonths);
            if (peaceRes < oneNe) peaceRes = oneNe;
            if (!warOrThreat) return peaceRes;
            int warNe = CeilMonthsFood(p, 2, WarReserveMonthsNE);
            int warBase = legacyFloor > warNe ? legacyFloor : warNe;
            return peaceRes > warBase ? peaceRes : warBase;
        }

        public static int ComputeSellFloor(int popBound, int ratBound, bool warOrThreat, int legacyFloor, int copperFloor)
        {
            int p = popBound < 0 ? 0 : popBound;
            int rat = ratBound < 0 ? 0 : (ratBound > 4 ? 4 : ratBound);
            int oneNe = NormalEquivalentMonth(p);
            int peaceRes = CeilMonthsFood(p, rat, PeaceReserveMonths);
            if (peaceRes < oneNe) peaceRes = oneNe;
            int peaceSell = peaceRes + oneNe;
            int sell;
            if (!warOrThreat)
            {
                sell = peaceSell;
            }
            else
            {
                int warNe = CeilMonthsFood(p, 2, WarReserveMonthsNE);
                int warBase = legacyFloor > warNe ? legacyFloor : warNe;
                sell = peaceSell > warBase ? peaceSell : warBase;
            }
            if (copperFloor > sell) sell = copperFloor;
            return sell;
        }

        public static int ComputeFoodBuyTriggerFloor(int reserveFloor, int copperFloor = 0, int emergencyFloor = EmergencyFoodBuyFloor)
        {
            int floor = emergencyFloor > 0 ? emergencyFloor : EmergencyFoodBuyFloor;
            if (reserveFloor > floor) floor = reserveFloor;
            if (copperFloor > floor) floor = copperFloor;
            return floor;
        }

        public static int ComputeSafeFoodSellFloor(int sellFloor, int buyTriggerFloor)
        {
            int minSell = (buyTriggerFloor > 0 ? buyTriggerFloor : 0) + FoodTradeHysteresisBand;
            return sellFloor > minSell ? sellFloor : minSell;
        }

        public static int UpgradeHysteresis(int popBound, int ration)
        {
            int p = popBound < 0 ? 0 : popBound;
            int rat = ration < 0 ? 0 : (ration > 4 ? 4 : ration);
            double ex = FoodPerMonth(p, rat) - FoodPerMonth(p, 2);
            if (ex <= 0.0) return 0;
            return (int)Math.Ceiling(0.5 * ex);
        }

        public static void SolveTaxForNonTaxHappiness(
            int population,
            int popularity,
            int nonTax25,
            int gold,
            out int taxRate,
            out bool targetMet,
            out int fc25)
        {
            int p = population < 0 ? 0 : population;
            int wanted25 = popularity >= 100 ? 0 : 25;
            for (int t = TaxHappiness.Length - 1; t >= 0; t--)
            {
                if (t < 3 && !IsBribeAllowed(p, popularity, t, gold)) continue;
                int forecast = nonTax25 + 25 * TaxHappiness[t];
                if (forecast >= wanted25)
                {
                    taxRate = t;
                    targetMet = true;
                    fc25 = forecast;
                    return;
                }
            }
            // Target unmet: choose the allowed bracket maximizing Fc25 (best-effort popularity preservation).
            int bestTax = 3;
            int bestFc = nonTax25 + 25 * TaxHappiness[3];
            for (int t = 0; t < 3; t++)
            {
                if (!IsBribeAllowed(p, popularity, t, gold)) continue;
                int forecast = nonTax25 + 25 * TaxHappiness[t];
                if (forecast > bestFc)
                {
                    bestFc = forecast;
                    bestTax = t;
                }
            }
            taxRate = bestTax;
            targetMet = false;
            fc25 = bestFc;
        }

        public static int StepTaxRate(int currentTax, int targetTax)
        {
            int cur = currentTax < 0 ? 0 : (currentTax > 11 ? 11 : currentTax);
            int tgt = targetTax < 0 ? 0 : (targetTax > 11 ? 11 : targetTax);
            if (tgt <= cur) return tgt;
            if (cur < 3 && tgt >= 3) return 3;
            return tgt < cur + 1 ? tgt : cur + 1;
        }

        public static RationTaxDecision EvaluateRationAndTax(
            int population,
            int popularity,
            int base25,
            int totalFood,
            int gold,
            int currentRation,
            double foodProdMo,
            bool warOrThreat,
            int legacyFloor,
            int allyFoodReq = 0,
            int copperFloor = 0,
            int hybridCashFloor = 350,
            double foodBuyPrice = 8.0,
            double foodSellPrice = 4.0,
            int popBound = 0)
        {
            int p = population < 0 ? 0 : population;
            int pb = popBound > p ? popBound : p;
            int curRat = currentRation < 0 ? 0 : (currentRation > 4 ? 4 : currentRation);
            int allyReq = allyFoodReq > 0 ? allyFoodReq : 0;
            double normalMo = FoodPerMonth(p, 2);
            double surp = foodProdMo - normalMo;
            double buyUnit = foodBuyPrice > 0.0 ? foodBuyPrice : 8.0;
            double sellUnit = foodSellPrice > 0.0 ? foodSellPrice : 4.0;
            int buyBatchCost = (int)Math.Ceiling(buyUnit * 5.0);
            bool canHybridBuy = gold >= (hybridCashFloor > 0 ? hybridCashFloor : 0) + buyBatchCost;

            RationTaxDecision best = default(RationTaxDecision);
            bool hasBest = false;
            double bestScore = double.NegativeInfinity;

            for (int rat = 2; rat <= 4; rat++)
            {
                int resFlr = ComputeReserveFloor(pb, rat, warOrThreat, legacyFloor);
                int sellFlr = ComputeSellFloor(pb, rat, warOrThreat, legacyFloor, copperFloor);

                if (rat > 2)
                {
                    if (totalFood <= 0) continue;
                    int hyst = rat > curRat ? UpgradeHysteresis(pb, rat) : 0;
                    int reqFood = resFlr + allyReq + hyst;
                    if (totalFood < reqFood) continue;
                }

                double ex = FoodPerMonth(p, rat) - normalMo;
                if (ex < 0.0) ex = 0.0;
                double delta = surp - ex;
                FoodTradeMode mode;
                if (delta >= -1e-9)
                {
                    mode = FoodTradeMode.Sell;
                }
                else
                {
                    mode = foodProdMo > 1e-9 ? FoodTradeMode.Hybrid : FoodTradeMode.Buy;
                    if (rat > 2 && !canHybridBuy) continue;
                }

                int effRat25 = totalFood > 0 ? 25 * RationHappiness[rat] : 25 * RationHappiness[0];
                int tax;
                bool targetMet;
                int fc25;
                SolveTaxForNonTaxHappiness(p, popularity, base25 + effRat25, gold, out tax, out targetMet, out fc25);

                double taxGold = TaxGoldPerMonth(p, tax);
                double tradeGold = delta >= 0.0 ? sellUnit * delta : buyUnit * delta;
                double score = taxGold + tradeGold;

                bool better = false;
                if (!hasBest)
                {
                    better = true;
                }
                else if (targetMet != best.TargetMet)
                {
                    better = targetMet;
                }
                else if (!targetMet)
                {
                    if (fc25 != best.Fc25) better = fc25 > best.Fc25;
                    else if (score > bestScore + 1e-6) better = true;
                }
                else
                {
                    if (score > bestScore + 1e-6)
                    {
                        better = true;
                    }
                    else if (Math.Abs(score - bestScore) <= 1e-6)
                    {
                        bool candIsCur = rat == curRat;
                        bool bestIsCur = best.Ration == curRat;
                        if (candIsCur && !bestIsCur) better = true;
                        else if (candIsCur == bestIsCur && rat < best.Ration) better = true;
                    }
                }

                if (better)
                {
                    hasBest = true;
                    bestScore = score;
                    best.Ration = rat;
                    best.TaxRate = tax;
                    best.TargetMet = targetMet;
                    best.Fc25 = fc25;
                    best.ResFlr = resFlr;
                    best.SellFlr = sellFlr;
                    best.Mode = mode;
                }
            }

            return best;
        }

        // Exact hybrid crossover threshold between lower ration ratLow (Sell) and higher ration ratHigh (Hybrid).
        public static double HybridCrossoverSurplus(
            int population,
            int ratLow,
            double taxGoldLow,
            int ratHigh,
            double taxGoldHigh,
            double foodBuyPrice = 8.0,
            double foodSellPrice = 4.0)
        {
            double normalMo = FoodPerMonth(population, 2);
            double exLow = Math.Max(0.0, FoodPerMonth(population, ratLow) - normalMo);
            double exHigh = Math.Max(0.0, FoodPerMonth(population, ratHigh) - normalMo);
            double denom = foodBuyPrice - foodSellPrice;
            if (denom <= 1e-9) return double.PositiveInfinity;
            return (foodBuyPrice * exHigh - foodSellPrice * exLow - (taxGoldHigh - taxGoldLow)) / denom;
        }

        public static int InnGoal(int population)
        {
            if (population < 24) return 0;
            int goal = (population + 29) / 30;
            return goal > MaxInns ? MaxInns : goal;
        }

        public static VarietyBuyDecision EvaluateVarietyBuy(
            RationTaxDecision decision,
            int population,
            int popularity,
            int totalFood,
            int breadStock,
            int cheeseStock,
            int meatStock,
            int fruitStock,
            int foodsEatenPop25,
            int availableGold,
            int cashFloor,
            int quote = 40)
        {
            VarietyBuyDecision result = default(VarietyBuyDecision);
            int stocked = (breadStock > 0 ? 1 : 0) + (cheeseStock > 0 ? 1 : 0) +
                (meatStock > 0 ? 1 : 0) + (fruitStock > 0 ? 1 : 0);
            result.StockedVarieties = stocked;

            if (population < 20 || totalFood < 20 || stocked < 1 || stocked >= 3)
                return result;
            int cost = quote > 0 ? quote : 40;
            if (availableGold < (cashFloor > 0 ? cashFloor : 0) + cost)
                return result;

            int wanted25 = popularity >= 100 ? 0 : 25;
            int gap25;
            if (decision.TargetMet)
            {
                int nextTax = decision.TaxRate + 1;
                if (nextTax > 7 || nextTax >= TaxHappiness.Length)
                    return result;
                int nextFc25 = decision.Fc25 - 25 * TaxHappiness[decision.TaxRate] + 25 * TaxHappiness[nextTax];
                gap25 = wanted25 - nextFc25;
            }
            else
            {
                if (decision.TaxRate > 7) return result;
                gap25 = wanted25 - decision.Fc25;
            }

            if (gap25 <= 0) return result;
            int shortfall = (gap25 + 24) / 25;
            result.ShortfallPoints = shortfall;

            int activeVarietyPoints = foodsEatenPop25 > 0 ? foodsEatenPop25 / 25 : 0;
            int pendingVariety = (stocked - 1) - activeVarietyPoints;
            if (pendingVariety < 0) pendingVariety = 0;
            int remainingShortfall = shortfall - pendingVariety;
            int maxAddable = 3 - stocked;
            if (remainingShortfall < 1 || remainingShortfall > 2 || remainingShortfall > maxAddable)
                return result;

            int goodId = cheeseStock <= 0 ? GoodIdCheese :
                fruitStock <= 0 ? GoodIdFruit :
                meatStock <= 0 ? GoodIdMeat :
                breadStock <= 0 ? GoodIdBread : 0;
            if (goodId == 0) return result;

            result.ShouldBuy = true;
            result.SuggestedGoodId = goodId;
            return result;
        }

        public static int HunterGoal(int plannedCap, int safeDeerCount, bool mapperAvailable, int threatLevel = 0)
        {
            if (plannedCap <= 0 || safeDeerCount <= 0 || !mapperAvailable || threatLevel >= 6)
                return 0;
            int proportional = safeDeerCount / 3;
            if (proportional < 1) proportional = 1;
            if (proportional > MaxHunters) proportional = MaxHunters;
            return proportional < plannedCap ? proportional : plannedCap;
        }

        // Pure zero-alloc safe-estate + enemy-threat filter for wild deer coordinates.
        public static bool IsSafeDeerPoint(
            int deerX,
            int deerY,
            int homeX,
            int homeY,
            int huntingRadius,
            int[] otherKeepX,
            int[] otherKeepY,
            int otherKeepCount,
            int[] enemyTroopX,
            int[] enemyTroopY,
            int enemyTroopCount,
            int enemySafeRadius = DeerEnemySafeRadius)
        {
            int dxHome = deerX - homeX;
            if (dxHome < 0) dxHome = -dxHome;
            int dyHome = deerY - homeY;
            if (dyHome < 0) dyHome = -dyHome;
            int homeDist = dxHome > dyHome ? dxHome : dyHome;
            if (homeDist > huntingRadius) return false;

            if (otherKeepX != null && otherKeepY != null)
            {
                for (int i = 0; i < otherKeepCount; i++)
                {
                    int dx = deerX - otherKeepX[i];
                    if (dx < 0) dx = -dx;
                    int dy = deerY - otherKeepY[i];
                    if (dy < 0) dy = -dy;
                    int dist = dx > dy ? dx : dy;
                    if (dist < homeDist) return false;
                }
            }

            if (enemyTroopX != null && enemyTroopY != null && enemySafeRadius > 0)
            {
                for (int i = 0; i < enemyTroopCount; i++)
                {
                    int dx = deerX - enemyTroopX[i];
                    if (dx < 0) dx = -dx;
                    int dy = deerY - enemyTroopY[i];
                    if (dy < 0) dy = -dy;
                    int dist = dx > dy ? dx : dy;
                    if (dist <= enemySafeRadius) return false;
                }
            }

            return true;
        }

        private static int CeilDiv(double numerator, double denominator)
        {
            if (numerator <= 1e-9 || denominator <= 1e-9) return 0;
            return (int)Math.Ceiling(numerator / denominator - 1e-9);
        }

        // Precalculated Bread-first + DE 2.8.2 round-robin (1/V) multi-variety building targets.
        // Sustains 1.25x population demand and continuous V=2..4 variety whenever oasis/deer capacity allows;
        // falls back cleanly to Bread backbone (+ dry-ground Mill/Bakery Raw Wheat import when grass is scarce,
        // plus bounded Hunters whenever safe wild deer exist).
        public static FoodMixTarget EvaluateFoodMix(int pop, int rat, int oasisCount, int deerCount)
        {
            FoodMixTarget result = default(FoodMixTarget);
            if (pop <= 0) return result;
            int effRat = rat <= 0 ? 2 : (rat > 4 ? 4 : rat);
            double demandMo = FoodPerMonth(pop, effRat);
            if (demandMo <= 0.0) return result;
            double targetTotalMo = demandMo * FoodSafetyFactor;
            result.TotalDemandMo = targetTotalMo;

            int safeOasis = oasisCount > 0 ? oasisCount : 0;
            int safeDeer = deerCount > 0 ? deerCount : 0;
            int maxHunters = safeDeer <= 0 ? 0 : Math.Min(MaxHunters, Math.Max(1, safeDeer / 3));
            double meatCapMo = maxHunters * HunterMeatPerMo;

            // Try highest sustainable variety count V = 4 down to 2 using round-robin 1/V drain.
            for (int v = 4; v >= 2; v--)
            {
                double perVarDrain = demandMo / v;
                double perVarTarget = targetTotalMo / v;
                bool meatSustains = maxHunters > 0 && meatCapMo >= perVarDrain - 1e-9;

                // Evaluate candidate mixes with and without meat (preferring deer-backed meat first since it takes 0 oasis).
                for (int pass = 0; pass < 2; pass++)
                {
                    bool useMeat = (pass == 0) && meatSustains;
                    if (pass == 0 && !meatSustains) continue;
                    if (pass == 1 && meatSustains) continue;

                    int nonBreadNonMeat = v - 1 - (useMeat ? 1 : 0);
                    if (nonBreadNonMeat < 0 || nonBreadNonMeat > 2) continue;

                    bool useCheese = nonBreadNonMeat >= 1;
                    bool useApples = nonBreadNonMeat >= 2;

                    int hunters = useMeat
                        ? Math.Min(maxHunters, Math.Max(1, CeilDiv(perVarTarget, HunterMeatPerMo)))
                        : maxHunters;
                    double meatOut = useMeat ? hunters * HunterMeatPerMo : 0.0;

                    int dairies = useCheese ? CeilDiv(perVarTarget, DairyCheesePerMo) : 0;
                    double cheeseOut = dairies * DairyCheesePerMo;

                    int orchards = useApples ? CeilDiv(perVarTarget, OrchardApplesPerMo) : 0;
                    double appleOut = orchards * OrchardApplesPerMo;

                    double breadTarget = targetTotalMo - meatOut - cheeseOut - appleOut;
                    if (breadTarget < perVarTarget) breadTarget = perVarTarget;

                    int wheatNeeded = CeilDiv(breadTarget, WheatFarmBreadPerMo);
                    int secondaryTiles = dairies * DairyFarmOasisTiles + orchards * OrchardOasisTiles;

                    if (secondaryTiles > 0)
                    {
                        // Only spend oasis on Dairy/Orchards if oasis fits BOTH Bread's WheatFarms AND secondary farms.
                        if (wheatNeeded * WheatFarmOasisTiles + secondaryTiles > safeOasis)
                            continue;
                    }

                    int wheatBuilt = Math.Min(wheatNeeded, safeOasis / WheatFarmOasisTiles);
                    bool importWheat = wheatBuilt < wheatNeeded;
                    int bakeries = Math.Max(1, CeilDiv(breadTarget, BakeryBreadPerMo));
                    int millsByDemand = CeilDiv(breadTarget, MillBreadPerMo);
                    int millsByBakeries = (bakeries + 7) / 8;
                    int mills = Math.Max(1, Math.Max(millsByDemand, millsByBakeries));
                    double localBreadOut = wheatBuilt * WheatFarmBreadPerMo;
                    double wheatImportMo = importWheat && breadTarget > localBreadOut
                        ? (breadTarget - localBreadOut) / BreadPerWheatUnit
                        : 0.0;

                    result.TargetVarieties = v;
                    result.WheatFarms = wheatBuilt;
                    result.Mills = mills;
                    result.Bakeries = bakeries;
                    result.DairyFarms = dairies;
                    result.Orchards = orchards;
                    result.Hunters = hunters;
                    result.ImportWheat = importWheat;
                    result.WheatImportMo = wheatImportMo;
                    return result;
                }
            }

            // Fallback V = 1: Pure Bread backbone (+ opportunistic bounded Hunters if wild deer exist).
            int fallbackHunters = maxHunters;
            double fallbackMeatOut = fallbackHunters * HunterMeatPerMo;
            double fallbackBreadTarget = targetTotalMo - fallbackMeatOut;
            // Ensure Bread alone still covers at least 50% of total demand when hunters supplement small pop.
            if (fallbackBreadTarget < targetTotalMo * 0.5) fallbackBreadTarget = targetTotalMo * 0.5;
            int fbWheatNeeded = CeilDiv(fallbackBreadTarget, WheatFarmBreadPerMo);
            int fbWheatBuilt = Math.Min(fbWheatNeeded, safeOasis / WheatFarmOasisTiles);
            bool fbImportWheat = fbWheatBuilt < fbWheatNeeded;
            int fbBakeries = Math.Max(1, CeilDiv(fallbackBreadTarget, BakeryBreadPerMo));
            int fbMills = Math.Max(1, Math.Max(CeilDiv(fallbackBreadTarget, MillBreadPerMo), (fbBakeries + 7) / 8));
            double fbLocalBreadOut = fbWheatBuilt * WheatFarmBreadPerMo;
            double fbWheatImportMo = fbImportWheat && fallbackBreadTarget > fbLocalBreadOut
                ? (fallbackBreadTarget - fbLocalBreadOut) / BreadPerWheatUnit
                : 0.0;

            result.TargetVarieties = 1;
            result.WheatFarms = fbWheatBuilt;
            result.Mills = fbMills;
            result.Bakeries = fbBakeries;
            result.DairyFarms = 0;
            result.Orchards = 0;
            result.Hunters = fallbackHunters;
            result.ImportWheat = fbImportWheat;
            result.WheatImportMo = fbWheatImportMo;
            return result;
        }

        // Verified DE 2.8.2 weapon craft cycle ticks per weapon at round-trip walk distance d (tiles).
        // Poleturner Pike: 372 + 75*d -> Q=10, K=1: 12,220t (5.09m <= 5.1m) @ 10t; 23,470t (9.78m <= 9.8m) @ 25t.
        // Armourer/Blacksmith: 380 + 48*d -> Arm Q=15, K=1: 13,900t (5.79m <= 5.8m) @ 10t; 24,700t (10.29m <= 10.3m) @ 25t.
        public static int WeaponCycleTicks(WeaponWorkshopKind kind, int walkDistanceTiles)
        {
            int d = walkDistanceTiles > 0 ? walkDistanceTiles : 0;
            return kind == WeaponWorkshopKind.Poleturner
                ? 372 + 75 * d
                : 380 + 48 * d;
        }

        // T_del(Q, K) = 1000 + ceil(Q / K) * cycT.
        public static int WeaponDeliveryTicks(WeaponWorkshopKind kind, int orderQuantity, int workshops, int walkDistanceTiles)
        {
            if (orderQuantity <= 0) return WeaponOrderSetupTicks;
            int k = workshops > 0 ? workshops : 1;
            int cyclesMax = (orderQuantity + k - 1) / k;
            return WeaponOrderSetupTicks + cyclesMax * WeaponCycleTicks(kind, walkDistanceTiles);
        }

        // Verified DE 2.8.2 Policy 4A no-iron weapon sourcing gate with single shared GoodWood pool:
        //   woodNeed = K*cw + hovelW + (craftW if Wood), debited and rounded ONCE,
        //   upf = K*cg + wLots*woodBuyLot + iLots*ironBuyLot,
        //   excess = max(0, bought - need) credited ONCE -> Full = upf + WSt - SellCr (monotonically non-increasing in availWood).
        // Approved Policy 4A:
        //   - Peace (!buyingWood): allow Poleturner (Q >= 10) and Armourer (Q >= 15); skip Blacksmith on no-iron maps for 80g Arab Swordsmen.
        //   - War or Short Peace (deadlineTicks < T_del): prefer Mercenary/Bedouin units + direct market purchases.
        public static WeaponOrderDecision EvaluateWeaponOrder(
            WeaponWorkshopKind kind,
            int orderQuantity,
            int workshops,
            int walkDistanceTiles,
            bool peaceActive,
            int deadlineTicks,
            bool buyingWood,
            int availWood,
            int availIron,
            int freeHousing,
            int gold,
            int reserveGold,
            bool hasLocalIron = false,
            int woodBuyLot = DefaultWoodBuyLot,
            int woodSellUnit = DefaultWoodSellUnit,
            int ironBuyLot = DefaultIronBuyLot,
            int ironSellUnit = DefaultIronSellUnit,
            int weaponBuyLot = 0)
        {
            WeaponOrderDecision dec = default(WeaponOrderDecision);
            int q = orderQuantity > 0 ? orderQuantity : 0;
            int k = workshops > 0 ? workshops : 1;
            int aw = availWood > 0 ? availWood : 0;
            int ai = availIron > 0 ? availIron : 0;
            int fh = freeHousing > 0 ? freeHousing : 0;
            int wBuyLot = woodBuyLot > 0 ? woodBuyLot : DefaultWoodBuyLot;
            int wSellUnit = woodSellUnit > 0 ? woodSellUnit : DefaultWoodSellUnit;
            int iBuyLot = ironBuyLot > 0 ? ironBuyLot : DefaultIronBuyLot;
            int iSellUnit = ironSellUnit > 0 ? ironSellUnit : DefaultIronSellUnit;

            int cw;
            int cg;
            bool craftUsesWood;
            bool craftUsesIron;
            int minOrderQ;
            int weaponGoodId;
            if (kind == WeaponWorkshopKind.Poleturner)
            {
                cw = PoleturnerPolicyWoodCost;
                cg = PoleturnerGoldCost;
                craftUsesWood = true;
                craftUsesIron = false;
                minOrderQ = Policy4APoleturnerMinOrder;
                weaponGoodId = GoodIdPikes;
            }
            else if (kind == WeaponWorkshopKind.Armourer)
            {
                cw = ArmourerWoodCost;
                cg = ArmourerGoldCost;
                craftUsesWood = false;
                craftUsesIron = true;
                minOrderQ = Policy4AArmourerMinOrder;
                weaponGoodId = GoodIdMetalArmour;
            }
            else
            {
                cw = BlacksmithWoodCost;
                cg = BlacksmithGoldCost;
                craftUsesWood = false;
                craftUsesIron = true;
                minOrderQ = 20;
                weaponGoodId = GoodIdSwords;
            }

            int effWeaponBuyLot = weaponBuyLot > 0 ? weaponBuyLot : DefaultBuyQuote(weaponGoodId);
            int hovelsNeeded = fh < k ? (k - fh + HovelHousingSlots - 1) / HovelHousingSlots : 0;
            int hovelW = hovelsNeeded * HovelWoodCost;
            int craftW = craftUsesWood ? q : 0;
            int woodNeed = k * cw + hovelW + craftW;
            int shortW = woodNeed > aw ? woodNeed - aw : 0;
            int wLots = shortW > 0 ? (shortW + 4) / 5 : 0;
            int wBought = wLots * 5;
            int wExcess = wBought > shortW ? wBought - shortW : 0;
            int wUsedStock = aw < woodNeed ? aw : woodNeed;

            int ironNeed = craftUsesIron ? q : 0;
            int shortI = ironNeed > ai ? ironNeed - ai : 0;
            int iLots = shortI > 0 ? (shortI + 4) / 5 : 0;
            int iBought = iLots * 5;
            int iExcess = iBought > shortI ? iBought - shortI : 0;
            int iUsedStock = ai < ironNeed ? ai : ironNeed;

            int upf = k * cg + wLots * wBuyLot + iLots * iBuyLot;
            int wSt = wUsedStock * wSellUnit + iUsedStock * iSellUnit;
            int sellCr = wExcess * wSellUnit + iExcess * iSellUnit;
            int fullCost = upf + wSt - sellCr;
            int directBuy = q > 0 ? (q * effWeaponBuyLot + 2) / 5 : 0;
            int deliveryTicks = WeaponDeliveryTicks(kind, q, k, walkDistanceTiles);

            bool meetsDelivery = peaceActive && deadlineTicks >= deliveryTicks;
            bool meetsUpfront = (gold - reserveGold) >= upf;
            bool fullCheaper = q > 0 && fullCost < directBuy;
            bool skipNoIronBs = !hasLocalIron && kind == WeaponWorkshopKind.Blacksmith;

            dec.WorkshopCount = k;
            dec.DeliveryTicks = deliveryTicks;
            dec.WoodNeed = woodNeed;
            dec.WoodLots = wLots;
            dec.WoodExcess = wExcess;
            dec.IronNeed = ironNeed;
            dec.IronLots = iLots;
            dec.IronExcess = iExcess;
            dec.UpfrontGold = upf;
            dec.StockOpportunityCost = wSt;
            dec.ExcessSellCredit = sellCr;
            dec.FullForgeCost = fullCost;
            dec.DirectBuyCost = directBuy;
            dec.MeetsDelivery = meetsDelivery;
            dec.MeetsUpfront = meetsUpfront;
            dec.FullCheaperThanBuy = fullCheaper;
            dec.SkippedForArabSwordsman = skipNoIronBs;

            if (!meetsDelivery || skipNoIronBs)
            {
                dec.Action = WeaponSourceAction.MercenaryOrBuy;
                return dec;
            }
            if (!buyingWood && q >= minOrderQ && meetsUpfront && fullCheaper)
            {
                dec.Action = WeaponSourceAction.Forge;
                return dec;
            }
            dec.Action = WeaponSourceAction.Buy;
            return dec;
        }

        // Core IronMine #1 for military/economy supply is allowed whenever an iron deposit exists
        // and wood/food/safety cover the mine itself (20w), even while buyingWood is active.
        public static bool CanBuildCoreIronMine(
            bool hasIronDeposits,
            int existingIronMines,
            int availWood,
            int totalFood,
            int frontierThreat)
        {
            return hasIronDeposits
                && existingIronMines <= 0
                && availWood >= IronMineWoodCost
                && totalFood >= 20
                && frontierThreat < 6;
        }

        // Core wood reserve that must remain protected before spending 20w on a proactive Iron Mine
        // or treating wood stock as sufficient for iron-for-gold cash-crop operation.
        public static int ComputeIronMineWoodReserve(
            bool needsHousing,
            bool needsCoreFood,
            bool needsQuarry,
            bool needsOxTether,
            int extraWoodFloor = 0)
        {
            int core = (needsHousing ? HovelWoodCost : 0)
                + (needsCoreFood ? CoreFoodBuildWoodReserve : 0)
                + (needsQuarry ? QuarryWoodCost : 0)
                + (needsOxTether ? OxTetherWoodCost : 0);
            int reserve = (extraWoodFloor > 0 ? extraWoodFloor : 0) + core;
            return reserve < MinIronCashCropWoodReserve ? MinIronCashCropWoodReserve : reserve;
        }

        // Proactive Iron Mining & Surplus Raw-Iron Export (+115g / 5 iron = 23g/unit, 3.3x Stone's 7g/unit):
        //   - Builds Iron Mines proactively when iron deposits exist and wood covers core housing/food/quarry/ox reserves + 20w.
        //   - Exports raw iron batches (5 units -> +115g) above active Armourer/Blacksmith forging reserve when wood is sufficient.
        public static IronCashCropDecision EvaluateIronCashCrop(
            bool hasIronDeposits,
            int existingIronMines,
            int maxMineSites,
            int availWood,
            bool buyingWood,
            bool needsHousing,
            bool needsCoreFood,
            bool needsQuarry,
            bool needsOxTether,
            int ironStock,
            int activeArmourers,
            int activeBlacksmiths,
            int totalFood,
            int idlePeasants,
            int frontierThreat,
            int extraWoodFloor = 0,
            int extraIronReserve = 0,
            int sellBatchSize = IronSellLotSize)
        {
            IronCashCropDecision dec = default(IronCashCropDecision);
            int aw = availWood > 0 ? availWood : 0;
            int mines = existingIronMines > 0 ? existingIronMines : 0;
            int sites = maxMineSites > 0 ? maxMineSites : 0;
            int stock = ironStock > 0 ? ironStock : 0;
            int activeForges = (activeArmourers > 0 ? activeArmourers : 0) + (activeBlacksmiths > 0 ? activeBlacksmiths : 0);
            int batch = sellBatchSize > 0 ? sellBatchSize : IronSellLotSize;

            int woodReserve = ComputeIronMineWoodReserve(needsHousing, needsCoreFood, needsQuarry, needsOxTether, extraWoodFloor);
            int woodToBuild = woodReserve + IronMineWoodCost;
            int forgeReserve = activeForges * ForgingIronPerWorkshop + (extraIronReserve > 0 ? extraIronReserve : 0);

            bool woodForExport = !buyingWood && aw >= woodReserve;
            bool woodForBuild = !buyingWood && aw >= woodToBuild;
            int targetMines = 0;
            if (hasIronDeposits)
            {
                int desired = activeForges + 2;
                if (desired < 2) desired = 2;
                int cap = sites > 0 ? sites : 4;
                targetMines = desired < cap ? desired : cap;
            }

            bool buildOk = hasIronDeposits
                && mines < targetMines
                && woodForBuild
                && frontierThreat < 6
                && totalFood >= 20
                && (mines < 2 || idlePeasants >= 2);

            int sellable = woodForExport && stock > forgeReserve ? stock - forgeReserve : 0;
            bool sellOk = woodForExport && sellable >= batch;

            dec.ShouldBuildIronMine = buildOk;
            dec.ShouldSellIron = sellOk;
            dec.WoodSufficientForBuild = woodForBuild;
            dec.WoodSufficientForExport = woodForExport;
            dec.TargetIronMines = targetMines;
            dec.RequiredWoodReserve = woodReserve;
            dec.RequiredWoodToBuild = woodToBuild;
            dec.ForgingIronReserve = forgeReserve;
            dec.SellableIronUnits = sellable;
            dec.ExpectedGoldPerBatch = batch == IronSellLotSize ? IronSellLotGold : batch * DefaultIronSellUnit;
            return dec;
        }

        // Low-grass / zero-oasis ranged composition adaptation:
        //   - When usable oasis grass after Wheat/Bread cannot support a Dairy Farm + Tanner chain, shift to Majority Archers
        //     (ARCHER / ARAB_BOW, zero leather dependency; Fletchers craft Bows, GoodBows preserved).
        //   - Reserve Crossbowmen (buying 125g / 5 Leather only when gold-rich) for priority tower slots once economy has surplus gold.
        //   - On oasis-rich maps, smoothly scale Dairy + Tanner -> Crossbowmen.
        public static RangedCompositionDecision EvaluateRangedComposition(
            int oasisTiles,
            int wheatFarmsNeeded,
            int totalRangedTarget,
            int priorityTowerCount,
            int currentCrossbows,
            int availableGold,
            int goldRichThreshold = DefaultTowerCrossbowGoldRichFloor,
            bool hasDairyTannerRunning = false)
        {
            RangedCompositionDecision dec = default(RangedCompositionDecision);
            int safeOasis = oasisTiles > 0 ? oasisTiles : 0;
            int wheatTiles = (wheatFarmsNeeded > 0 ? wheatFarmsNeeded : 0) * WheatFarmOasisTiles;
            int freeOasis = safeOasis - wheatTiles;
            if (freeOasis < 0) freeOasis = 0;

            int targetRanged = totalRangedTarget > 0 ? totalRangedTarget : 12;
            int towers = priorityTowerCount > 0 ? priorityTowerCount : 0;
            int curXbows = currentCrossbows > 0 ? currentCrossbows : 0;
            int goldFloor = goldRichThreshold > 0 ? goldRichThreshold : DefaultTowerCrossbowGoldRichFloor;

            bool grassScarce = !hasDairyTannerRunning
                && (safeOasis < MinOasisForDairyTannerChain || freeOasis < MinDairiesPerTanner * DairyFarmOasisTiles);

            dec.GrassScarce = grassScarce;
            if (grassScarce)
            {
                int towerSlots = towers * DefaultTowerCrossbowsPerTower;
                if (towerSlots > MaxPriorityTowerCrossbows) towerSlots = MaxPriorityTowerCrossbows;
                bool goldRichTower = towerSlots > 0 && curXbows < towerSlots && availableGold >= goldFloor;
                int xbowPct = 0;
                if (goldRichTower)
                {
                    xbowPct = (towerSlots * 100) / targetRanged;
                    if (xbowPct < 10) xbowPct = 10;
                    if (xbowPct > 25) xbowPct = 25;
                }
                int bowReserve = targetRanged < 15 ? 15 : (targetRanged > 30 ? 30 : targetRanged);

                dec.Mode = RangedCompositionMode.MajorityArchers;
                dec.FletcherMakesBows = true;
                dec.ArcherTargetPercent = 100 - xbowPct;
                dec.CrossbowTargetPercent = xbowPct;
                dec.PriorityTowerCrossbowSlots = towerSlots;
                dec.AllowGoldRichTowerCrossbows = goldRichTower;
                dec.ScaleDairyTanner = false;
                dec.BowStockReserve = bowReserve;
                return dec;
            }

            int richTowerSlots = towers * DefaultTowerCrossbowsPerTower;
            int threeQuarterTarget = (targetRanged * 3) / 4;
            if (threeQuarterTarget > richTowerSlots) richTowerSlots = threeQuarterTarget;

            dec.Mode = RangedCompositionMode.CrossbowPrimary;
            dec.FletcherMakesBows = false;
            dec.ArcherTargetPercent = 25;
            dec.CrossbowTargetPercent = 75;
            dec.PriorityTowerCrossbowSlots = richTowerSlots;
            dec.AllowGoldRichTowerCrossbows = true;
            dec.ScaleDairyTanner = true;
            dec.BowStockReserve = 0;
            return dec;
        }

        // Crossbowman Leather Armor supply gate (Dairy Farm + Tanner vs Direct 125g / 5 Leather Purchase):
        //   - Produce: on oasis-rich maps with sufficient peace horizon, pair 2-3 Dairy Farms per Tanner (never building
        //     a Tanner with 0 or 1 Dairy Farms so cheese cows & +1 food-variety popularity stay healthy) matched to Fletchers.
        //   - Buy Direct (125g / 5): whenever stocked crossbows exceed leather (crossbows > leather, fixing 0-leather stalls!),
        //     or oasis/Tanner capacity lags or during war/short peace, while strictly respecting cash & food reserves.
        public static LeatherSupplyDecision EvaluateLeatherSupply(
            int oasisTiles,
            int wheatFarmsNeeded,
            bool peaceActive,
            int peaceRemainingTicks,
            int fletcherCount,
            int existingDairies,
            int existingTanners,
            int crossbowsStock,
            int leatherStock,
            int leatherGoal,
            int availableGold,
            int cashReserve,
            int totalFood,
            int foodReserve,
            int leatherBuyQuote = LeatherBuyLotGold,
            bool hasArmoury = true,
            bool hasBarracks = true,
            bool preferCrossbows = true)
        {
            LeatherSupplyDecision dec = default(LeatherSupplyDecision);
            int safeOasis = oasisTiles > 0 ? oasisTiles : 0;
            int wheatTiles = (wheatFarmsNeeded > 0 ? wheatFarmsNeeded : 0) * WheatFarmOasisTiles;
            int freeOasis = safeOasis - wheatTiles;
            if (freeOasis < 0) freeOasis = 0;

            int dairies = existingDairies > 0 ? existingDairies : 0;
            int tanners = existingTanners > 0 ? existingTanners : 0;
            int xbows = crossbowsStock > 0 ? crossbowsStock : 0;
            int leather = leatherStock > 0 ? leatherStock : 0;
            int goal = leatherGoal > 0 ? leatherGoal : 0;
            int reserveCash = cashReserve > 0 ? cashReserve : 0;
            int reserveFood = foodReserve > 0 ? foodReserve : 0;
            int quote = leatherBuyQuote > 0 ? leatherBuyQuote : LeatherBuyLotGold;

            int stranded = xbows > leather ? xbows - leather : 0;
            dec.StrandedCrossbows = stranded;
            dec.BuyCashReserve = reserveCash;

            bool oasisRich = safeOasis >= MinOasisForDairyTannerChain
                && freeOasis >= MinDairiesPerTanner * DairyFarmOasisTiles;
            bool horizonOk = peaceActive && peaceRemainingTicks >= MinPeaceTicksForLeatherChain;
            bool canProduce = preferCrossbows && oasisRich && horizonOk;

            if (canProduce)
            {
                int maxDairiesByOasis = freeOasis / DairyFarmOasisTiles;
                int maxTannersByOasis = maxDairiesByOasis / MinDairiesPerTanner;
                int desiredTanners = fletcherCount > 0 ? (fletcherCount + 1) / 2 : 1;
                if (desiredTanners < 1) desiredTanners = 1;
                if (desiredTanners > MaxLeatherTanners) desiredTanners = MaxLeatherTanners;
                int targetTanners = desiredTanners < maxTannersByOasis ? desiredTanners : maxTannersByOasis;

                int idealDairies = targetTanners * RecommendedDairiesPerTanner;
                int minDairies = targetTanners * MinDairiesPerTanner;
                int targetDairies = idealDairies <= maxDairiesByOasis ? idealDairies : maxDairiesByOasis;
                if (targetDairies < minDairies) targetDairies = minDairies;

                int requiredDairiesForNextTanner = (tanners + 1) * MinDairiesPerTanner;
                bool allowDairy = dairies < targetDairies;
                bool allowTanner = targetTanners > 0
                    && tanners < targetTanners
                    && dairies >= MinDairiesPerTanner
                    && dairies >= requiredDairiesForNextTanner
                    && hasArmoury
                    && totalFood >= (reserveFood > 30 ? reserveFood : 30)
                    && availableGold >= reserveCash + TannerGoldCost;

                dec.TargetTanners = targetTanners;
                dec.TargetDairies = targetDairies;
                dec.AllowBuildDairy = allowDairy;
                dec.AllowBuildTanner = allowTanner;
            }

            bool canAffordBuy = hasArmoury
                && hasBarracks
                && totalFood >= reserveFood
                && availableGold >= reserveCash + quote;

            // Stranded crossbows (crossbows > leather) ALWAYS unlock immediate 125g / 5 Leather purchase when reserves permit.
            bool strandedNeed = stranded > 0;
            bool topUpNeed = preferCrossbows
                && leather < goal
                && leather <= xbows
                && (!canProduce || tanners == 0 || !peaceActive || peaceRemainingTicks < MinPeaceTicksForLeatherChain);

            dec.ShouldBuyLeather = canAffordBuy && (strandedNeed || topUpNeed);

            if (dec.TargetTanners > 0 && dec.ShouldBuyLeather)
                dec.Mode = LeatherSupplyMode.ProduceAndBuy;
            else if (dec.TargetTanners > 0)
                dec.Mode = LeatherSupplyMode.Produce;
            else if (dec.ShouldBuyLeather)
                dec.Mode = LeatherSupplyMode.BuyDirect;
            else
                dec.Mode = LeatherSupplyMode.None;

            return dec;
        }
    }
}
