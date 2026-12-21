using System;
using System.Security.Cryptography;
using Crusader.Game;

public enum FrontierRecruitAction
{
    Hold = 0,
    Crossbowman = 1,
    Archer = 2,
    Bow = 3,
    Sling = 4,
    Horse = 5,
    Sword = 6,
    CamelLancer = 7,
    BedouinSkirmisher = 8,
    Sapper = 9,
    BedouinDemolisher = 10,
    Assassin = 11
}

public enum FrontierRecruitFocus
{
    Balanced = 0,
    Economy = 1,
    Fortify = 2,
    Army = 3,
    Siege = 4,
    Mobile = 5,
    Ranged = 6,
    Heavy = 7
}

public struct FrontierRecruitFeatures
{
    // Economy (0..3)
    public double FundsLevel;
    public double FoodSecurity;
    public double StockedRanged;
    public double TreasuryTight;

    // Roster composition (4..8)
    public double GuardDeficit;
    public double ArmySize;
    public double RangedShare;
    public double MeleeShare;
    public double MobileShare;

    // Enemy & threat pressure (9..12)
    public double HomeThreat;
    public double EnemyHeavyShare;
    public double EnemyRangedShare;
    public double EnemyFortPressure;

    // Strategic context (13..15)
    public double PostureAggression;
    public double SiegeOpportunity;
    public double MatchTempo;

    // Widened seam urgency deficits (16..17)
    public double TowerGarrisonDeficit;
    public double HeavyScreenDeficit;
}

public static partial class FrontierRecruitPolicy
{
    public const int ActionCount = 12;
    public const int FeatureCount = 18;
    public const int CurvesPerAction = 3;
    public const int GlobalWeightOffset = ActionCount + ActionCount * CurvesPerAction; // 48
    public const int GlobalWeightCount = 8;
    public const int LegacyWeightCount = 52;
    public const int WeightCount = GlobalWeightOffset + GlobalWeightCount; // 56

    public const int WeightSpecialtyScaleIndex = 48;
    public const int WeightFocusScaleIndex = 49;
    public const int WeightCostScaleIndex = 50;
    public const int WeightThreatScaleIndex = 51;
    public const int WeightReserveScaleIndex = 52;
    public const int WeightSiegeReserveBiasIndex = 53;
    public const int WeightTowerGarrisonUrgencyIndex = 54;
    public const int WeightMeleeScreenUrgencyIndex = 55;

    private const int HorseCapCavalry = 40;
    private const int HorseCapOther = 18;
    private const int SapperCap = 42;
    private const int DemolisherCap = 12;
    private const int AssassinCap = 12;

    // Hand-tuned initial utility prior (matches tune_recruit_policy.py default_weights()).
    private static readonly float[] defaultWeights = new float[WeightCount]
    {
        // [0..11] Action biases
        0.05f, // 0: Hold
        0.55f, // 1: Crossbowman
        0.35f, // 2: Archer
        0.30f, // 3: Bow
        0.05f, // 4: Sling
        0.25f, // 5: Horse
        0.30f, // 6: Sword
        0.28f, // 7: CamelLancer
        0.22f, // 8: BedouinSkirmisher
        0.10f, // 9: Sapper
        0.08f, // 10: BedouinDemolisher
        0.15f, // 11: Assassin

        // [12..47] Per-action curved consideration weights (3 per action)
        0.55f, 0.70f, 0.35f, // 0: Hold
        0.70f, 0.55f, 0.45f, // 1: Crossbowman
        0.55f, 0.45f, 0.50f, // 2: Archer
        0.45f, 0.50f, 0.55f, // 3: Bow
        0.50f, 0.45f, 0.30f, // 4: Sling
        0.50f, 0.55f, 0.55f, // 5: Horse
        0.45f, 0.65f, 0.55f, // 6: Sword
        0.50f, 0.55f, 0.45f, // 7: CamelLancer
        0.45f, 0.55f, 0.40f, // 8: BedouinSkirmisher
        0.65f, 0.60f, 0.45f, // 9: Sapper
        0.65f, 0.45f, 0.55f, // 10: BedouinDemolisher
        0.75f, 0.55f, 0.35f, // 11: Assassin

        // [48..55] Global affinity, tactical context, reserve modulation & urgency weights
        1.00f, // 48: SpecialtyAffinityScale
        1.00f, // 49: FocusAffinityScale
        0.40f, // 50: CostEfficiencyScale
        0.65f, // 51: ThreatDefenseScale
        0.00f, // 52: ReserveScale (0.0 => 1.0x neutral)
        0.00f, // 53: SiegeReserveBias (0.0 => 1.0x neutral)
        0.40f, // 54: TowerGarrisonUrgency
        0.35f  // 55: MeleeScreenUrgency
    };

