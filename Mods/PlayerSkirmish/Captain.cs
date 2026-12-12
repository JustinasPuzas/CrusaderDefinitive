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
    private readonly int seat;
    private readonly HashSet<int> opponents;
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

    private void Review(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Soldier> army,string stage)
    {
        var fighters=army.Where(u=>u.Owner==seat && u.Type!=30 && u.Type!=31 && u.Type!=32 && u.Type!=60).ToList();
        int guards=fighters.Count(u=>u.Distance(home.X,home.Y)<=12);
        reviews.Add(new {tick,stage,clock=hud->game_time,population=hud->population,housing=hud->housing_cap,
            gold=hud->gold,food=hud->total_food,tax=hud->tax_rate,wood=hud->resources[2],iron=hud->resources[6],
            ironMines=own.Count(b=>b.Type==5),bakeries=own.Count(b=>b.Type==17),
            wheat=hud->resources[9],flour=hud->resources[16],idlePeasants=hud->peasants_available_for_troops,
            netPopularity=hud->upcoming_total_popularity,popularity=hud->popularity,taxPenalty=hud->tax_popularity,innBonus=hud->inn_coverage_popularity,taxAmount=hud->tax_amount,
            crossbows=hud->resources[18],leather=hud->resources[23],dairies=own.Count(b=>b.Type==33),tanners=own.Count(b=>b.Type==16),
            stone=hud->resources[4],stoneTarget=frontierStoneTarget,quarries=own.Count(b=>b.Type==20),oxTethers=own.Count(b=>b.Type==4),
            outerLookouts=own.Count(b=>b.Type==74 && curtain!=null && curtain.Any(p=>p.Mapper==110 && !p.KeepPost && SupportDistance(p.X,p.Y,b.X,b.Y)<=3)),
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
    private static readonly Plan[] armedPlans=plans.TakeWhile(p=>p.Type!=66).Concat(weapons).Concat(plans.SkipWhile(p=>p.Type!=66)).ToArray();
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
        if(p.Type!=5 && p.Type!=20 && p.Type!=32 && p.Type!=30 && p.Type!=33) return true;
        List<int> cells;
        if(!deposits.TryGetValue(p.Type,out cells)) {
            cells=new List<int>();
            int stride=frontierName!=null && (p.Type==5 || p.Type==20)?1:2;
            for(int dx=-p.Radius;dx<=p.Radius;dx+=stride) for(int dy=-p.Radius;dy<=p.Radius;dy+=stride) {
                if(!GameWorld.ContainsCoordinate(home.X+dx,home.Y+dy))continue;
                var t=frontierName!=null ? mineralTerrain(home.X+dx,home.Y+dy) : Terrain(home.X+dx,home.Y+dy);
                bool fits=p.Type==5 ? t.town_iron>0 : p.Type==20 ? t.town_stone_value>0 : t.town_oasis>0;
                if(fits) cells.Add((home.X+dx)*800+home.Y+dy);
            }
            cells=cells.OrderBy(c=>Math.Abs(c/800-home.X)+Math.Abs(c%800-home.Y)).ToList();
            deposits[p.Type]=cells;
        }
        if(cells.Count==0) return false;
        if(frontierName!=null && (p.Type==20 || p.Type==5))return FrontierMineralSite(p,cells,buildings,ref x,ref y);
        int cell=cells[placement.Next(Math.Min(cells.Count,20+attempt*2))];
        x=cell/800; y=cell%800;
        if(frontierName==null) {
            x+=placement.Next(-1,2);
            y+=placement.Next(-1,2);
        }
        return true;
    }
    private void Build(int tick, E.PlayStateReturnData* hud, List<Building> own, List<Building> buildings, Battlefield board)
    {
        var buildPlans=FrontierEconomyActive ? FrontierBuildPlans() : BuildForRush ? openingPlans : StockCrossbows ? armedPlans : plans;
        if (forgingForTeam) buildPlans = buildPlans.Where(p => p.Type != 11).Concat(new[]{teamArmoury,teamArmourer}).ToArray();
        if(specialty==FrontierLords.Specialty.Armour && !forgingForTeam)
            buildPlans=buildPlans.Concat(new[]{teamArmourer}).ToArray();
        if(frontierName!=null) buildPlans=buildPlans.Concat(new[]{frontierGuild}).ToArray();
        foreach (var p in buildPlans)
        {
            int total = own.Count(b => b.Type == p.Type);
            if (total > Count(counts, p.Type))
                Log(tick, "Built " + p.Name + " (" + total + ")");
            counts[p.Type] = total;
        }
        if(Count(counts,19)>0)hadGranary=true;
        SurveyStoneSupply(tick,hud,own);
        if(recordMatch && tick%100==0)RecordProductionGoals(tick,buildPlans);
        ObserveCopperRecruitSites(own);
        bool estateReady=frontierName==null || FrontierCoreReady(hud);
        EnsureCastleLayers(tick,buildings);
        ObserveLayerServiceAttempts(tick,buildings,hud);
        ReconcileLayerSites(tick,buildings);
        RecordCastleLayers(tick,buildings);
        if(HasObservedLayerBreach(buildings) && BuildCurtain(tick,hud,own,buildings,false))return;
        if(BuildLayerServices(tick,hud,own,buildings,board))return;
        if(NeedsLayerRepair(buildings) && BuildCurtain(tick,hud,own,buildings,false))return;
        if(estateReady)LayerSurplusTowers(tick,hud,buildings);
        SyncFrontierWalls(tick,buildings);
        ReserveOuter(tick,buildings);
        if(shared==null && alliedLords.Count>0 && tick>=nextSharedSurvey && tick<=12000) {
            nextSharedSurvey=tick+2400;
            TrySharedCurtain(tick,buildings,hud);
        }
        if(curtain==null) ChooseLayout(tick);
        bool housingReady=frontierName!=null && CanPlanFrontierHousing(tick,hud);
        bool crowded=housingReady && hud->resources[2]>=5 &&
            SettlementBuildPolicy.NeedsHousing(hud->population,hud->housing_cap);
        if(estateReady && !crowded) {
            StartPeaceCurtain(tick,hud,buildings);
            if(FrontierGrowthReady(hud)) GrowFrontier(tick,hud,own,buildings);
        }
        bool buildCastle=shared!=null ? tick>=1200 && (peaceActive || threatCount<8) :
            !BuildForRush && tick>=12000 && hud->resources[4]>=10;
        if(frontierName!=null && Count(counts,19)>0 && Count(counts,26)>0 && tick>=2400 &&
            hud->resources[4]>=6 && (frontierEarlyPost==null || frontierEarlyPost.Any(s=>!s.Confirmed))) buildCastle=true;
        bool needsGranary=frontierName!=null && hadGranary && Count(counts,19)==0;
        bool optionalDefenseFunded = estateReady && LayerOptionalDefenseFunded(hud,own);
        if(optionalDefenseFunded && !needsGranary && !crowded && BuildFrontierResourcePerimeter(tick,hud,own,buildings))return;
        if(!needsGranary && !crowded && (NeedsLayerRepair(buildings) || buildCastle && estateReady || closeWorkforceThreat>=7) &&
            BuildCurtain(tick,hud,own,buildings,!estateReady)) return;
        if(optionalDefenseFunded && !needsGranary && !crowded && WidenFrontierWall(tick,hud,buildings))return;
        var priorities = buildPlans.Where(p => Count(counts,p.Type) < LayerGoal(p,FrontierSupplyGoal(p,p.Goal+ExtraCapacity(p)),own))
            .Where(p=>EstateBuildReady(p,hud) && WorkforceMayBuild(p,hud) && FrontierBuildAllowed(p,hud) && StoneIndustryAffordable(p,hud) && (p.Type!=24 || tick>=8000 && (hud->gold>750 || own.Any(b=>SupportsBallista(b)) && hud->gold>350)))
            .Where(p=>p.Type!=66 || peaceMinutes>0 && tick>9000 && hud->gold>550)
            .Where(p=>p.Type!=4 || Count(counts,20)>0)
            .Where(p=>p.Type!=17 || Count(counts,34)>0 || hud->resources[16]>3)
            .Where(p=>p.Type!=34 || Count(counts,30)>0)
            .Where(p => p.Type != Hovel || (frontierName!=null ? housingReady : hud->housing_cap-hud->population<12))
            .OrderBy(p => needsGranary && p.Type==19 ? -3 : crowded && p.Type==1 ? -2 : crowded && p.Type==10 && hud->resources[2]<6 ? -1 : Count(counts,p.Type) == 0 && (p.Type==19 || p.Type==26 || p.Type==8) ? 0 : 1)
            .ThenBy(p => frontierName!=null && workforce.FirstFoodOrTimber(p.Type) ? 0 : 1)
            .ThenBy(p => FrontierEconomyActive && peaceActive && p.Type==22 && Count(counts,22)==0 &&
                tick-Count(lastTrial,p.Type)>=150 && hud->resources[2]>=20 ? 0 : 1)
            .ThenBy(p => Count(lastTrial,p.Type) + Count(counts,p.Type) * 32);
        foreach (var p in priorities)
        {
            bool initialRecruit = CopperNeedsInitialRecruitSite(p.Type);
            if (initialRecruit && settlementRequests.Values.Any(request => request.InitialRecruit)) continue;
            if(frontierName!=null && p.Type==9) {
                // The barracks costs 15 stone and takes no timber.
                if(hud->resources[4]<15 || HasObservedLayerBreach(buildings))continue;
            } else if (hud->resources[2] < 5 && p.Type != 19 && (frontierName==null || p.Type!=10)) continue;
            int attempt = Count(trials,p.Type);
            int radius = Math.Min(p.Radius + growthStage*10, 12 + attempt / 3);
            // Find room for a first barracks even after housing fills the keep approaches.
            if(FrontierEconomyActive && p.Type==9 && Count(counts,9)==0)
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
                    ", initial recruiting 5x5, obstructed rim tiles " + site.RimObstructions,true)) return;
                continue;
            }
            if (CopperOrchardPlacement(p.Type)) {
                string why;
                if (!FindCopperOrchardSite(p,own,buildings,out x,out y,out why)) {
                    EstateBuildMiss(p,tick,hud,"no clear fertile orchard site linked to an owned granary");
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
            if (p.Type==10) {
                var piles=own.Where(z=>z.Type==10).ToList();
                if(piles.Count==0) continue;
                var adjacent=piles[placement.Next(piles.Count)];
                int offset=placement.Next(2)==0 ? -4 : 4;
                x=adjacent.X+(attempt%2==0 ? offset : 0);
                y=adjacent.Y+(attempt%2==0 ? 0 : offset);
            }
            if(p.Type==4) {
                if(frontierName!=null) {
                    if(!FrontierOxSite(p,own,buildings,ref x,ref y)) {
                        EstateBuildMiss(p,tick,hud,"no accessible ox tether site near a quarry with a vacancy");
                        continue;
                    }
                } else {
                    var quarries=own.Where(z=>z.Type==20).ToList();
                    var quarry=quarries[placement.Next(quarries.Count)];
                    x=quarry.X+placement.Next(-6,12); y=quarry.Y+placement.Next(-6,12);
                }
            }
            bool resourceSite=frontierName!=null && p.Type==3 ?
                EstateTimberSite(p,tick,attempt,ref x,ref y) : ResourceSite(p,attempt,buildings,ref x,ref y);
            if(!resourceSite || !LayerPlacement(p,buildings,ref x,ref y)) {
                if(frontierName!=null)EstateBuildMiss(p,tick,hud,"no suitable resource or castle service site");
                continue;
            }
            if (!GameWorld.ContainsCoordinate(x,y) || Reserved(x,y) || reservedOuter!=null && reservedOuter.Reserved(x,y)) {
                if(frontierName!=null)EstateBuildMiss(p,tick,hud,"site outside buildable bounds or reserved");
                continue;
            }
            var ground=Terrain(x,y);
            if (ground.structure_layer!=0 || ((p.Type==32 || p.Type==33) && ground.town_oasis==0) ||
                FrontierMineralReserved(p.Type,x,y)) {
                if(frontierName!=null)EstateBuildMiss(p,tick,hud,"site occupied, unfertile or reserved for minerals");
                continue;
            }
            if(frontierName!=null) {
                string why;
                if(p.Type==20 || p.Type==4) {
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
        if (TryTimberImport(tick,hud)) return;
        if (FundLayerServices(tick,hud)) return;
        if (TradeFrontierStone(tick,hud)) return;
        if (RunFrontierEconomy(tick,hud)) return;
        if (Count(counts,26) == 0) return;
        int wood=hud->resources[2],gold=hud->gold;
        // Each stockpile pad holds one kind of material. Clear unused trade
        // goods so newly purchased stone and construction timber can arrive.
        bool timberShortage=frontierName!=null && wood<16 && hud->housing_cap-hud->population<6;
        if((shared!=null && !enclosed || growthStage>0 || timberShortage) && (hud->resources[4]<10 || wood<16)) {
            if(hud->resources[(int)Goods.STORED_RAW_HOPS]>0) playerOrders.Sell(Goods.STORED_RAW_HOPS);
            if(hud->resources[(int)Goods.STORED_PITCH_RAW]>0) playerOrders.Sell(Goods.STORED_PITCH_RAW);
        }
        if(BuildForRush && tick>7000 && tick<28000 && opponents.Count>=3 && gold<130) {
            if(hud->resources[4]>=5) playerOrders.Sell(Goods.STORED_STONE_BLOCKS);
            if(wood>4) playerOrders.Sell(Goods.STORED_WOOD_PLANKS);
            for(int good=17;good<=24;good++) if(hud->resources[good]>=5) playerOrders.Sell((Goods)good);
            if(hud->resources[10]>=30) playerOrders.Sell(Goods.STORED_FOOD_BREAD);
        }
        if(StockCrossbows && Count(counts,11)>0) {
            int crossbows=hud->resources[18], leather=hud->resources[23];
            if(hud->resources[17]>=5) playerOrders.Sell(Goods.STORED_BOWS);
            if(specialty==FrontierLords.Specialty.Armour && hud->resources[24]>0 && hud->resources[20]<5 && gold>300) playerOrders.Buy(Goods.STORED_PIKES);
            if(gold>850 && crossbows<45 && leather>=crossbows) playerOrders.Buy(Goods.STORED_CROSSBOWS);
            if(gold>850 && leather<45 && hud->resources[23]<hud->resources[18]) playerOrders.Buy(Goods.STORED_LEATHER_ARMOUR);
        }
        if(frontierName!=null)ExportFrontierSurplus(hud);
        if(frontierName==null && hud->resources[6]>=(forgingForTeam ? 20 : 5))playerOrders.Sell(Goods.STORED_IRON_INGOTS);
        bool supportingRepairs=allyDefenses.Values.Any(ally=>ally.Helping);
        int stoneReserve=supportingRepairs ? 50 : shared!=null && !enclosed ? 25 : openStart?15:4;
        if(frontierName==null) {
            if(growthStage>0 && hud->resources[4]<16 && gold>300 && tick%150==0) playerOrders.Buy(Goods.STORED_STONE_BLOCKS);
            else if(hud->resources[4]>stoneReserve)playerOrders.Sell(Goods.STORED_STONE_BLOCKS);
            else if(supportingRepairs && hud->resources[4]<40 && gold>700 && hud->total_food>=25 && tick%300==0)
                playerOrders.Buy(Goods.STORED_STONE_BLOCKS);
        }
        if(timberShortage && gold>70) playerOrders.Buy(Goods.STORED_WOOD_PLANKS);
        else if(frontierName==null && wood>(supportingRepairs?55:openStart || tick<8000?40:22))playerOrders.Sell(Goods.STORED_WOOD_PLANKS);
        else if(wood<(openStart?18:20) && gold>(openStart?(tick<16500?2200:290):(tick<8000?220:320)))playerOrders.Buy(Goods.STORED_WOOD_PLANKS);
        if(frontierName==null && hud->resources[10]>(openStart?45:70))playerOrders.Sell(Goods.STORED_FOOD_BREAD);
        if(frontierName==null && hud->resources[13]>(openStart?30:50))playerOrders.Sell(Goods.STORED_FOOD_FRUIT);
        if(Count(counts,17)>0 && hud->resources[16]<3 && gold>80)playerOrders.Buy(Goods.STORED_FLOUR);
        if(hud->total_food<(openStart?24:18) && gold>(openStart?35:31))playerOrders.Buy(Goods.STORED_FOOD_BREAD);
        int warReserve=frontierName!=null && peaceMinutes>=10 ? Math.Min(1200,300+opponents.Count*200) : 0;
        if(hud->resources[11]<(openStart?4:3) && gold>Math.Max(warReserve,openStart?750:135))playerOrders.Buy(Goods.STORED_FOOD_CHEESE);
        if(!openStart && hud->resources[12]<3 && gold>Math.Max(warReserve,220))playerOrders.Buy(Goods.STORED_FOOD_MEAT);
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
        if (!hasEconomy && hud->population >= 15 && Count(counts,3) >= 2 && hud->total_food > 0)
        {
            hasEconomy = true;
            Log(tick, "Economy established: housing, food, market and working population.");
        }
    }
    public void Step(int tick, E.PlayStateReturnData* hud, Battlefield board, int* selected)
    {
        ObserveCopperRecruitPlacement(hud,board);
        if(frontierName!=null) {
            ObserveReplayEconomy(hud);
            if(frontierName=="The Copper Rider") {
                bool awaitFirst=regularHireRequested && !firstRegularHireObserved && hud->game_time<=regularHireWindowEnd;
                bool awaitDebit=pendingHireGold>0 && hud->game_time<=pendingHireExpires;
                if(awaitFirst || awaitDebit) {
                    var score=GameWorld.ReadScore();
                    ObserveRegularHireCompletion(hud->game_time,score.troops_produced[seat]);
                } else if(pendingHireGold>0 && hud->game_time>pendingHireExpires) {
                    ObserveRegularHireCompletion(hud->game_time,pendingHireBaseTroops);
                }
            }
        }
        if(peaceActive && hud->game_time>=peaceEndClock) {
            peaceActive=false;
            openStart=frontierName==null && !prebuilt;
            peaceEndTick=tick;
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
            home=own.FirstOrDefault(b=>b.Type>=40 && b.Type<=44);
            if(home==null) return;
            enemy=buildings.Where(b=>Opposes(b.Owner) && hud->lord_alive[b.Owner-1]!=0 && b.Type>=40 && b.Type<=44)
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
        SurveyFrontierSettlement(tick,hud,board,own);
        SurveyWorkforce(tick,hud,board,own);
        if(CheckFletcher(tick,own,hud))return;
        if (orderPhase == 0) Build(tick, hud, own, buildings, board);
        if(tick%50==0)SurveyFrontierMarket(own,hud);
        TeamSupplies(tick,hud,buildings);
        if (tick % 50 == 0) Economy(tick, hud);
        if(closeKeep>0) return;
        if (tick % 50 == 0) {
            var figures=board.Army(true);
            if(frontierName!=null) frontierLord=figures.FirstOrDefault(u=>u.Owner==seat && u.Type==55);
            if(openStart) openTarget=figures.Where(u=>Opposes(u.Owner) && u.Type==55).OrderByDescending(u=>u.Owner==frontierTarget).ThenBy(u=>u.Owner).FirstOrDefault();
            enemyLord=figures.FirstOrDefault(u=>u.Owner==enemy.Owner && u.Type==55);
            // Steam releases the starting army at the end of peace. Some local
            // replicas expose starting pieces earlier than the online player can use them.
            var troops=OnlineBuildUp ? new List<Soldier>() : figures.Where(u=>u.Type!=55).ToList();
            ManageFrontierGates(tick,figures,buildings,board);
            if(tick>=nextReview) {
                Review(tick,hud,own,troops,peaceActive ? "Build-up" : "At war");
                nextReview=tick+6000;
            }
            ReadArmies(troops);
            if(frontierName!=null) SurveyFrontierArmy(tick,troops,buildings);
            if(frontierName==null || frontierLeader) WarRoom(tick,hud,buildings,troops);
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
        var army=replayWorldPublisher ? board.Army(true).Where(u=>u.Owner>=1 && u.Owner<=8 && !(OnlineBuildUp && u.Type!=55)) : Enumerable.Empty<Soldier>();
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
