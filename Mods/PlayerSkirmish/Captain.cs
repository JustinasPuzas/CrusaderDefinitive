using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using E = EngineInterface;
using Crusader.Game;
using Goods = Enums.Goods;

public sealed unsafe partial class Captain
{
    // Structure IDs (Enums.eStructs)
    private const int Hovel = (int)Enums.eStructs.STRUCT_HOVEL;
    private const int Woodcutter = (int)Enums.eStructs.STRUCT_WOODCUTTERS_HUT;
    private const int OxTether = (int)Enums.eStructs.STRUCT_OXEN_BASE;
    private const int IronMine = (int)Enums.eStructs.STRUCT_IRON_MINE;
    private const int Hunter = (int)Enums.eStructs.STRUCT_HUNTERS_HUT;
    private const int MercenaryPost = (int)Enums.eStructs.STRUCT_BARRACKS_WOOD;
    private const int StoneBarracks = (int)Enums.eStructs.STRUCT_BARRACKS_STONE;
    private const int Stockpile = (int)Enums.eStructs.STRUCT_GOODS_YARD;
    private const int Armoury = (int)Enums.eStructs.STRUCT_ARMOURY;
    private const int Fletcher = (int)Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP;
    private const int Blacksmith = (int)Enums.eStructs.STRUCT_BLACKSMITHS_WORKSHOP;
    private const int Poleturner = (int)Enums.eStructs.STRUCT_POLETURNERS_WORKSHOP;
    private const int Armourer = (int)Enums.eStructs.STRUCT_ARMOURERS_WORKSHOP;
    private const int Tanner = (int)Enums.eStructs.STRUCT_TANNERS_WORKSHOP;
    private const int Bakery = (int)Enums.eStructs.STRUCT_BAKERS_WORKSHOP;
    private const int Brewer = (int)Enums.eStructs.STRUCT_BREWERS_WORKSHOP;
    private const int Granary = (int)Enums.eStructs.STRUCT_GRANARY;
    private const int Quarry = (int)Enums.eStructs.STRUCT_QUARRY;
    private const int Inn = (int)Enums.eStructs.STRUCT_INN;
    private const int EngineersGuild = (int)Enums.eStructs.STRUCT_ENGINEERS_GUILD;
    private const int Market = (int)Enums.eStructs.STRUCT_TRADEPOST;
    private const int Well = (int)Enums.eStructs.STRUCT_WELL;
    private const int WheatFarm = (int)Enums.eStructs.STRUCT_WHEATFARM;
    private const int HopsFarm = (int)Enums.eStructs.STRUCT_HOPSFARM;
    private const int Orchard = (int)Enums.eStructs.STRUCT_APPLEFARM;
    private const int DairyFarm = (int)Enums.eStructs.STRUCT_CATTLEFARM;
    private const int Mill = (int)Enums.eStructs.STRUCT_MILL;
    private const int Chapel = (int)Enums.eStructs.STRUCT_CHURCH1;
    private const int Church = (int)Enums.eStructs.STRUCT_CHURCH2;
    private const int Cathedral = (int)Enums.eStructs.STRUCT_CHURCH3;
    private const int KeepMin = (int)Enums.eStructs.STRUCT_KEEP_ONE;
    private const int KeepMax = (int)Enums.eStructs.STRUCT_KEEP_FIVE;
    private const int MainGate = (int)Enums.eStructs.STRUCT_GATE_MAIN;
    private const int InnerGate = (int)Enums.eStructs.STRUCT_GATE_INNER;
    private const int Drawbridge = (int)Enums.eStructs.STRUCT_DRAWBRIDGE;
    private const int Campground = (int)Enums.eStructs.STRUCT_CAMPGROUND;
    private const int Gallows = (int)Enums.eStructs.STRUCT_GALLOWS;
    private const int Stocks = (int)Enums.eStructs.STRUCT_STOCKS;
    private const int WitchHoist = (int)Enums.eStructs.STRUCT_WITCH_HOIST;
    private const int Maypole = (int)Enums.eStructs.STRUCT_MAYPOLE;
    private const int Garden = (int)Enums.eStructs.STRUCT_GARDEN;
    private const int CessPit = (int)Enums.eStructs.STRUCT_CESS_PIT;
    private const int BurningStake = (int)Enums.eStructs.STRUCT_BURNING_STAKE;
    private const int Gibbet = (int)Enums.eStructs.STRUCT_GIBBET;
    private const int Dungeon = (int)Enums.eStructs.STRUCT_DUNGEON;
    private const int RackStretching = (int)Enums.eStructs.STRUCT_RACK_STRETCHING;
    private const int RackFlogging = (int)Enums.eStructs.STRUCT_RACK_FLOGGING;
    private const int ChoppingBlock = (int)Enums.eStructs.STRUCT_CHOPPING_BLOCK;
    private const int DunkingStool = (int)Enums.eStructs.STRUCT_DUNKING_STOOL;
    private const int Statue = (int)Enums.eStructs.STRUCT_STATUE;
    private const int Shrine = (int)Enums.eStructs.STRUCT_SHRINE;
    private const int BeeHive = (int)Enums.eStructs.STRUCT_BEE_HIVE;
    private const int DancingBear = (int)Enums.eStructs.STRUCT_DANCING_BEAR;
    private const int Pond = (int)Enums.eStructs.STRUCT_POND;
    private const int BearCave = (int)Enums.eStructs.STRUCT_BEAR_CAVE;
    private const int GardenSmall = (int)Enums.eStructs.STRUCT_GARDEN_SMALL;
    private const int GardenMed = (int)Enums.eStructs.STRUCT_GARDEN_MED;
    private const int GardenLarge = (int)Enums.eStructs.STRUCT_GARDEN_LARGE;
    private const int PondSmall = (int)Enums.eStructs.STRUCT_POND_SMALL;
    private const int PondLarge = (int)Enums.eStructs.STRUCT_POND_LARGE;
    private const int KeepDoorMin = (int)Enums.eStructs.STRUCT_KEEPDOOR_LEFT;
    private const int KeepDoorMax = (int)Enums.eStructs.STRUCT_KEEPDOOR;
    private const int LookoutTower = (int)Enums.eStructs.STRUCT_TOWER1;
    private const int SquareTower = (int)Enums.eStructs.STRUCT_TOWER4;
    private const int RoundTower = (int)Enums.eStructs.STRUCT_TOWER5;
    private const int BedouinStockade = (int)Enums.eStructs.STRUCT_BEDOUIN_STOCKADE;