    private static readonly double[] nominalCostEfficiency = new double[ActionCount]
    {
        1.00, // Hold (0g)
        0.80, // Crossbowman (20g)
        0.88, // Archer (12g)
        0.25, // Bow (75g)
        0.88, // Sling (12g)
        0.20, // Horse (80g)
        0.20, // Sword (80g)
        0.60, // CamelLancer (40g)
        0.75, // BedouinSkirmisher (25g)
        0.50, // Sapper (50g)
        0.20, // BedouinDemolisher (80g)
        0.40  // Assassin (60g)
    };

    private static readonly double[] defenseRoleTag = new double[ActionCount]
    {
        -1.0, // Hold
         1.0, // Crossbowman
         1.0, // Archer
         1.0, // Bow
         0.5, // Sling
         0.1, // Horse
         1.0, // Sword
         0.5, // CamelLancer
         0.5, // BedouinSkirmisher
        -1.0, // Sapper
        -1.0, // BedouinDemolisher
        -1.0  // Assassin
    };

    private static readonly double[] towerGarrisonRoleTag = new double[ActionCount]
    {
        0.0, // Hold
        1.0, // Crossbowman
        1.0, // Archer
        1.0, // Bow
        0.0, // Sling
        0.0, // Horse
        0.0, // Sword
        0.0, // CamelLancer
        0.0, // BedouinSkirmisher
        0.0, // Sapper
        0.0, // BedouinDemolisher
        0.0  // Assassin
    };

    private static readonly double[] meleeScreenRoleTag = new double[ActionCount]
    {
        0.0, // Hold
        0.0, // Crossbowman
        0.0, // Archer
        0.0, // Bow
        0.0, // Sling
        0.0, // Horse
        1.0, // Sword
        1.0, // CamelLancer
        1.0, // BedouinSkirmisher
        0.0, // Sapper
        0.0, // BedouinDemolisher
        1.0  // Assassin
    };

    public static float[] CloneDefaultWeights()
    {
        float[] copy = new float[WeightCount];
        Array.Copy(defaultWeights, copy, WeightCount);
        return copy;
    }

    public static float[] ValidateAndClone(float[] weights)
    {
        if (weights == null)
            throw new ArgumentNullException("weights");
        if (weights.Length != WeightCount && weights.Length != LegacyWeightCount)
            throw new ArgumentException("Expected " + WeightCount + " (or legacy " + LegacyWeightCount + ") policy weights, got " + weights.Length + ".");
        float[] copy = new float[WeightCount];
        for (int i = 0; i < weights.Length; i++) {
            float v = weights[i];
            if (float.IsNaN(v) || float.IsInfinity(v))
                throw new ArgumentException("Policy weight at index " + i + " must be finite.");
            copy[i] = v == 0.0f ? 0.0f : v;
        }
        // Legacy 52-float vectors leave [52..55] padded with neutral 0.0f.
        return copy;
    }

