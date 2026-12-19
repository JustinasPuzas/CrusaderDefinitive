using System;

namespace Crusader.Game
{
    // 3-way Fear Factor posture for DE 2.8.2 Skirmish economy & combat switching.
    public enum FearPosture
    {
        EconomyBoom = -5,
        Neutral = 0,
        CombatSurge = 5
    }

    // Cold-start & reach-gated Religion building tiers.
    public enum ReligionTier
    {
        None = 0,
        Chapel = 1,
        Church = 2,
        Cathedral = 3
    }

    // 4-way discrete lot-5 Ale supply modes (tie-break priority: A > D > B > C).
    public enum AleSupplyMode
    {
        LocalOnly = 0,         // (A) 100% local Hops Farm(s) + Brewery(s)
        BuyRawHopsAndBrew = 1, // (B) Buy Raw Hops in lot-5 (75g/5) + brew locally
        Hybrid = 2,            // (C) Local Hops Farm(s) + bridging Ale / deficit Hops lots + brew
        BuyAle = 3             // (D) Buy finished Ale directly in lot-5 (100g/5)
    }

    // All 9 DE 2.8.2 manufacturing chains evaluated by SelectManufacturingModeLot5.
    public enum ManufacturingChain
    {
        Bread = 0,
        Crossbow = 1,
        Bow = 2,
        Pike = 3,
        Spear = 4,
        MetalArmour = 5,
        Mace = 6,
        Sword = 7,
        Leather = 8
    }

    // Demand-matched discrete lot-5 manufacturing modes across all 9 chains.
    public enum ManufacturingMode
    {
        LocalOnly = 0,       // (A) 100% local raw + local workshop(s)
        BuyRawAndCraft = 1,  // (B) Buy raw input in lot-5 + craft (infeasible for Leather)
        BuyFlourAndBake = 2, // (B2, Bread-only) Buy Flour in lot-5 (160g/5 -> 40 Bread) + Bakery
        Hybrid = 3,          // (C) Local raw + buy deficit raw (or Local + BuyFinished for Leather)
        BuyFinished = 4      // (D) Buy finished good directly in lot-5
    }

    // Stack-only value-type input for 3-way Fear Posture evaluation (zero heap allocations).
    public struct FearEconomySnapshot
    {
        public int Population;
        public int Popularity;
        public int BaseNonTaxPop25;         // Non-tax popularity * 25 EXCLUDING Fear Factor
        public int Gold;
        public int OperatingCashReserve;
        public bool EnforceCashReserve;
        public double HorizonMonths;

        public FearPosture CurrentPosture;
        public int ExistingBadBuildings;
        public int ExistingGoodBuildings;

        public bool FightImminent;
        public bool PeaceActive;
        public double PeaceRemainingMonths;
        public double CombatSurgeBonusGold;

        // Grain/Bread stream (150% at -5, 66.7% at +5).
        public double GrainProdMo;
        public bool HasGrainRawCap;
        public double GrainRawCapMo;
        public bool GrainRawCapFixed;
        public double GrainDemandMo;
        public double GrainBuyUnit;
        public double GrainSellUnit;

        // Non-grain Food / Farms (200% at -5, 57.9% at +5): Cheese, Apples, Meat.
        public double OtherFoodProdMo;
        public double OtherFoodDemandMo;
        public double OtherFoodBuyUnit;
        public double OtherFoodSellUnit;

        // Timber (200% at -5, 57.9% at +5).
        public double WoodProdMo;
        public double WoodDemandMo;
        public double WoodBuyUnit;
        public double WoodSellUnit;

        // Stone (200% at -5, 57.9% at +5).
        public double StoneProdMo;
        public double StoneDemandMo;
        public double StoneBuyUnit;
        public double StoneSellUnit;

        // Iron (200% at -5, 57.9% at +5).
        public double IronProdMo;
        public double IronDemandMo;
        public double IronBuyUnit;
        public double IronSellUnit;

        // Primary Workshop / Finished Goods stream (200% at -5, 57.9% at +5), with optional raw supply cap.
        public double WorkshopProdMo;
        public bool HasWorkshopRawCap;
        public double WorkshopRawCapMo;
        public bool WorkshopRawCapFixed;
        public double WorkshopDemandMo;
        public double WorkshopBuyUnit;
        public double WorkshopSellUnit;

        // Secondary Workshop stream (e.g. Ale or second weapon line; 200% at -5, 57.9% at +5).
        public double SecondaryWorkshopProdMo;
        public bool HasSecondaryWorkshopRawCap;
        public double SecondaryWorkshopRawCapMo;
        public bool SecondaryWorkshopRawCapFixed;
        public double SecondaryWorkshopDemandMo;
        public double SecondaryWorkshopBuyUnit;
        public double SecondaryWorkshopSellUnit;
    }

    public struct FearPostureDecision
    {
        public FearPosture Posture;
        public bool EconomyBoomForbidden;
        public bool NeutralizeBeforeFight;
        public int RequiredBuildings;
        public int CapexBoom;
        public int CapexNeutral;
        public int CapexCombat;
        public double NetCashBoomMo;
        public double NetCashNeutralMo;
        public double NetCashCombatMo;
        public double ScoreBoom;
        public double ScoreNeutral;
        public double ScoreCombat;
        public int TaxRateBoom;
        public int TaxRateNeutral;
        public int TaxRateCombat;
        public bool TargetMetBoom;
        public bool TargetMetNeutral;
        public bool TargetMetCombat;
    }

    public struct ReligionColdStartDecision
    {
        public ReligionTier Tier;
        public bool ShouldBuild;
        public bool ReachUnknown;
        public bool BlessingCredited;
        public int MinReachableForBlessing;
        public int EffectiveReachable;
        public int PermanentBaseBonus;
        public int SteadyBlessingBonus;
        public int CapexGold;
        public double CumulativeTaxGainGold;
        public double TotalCostGold;
        public double NetProfitGold;
    }

    public struct AlePolicyInput
    {
        public double DemandAleMo;
        public double HorizonMonths;
        public int OpenInns;
        public int StockAle;
        public int StockHops;
        public int ExistingBreweries;
        public int ExistingHopsFarms;
        public bool ExistingHopsRamped;
        public int MaxHopsFarms;
        public int MaxBreweries;
        public int AvailWood;
        public int FreeHousing;
        public int AvailableGold;
        public int OperatingCashReserve;
        public bool EnforceCashReserve;
        public bool BuyingWood;
        public FearPosture Fear;
        public double HopsPerFarmMo;
        public double BreweryAlePerMo;
        public int AleBuyLot;
        public int HopsBuyLot;
        public int WoodBuyLot;
        public int WoodSellUnit;
        public int HopsSellUnit;
    }

    public struct AleModeDecision
    {
        public AleSupplyMode Mode;
        public bool Feasible;
        public bool Affordable;
        public bool NeedsBridgingAleLot;
        public int BridgingAleLots;
        public int HopsLotsToBuy;
        public int AleLotsToBuy;
        public int WoodLotsToBuy;
        public int TargetBreweries;
        public int TargetHopsFarms;
        public int NewBreweries;
        public int NewHopsFarms;
        public int TotalDemandAle;
        public int UpfrontGold;
        public int FullCostGold;
        public int CostLocalOnly;
        public int CostBuyRawHops;
        public int CostHybrid;
        public int CostBuyAle;
        public bool LocalOnlyFeasible;
        public bool BuyRawHopsFeasible;
        public bool HybridFeasible;
        public bool BuyAleFeasible;
    }

    public struct ManufacturingChainSpec
    {
        public ManufacturingChain Chain;
        public int FinishedGoodId;
        public int RawGoodId;
        public int IntermediateGoodId;
        public int FinishedBuyLot5;
        public int FinishedSellLot5;
        public int RawBuyLot5;
        public int RawSellLot5;
        public int IntermediateBuyLot5;
        public int IntermediateSellLot5;
        public int OutputPerRawUnit;
        public int WorkshopWoodCost;
        public int WorkshopGoldCost;
        public int WorkshopWorkers;
        public int MillWoodCost;
        public int MillWorkers;
        public int RawProducerWoodCost;
        public int RawProducerOasisTiles;
        public int RawProducerWorkers;
        public double WorkshopOutputPerMonth;
        public double RawProducerOutputPerMonth;
        public double RawProducerRampMonths;
        public double WorkshopLeadMonths;
        public bool WorkshopUsesWoodAsRaw;
        public bool BuyRawFeasible;
        public bool UsesGrainFearMultiplier;
    }

    public struct ManufacturingPolicyInput
    {
        public ManufacturingChain Chain;
        public int DemandUnits;
        public double DemandPerMonth;
        public double HorizonMonths;
        public int StockFinished;
        public int StockRaw;
        public int StockIntermediate;
        public int ExistingWorkshops;
        public int ExistingMills;
        public int ExistingRawProducers;
        public bool ExistingRawProducersRamped;
        public int MaxRawProducers;
        public int MaxWorkshops;
        public int AvailWood;
        public int FreeHousing;
        public int AvailableGold;
        public int OperatingCashReserve;
        public bool EnforceCashReserve;
        public bool BuyingWood;
        public FearPosture Fear;
        public double LocalRawProdPerProducerMo;
        public double WorkshopProdPerMo;
        public int WalkDistanceTiles;
        public int FinishedBuyLot;
        public int RawBuyLot;
        public int IntermediateBuyLot;
        public int WoodBuyLot;
        public int WoodSellUnit;
        public int RawSellUnit;
        public int IntermediateSellUnit;
    }

    public struct ManufacturingModeDecision
    {
        public ManufacturingChain Chain;
        public ManufacturingMode Mode;
        public bool Feasible;
        public bool Affordable;
        public int DemandUnits;
        public int TargetWorkshops;
        public int TargetMills;
        public int TargetRawProducers;
        public int RawLotsToBuy;
        public int IntermediateLotsToBuy;
        public int FinishedLotsToBuy;
        public int WoodLotsToBuy;
        public int UpfrontGold;
        public int FullCostGold;
        public int CostLocalOnly;
        public int CostBuyRaw;
        public int CostBuyFlour;
        public int CostHybrid;
        public int CostBuyFinished;
        public bool BuyRawFeasible;
        public bool HybridUsesBuyFinished;
    }

    public struct HybridTopUpDecision
    {
        public bool ShouldBuy;
        public bool BelowTrigger;
        public bool BlockedByCashReserve;
        public int TriggerThreshold;
        public int ShortfallUnits;
        public int NeededLots;
        public int LotsToBuy;
        public int LotCostGold;
        public int TotalCostGold;
        public int PostBuyGold;
    }

    public struct DoubleRationsDecision
    {
        public int BestRation;
        public bool UseDoubleRations;
        public int TaxRate;
        public bool TargetMet;
        public int Fc25;
        public ManufacturingMode FoodSourceMode;
        public int ReserveFloor;
        public int SellFloor;
        public int FoodLotsToBuy;
        public int FoodLotsToSell;
        public double NetCashNormal;
        public double NetCashExtra;
        public double NetCashDouble;
        public double BestNetCash;
    }

    // Verified Crusader DE 2.8.2 pure-C# 5, zero-allocation economic supremacy policies:
    //   1. 3-Way Fear Posture (EconomyBoom -5 / Neutral 0 / CombatSurge +5)
    //   2. Cold-Start & Manhattan <= 40 Reach-Gated Religion (Chapel / Church / Cathedral)
    //   3. 4-Way Discrete Lot-5 Ale Switcher (LocalOnly / BuyRawHops+Brew / Hybrid / BuyAle)
    //   4. All-9-Chain Demand-Matched Lot-5 Manufacturing, Hybrid Deficit Top-Up, and Discrete Double Rations
    public static partial class EconomyPolicy
    {
        // Shared cash reserve mirror (matches WorkforceBudget.OperatingCashReserve without cross-file compile coupling).
        public const int DefaultOperatingCashReserve = 200;

        // Verified DE 2.8.2 Skirmish Fear Factor constants.
        public const int BadThingGoldCost = 40;
        public const int GoodThingGoldCost = 20;
        public const int FearPopulationBracket = 16;
        public const double FearBoomStandardMultiplier = 2.0;        // -5: 200% workshops/mines/quarries/farms
        public const double FearBoomGrainMultiplier = 1.5;           // -5: 150% wheat/bakeries
        public const double FearNeutralMultiplier = 1.0;             //  0: 100%
        public const double FearCombatWorkshopSlackMultiplier = 0.579;      // +5: 57.9% slack penalty
        public const double FearCombatGrainSlackMultiplier = 2.0 / 3.0;     // +5: 66.7% slack penalty
        public const double FearNeutralizeLeadMonths = 1.0;

        // Verified DE 2.8.2 Religion constants.
        public const int ChapelGoldCost = 250;
        public const int ChurchGoldCost = 500;
        public const int CathedralGoldCost = 1000;
        public const int ChapelPermanentBasePop = 0;
        public const int ChurchPermanentBasePop = 1;
        public const int CathedralPermanentBasePop = 2;
        public const int ReligionMaxManhattanReach = 40;
        public const int ChurchBaseOnlyMinPop = 150;
        public const int CathedralBaseOnlyMinPop = 200;
        public const double MinReligionHorizonMonths = 11.0;
        public const double DefaultReligionWorkerWagePerMonth = 6.0;
        public const double DefaultPriestBlessRatePerMonth = 16.0;