    // Unit IDs (Enums.eChimps)
    private const int Peasant = (int)Enums.eChimps.CHIMP_TYPE_PEASANT;
    private const int WoodcutterWorker = (int)Enums.eChimps.CHIMP_TYPE_WOODCUTTER;
    private const int Archer = (int)Enums.eChimps.CHIMP_TYPE_ARCHER;
    private const int Crossbowman = (int)Enums.eChimps.CHIMP_TYPE_XBOWMAN;
    private const int Spearman = (int)Enums.eChimps.CHIMP_TYPE_SPEARMAN;
    private const int Pikeman = (int)Enums.eChimps.CHIMP_TYPE_PIKEMAN;
    private const int Maceman = (int)Enums.eChimps.CHIMP_TYPE_MACEMAN;
    private const int Swordsman = (int)Enums.eChimps.CHIMP_TYPE_SWORDSMAN;
    private const int Knight = (int)Enums.eChimps.CHIMP_TYPE_KNIGHT;
    private const int Ladderman = (int)Enums.eChimps.CHIMP_TYPE_LADDERMAN;
    private const int Engineer = (int)Enums.eChimps.CHIMP_TYPE_ENGINEER;
    private const int Miner1 = (int)Enums.eChimps.CHIMP_TYPE_MINER1;
    private const int Miner2 = (int)Enums.eChimps.CHIMP_TYPE_MINER2;
    private const int FieldCatapult = (int)Enums.eChimps.CHIMP_TYPE_CATAPULT;
    private const int FieldTrebuchet = (int)Enums.eChimps.CHIMP_TYPE_TREBUCHET;
    private const int Mangonel = (int)Enums.eChimps.CHIMP_TYPE_MANGONEL;
    private const int LordChimp = (int)Enums.eChimps.CHIMP_TYPE_LORD;
    private const int SiegeTowerUnit = (int)Enums.eChimps.CHIMP_TYPE_SIEGE_TOWER;
    private const int BatteringRam = (int)Enums.eChimps.CHIMP_TYPE_BATTERING_RAM;
    private const int PortableShield = (int)Enums.eChimps.CHIMP_TYPE_PORTABLE_SHIELD;
    private const int MountedBallista = (int)Enums.eChimps.CHIMP_TYPE_BALLISTA;
    private const int Bow = (int)Enums.eChimps.CHIMP_TYPE_ARAB_BOW;
    private const int SupportSlave = (int)Enums.eChimps.CHIMP_TYPE_ARAB_SLAVE;
    private const int Sling = (int)Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER;
    private const int Assassin = (int)Enums.eChimps.CHIMP_TYPE_ARAB_ASSASIN;
    private const int Horse = (int)Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN;
    private const int Sword = (int)Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN;
    private const int SupportFire = (int)Enums.eChimps.CHIMP_TYPE_ARAB_GRENADIER;
    private const int FireBallista = (int)Enums.eChimps.CHIMP_TYPE_ARAB_BALLISTA;
    private const int CamelLancer = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER;
    private const int BedouinHealer = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEALER;
    private const int BedouinEunuch = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH;
    private const int BedouinAmbusher = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_AMBUSHER;
    private const int BedouinSkirmisher = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER;
    private const int BedouinHeavyCamel = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEAVY_CAMEL;
    private const int Sapper = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER;
    private const int BedouinDemolisher = (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER;

    // Mapper IDs (Enums.eMappers)
    private const int WallMapper = (int)Enums.eMappers.MAPPER_WALL;
    private const int CrenelMapper = (int)Enums.eMappers.MAPPER_CRENAL;
    private const int StairMapper = (int)Enums.eMappers.MAPPER_STAIR;
    private const int DrawbridgeMapper = (int)Enums.eMappers.MAPPER_DRAWBRIDGE;
    private const int LookoutTowerMapper = (int)Enums.eMappers.MAPPER_TOWER1;
    private const int SquareTowerMapper = (int)Enums.eMappers.MAPPER_TOWER4;
    private const int RoundTowerMapper = (int)Enums.eMappers.MAPPER_TOWER5;
    private const int GateNorthSouthMapper = (int)Enums.eMappers.MAPPER_GATE_STONE1A;
    private const int GateEastWestMapper = (int)Enums.eMappers.MAPPER_GATE_STONE1B;
    private const int LargeGateNorthSouthMapper = (int)Enums.eMappers.MAPPER_GATE_STONE2A;
    private const int LargeGateEastWestMapper = (int)Enums.eMappers.MAPPER_GATE_STONE2B;

    // Resource/Goods IDs (Enums.Goods)
    private const int GoodWood = (int)Goods.STORED_WOOD_PLANKS;
    private const int GoodHops = (int)Goods.STORED_RAW_HOPS;
    private const int GoodStone = (int)Goods.STORED_STONE_BLOCKS;
    private const int GoodIron = (int)Goods.STORED_IRON_INGOTS;
    private const int GoodWheat = (int)Goods.STORED_RAW_WHEAT;
    private const int GoodBread = (int)Goods.STORED_FOOD_BREAD;
    private const int GoodCheese = (int)Goods.STORED_FOOD_CHEESE;
    private const int GoodMeat = (int)Goods.STORED_FOOD_MEAT;
    private const int GoodFruit = (int)Goods.STORED_FOOD_FRUIT;
    private const int GoodAle = (int)Goods.STORED_FOOD_ALE;
    private const int GoodFlour = (int)Goods.STORED_FLOUR;
    private const int GoodBows = (int)Goods.STORED_BOWS;
    private const int GoodCrossbows = (int)Goods.STORED_CROSSBOWS;
    private const int GoodSpears = (int)Goods.STORED_SPEARS;
    private const int GoodPikes = (int)Goods.STORED_PIKES;
    private const int GoodMaces = (int)Goods.STORED_MACES;
    private const int GoodSwords = (int)Goods.STORED_SWORDS;
    private const int GoodLeatherArmour = (int)Goods.STORED_LEATHER_ARMOUR;
    private const int GoodMetalArmour = (int)Goods.STORED_METAL_ARMOUR;

    // Shared ID predicates
    private static bool IsKeep(int type) { return type >= KeepMin && type <= KeepMax; }
    private static bool IsKeepDoor(int type) { return type >= KeepDoorMin && type <= KeepDoorMax; }
    private static bool IsStoneGateMapper(int mapper)
    {
        return mapper == GateNorthSouthMapper || mapper == GateEastWestMapper ||
            mapper == LargeGateNorthSouthMapper || mapper == LargeGateEastWestMapper;
    }
    private static bool IsLargeStoneGateMapper(int mapper)
    {
        return mapper == LargeGateNorthSouthMapper || mapper == LargeGateEastWestMapper;
    }
    private static bool IsEastWestGateMapper(int mapper)
    {
        return mapper == GateEastWestMapper || mapper == LargeGateEastWestMapper;
    }
    private static int GateFootprintHalf(int mapper)
    {
        return IsLargeStoneGateMapper(mapper) ? 3 : 2;
    }
    private static int GateStructureHalf(int structType)
    {
        return (structType == MainGate || structType == (int)Enums.eStructs.STRUCT_GATE_STONE2A ||
            structType == (int)Enums.eStructs.STRUCT_GATE_STONE2B) ? 3 : 2;
    }
    private static bool CastleTowerMapper(int mapper) { return mapper >= LookoutTowerMapper && mapper <= RoundTowerMapper; }
    private static int TowerStructureForMapper(int mapper) { return LookoutTower + mapper - LookoutTowerMapper; }
    private static bool IsNonCombatSupportUnit(int type) { return type == Engineer || type == Miner1 || type == Miner2 || type == PortableShield; }
    private static bool IsBadFearStructure(int type)
    {
        return type == Gallows || type == Stocks || type == WitchHoist ||
            (type >= CessPit && type <= DunkingStool);
    }
    private static bool IsGoodFearStructure(int type)
    {
        return type == Maypole || type == Garden ||
            (type >= Statue && type <= BearCave) ||
            (type >= GardenSmall && type <= PondLarge);
    }
    private static bool IsFearStructure(int type) { return IsBadFearStructure(type) || IsGoodFearStructure(type); }
    private static bool IsReligionStructure(int type) { return type == Chapel || type == Church || type == Cathedral; }

    private readonly int seat;
    private readonly HashSet<int> opponents;
    private CastlePlanScratch castlePlanScratch;
    internal CastlePlanScratch CastleScratch
    {
        get { return castlePlanScratch ?? (castlePlanScratch = new CastlePlanScratch()); }
    }
    private bool Opposes(int owner) { return opponents.Contains(owner); }
    private readonly string rivalName;
    public int MouseX = -1, MouseY = -1;
    private readonly List<object> events = new List<object>();
    private readonly List<object> frames = new List<object>();
    private int lastCapture;
    private readonly Dictionary<int, int> trials = new Dictionary<int, int>();
    private readonly Dictionary<int, int> lastTrial = new Dictionary<int, int>();
    private readonly Dictionary<int, int> counts = new Dictionary<int, int>();
    private Building home, enemy;
    private bool hasEconomy, openStart, hadGranary;
    private bool BuildForRush {get {return openStart && peaceMinutes==0;}}
    private bool StockCrossbows { get { return frontierName!=null || prebuilt && peaceMinutes>0 && opponents.Count==1; } }
    private static readonly Plan[] weapons={
        new Plan("armoury", 1, 18),new Plan("barracks", 1, 22),new Plan("fletcher", 6, 30)
    };
    private Soldier openTarget;
    private string mapName="Border Patrol";
    private bool prebuilt=true;
    internal void ConfigureArena(string map,bool built) {mapName=map;prebuilt=built;openStart=frontierName==null && !built && peaceMinutes==0;}
    private static readonly Plan[] openingPlans={
        new Plan("granary", 1, 12),new Plan("market", 1, 18),
        new Plan("post", 1, 20),new Plan("stockade", 1, 22),
        new Plan("woodcutter", 15, 50),new Plan("hovel", 15, 38),new Plan("orchard", 12, 65),
        new Plan("iron", 12, 90),new Plan("hunter", 5, 35)
    };
    private int peaceMinutes, peaceEndClock, peaceEndTick, nextReview;
    private bool peaceActive, onlineMatch;
    internal bool OnlineBuildUp {get {return onlineMatch && frontierName!=null && peaceActive;}}
    internal bool SawPeaceTimer {get; private set;}
    private readonly List<object> reviews=new List<object>();

    internal void SetPeaceMinutes(int minutes,bool onlineMatch=false)
    {
        this.onlineMatch=onlineMatch;
        peaceMinutes=minutes;
        peaceActive=minutes>0;
        peaceEndClock=minutes==0 ? 0 : minutes*60*40+1;
    }

    internal void ObservePeaceTimer(int clock, int remaining)
    {
        peaceEndClock = clock + remaining;
        SawPeaceTimer = true;
    }

    private int PlannedCurtainSiteCount()
    {
        if (curtain != null && curtain.Count > 0) return curtain.Count;
        if (shared != null && shared.Sites != null) return shared.Sites.Count;
        return 0;
    }

    internal PeaceMacroPhase CurrentPeacePhase(int clock)
    {
        return PeacePhasePolicy.Evaluate(peaceActive, peaceMinutes, peaceEndClock, clock, PlannedCurtainSiteCount());
    }

    internal PeaceMacroPhase CurrentPeacePhase(E.PlayStateReturnData* hud)
    {
        return CurrentPeacePhase(hud != null ? hud->game_time : observedClock);
    }

    private bool IsPeaceEcoBoom(E.PlayStateReturnData* hud)
    {
        return frontierName != null && PeacePhasePolicy.IsMasonryFrozen(CurrentPeacePhase(hud));
    }

    private bool IsPeacePreBellFortify(E.PlayStateReturnData* hud)
    {
        return frontierName != null && CurrentPeacePhase(hud) == PeaceMacroPhase.P1_PreBellFortify;
    }

    private void Review(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Soldier> army,string stage)
    {
        var fighters=army.Where(u=>u.Owner==seat && !IsNonCombatSupportUnit(u.Type)).ToList();
        int guards=fighters.Count(u=>u.Distance(home.X,home.Y)<=12);
        reviews.Add(new {tick,stage,clock=hud->game_time,population=hud->population,housing=hud->housing_cap,
            gold=hud->gold,food=hud->total_food,tax=hud->tax_rate,wood=hud->resources[GoodWood],iron=hud->resources[GoodIron],
            ironMines=own.Count(b=>b.Type==IronMine),bakeries=own.Count(b=>b.Type==Bakery),
            wheat=hud->resources[GoodWheat],flour=hud->resources[GoodFlour],hops=hud->resources[GoodHops],ale=hud->resources[GoodAle],idlePeasants=hud->peasants_available_for_troops,
            hopsFarms=own.Count(b=>b.Type==HopsFarm),breweries=own.Count(b=>b.Type==Brewer),
            aleMode=frontierAleDecision.Mode.ToString(),breadMode=frontierBreadPlan.Mode.ToString(),
            fearPosture=frontierFearDecision.Posture.ToString(),fearFactor=hud->fear_factor,
            badThings=hud->bad_things,goodThings=hud->good_things,
            religionTier=frontierReligionDecision.Tier.ToString(),
            chapels=own.Count(b=>b.Type==Chapel),churches=own.Count(b=>b.Type==Church),cathedrals=own.Count(b=>b.Type==Cathedral),
            netPopularity=hud->upcoming_total_popularity,popularity=hud->popularity,taxPenalty=hud->tax_popularity,innBonus=hud->inn_coverage_popularity,taxAmount=hud->tax_amount,
            crossbows=hud->resources[GoodCrossbows],leather=hud->resources[GoodLeatherArmour],dairies=own.Count(b=>b.Type==DairyFarm),tanners=own.Count(b=>b.Type==Tanner),
            stone=hud->resources[GoodStone],stoneTarget=frontierStoneTarget,quarries=own.Count(b=>b.Type==Quarry),oxTethers=own.Count(b=>b.Type==OxTether),
            outerLookouts=own.Count(b=>b.Type==LookoutTower && curtain!=null && curtain.Any(p=>p.Mapper==LookoutTowerMapper && !p.KeepPost && SupportDistance(p.X,p.Y,b.X,b.Y)<=3)),
            artilleryTowers=own.Count(SupportsBallista),widenedWallTiles=observedWallCourses.Count,dugMoatTiles=moatWetTiles,
            resourcePerimeterPlanned=resourcePerimeter!=null,resourcePerimeterClosed=resourceClosed,
            fieldArmy=fighters.Count,keepGuard=guards,ownBuildings=own.Count,
            troopMix=fighters.GroupBy(u=>u.Type).ToDictionary(g=>g.Key.ToString(),g=>g.Count())});
        if(stage=="Peace ended") Log(tick,"Peace ended with "+fighters.Count+" fighting troops, "+guards+" near the keep, "+
            hud->gold+" gold and "+hud->total_food+" food.");
    }
    private int nextTax, proposedTax, closeKeep;
    private int lastSummary, highestArmy;
    private readonly Random placement = new Random(438);
    private static readonly Plan[] plans = {
        new Plan("granary", 1, 16),new Plan("market", 1, 20),
        new Plan("post", 1, 22),new Plan("stockade", 1, 22),
        new Plan("woodcutter", 12, 43),new Plan("hovel", 24, 40),new Plan("orchard", 10, 68),
        new Plan("iron", 12, 100),new Plan("quarry", 6, 95),new Plan("ox", 8, 40),
        new Plan("bakery", 18, 34),new Plan("wheat", 8, 85),new Plan("mill", 2, 25),
        new Plan("garden", 10, 40),new Plan("hunter", 3, 48),new Plan("stockpile", 12, 24)
    };
    private static readonly Plan[] armedPlans=plans.TakeWhile(p=>p.Type!=Garden).Concat(weapons).Concat(plans.SkipWhile(p=>p.Type!=Garden)).ToArray();
    private sealed class Plan
    {
        public readonly BuildOption Building;
        public readonly int Type, Goal, Radius;
        public readonly string Name;
        public Plan(string key, int goal, int radius)
        {
            Building = BuildOption.Find(key);
            Type = (int)Building.Structure;
            Goal = goal;
            Radius = radius;
            Name = Building.DisplayName;
        }
    }
    private void Log(int tick, string message)
    {
        Console.WriteLine("[{0,6}] {1}", tick, message);
        events.Add(new { tick = tick, message = message });
    }
    private static int Count(Dictionary<int,int> table, int key)
    {
        int value;
        return table.TryGetValue(key, out value) ? value : 0;
    }
    private readonly Dictionary<int,List<int>> deposits=new Dictionary<int,List<int>>();
    private bool ResourceSite(Plan p,int attempt,List<Building> buildings,ref int x,ref int y)
    {
        if(p.Type!=IronMine && p.Type!=Quarry && !IsFertileFarm(p.Type)) return true;
        List<int> cells;
        if(!deposits.TryGetValue(p.Type,out cells)) {
            cells=new List<int>();
            int stride=frontierName!=null && (p.Type==IronMine || p.Type==Quarry)?1:2;
            if(frontierName!=null && p.Type==IronMine) {
                var ironCursors=new HashSet<int>();
                for(int dx=-p.Radius;dx<=p.Radius;dx++) for(int dy=-p.Radius;dy<=p.Radius;dy++) {
                    int ox=home.X+dx, oy=home.Y+dy;
                    if(!GameWorld.ContainsCoordinate(ox,oy))continue;
                    if((mineralTerrain(ox,oy).logic_layer & StoneHaulSurvey.IronFlag)==0)continue;
                    // Every legal 4x4 iron mine cursor [cx-2..cx+1, cy-2..cy+1] overlapping (ox,oy)
                    // lies at (ox + [-1..2], oy + [-1..2]), including across aligned 5x5 town_iron boundaries.
                    for(int cxOff=-1;cxOff<=2;cxOff++) for(int cyOff=-1;cyOff<=2;cyOff++) {
                        int cx=ox+cxOff, cy=oy+cyOff;
                        if(GameWorld.ContainsCoordinate(cx,cy))
                            ironCursors.Add(cx*GameWorld.NativeWidth+cy);
                    }
                }
                cells.AddRange(ironCursors);
            } else if(frontierName!=null && p.Type==Quarry) {
                var quarryCursors=new HashSet<int>();
                for(int dx=-p.Radius;dx<=p.Radius;dx++) for(int dy=-p.Radius;dy<=p.Radius;dy++) {
                    int sx=home.X+dx, sy=home.Y+dy;
                    if(!GameWorld.ContainsCoordinate(sx,sy))continue;
                    if((mineralTerrain(sx,sy).logic_layer & StoneHaulSurvey.StoneFlag)==0)continue;
                    // Every legal 6x6 quarry cursor [cx-3..cx+2, cy-3..cy+2] overlapping (sx,sy)
                    // lies at (sx + [-2..3], sy + [-2..3]), including when cursor town_stone_value == 0.
                    for(int cxOff=-2;cxOff<=3;cxOff++) for(int cyOff=-2;cyOff<=3;cyOff++) {
                        int cx=sx+cxOff, cy=sy+cyOff;
                        if(GameWorld.ContainsCoordinate(cx,cy))
                            quarryCursors.Add(cx*GameWorld.NativeWidth+cy);
                    }
                }
                cells.AddRange(quarryCursors);
            } else {
                for(int dx=-p.Radius;dx<=p.Radius;dx+=stride) for(int dy=-p.Radius;dy<=p.Radius;dy+=stride) {
                    if(!GameWorld.ContainsCoordinate(home.X+dx,home.Y+dy))continue;
                    var t=frontierName!=null ? mineralTerrain(home.X+dx,home.Y+dy) : Terrain(home.X+dx,home.Y+dy);
                    bool fits=p.Type==IronMine ? t.town_iron>0 : p.Type==Quarry ? t.town_stone_value>0 : t.town_oasis>0;
                    if(fits) cells.Add((home.X+dx)*GameWorld.NativeWidth+home.Y+dy);
                }
            }
            cells=cells.OrderBy(c=>Math.Abs(c/GameWorld.NativeWidth-home.X)+Math.Abs(c%GameWorld.NativeWidth-home.Y)).ToList();
            deposits[p.Type]=cells;
        }
        if(cells.Count==0) return false;
        if(frontierName!=null && (p.Type==Quarry || p.Type==IronMine))return FrontierMineralSite(p,cells,buildings,ref x,ref y);
        int cell=cells[placement.Next(Math.Min(cells.Count,20+attempt*2))];
        x=cell/GameWorld.NativeWidth; y=cell%GameWorld.NativeWidth;
        if(frontierName==null) {
            x+=placement.Next(-1,2);
            y+=placement.Next(-1,2);
        }
        return true;
    }
    private bool CanBuildEngineersGuild(int tick,E.PlayStateReturnData* hud,List<Building> own)
    {
        if(hud==null || hud->total_food<30)return false;
        if(IsPeacePreBellFortify(hud) && Count(counts,Granary)>0 && Count(counts,Market)>0 && hud->gold>=300)
            return true;
        bool hasArtilleryTower=own!=null && own.Any(SupportsBallista);
        bool siegePush=IsSiegeFocus(focus) || IsAggressivePosture(posture);
        if((hasArtilleryTower || siegePush) && Count(counts,Granary)>0 && Count(counts,Market)>0 &&
            (Count(counts,StoneBarracks)>0 || siegePush && Count(counts,MercenaryPost)>0) &&
            (Count(counts,Armoury)>0 || siegePush) && hud->gold>=(hasArtilleryTower ? 350 : 400) &&
            (tick>=4000 || !peaceActive))
            return true;
        return tick>=8000 && (hud->gold>750 || hasArtilleryTower && hud->gold>350);
    }

    private void Build(int tick, E.PlayStateReturnData* hud, List<Building> own, List<Building> buildings, Battlefield board)
    {
        var buildPlans=FrontierEconomyActive ? FrontierBuildPlans(buildings) : BuildForRush ? openingPlans : StockCrossbows ? armedPlans : plans;
        if (forgingForTeam) buildPlans = buildPlans.Where(p => p.Type != Armoury).Concat(new[]{teamArmoury,teamArmourer}).ToArray();
        if(specialty==FrontierLords.Specialty.Armour && !forgingForTeam)
            buildPlans=buildPlans.Concat(new[]{teamArmourer}).ToArray();
        if(frontierName!=null) buildPlans=buildPlans.Concat(new[]{frontierGuild}).ToArray();
        foreach (var p in buildPlans)
        {
            int total = own.Count(b => b.Type == p.Type);
            if (total > Count(counts, p.Type)) {
                Log(tick, "Built " + p.Name + " (" + total + ")");
                if (p.Type == Stockpile) lastStockpileExpansionFailed = false;
            }
            counts[p.Type] = total;
        }
        if (frontierName != null) {
            lastSurveyOwn = own;
            counts[LookoutTower] = own.Count(b => b.Type == LookoutTower);
            counts[SquareTower] = own.Count(b => b.Type == SquareTower);
            counts[RoundTower] = own.Count(b => b.Type == RoundTower);
            counts[Chapel] = own.Count(b => b.Type == Chapel);
            counts[Church] = own.Count(b => b.Type == Church);
            counts[Cathedral] = own.Count(b => b.Type == Cathedral);
            counts[CessPit] = own.Count(b => b.Type == CessPit);
            counts[DunkingStool] = own.Count(b => b.Type == DunkingStool);
            counts[Dungeon] = own.Count(b => b.Type == Dungeon);
            counts[Gallows] = own.Count(b => b.Type == Gallows);
            counts[DancingBear] = own.Count(b => b.Type == DancingBear);
            counts[Maypole] = own.Count(b => b.Type == Maypole);
            if (!buildPlans.Any(p => p.Type == Garden))
                counts[Garden] = own.Count(b => b.Type == Garden);
        }
        if(Count(counts,Granary)>0)hadGranary=true;
        if(hud!=null) { observedGold=hud->gold; observedClock=hud->game_time; ObserveProductionRampClocks(hud->game_time); }
        if(FrontierEconomyActive)RefreshFrontierFoodMix(hud);
        ObserveCopperRecruitSites(own);
        bool estateReady=frontierName==null || FrontierCoreReady(hud);
        EnsureCastleLayers(tick,buildings);
        SurveyStoneSupply(tick,hud,own);
        if(recordMatch && tick%100==0)RecordProductionGoals(tick,buildPlans);
        ObserveLayerServiceAttempts(tick,buildings,hud);
        ReconcileLayerSites(tick,buildings);
        FinalizePerimeterEnclosure(tick,buildings,hud);
        RecordCastleLayers(tick,buildings);
        bool peaceBoomP0=IsPeaceEcoBoom(hud);
        bool peaceFortifyP1=IsPeacePreBellFortify(hud);
        if(frontierName!=null && NeutralizeFrontierNegativeFear(tick,hud,own,buildings))return;
        if(HasObservedLayerBreach(buildings) && BuildCurtain(tick,hud,own,buildings,false))return;
        if(BuildLayerServices(tick,hud,own,buildings,board))return;
        if(NeedsLayerRepair(buildings) && BuildCurtain(tick,hud,own,buildings,false))return;
        if(estateReady && !peaceBoomP0)LayerSurplusTowers(tick,hud,buildings);
        SyncFrontierWalls(tick,buildings);
        ReserveOuter(tick,buildings);
        if(shared==null && alliedLords.Count>0 && tick>=nextSharedSurvey && tick<=12000) {
            nextSharedSurvey=tick+2400;
            TrySharedCurtain(tick,buildings,hud);
        }
        if(curtain==null) ChooseLayout(tick);
        bool housingReady=frontierName!=null && CanPlanFrontierHousing(tick,hud);
        bool farmWoodReserveHovel=frontierName!=null &&
            OpeningFarmWoodReserveBlocks(Hovel,Count(counts,Hovel),
                Count(counts,WheatFarm)+Count(counts,Orchard),HasActiveOpeningFarmPlan(),hud->resources[GoodWood]);
        bool crowded=housingReady && !farmWoodReserveHovel && hud->resources[GoodWood]>=5 &&
            SettlementBuildPolicy.NeedsHousing(hud->population,hud->housing_cap);
        if(estateReady && !crowded) {
            if(!peaceBoomP0) StartPeaceCurtain(tick,hud,buildings);
            if(FrontierGrowthReady(hud) || CanSurveyOuterRingGrowth(hud)) GrowFrontier(tick,hud,own,buildings);
        }
        bool buildCastle=shared!=null ? (peaceFortifyP1 || tick>=1200 && (peaceActive || threatCount<8)) :
            !BuildForRush && tick>=12000 && hud->resources[GoodStone]>=10;
        if(frontierName!=null && !peaceBoomP0 && Count(counts,Granary)>0 && Count(counts,Market)>0 &&
            (peaceFortifyP1 || tick>=2400) &&
            hud->resources[GoodStone]>=6 && (frontierEarlyPost==null || frontierEarlyPost.Any(s=>!s.Confirmed))) buildCastle=true;
        if(peaceBoomP0) buildCastle=false;
        bool needsGranary=frontierName!=null && hadGranary && Count(counts,Granary)==0;
        bool optionalDefenseFunded = estateReady && CanRunFrontierResourceOutpost(tick,hud,own,buildings);
        if(optionalDefenseFunded && !peaceBoomP0 && !needsGranary && !crowded && BuildFrontierResourcePerimeter(tick,hud,own,buildings,observedAllEnemyUnits ?? observedEnemyTroops))return;
        if(!peaceBoomP0 && !needsGranary && !crowded && (NeedsLayerRepair(buildings) || buildCastle && (estateReady || peaceFortifyP1) || closeWorkforceThreat>=7) &&
            BuildCurtain(tick,hud,own,buildings,!estateReady && !peaceFortifyP1)) return;
        if(estateReady && !peaceBoomP0 && !needsGranary && !crowded && WidenFrontierWall(tick,hud,buildings))return;
        bool wartimeLeanFearFood = !peaceActive && hud->total_food>=20 && CountFrontierCombatTroops(hud)>=20;
        if(FrontierEconomyActive && estateReady && !needsGranary && !crowded && !HasObservedLayerBreach(buildings) &&
            Count(counts,Granary)>0 && Count(counts,Market)>0 && Count(counts,Stockpile)>0 &&
            (hud->total_food>=35 || wartimeLeanFearFood)) {
            if(ManageFrontierFearPosture(tick,hud,own,buildings,board))return;
            if(hud->total_food>=35 && ManageFrontierReligion(tick,hud,own,buildings,board))return;
        }
        bool stockpileSaturatedIron = frontierName != null && StockpileSaturatedForIron(hud);
        int foodProducers = Count(counts,Orchard) + Count(counts,DairyFarm) + Count(counts,WheatFarm) + Count(counts,Hunter);
        var priorities = buildPlans.Where(p => Count(counts,p.Type) < LayerGoal(p,FrontierSupplyGoal(p,p.Goal+ExtraCapacity(p),hud),own))
            .Where(p=>EstateBuildReady(p,hud) && WorkforceMayBuild(p,hud) && FrontierBuildAllowed(p,hud) && StoneIndustryAffordable(p,hud) && (p.Type!=EngineersGuild || CanBuildEngineersGuild(tick,hud,own)))
            .Where(p=>p.Type!=Garden || peaceMinutes>0 && tick>9000 && hud->gold>550)
            .Where(p=>p.Type!=OxTether || Count(counts,Quarry)>0)
            .Where(p=>p.Type!=Bakery || Count(counts,Mill)>0 || hud->resources[GoodFlour]>3 || (FrontierEconomyActive && FrontierBakeryAllowedWithoutMill()))
            .Where(p=>p.Type!=Mill || Count(counts,WheatFarm)>0 || (FrontierEconomyActive && FrontierMillAllowedByBreadPlan()) || hud->resources[GoodWheat]>0)
            .Where(p => p.Type != Hovel || (frontierName!=null ? housingReady : hud->housing_cap-hud->population<12))
            .OrderBy(p => needsGranary && p.Type==Granary ? -3 : crowded && p.Type==Hovel ? -2 : (crowded && hud->resources[GoodWood]<6 || stockpileSaturatedIron) && p.Type==Stockpile ? -1 : peaceFortifyP1 && Count(counts,p.Type)==0 && (p.Type==StoneBarracks || p.Type==MercenaryPost || p.Type==Armoury || p.Type==EngineersGuild) ? -1 : Count(counts,p.Type) == 0 && (p.Type==Granary || p.Type==Market || p.Type==MercenaryPost) ? 0 : 1)
            .ThenBy(p => frontierName!=null && workforce.FirstFoodOrTimber(p.Type) ? 0 : 1)
            .ThenBy(p => IsPriorityFirstFletcherWindow(hud) &&
                ((p.Type==Armoury && Count(counts,Armoury)==0) ||
                 (p.Type==Fletcher && Count(counts,Armoury)>0 && Count(counts,Fletcher)==0)) &&
                tick-Count(lastTrial,p.Type)>=120 ? 0 : 1)
            .ThenBy(p => EarlyQuarryBuildPriority(frontierName!=null, frontierStone, p.Type,
                Count(counts,Granary), Count(counts,Market), Count(counts,Stockpile), Count(counts,Woodcutter),
                foodProducers, Count(counts,Quarry), Count(counts,OxTether), hud->resources[GoodWood],
                hud->peasants_available_for_troops, tick, Count(lastTrial,p.Type)))
            .ThenBy(p => peaceBoomP0 && FrontierEconomyActive && frontierIron && p.Type==IronMine &&
                frontierIronCrop.ShouldBuildIronMine &&
                Count(counts,IronMine)<Math.Min(3,Math.Max(2,frontierIronCrop.TargetIronMines)) &&
                tick-Count(lastTrial,p.Type)>=150 ? 0 : 1)
            .ThenBy(p => FrontierEconomyActive && peaceActive && p.Type==Inn && Count(counts,Inn)==0 &&
                tick-Count(lastTrial,p.Type)>=150 && hud->resources[GoodWood]>=20 ? 0 : 1)
            .ThenBy(p => FrontierFoodBuildPriority(p.Type, hud))
            .ThenBy(p => FrontierEconomyActive && frontierIron && p.Type==IronMine &&
                (EconomyPolicy.CanBuildCoreIronMine(frontierIron,Count(counts,IronMine),hud->resources[GoodWood],hud->total_food,frontierThreat) ||
                 frontierIronCrop.ShouldBuildIronMine) &&
                Count(counts,IronMine)<Math.Min(2,Math.Max(1,frontierIronCrop.TargetIronMines)) &&
                tick-Count(lastTrial,p.Type)>=150 ? 0 : 1)
            .ThenBy(p => FrontierEconomyActive && Count(counts,Inn)>0 &&
                ((p.Type==Brewer && Count(counts,Brewer)<frontierAleDecision.TargetBreweries) ||
                 (p.Type==HopsFarm && Count(counts,HopsFarm)<frontierAleDecision.TargetHopsFarms)) &&
                tick-Count(lastTrial,p.Type)>=150 ? 0 : 1)
            .ThenBy(p => frontierName!=null && p.Type==Fletcher && Count(counts,Armoury)>0 &&
                hud->resources[GoodWood]>=80 && RangedWeaponsDepleted(hud) &&
                tick-Count(lastTrial,p.Type)>=120 ? 0 : 1)
            .ThenBy(p => Count(lastTrial,p.Type) + Count(counts,p.Type) * 32);
        foreach (var p in priorities)
        {
            bool initialRecruit = CopperNeedsInitialRecruitSite(p.Type);
            if (initialRecruit && settlementRequests.Values.Any(request => request.InitialRecruit)) continue;
            if(frontierName!=null && p.Type==StoneBarracks) {
                // The barracks costs 15 stone and takes no timber.
                if(hud->resources[GoodStone]<15 || HasObservedLayerBreach(buildings))continue;
            } else if (!BuildLoopWoodAffordable(frontierName!=null, p.Type, MapperWoodCost(p.Building.Mapper), hud->resources[GoodWood])) continue;
            int attempt = Count(trials,p.Type);
            int radius = Math.Min(p.Radius + growthStage*10, 12 + attempt / 3);
            // Find room for a first barracks even after housing fills the keep approaches.
            if(FrontierEconomyActive && p.Type==StoneBarracks && Count(counts,StoneBarracks)==0)
                radius=Math.Min(54,18+attempt/2);
            int x = home.X + placement.Next(-radius, radius + 1);
            int y = home.Y + placement.Next(-radius, radius + 1);
            lastTrial[p.Type] = tick;
            trials[p.Type] = attempt + 1;
            if (initialRecruit) {
                var site = FindInitialRecruitSite(p,hud->game_time,radius,own,buildings);
                if (site == null) {
                    EstateBuildMiss(p,tick,hud,"no clear initial recruiting footprint with dry keep access");
                    continue;
                }
                if (TryFrontierSettlementBuild(p,tick,hud,own,board,site.X,site.Y,site.Reason +
                    ", initial recruiting 10x10, obstructed rim tiles " + site.RimObstructions,true)) return;
                continue;
            }
            if (CopperOrchardPlacement(p.Type)) {
                string why;
                if (!FindCopperOrchardSite(p,hud->game_time,own,buildings,out x,out y,out why,hud->gold)) {
                    EstateBuildMiss(p,tick,hud,"no clear fertile orchard site linked to an owned granary");
                    continue;
                }
                if (TryFrontierSettlementBuild(p,tick,hud,own,board,x,y,why)) return;
                continue;
            }
            if (frontierName != null && IsFertileFarm(p.Type)) {
                string why;
                if (!FindFrontierFarmSite(p,hud->game_time,own,buildings,out x,out y,out why,hud->gold)) {
                    EstateBuildMiss(p,tick,hud,"no clear fertile "+p.Name+" site linked to an owned storehouse");
                    continue;
                }
                if (TryFrontierSettlementBuild(p,tick,hud,own,board,x,y,why)) return;
                continue;
            }
            if (frontierName != null && p.Type == Woodcutter) {
                string why;
                if (!FindFrontierWoodcutterSite(p,tick,hud->game_time,own,buildings,out x,out y,out why)) {
                    EstateBuildMiss(p,tick,hud,"no clear woodcutter site near reachable standing timber");
                    continue;
                }
                if (TryFrontierSettlementBuild(p,tick,hud,own,board,x,y,why)) return;
                continue;
            }
            if (CopperInnPlacement(p.Type)) {
                string why;
                if (!FindCopperInnSite(p,own,buildings,out x,out y,out why)) {
                    EstateBuildMiss(p,tick,hud,"no clear 5x5 inn site with dry keep approach");
                    continue;
                }
                if (TryFrontierSettlementBuild(p,tick,hud,own,board,x,y,why)) return;
                continue;
            }
            if (p.Type==Stockpile) {
                var stockpileSites = RankedStockpileExpansionSites(own,buildings,hud->game_time);
                string missWhy = "no clear adjacent stockpile expansion site";
                foreach (var pad in stockpileSites) {
                    int sx = pad.X, sy = pad.Y;
                    if (!LayerPlacement(p,buildings,ref sx,ref sy)) { missWhy = "no suitable castle service site"; continue; }
                    if (!GameWorld.ContainsCoordinate(sx,sy) || StrictStockpileWallBlocked(sx,sy)) {
                        missWhy = "site outside buildable bounds or reserved"; continue;
                    }
                    var sGround = layerTerrain(sx,sy);
                    if (sGround.structure_layer!=0 || FrontierMineralReserved(p.Type,sx,sy)) {
                        missWhy = "site occupied or reserved for minerals"; continue;
                    }
                    if (frontierName!=null) {
                        string why;
                        if (!EstatePlacement(p,own,buildings,sx,sy,sGround,out why)) { missWhy = why; continue; }
                        if (TryFrontierSettlementBuild(p,tick,hud,own,board,sx,sy,why)) {
                            TrackLayerServiceRequest(tick,p,buildings,hud,sx,sy);
                            return;
                        }
                        missWhy = null;
                        break;
                    }
                    // Ordinary Captain builds discard native status; skip cursors still cooling down
                    // and apply a cooldown after submission so silent refusals wait/rotate cleanly.
                    int retryUntil;
                    if (stockpileSiteRetryAfter.TryGetValue(EstateCell(sx,sy), out retryUntil) && hud->game_time < retryUntil)
                        continue;
                    stockpileSiteRetryAfter[EstateCell(sx,sy)] = hud->game_time + 600;
                    playerOrders.Build(p.Building, sx, sy);
                    TrackLayerServiceRequest(tick,p,buildings,hud,sx,sy);
                    return;
                }
                if (frontierName!=null && missWhy!=null) {
                    lastStockpileExpansionFailed = true;
                    EstateBuildMiss(p,tick,hud,missWhy);
                }
                continue;
            }
            if(p.Type==OxTether) {
                if(frontierName!=null) {
                    if(!FrontierOxSite(p,own,buildings,ref x,ref y)) {
                        EstateBuildMiss(p,tick,hud,"no accessible ox tether site near a quarry with a vacancy");
                        continue;
                    }
                } else {
                    var quarries=own.Where(z=>z.Type==Quarry).ToList();
                    var quarry=quarries[placement.Next(quarries.Count)];
                    x=quarry.X+placement.Next(-6,12); y=quarry.Y+placement.Next(-6,12);
                }
            }
            bool resourceSite=frontierName!=null && p.Type==Woodcutter ?
                EstateTimberSite(p,tick,attempt,ref x,ref y) : ResourceSite(p,attempt,buildings,ref x,ref y);
            if(!resourceSite || !LayerPlacement(p,buildings,ref x,ref y)) {
                if(frontierName!=null)EstateBuildMiss(p,tick,hud,"no suitable resource or castle service site");
                continue;
            }
            if (!GameWorld.ContainsCoordinate(x,y) || Reserved(x,y) || reservedOuter!=null && reservedOuter.Reserved(x,y) ||
                StockpileExpansionBlocked(p.Type,x,y,buildings) ||
                FootprintHitsPlannedStairPad(p.Type,x,y) ||
                FootprintOverlapsInFlightSettlement(p.Type,x,y) ||
                IsSettlementSiteRejected(p.Type,x,y,hud->game_time)) {
                if(frontierName!=null)EstateBuildMiss(p,tick,hud,"site outside buildable bounds or reserved");
                continue;
            }
            var ground=(layerTerrain ?? Terrain)(x,y);
            if (ground.structure_layer!=0 || (IsFertileFarm(p.Type) && ground.town_oasis==0) ||
                FrontierMineralReserved(p.Type,x,y)) {
                if(frontierName!=null)EstateBuildMiss(p,tick,hud,"site occupied, unfertile or reserved for minerals");
                continue;
            }
            if(frontierName!=null) {
                string why;
                if(p.Type==Quarry || p.Type==OxTether || p.Type==IronMine) {
                    if(!StoneHaulPreSubmitValid(p,own,buildings,x,y,ground,out why)) {
                        EstateBuildMiss(p,tick,hud,why);
                        continue;
                    }
                } else if(!EstatePlacement(p,own,buildings,x,y,ground,out why)) {
                    EstateBuildMiss(p,tick,hud,why);
                    continue;
                }
                if(TryFrontierSettlementBuild(p,tick,hud,own,board,x,y,why)) {
                    TrackLayerServiceRequest(tick,p,buildings,hud,x,y);
                    return;
                }
                continue;
            }
            playerOrders.Build(p.Building, x, y);
            TrackLayerServiceRequest(tick,p,buildings,hud,x,y);
            return;
        }
    }
    private void Economy(int tick, E.PlayStateReturnData* hud)
    {
        int emergencyFoodSpent=0;
        bool boughtEmergencyFood=TryEmergencyBuyFrontierFood(tick,hud,PendingGoldDebits(hud->game_time),ref emergencyFoodSpent);
        if (!boughtEmergencyFood) {
            if (TryTimberImport(tick,hud)) return;
            if (FundLayerServices(tick,hud)) return;
            if (TradeFrontierStone(tick,hud)) return;
        }
        if (RunFrontierEconomy(tick,hud)) return;
        if (Count(counts,Market) == 0) return;
        int wood=hud->resources[GoodWood],gold=hud->gold;
        // Each stockpile pad holds one kind of material. Clear unused trade
        // goods so newly purchased stone and construction timber can arrive.
        bool timberShortage=frontierName!=null && wood<16 && hud->housing_cap-hud->population<6;
        if((shared!=null && !enclosed || growthStage>0 || timberShortage) && (hud->resources[GoodStone]<10 || wood<16)) {
            if(frontierName==null ? (Count(counts,Brewer)==0 && hud->resources[GoodHops]>0) : CanSellFrontierRawHops(hud,false)) {
                playerOrders.Sell(Goods.STORED_RAW_HOPS);
                lastHopsSellClock=hud->game_time;
                hasHopsSellClock=true;
            }
            if(hud->resources[(int)Goods.STORED_PITCH_RAW]>0) playerOrders.Sell(Goods.STORED_PITCH_RAW);
        }
        if(BuildForRush && tick>7000 && tick<28000 && opponents.Count>=3 && gold<130) {
            if(hud->resources[GoodStone]>=5) playerOrders.Sell(Goods.STORED_STONE_BLOCKS);
            if(wood>4) playerOrders.Sell(Goods.STORED_WOOD_PLANKS);
            for(int good=GoodBows;good<=GoodMetalArmour;good++) if(hud->resources[good]>=5) playerOrders.Sell((Goods)good);
            if(hud->resources[GoodBread]>=30) playerOrders.Sell(Goods.STORED_FOOD_BREAD);
        }
        if(StockCrossbows && Count(counts,Armoury)>0) {
            int crossbows=hud->resources[GoodCrossbows], leather=hud->resources[GoodLeatherArmour];
            if(hud->resources[GoodBows]>=5) playerOrders.Sell(Goods.STORED_BOWS);
            if(specialty==FrontierLords.Specialty.Armour && hud->resources[GoodMetalArmour]>0 && hud->resources[GoodPikes]<5 && gold>300) playerOrders.Buy(Goods.STORED_PIKES);
            if(gold>850 && crossbows<45 && leather>=crossbows) playerOrders.Buy(Goods.STORED_CROSSBOWS);
            if(gold>850 && leather<45 && hud->resources[GoodLeatherArmour]<hud->resources[GoodCrossbows]) playerOrders.Buy(Goods.STORED_LEATHER_ARMOUR);
        }
        if(frontierName!=null)ExportFrontierSurplus(hud);
        if(frontierName==null && hud->resources[GoodIron]>=(forgingForTeam ? 20 : 5))playerOrders.Sell(Goods.STORED_IRON_INGOTS);
        bool supportingRepairs=allyDefenses.Values.Any(ally=>ally.Helping);
        int stoneReserve=supportingRepairs ? 50 : shared!=null && !enclosed ? 25 : openStart?15:4;
        if(frontierName==null) {
            if(growthStage>0 && hud->resources[GoodStone]<16 && gold>300 && tick%150==0) playerOrders.Buy(Goods.STORED_STONE_BLOCKS);
            else if(hud->resources[GoodStone]>stoneReserve)playerOrders.Sell(Goods.STORED_STONE_BLOCKS);
            else if(supportingRepairs && hud->resources[GoodStone]<40 && gold>700 && hud->total_food>=25 && tick%300==0)
                playerOrders.Buy(Goods.STORED_STONE_BLOCKS);
        }
        bool boughtEmergencyWood=false;
        if(frontierName!=null) {
            var score=(readScore ?? GameWorld.ReadScore)();
            ObserveLocalWoodProduction(hud->game_time,score.wood_produced[seat]);
            bool missingGranary=hadGranary && Count(counts,Granary)==0;
            bool essentialWoodNeeded=NeedsEssentialOpeningWoodBuilding(hud);
            bool woodStagnant=IsLocalWoodStagnant(hud->game_time,wood);
            if(wood>=EmergencyWoodRecoverTarget || !woodStagnant || !essentialWoodNeeded)
                emergencyWoodTopUpActive=false;
            int breadQuote=GoodBuyQuote(hud,Goods.STORED_FOOD_BREAD);
            int woodQuote=GoodBuyQuote(hud,Goods.STORED_WOOD_PLANKS);
            int pendingDebits=PendingGoldDebits(hud->game_time)+emergencyFoodSpent;
            if(ShouldEmergencyBuyFrontierWood(true,Count(counts,Stockpile)>0,missingGranary,
                wood,gold,hud->total_food,breadQuote,woodQuote,pendingDebits,
                essentialWoodNeeded,woodStagnant,emergencyWoodTopUpActive)) {
                emergencyWoodTopUpActive=true;
                int starvationReserve=hud->total_food<20 ? Math.Max(40,breadQuote) : 0;
                boughtEmergencyWood=TryBuyFrontierGoods(hud,Goods.STORED_WOOD_PLANKS,starvationReserve,true);
            }
        }
        int wartimeBreadFloor=WartimeBreadEmergencyCashFloor(hud);
        int ecoAvailGold=gold-PendingGoldDebits(hud->game_time)-emergencyFoodSpent;
        if(boughtEmergencyWood) { }
        else if(timberShortage && gold>70 && (wartimeBreadFloor==0 || ecoAvailGold-GoodBuyQuote(hud,Goods.STORED_WOOD_PLANKS)>=wartimeBreadFloor)) playerOrders.Buy(Goods.STORED_WOOD_PLANKS);
        else if(frontierName==null && wood>(supportingRepairs?55:openStart || tick<8000?40:22))playerOrders.Sell(Goods.STORED_WOOD_PLANKS);
        else if(wood<(openStart?18:20) && gold>(openStart?(tick<16500?2200:290):(tick<8000?220:320)) && (wartimeBreadFloor==0 || ecoAvailGold-GoodBuyQuote(hud,Goods.STORED_WOOD_PLANKS)>=wartimeBreadFloor))playerOrders.Buy(Goods.STORED_WOOD_PLANKS);
        if(frontierName==null && hud->resources[GoodBread]>(openStart?45:70))playerOrders.Sell(Goods.STORED_FOOD_BREAD);
        if(frontierName==null && hud->resources[GoodFruit]>(openStart?30:50))playerOrders.Sell(Goods.STORED_FOOD_FRUIT);
        if(Count(counts,Bakery)>0 && hud->resources[GoodFlour]<3 && gold>80 && (wartimeBreadFloor==0 || ecoAvailGold-GoodBuyQuote(hud,Goods.STORED_FLOUR)>=wartimeBreadFloor))playerOrders.Buy(Goods.STORED_FLOUR);
        if(!boughtEmergencyFood && hud->total_food<(openStart?24:18) && gold>(openStart?35:31))playerOrders.Buy(Goods.STORED_FOOD_BREAD);
        int warReserve=frontierName!=null && peaceMinutes>=10 ? Math.Min(1200,300+opponents.Count*200) : 0;
        if(hud->resources[GoodCheese]<(openStart?4:3) && gold>Math.Max(warReserve,openStart?750:135))playerOrders.Buy(Goods.STORED_FOOD_CHEESE);
        if(!openStart && hud->resources[GoodMeat]<3 && gold>Math.Max(warReserve,220))playerOrders.Buy(Goods.STORED_FOOD_MEAT);
        if(frontierName!=null)SetFrontierTax(tick,hud);
        else {
            int tax=hud->popularity<62?3:hud->popularity>=82?10:6;
            if(peaceMinutes>0 && peaceEndClock-hud->game_time<6500 && (gold>200 || hud->popularity<78))
                tax=StockCrossbows && !peaceActive && tick-peaceEndTick>=8500
                    ? (hud->popularity<65 ? 3 : hud->popularity>=83 ? 10 : 6) : 1;
            if(BuildForRush) tax=hud->popularity<65 ? 3 : hud->popularity>=83 ? 11 : 5;
            if (hud->tax_rate!=tax && tick>=nextTax && orderPhase==0 && drawing==null) {
                playerOrders.OpenKeep(home);
                proposedTax=tax;closeKeep=tick+5;nextTax=tick+300;
            }
        }
        if (!hasEconomy && hud->population >= 15 && Count(counts,Woodcutter) >= 2 && hud->total_food > 0)
        {
            hasEconomy = true;
            Log(tick, "Economy established: housing, food, market and working population.");
        }
    }
    public void Step(int tick, E.PlayStateReturnData* hud, Battlefield board, int* selected)
    {
#if HEADLESS_LOCKSTEP
        FlushFrontierWalls(tick);
#endif
        ObserveCopperRecruitPlacement(hud,board);
        if(frontierName!=null) {
            ObserveReplayEconomy(hud);
            bool awaitFirst=frontierName=="The Copper Rider" && regularHireRequested && !firstRegularHireObserved && hud->game_time<=regularHireWindowEnd;
            bool awaitDebit=pendingHireGold>0 && hud->game_time<=pendingHireExpires;
            if(awaitFirst || awaitDebit) {
                var score=GameWorld.ReadScore();
                ObserveRegularHireCompletion(hud->game_time,score.troops_produced[seat]);
            } else if(pendingHireGold>0 && hud->game_time>pendingHireExpires) {
                ObserveRegularHireCompletion(hud->game_time,pendingHireBaseTroops);
            }
        }
        if(peaceActive && hud->game_time>=peaceEndClock) {
            peaceActive=false;
            openStart=frontierName==null && !prebuilt;
            peaceEndTick=tick;
            // P2-Unlock: immediately unlock recruitment and tower roof staffing on the first legal war tick.
            nextFrontierHire=0;
            nextLayerStaff=0;
            if(home!=null) Review(tick,hud,board.Buildings().Where(b=>b.Owner==seat).ToList(),board.Army(),"Peace ended");
        }
        if(closeKeep>0) {
            if(tick==closeKeep-4) playerOrders.SetTax(home,proposedTax);
            if(tick>=closeKeep) {
                playerOrders.CloseKeep();
                closeKeep=0;
            }
            return;
        }
        if(AdvanceFrontierMoat(tick) || RunWorkshopOrder(tick,hud) || AdvanceSiegePlacement(tick,hud))return;
        if (orderPhase > 0) AdvanceOrder(tick, hud, selected);
        if (drawing!=null) DrawWall();
        if (tick < 50 || tick % 10 != 0) return;
        var buildings = board.Buildings();
        var own = buildings.Where(b => b.Owner == seat).ToList();
        if(home==null || (opponents.Count>1 && tick%100==0) || enemy==null) {
            bool first=home==null || enemy==null;
            home=own.FirstOrDefault(b=>IsKeep(b.Type));
            if(home==null) return;
            enemy=buildings.Where(b=>Opposes(b.Owner) && hud->lord_alive[b.Owner-1]!=0 && IsKeep(b.Type))
                .OrderByDescending(b=>b.Owner==frontierTarget).ThenBy(b=>Math.Max(Math.Abs(b.X-home.X),Math.Abs(b.Y-home.Y))).ThenBy(b=>b.Owner).FirstOrDefault();
            if(enemy==null) return;
            if(first) Log(tick, "Keep locations " + home.X + "," + home.Y + " and " + enemy.X + "," + enemy.Y);
        }
        if(frontierName!=null && !loggedEstateOwner) {
            if(home.Owner!=seat || playerOrders.LocalSeat!=seat)
                throw new InvalidDataException("Frontier work requires the controller's own keep and order seat.");
            Log(tick,"Estate authority confirmed for seat "+seat+", keep "+home.Id+
                " owned by seat "+home.Owner+" at native "+hud->game_time+".");
            loggedEstateOwner=true;
        }
        ownGranary = own.FirstOrDefault(b => b.Type == Granary);
        SurveyFrontierSettlement(tick,hud,board,own,buildings);
        SurveyWorkforce(tick,hud,board,own);
        if(CheckFletcher(tick,own,hud))return;
        if (orderPhase == 0) Build(tick, hud, own, buildings, board);
        if(tick%50==0)SurveyFrontierMarket(own,hud);
        TeamSupplies(tick,hud,buildings);
        if (tick % 50 == 0) Economy(tick, hud);
        if(closeKeep>0) return;
        if (tick % 50 == 0) {
            var figures=board.Army(true);
            if(frontierName!=null) frontierLord=figures.FirstOrDefault(u=>u.Owner==seat && u.Type==LordChimp);
            if(openStart) openTarget=figures.Where(u=>Opposes(u.Owner) && u.Type==LordChimp).OrderByDescending(u=>u.Owner==frontierTarget).ThenBy(u=>u.Owner).FirstOrDefault();
            enemyLord=figures.FirstOrDefault(u=>u.Owner==enemy.Owner && u.Type==LordChimp);
            // Steam releases the starting army at the end of peace. Some local
            // replicas expose starting pieces earlier than the online player can use them.
            var troops=OnlineBuildUp ? new List<Soldier>() : figures.Where(u=>u.Type!=LordChimp).ToList();
            observedEnemyTroops=troops.Where(u=>Opposes(u.Owner) && !IsNonCombatSupportUnit(u.Type)).ToList();
            observedAllEnemyUnits=OnlineBuildUp ? new List<Soldier>() : figures.Where(u=>Opposes(u.Owner)).ToList();
            observedOwnTroops=OnlineBuildUp ? new List<Soldier>() : figures.Where(u=>u.Owner==seat).ToList();
            ManageFrontierGates(tick,figures,buildings,board);
            if(tick>=nextReview) {
                Review(tick,hud,own,troops,peaceActive ? "Build-up" : "At war");
                nextReview=tick+6000;
            }
            ReadArmies(troops);
            if(frontierName!=null) SurveyFrontierArmy(tick,troops,buildings);
            if(frontierName==null || frontierLeader || (LocalDirectorEnabled && councilFile==null)) WarRoom(tick,hud,buildings,troops);
            ShareFrontierPlan(tick);
            Tactics(tick,troops,buildings,hud);
        }
        if(!peaceActive) Recruit(tick, hud);
        int army = ObserveArmy(hud);
        if (tick - lastSummary >= 5000) {
            Log(tick, String.Format("Population {0}/{1}, food {2}, gold {3}, army {4}, popularity {5}", hud->population,hud->housing_cap,hud->total_food,hud->gold,army,hud->popularity));
            lastSummary = tick;
        }
    }
    public int ObserveArmy(E.PlayStateReturnData* hud)
    {
        if(OnlineBuildUp)return 0;
        int army = 0;
        for (int i=1; i<34; i++) army += hud->troop_counts[i];
        highestArmy = Math.Max(highestArmy, army);
        return army;
    }
    public void Capture(int tick, E.PlayStateReturnData* hud, Battlefield board)
    {
        if (lastCapture == tick) return;
        SetRecordingClock(tick,hud->game_time);
        lastCapture = tick;
        var forts=board.Buildings().Where(b=>b.Owner>=1 && b.Owner<=8 && replayWorldPublisher).ToList();
        var employers=new Dictionary<uint,int>();
        var staffing=board.WorkplaceStaff(forts,employers);
        var workers=replayWorldPublisher ? RecordWorkers(board,forts,employers) : new List<long[]>();
        var army=replayWorldPublisher ? board.Army(true).Where(u=>u.Owner>=1 && u.Owner<=8 && !(OnlineBuildUp && u.Type!=LordChimp)) : Enumerable.Empty<Soldier>();
        // Sparse world checkpoints remain readable by older viewers. Tactical
        // motion is stored once as bounded keyframes and deltas by the publisher.
        if(frames.Count>=600) {
            for(int index=frames.Count-2;index>0;index-=2)frames.RemoveAt(index);
        }
        frames.Add(new {tick,nativeTick=hud->game_time,worldRecorded=replayWorldPublisher,population=hud->population,housing=hud->housing_cap,idlePeasants=hud->peasants_available_for_troops,
            popularity=hud->popularity,taxAmount=hud->tax_amount,food=hud->total_food,gold=hud->gold,
            buildings=forts.Select(b=>new[]{b.Owner,b.Type,b.X,b.Y}).ToArray(),
            buildingStates=forts.Select(b=>new long[]{b.Owner,b.Type,b.X,b.Y,b.Id,b.Health,staffing[b.Id][0],staffing[b.Id][1],staffing[b.Id][2],b.MaxHealth,b.Serial,
                hud->have_building_stats!=0 && hud->in_structure==b.Id && hud->in_structure_type==b.Type && b.Owner==seat && staffing[b.Id][0]!=1
                    ? (int)hud->production_no_resources : -1}).ToArray(),
            workerStates=workers,
            troops=army.Select(u=>new long[]{u.Owner,u.Type,u.X,u.Y,u.Serial}).ToArray()});
    }
    private readonly Dictionary<int,int> eliminated=new Dictionary<int,int>();
    private string[] players;
    public bool ObserveResult(int tick,E.PlayStateReturnData* hud,E.multiplayer_stats_export* score,string[] names,int rivals)
    {
        if(players==null) players=names.Take(rivals+1).ToArray();
        for(int id=1;id<=players.Length;id++) {
            if(hud->lord_alive[id-1]!=0 || score->time_lord_killed[id]<=0 || eliminated.ContainsKey(id)) continue;
            eliminated[id]=tick;
            Log(tick,players[id-1]+" eliminated.");
        }
        return eliminated.ContainsKey(seat) || opponents.All(id=>eliminated.ContainsKey(id));
    }
    public void Finish(int tick, int seed, E.PlayStateReturnData* hud, E.multiplayer_stats_export* score, string path, bool stopped,int goldPerSeat)
    {
        SetRecordingClock(tick,hud->game_time);
        if(recordMatch)ObserveReplayEconomy(hud,true);
        bool won=opponents.All(id=>eliminated.ContainsKey(id)) && !eliminated.ContainsKey(seat);
        string actor=frontierName ?? "Captain";
        string outcome=won ? actor+" victorious" : eliminated.ContainsKey(seat) ? actor+" defeated" : stopped ? "Stopped by player" : "Reached time limit";
        var scores=new List<object>();
        int enemyRecruits=0,enemyLosses=0;
        for(int id=1;id<=opponents.Count+1;id++) {
            if(id!=seat) {enemyRecruits+=score->troops_produced[id];enemyLosses+=score->buildings_lost[id];}
            scores.Add(new {seat=id,name=players==null ? null : players[id-1],team=score->teams[id],alive=hud->lord_alive[id-1]!=0,
                winner=score->winners[id],deathMonth=score->time_lord_killed[id],eliminationTick=Count(eliminated,id),lordKills=score->lords_killed[id],
                recruits=score->troops_produced[id],buildingsLost=score->buildings_lost[id]});
        }
        Log(tick,String.Format("{0}. Troops recruited {1} vs {2}. Buildings lost {3} vs {4}.",outcome,score->troops_produced[seat],enemyRecruits,score->buildings_lost[seat],enemyLosses));
        if (path.Length > 0) File.WriteAllText(path, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
            schemaVersion=3,matchId=replayMatchId,clock="steps",nativeTick=replayNativeTick,clockMap=replayClockMap.ToArray(),
            battlefieldSeat=replayBattlefieldSeat,mapInfo=RecordingMapInfo(),terrain=ReplayTerrainPayload(),tactical=ReplayTacticalPayload(),economy=ReplayEconomyPayload(),
            map=mapName, seed,tick,outcome,scores,advicePlans,goldPerSeat,prebuilt,peaceMinutes,peaceEndTick,reviews,economyEstablished=hasEconomy, siegeSeen, siegeRepelled, counterOrdered, counterArrived,
            captainRecruited=score->troops_produced[1], wardenRecruited=score->troops_produced[2], peakArmy=highestArmy,
            captainBuildingsLost=score->buildings_lost[1], wardenBuildingsLost=score->buildings_lost[2],
            foodProduced=score->food_produced[1], woodProduced=score->wood_produced[1], ironProduced=score->iron_produced[1],
            peakThreat, lastDispatchSize=dispatched, recordingSeat=seat, fortificationArt, workerLabels, workerTypes, masonryChanges, events, frames, constructionChanges, formationOrders, guardMusters, productionGoals, castleLayerChanges, castleServiceChanges }));
    }
}