    public static string ComputeWeightsSha256(float[] weights)
    {
        float[] validated = ValidateAndClone(weights);
        byte[] raw = new byte[WeightCount * 4];
        for (int i = 0; i < WeightCount; i++) {
            byte[] b = BitConverter.GetBytes(validated[i]);
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            int offset = i * 4;
            raw[offset] = b[0];
            raw[offset + 1] = b[1];
            raw[offset + 2] = b[2];
            raw[offset + 3] = b[3];
        }
        using (SHA256 sha = SHA256.Create()) {
            byte[] hash = sha.ComputeHash(raw);
            char[] hex = new char[hash.Length * 2];
            const string digits = "0123456789abcdef";
            for (int i = 0; i < hash.Length; i++) {
                int v = hash[i];
                hex[i * 2] = digits[v >> 4];
                hex[i * 2 + 1] = digits[v & 0x0F];
            }
            return new string(hex);
        }
    }

    public static FrontierRecruitFocus ParseFocus(string focus)
    {
        if (focus == null) return FrontierRecruitFocus.Balanced;
        switch (focus) {
            case "economy": return FrontierRecruitFocus.Economy;
            case "fortify": return FrontierRecruitFocus.Fortify;
            case "army": return FrontierRecruitFocus.Army;
            case "siege": return FrontierRecruitFocus.Siege;
            case "mobile": return FrontierRecruitFocus.Mobile;
            case "ranged": return FrontierRecruitFocus.Ranged;
            case "heavy": return FrontierRecruitFocus.Heavy;
            default: return FrontierRecruitFocus.Balanced;
        }
    }