        // Verified DE 2.8.2 Ale / Hops / Brewery constants.
        public const int BreweryWoodCost = 10;
        public const int BreweryGoldCost = 0;
        public const int HopsFarmWoodCost = 15;
        public const int HopsFarmOasisTiles = 81;
        public const int DefaultHopsBuyLot = 75;
        public const int DefaultHopsSellUnit = 8;
        public const int DefaultAleBuyLot = 100;
        public const int DefaultAleSellUnit = 10;
        public const double BreweryLeadMonths = 1.245;
        public const double HopsRampMonths = 6.75;
        public const double FirstLocalAleMonths = BreweryLeadMonths + HopsRampMonths; // 7.995m (~8.0m)
        public const double DefaultInnAleDemandPerMo = 0.5;
        public const double DefaultHopsPerFarmMo = 1.0;
        public const double DefaultBreweryAlePerMo = 1.0 / BreweryLeadMonths;

        // Verified DE 2.8.2 Bread / Flour / Wheat & Weapon workshop costs.
        public const int WheatFarmWoodCost = 15;
        public const int MillWoodCost = 20;
        public const int MillWorkers = 3;
        public const int BakeryWoodCost = 10;
        public const int FletcherWoodCost = 20;
        public const int FletcherGoldCost = 100;
        public const int NativePoleturnerWoodCost = 10;
        public const int WoodcutterWoodCost = 3;
        public const int DefaultBreadBuyLot = 40;
        public const int DefaultBreadSellLot = 20;
        public const int DefaultFlourBuyLot = 160;
        public const int DefaultFlourSellLot = 50;
        public const int DefaultWheatBuyLot = 115;
        public const int DefaultWheatSellLot = 40;
        public const int BreadPerRawLot5 = 40; // 5 Wheat or 5 Flour -> 40 Bread
        public const double DefaultWoodcutterWoodPerMo = 4.0;
        public const double DefaultIronMineIronPerMo = 1.5;
        public const double DefaultDairyLeatherPerMo = 0.5;
        public const double DefaultTannerLeatherPerMo = 1.0;
        public const double HybridTopUpDeficitMonths = 0.75;

        private static int CeilNonNegative(double value)
        {
            if (value <= 1e-9) return 0;
            return (int)Math.Ceiling(value - 1e-9);
        }

        private static int FloorNonNegative(double value)
        {
            if (value <= 1e-9) return 0;
            return (int)Math.Floor(value + 1e-9);
        }

        private static int CeilLots5(int units)
        {
            if (units <= 0) return 0;
            return (units + 4) / 5;
        }

        public static int DefaultSellLotQuote(int goodId)
        {
            switch (goodId)
            {
                case GoodIdWood: return 5;
                case GoodIdRawHops: return 40;
                case GoodIdStone: return 35;
                case GoodIdIron: return 115;
                case GoodIdRawWheat: return 40;
                case GoodIdBread:
                case GoodIdCheese:
                case GoodIdMeat:
                case GoodIdFruit: return 20;
                case GoodIdAle: return 50;
                case GoodIdFlour: return 50;
                case GoodIdBows: return 75;
                case GoodIdCrossbows: return 150;
                case GoodIdSpears: return 50;
                case GoodIdPikes: return 90;
                case GoodIdMaces: return 150;
                case GoodIdSwords: return 150;
                case GoodIdLeatherArmour: return 60;
                case GoodIdMetalArmour: return 150;
                default: return 0;
            }
        }

        // Single-pool discrete lot-5 cost helper (monotonically non-increasing in availStock,
        // monotonically non-decreasing in needUnits whenever buyLot >= 5 * sellUnit).
        private static void ComputeLot5PoolCost(
            int needUnits,
            int availStock,
            int buyLot,
            int sellUnit,
            out int lotsToBuy,
            out int upfrontGold,
            out int fullCostGold)
        {
            int need = needUnits > 0 ? needUnits : 0;
            int stock = availStock > 0 ? availStock : 0;
            int shortUnits = need > stock ? need - stock : 0;
            int lots = CeilLots5(shortUnits);
            int bought = lots * 5;
            int excess = bought > shortUnits ? bought - shortUnits : 0;
            int usedStock = stock < need ? stock : need;
            int upf = lots * buyLot;
            int full = upf + usedStock * sellUnit - excess * sellUnit;
            if (full < 0) full = 0;

            lotsToBuy = lots;
            upfrontGold = upf;
            fullCostGold = full;
        }

        // -----------------------------------------------------------------------------------------
        // 1. 3-WAY FEAR POSTURE (EconomyBoom = -5, Neutral = 0, CombatSurge = +5)
        // -----------------------------------------------------------------------------------------

        public static double FearYieldMultiplier(FearPosture posture, bool isWheatOrBakery)
        {
            if (posture == FearPosture.EconomyBoom)
                return isWheatOrBakery ? FearBoomGrainMultiplier : FearBoomStandardMultiplier;
            if (posture == FearPosture.CombatSurge)
                return isWheatOrBakery ? FearCombatGrainSlackMultiplier : FearCombatWorkshopSlackMultiplier;
            return FearNeutralMultiplier;
        }

        public static int FearBuildingCount(int population)
        {
            int p = population > 0 ? population : 0;
            return (p / FearPopulationBracket) + 1;
        }

        public static int FearCapex(FearPosture target, int population, int existingBad = 0, int existingGood = 0)
        {
            if (target == FearPosture.Neutral) return 0;
            int needed = FearBuildingCount(population);
            if (target == FearPosture.EconomyBoom)
            {
                int have = existingBad > 0 ? existingBad : 0;
                int add = needed > have ? needed - have : 0;
                return add * BadThingGoldCost;
            }
            int haveGood = existingGood > 0 ? existingGood : 0;
            int addGood = needed > haveGood ? needed - haveGood : 0;
            return addGood * GoodThingGoldCost;
        }

        public static double ComputeFearStreamCashMo(
            double neutralProdMo,
            bool hasRawCap,
            double neutralRawCapMo,
            bool rawCapFixed,
            double demandMo,
            double buyUnit,
            double sellUnit,
            FearPosture posture,
            bool isWheatOrBakery)
        {
            double prod = neutralProdMo > 0.0 ? neutralProdMo : 0.0;
            double dem = demandMo > 0.0 ? demandMo : 0.0;
            if (prod <= 1e-12 && dem <= 1e-12) return 0.0;

            double mult = FearYieldMultiplier(posture, isWheatOrBakery);
            double effProd = prod * mult;
            if (hasRawCap || neutralRawCapMo > 0.0)
            {
                double rawBase = neutralRawCapMo > 0.0 ? neutralRawCapMo : 0.0;
                double rawCap = rawCapFixed ? rawBase : rawBase * mult;
                if (effProd > rawCap) effProd = rawCap;
            }

            double delta = effProd - dem;
            return delta < 0.0 ? delta * buyUnit : delta * sellUnit;
        }

        private static double EvaluateFearNetCashMo(
            FearEconomySnapshot snap,
            FearPosture posture,
            out int taxRate,
            out bool targetMet)
        {
            int p = snap.Population > 0 ? snap.Population : 0;
            int nonTax25 = snap.BaseNonTaxPop25 + 25 * (int)posture;
            int fc25;
            SolveTaxForNonTaxHappiness(p, snap.Popularity, nonTax25, snap.Gold, out taxRate, out targetMet, out fc25);

            double cash = TaxGoldPerMonth(p, taxRate);

            double grainBuy = snap.GrainBuyUnit > 0.0 ? snap.GrainBuyUnit : 8.0;
            double grainSell = snap.GrainSellUnit > 0.0 ? snap.GrainSellUnit : 4.0;
            cash += ComputeFearStreamCashMo(
                snap.GrainProdMo, snap.HasGrainRawCap, snap.GrainRawCapMo, snap.GrainRawCapFixed,
                snap.GrainDemandMo, grainBuy, grainSell, posture, true);

            double foodBuy = snap.OtherFoodBuyUnit > 0.0 ? snap.OtherFoodBuyUnit : 8.0;
            double foodSell = snap.OtherFoodSellUnit > 0.0 ? snap.OtherFoodSellUnit : 4.0;
            cash += ComputeFearStreamCashMo(
                snap.OtherFoodProdMo, false, 0.0, false,
                snap.OtherFoodDemandMo, foodBuy, foodSell, posture, false);

            double woodBuy = snap.WoodBuyUnit > 0.0 ? snap.WoodBuyUnit : 4.0;
            double woodSell = snap.WoodSellUnit > 0.0 ? snap.WoodSellUnit : 1.0;
            cash += ComputeFearStreamCashMo(
                snap.WoodProdMo, false, 0.0, false,
                snap.WoodDemandMo, woodBuy, woodSell, posture, false);

            double stoneBuy = snap.StoneBuyUnit > 0.0 ? snap.StoneBuyUnit : 14.0;
            double stoneSell = snap.StoneSellUnit > 0.0 ? snap.StoneSellUnit : 7.0;
            cash += ComputeFearStreamCashMo(
                snap.StoneProdMo, false, 0.0, false,
                snap.StoneDemandMo, stoneBuy, stoneSell, posture, false);

            double ironBuy = snap.IronBuyUnit > 0.0 ? snap.IronBuyUnit : 45.0;
            double ironSell = snap.IronSellUnit > 0.0 ? snap.IronSellUnit : 23.0;
            cash += ComputeFearStreamCashMo(
                snap.IronProdMo, false, 0.0, false,
                snap.IronDemandMo, ironBuy, ironSell, posture, false);

            double wsBuy = snap.WorkshopBuyUnit > 0.0 ? snap.WorkshopBuyUnit : 58.0;
            double wsSell = snap.WorkshopSellUnit > 0.0 ? snap.WorkshopSellUnit : 30.0;
            cash += ComputeFearStreamCashMo(
                snap.WorkshopProdMo, snap.HasWorkshopRawCap, snap.WorkshopRawCapMo, snap.WorkshopRawCapFixed,
                snap.WorkshopDemandMo, wsBuy, wsSell, posture, false);

            double ws2Buy = snap.SecondaryWorkshopBuyUnit > 0.0 ? snap.SecondaryWorkshopBuyUnit : 20.0;
            double ws2Sell = snap.SecondaryWorkshopSellUnit > 0.0 ? snap.SecondaryWorkshopSellUnit : 10.0;
            cash += ComputeFearStreamCashMo(
                snap.SecondaryWorkshopProdMo, snap.HasSecondaryWorkshopRawCap, snap.SecondaryWorkshopRawCapMo,
                snap.SecondaryWorkshopRawCapFixed, snap.SecondaryWorkshopDemandMo, ws2Buy, ws2Sell, posture, false);

            return cash;
        }

        public static FearPostureDecision SelectFearPosture3Way(FearEconomySnapshot snap)
        {
            FearPostureDecision dec = default(FearPostureDecision);
            dec.Posture = FearPosture.Neutral;
            if (snap.Population <= 0) return dec;

            double h = snap.HorizonMonths > 0.0 ? snap.HorizonMonths : 0.0;
            int reserve = snap.OperatingCashReserve > 0
                ? snap.OperatingCashReserve
                : (snap.EnforceCashReserve ? DefaultOperatingCashReserve : 0);

            int reqBuildings = FearBuildingCount(snap.Population);
            int capBoom = FearCapex(FearPosture.EconomyBoom, snap.Population, snap.ExistingBadBuildings, snap.ExistingGoodBuildings);
            int capNeutral = 0;
            int capCombat = FearCapex(FearPosture.CombatSurge, snap.Population, snap.ExistingBadBuildings, snap.ExistingGoodBuildings);

            bool peaceAllowsBoom = snap.PeaceActive && snap.PeaceRemainingMonths > FearNeutralizeLeadMonths + 1e-9;
            bool fightGate = snap.FightImminent || !peaceAllowsBoom;

            int taxBoom, taxNeutral, taxCombat;
            bool metBoom, metNeutral, metCombat;
            double cashBoom = EvaluateFearNetCashMo(snap, FearPosture.EconomyBoom, out taxBoom, out metBoom);
            double cashNeutral = EvaluateFearNetCashMo(snap, FearPosture.Neutral, out taxNeutral, out metNeutral);
            double cashCombat = EvaluateFearNetCashMo(snap, FearPosture.CombatSurge, out taxCombat, out metCombat);

            double combatBonus = snap.FightImminent && snap.CombatSurgeBonusGold > 0.0
                ? snap.CombatSurgeBonusGold
                : 0.0;

            double scoreBoom = h * cashBoom - capBoom;
            double scoreNeutral = h * cashNeutral - capNeutral;
            double scoreCombat = h * cashCombat + combatBonus - capCombat;

            bool checkCash = snap.EnforceCashReserve || snap.Gold > 0;
            bool boomAffordable = !checkCash || capBoom == 0 || (snap.Gold - reserve >= capBoom) ||
                (snap.CurrentPosture == FearPosture.EconomyBoom && snap.ExistingBadBuildings > 0);
            int minCombatStep = !snap.PeaceActive && snap.FightImminent && snap.CombatSurgeBonusGold > 0.0
                ? (capCombat < GoodThingGoldCost ? capCombat : GoodThingGoldCost)
                : capCombat;
            bool combatAffordable = !checkCash || capCombat == 0 || (snap.Gold - reserve >= minCombatStep) ||
                (snap.CurrentPosture == FearPosture.CombatSurge && snap.ExistingGoodBuildings > 0);

            bool boomAllowed = !fightGate && boomAffordable;
            bool combatAllowed = combatAffordable;

            dec.EconomyBoomForbidden = fightGate;
            dec.NeutralizeBeforeFight = fightGate;
            dec.RequiredBuildings = reqBuildings;
            dec.CapexBoom = capBoom;
            dec.CapexNeutral = capNeutral;
            dec.CapexCombat = capCombat;
            dec.NetCashBoomMo = cashBoom;
            dec.NetCashNeutralMo = cashNeutral;
            dec.NetCashCombatMo = cashCombat;
            dec.ScoreBoom = scoreBoom;
            dec.ScoreNeutral = scoreNeutral;
            dec.ScoreCombat = scoreCombat;
            dec.TaxRateBoom = taxBoom;
            dec.TaxRateNeutral = taxNeutral;
            dec.TaxRateCombat = taxCombat;
            dec.TargetMetBoom = metBoom;
            dec.TargetMetNeutral = metNeutral;
            dec.TargetMetCombat = metCombat;

            // Evaluate in Neutral -> EconomyBoom -> CombatSurge order so ties favor Neutral (or CurrentPosture).
            FearPosture bestPosture = FearPosture.Neutral;
            bool bestMet = metNeutral;
            double bestScore = scoreNeutral;

            if (boomAllowed && IsBetterFearCandidate(
                    FearPosture.EconomyBoom, metBoom, scoreBoom,
                    bestPosture, bestMet, bestScore, snap.CurrentPosture))
            {
                bestPosture = FearPosture.EconomyBoom;
                bestMet = metBoom;
                bestScore = scoreBoom;
            }

            if (combatAllowed && IsBetterFearCandidate(
                    FearPosture.CombatSurge, metCombat, scoreCombat,
                    bestPosture, bestMet, bestScore, snap.CurrentPosture))
            {
                bestPosture = FearPosture.CombatSurge;
                bestMet = metCombat;
                bestScore = scoreCombat;
            }

            dec.Posture = bestPosture;
            return dec;
        }

