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

    // Verified Crusader DE 2.8.2 O(1) food/ration/tax/sell, variety, hunting, and food-chain sizing policy.
    // Pure C# 5 / .NET 4.x with zero per-call heap allocations.
    public static class EconomyPolicy
    {
        public const int MaxPopulation = 300;
        public const int RationLevels = 5;
        public const int TicksPerMonth = 800;
        public const double PeaceReserveMonths = 2.5;
        public const double WarReserveMonthsNE = 6.0;
        public const int BribeMaxPopularity = 55;
        public const int BribeEmergencyCashCushion = 40;
        public const int DeerEnemySafeRadius = 18;
        public const int MaxHunters = 6;
        public const int MaxInns = 10;

        // Verified DE 2.8.2 Goods enum IDs for pure data-only access without Assembly-CSharp references.
        public const int GoodIdWood = 2;
        public const int GoodIdStone = 4;
        public const int GoodIdIron = 6;
        public const int GoodIdRawWheat = 9;
        public const int GoodIdBread = 10;
        public const int GoodIdCheese = 11;
        public const int GoodIdMeat = 12;
        public const int GoodIdFruit = 13;
        public const int GoodIdAle = 14;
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
                case GoodIdStone: return 70;
                case GoodIdIron: return 225;
                case GoodIdRawWheat: return 115;
                case GoodIdBread:
                case GoodIdCheese:
                case GoodIdMeat:
                case GoodIdFruit: return 40;
                case GoodIdAle: return 100;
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
    }
}