    public static int ActionToChimpType(FrontierRecruitAction action)
    {
        switch (action) {
            case FrontierRecruitAction.Crossbowman: return (int)Enums.eChimps.CHIMP_TYPE_XBOWMAN;
            case FrontierRecruitAction.Archer: return (int)Enums.eChimps.CHIMP_TYPE_ARCHER;
            case FrontierRecruitAction.Bow: return (int)Enums.eChimps.CHIMP_TYPE_ARAB_BOW;
            case FrontierRecruitAction.Sling: return (int)Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER;
            case FrontierRecruitAction.Horse: return (int)Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN;
            case FrontierRecruitAction.Sword: return (int)Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN;
            case FrontierRecruitAction.CamelLancer: return (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER;
            case FrontierRecruitAction.BedouinSkirmisher: return (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER;
            case FrontierRecruitAction.Sapper: return (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER;
            case FrontierRecruitAction.BedouinDemolisher: return (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER;
            case FrontierRecruitAction.Assassin: return (int)Enums.eChimps.CHIMP_TYPE_ARAB_ASSASIN;
            default: return 0;
        }
    }

    public static double Clamp(double x, double min, double max)
    {
        if (x <= min) return min;
        if (x >= max) return max;
        return x;
    }

    public static double Clamp01(double x)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;
        return x;
    }

    public static double ComputeReserveScale(float[] weights)
    {
        if (weights == null) return 1.0;
        if (weights.Length != WeightCount)
            throw new ArgumentException("weights");
        return Clamp(1.0 + 0.5 * Math.Tanh((double)weights[WeightReserveScaleIndex]), 0.35, 1.40);
    }

    public static double ComputeSiegeReserveBias(float[] weights)
    {
        if (weights == null) return 1.0;
        if (weights.Length != WeightCount)
            throw new ArgumentException("weights");
        return Clamp(1.0 + 0.5 * Math.Tanh((double)weights[WeightSiegeReserveBiasIndex]), 0.0, 1.25);
    }

    public static int ModulateReserve(int baseReserve, bool needSiegeReserve, int food, float[] weights)
    {
        int siegeAdd = needSiegeReserve ? 240 : 0;
        if (weights == null)
            return baseReserve + siegeAdd;
        double reserveScale = ComputeReserveScale(weights);
        double siegeBias = ComputeSiegeReserveBias(weights);
        int modulated = (int)Math.Round(baseReserve * reserveScale)
            + (needSiegeReserve ? (int)Math.Round(240.0 * siegeBias) : 0);
        int floor = food < 20 ? 150 : 35;
        return modulated < floor ? floor : modulated;
    }

    public static double Smoothstep(double t)
    {
        t = Clamp01(t);
        return t * t * (3.0 - 2.0 * t);
    }

    public static double Quadratic(double t)
    {
        t = Clamp01(t);
        return t * t;
    }

    public static double InverseQuadratic(double t)
    {
        t = Clamp01(t);
        double u = 1.0 - t;
        return 1.0 - u * u;
    }

    public static double Compensate2(double a, double b)
    {
        double p = Clamp01(a) * Clamp01(b);
        return Clamp01(p + (1.0 - p) * 0.5 * p);
    }

    public static void ExtractFeatures(
        int funds,
        int food,
        int stockedCrossbowPairs,
        int stockedBows,
        int fighters,
        int guard,
        int shooters,
        int melee,
        int horses,
        int camelLancers,
        int activeHomeThreat,
        int enemyCount,
        int heavyEnemies,
        int rangedEnemies,
        int enemySiegeEngines,
        int enemyForts,
        double postureAggression,
        FrontierRecruitFocus focus,
        bool assassinOpening,
        bool peaceActive,
        int tick,
        out FrontierRecruitFeatures features)
    {
        ExtractFeatures(
            funds, food, stockedCrossbowPairs, stockedBows,
            fighters, guard, shooters, melee, horses, camelLancers,
            activeHomeThreat, enemyCount, heavyEnemies, rangedEnemies,
            enemySiegeEngines, enemyForts, postureAggression,
            focus, assassinOpening, peaceActive, tick, 0, out features);
    }

    public static void ExtractFeatures(
        int funds,
        int food,
        int stockedCrossbowPairs,
        int stockedBows,
        int fighters,
        int guard,
        int shooters,
        int melee,
        int horses,
        int camelLancers,
        int activeHomeThreat,
        int enemyCount,
        int heavyEnemies,
        int rangedEnemies,
        int enemySiegeEngines,
        int enemyForts,
        double postureAggression,
        FrontierRecruitFocus focus,
        bool assassinOpening,
        bool peaceActive,
        int tick,
        int towerGarrisonSlots,
        out FrontierRecruitFeatures features)
    {
        features = default(FrontierRecruitFeatures);
        features.FundsLevel = Clamp01(funds / 400.0);
        features.FoodSecurity = Clamp01(food / 80.0);
        features.StockedRanged = Clamp01((stockedCrossbowPairs + stockedBows * 0.5) / 8.0);
        features.TreasuryTight = 1.0 - Clamp01(funds / 120.0);

        features.GuardDeficit = guard > 0 ? Clamp01((guard - shooters) / (double)guard) : 0.0;
        features.ArmySize = Clamp01(fighters / 80.0);
        features.RangedShare = fighters > 0 ? Clamp01(shooters / (double)fighters) : 0.0;
        features.MeleeShare = fighters > 0 ? Clamp01(melee / (double)fighters) : 0.0;
        features.MobileShare = fighters > 0 ? Clamp01((horses + camelLancers) / (double)fighters) : 0.0;

        features.HomeThreat = Clamp01(activeHomeThreat / 20.0);
        features.EnemyHeavyShare = enemyCount > 0 ? Clamp01(heavyEnemies / (double)enemyCount) : 0.0;
        features.EnemyRangedShare = enemyCount > 0 ? Clamp01(rangedEnemies / (double)enemyCount) : 0.0;
        features.EnemyFortPressure = Clamp01((enemySiegeEngines * 2.0 + enemyForts) / 10.0);

        features.PostureAggression = Clamp01(postureAggression);
        features.SiegeOpportunity = focus == FrontierRecruitFocus.Siege
            ? 1.0
            : (assassinOpening ? 0.85 : (focus == FrontierRecruitFocus.Army ? 0.5 : 0.0));
        features.MatchTempo = peaceActive ? 0.0 : Clamp01(tick / 60000.0);

        features.TowerGarrisonDeficit = towerGarrisonSlots > 0
            ? Clamp01((towerGarrisonSlots - shooters) / (double)towerGarrisonSlots)
            : 0.0;
        int heavyScreenTarget = Math.Min(heavyEnemies, Math.Max(0, fighters) / 3);
        features.HeavyScreenDeficit = (heavyEnemies >= 6 && heavyScreenTarget > 0 && melee < heavyScreenTarget)
            ? Clamp01((heavyScreenTarget - melee) / (double)heavyScreenTarget)
            : 0.0;
    }

    public static uint BuildLegalMask(
        int funds,
        int totalGold,
        int paidSupplyReserve,
        int shooters,
        int guard,
        int activeHomeThreat,
        bool hasCrossbows,
        bool hasBows,
        bool hasMercenaryPost,
        bool hasBedouinStockade,
        bool allowFieldSiegePrep,
        bool assassinOpening,
        FrontierLords.Specialty specialty,
        int horses,
        int sapperCount,
        int demolisherCount,
        int assassinCount,
        int costCrossbow,
        int costArcher,
        int costBow,
        int costSling,
        int costHorse,
        int costSword,
        int costCamelLancer,
        int costSkirmisher,
        int costSapper,
        int costDemolisher,
        int costAssassin)
    {
        uint mask = 0u;
        if (shooters >= guard && activeHomeThreat < 5)
            mask |= 1u << (int)FrontierRecruitAction.Hold;
        if (hasCrossbows && totalGold >= costCrossbow && (paidSupplyReserve == 0 || funds >= costCrossbow))
            mask |= 1u << (int)FrontierRecruitAction.Crossbowman;
        if (hasBows && funds >= costArcher && totalGold >= costArcher)
            mask |= 1u << (int)FrontierRecruitAction.Archer;
        if (hasMercenaryPost && funds >= costBow && totalGold >= costBow)
            mask |= 1u << (int)FrontierRecruitAction.Bow;
        if (hasMercenaryPost && funds >= costSling && totalGold >= costSling)
            mask |= 1u << (int)FrontierRecruitAction.Sling;
        int horseCap = specialty == FrontierLords.Specialty.Cavalry ? HorseCapCavalry : HorseCapOther;
        if (hasMercenaryPost && funds >= costHorse && totalGold >= costHorse && horses < horseCap)
            mask |= 1u << (int)FrontierRecruitAction.Horse;
        if (hasMercenaryPost && funds >= costSword && totalGold >= costSword)
            mask |= 1u << (int)FrontierRecruitAction.Sword;
        if (hasBedouinStockade && funds >= costCamelLancer && totalGold >= costCamelLancer)
            mask |= 1u << (int)FrontierRecruitAction.CamelLancer;
        if (hasBedouinStockade && funds >= costSkirmisher && totalGold >= costSkirmisher)
            mask |= 1u << (int)FrontierRecruitAction.BedouinSkirmisher;
        if (allowFieldSiegePrep && hasBedouinStockade && funds >= costSapper && totalGold >= costSapper && sapperCount < SapperCap)
            mask |= 1u << (int)FrontierRecruitAction.Sapper;
        if (allowFieldSiegePrep && hasBedouinStockade && funds >= costDemolisher && totalGold >= costDemolisher && demolisherCount < DemolisherCap)
            mask |= 1u << (int)FrontierRecruitAction.BedouinDemolisher;
        if (allowFieldSiegePrep && assassinOpening && hasMercenaryPost && funds >= costAssassin && totalGold >= costAssassin && assassinCount < AssassinCap)
            mask |= 1u << (int)FrontierRecruitAction.Assassin;
        if (mask == 0u)
            mask = 1u << (int)FrontierRecruitAction.Hold;
        return mask;
    }

    public static double StaticSpecialtyAffinity(FrontierLords.Specialty specialty, int action)
    {
        switch (specialty) {
            case FrontierLords.Specialty.Armour:
                switch (action) {
                    case (int)FrontierRecruitAction.Crossbowman: return 0.35;
                    case (int)FrontierRecruitAction.Sword: return 0.25;
                    case (int)FrontierRecruitAction.CamelLancer: return 0.15;
                    case (int)FrontierRecruitAction.Sling: return -0.15;
                    default: return 0.0;
                }
            case FrontierLords.Specialty.Cavalry:
                switch (action) {
                    case (int)FrontierRecruitAction.Horse: return 0.40;
                    case (int)FrontierRecruitAction.CamelLancer: return 0.25;
                    case (int)FrontierRecruitAction.Crossbowman: return 0.15;
                    case (int)FrontierRecruitAction.Sling: return -0.10;
                    default: return 0.0;
                }
            case FrontierLords.Specialty.Siege:
                switch (action) {
                    case (int)FrontierRecruitAction.Sapper: return 0.35;
                    case (int)FrontierRecruitAction.BedouinDemolisher: return 0.30;
                    case (int)FrontierRecruitAction.Crossbowman: return 0.20;
                    case (int)FrontierRecruitAction.Sword: return 0.15;
                    default: return 0.0;
                }
            case FrontierLords.Specialty.Food:
                switch (action) {
                    case (int)FrontierRecruitAction.Bow: return 0.25;
                    case (int)FrontierRecruitAction.Archer: return 0.25;
                    case (int)FrontierRecruitAction.BedouinSkirmisher: return 0.20;
                    case (int)FrontierRecruitAction.Hold: return 0.15;
                    default: return 0.0;
                }
            default:
                return 0.0;
        }
    }

    public static double StaticFocusAffinity(FrontierRecruitFocus focus, int action)
    {
        switch (focus) {
            case FrontierRecruitFocus.Economy:
                switch (action) {
                    case (int)FrontierRecruitAction.Hold: return 0.45;
                    case (int)FrontierRecruitAction.Crossbowman: return 0.20;
                    case (int)FrontierRecruitAction.Archer: return 0.20;
                    case (int)FrontierRecruitAction.Bow: return -0.15;
                    case (int)FrontierRecruitAction.Horse: return -0.20;
                    case (int)FrontierRecruitAction.Sword: return -0.20;
                    case (int)FrontierRecruitAction.BedouinDemolisher: return -0.30;
                    default: return 0.0;
                }
            case FrontierRecruitFocus.Fortify:
                switch (action) {
                    case (int)FrontierRecruitAction.Crossbowman: return 0.35;
                    case (int)FrontierRecruitAction.Archer: return 0.25;
                    case (int)FrontierRecruitAction.Bow: return 0.20;
                    case (int)FrontierRecruitAction.Sword: return 0.15;
                    case (int)FrontierRecruitAction.BedouinSkirmisher: return 0.15;
                    case (int)FrontierRecruitAction.Sapper: return -0.40;
                    case (int)FrontierRecruitAction.BedouinDemolisher: return -0.40;
                    case (int)FrontierRecruitAction.Assassin: return -0.40;
                    default: return 0.0;
                }
            case FrontierRecruitFocus.Army:
                switch (action) {
                    case (int)FrontierRecruitAction.Crossbowman: return 0.25;
                    case (int)FrontierRecruitAction.Sword: return 0.25;
                    case (int)FrontierRecruitAction.CamelLancer: return 0.20;
                    case (int)FrontierRecruitAction.Bow: return 0.15;
                    case (int)FrontierRecruitAction.Hold: return -0.25;
                    default: return 0.0;
                }
            case FrontierRecruitFocus.Siege:
                switch (action) {
                    case (int)FrontierRecruitAction.Sapper: return 0.40;
                    case (int)FrontierRecruitAction.BedouinDemolisher: return 0.35;
                    case (int)FrontierRecruitAction.Sword: return 0.15;
                    case (int)FrontierRecruitAction.Hold: return -0.20;
                    default: return 0.0;
                }
            case FrontierRecruitFocus.Mobile:
                switch (action) {
                    case (int)FrontierRecruitAction.Horse: return 0.45;
                    case (int)FrontierRecruitAction.CamelLancer: return 0.35;
                    case (int)FrontierRecruitAction.Hold: return -0.15;
                    default: return 0.0;
                }
            case FrontierRecruitFocus.Ranged:
                switch (action) {
                    case (int)FrontierRecruitAction.Crossbowman: return 0.35;
                    case (int)FrontierRecruitAction.Bow: return 0.35;
                    case (int)FrontierRecruitAction.Archer: return 0.25;
                    case (int)FrontierRecruitAction.BedouinSkirmisher: return 0.20;
                    case (int)FrontierRecruitAction.Hold: return -0.15;
                    default: return 0.0;
                }
            case FrontierRecruitFocus.Heavy:
                switch (action) {
                    case (int)FrontierRecruitAction.Sword: return 0.40;
                    case (int)FrontierRecruitAction.CamelLancer: return 0.35;
                    case (int)FrontierRecruitAction.Crossbowman: return 0.20;
                    case (int)FrontierRecruitAction.Sling: return -0.20;
                    case (int)FrontierRecruitAction.Hold: return -0.15;
                    default: return 0.0;
                }
            default:
                return 0.0;
        }
    }

    public static void ActionCurves(int action, ref FrontierRecruitFeatures f, out double c0, out double c1, out double c2)
    {
        switch (action) {
            case (int)FrontierRecruitAction.Hold:
                c0 = Smoothstep(f.TreasuryTight);
                c1 = Compensate2(1.0 - f.PostureAggression, Smoothstep(f.ArmySize));
                c2 = Compensate2(InverseQuadratic(1.0 - f.HomeThreat), 1.0 - f.GuardDeficit);
                return;
            case (int)FrontierRecruitAction.Crossbowman:
                c0 = Smoothstep(f.StockedRanged);
                c1 = Smoothstep(f.EnemyHeavyShare);
                c2 = InverseQuadratic(1.0 - f.RangedShare);
                return;
            case (int)FrontierRecruitAction.Archer:
                c0 = Smoothstep(f.StockedRanged);
                c1 = Smoothstep(f.TreasuryTight);
                c2 = Smoothstep(f.GuardDeficit);
                return;
            case (int)FrontierRecruitAction.Bow:
                c0 = Smoothstep(f.FundsLevel);
                c1 = InverseQuadratic(1.0 - f.RangedShare);
                c2 = Smoothstep(f.HomeThreat);
                return;
            case (int)FrontierRecruitAction.Sling:
                c0 = Quadratic(f.TreasuryTight);
                c1 = Smoothstep(f.GuardDeficit);
                c2 = 1.0 - Smoothstep(f.EnemyHeavyShare);
                return;
            case (int)FrontierRecruitAction.Horse:
                c0 = Smoothstep(f.FundsLevel);
                c1 = Compensate2(1.0 - f.MobileShare, f.FoodSecurity);
                c2 = Smoothstep(f.PostureAggression);
                return;
            case (int)FrontierRecruitAction.Sword:
                c0 = Smoothstep(f.FundsLevel);
                c1 = InverseQuadratic(1.0 - f.MeleeShare);
                c2 = Smoothstep(f.EnemyHeavyShare);
                return;
            case (int)FrontierRecruitAction.CamelLancer:
                c0 = InverseQuadratic(1.0 - f.MobileShare);
                c1 = Smoothstep(f.EnemyHeavyShare);
                c2 = Smoothstep(f.PostureAggression);
                return;
            case (int)FrontierRecruitAction.BedouinSkirmisher:
                c0 = Smoothstep(f.TreasuryTight);
                c1 = Smoothstep(f.EnemyRangedShare);
                c2 = InverseQuadratic(1.0 - f.RangedShare);
                return;
            case (int)FrontierRecruitAction.Sapper:
                c0 = Smoothstep(f.EnemyFortPressure);
                c1 = Smoothstep(f.SiegeOpportunity);
                c2 = Compensate2(Smoothstep(f.ArmySize), f.MatchTempo);
                return;
            case (int)FrontierRecruitAction.BedouinDemolisher:
                c0 = Quadratic(f.EnemyFortPressure);
                c1 = Smoothstep(f.FundsLevel);
                c2 = Compensate2(Smoothstep(f.SiegeOpportunity), Smoothstep(f.ArmySize));
                return;
            case (int)FrontierRecruitAction.Assassin:
                c0 = Smoothstep(f.SiegeOpportunity);
                c1 = Smoothstep(f.PostureAggression);
                c2 = Smoothstep(f.FundsLevel);
                return;
            default:
                c0 = 0.0;
                c1 = 0.0;
                c2 = 0.0;
                return;
        }
    }

    public static double ScoreAction(
        int action,
        ref FrontierRecruitFeatures features,
        FrontierLords.Specialty specialty,
        FrontierRecruitFocus focus,
        float[] weights)
    {
        double c0, c1, c2;
        ActionCurves(action, ref features, out c0, out c1, out c2);
        double specAff = StaticSpecialtyAffinity(specialty, action);
        double focusAff = StaticFocusAffinity(focus, action);
        double costTerm = nominalCostEfficiency[action] * Smoothstep(features.TreasuryTight);
        double threatTerm = defenseRoleTag[action] * Smoothstep(features.HomeThreat);
        double towerGarrisonTerm = towerGarrisonRoleTag[action] * features.TowerGarrisonDeficit;
        double meleeScreenTerm = meleeScreenRoleTag[action] * features.HeavyScreenDeficit;
        int baseIdx = ActionCount + action * CurvesPerAction;
        return (double)weights[action]
            + (double)weights[baseIdx] * c0
            + (double)weights[baseIdx + 1] * c1
            + (double)weights[baseIdx + 2] * c2
            + (double)weights[WeightSpecialtyScaleIndex] * specAff
            + (double)weights[WeightFocusScaleIndex] * focusAff
            + (double)weights[WeightCostScaleIndex] * costTerm
            + (double)weights[WeightThreatScaleIndex] * threatTerm
            + (double)weights[WeightTowerGarrisonUrgencyIndex] * towerGarrisonTerm
            + (double)weights[WeightMeleeScreenUrgencyIndex] * meleeScreenTerm;
    }

    public static void ScoreAll(
        ref FrontierRecruitFeatures features,
        FrontierLords.Specialty specialty,
        FrontierRecruitFocus focus,
        uint legalMask,
        float[] weights,
        double[] scoresOut)
    {
        if (weights == null || weights.Length != WeightCount)
            throw new ArgumentException("weights");
        if (scoresOut == null || scoresOut.Length < ActionCount)
            throw new ArgumentException("scoresOut");
        for (int a = 0; a < ActionCount; a++) {
            if ((legalMask & (1u << a)) == 0u) {
                scoresOut[a] = double.NegativeInfinity;
            } else {
                scoresOut[a] = ScoreAction(a, ref features, specialty, focus, weights);
            }
        }
    }

    public static FrontierRecruitAction SelectAction(
        ref FrontierRecruitFeatures features,
        FrontierLords.Specialty specialty,
        FrontierRecruitFocus focus,
        uint legalMask,
        float[] weights)
    {
        if (weights == null || weights.Length != WeightCount)
            throw new ArgumentException("weights");
        int bestAction = -1;
        double bestScore = double.NegativeInfinity;
        for (int a = 0; a < ActionCount; a++) {
            if ((legalMask & (1u << a)) == 0u) continue;
            double score = ScoreAction(a, ref features, specialty, focus, weights);
            // Deterministic tie-breaking: strict '>' keeps lowest legal action index.
            if (score > bestScore) {
                bestScore = score;
                bestAction = a;
            }
        }
        return bestAction >= 0 ? (FrontierRecruitAction)bestAction : FrontierRecruitAction.Hold;
    }
}
