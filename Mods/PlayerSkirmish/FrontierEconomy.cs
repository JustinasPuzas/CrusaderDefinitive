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
            .Sum(p=>p.Mapper==WallMapper ? 1 : p.Mapper==StairMapper ? 6 : p.Mapper==SquareTowerMapper ? 35 : 10);
        pending+=FrontierResourceStoneDemand;
        if(frontierEarlyPost!=null)pending+=frontierEarlyPost.Where(p=>!p.Confirmed)
            .Sum(p=>p.Mapper==SquareTowerMapper ? 35 : p.Mapper==StairMapper ? 6 : 1);
        bool repairs=allyDefenses!=null && allyDefenses.Values.Any(a=>a.Helping);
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

    private int FrontierSupplyGoal(Plan plan,int normal)
    {
        if(frontierName==null)return normal;
        if(plan.Type==Hunter)return SettlementBuildPolicy.HuntingGoal(normal,localDeer,hunterAvailable);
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
        public int X, Y, Distance, Score;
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
        why="no matching local resource";
        if(plan.Type==Quarry && (ground.town_stone_value<=0 || (ground.logic_layer&StoneHaulSurvey.StoneFlag)==0))
            return false;
        why="no owned stockpile for stone haul";
        var store=own.Where(b=>b.Type==Stockpile).OrderBy(b=>SupportDistance(x,y,b.X,b.Y)).FirstOrDefault();
        if(store==null)return false;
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
            int px=cell/GameWorld.NativeWidth,py=cell%GameWorld.NativeWidth,stoneTiles;
            if(!survey.QuarryFootprint(px,py,out stoneTiles) ||
                candidateAllowed!=null && !candidateAllowed(px,py))continue;
            int distance=Math.Abs(px-keep.X)+Math.Abs(py-keep.Y);
            ranked.Add(new QuarryCandidate {
                X=px, Y=py, Distance=distance,
                Score=distance+(StoneHaulSurvey.QuarryArea-stoneTiles)*2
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
        foreach(var quarry in quarries)
        for(int radius=4;radius<=13;radius++)for(int dx=-radius;dx<=radius;dx++)for(int dy=-radius;dy<=radius;dy++) {
            if(Math.Abs(dx)!=radius && Math.Abs(dy)!=radius)continue;
            int px=quarry.site.X+dx,py=quarry.site.Y+dy;
            int originX=px-StoneHaulSurvey.TetherOriginOffset,originY=py-StoneHaulSurvey.TetherOriginOffset;
            if(!GameWorld.ContainsCoordinate(px,py) || !GameWorld.ContainsCoordinate(originX,originY) ||
                mineralReserved(px,py) || reserved(px,py))continue;
            var nearest=NearestServedQuarry(allQuarries,originX,originY);
            if(nearest==null || nearest.Id!=quarry.site.Id)continue;
            if(candidateAllowed!=null && !candidateAllowed(px,py) || !survey.Tether(px,py,nearest))continue;
            x=px;y=py;return true;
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

    private int SurplusFood(E.PlayStateReturnData* hud)
    {
        int baseTarget=specialty==FrontierLords.Specialty.Food ? 120 : 80;
        int foodFloor=Math.Max(FrontierBreadTarget(frontierName,baseTarget,hud->population),hud->population);
        if(frontierThreat>=5)foodFloor+=Math.Max(20,hud->population/3);
        int request=0,best=0,surplus=0;
        for(int good=GoodBread;good<=GoodFruit;good++)request+=marketRequests[good];
        for(int good=GoodBread;good<=GoodFruit;good++) {
            int free=hud->resources[good]-marketRequests[good]-5;
            int batch=MarketBatch(hud,good);
            if(free>=batch && free>surplus && hud->total_food>=foodFloor+request+batch) {best=good;surplus=free;}
        }
        return best;
    }

    private void ExportFrontierSurplus(E.PlayStateReturnData* hud)
    {
        if(frontierName==null || Count(counts,Market)==0)return;
        if(CanExport(hud,GoodIron,FrontierIronReserve()))playerOrders.Sell(Goods.STORED_IRON_INGOTS);
        if(CanExport(hud,GoodWood,FrontierWoodReserve+marketRequests[GoodWood]))playerOrders.Sell(Goods.STORED_WOOD_PLANKS);
        int food=SurplusFood(hud);
        if(food!=0)playerOrders.Sell((Goods)food);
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
        // Preserve first-barracks stone + priority tower reserve while converting early
        // quarry stone surplus into gold before wall construction is needed.
        return CastleServicePolicy.StoneReserve(hasBarracks)+35+marketRequest;
    }

    private bool TradeFrontierStone(int tick,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || Count(counts,Market)==0 || tick<nextStoneTrade)return false;
        int pendingStone;
        int stone=hud->resources[GoodStone],target=Math.Max(frontierStoneTarget,ComputeFrontierStoneTarget(out pendingStone));
        int quarries=Count(counts,Quarry);
        bool foodEmergency=hud->total_food<25 && hud->gold<160;
        int liquidReserve=target+marketRequests[GoodStone];
        int exportReserve=liquidReserve+(foodEmergency ? 0 : 10);
        bool curtainWallStarted=CurtainWallStarted(layerTerrain);
        bool recentPreWallQuarry=peaceActive && frontierThreat==0 && !layerBreachObserved &&
            !curtainWallStarted && RecentQuarryStoneDelivery(quarries,quarryStoneDelivered,lastQuarryStoneClock,hud->game_time) &&
            (peaceEndClock<=0 || peaceEndClock-hud->game_time>24000);
        int preWallReserve=PreWallStoneExportReserve(peaceActive,peaceEndClock,hud->game_time,
            frontierThreat,layerBreachObserved,curtainWallStarted,quarries,quarryStoneDelivered,
            lastQuarryStoneClock,Count(counts,StoneBarracks)>0,hud->gold,marketRequests[GoodStone]);
        if(preWallReserve<exportReserve)exportReserve=preWallReserve;
        bool allowStoneExport=foodEmergency || recentPreWallQuarry || stoneSupplySurveyed;
        if(allowStoneExport && CanExport(hud,GoodStone,exportReserve)) {
            playerOrders.Sell(Goods.STORED_STONE_BLOCKS);nextStoneTrade=tick+300;return true;
        }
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
        bool firstRingNeedsSeal=FirstRingNeedsStoneSeal(shared!=null,ringStage,enclosed,previousPerimeters.Count);
        bool firstRingRescue=firstRingNeedsSeal && !quarrySupplyViable;
        // Use quarried stone for the next curtain once the first firing post is paid and
        // the initial perimeter is sealed or backed by viable quarry supply.
        if(stone>=target-5 || hud->total_food<30 || hud->popularity<50 ||
            postPaid && !firstRingRescue && stone>=15 && hud->gold<1500)return false;
        int buyBatch=MarketBuyBatch(hud,GoodStone);
        bool preQuarryCapActive=peaceActive && firstRingNeedsSeal && quarrySupplyViable && !quarryStoneDelivered;
        if(preQuarryCapActive && preQuarryFirstRingStoneBought+buyBatch>PreQuarryFirstRingStoneCap)return false;
        bool resourceDemand=resourcePerimeter!=null && FrontierResourceStoneDemand>0;
        int resourceReserve=resourceDemand ? ResourceArmyCashReserve(hud) : 0;
        int reserve=FrontierStoneImportReserve(peaceActive,hud->population,hud->total_food,frontierThreat,
            Count(counts,Inn),Count(counts,Bakery),Count(counts,Orchard),shared!=null,ringStage,enclosed,
            previousPerimeters.Count,postPaid,peaceEndClock,hud->game_time,resourceDemand,resourceReserve,
            quarrySupplyViable);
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
    private int frontierFarmland,nextWorkshopAudit,workshopOpened;
    private HashSet<int> ownFletchers=new HashSet<int>();

    private bool RunWorkshopOrder(int tick,E.PlayStateReturnData* hud)
    {
        if(workshopOpened==0)return false;
        int age=tick-workshopOpened;
        if(age==3 && hud->in_structure_type==Fletcher && ownFletchers.Contains(hud->in_structure) &&
            hud->weapon_being_made_next!=GoodCrossbows)
            playerOrders.SetNextWeaponMade(hud->in_structure,Goods.STORED_CROSSBOWS);
        if(age>=6) {
            playerOrders.CloseBuilding();
            workshopOpened=0;
        }
        return true;
    }

    private bool CheckFletcher(int tick,List<Building> own,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || tick<nextWorkshopAudit || orderPhase!=0 || drawing!=null || closeKeep!=0 ||
            hud->resources[GoodCrossbows]>=20 || frontierThreat>=6)return false;
        nextWorkshopAudit=tick+2200;
        ownFletchers=new HashSet<int>(own.Where(b=>b.Type==Fletcher).Select(b=>b.Id));
        if(ownFletchers.Count==0)return false;
        playerOrders.OpenBuilding(Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP,Enums.InBuildingModes.INSIDE_FLETCHERS_WORKSHOP);
        workshopOpened=tick;return true;
    }


    private bool FrontierEconomyActive {
        get {return frontierName!=null && peaceMinutes>=10;}
    }

    private Plan[] FrontierBuildPlans()
    {
        if(frontierProduction!=null) return frontierProduction;
        // Read the actual deposits before choosing a supply chain. Sampling at four
        // tiles keeps this initial survey small enough for each independent helper.
        var read=layerTerrain ?? Terrain;
        for(int dx=-96;dx<=96;dx+=4) for(int dy=-96;dy<=96;dy+=4) {
            int px=home.X+dx, py=home.Y+dy;
            if(!GameWorld.ContainsCoordinate(px,py))continue;
            var tile=read(px,py);
            frontierIron|=tile.town_iron>0;
            frontierStone|=tile.town_stone_value>0;
            if(tile.town_oasis>0 && tile.path_connection_layer>0) frontierFarmland++;
        }
        // On arid/river maps where fertile oasis clusters sit past 96 tiles, widen the farmland
        // survey outward so food farms remain planned instead of collapsing to zero.
        if(frontierFarmland<8) {
            for(int dx=-180;dx<=180;dx+=4) for(int dy=-180;dy<=180;dy+=4) {
                if(Math.Abs(dx)<=96 && Math.Abs(dy)<=96)continue;
                int px=home.X+dx, py=home.Y+dy;
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                var tile=read(px,py);
                if(tile.town_oasis>0 && tile.path_connection_layer>0) frontierFarmland++;
            }
        }
        bool orchard=specialty==FrontierLords.Specialty.Food;
        int iron=frontierIron ? (specialty==FrontierLords.Specialty.Armour ? 10 : 8) : 0;
        int stone=frontierStone ? frontierIron ? (specialty==FrontierLords.Specialty.Siege ? 6 : 4) : 8 : 0;
        // Bread sustains the garrison and can generate income during a long truce.
        int wheat=frontierFarmland>=24 ? (orchard ? 9 : 8) : frontierFarmland>=8 ? 3 : 0;
        int apples=frontierFarmland>=24 ? (orchard ? 16 : 9) : frontierFarmland>0 ? 8 : 0;
        var production=new List<Plan> {
            new Plan("granary",1,16),new Plan("market",1,20),new Plan("inn",2,30),
            new Plan("post",1,22),new Plan("stockade",1,22),
            new Plan("stockpile",12,24),new Plan("hovel",30,50),
            new Plan("woodcutter",frontierIron || frontierStone ? 11 : 16,60),
            new Plan("iron",iron,100),new Plan("quarry",stone,95),new Plan("ox",2*stone,40),
            new Plan("orchard",apples,85),new Plan("hunter",3,48),
            new Plan("dairy",frontierFarmland>=8 ? 3 : 0,80),
            new Plan("tanner",frontierFarmland>=8 ? 1 : 0,34),
            new Plan("wheat",wheat,85),new Plan("mill",wheat>=6 ? 2 : wheat>0 ? 1 : 0,30),
            new Plan("bakery",2*wheat,34)
        };
        production.AddRange(new[]{new Plan("armoury",1,26),new Plan("barracks",1,22)});
        production.Add(new Plan("fletcher",specialty==FrontierLords.Specialty.Armour ? 4 : 2,30));
        if(specialty==FrontierLords.Specialty.Armour) production.Add(new Plan("armourer",2,33));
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

    private bool FrontierBuildAllowed(Plan plan,E.PlayStateReturnData* hud)
    {
        if(!FrontierEconomyActive) return true;
        if(plan.Goal==0) return false;
        if(closeWorkforceThreat>=7 && (plan.Type==MercenaryPost || plan.Type==BedouinStockade) && Count(counts,plan.Type)==0)return true;
        if(!CopperTimberBuildAllowed(plan,hud))return false;
        if(plan.Type==Inn) {
            if(!InnResourcesReady(Count(counts,Inn)==0,hud->population,hud->gold,hud->resources[GoodWood]))return false;
        }
        if(!peaceActive && hud->total_food<20 && plan.Type!=Granary && plan.Type!=Market &&
            plan.Type!=Orchard && plan.Type!=WheatFarm && plan.Type!=Mill && plan.Type!=Bakery && plan.Type!=Stockpile &&
            !workforce.FirstFoodOrTimber(plan.Type) &&
            !(plan.Type==Hovel && SettlementBuildPolicy.NeedsHousing(hud->population,hud->housing_cap)))return false;
        // Let the food and export workers earn the workshops' construction budget.
        if(plan.Type==DairyFarm && (hud->population<45 || hud->total_food<30))return false;
        if(plan.Type==Tanner && (Count(counts,DairyFarm)<2 || Count(counts,Armoury)==0 || hud->total_food<35))return false;
        // The first armoury and barracks must be affordable in a settlement
        // that never banks 1,400 gold. Barracks construction consumes stone.
        bool militarySite=plan.Type==Armoury || plan.Type==StoneBarracks || plan.Type==Fletcher || plan.Type==Armourer;
        int operatingCash=plan.Type==StoneBarracks ? 200 : plan.Type==Armoury ? 300 : 600;
        if(militarySite && (hud->gold<operatingCash || hud->total_food<35 || hud->population<45))return false;
        if(plan.Type==Bakery && hud->resources[GoodFlour]<8 && Count(counts,Bakery)>=Math.Max(2,2*Count(counts,WheatFarm)))
            return false;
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

    // The native HUD expresses one displayed monthly happiness point in
    // units of 25. These are the tax brackets in the game's tax guide.
    private static readonly int[] TaxHappiness={7,5,3,1,-2,-4,-6,-8,-12,-16,-20,-24};

    private static int FrontierTax(E.PlayStateReturnData* hud)
    {
        int current=Math.Max(0,Math.Min(11,(int)hud->tax_rate));
        int minimum= hud->popularity<50 && hud->total_food<20 && hud->gold>=65 ? 2 : 3;
        // Population grows toward the cap while there is housing and space
        // at the fire. At 100 a neutral forecast sustains the current rating.
        int wanted=hud->popularity>=100 ? 0 : 1;
        int otherHappiness=hud->upcoming_total_popularity-hud->tax_popularity;
        int target=minimum;
        for(int bracket=minimum;bracket<TaxHappiness.Length;bracket++) {
            if(otherHappiness+25*TaxHappiness[bracket]<25*wanted)break;
            target=bracket;
        }
        // Lower immediately when food or ale disappears. Trial increases
        // one bracket at a time and observe the native forecast again.
        return Math.Min(target,Math.Max(minimum,current+1));
    }

    private void SetFrontierTax(int tick,E.PlayStateReturnData* hud)
    {
        if(tick<nextTax || home==null || orderPhase!=0 || drawing!=null)return;
        int tax=FrontierTax(hud);
        if(hud->tax_rate==tax)return;
        playerOrders.OpenKeep(home);
        proposedTax=tax;closeKeep=tick+5;
        nextTax=tick+(tax>hud->tax_rate ? 1200 : 300);
    }


    private static int FrontierEquipmentFoodFloor(string lord,bool peaceful,int foodTarget,int population)
    {
        return peaceful && lord=="The Copper Rider" ? Math.Max(foodTarget,population) : 35;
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
        switch(good) {
            case Goods.STORED_WOOD_PLANKS: return 20;
            case Goods.STORED_FOOD_BREAD: return 40;
            case Goods.STORED_STONE_BLOCKS: return 70;
            case Goods.STORED_FOOD_ALE: return 100;
            case Goods.STORED_RAW_WHEAT: return 115;
            case Goods.STORED_CROSSBOWS: return 100;
            case Goods.STORED_LEATHER_ARMOUR: return 125;
            case Goods.STORED_SPEARS: return 100;
            default: return 0;
        }
    }

    private bool TryBuyFrontierGoods(E.PlayStateReturnData* hud,Goods good,int operatingFloor=0,bool allowEmergency=false)
    {
        if(frontierName=="The Copper Rider" &&
            !CopperCanSpend(hud,GoodBuyQuote(hud,good),operatingFloor,allowEmergency))
            return false;
        playerOrders.Buy(good);
        return true;
    }

    private static bool ShouldBuyFrontierBread(string lord,bool missingGranary,int food,int foodTarget,
        int population,int gold,int breadQuote=40,int pendingGoldDebits=0)
    {
        if(missingGranary || food>=FrontierBreadTarget(lord,foodTarget,population))return false;
        int budget=FrontierBreadBudget(lord,food,population);
        if(lord!="The Copper Rider")return gold>budget;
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
        int woodQuote=20,int pendingGoldDebits=0,bool openingTimberStartup=false)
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
        // Align wood purchasing with OpeningTimberStartupBuildAllowed's 20-wood floor while local timber
        // has not yet established flowing supply, preventing a wood=15..19 opening deadband.
        int buyFloor=openingTimberStartup && hasStockpile && !missingGranary ? 20 : 15;
        if(lord=="The Copper Rider")
            return wood<buyFloor && gold-pendingGoldDebits-quote>=280;
        return wood<buyFloor && gold>300;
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

    private bool RunFrontierEconomy(int tick,E.PlayStateReturnData* hud)
    {
        if(!FrontierEconomyActive) return false;
        if(Count(counts,Market)==0) return true;
        int wood=hud->resources[GoodWood],gold=hud->gold;
        if(Count(counts,Inn)>0 && hud->resources[GoodAle]<3 &&
            gold>150+hud->trade_buy_costs[GoodAle] && tick%300==0)
            TryBuyFrontierGoods(hud,Goods.STORED_FOOD_ALE,150);
        bool famine=hud->total_food<15;
        ExportFrontierSurplus(hud);
        // After the granary is destroyed there is nowhere to store purchased bread.
        // The replacement costs five wood. The market and stockpile can still work.
        bool missingGranary=hadGranary && Count(counts,Granary)==0;
        int foodTarget=specialty==FrontierLords.Specialty.Food ? 120 : 80;
        bool needsFirstPost=frontierName=="The Copper Rider" && !firstRegularHireObserved && Count(counts,MercenaryPost)==0;
        int pendingDebits=frontierName=="The Copper Rider" ? PendingGoldDebits(hud->game_time) : 0;
        int woodQuote=GoodBuyQuote(hud,Goods.STORED_WOOD_PLANKS);
        int breadQuote=GoodBuyQuote(hud,Goods.STORED_FOOD_BREAD);
        bool localTimberFlowing=workforce.TimberStaffed && timberOutput.Delivered && !timberOutput.Stalled(hud->game_time);
        bool openingTimberStartup=!FrontierCoreReady(hud) && !localTimberFlowing;
        bool wantWood=ShouldBuyFrontierWood(frontierName,missingGranary,Count(counts,Stockpile)>0,
            workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            CopperTimberProtected(hud->game_time),wood,gold,hud->total_food,hud->population,
            needsFirstPost,woodQuote,pendingDebits,openingTimberStartup);
        bool wantBread=ShouldBuyFrontierBread(frontierName,missingGranary,hud->total_food,foodTarget,
            hud->population,gold,breadQuote,pendingDebits);
        bool buyWood, buyBread;
        SelectFrontierProvisionOrders(frontierName,wantWood,wantBread,hud->total_food,hud->population,
            ref lastCopperProvisionBread,out buyWood,out buyBread);
        if(buyWood) {
            bool woodEmergency=missingGranary && wood<5;
            int woodFloor=wood<CopperTimberFloor || needsFirstPost ? WorkforceBudget.OperatingCashReserve : 230;
            TryBuyFrontierGoods(hud,Goods.STORED_WOOD_PLANKS,woodEmergency ? 0 : woodFloor,woodEmergency);
        }
        bool armed=specialty==FrontierLords.Specialty.Armour || specialty==FrontierLords.Specialty.Siege || forgingForTeam;
        for(int good=GoodBows;good<=GoodMetalArmour;good++) {
            bool crossbowSupply=good==GoodCrossbows || good==GoodLeatherArmour;
            int bowReserve=peaceActive ? Math.Max(20,hud->population/4) : 20;
            int reserve=famine ? crossbowSupply ? 5 : 0 : crossbowSupply ? bowReserve : armed && Count(counts,Armoury)>0 ? 15 : 0;
            if(CanExport(hud,good,reserve+marketRequests[good])) playerOrders.Sell((Goods)good);
        }
        // Leave Copper's opening cash available for food until the granary has a buffer.
        int equipmentFood=FrontierEquipmentFoodFloor(frontierName,peaceActive,foodTarget,hud->population);
        if(Count(counts,Armoury)>0 && Count(counts,StoneBarracks)>0 && hud->total_food>=equipmentFood) {
            int crossbows=hud->resources[GoodCrossbows],leather=hud->resources[GoodLeatherArmour];
            int goal=peaceActive ? Math.Max(15,hud->population/4) : 10;
            int reserve=peaceActive ? 650 : hud->total_food<50 ? 240 : 160;
            // Small paired purchases keep paid crossbowmen available after
            // the first siege. Pay the native quote and leave recruitment cash.
            if(leather<goal && leather<=crossbows && gold>reserve+hud->trade_buy_costs[GoodLeatherArmour])
                TryBuyFrontierGoods(hud,Goods.STORED_LEATHER_ARMOUR,reserve);
            else if(crossbows<goal && crossbows<=leather && gold>reserve+hud->trade_buy_costs[GoodCrossbows] &&
                (Count(counts,Fletcher)==0 || crossbows<5 || peaceActive && gold>1600))
                TryBuyFrontierGoods(hud,Goods.STORED_CROSSBOWS,reserve);
        }
        if(hud->resources[(int)Goods.STORED_RAW_HOPS]>0) playerOrders.Sell(Goods.STORED_RAW_HOPS);
        if(hud->resources[(int)Goods.STORED_PITCH_RAW]>0) playerOrders.Sell(Goods.STORED_PITCH_RAW);
        if(buyBread)
            TryBuyFrontierGoods(hud,Goods.STORED_FOOD_BREAD,
                FrontierBreadBudget(frontierName,hud->total_food,hud->population),hud->total_food<20);

        // A working mill can turn one grain shipment into several batches
        // of bread. Fund one batch at a time before the remaining flour runs out.
        int wheatFloor=hud->total_food<25 ? 35 : 150;
        if(!missingGranary && Count(counts,Mill)>0 && Count(counts,Bakery)>=3 && tick>=nextWheatPurchase &&
            hud->resources[GoodWheat]<3 && hud->resources[GoodFlour]<8 && hud->total_food<foodTarget+60 &&
            gold>wheatFloor+hud->trade_buy_costs[GoodWheat] &&
            TryBuyFrontierGoods(hud,Goods.STORED_RAW_WHEAT,wheatFloor))
            nextWheatPurchase=tick+600;
        int rations=hud->total_food<40 || gold<1200 ? 2 : hud->total_food<110 ? 3 : 4;
        if(hud->rationing!=rations) {
            var granary=new Battlefield().Buildings().FirstOrDefault(b=>b.Owner==seat && b.Type==Granary);
            if(granary!=null) playerOrders.SetRationing(granary,rations);
        }
        SetFrontierTax(tick,hud);
        if(!hasEconomy && hud->population>=15 && Count(counts,Woodcutter)>=2 && hud->total_food>0) {
            hasEconomy=true;
            Log(tick,"Food and export economy established with a military reserve.");
        }
        return true;
    }
}