        private static bool IsBetterFearCandidate(
            FearPosture candPosture,
            bool candMet,
            double candScore,
            FearPosture bestPosture,
            bool bestMet,
            double bestScore,
            FearPosture currentPosture)
        {
            if (candMet != bestMet) return candMet;
            if (candScore > bestScore + 1e-6) return true;
            if (Math.Abs(candScore - bestScore) <= 1e-6)
                return candPosture == currentPosture && bestPosture != currentPosture;
            return false;
        }

        // -----------------------------------------------------------------------------------------
        // 2. COLD-START & MANHATTAN <= 40 REACH-GATED RELIGION
        // -----------------------------------------------------------------------------------------

        public static bool IsWithinReligionReach(int siteX, int siteY, int targetX, int targetY)
        {
            int dx = siteX - targetX;
            if (dx < 0) dx = -dx;
            int dy = siteY - targetY;
            if (dy < 0) dy = -dy;
            return (dx + dy) <= ReligionMaxManhattanReach;
        }

        public static int ReligionMinReachableForBlessing(int population)
        {
            if (population <= 0) return 0;
            return (population + 3) / 4; // ceil(0.25 * P)
        }

        public static int ReligionBlessingBonus(int population, int blessedCount)
        {
            if (population <= 0 || blessedCount <= 0) return 0;
            int q1 = (population + 3) / 4;
            if (blessedCount < q1) return 0;
            int q2 = (population + 1) / 2;
            if (blessedCount < q2) return 2;
            int q3 = (3 * population + 3) / 4;
            if (blessedCount < q3) return 4;
            if (blessedCount < population) return 6;
            return 8;
        }

        public static int ReligionPermanentBase(ReligionTier tier)
        {
            switch (tier)
            {
                case ReligionTier.Chapel: return ChapelPermanentBasePop;
                case ReligionTier.Church: return ChurchPermanentBasePop;
                case ReligionTier.Cathedral: return CathedralPermanentBasePop;
                default: return 0;
            }
        }

        public static int ReligionCapexGold(ReligionTier tier)
        {
            switch (tier)
            {
                case ReligionTier.Chapel: return ChapelGoldCost;
                case ReligionTier.Church: return ChurchGoldCost;
                case ReligionTier.Cathedral: return CathedralGoldCost;
                default: return 0;
            }
        }

        private static double MonthlyTaxAtNonTaxPop(int pop, int popularity, int nonTaxPop, int gold)
        {
            int taxRate;
            bool targetMet;
            int fc25;
            SolveTaxForNonTaxHappiness(pop, popularity, 25 * nonTaxPop, gold, out taxRate, out targetMet, out fc25);
            return TaxGoldPerMonth(pop, taxRate);
        }

        private static double IntegrateColdStartReligionTaxGain(
            int pop,
            int popularity,
            int baseNonTaxPop,
            int gold,
            int permanentBase,
            int effectiveReachable,
            bool creditBlessings,
            double horizonMonths,
            double priestBlessRatePerMonth)
        {
            double baseTaxMo = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop, gold);
            if (!creditBlessings || effectiveReachable <= 0 || priestBlessRatePerMonth <= 1e-9)
            {
                double gainMo = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop + permanentBase, gold) - baseTaxMo;
                return gainMo > 0.0 ? gainMo * horizonMonths : 0.0;
            }

            int q1 = (pop + 3) / 4;
            int q2 = (pop + 1) / 2;
            int q3 = (3 * pop + 3) / 4;
            int q4 = pop;

            double t1 = effectiveReachable >= q1 ? (q1 / priestBlessRatePerMonth) : horizonMonths;
            double t2 = effectiveReachable >= q2 ? (q2 / priestBlessRatePerMonth) : horizonMonths;
            double t3 = effectiveReachable >= q3 ? (q3 / priestBlessRatePerMonth) : horizonMonths;
            double t4 = effectiveReachable >= q4 ? (q4 / priestBlessRatePerMonth) : horizonMonths;

            if (t1 > horizonMonths) t1 = horizonMonths;
            if (t2 > horizonMonths) t2 = horizonMonths;
            if (t3 > horizonMonths) t3 = horizonMonths;
            if (t4 > horizonMonths) t4 = horizonMonths;

            double cum = 0.0;
            double dt0 = t1;
            if (dt0 > 0.0)
            {
                double g0 = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop + permanentBase, gold) - baseTaxMo;
                if (g0 > 0.0) cum += g0 * dt0;
            }
            double dt1 = t2 - t1;
            if (dt1 > 0.0)
            {
                double g1 = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop + permanentBase + 2, gold) - baseTaxMo;
                if (g1 > 0.0) cum += g1 * dt1;
            }
            double dt2 = t3 - t2;
            if (dt2 > 0.0)
            {
                double g2 = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop + permanentBase + 4, gold) - baseTaxMo;
                if (g2 > 0.0) cum += g2 * dt2;
            }
            double dt3 = t4 - t3;
            if (dt3 > 0.0)
            {
                double g3 = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop + permanentBase + 6, gold) - baseTaxMo;
                if (g3 > 0.0) cum += g3 * dt3;
            }
            double dt4 = horizonMonths - t4;
            if (dt4 > 0.0)
            {
                double g4 = MonthlyTaxAtNonTaxPop(pop, popularity, baseNonTaxPop + permanentBase + 8, gold) - baseTaxMo;
                if (g4 > 0.0) cum += g4 * dt4;
            }
            return cum;
        }

        public static ReligionColdStartDecision EvaluateReligionColdStart(
            int population,
            int popularity,
            int baseNonTaxPop,
            int reachablePeasantsWithin40,
            double horizonMonths,
            int availableGold,
            int operatingCashReserve = DefaultOperatingCashReserve,
            double workerWagePerMonth = DefaultReligionWorkerWagePerMonth,
            int manhattanDistance = 0,
            double priestBlessRatePerMonth = DefaultPriestBlessRatePerMonth)
        {
            ReligionColdStartDecision dec = default(ReligionColdStartDecision);
            dec.Tier = ReligionTier.None;
            if (population <= 0) return dec;

            int minReach = ReligionMinReachableForBlessing(population);
            bool reachUnknown = reachablePeasantsWithin40 < 0;
            int effReach = 0;
            if (!reachUnknown && manhattanDistance <= ReligionMaxManhattanReach)
            {
                effReach = reachablePeasantsWithin40 > population ? population : reachablePeasantsWithin40;
                if (effReach < 0) effReach = 0;
            }

            bool creditBlessing = !reachUnknown && effReach >= minReach;
            dec.ReachUnknown = reachUnknown;
            dec.BlessingCredited = creditBlessing;
            dec.MinReachableForBlessing = minReach;
            dec.EffectiveReachable = effReach;

            if (horizonMonths < MinReligionHorizonMonths - 1e-9)
                return dec;

            int reserve = operatingCashReserve > 0 ? operatingCashReserve : 0;
            double wage = workerWagePerMonth > 0.0 ? workerWagePerMonth : 0.0;
            double blessRate = priestBlessRatePerMonth > 0.0 ? priestBlessRatePerMonth : DefaultPriestBlessRatePerMonth;
            int steadyBless = creditBlessing ? ReligionBlessingBonus(population, effReach) : 0;

            ReligionTier bestTier = ReligionTier.None;
            double bestProfit = -1e-9;
            double bestCumTax = 0.0;
            double bestTotalCost = 0.0;
            int bestCapex = int.MaxValue;

            for (int t = 1; t <= 3; t++)
            {
                ReligionTier tier = (ReligionTier)t;
                int permBase = ReligionPermanentBase(tier);
                int capex = ReligionCapexGold(tier);

                if (!creditBlessing)
                {
                    if (tier == ReligionTier.Chapel) continue; // Reject Chapel when blessing reach is unknown or < ceil(0.25*P)
                    if (tier == ReligionTier.Church && population < ChurchBaseOnlyMinPop) continue;
                    if (tier == ReligionTier.Cathedral && population < CathedralBaseOnlyMinPop) continue;
                }

                if (availableGold - reserve < capex) continue;

                double cumTax = IntegrateColdStartReligionTaxGain(
                    population, popularity, baseNonTaxPop, availableGold,
                    permBase, effReach, creditBlessing, horizonMonths, blessRate);
                double totalCost = capex + wage * horizonMonths;
                double netProfit = cumTax - totalCost;
                if (cumTax + 1e-9 < totalCost) continue;

                // Strictly higher net profit wins; tie-break favors lower capex (Chapel > Church > Cathedral).
                if (bestTier == ReligionTier.None ||
                    netProfit > bestProfit + 1e-6 ||
                    (Math.Abs(netProfit - bestProfit) <= 1e-6 && capex < bestCapex))
                {
                    bestTier = tier;
                    bestProfit = netProfit;
                    bestCumTax = cumTax;
                    bestTotalCost = totalCost;
                    bestCapex = capex;
                }
            }

            if (bestTier != ReligionTier.None)
            {
                dec.Tier = bestTier;
                dec.ShouldBuild = true;
                dec.PermanentBaseBonus = ReligionPermanentBase(bestTier);
                dec.SteadyBlessingBonus = steadyBless;
                dec.CapexGold = bestCapex;
                dec.CumulativeTaxGainGold = bestCumTax;
                dec.TotalCostGold = bestTotalCost;
                dec.NetProfitGold = bestProfit;
            }

            return dec;
        }

        // -----------------------------------------------------------------------------------------
        // 3. 4-WAY DISCRETE LOT-5 ALE SWITCHER (A: LocalOnly, B: BuyRawHops+Brew, C: Hybrid, D: BuyAle)
        // -----------------------------------------------------------------------------------------

        private static int ComputeHousingWoodNeed(int newWorkers, int freeHousing)
        {
            int workers = newWorkers > 0 ? newWorkers : 0;
            int fh = freeHousing > 0 ? freeHousing : 0;
            if (workers <= fh) return 0;
            int shortSlots = workers - fh;
            int hovels = (shortSlots + HovelHousingSlots - 1) / HovelHousingSlots;
            return hovels * HovelWoodCost;
        }

        public static AleModeDecision SelectAleModeLot5(AlePolicyInput input)
        {
            AleModeDecision dec = default(AleModeDecision);
            dec.CostLocalOnly = int.MaxValue;
            dec.CostBuyRawHops = int.MaxValue;
            dec.CostHybrid = int.MaxValue;
            dec.CostBuyAle = int.MaxValue;

            double demandMo = input.DemandAleMo > 0.0
                ? input.DemandAleMo
                : (input.OpenInns > 0 ? input.OpenInns * DefaultInnAleDemandPerMo : 0.0);
            double h = input.HorizonMonths > 0.0 ? input.HorizonMonths : 0.0;
            int totalDemand = CeilNonNegative(demandMo * h);
            dec.TotalDemandAle = totalDemand;

            int openInns = input.OpenInns > 0 ? input.OpenInns : 0;
            int stockAle = input.StockAle > 0 ? input.StockAle : 0;
            int stockHops = input.StockHops > 0 ? input.StockHops : 0;
            int existBrew = input.ExistingBreweries > 0 ? input.ExistingBreweries : 0;
            int existFarms = input.ExistingHopsFarms > 0 ? input.ExistingHopsFarms : 0;
            int maxFarms = input.MaxHopsFarms > existFarms ? input.MaxHopsFarms : existFarms;
            int maxBrew = input.MaxBreweries > 0 ? input.MaxBreweries : 16;
            if (maxBrew < existBrew) maxBrew = existBrew;

            int availWood = input.BuyingWood ? 0 : (input.AvailWood > 0 ? input.AvailWood : 0);
            int freeHousing = input.FreeHousing > 0 ? input.FreeHousing : 0;
            int reserve = input.OperatingCashReserve > 0
                ? input.OperatingCashReserve
                : (input.EnforceCashReserve ? DefaultOperatingCashReserve : 0);
            bool enforceCash = input.EnforceCashReserve;

            int aleBuyLot = input.AleBuyLot > 0 ? input.AleBuyLot : DefaultAleBuyLot;
            int hopsBuyLot = input.HopsBuyLot > 0 ? input.HopsBuyLot : DefaultHopsBuyLot;
            int woodBuyLot = input.WoodBuyLot > 0 ? input.WoodBuyLot : DefaultWoodBuyLot;
            int woodSellUnit = input.WoodSellUnit > 0 ? input.WoodSellUnit : DefaultWoodSellUnit;
            int hopsSellUnit = input.HopsSellUnit > 0 ? input.HopsSellUnit : DefaultHopsSellUnit;

            double fearMult = FearYieldMultiplier(input.Fear, false);
            double hopsPerFarmMo = (input.HopsPerFarmMo > 0.0 ? input.HopsPerFarmMo : DefaultHopsPerFarmMo) * fearMult;
            double brewAlePerMo = (input.BreweryAlePerMo > 0.0 ? input.BreweryAlePerMo : DefaultBreweryAlePerMo) * fearMult;

            bool emptyInnsBridge = openInns > 0 && stockAle <= 0;
            dec.NeedsBridgingAleLot = emptyInnsBridge;

            if (totalDemand <= 0)
            {
                if (emptyInnsBridge)
                {
                    // Even over a tiny/zero horizon, open Inns at 0 Ale require 1 bridging lot (never unbridged A).
                    dec.Mode = AleSupplyMode.BuyAle;
                    dec.Feasible = true;
                    dec.BuyAleFeasible = true;
                    dec.CostBuyAle = aleBuyLot;
                    dec.AleLotsToBuy = 1;
                    dec.BridgingAleLots = 1;
                    dec.UpfrontGold = aleBuyLot;
                    dec.FullCostGold = aleBuyLot;
                    dec.Affordable = !enforceCash || (input.AvailableGold - reserve >= aleBuyLot);
                    return dec;
                }
                dec.Mode = AleSupplyMode.LocalOnly;
                dec.Feasible = true;
                dec.Affordable = true;
                dec.LocalOnlyFeasible = true;
                dec.BuyAleFeasible = true;
                dec.CostLocalOnly = 0;
                dec.CostBuyAle = 0;
                dec.TargetBreweries = existBrew;
                dec.TargetHopsFarms = existFarms;
                return dec;
            }

            double brewLead = BreweryLeadMonths;
            double firstLocalAle = FirstLocalAleMonths; // 6.75m Hops ramp + 1.245m Brewery lead = 7.995m (~8.0m)
            int demandDuringBrewLead = CeilNonNegative(demandMo * Math.Min(h, brewLead));
            int demandDuringFirstLocal = CeilNonNegative(demandMo * Math.Min(h, firstLocalAle));
            int rampedFarms = input.ExistingHopsRamped ? existFarms : 0;

            bool steadyRampedFlow = rampedFarms > 0 && existBrew > 0 && stockHops > 0;
            double rampedAleWindow = steadyRampedFlow ? h : Math.Max(0.0, h - brewLead);
            double newFarmAleWindow = Math.Max(0.0, h - firstLocalAle);
            double brewWindowFromBoughtHops = (existBrew > 0 && stockHops > 0) ? h : Math.Max(0.0, h - brewLead);

            // --- Mode D: BuyAle (buy finished Ale in discrete lot-5, 0 Hops, 0 new buildings) ---
            int dAleShort = totalDemand > stockAle ? totalDemand - stockAle : 0;
            int dAleLots = CeilLots5(dAleShort);
            if (emptyInnsBridge && dAleLots < 1) dAleLots = 1;
            int dAleUpf = dAleLots * aleBuyLot;
            int dAleExcess = dAleLots * 5 > dAleShort ? dAleLots * 5 - dAleShort : 0;
            int dCost = dAleUpf - dAleExcess * DefaultAleSellUnit;
            if (dCost < 0) dCost = 0;
            bool dFeas = true;
            bool dAff = !enforceCash || (input.AvailableGold - reserve >= dAleUpf);
            dec.BuyAleFeasible = dFeas;
            dec.CostBuyAle = dCost;

            // --- Mode A: LocalOnly (0 Ale bought, 0 Hops bought; NEVER unbridged from empty!) ---
            bool aFeas = false;
            int aCost = int.MaxValue;
            int aUpf = 0, aWoodLots = 0, aTargetBrew = existBrew, aTargetFarms = existFarms;

            if (!emptyInnsBridge)
            {
                int aleNeededFromBrew = totalDemand > stockAle ? totalDemand - stockAle : 0;
                if (aleNeededFromBrew == 0)
                {
                    aFeas = true;
                    aCost = 0;
                    aUpf = 0;
                    aWoodLots = 0;
                    aTargetBrew = existBrew;
                    aTargetFarms = existFarms;
                }
                else
                {
                    // Must survive the initial brew lead from existing Ale stock alone.
                    bool brewLeadCovered = (existBrew > 0 && stockHops > 0) || stockAle >= demandDuringBrewLead;
                    if (brewLeadCovered && rampedAleWindow > 1e-9)
                    {
                        int rampedDuringFirstLocal = FloorNonNegative(
                            Math.Max(0.0, Math.Min(h, firstLocalAle) - (steadyRampedFlow ? 0.0 : brewLead))
                            * rampedFarms * hopsPerFarmMo);
                        int preNewSupply = stockAle + Math.Min(stockHops + rampedDuringFirstLocal,
                            FloorNonNegative(Math.Min(h, firstLocalAle) * maxBrew * brewAlePerMo));

                        int farmCap = maxFarms < 16 ? maxFarms : 16;
                        for (int f = existFarms; f <= farmCap; f++)
                        {
                            int newFarms = f - existFarms;
                            int unrampedFarms = f - rampedFarms;
                            int localHopsProduced = FloorNonNegative(rampedAleWindow * rampedFarms * hopsPerFarmMo)
                                + FloorNonNegative(newFarmAleWindow * unrampedFarms * hopsPerFarmMo);
                            if (stockHops + localHopsProduced < aleNeededFromBrew) continue;
                            // If relying on new/unramped farms, existing stock + ramped flow must bridge [0, 8.0m].
                            if (unrampedFarms > 0 && preNewSupply < demandDuringFirstLocal) continue;

                            int minBrewForTotal = CeilNonNegative(aleNeededFromBrew / (rampedAleWindow * brewAlePerMo));
                            int reqBrew = existBrew > minBrewForTotal ? existBrew : minBrewForTotal;
                            if (reqBrew < 1) reqBrew = 1;
                            if (reqBrew > maxBrew) continue;

                            // Verify new-farm post-ramp harvest can also be brewed within [7.995m, H].
                            int postRampNeeded = aleNeededFromBrew - stockHops
                                - FloorNonNegative(rampedAleWindow * rampedFarms * hopsPerFarmMo);
                            if (postRampNeeded > 0)
                            {
                                if (newFarmAleWindow <= 1e-9) continue;
                                int postBrew = CeilNonNegative(postRampNeeded / (newFarmAleWindow * brewAlePerMo));
                                if (postBrew > reqBrew) reqBrew = postBrew;
                                if (reqBrew > maxBrew) continue;
                            }

                            int newBrew = reqBrew - existBrew;
                            int woodNeed = newFarms * HopsFarmWoodCost + newBrew * BreweryWoodCost
                                + ComputeHousingWoodNeed(newFarms + newBrew, freeHousing);
                            int wLots, wUpf, wFull;
                            ComputeLot5PoolCost(woodNeed, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                            int hopsDepletedFromStock = aleNeededFromBrew > localHopsProduced
                                ? aleNeededFromBrew - localHopsProduced
                                : 0;
                            int candFull = wFull + hopsDepletedFromStock * hopsSellUnit;

                            if (!aFeas || candFull < aCost)
                            {
                                aFeas = true;
                                aCost = candFull;
                                aUpf = wUpf;
                                aWoodLots = wLots;
                                aTargetBrew = reqBrew;
                                aTargetFarms = f;
                            }
                        }
                    }
                }
            }
            bool aAff = aFeas && (!enforceCash || (input.AvailableGold - reserve >= aUpf));
            dec.LocalOnlyFeasible = aFeas;
            dec.CostLocalOnly = aCost;

            // --- Mode B: BuyRawHopsAndBrew (buy Hops in lot-5 + brew; 1 bridging Ale lot when stockAle == 0 & Inns open) ---
            bool bFeas = false;
            int bCost = int.MaxValue;
            int bUpf = 0, bBridgeLots = 0, bHopsLots = 0, bWoodLots = 0, bTargetBrew = existBrew;
            {
                int leadShort = demandDuringBrewLead > stockAle ? demandDuringBrewLead - stockAle : 0;
                int bridgeLots = CeilLots5(leadShort);
                if (emptyInnsBridge && bridgeLots < 1) bridgeLots = 1;

                int aleToBrew = totalDemand - stockAle - bridgeLots * 5;
                if (aleToBrew < 0) aleToBrew = 0;

                if (aleToBrew > 0 && brewWindowFromBoughtHops > 1e-9)
                {
                    int minBrew = CeilNonNegative(aleToBrew / (brewWindowFromBoughtHops * brewAlePerMo));
                    int reqBrew = existBrew > minBrew ? existBrew : minBrew;
                    if (reqBrew < 1) reqBrew = 1;
                    if (reqBrew <= maxBrew)
                    {
                        int newBrew = reqBrew - existBrew;
                        int woodNeed = newBrew * BreweryWoodCost + ComputeHousingWoodNeed(newBrew, freeHousing);
                        int wLots, wUpf, wFull;
                        ComputeLot5PoolCost(woodNeed, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);

                        int hopsLots, hopsUpf, hopsFull;
                        ComputeLot5PoolCost(aleToBrew, stockHops, hopsBuyLot, hopsSellUnit, out hopsLots, out hopsUpf, out hopsFull);

                        int bridgeCost = bridgeLots * aleBuyLot;
                        bFeas = true;
                        bBridgeLots = bridgeLots;
                        bHopsLots = hopsLots;
                        bWoodLots = wLots;
                        bTargetBrew = reqBrew;
                        bUpf = bridgeCost + hopsUpf + wUpf;
                        bCost = bridgeCost + hopsFull + wFull;
                    }
                }
            }
            bool bAff = bFeas && (!enforceCash || (input.AvailableGold - reserve >= bUpf));
            dec.BuyRawHopsFeasible = bFeas;
            dec.CostBuyRawHops = bCost;

            // --- Mode C: Hybrid (local Hops Farm(s) + bridging Ale / deficit Hops lots + brew) ---
            bool cFeas = false;
            int cCost = int.MaxValue;
            int cUpf = 0, cBridgeLots = 0, cHopsLots = 0, cWoodLots = 0, cTargetBrew = existBrew, cTargetFarms = existFarms;
            if (maxFarms >= 1)
            {
                int leadShort = demandDuringBrewLead > stockAle ? demandDuringBrewLead - stockAle : 0;
                int bridgeLots = CeilLots5(leadShort);
                if (emptyInnsBridge && bridgeLots < 1) bridgeLots = 1;

                int aleToBrew = totalDemand - stockAle - bridgeLots * 5;
                if (aleToBrew < 0) aleToBrew = 0;

                if (aleToBrew > 0 && brewWindowFromBoughtHops > 1e-9)
                {
                    int minBrew = CeilNonNegative(aleToBrew / (brewWindowFromBoughtHops * brewAlePerMo));
                    int reqBrewBase = existBrew > minBrew ? existBrew : minBrew;
                    if (reqBrewBase < 1) reqBrewBase = 1;

                    int rampedDuringRamp = FloorNonNegative(
                        Math.Max(0.0, Math.Min(h, firstLocalAle) - (steadyRampedFlow ? 0.0 : brewLead))
                        * rampedFarms * hopsPerFarmMo);
                    int rampNeedBrew = demandDuringFirstLocal - stockAle - bridgeLots * 5;
                    if (rampNeedBrew < 0) rampNeedBrew = 0;
                    int rampPoolNeed = rampNeedBrew > rampedDuringRamp ? rampNeedBrew - rampedDuringRamp : 0;

                    int startF = existFarms > 1 ? existFarms : 1;
                    int farmCap = maxFarms < 16 ? maxFarms : 16;
                    for (int f = startF; f <= farmCap; f++)
                    {
                        int newFarms = f - existFarms;
                        int unrampedFarms = f - rampedFarms;
                        int localHopsProduced = FloorNonNegative(rampedAleWindow * rampedFarms * hopsPerFarmMo)
                            + FloorNonNegative(newFarmAleWindow * unrampedFarms * hopsPerFarmMo);
                        if (localHopsProduced <= 0) continue; // Local farms must actually produce on [0, H]

                        int totalPoolNeed = aleToBrew > localHopsProduced ? aleToBrew - localHopsProduced : 0;
                        int hopsPoolNeed = totalPoolNeed > rampPoolNeed ? totalPoolNeed : rampPoolNeed;

                        int hopsLots, hopsUpf, hopsFull;
                        ComputeLot5PoolCost(hopsPoolNeed, stockHops, hopsBuyLot, hopsSellUnit, out hopsLots, out hopsUpf, out hopsFull);

                        // Pure local (0 bridge + 0 bought hops) belongs to Mode A; Hybrid requires >= 1 bridge or hops lot.
                        if (bridgeLots == 0 && hopsLots == 0) continue;

                        int reqBrew = reqBrewBase;
                        int brewedAfterRamp = aleToBrew - (stockHops + rampedDuringRamp + hopsLots * 5);
                        if (brewedAfterRamp > 0 && newFarmAleWindow > 1e-9)
                        {
                            int postBrew = CeilNonNegative(brewedAfterRamp / (newFarmAleWindow * brewAlePerMo));
                            if (postBrew > reqBrew) reqBrew = postBrew;
                        }
                        if (reqBrew > maxBrew) continue;

                        int newBrew = reqBrew - existBrew;
                        int woodNeed = newFarms * HopsFarmWoodCost + newBrew * BreweryWoodCost
                            + ComputeHousingWoodNeed(newFarms + newBrew, freeHousing);
                        int wLots, wUpf, wFull;
                        ComputeLot5PoolCost(woodNeed, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);

                        int bridgeCost = bridgeLots * aleBuyLot;
                        int candUpf = bridgeCost + hopsUpf + wUpf;
                        int candFull = bridgeCost + hopsFull + wFull;

                        if (!cFeas || candFull < cCost)
                        {
                            cFeas = true;
                            cCost = candFull;
                            cUpf = candUpf;
                            cBridgeLots = bridgeLots;
                            cHopsLots = hopsLots;
                            cWoodLots = wLots;
                            cTargetBrew = reqBrew;
                            cTargetFarms = f;
                        }
                    }
                }
            }
            bool cAff = cFeas && (!enforceCash || (input.AvailableGold - reserve >= cUpf));
            dec.HybridFeasible = cFeas;
            dec.CostHybrid = cCost;

            // --- Select minimum discrete lot-5 cost with exact tie-break priority: A > D > B > C ---
            bool anyAffordable = aAff || dAff || bAff || cAff;
            AleSupplyMode bestMode = AleSupplyMode.BuyAle;
            int bestCost = int.MaxValue;
            bool picked = false;

            // 1. LocalOnly (A)
            if (aFeas && (!anyAffordable || aAff) && aCost < bestCost)
            {
                bestMode = AleSupplyMode.LocalOnly;
                bestCost = aCost;
                picked = true;
            }
            // 2. BuyAle (D)
            if (dFeas && (!anyAffordable || dAff) && dCost < bestCost)
            {
                bestMode = AleSupplyMode.BuyAle;
                bestCost = dCost;
                picked = true;
            }
            // 3. BuyRawHopsAndBrew (B)
            if (bFeas && (!anyAffordable || bAff) && bCost < bestCost)
            {
                bestMode = AleSupplyMode.BuyRawHopsAndBrew;
                bestCost = bCost;
                picked = true;
            }
            // 4. Hybrid (C)
            if (cFeas && (!anyAffordable || cAff) && cCost < bestCost)
            {
                bestMode = AleSupplyMode.Hybrid;
                bestCost = cCost;
                picked = true;
            }

            dec.Mode = bestMode;
            dec.Feasible = picked;
            dec.Affordable = anyAffordable;

            if (bestMode == AleSupplyMode.LocalOnly)
            {
                dec.BridgingAleLots = 0;
                dec.AleLotsToBuy = 0;
                dec.HopsLotsToBuy = 0;
                dec.WoodLotsToBuy = aWoodLots;
                dec.TargetBreweries = aTargetBrew;
                dec.TargetHopsFarms = aTargetFarms;
                dec.NewBreweries = aTargetBrew - existBrew;
                dec.NewHopsFarms = aTargetFarms - existFarms;
                dec.UpfrontGold = aUpf;
                dec.FullCostGold = aCost;
            }
            else if (bestMode == AleSupplyMode.BuyAle)
            {
                dec.BridgingAleLots = emptyInnsBridge ? 1 : 0;
                dec.AleLotsToBuy = dAleLots;
                dec.HopsLotsToBuy = 0;
                dec.WoodLotsToBuy = 0;
                dec.TargetBreweries = existBrew;
                dec.TargetHopsFarms = existFarms;
                dec.NewBreweries = 0;
                dec.NewHopsFarms = 0;
                dec.UpfrontGold = dAleUpf;
                dec.FullCostGold = dCost;
            }
            else if (bestMode == AleSupplyMode.BuyRawHopsAndBrew)
            {
                dec.BridgingAleLots = bBridgeLots;
                dec.AleLotsToBuy = bBridgeLots;
                dec.HopsLotsToBuy = bHopsLots;
                dec.WoodLotsToBuy = bWoodLots;
                dec.TargetBreweries = bTargetBrew;
                dec.TargetHopsFarms = existFarms;
                dec.NewBreweries = bTargetBrew - existBrew;
                dec.NewHopsFarms = 0;
                dec.UpfrontGold = bUpf;
                dec.FullCostGold = bCost;
            }
            else
            {
                dec.BridgingAleLots = cBridgeLots;
                dec.AleLotsToBuy = cBridgeLots;
                dec.HopsLotsToBuy = cHopsLots;
                dec.WoodLotsToBuy = cWoodLots;
                dec.TargetBreweries = cTargetBrew;
                dec.TargetHopsFarms = cTargetFarms;
                dec.NewBreweries = cTargetBrew - existBrew;
                dec.NewHopsFarms = cTargetFarms - existFarms;
                dec.UpfrontGold = cUpf;
                dec.FullCostGold = cCost;
            }

            return dec;
        }

        // -----------------------------------------------------------------------------------------
        // 4. ALL-9-CHAIN DEMAND-MATCHED LOT-5 MANUFACTURING, HYBRID TOP-UP, & DOUBLE RATIONS
        // -----------------------------------------------------------------------------------------

        public static ManufacturingChainSpec GetManufacturingChainSpec(ManufacturingChain chain)
        {
            ManufacturingChainSpec s = default(ManufacturingChainSpec);
            s.Chain = chain;
            switch (chain)
            {
                case ManufacturingChain.Bread:
                    s.FinishedGoodId = GoodIdBread;
                    s.RawGoodId = GoodIdRawWheat;
                    s.IntermediateGoodId = GoodIdFlour;
                    s.FinishedBuyLot5 = DefaultBreadBuyLot;       // 40g / 5
                    s.FinishedSellLot5 = DefaultBreadSellLot;     // 20g / 5
                    s.RawBuyLot5 = DefaultWheatBuyLot;            // 115g / 5 -> 40 Bread
                    s.RawSellLot5 = DefaultWheatSellLot;          // 40g / 5
                    s.IntermediateBuyLot5 = DefaultFlourBuyLot;   // 160g / 5 -> 40 Bread
                    s.IntermediateSellLot5 = DefaultFlourSellLot; // 50g / 5
                    s.OutputPerRawUnit = 8;
                    s.WorkshopWoodCost = BakeryWoodCost;          // 10w
                    s.WorkshopGoldCost = 0;
                    s.WorkshopWorkers = 1;
                    s.MillWoodCost = MillWoodCost;                // 20w
                    s.MillWorkers = MillWorkers;                  // 3
                    s.RawProducerWoodCost = WheatFarmWoodCost;    // 15w
                    s.RawProducerOasisTiles = WheatFarmOasisTiles;// 81
                    s.RawProducerWorkers = 1;
                    s.WorkshopOutputPerMonth = BakeryBreadPerMo;  // 2.5 Bread/mo
                    s.RawProducerOutputPerMonth = WheatFarmBreadPerMo / 8.0; // 0.9375 Wheat/mo = 7.5 Bread/mo
                    s.RawProducerRampMonths = 4.0;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = false;
                    s.BuyRawFeasible = true;
                    s.UsesGrainFearMultiplier = true;
                    return s;

                case ManufacturingChain.Crossbow:
                    s.FinishedGoodId = GoodIdCrossbows;
                    s.RawGoodId = GoodIdWood;
                    s.FinishedBuyLot5 = 290;
                    s.FinishedSellLot5 = 150;
                    s.RawBuyLot5 = DefaultWoodBuyLot;
                    s.RawSellLot5 = 10;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = FletcherWoodCost;        // 20w
                    s.WorkshopGoldCost = FletcherGoldCost;        // 100g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = WoodcutterWoodCost;   // 3w
                    s.RawProducerWorkers = 1;
                    s.WorkshopOutputPerMonth = 1.5;
                    s.RawProducerOutputPerMonth = DefaultWoodcutterWoodPerMo;
                    s.RawProducerRampMonths = 0.5;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = true;
                    s.BuyRawFeasible = true;
                    return s;

                case ManufacturingChain.Bow:
                    s.FinishedGoodId = GoodIdBows;
                    s.RawGoodId = GoodIdWood;
                    s.FinishedBuyLot5 = 155;
                    s.FinishedSellLot5 = 75;
                    s.RawBuyLot5 = DefaultWoodBuyLot;
                    s.RawSellLot5 = 10;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = FletcherWoodCost;        // 20w
                    s.WorkshopGoldCost = FletcherGoldCost;        // 100g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = WoodcutterWoodCost;   // 3w
                    s.RawProducerWorkers = 1;
                    s.WorkshopOutputPerMonth = 1.5;
                    s.RawProducerOutputPerMonth = DefaultWoodcutterWoodPerMo;
                    s.RawProducerRampMonths = 0.5;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = true;
                    s.BuyRawFeasible = true;
                    return s;

                case ManufacturingChain.Pike:
                    s.FinishedGoodId = GoodIdPikes;
                    s.RawGoodId = GoodIdWood;
                    s.FinishedBuyLot5 = 180;
                    s.FinishedSellLot5 = 90;
                    s.RawBuyLot5 = DefaultWoodBuyLot;
                    s.RawSellLot5 = 10;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = NativePoleturnerWoodCost;// 10w
                    s.WorkshopGoldCost = PoleturnerGoldCost;      // 100g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = WoodcutterWoodCost;   // 3w
                    s.RawProducerWorkers = 1;
                    s.WorkshopOutputPerMonth = 1.0;
                    s.RawProducerOutputPerMonth = DefaultWoodcutterWoodPerMo;
                    s.RawProducerRampMonths = 0.5;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = true;
                    s.BuyRawFeasible = true;
                    return s;

                case ManufacturingChain.Spear:
                    s.FinishedGoodId = GoodIdSpears;
                    s.RawGoodId = GoodIdWood;
                    s.FinishedBuyLot5 = 100;
                    s.FinishedSellLot5 = 50;
                    s.RawBuyLot5 = DefaultWoodBuyLot;
                    s.RawSellLot5 = 10;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = NativePoleturnerWoodCost;// 10w
                    s.WorkshopGoldCost = PoleturnerGoldCost;      // 100g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = WoodcutterWoodCost;   // 3w
                    s.RawProducerWorkers = 1;
                    s.WorkshopOutputPerMonth = 1.0;
                    s.RawProducerOutputPerMonth = DefaultWoodcutterWoodPerMo;
                    s.RawProducerRampMonths = 0.5;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = true;
                    s.BuyRawFeasible = true;
                    return s;

                case ManufacturingChain.MetalArmour:
                    s.FinishedGoodId = GoodIdMetalArmour;
                    s.RawGoodId = GoodIdIron;
                    s.FinishedBuyLot5 = 290;
                    s.FinishedSellLot5 = 150;
                    s.RawBuyLot5 = DefaultIronBuyLot;             // 225g / 5
                    s.RawSellLot5 = IronSellLotGold;              // 115g / 5
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = ArmourerWoodCost;        // 20w
                    s.WorkshopGoldCost = ArmourerGoldCost;        // 100g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = IronMineWoodCost;     // 20w
                    s.RawProducerWorkers = 2;
                    s.WorkshopOutputPerMonth = 1.0;
                    s.RawProducerOutputPerMonth = DefaultIronMineIronPerMo;
                    s.RawProducerRampMonths = 1.0;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = false;
                    s.BuyRawFeasible = true;
                    return s;

                case ManufacturingChain.Mace:
                    s.FinishedGoodId = GoodIdMaces;
                    s.RawGoodId = GoodIdIron;
                    s.FinishedBuyLot5 = 290;
                    s.FinishedSellLot5 = 150;
                    s.RawBuyLot5 = DefaultIronBuyLot;
                    s.RawSellLot5 = IronSellLotGold;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = BlacksmithWoodCost;      // 20w
                    s.WorkshopGoldCost = BlacksmithGoldCost;      // 200g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = IronMineWoodCost;     // 20w
                    s.RawProducerWorkers = 2;
                    s.WorkshopOutputPerMonth = 1.0;
                    s.RawProducerOutputPerMonth = DefaultIronMineIronPerMo;
                    s.RawProducerRampMonths = 1.0;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = false;
                    s.BuyRawFeasible = true;
                    return s;

                case ManufacturingChain.Sword:
                    s.FinishedGoodId = GoodIdSwords;
                    s.RawGoodId = GoodIdIron;
                    s.FinishedBuyLot5 = 290;
                    s.FinishedSellLot5 = 150;
                    s.RawBuyLot5 = DefaultIronBuyLot;
                    s.RawSellLot5 = IronSellLotGold;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = BlacksmithWoodCost;      // 20w
                    s.WorkshopGoldCost = BlacksmithGoldCost;      // 200g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = IronMineWoodCost;     // 20w
                    s.RawProducerWorkers = 2;
                    s.WorkshopOutputPerMonth = 1.0;
                    s.RawProducerOutputPerMonth = DefaultIronMineIronPerMo;
                    s.RawProducerRampMonths = 1.0;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = false;
                    s.BuyRawFeasible = true;
                    return s;

                default: // ManufacturingChain.Leather
                    s.Chain = ManufacturingChain.Leather;
                    s.FinishedGoodId = GoodIdLeatherArmour;
                    s.RawGoodId = 0; // Cow Hides cannot be bought at the Market!
                    s.FinishedBuyLot5 = LeatherBuyLotGold;        // 125g / 5
                    s.FinishedSellLot5 = 60;
                    s.RawBuyLot5 = 0;
                    s.RawSellLot5 = 0;
                    s.OutputPerRawUnit = 1;
                    s.WorkshopWoodCost = TannerWoodCost;          // 10w
                    s.WorkshopGoldCost = TannerGoldCost;          // 100g
                    s.WorkshopWorkers = 1;
                    s.RawProducerWoodCost = DairyFarmWoodCost;    // 10w
                    s.RawProducerOasisTiles = DairyFarmOasisTiles;// 100
                    s.RawProducerWorkers = 1;
                    s.WorkshopOutputPerMonth = DefaultTannerLeatherPerMo;
                    s.RawProducerOutputPerMonth = DefaultDairyLeatherPerMo;
                    s.RawProducerRampMonths = 2.0;
                    s.WorkshopLeadMonths = 0.5;
                    s.WorkshopUsesWoodAsRaw = false;
                    s.BuyRawFeasible = false; // BuyRaw strictly infeasible for Leather!
                    return s;
            }
        }

        private static double ResolveChainWorkshopRate(ManufacturingChainSpec spec, ManufacturingPolicyInput input, double fearMult)
        {
            if (input.WorkshopProdPerMo > 0.0)
                return input.WorkshopProdPerMo * fearMult;
            if (input.WalkDistanceTiles > 0)
            {
                if (spec.Chain == ManufacturingChain.Pike || spec.Chain == ManufacturingChain.Spear)
                    return ((double)TicksPerMonth / WeaponCycleTicks(WeaponWorkshopKind.Poleturner, input.WalkDistanceTiles)) * fearMult;
                if (spec.Chain == ManufacturingChain.MetalArmour)
                    return ((double)TicksPerMonth / WeaponCycleTicks(WeaponWorkshopKind.Armourer, input.WalkDistanceTiles)) * fearMult;
                if (spec.Chain == ManufacturingChain.Mace || spec.Chain == ManufacturingChain.Sword)
                    return ((double)TicksPerMonth / WeaponCycleTicks(WeaponWorkshopKind.Blacksmith, input.WalkDistanceTiles)) * fearMult;
            }
            return spec.WorkshopOutputPerMonth * fearMult;
        }

        public static ManufacturingModeDecision SelectManufacturingModeLot5(ManufacturingPolicyInput input)
        {
            ManufacturingChainSpec spec = GetManufacturingChainSpec(input.Chain);
            ManufacturingModeDecision dec = default(ManufacturingModeDecision);
            dec.Chain = spec.Chain;
            dec.BuyRawFeasible = spec.BuyRawFeasible;
            dec.CostLocalOnly = int.MaxValue;
            dec.CostBuyRaw = int.MaxValue;
            dec.CostBuyFlour = int.MaxValue;
            dec.CostHybrid = int.MaxValue;
            dec.CostBuyFinished = int.MaxValue;

            double h = input.HorizonMonths > 0.0 ? input.HorizonMonths : 0.0;
            int demandQ = input.DemandUnits > 0
                ? input.DemandUnits
                : CeilNonNegative((input.DemandPerMonth > 0.0 ? input.DemandPerMonth : 0.0) * h);
            dec.DemandUnits = demandQ;

            int stockFin = input.StockFinished > 0 ? input.StockFinished : 0;
            int netQ = demandQ > stockFin ? demandQ - stockFin : 0;
            int existWS = input.ExistingWorkshops > 0 ? input.ExistingWorkshops : 0;
            int existMills = input.ExistingMills > 0 ? input.ExistingMills : 0;
            int existProds = input.ExistingRawProducers > 0 ? input.ExistingRawProducers : 0;
            int maxProds = input.MaxRawProducers > existProds ? input.MaxRawProducers : existProds;
            int maxWS = input.MaxWorkshops > 0 ? input.MaxWorkshops : 24;
            if (maxWS < existWS) maxWS = existWS;

            if (netQ <= 0)
            {
                dec.Mode = ManufacturingMode.LocalOnly;
                dec.Feasible = true;
                dec.Affordable = true;
                dec.TargetWorkshops = existWS;
                dec.TargetMills = existMills;
                dec.TargetRawProducers = existProds;
                dec.CostLocalOnly = 0;
                dec.CostBuyFinished = 0;
                return dec;
            }

            int availWood = input.BuyingWood ? 0 : (input.AvailWood > 0 ? input.AvailWood : 0);
            int stockRaw = input.StockRaw > 0 ? input.StockRaw : 0;
            int stockInter = input.StockIntermediate > 0 ? input.StockIntermediate : 0;
            int freeHousing = input.FreeHousing > 0 ? input.FreeHousing : 0;
            int reserve = input.OperatingCashReserve > 0
                ? input.OperatingCashReserve
                : (input.EnforceCashReserve ? DefaultOperatingCashReserve : 0);
            bool enforceCash = input.EnforceCashReserve;

            int finBuyLot = input.FinishedBuyLot > 0 ? input.FinishedBuyLot : spec.FinishedBuyLot5;
            int rawBuyLot = input.RawBuyLot > 0 ? input.RawBuyLot : spec.RawBuyLot5;
            int interBuyLot = input.IntermediateBuyLot > 0 ? input.IntermediateBuyLot : spec.IntermediateBuyLot5;
            int woodBuyLot = input.WoodBuyLot > 0 ? input.WoodBuyLot : DefaultWoodBuyLot;
            int woodSellUnit = input.WoodSellUnit > 0 ? input.WoodSellUnit : DefaultWoodSellUnit;
            int rawSellUnit = input.RawSellUnit > 0
                ? input.RawSellUnit
                : (spec.RawSellLot5 > 0 ? spec.RawSellLot5 / 5 : 0);
            int interSellUnit = input.IntermediateSellUnit > 0
                ? input.IntermediateSellUnit
                : (spec.IntermediateSellLot5 > 0 ? spec.IntermediateSellLot5 / 5 : 0);

            double fearMult = FearYieldMultiplier(input.Fear, spec.UsesGrainFearMultiplier);
            double wsRate = ResolveChainWorkshopRate(spec, input, fearMult);
            double prodRate = (input.LocalRawProdPerProducerMo > 0.0
                ? input.LocalRawProdPerProducerMo
                : spec.RawProducerOutputPerMonth) * fearMult;
            double millRate = MillBreadPerMo * fearMult;

            double wsWindow = existWS > 0 ? h : Math.Max(0.0, h - spec.WorkshopLeadMonths);
            double rampedProdWindow = input.ExistingRawProducersRamped
                ? wsWindow
                : Math.Max(0.0, h - spec.RawProducerRampMonths);
            double newProdWindow = Math.Max(0.0, h - spec.RawProducerRampMonths);

            // --- Mode D: BuyFinished (always feasible in discrete lot-5) ---
            int bfLots = CeilLots5(netQ);
            int bfUpf = bfLots * finBuyLot;
            int finSellUnit = spec.FinishedSellLot5 > 0 ? spec.FinishedSellLot5 / 5 : 0;
            int bfExcess = bfLots * 5 > netQ ? bfLots * 5 - netQ : 0;
            int bfCost = bfUpf - bfExcess * finSellUnit;
            if (bfCost < 0) bfCost = 0;
            bool bfAff = !enforceCash || (input.AvailableGold - reserve >= bfUpf);
            dec.CostBuyFinished = bfCost;

            // --- Helper demand in raw units ---
            int outPerRaw = spec.OutputPerRawUnit > 0 ? spec.OutputPerRawUnit : 1;
            int rawUnitsForNetQ = (netQ + outPerRaw - 1) / outPerRaw;
            int minWSForNetQ = wsWindow > 1e-9 ? CeilNonNegative(netQ / (wsWindow * wsRate)) : int.MaxValue;
            int reqWSFull = minWSForNetQ == int.MaxValue ? int.MaxValue : (existWS > minWSForNetQ ? existWS : minWSForNetQ);
            if (reqWSFull < 1) reqWSFull = 1;

            int reqMillsFull = 0;
            if (spec.Chain == ManufacturingChain.Bread)
            {
                int minMills = wsWindow > 1e-9 ? CeilNonNegative(netQ / (wsWindow * millRate)) : int.MaxValue;
                int millsByBakeries = reqWSFull == int.MaxValue ? int.MaxValue : (reqWSFull + 7) / 8;
                reqMillsFull = existMills;
                if (minMills > reqMillsFull) reqMillsFull = minMills;
                if (millsByBakeries > reqMillsFull) reqMillsFull = millsByBakeries;
                if (reqMillsFull < 1) reqMillsFull = 1;
            }

            // --- Mode A: LocalOnly (0 raw bought, 0 intermediate bought, 0 finished bought) ---
            bool locFeas = false;
            int locCost = int.MaxValue, locUpf = 0, locWS = existWS, locMills = existMills, locProds = existProds, locWoodLots = 0;
            if (reqWSFull <= maxWS && wsWindow > 1e-9)
            {
                int prodCap = maxProds < 24 ? maxProds : 24;
                if (spec.Chain == ManufacturingChain.Leather)
                {
                    int minDairies = reqWSFull * MinDairiesPerTanner;
                    int startP = existProds > minDairies ? existProds : minDairies;
                    for (int d = startP; d <= prodCap; d++)
                    {
                        int newD = d - existProds;
                        int leatherProd = FloorNonNegative(rampedProdWindow * existProds * prodRate)
                            + FloorNonNegative(newProdWindow * newD * prodRate);
                        if (leatherProd < netQ) continue;

                        int newWS = reqWSFull - existWS;
                        int woodNeed = newD * spec.RawProducerWoodCost + newWS * spec.WorkshopWoodCost
                            + ComputeHousingWoodNeed(newD * spec.RawProducerWorkers + newWS * spec.WorkshopWorkers, freeHousing);
                        int wLots, wUpf, wFull;
                        ComputeLot5PoolCost(woodNeed, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                        int goldCapex = newWS * spec.WorkshopGoldCost;
                        int candFull = goldCapex + wFull;
                        if (!locFeas || candFull < locCost)
                        {
                            locFeas = true;
                            locWS = reqWSFull;
                            locMills = 0;
                            locProds = d;
                            locWoodLots = wLots;
                            locUpf = goldCapex + wUpf;
                            locCost = candFull;
                        }
                    }
                }
                else
                {
                    int totalRawReq = rawUnitsForNetQ;
                    for (int p = existProds; p <= prodCap; p++)
                    {
                        int newP = p - existProds;
                        int newWS = reqWSFull - existWS;

                        int prodRawOut = FloorNonNegative(rampedProdWindow * existProds * prodRate)
                            + FloorNonNegative(newProdWindow * newP * prodRate);

                        if (spec.WorkshopUsesWoodAsRaw)
                        {
                            int buildWood = newP * spec.RawProducerWoodCost + newWS * spec.WorkshopWoodCost
                                + ComputeHousingWoodNeed(newP * spec.RawProducerWorkers + newWS * spec.WorkshopWorkers, freeHousing);
                            // Single shared GoodWood pool: local woodcutters + existing wood must cover building + craft wood!
                            int totalWoodNeed = buildWood + totalRawReq;
                            int availLocalWood = availWood + prodRawOut;
                            if (availLocalWood < totalWoodNeed) continue;
                            int woodDepletedFromStock = totalWoodNeed > prodRawOut ? totalWoodNeed - prodRawOut : 0;
                            int goldCapex = newWS * spec.WorkshopGoldCost;
                            int candFull = goldCapex + woodDepletedFromStock * woodSellUnit;
                            if (!locFeas || candFull < locCost)
                            {
                                locFeas = true;
                                locWS = reqWSFull;
                                locMills = 0;
                                locProds = p;
                                locWoodLots = 0;
                                locUpf = goldCapex;
                                locCost = candFull;
                            }
                        }
                        else
                        {
                            int availInter = spec.Chain == ManufacturingChain.Bread ? stockInter : 0;
                            if (prodRawOut + stockRaw + availInter < totalRawReq) continue;
                            // Ascending marginal cost dispatch: local raw (0g) -> stock raw -> stock Flour (Bread).
                            int remAfterProd = totalRawReq > prodRawOut ? totalRawReq - prodRawOut : 0;
                            int usedStockRaw = remAfterProd < stockRaw ? remAfterProd : stockRaw;
                            int usedStockInter = remAfterProd > usedStockRaw ? remAfterProd - usedStockRaw : 0;
                            bool needsMill = spec.Chain == ManufacturingChain.Bread && (prodRawOut > 0 || usedStockRaw > 0);
                            int millsNeeded = needsMill ? reqMillsFull : existMills;
                            int newMills = millsNeeded > existMills ? millsNeeded - existMills : 0;
                            int buildWood = newP * spec.RawProducerWoodCost + newWS * spec.WorkshopWoodCost
                                + newMills * spec.MillWoodCost
                                + ComputeHousingWoodNeed(
                                    newP * spec.RawProducerWorkers + newWS * spec.WorkshopWorkers + newMills * spec.MillWorkers,
                                    freeHousing);
                            int wLots, wUpf, wFull;
                            ComputeLot5PoolCost(buildWood, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                            int goldCapex = newWS * spec.WorkshopGoldCost;
                            int candFull = goldCapex + wFull + usedStockRaw * rawSellUnit + usedStockInter * interSellUnit;
                            if (!locFeas || candFull < locCost)
                            {
                                locFeas = true;
                                locWS = reqWSFull;
                                locMills = millsNeeded;
                                locProds = p;
                                locWoodLots = wLots;
                                locUpf = goldCapex + wUpf;
                                locCost = candFull;
                            }
                            if (spec.Chain == ManufacturingChain.Bread && availInter >= totalRawReq && p == existProds)
                            {
                                // Also compare baking purely from existing Flour stock with 0 new Mills or Wheat Farms.
                                int noMillWood = newWS * spec.WorkshopWoodCost
                                    + ComputeHousingWoodNeed(newWS * spec.WorkshopWorkers, freeHousing);
                                int nmLots, nmUpf, nmFull;
                                ComputeLot5PoolCost(noMillWood, availWood, woodBuyLot, woodSellUnit, out nmLots, out nmUpf, out nmFull);
                                int candNoMill = goldCapex + nmFull + totalRawReq * interSellUnit;
                                if (!locFeas || candNoMill < locCost)
                                {
                                    locFeas = true;
                                    locWS = reqWSFull;
                                    locMills = existMills;
                                    locProds = existProds;
                                    locWoodLots = nmLots;
                                    locUpf = goldCapex + nmUpf;
                                    locCost = candNoMill;
                                }
                            }
                        }
                    }
                }
            }
            bool locAff = locFeas && (!enforceCash || (input.AvailableGold - reserve >= locUpf));
            dec.CostLocalOnly = locCost;

            // --- Mode B: BuyRawAndCraft (strictly infeasible for Leather!) ---
            bool buyRawFeas = false;
            int buyRawCost = int.MaxValue, buyRawUpf = 0, buyRawWS = existWS, buyRawMills = existMills;
            int buyRawLots = 0, buyRawWoodLots = 0;
            if (spec.BuyRawFeasible && reqWSFull <= maxWS && wsWindow > 1e-9)
            {
                int newWS = reqWSFull - existWS;
                int millsNeeded = spec.Chain == ManufacturingChain.Bread ? reqMillsFull : 0;
                int newMills = millsNeeded > existMills ? millsNeeded - existMills : 0;
                int buildWood = newWS * spec.WorkshopWoodCost + newMills * spec.MillWoodCost
                    + ComputeHousingWoodNeed(newWS * spec.WorkshopWorkers + newMills * spec.MillWorkers, freeHousing);
                int goldCapex = newWS * spec.WorkshopGoldCost;

                if (spec.WorkshopUsesWoodAsRaw)
                {
                    int totalWoodNeed = buildWood + rawUnitsForNetQ;
                    int wLots, wUpf, wFull;
                    ComputeLot5PoolCost(totalWoodNeed, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                    buyRawFeas = true;
                    buyRawWS = reqWSFull;
                    buyRawMills = 0;
                    buyRawLots = wLots;
                    buyRawWoodLots = wLots;
                    buyRawUpf = goldCapex + wUpf;
                    buyRawCost = goldCapex + wFull;
                }
                else
                {
                    int availInter = spec.Chain == ManufacturingChain.Bread ? stockInter : 0;
                    int usedStockRawFirst = stockRaw < rawUnitsForNetQ ? stockRaw : rawUnitsForNetQ;
                    int remAfterRaw = rawUnitsForNetQ - usedStockRawFirst;
                    int usedStockInter = availInter < remAfterRaw ? availInter : remAfterRaw;
                    int rawPoolNeed = rawUnitsForNetQ - usedStockInter;
                    int wLots, wUpf, wFull;
                    ComputeLot5PoolCost(buildWood, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                    int rLots, rUpf, rFull;
                    ComputeLot5PoolCost(rawPoolNeed, stockRaw, rawBuyLot, rawSellUnit, out rLots, out rUpf, out rFull);
                    buyRawFeas = true;
                    buyRawWS = reqWSFull;
                    buyRawMills = millsNeeded;
                    buyRawLots = rLots;
                    buyRawWoodLots = wLots;
                    buyRawUpf = goldCapex + wUpf + rUpf;
                    buyRawCost = goldCapex + wFull + rFull + usedStockInter * interSellUnit;
                }
            }
            bool buyRawAff = buyRawFeas && (!enforceCash || (input.AvailableGold - reserve >= buyRawUpf));
            dec.CostBuyRaw = buyRawCost;

            // --- Mode B2: BuyFlourAndBake (Bread-only arid intermediate: 160g/5 Flour -> 40 Bread, NO Mill!) ---
            bool buyFlourFeas = false;
            int buyFlourCost = int.MaxValue, buyFlourUpf = 0, buyFlourWS = existWS, buyFlourLots = 0, buyFlourWoodLots = 0;
            if (spec.Chain == ManufacturingChain.Bread && reqWSFull <= maxWS && wsWindow > 1e-9)
            {
                int newWS = reqWSFull - existWS;
                int buildWood = newWS * spec.WorkshopWoodCost + ComputeHousingWoodNeed(newWS * spec.WorkshopWorkers, freeHousing);
                int wLots, wUpf, wFull;
                ComputeLot5PoolCost(buildWood, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);

                int flourNeed = (netQ + outPerRaw - 1) / outPerRaw;
                int fLots, fUpf, fFull;
                ComputeLot5PoolCost(flourNeed, stockInter, interBuyLot, interSellUnit, out fLots, out fUpf, out fFull);

                buyFlourFeas = true;
                buyFlourWS = reqWSFull;
                buyFlourLots = fLots;
                buyFlourWoodLots = wLots;
                buyFlourUpf = wUpf + fUpf;
                buyFlourCost = wFull + fFull;
            }
            bool buyFlourAff = buyFlourFeas && (!enforceCash || (input.AvailableGold - reserve >= buyFlourUpf));
            dec.CostBuyFlour = buyFlourCost;

            // --- Mode C: Hybrid ---
            //   - Leather (BuyRaw infeasible): Hybrid = Local Dairy+Tanner + BuyFinished Leather lots!
            //   - Other 8 chains: Hybrid = Local raw producer(s) + buy deficit raw (or Flour) in lot-5 + craft!
            bool hybFeas = false;
            int hybCost = int.MaxValue, hybUpf = 0, hybWS = existWS, hybMills = existMills, hybProds = existProds;
            int hybRawLots = 0, hybInterLots = 0, hybFinLots = 0, hybWoodLots = 0;
            bool hybUsesBuyFinished = (spec.Chain == ManufacturingChain.Leather);

            if (spec.Chain == ManufacturingChain.Leather)
            {
                // Leather Hybrid = Local Dairy Farms (>=2 per Tanner) + Tanner(s) + BuyFinished Leather deficit!
                if (maxProds >= MinDairiesPerTanner && wsWindow > 1e-9)
                {
                    int maxTanners = maxProds / MinDairiesPerTanner;
                    if (maxTanners > maxWS) maxTanners = maxWS;
                    if (maxTanners > MaxLeatherTanners) maxTanners = MaxLeatherTanners;
                    int startT = existWS > 1 ? existWS : 1;
                    for (int t = startT; t <= maxTanners; t++)
                    {
                        int minD = t * MinDairiesPerTanner;
                        int maxD = t * RecommendedDairiesPerTanner;
                        if (maxD > maxProds) maxD = maxProds;
                        int startD = existProds > minD ? existProds : minD;
                        for (int d = startD; d <= maxD; d++)
                        {
                            int newD = d - existProds;
                            int newT = t - existWS;
                            int rawCap = FloorNonNegative(rampedProdWindow * existProds * prodRate)
                                + FloorNonNegative(newProdWindow * newD * prodRate);
                            int wsCap = FloorNonNegative(wsWindow * t * wsRate);
                            int localOut = rawCap < wsCap ? rawCap : wsCap;
                            if (localOut <= 0 || localOut >= netQ) continue; // Genuine Hybrid needs both local > 0 and deficit > 0

                            int defFin = netQ - localOut;
                            int finLots = CeilLots5(defFin);
                            int finUpf = finLots * finBuyLot;
                            int finExcess = finLots * 5 > defFin ? finLots * 5 - defFin : 0;
                            int finFull = finUpf - finExcess * finSellUnit;
                            if (finFull < 0) finFull = 0;

                            int woodNeed = newD * spec.RawProducerWoodCost + newT * spec.WorkshopWoodCost
                                + ComputeHousingWoodNeed(newD * spec.RawProducerWorkers + newT * spec.WorkshopWorkers, freeHousing);
                            int wLots, wUpf, wFull;
                            ComputeLot5PoolCost(woodNeed, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                            int goldCapex = newT * spec.WorkshopGoldCost;

                            int candUpf = goldCapex + wUpf + finUpf;
                            int candFull = goldCapex + wFull + finFull;
                            if (!hybFeas || candFull < hybCost)
                            {
                                hybFeas = true;
                                hybCost = candFull;
                                hybUpf = candUpf;
                                hybWS = t;
                                hybMills = 0;
                                hybProds = d;
                                hybFinLots = finLots;
                                hybWoodLots = wLots;
                            }
                        }
                    }
                }
            }
            else if (maxProds >= 1 && reqWSFull <= maxWS && wsWindow > 1e-9)
            {
                int startP = existProds > 1 ? existProds : 1;
                int prodCap = maxProds < 16 ? maxProds : 16;
                int newWS = reqWSFull - existWS;
                int millsNeeded = spec.Chain == ManufacturingChain.Bread ? reqMillsFull : 0;
                int newMills = millsNeeded > existMills ? millsNeeded - existMills : 0;
                int goldCapex = newWS * spec.WorkshopGoldCost;

                for (int p = startP; p <= prodCap; p++)
                {
                    int newP = p - existProds;
                    int prodRawOut = FloorNonNegative(rampedProdWindow * existProds * prodRate)
                        + FloorNonNegative(newProdWindow * newP * prodRate);
                    if (prodRawOut <= 0) continue;

                    int buildWood = newP * spec.RawProducerWoodCost + newWS * spec.WorkshopWoodCost
                        + newMills * spec.MillWoodCost
                        + ComputeHousingWoodNeed(
                            newP * spec.RawProducerWorkers + newWS * spec.WorkshopWorkers + newMills * spec.MillWorkers,
                            freeHousing);

                    if (spec.WorkshopUsesWoodAsRaw)
                    {
                        int totalWoodNeed = buildWood + rawUnitsForNetQ;
                        int shortAfterLocal = totalWoodNeed - prodRawOut;
                        if (shortAfterLocal <= availWood) continue; // Fully covered locally -> Mode A
                        int wLots, wUpf, wFull;
                        ComputeLot5PoolCost(shortAfterLocal, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                        if (wLots <= 0) continue;
                        int candUpf = goldCapex + wUpf;
                        int candFull = goldCapex + wFull;
                        if (!hybFeas || candFull < hybCost)
                        {
                            hybFeas = true;
                            hybCost = candFull;
                            hybUpf = candUpf;
                            hybWS = reqWSFull;
                            hybMills = 0;
                            hybProds = p;
                            hybRawLots = wLots;
                            hybWoodLots = wLots;
                        }
                    }
                    else
                    {
                        int availInter = spec.Chain == ManufacturingChain.Bread ? stockInter : 0;
                        int remAfterProd = rawUnitsForNetQ > prodRawOut ? rawUnitsForNetQ - prodRawOut : 0;
                        if (remAfterProd <= stockRaw + availInter) continue; // Fully covered locally -> Mode A

                        int usedStockRawFirst = stockRaw < remAfterProd ? stockRaw : remAfterProd;
                        int remAfterRaw = remAfterProd - usedStockRawFirst;
                        int usedStockInter = availInter < remAfterRaw ? availInter : remAfterRaw;
                        int deficitPoolNeed = remAfterProd - usedStockInter;

                        int wLots, wUpf, wFull;
                        ComputeLot5PoolCost(buildWood, availWood, woodBuyLot, woodSellUnit, out wLots, out wUpf, out wFull);
                        int rLots, rUpf, rFull;
                        ComputeLot5PoolCost(deficitPoolNeed, stockRaw, rawBuyLot, rawSellUnit, out rLots, out rUpf, out rFull);
                        if (rLots <= 0) continue;

                        int candUpf = goldCapex + wUpf + rUpf;
                        int candFull = goldCapex + wFull + rFull + usedStockInter * interSellUnit;
                        if (!hybFeas || candFull < hybCost)
                        {
                            hybFeas = true;
                            hybCost = candFull;
                            hybUpf = candUpf;
                            hybWS = reqWSFull;
                            hybMills = millsNeeded;
                            hybProds = p;
                            hybRawLots = rLots;
                            hybInterLots = 0;
                            hybWoodLots = wLots;
                        }
                    }
                }
            }
            bool hybAff = hybFeas && (!enforceCash || (input.AvailableGold - reserve >= hybUpf));
            dec.CostHybrid = hybCost;
            dec.HybridUsesBuyFinished = hybUsesBuyFinished;

            // --- Select minimum cost with tie-break: LocalOnly > BuyFinished > BuyRawAndCraft > BuyFlourAndBake > Hybrid ---
            bool anyAff = locAff || bfAff || buyRawAff || buyFlourAff || hybAff;
            ManufacturingMode bestMode = ManufacturingMode.BuyFinished;
            int bestCost = int.MaxValue;
            bool picked = false;

            if (locFeas && (!anyAff || locAff) && locCost < bestCost)
            {
                bestMode = ManufacturingMode.LocalOnly;
                bestCost = locCost;
                picked = true;
            }
            if ((!anyAff || bfAff) && bfCost < bestCost)
            {
                bestMode = ManufacturingMode.BuyFinished;
                bestCost = bfCost;
                picked = true;
            }
            if (buyRawFeas && (!anyAff || buyRawAff) && buyRawCost < bestCost)
            {
                bestMode = ManufacturingMode.BuyRawAndCraft;
                bestCost = buyRawCost;
                picked = true;
            }
            if (buyFlourFeas && (!anyAff || buyFlourAff) && buyFlourCost < bestCost)
            {
                bestMode = ManufacturingMode.BuyFlourAndBake;
                bestCost = buyFlourCost;
                picked = true;
            }
            if (hybFeas && (!anyAff || hybAff) && hybCost < bestCost)
            {
                bestMode = ManufacturingMode.Hybrid;
                bestCost = hybCost;
                picked = true;
            }

            dec.Mode = bestMode;
            dec.Feasible = picked;
            dec.Affordable = anyAff;

            if (bestMode == ManufacturingMode.LocalOnly)
            {
                dec.TargetWorkshops = locWS;
                dec.TargetMills = locMills;
                dec.TargetRawProducers = locProds;
                dec.WoodLotsToBuy = locWoodLots;
                dec.UpfrontGold = locUpf;
                dec.FullCostGold = locCost;
            }
            else if (bestMode == ManufacturingMode.BuyFinished)
            {
                dec.TargetWorkshops = existWS;
                dec.TargetMills = existMills;
                dec.TargetRawProducers = existProds;
                dec.FinishedLotsToBuy = bfLots;
                dec.UpfrontGold = bfUpf;
                dec.FullCostGold = bfCost;
            }
            else if (bestMode == ManufacturingMode.BuyRawAndCraft)
            {
                dec.TargetWorkshops = buyRawWS;
                dec.TargetMills = buyRawMills;
                dec.TargetRawProducers = existProds;
                dec.RawLotsToBuy = buyRawLots;
                dec.WoodLotsToBuy = buyRawWoodLots;
                dec.UpfrontGold = buyRawUpf;
                dec.FullCostGold = buyRawCost;
            }
            else if (bestMode == ManufacturingMode.BuyFlourAndBake)
            {
                dec.TargetWorkshops = buyFlourWS;
                dec.TargetMills = existMills;
                dec.TargetRawProducers = existProds;
                dec.IntermediateLotsToBuy = buyFlourLots;
                dec.WoodLotsToBuy = buyFlourWoodLots;
                dec.UpfrontGold = buyFlourUpf;
                dec.FullCostGold = buyFlourCost;
            }
            else
            {
                dec.TargetWorkshops = hybWS;
                dec.TargetMills = hybMills;
                dec.TargetRawProducers = hybProds;
                dec.RawLotsToBuy = hybRawLots;
                dec.IntermediateLotsToBuy = hybInterLots;
                dec.FinishedLotsToBuy = hybFinLots;
                dec.WoodLotsToBuy = hybWoodLots;
                dec.UpfrontGold = hybUpf;
                dec.FullCostGold = hybCost;
            }

            return dec;
        }

        // Hybrid deficit lot-5 top-up trigger: stock < ceil(activeWS * inCyc + def * 0.75),
        // strictly guarded by OperatingCashReserve.
        public static HybridTopUpDecision ComputeHybridDeficitTopUpLot5(
            int currentStock,
            int activeWorkshops,
            double inputPerCycle,
            double deficitPerMonth,
            int lotBuyCost,
            int availableGold,
            int operatingCashReserve = DefaultOperatingCashReserve)
        {
            HybridTopUpDecision dec = default(HybridTopUpDecision);
            int stock = currentStock > 0 ? currentStock : 0;
            int ws = activeWorkshops > 0 ? activeWorkshops : 0;
            double inCyc = inputPerCycle > 0.0 ? inputPerCycle : 0.0;
            double def = deficitPerMonth > 0.0 ? deficitPerMonth : 0.0;
            int lotCost = lotBuyCost > 0 ? lotBuyCost : 0;
            int reserve = operatingCashReserve > 0 ? operatingCashReserve : 0;

            int trigger = CeilNonNegative(ws * inCyc + def * HybridTopUpDeficitMonths);
            dec.TriggerThreshold = trigger;
            dec.LotCostGold = lotCost;
            dec.PostBuyGold = availableGold;

            if (def <= 1e-9 || stock >= trigger)
                return dec;

            int shortfall = trigger - stock;
            int neededLots = CeilLots5(shortfall);
            dec.BelowTrigger = true;
            dec.ShortfallUnits = shortfall;
            dec.NeededLots = neededLots;

            if (lotCost <= 0)
                return dec;

            int spendable = availableGold - reserve;
            int affordableLots = spendable >= lotCost ? (spendable / lotCost) : 0;
            if (affordableLots <= 0)
            {
                dec.BlockedByCashReserve = true;
                return dec;
            }

            int lots = neededLots < affordableLots ? neededLots : affordableLots;
            dec.ShouldBuy = lots > 0;
            dec.LotsToBuy = lots;
            dec.TotalCostGold = lots * lotCost;
            dec.PostBuyGold = availableGold - dec.TotalCostGold;
            return dec;
        }

        // Discrete lot-5 / lot-40 Double Rations evaluator over horizon [0, H].
        // baseNonTaxPop25 is total non-tax, non-ration popularity * 25 (already including Inn/Variety/Religion/Fear).
        // fear scales Bakery/Mill throughput for Wheat/Flour-backed Bread capacity.
        public static DoubleRationsDecision EvaluateDoubleRations(
            int population,
            int popularity,
            int baseNonTaxPop25,
            int totalFood,
            int availableGold,
            int currentRation,
            double localFoodProdMo,
            double horizonMonths,
            bool warOrThreat,
            int legacyFloor,
            bool hasMill = false,
            bool hasBakery = false,
            int activeBakeries = 0,
            int activeMills = 0,
            int allyFoodReq = 0,
            int copperFloor = 0,
            int operatingCashReserve = DefaultOperatingCashReserve,
            int breadBuyLot = DefaultBreadBuyLot,
            int breadSellLot = DefaultBreadSellLot,
            int flourBuyLot = DefaultFlourBuyLot,
            int wheatBuyLot = DefaultWheatBuyLot,
            FearPosture fear = FearPosture.Neutral)
        {
            DoubleRationsDecision best = default(DoubleRationsDecision);
            best.BestRation = 2;
            best.FoodSourceMode = ManufacturingMode.LocalOnly;
            best.NetCashNormal = double.NegativeInfinity;
            best.NetCashExtra = double.NegativeInfinity;
            best.NetCashDouble = double.NegativeInfinity;
            best.BestNetCash = double.NegativeInfinity;

            int p = population > 0 ? population : 0;
            if (p <= 0) return best;

            double h = horizonMonths > 0.0 ? horizonMonths : 1.0;
            int curRat = currentRation < 0 ? 0 : (currentRation > 4 ? 4 : currentRation);
            int allyReq = allyFoodReq > 0 ? allyFoodReq : 0;
            int reserve = operatingCashReserve > 0 ? operatingCashReserve : 0;
            int bBuy = breadBuyLot > 0 ? breadBuyLot : DefaultBreadBuyLot;
            int bSell = breadSellLot > 0 ? breadSellLot : DefaultBreadSellLot;
            int fBuy = flourBuyLot > 0 ? flourBuyLot : DefaultFlourBuyLot;
            int wBuy = wheatBuyLot > 0 ? wheatBuyLot : DefaultWheatBuyLot;

            double grainMult = FearYieldMultiplier(fear, true);
            int effBakeries = activeBakeries > 0 ? activeBakeries : (hasBakery ? 1 : 0);
            int effMills = activeMills > 0 ? activeMills : (hasMill ? 1 : 0);
            int bakeryCapH = hasBakery && effBakeries > 0
                ? FloorNonNegative(effBakeries * BakeryBreadPerMo * grainMult * h)
                : 0;
            int millCapH = hasMill && effMills > 0
                ? FloorNonNegative(effMills * MillBreadPerMo * grainMult * h)
                : 0;

            int localFoodH = FloorNonNegative((localFoodProdMo > 0.0 ? localFoodProdMo : 0.0) * h);
            bool hasBest = false;

            for (int rat = 2; rat <= 4; rat++)
            {
                int resFlr = ComputeReserveFloor(p, rat, warOrThreat, legacyFloor);
                int sellFlr = ComputeSellFloor(p, rat, warOrThreat, legacyFloor, copperFloor);

                int effRat25 = totalFood > 0 ? 25 * RationHappiness[rat] : 25 * RationHappiness[0];
                int tax;
                bool targetMet;
                int fc25;
                SolveTaxForNonTaxHappiness(p, popularity, baseNonTaxPop25 + effRat25, availableGold, out tax, out targetMet, out fc25);

                double taxCash = TaxGoldPerMonth(p, tax) * h;
                int foodNeedH = CeilNonNegative(FoodPerMonth(p, rat) * h);
                int foodDeltaH = localFoodH - foodNeedH;

                ManufacturingMode srcMode = ManufacturingMode.LocalOnly;
                int buyLots = 0;
                int sellLots = 0;
                double tradeCash = 0.0;
                int buyCost = 0;

                if (foodDeltaH < 0)
                {
                    int deficit = -foodDeltaH;
                    // Evaluate discrete Bread (lot-5), Flour (lot-5 -> 40 Bread), and Raw Wheat (lot-5 -> 40 Bread).
                    int breadLots = CeilLots5(deficit);
                    int bestBuy = breadLots * bBuy;
                    srcMode = ManufacturingMode.BuyFinished;
                    buyLots = breadLots;

                    if (hasBakery && bakeryCapH >= deficit)
                    {
                        int flourLots = (deficit + BreadPerRawLot5 - 1) / BreadPerRawLot5;
                        int flourCost = flourLots * fBuy;
                        if (flourCost < bestBuy)
                        {
                            bestBuy = flourCost;
                            srcMode = ManufacturingMode.BuyFlourAndBake;
                            buyLots = flourLots;
                        }
                    }

                    if (hasMill && hasBakery && bakeryCapH >= deficit && millCapH >= deficit)
                    {
                        int wheatLots = (deficit + BreadPerRawLot5 - 1) / BreadPerRawLot5;
                        int wheatCost = wheatLots * wBuy;
                        if (wheatCost < bestBuy)
                        {
                            bestBuy = wheatCost;
                            srcMode = ManufacturingMode.BuyRawAndCraft;
                            buyLots = wheatLots;
                        }
                    }

                    buyCost = bestBuy;
                    tradeCash = -bestBuy;
                }
                else if (foodDeltaH >= 5)
                {
                    sellLots = foodDeltaH / 5;
                    tradeCash = sellLots * bSell;
                    srcMode = ManufacturingMode.LocalOnly;
                }

                double netCash = taxCash + tradeCash;
                if (rat == 2) best.NetCashNormal = netCash;
                else if (rat == 3) best.NetCashExtra = netCash;
                else best.NetCashDouble = netCash;

                // Enforce granary reserve, upgrade hysteresis, and operating cash reserve on Extra/Double upgrades.
                if (rat > 2)
                {
                    if (totalFood <= 0) continue;
                    int hyst = rat > curRat ? UpgradeHysteresis(p, rat) : 0;
                    if (totalFood < resFlr + allyReq + hyst) continue;
                    if (buyCost > 0 && availableGold - reserve < buyCost) continue;
                }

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
                    else if (netCash > best.BestNetCash + 1e-6) better = true;
                }
                else
                {
                    if (netCash > best.BestNetCash + 1e-6)
                    {
                        better = true;
                    }
                    else if (Math.Abs(netCash - best.BestNetCash) <= 1e-6)
                    {
                        bool candIsCur = rat == curRat;
                        bool bestIsCur = best.BestRation == curRat;
                        if (candIsCur && !bestIsCur) better = true;
                        else if (candIsCur == bestIsCur && rat < best.BestRation) better = true;
                    }
                }

                if (better)
                {
                    hasBest = true;
                    best.BestRation = rat;
                    best.UseDoubleRations = rat == 4;
                    best.TaxRate = tax;
                    best.TargetMet = targetMet;
                    best.Fc25 = fc25;
                    best.FoodSourceMode = srcMode;
                    best.ReserveFloor = resFlr;
                    best.SellFloor = sellFlr;
                    best.FoodLotsToBuy = buyLots;
                    best.FoodLotsToSell = sellLots;
                    best.BestNetCash = netCash;
                }
            }

            return best;
        }
    }
}
