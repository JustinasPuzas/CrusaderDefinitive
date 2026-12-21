using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private const int MajorSiegeTarget=300;
    private static readonly Plan frontierGuild=new Plan("engineers",1,26);
    private readonly HashSet<uint> frontierHomeGuard=new HashSet<uint>(), frontierColumn=new HashSet<uint>();
    private readonly Dictionary<int,int> frontierRoster=new Dictionary<int,int>();
    private Dictionary<int,int> frontierHireFloor=new Dictionary<int,int>();
    private Dictionary<int,int> frontierHireTick=new Dictionary<int,int>();
    private int musterStart, nextGuardPost, nextMarch, nextReplacementMarch, nextBattery, nextBombard, lastCompany, frontierFoes, frontierAllies, frontierThreat;
    private bool frontierMarching;
    private int columnDepartureSize,nextSiteReview;
    private int breachX,breachY,breachDx,breachDy,breachTick,breachDepth,nextStorm;
    private int objectiveSeat, batteryX, batteryY, batteryChosen, lastBatteryTarget, lastBatteryHealth;
    private int enemyIndustryPeak, exposedSince=-1,freeFieldEngineers,nextEngineerHire;
    private readonly Dictionary<int,int> unreachableBatterySites=new Dictionary<int,int>();
    private bool assassinOpening;
    private int nextOutpostSurvey,nextOutpostGuard,resourceAnchorX,resourceAnchorY,resourceUndefended;
    private readonly HashSet<uint> resourcePatrol=new HashSet<uint>();
    private Soldier frontierLord;
    private int nextLordMove,nextCloseDefense,nextCloseScreen;
    private readonly Dictionary<uint,int> closeVolleyUntil=new Dictionary<uint,int>();
    private readonly Dictionary<uint,int> closeVolleyTargets=new Dictionary<uint,int>();
    private int[] siegeCrew;
    private int nextAmmoCheck,nextBatteryScreen,screeningUntil,screenLeg,screenRouteX,screenRouteY,screenRouteRetry;
    private List<int[]> screenRoute;
    private readonly HashSet<uint> batteryScreen=new HashSet<uint>();
    private readonly Dictionary<uint,int> crewedAt=new Dictionary<uint,int>();
    private readonly Dictionary<uint,int> crewBusyUntil=new Dictionary<uint,int>();
    private int placementTick, siegeX, siegeY;
    private Enums.eMappers siegeMapper;
    private Enums.GameActionCommand siegeBuild;
    private bool siegeRecharge;
    private Func<int,int,E.LogicDebugInfo> siegeTerrain=Terrain;
    private int screenLastProgress,screenDistance,screenRetries,batteryLastProgress;
    private int breachInner,breachOuter,breachHoldUntil,breachLastProgress,breachDistance;
    private bool breachPassable,breachAssault;
    private int batteryOwner;
    private readonly Dictionary<uint,uint> assignedSiegeCrew=new Dictionary<uint,uint>();
    private readonly Dictionary<uint,int> mobileBatteryLeg=new Dictionary<uint,int>();
    private readonly Dictionary<uint,int[]> mobileBatteryProgress=new Dictionary<uint,int[]>();
    private readonly Dictionary<uint,List<int[]>> mobileBatteryRoute=new Dictionary<uint,List<int[]>>();
    private readonly Dictionary<int,int> stalledBatteryTargets=new Dictionary<int,int>();
    private readonly Dictionary<uint,int> siegeFireReview=new Dictionary<uint,int>();
    private readonly HashSet<uint> staffedSiegePieces=new HashSet<uint>();
    private List<uint> pendingSiegeBuilders;
    private int pendingSiegeType,pendingSiegeX,pendingSiegeY,pendingSiegeTick;
    private int nextBatteryFormation,batteryFrontX,batteryFrontY,batteryRangedX,batteryRangedY,batteryReserveX,batteryReserveY;
    private bool batteryFormationReady;
    private readonly HashSet<uint> breachParty=new HashSet<uint>();
    private Dictionary<int,int[]> trackedEnemyForts=new Dictionary<int,int[]>();
    private bool enemyFortDestroyed;
    private int destroyedFortX,destroyedFortY;
    private const int BreachBlacklistTicks=3600;
    private const int BreachStallTimeoutTicks=2100;
    private const int BreachBlockedTerrainMask=TeamEnclosure.NaturalBarrierMask | 0x80 | TeamEnclosure.MarshFlag | TeamEnclosure.WetMoatFlag;
    private List<int[]> breachBlacklistedPoints;
    private float[] frontierRecruitPolicyWeights;

    internal void SetFrontierRecruitPolicyWeights(float[] weights)
    {
        if(weights==null || weights.Length==0) {
            frontierRecruitPolicyWeights=null;
            return;
        }
        frontierRecruitPolicyWeights=FrontierRecruitPolicy.ValidateAndClone(weights);
    }

    internal float[] GetFrontierRecruitPolicyWeights()
    {
        return frontierRecruitPolicyWeights;
    }

    internal void BuildDiscretionaryRecruitInput(int tick,E.PlayStateReturnData* hud,int fighters,int guard,
        int shooters,int melee,int horses,int funds,int paidSupplyReserve,bool crossbows,bool bows,
        bool allowFieldSiegePrep,int towerGarrisonSlots,out FrontierRecruitFeatures features,out uint legalMask)
    {
        bool hasBarracks=Count(counts,StoneBarracks)>0;
        int stockedCrossbowPairs=hasBarracks
            ? Math.Min(hud->resources[GoodCrossbows],hud->resources[GoodLeatherArmour])
            : 0;
        int stockedBows=hasBarracks ? hud->resources[GoodBows] : 0;
        int camelLancers=EffectiveFrontierCount(CamelLancer,tick);
        int activeHomeThreat=ActiveHomeThreat();
        int enemyForts=trackedEnemyForts!=null ? trackedEnemyForts.Count : 0;
        FrontierRecruitFocus recruitFocus=FrontierRecruitPolicy.ParseFocus(focus);
        FrontierRecruitPolicy.ExtractFeatures(
            funds,hud->total_food,stockedCrossbowPairs,stockedBows,
            fighters,guard,shooters,melee,horses,camelLancers,
            activeHomeThreat,enemyCount,heavyEnemies,rangedEnemies,siegeEngines,enemyForts,
            PostureAggression(),recruitFocus,assassinOpening,peaceActive,tick,towerGarrisonSlots,
            out features);
        legalMask=FrontierRecruitPolicy.BuildLegalMask(
            funds,hud->gold,paidSupplyReserve,shooters,guard,activeHomeThreat,
            crossbows,bows,Count(counts,MercenaryPost)>0,Count(counts,BedouinStockade)>0,
            allowFieldSiegePrep,assassinOpening,specialty,horses,
            EffectiveFrontierCount(Sapper,tick),EffectiveFrontierCount(BedouinDemolisher,tick),
            EffectiveFrontierCount(Assassin,tick),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER,hud),
            UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_ASSASIN,hud));
    }

    private static int SiegeCrewSize(Soldier piece) {return piece.Type==FieldTrebuchet ? 3 : 2;}
    private static int ShotDistance(int x,int y,int a,int b)
    {int dx=x-a,dy=y-b;return (int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy));}
    private static int BombardRange(Soldier piece) {return piece.Type==FieldTrebuchet ? 78 : 58;}
    private static bool OffensiveSiegeEngine(Soldier unit)
    {return unit.Type==FieldCatapult || unit.Type==FieldTrebuchet || unit.Type==SiegeTowerUnit || unit.Type==BatteringRam;}
    private static bool BreachInfantry(Soldier unit)
    {return unit.Type==Spearman || FormationHeavy(unit) || unit.Type==Sapper || unit.Type==BedouinDemolisher;}
    private static bool BreachAssaultUnit(Soldier unit)
    {return BreachInfantry(unit) || unit.Type==Knight || unit.Type==CamelLancer || unit.Type==BedouinHeavyCamel || unit.Type==Assassin;}
    private static bool BatteryHeavy(Soldier unit) {return FormationHeavy(unit);}
    private static bool BatteryShooter(Soldier unit) {return Ranged(unit.Type) || unit.Type==BedouinSkirmisher;}

    private Func<int,int,E.LogicDebugInfo> SiegeTerrainRead()
    {
        if(siegeTerrain!=null && siegeTerrain!=Terrain)return siegeTerrain;
        return layerTerrain ?? siegeTerrain ?? Terrain;
    }

    private bool OwnKeepSealed(List<Building> sites)
    {
        var read=SiegeTerrainRead();
        if(sites!=null && previousPerimeters!=null &&
            previousPerimeters.Any(p=>p!=null && p.Keeps!=null && p.Keeps.Count>0 && p.Sites!=null && p.Sites.Count>0 && p.LayerSealed(sites,read)))
            return true;
        if(sites!=null && shared!=null && shared.Keeps!=null && shared.Keeps.Count>0 && shared.Sites!=null && shared.Sites.Count>0)
            return shared.LayerSealed(sites,read);
        return enclosed;
    }

    private bool EnemyCrippledOrExposed(List<Building> sites,int defenders,bool fortress)
    {
        if(assassinOpening)return true;
        if(!fortress && defenders<=4)return true;
        bool enemyCanHire=sites!=null && enemy!=null && sites.Any(b=>b.Owner==enemy.Owner &&
            (b.Type==MercenaryPost || b.Type==StoneBarracks || b.Type==BedouinStockade));
        return !enemyCanHire && defenders<=8;
    }

    private bool AllyActivelyUnderSiege()
    {
        return reliefSeat>0 || allyDefenses!=null && allyDefenses.Values.Any(a=>a!=null && a.Helping);
    }

    private bool OwnKeepReadyForOffensiveSiege(int tick,List<Building> sites,List<Soldier> ours,int defenders,bool fortress)
    {
        if(home==null || enemy==null)return false;
        if(OwnKeepSealed(sites))return true;
        if(SupportDistance(home.X,home.Y,enemy.X,enemy.Y)<=95)return true;
        if(EnemyCrippledOrExposed(sites,defenders,fortress))return true;
        if(AllyActivelyUnderSiege())return true;
        // Require actual keep enclosure for far offensive marches regardless of large free
        // map-outpost troop counts; only unlock past a late-match anti-deadlock emergency.
        bool lateMatchEmergency=tick>=90000 && (peaceEndTick<=0 || tick-peaceEndTick>=72000);
        if(!lateMatchEmergency)return false;
        int totalCombat=ours.Count(FieldSoldier);
        int viableGarrison=opponents!=null && opponents.Count>1 ? 28 : 24;
        int atHomeGuards=frontierHomeGuard.Count;
        if(sites!=null) {
            var forts=sites.Where(CastleOwnFort).Where(b=>SupportDistance(home.X,home.Y,b.X,b.Y)<=55).ToList();
            if(forts.Count>0)
                atHomeGuards+=ours.Count(u=>!frontierHomeGuard.Contains(u.Serial) && CastleShooter(u) && CastleOnTower(u,forts));
        }
        return atHomeGuards>=viableGarrison && totalCombat>=viableGarrison+40;
    }

    private bool SiegeGround(int x,int y)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=siegeTerrain(x,y);
        return tile.path_connection_layer>0 && tile.structure_layer==0 && !TeamEnclosure.Wall(tile) && (tile.logic_layer&MoatFlag)==0;
    }

    private bool SiegeBuildGround(int x,int y)
    {
        for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)if(!SiegeGround(x+dx,y+dy))return false;
        return true;
    }

    private int[] ForwardSiegePad(Soldier lead,List<Soldier> ours,List<Soldier> foes,int x0,int y0)
    {
        // A green terrain tile can still be occupied by the engineers we just
        // rallied. The engine refuses that placement without creating a piece.
        return (from dx in Enumerable.Range(-6,13) from dy in Enumerable.Range(-6,13)
            let x=lead.X+dx let y=lead.Y+dy let span=Math.Max(Math.Abs(dx),Math.Abs(dy))
            where span>=4 && SupportDistance(x,y,x0,y0)<=12 && SiegeBuildGround(x,y) &&
                SiegeGround(x-2,y) && SiegeGround(x+2,y) && SiegeGround(x,y-2) && SiegeGround(x,y+2) &&
                !ours.Any(u=>u.Distance(x,y)<(u.Type==FieldCatapult || u.Type==FieldTrebuchet?5:3)) &&
                !foes.Any(u=>FieldSoldier(u) && u.Distance(x,y)<24)
            orderby Math.Abs(span-6),SupportDistance(x,y,x0,y0),x,y select new[]{x,y}).FirstOrDefault();
    }

    private bool MoveBatteryPiece(int tick,Soldier piece,int x,int y)
    {
        int[] progress;int distance=piece.Distance(x,y);
        if(!mobileBatteryProgress.TryGetValue(piece.Serial,out progress) || progress[0]!=x || progress[1]!=y)
            mobileBatteryProgress[piece.Serial]=progress=new[]{x,y,distance,tick,0};
        if(distance<=progress[2]-3) {progress[2]=distance;progress[3]=tick;progress[4]=0;}
        if(tick-progress[3]>=6000) {
            progress[3]=tick;progress[4]++;
            if(progress[4]>=2) {
                nextBattery=tick+9000;
                Log(tick,"Mobile siege piece stalled twice; holding its crew before another route attempt.");return false;
            }
        }
        Order(tick,"Screen battery site",new[]{piece},x,y,new int[0]);nextBattery=tick+1800;return true;
    }

    private static bool GuardArcher(Soldier u) {return u.Type==Crossbowman || u.Type==Archer || u.Type==Bow || u.Type==Sling;}
    private static bool FieldSoldier(Soldier u) {return SupportFighter(u) && u.Type!=SupportSlave && u.Type!=BedouinHealer;}
    private int ActiveHomeThreat()
    {
        return Math.Max(frontierThreat,Math.Max(closeWorkforceThreat,castleIncomingCount));
    }

    private int HomeDefenders(int size)
    {
        int activeThreat=ActiveHomeThreat();
        if(activeThreat>0 || castleDefenseStarted>0)
            return Math.Max(12,Math.Min(Math.Max(12,(size*2)/5),activeThreat+12));
        return Math.Max(12,Math.Min(20,(size+4)/5));
    }

    private void SurveyFrontierArmy(int tick,List<Soldier> troops,List<Building> sites)
    {
        var ours=troops.Where(u=>u.Owner==seat).ToList();
        frontierRoster.Clear();
        foreach(var group in ours.GroupBy(u=>u.Type)) frontierRoster[group.Key]=group.Count();
        ReconcileFrontierHireFloor(tick);
        frontierThreat=troops.Count(u=>Opposes(u.Owner) && (FieldSoldier(u) || Siege(u.Type)) && u.Distance(home.X,home.Y)<45);
        var mounts=new HashSet<uint>(ours.Where(u=>IsDefensiveTowerMount(u.Type)).Select(u=>u.Serial));
        freeFieldEngineers=ours.Count(u=>u.Type==Engineer && EngineerAvailable(u,tick) &&
            !(assignedTowerCrew.ContainsKey(u.Serial) && mounts.Contains(assignedTowerCrew[u.Serial])) &&
            !assignedSiegeCrew.ContainsKey(u.Serial) && !FrontierMoatReserved(u));
        var enemyKeep=enemy;
        frontierFoes=troops.Count(u=>u.Owner==enemyKeep.Owner && FieldSoldier(u) && u.Distance(enemyKeep.X,enemyKeep.Y)<62);
        frontierAllies=troops.Count(u=>u.Owner!=seat && frontierBuilders.Contains(u.Owner) && FieldSoldier(u) && u.Distance(enemyKeep.X,enemyKeep.Y)<85);
        foreach(var serial in closeVolleyUntil.Where(k=>k.Value<=tick).Select(k=>k.Key).ToList())closeVolleyUntil.Remove(serial);
        foreach(var serial in closeVolleyTargets.Where(k=>k.Value<=tick).Select(k=>k.Key).ToList())closeVolleyTargets.Remove(serial);
        closeWorkforceThreat=troops.Count(u=>Opposes(u.Owner) && (FieldSoldier(u) || Siege(u.Type)) &&
            u.Distance(home.X+3,home.Y+3)<=24);
        SelectHomeGuard(ours,sites);
        defendersAtKeep=ours.Count(u=>FieldSoldier(u) && u.Distance(home.X+3,home.Y+3)<=30);
        if(recordMatch)guardCensus=ours;
        frontierColumn.IntersectWith(ours.Select(u=>u.Serial));
        if(trackedEnemyForts==null)trackedEnemyForts=new Dictionary<int,int[]>();
        if(objectiveSeat!=enemyKeep.Owner) {
            enemyIndustryPeak=0;exposedSince=-1;
            objectiveSeat=enemyKeep.Owner; frontierMarching=false; frontierColumn.Clear();
            musterStart=tick; batteryChosen=0; breachTick=0; lastBatteryTarget=0; nextMarch=0; nextReplacementMarch=0;
            trackedEnemyForts.Clear(); enemyFortDestroyed=false; destroyedFortX=destroyedFortY=0;
            breachPassable=false; breachAssault=false; breachParty.Clear(); breachHoldUntil=0;
            breachLastProgress=0; breachDistance=0;
            if(breachBlacklistedPoints!=null)breachBlacklistedPoints.Clear();
        }
        if(sites!=null) {
            var currentEnemyForts=sites.Where(b=>b.Owner==enemyKeep.Owner && (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type)) &&
                SupportDistance(b.X,b.Y,enemyKeep.X,enemyKeep.Y)<=95).ToList();
            var liveFortIds=new HashSet<int>(currentEnemyForts.Select(b=>b.Id));
            foreach(var lostId in trackedEnemyForts.Keys.Where(id=>!liveFortIds.Contains(id)).ToList()) {
                var pos=trackedEnemyForts[lostId];
                breachTick=0;
                if(!IsBreachBlacklisted(tick,pos[0],pos[1]) && HasVerifiedBreachAround(pos[0],pos[1],sites)) {
                    enemyFortDestroyed=true; destroyedFortX=pos[0]; destroyedFortY=pos[1]; nextStorm=0;
                }
                trackedEnemyForts.Remove(lostId);
            }
            foreach(var fort in currentEnemyForts) trackedEnemyForts[fort.Id]=new[]{fort.X+3,fort.Y+3};
        }
        SurveyAssassinOpening(tick,troops,sites);
        if(!peaceActive && (musterStart==0 || musterStart<peaceEndTick)) musterStart=tick;
    }

    private void SelectHomeGuard(List<Soldier> ours) { SelectHomeGuard(ours,null); }

    private void SelectHomeGuard(List<Soldier> ours,List<Building> sites)
    {
        int totalField=ours.Count(FieldSoldier);
        int activeThreat=ActiveHomeThreat();
        bool underThreat=activeThreat>0 || castleDefenseStarted>0;
        bool keepSealed=sites!=null ? OwnKeepSealed(sites) : enclosed;
        int shooterQuota,heavyCap;
        if(underThreat) {
            shooterQuota=Math.Min(Math.Max(12,activeThreat+10),Math.Max(12,(totalField*2)/5));
            heavyCap=Math.Min(16,Math.Max(4,(activeThreat+4)/2));
        } else if(keepSealed) {
            // Quiet sealed castle: keep a safe core garrison (~12 shooters + up to 4 heavy melee)
            // instead of pinning ~40% (63/160) of an overwhelming army at home.
            int onTowers=0;
            if(sites!=null && home!=null) {
                var forts=sites.Where(CastleOwnFort).Where(b=>SupportDistance(home.X,home.Y,b.X,b.Y)<=55).ToList();
                if(forts.Count>0) onTowers=ours.Count(u=>CastleShooter(u) && CastleOnTower(u,forts));
            }
            shooterQuota=Math.Max(6,Math.Min(12,totalField)-onTowers);
            heavyCap=Math.Min(4,Math.Max(2,totalField/12));
            if(IsDefensivePosture(posture) || IsFortifyFocus(focus)) {
                shooterQuota=Math.Min(Math.Min(18,totalField),shooterQuota+4);
                heavyCap=Math.Min(8,heavyCap+2);
            } else if(IsAggressivePosture(posture) && totalField>=48) {
                shooterQuota=Math.Max(6,shooterQuota-2);
            }
        } else {
            bool multiOpponent=opponents!=null && opponents.Count>1;
            if(totalField>=64) {
                shooterQuota=multiOpponent ? 20 : 18;
                heavyCap=multiOpponent ? 8 : 6;
            } else {
                shooterQuota=Math.Min(16,Math.Max(12,(totalField+3)/4));
                heavyCap=Math.Min(6,Math.Max(2,(shooterQuota+2)/3));
            }
            if(IsDefensivePosture(posture) || IsFortifyFocus(focus)) {
                shooterQuota=Math.Min(totalField,shooterQuota+4);
                heavyCap=Math.Min(10,heavyCap+2);
            }
        }
        var available=ours.Where(u=>!reliefParty.Contains(u.Serial) && !FrontierSupportReserved(u) &&
            !frontierColumn.Contains(u.Serial) && !batteryScreen.Contains(u.Serial) && !breachParty.Contains(u.Serial) &&
            !resourcePatrol.Contains(u.Serial) && !castleFlank.Contains(u.Serial) && !GateApproachReserved(u) &&
            !RiderManeuverReserved(u) && !ClearancePartyReserved(u)).ToList();
        // Never send every foot soldier out with the guns. Keep a blocking line
        // behind the gate, in addition to the shooters; leave a field escort too.
        var line=available.Where(u=>FormationHeavy(u) && u.Distance(home.X+3,home.Y+3)<=55)
            .OrderBy(u=>u.Distance(home.X+3,home.Y+3)).ThenBy(u=>u.Serial).ToList();
        int hold=Math.Min(heavyCap,(line.Count+1)/2);
        int extraShooters=(!underThreat && !keepSealed && totalField>=64) ? Math.Max(0,heavyCap-hold) : 0;
        var guards=available.Where(GuardArcher).OrderBy(u=>u.Type==Crossbowman?0:u.Type==Sling?2:1)
            .ThenBy(u=>u.Distance(home.X+3,home.Y+3)).ThenBy(u=>u.Serial).Take(shooterQuota+extraShooters).ToList();
        frontierHomeGuard.Clear();
        frontierHomeGuard.UnionWith(guards.Concat(line.Take(hold)).Select(u=>u.Serial));
    }

    private void SurveyAssassinOpening(int tick,List<Soldier> troops,List<Building> sites)
    {
        var settlement=sites.Where(b=>b.Owner==enemy.Owner).ToList();
        int industry=settlement.Count(b=>FrontierResourceBuilding(b) || b.Type==Bakery || b.Type==Market);
        enemyIndustryPeak=Math.Max(industry,enemyIndustryPeak);
        int defenders=troops.Count(u=>u.Owner==enemy.Owner && (FieldSoldier(u) || Siege(u.Type)) && u.Distance(enemy.X,enemy.Y)<=62);
        bool canHire=settlement.Any(b=>b.Type==MercenaryPost || b.Type==StoneBarracks || b.Type==BedouinStockade);
        bool siegeDamage=enemyIndustryPeak-industry>=3 && industry*2<=enemyIndustryPeak &&
            troops.Count(u=>(u.Owner==seat || alliedLords.Contains(u.Owner)) && FieldSoldier(u) && u.Distance(enemy.X,enemy.Y)<=65)>=12;
        // Judge visible hiring sites and lost production. A briefly empty keep
        // with a working mercenary post can replace its garrison in transit.
        bool exposed=!peaceActive && defenders<=3 && (!canHire || siegeDamage) &&
            (settlement.Any(b=>TeamEnclosure.Gate(b.Type)) || gateStage>=2 && gateOwner==enemy.Owner &&
                sites.Any(b=>b.Id==gateTargetId && (b.Owner==seat || frontierBuilders.Contains(b.Owner))));
        if(!exposed)exposedSince=-1;
        else if(exposedSince<0)exposedSince=tick;
        assassinOpening=exposed && tick-exposedSince>=1200;
    }

    private int EffectiveFrontierCount(int type,int tick)
    {
        int observed=Count(frontierRoster,type);
        int floor,hiredTick;
        if(frontierHireFloor!=null && frontierHireTick!=null &&
            frontierHireFloor.TryGetValue(type,out floor) &&
            frontierHireTick.TryGetValue(type,out hiredTick) &&
            tick>=hiredTick && tick-hiredTick<60)
            return Math.Max(observed,floor);
        return observed;
    }

    private void RecordFrontierHireInCensus(int type,int tick)
    {
        if(frontierHireFloor==null)frontierHireFloor=new Dictionary<int,int>();
        if(frontierHireTick==null)frontierHireTick=new Dictionary<int,int>();
        frontierHireFloor[type]=EffectiveFrontierCount(type,tick)+1;
        frontierHireTick[type]=tick;
    }

    private void ReconcileFrontierHireFloor(int tick)
    {
        if(frontierHireFloor==null || frontierHireTick==null)return;
        foreach(var key in frontierHireFloor.Keys.ToList()) {
            int hiredTick;
            if(!frontierHireTick.TryGetValue(key,out hiredTick) ||
                Count(frontierRoster,key)>=frontierHireFloor[key] ||
                tick<hiredTick || tick-hiredTick>HireSettlementTicks) {
                frontierHireFloor.Remove(key);
                frontierHireTick.Remove(key);
            }
        }
    }

    private bool NeedHeavyMeleeScreen(int guard,int shooters,int melee,bool allowCloseThreat)
    {
        int wantedLine=Math.Max(4,Math.Min((guard+2)/3,Math.Max(4,(heavyEnemies+2)/3)));
        return melee<wantedLine &&
            ((melee<2 && (shooters>=(melee==0 ? 3 : 4) || allowCloseThreat && closeWorkforceThreat>=2)) ||
             ((melee+1)*3<=shooters) || (heavyEnemies>=5 && melee*2<shooters));
    }

    private bool WantCavalryHorseArcher(E.PlayStateReturnData* hud,int fighters,int shooters,int melee,int horses,int availableFunds)
    {
        int horseCost=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,hud);
        int wantedHorses=Math.Max(6,Math.Min(32,Math.Max(6,fighters/3)));
        return specialty==FrontierLords.Specialty.Cavalry && Count(counts,MercenaryPost)>0 &&
            hud->total_food>=25 && closeWorkforceThreat<5 && availableFunds>=horseCost &&
            shooters>=3 && melee>=2 && horses<wantedHorses && (horses+1)*2<=shooters;
    }

    private bool TryRecruitDefensiveFallback(int tick,E.PlayStateReturnData* hud,int fighters,int guard,int shooters,int melee,int horses)
    {
        if(peaceActive)return false;
        int clock=hud->game_time;
        int available=hud->peasants_available_for_troops, pending=PendingWorkplace(clock);
        int peasantFloor=workforce.Reserve+(closeWorkforceThreat>=3 ? 0 : workforce.CoreVacancies);
        if(available-pending<=peasantFloor)return false;
        bool activeThreat=closeWorkforceThreat>=2 || frontierThreat>=3 || castleDefenseStarted>0;
        bool hasCrossbows=Count(counts,StoneBarracks)>0 && hud->resources[GoodCrossbows]>0 && hud->resources[GoodLeatherArmour]>0;
        bool hasPikes=Count(counts,StoneBarracks)>0 && hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0;
        bool hasSwords=Count(counts,StoneBarracks)>0 && hud->resources[GoodSwords]>0 && hud->resources[GoodMetalArmour]>0;
        bool hasMaces=Count(counts,StoneBarracks)>0 && hud->resources[GoodMaces]>0 && hud->resources[GoodLeatherArmour]>0;
        bool hasBows=Count(counts,StoneBarracks)>0 && hud->resources[GoodBows]>0;
        bool hasStockedWeapons=hasCrossbows || hasPikes || hasSwords || hasMaces || hasBows;
        bool postOpening=firstRegularHireObserved || fighters>0;
        // Preserve opening pre-first-hire paid-supply recovery when there is no active threat.
        if(!activeThreat && (!postOpening || !hasStockedWeapons))return false;
        int pendingDebits=PendingGoldDebits(clock);
        int famineFloor=EmergencyBreadCashFloor(hud,closeWorkforceThreat>=3);
        int defensiveFunds=hud->gold-pendingDebits-famineFloor;
        if(defensiveFunds<12)return false;
        if(NeedHeavyMeleeScreen(guard,shooters,melee,true) &&
            TryRecruitHeavyMeleeScreen(tick,hud,defensiveFunds,true,hud->total_food>=20 || closeWorkforceThreat>=2))
            return true;
        if(WantCavalryHorseArcher(hud,fighters,shooters,melee,horses,defensiveFunds))
            return RecruitFrontierUnit(tick,hud,(Enums.eChimps)Horse,true);
        int stockedCap=Math.Max(guard+12,28);
        if(hasCrossbows && (activeThreat || EffectiveFrontierCount(Crossbowman,tick)<stockedCap) &&
            defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_XBOWMAN,true);
        if(hasPikes && (activeThreat || fighters<stockedCap) &&
            defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_PIKEMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_PIKEMAN,true);
        if(hasSwords && (activeThreat || fighters<stockedCap) &&
            defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_SWORDSMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_SWORDSMAN,true);
        if(hasMaces && (activeThreat || fighters<stockedCap) &&
            defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_MACEMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_MACEMAN,true);
        if(hasBows && (activeThreat || fighters<stockedCap) &&
            defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ARCHER,true);
        if(!activeThreat || hasCrossbows || hasPikes)return false;
        if(melee<2 && (shooters>=4 || heavyEnemies>=3) && hud->total_food>=20 &&
            TryRecruitHeavyMeleeScreen(tick,hud,defensiveFunds,true,true))
            return true;
        if(fighters>=Math.Max(guard,12+frontierThreat))return false;
        if(Count(counts,MercenaryPost)>0 && hud->total_food>=20 && defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW,hud))
            return RecruitFrontierUnit(tick,hud,(Enums.eChimps)Bow,true);
        if(Count(counts,BedouinStockade)>0 && defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER,true);
        if(Count(counts,MercenaryPost)>0 && defensiveFunds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER,hud))
            return RecruitFrontierUnit(tick,hud,(Enums.eChimps)Sling,true);
        return false;
    }

    private bool TryRecruitHeavyMeleeScreen(int tick,E.PlayStateReturnData* hud,int funds,bool emergency=false,bool allowMercenary=true)
    {
        if(Count(counts,StoneBarracks)>0 && hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0 &&
            funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_PIKEMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_PIKEMAN,emergency);
        if(Count(counts,StoneBarracks)>0 && hud->resources[GoodSwords]>0 && hud->resources[GoodMetalArmour]>0 &&
            funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_SWORDSMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_SWORDSMAN,emergency);
        if(Count(counts,StoneBarracks)>0 && hud->resources[GoodMaces]>0 && hud->resources[GoodLeatherArmour]>0 &&
            funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_MACEMAN,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_MACEMAN,emergency);
        if(!allowMercenary)return false;
        if(Count(counts,MercenaryPost)>0 && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN,hud))
            return RecruitFrontierUnit(tick,hud,(Enums.eChimps)Sword,emergency);
        if(Count(counts,BedouinStockade)>0 && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH,hud))
            return RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH,emergency);
        return false;
    }

    private int FrontierRecruitReserve(E.PlayStateReturnData* hud,int fighters,int guard,int melee)
    {
        int reserve=hud->total_food<20 ? 300 : hud->total_food<40 ? 225 : 160;
        // Maintain a small paid garrison when a short truce leaves little cash.
        if(fighters<8 && hud->total_food>=25) reserve=Math.Min(reserve,35);
        if(frontierThreat>=7 && hud->total_food>=25) reserve=Math.Min(reserve,75);
        if(fighters>=8 && frontierThreat<7) {
            if(IsBoomPosture(posture) || IsEconomyFocus(focus)) {
                if(fighters>=guard) reserve+=(IsBoomPosture(posture) && IsEconomyFocus(focus)) ? 160 : 120;
            } else if(IsDefensivePosture(posture) || IsFortifyFocus(focus)) {
                if(fighters<guard+12 && hud->total_food>=25) reserve=Math.Max(80,reserve-50);
                else if(!enclosed && fighters>=guard+12) reserve+=60;
            } else if(IsAggressivePosture(posture) || IsArmyFocus(focus)) {
                if(hud->total_food>=25) reserve=Math.Max(100,reserve-40);
            } else if(IsRaidPosture(posture)) {
                if(hud->total_food>=30) reserve=Math.Max(120,reserve-20);
            }
        }
        // Pay for a field piece before spending the entire treasury on infantry.
        int siegeEngineTarget=IsSiegeFocus(focus) || IsAggressivePosture(posture) ? 3 : 2;
        int siegeReserveFighters=IsSiegeFocus(focus) ? Math.Max(14,guard-2) : guard;
        bool needSiegeReserve=!IsDefensivePosture(posture) && !IsBoomPosture(posture) &&
            frontierThreat==0 && fighters>=siegeReserveFighters && melee>=2 && hud->total_food>=25 &&
            Count(counts,EngineersGuild)>0 && freeFieldEngineers>=2 &&
            Count(frontierRoster,FieldCatapult)+Count(frontierRoster,FieldTrebuchet)<siegeEngineTarget;
        if(frontierRecruitPolicyWeights==null)
            return needSiegeReserve ? reserve+240 : reserve;
        return FrontierRecruitPolicy.ModulateReserve(reserve,needSiegeReserve,hud->total_food,frontierRecruitPolicyWeights);
    }

    // Discretionary recruitment bias driven by WarRoom posture & focus (after hard
    // safety, workforce, keep-guard, heavy melee screen, and support guardrails).
    // Returns -1 when boom/economy intentionally preserves treasury above guard floor.
    private int SelectPostureDiscretionaryRecruit(int tick,E.PlayStateReturnData* hud,int fighters,int guard,
        int shooters,int melee,int horses,int funds,int paidSupplyReserve,bool crossbows,bool bows)
    {
        double aggression=PostureAggression();
        if(tick%40==0) {
            if(focus=="mobile" && funds>=80) return Horse;
            if(focus=="ranged" && funds>=75) return Bow;
            if(focus=="ranged" && Count(counts,BedouinStockade)>0 && funds>=25) return BedouinSkirmisher;
            if(focus=="heavy" && Count(counts,BedouinStockade)>0 && funds>=40) return CamelLancer;
        }
        if(IsSiegeFocus(focus)) {
            int maxEngineers=specialty==FrontierLords.Specialty.Siege ? 14 : 10;
            if(Count(counts,EngineersGuild)>0 && freeFieldEngineers<5 && Count(frontierRoster,Engineer)<maxEngineers && funds>=180)
                return Engineer;
            if(Count(counts,BedouinStockade)>0 && Count(frontierRoster,Sapper)<Math.Min(42,12+frontierFoes/3) &&
                funds>=35 && tick%20==0)
                return Sapper;
            if(Count(counts,BedouinStockade)>0 && Count(frontierRoster,BedouinDemolisher)<12 &&
                funds>=80 && tick%50==0)
                return BedouinDemolisher;
        }
        if(IsDefensivePosture(posture) || IsFortifyFocus(focus)) {
            if(crossbows && (paidSupplyReserve==0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud)))
                return Crossbowman;
            if(bows && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud))
                return Archer;
            if(melee<Math.Max(8,fighters/3) && funds>=100 && tick%30==0)
                return Sword;
            if(shooters<guard+18 && funds>=75)
                return Bow;
            if(Count(counts,BedouinStockade)>0 && shooters<guard+18 && funds>=25)
                return BedouinSkirmisher;
        }
        if(IsRaidPosture(posture)) {
            int horseCost=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,hud);
            if(funds>=horseCost && horses<Math.Max(10,Math.Min(36,fighters/3)) && tick%30==0)
                return Horse;
            if(Count(counts,BedouinStockade)>0 && funds>=40 && Count(frontierRoster,CamelLancer)<Math.Max(10,fighters/3) && tick%30==10)
                return CamelLancer;
        }
        if(aggression>=0.75 || IsArmyFocus(focus)) {
            if(crossbows && (paidSupplyReserve==0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud)))
                return Crossbowman;
            if(funds>=100 && Count(frontierRoster,Sword)<Math.Max(10,(fighters*2)/5) && tick%30==0)
                return Sword;
            if(Count(counts,BedouinStockade)>0 && funds>=40 && Count(frontierRoster,CamelLancer)<Math.Max(10,fighters/3) && tick%30==10)
                return CamelLancer;
        }
        if(IsBoomPosture(posture) || IsEconomyFocus(focus)) {
            if(crossbows && (paidSupplyReserve==0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud)))
                return Crossbowman;
            if(bows && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud))
                return Archer;
            if(fighters>=guard && funds<220)
                return -1;
        }
        return 0;
    }

    private void RecruitFrontier(int tick,E.PlayStateReturnData* hud)
    {
        bool policyActive=frontierRecruitPolicyWeights!=null;
        int nativeClock=hud->game_time;
        if(nativeClock<nextFrontierHire || hud->gold<14)return;
        if(closeWorkforceThreat>=7)lastWorkforceAssault=nativeClock;
        else if(nativeClock-lastWorkforceAssault>=1200)emergencyWorkforceHires=0;
        var activeTypes=new HashSet<int>(frontierRoster.Keys);
        if(frontierHireFloor!=null && frontierHireTick!=null)
            foreach(var pair in frontierHireFloor) {
                int hiredTick;
                if(frontierHireTick.TryGetValue(pair.Key,out hiredTick) && tick>=hiredTick && tick-hiredTick<60)
                    activeTypes.Add(pair.Key);
            }
        int total=0, fighters=0;
        foreach(int unitType in activeTypes) {
            int count=EffectiveFrontierCount(unitType,tick);
            if(!IsNonCombatSupportUnit(unitType))total+=count;
            if((unitType>=Archer && unitType<=Knight || unitType>=Bow && unitType<=BedouinDemolisher) &&
                unitType!=SupportSlave && unitType!=BedouinHealer)
                fighters+=count;
        }
        int guard=HomeDefenders(total);
        int melee=EffectiveFrontierCount(Pikeman,tick)+EffectiveFrontierCount(Swordsman,tick)+
            EffectiveFrontierCount(Maceman,tick)+EffectiveFrontierCount(Sword,tick)+EffectiveFrontierCount(BedouinEunuch,tick);
        int shooters=EffectiveFrontierCount(Crossbowman,tick)+EffectiveFrontierCount(Archer,tick)+
            Math.Max(ownMix[0],EffectiveFrontierCount(Sling,tick))+Math.Max(ownMix[1],EffectiveFrontierCount(Bow,tick));
        int horses=Math.Max(ownMix[2],EffectiveFrontierCount(Horse,tick));
        if(!workforce.MayHireRegular(hud->peasants_available_for_troops,PendingWorkplace(nativeClock),
            FrontierTimberServed(hud),FrontierFoodServed(hud))) {
            if(!TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses))
                RecruitWorkforceEmergency(tick,hud);
            return;
        }
        int reserve=FrontierRecruitReserve(hud,fighters,guard,melee);
        int paidSupplyReserve=CopperPaidSupplyReserve(hud);
        if(paidSupplyReserve>reserve) reserve=paidSupplyReserve;
        int wartimeBreadFloor=WartimeBreadEmergencyCashFloor(hud);
        if(wartimeBreadFloor>reserve) reserve=wartimeBreadFloor;
        int pendingDebits=paidSupplyReserve>0 ? 0 : PendingGoldDebits(nativeClock);
        int funds=hud->gold-reserve-pendingDebits;
        if(funds<10) {
            TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses);
            return;
        }
        bool crossbows=Count(counts,StoneBarracks)>0 && hud->resources[GoodCrossbows]>0 && hud->resources[GoodLeatherArmour]>0;
        bool bows=Count(counts,StoneBarracks)>0 && hud->resources[GoodBows]>0;
        frontierRangedComp=EvaluateFrontierRangedComposition(hud);
        // Staff a minimum heavy-melee keep screen (for Castle screen lord) interleaved
        // with shooters so a productive fletcher cannot starve melee protection.
        if(NeedHeavyMeleeScreen(guard,shooters,melee,false) && TryRecruitHeavyMeleeScreen(tick,hud,funds))return;
        // Train Copper's signature horse archers alongside crossbows once an initial
        // shooter and keep-screen core is standing and funds/food permit,
        // letting active Tier A 1:1 patrol recruitment alternate Horse+Engineer cleanly.
        bool tierAPatrolRecruiting=tierAPatrolActive && tick-lastTierAPatrolSurvey<=400 && frontierThreat<5 &&
            (TierAPatrolRidersNeeded>0 || TierAPatrolEngineersNeeded>0) &&
            TierAPatrolPolicy.CanFundTierAPatrol(Count(counts,MercenaryPost)>0,Count(counts,EngineersGuild)>0,hud->gold,hud->total_food);
        if(!policyActive && !tierAPatrolRecruiting && WantCavalryHorseArcher(hud,fighters,shooters,melee,horses,funds) &&
            RecruitFrontierUnit(tick,hud,(Enums.eChimps)Horse))
            return;
        int towerGarrisonSlots=StandingTowerGarrisonSlots();
        if(!policyActive) {
            int rangedGuard=Math.Max(guard,towerGarrisonSlots);
            if(crossbows && EffectiveFrontierCount(Crossbowman,tick)<rangedGuard &&
                (paidSupplyReserve==0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud))) {
                RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_XBOWMAN);return;
            }
            // Immediately recruit zero-leather European Archers (12g) to man tower roofs on early/0-peace
            // and P2-Unlock starts (and on low-grass maps), progressively rotating to Crossbowmen as workshops mature.
            if(bows && (frontierRangedComp.Mode==RangedCompositionMode.MajorityArchers || !crossbows || towerGarrisonSlots>0) &&
                shooters<rangedGuard && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud)) {
                RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ARCHER);return;
            }
            if(towerGarrisonSlots>0 && !crossbows && !bows && Count(counts,MercenaryPost)>0 &&
                shooters<towerGarrisonSlots && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW,hud)) {
                RecruitFrontierUnit(tick,hud,(Enums.eChimps)Bow);return;
            }
        } else {
            // Minimal tower-garrison safety floor when policy is active: only hard-force stocked
            // Crossbowman/Archer up to Math.Min(4, towerGarrisonSlots), never hard-buying 75g Arab Bows.
            int towerFloor=Math.Min(4,towerGarrisonSlots);
            if(shooters<towerFloor) {
                if(crossbows && (paidSupplyReserve==0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud))) {
                    RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_XBOWMAN);return;
                }
                if(bows && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud)) {
                    RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ARCHER);return;
                }
            }
        }
        if(Count(counts,BedouinStockade)>0 && frontierLord!=null && frontierLord.Health<frontierLord.MaxHealth &&
            Count(frontierRoster,BedouinHealer)<2 && funds>110) {
            RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEALER);return;
        }
        int towerMounts=EffectiveFrontierCount(MountedBallista,tick)+EffectiveFrontierCount(Mangonel,tick);
        int wantedTowerEngineers=Math.Min(10,towerMounts*2);
        if(Count(counts,EngineersGuild)>0 && towerMounts>0 && EffectiveFrontierCount(Engineer,tick)<wantedTowerEngineers &&
            funds>=35 && (frontierHomeGuard.Count>=4 || frontierThreat>=5)) {
            RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ENGINEER);return;
        }
        if(tierAPatrolRecruiting) {
            if(TierAPatrolRidersNeeded>0 && TierAPatrolRidersNeeded>=TierAPatrolEngineersNeeded &&
                funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,hud)) {
                if(RecruitFrontierUnit(tick,hud,(Enums.eChimps)Horse))
                    TierAPatrolRidersNeeded--;
                return;
            }
            if(TierAPatrolEngineersNeeded>0 && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ENGINEER,hud)) {
                if(RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ENGINEER))
                    TierAPatrolEngineersNeeded--;
                return;
            }
            if(TierAPatrolRidersNeeded>0 && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,hud)) {
                if(RecruitFrontierUnit(tick,hud,(Enums.eChimps)Horse))
                    TierAPatrolRidersNeeded--;
                return;
            }
        }
        bool allowFieldSiegePrep=!IsDefensivePosture(posture) && !IsBoomPosture(posture);
        int wantedFieldEngineers=IsSiegeFocus(focus) ? 5 : IsAggressivePosture(posture) ? 4 : 3;
        int wantedFieldGuns=IsSiegeFocus(focus) || IsAggressivePosture(posture) ? 3 : 2;
        int minEngFighters=IsSiegeFocus(focus) ? 14 : 18;
        int minEngGold=IsSiegeFocus(focus) ? 240 : 300;
        if(allowFieldSiegePrep && tick>=nextEngineerHire && frontierThreat<5 && fighters>=minEngFighters && Count(counts,EngineersGuild)>0 &&
            freeFieldEngineers<wantedFieldEngineers && Count(frontierRoster,FieldCatapult)+Count(frontierRoster,FieldTrebuchet)<wantedFieldGuns &&
            (designatedEngineer==0 || designatedEngineer==seat) && hud->total_food>=35 && hud->gold>=minEngGold) {
            if(RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ENGINEER))
                nextEngineerHire=tick+100;
            return;
        }
        if(FrontierShieldCrewNeeded>0 && tick-lastShieldCrewSurvey<=200 && frontierThreat<5 && Count(counts,EngineersGuild)>0 &&
            funds>=100 && hud->total_food>=35 && tick%50==0) {
            if(RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ENGINEER))
                FrontierShieldCrewNeeded--;
            return;
        }
        if(RecruitFrontierMoat(tick,hud))return;
        if(!policyActive && Count(counts,MercenaryPost)==0) {
            if(Count(counts,StoneBarracks)>0 && hud->resources[GoodBows]>0 &&
                funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud))
                RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_ARCHER);
            else if(Count(counts,StoneBarracks)>0 && hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0 &&
                funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_PIKEMAN,hud))
                RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_PIKEMAN);
            else if(Count(counts,StoneBarracks)>0 && hud->resources[GoodSwords]>0 && hud->resources[GoodMetalArmour]>0 &&
                funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_SWORDSMAN,hud))
                RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_SWORDSMAN);
            else if(Count(counts,StoneBarracks)>0 && hud->resources[GoodMaces]>0 && hud->resources[GoodLeatherArmour]>0 &&
                funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_MACEMAN,hud))
                RecruitFrontierUnit(tick,hud,Enums.eChimps.CHIMP_TYPE_MACEMAN);
            else if(Count(counts,BedouinStockade)>0 && funds>=25)
                RecruitFrontierUnit(tick,hud,(Enums.eChimps)(funds>=40 && tick%20==0 ? CamelLancer : BedouinSkirmisher));
            else TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses);
            return;
        }
        int type=0;
        // Skirmishers throw replenishing spears but do little in close combat
        // against a column of pikemen and swordsmen. Keep a paid melee reserve.
        if(!policyActive) {
            if(heavyEnemies>=6 && melee<
                    Math.Max(5,Math.Min(heavyEnemies,fighters/3)) && funds>=100 && tick%30!=0)
                type=Sword;
            else if(shooters<guard && (frontierRangedComp.Mode==RangedCompositionMode.MajorityArchers || tick%30!=0 || frontierThreat>=5))
                type=bows && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud) ? Archer
                    : funds>=(frontierRangedComp.Mode==RangedCompositionMode.MajorityArchers ? UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_BOW,hud) : 85) ? Bow : Sling;
            else if((allowFieldSiegePrep || IsSiegeFocus(focus)) && Count(counts,EngineersGuild)>0 && funds>420 &&
                Count(frontierRoster,Engineer)<(specialty==FrontierLords.Specialty.Siege?12:8))
                type=Engineer;
            else if(tick%40==0) type=FrontierSupportRecruitType(hud);
        } else if(Count(counts,MercenaryPost)>0) {
            if((allowFieldSiegePrep || IsSiegeFocus(focus)) && Count(counts,EngineersGuild)>0 && funds>420 &&
                Count(frontierRoster,Engineer)<(specialty==FrontierLords.Specialty.Siege?12:8))
                type=Engineer;
            else if(tick%40==0) type=FrontierSupportRecruitType(hud);
        }
        if(type==0 && Count(counts,StoneBarracks)>0 && hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0 &&
            (Count(counts,MercenaryPost)>0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_PIKEMAN,hud)))
            type=Pikeman;
        if(type==0 && Count(counts,StoneBarracks)>0 && hud->resources[GoodSwords]>0 && hud->resources[GoodMetalArmour]>0 &&
            funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_SWORDSMAN,hud))
            type=Swordsman;
        if(type==0 && Count(counts,StoneBarracks)>0 && hud->resources[GoodMaces]>0 && hud->resources[GoodLeatherArmour]>0 &&
            funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_MACEMAN,hud))
            type=Maceman;
        // The strategic director's posture and focus bias discretionary recruits after the
        // keep, engineer crew, stocked barracks weapons, and allied siege escort have had first call.
        if(type==0 && policyActive) {
            if(funds>=12 || (crossbows && paidSupplyReserve==0 && hud->gold>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud))) {
                FrontierRecruitFeatures features;
                uint legalMask;
                BuildDiscretionaryRecruitInput(tick,hud,fighters,guard,shooters,melee,horses,
                    funds,paidSupplyReserve,crossbows,bows,allowFieldSiegePrep,towerGarrisonSlots,out features,out legalMask);
                FrontierRecruitAction chosen=FrontierRecruitPolicy.SelectAction(
                    ref features,specialty,FrontierRecruitPolicy.ParseFocus(focus),legalMask,frontierRecruitPolicyWeights);
                if(chosen==FrontierRecruitAction.Hold) {
                    if((legalMask & ~1u)==0u)
                        TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses);
                    return;
                }
                type=FrontierRecruitPolicy.ActionToChimpType(chosen);
            } else {
                TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses);
                return;
            }
        }
        if(type==0) {
            int biased=SelectPostureDiscretionaryRecruit(tick,hud,fighters,guard,shooters,melee,horses,funds,paidSupplyReserve,crossbows,bows);
            if(biased<0) return;
            type=biased;
        }
        if(type==0) {
            if(funds<65) {
                // A stockade skirmisher carries a shield, the camel lancer can engage armoured troops.
                if(crossbows && (paidSupplyReserve==0 || funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN,hud))) type=Crossbowman;
                else if(bows && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARCHER,hud)) type=Archer;
                else if(Count(counts,BedouinStockade)>0 && funds>=40 && Count(frontierRoster,CamelLancer)<Math.Max(8,frontierFoes/3)) type=CamelLancer;
                else if(Count(counts,BedouinStockade)>0 && funds>=25) type=BedouinSkirmisher;
                else if(shooters<guard || frontierThreat>=5) type=Sling;
                else {
                    TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses);
                    return;
                }
            }
            else if(frontierThreat>=8 && funds>=85 && shooters<guard+16) type=Bow;
            else if(specialty==FrontierLords.Specialty.Cavalry && funds>=UnitGoldCost(Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,hud) && horses<Math.Max(8,fighters/3)) type=Horse;
            else if(funds>140 && tick%50==0 && horses<(specialty==FrontierLords.Specialty.Cavalry?32:12)) type=Horse;
            else if(allowFieldSiegePrep && Count(counts,BedouinStockade)>0 && Count(frontierRoster,Sapper)<Math.Min(38,8+frontierFoes/4) && tick%30==0) type=Sapper;
            else if(allowFieldSiegePrep && Count(counts,BedouinStockade)>0 && tick%70==0 && Count(frontierRoster,BedouinDemolisher)<10) type=BedouinDemolisher;
            else if(tick%40==0 && ownMix[1]<guard+25) type=paidSupplyReserve>0 && funds<75 ? Sling : Bow;
            else if(allowFieldSiegePrep && assassinOpening && Count(frontierRoster,Assassin)<12 && funds>=80) type=Assassin;
            else if(Count(counts,BedouinStockade)>0 && Count(frontierRoster,CamelLancer)<Math.Max(8,fighters/4)) type=CamelLancer;
            else type=funds>=100 && Count(frontierRoster,Sword)<fighters/3 ? Sword : (paidSupplyReserve>0 && funds<75 ? Sling : Bow);
        }
        if(!RecruitFrontierUnit(tick,hud,(Enums.eChimps)type))
            TryRecruitDefensiveFallback(tick,hud,fighters,guard,shooters,melee,horses);
    }

    private bool IsLordRetreatTileOpen(int x,int y,List<Building> buildings)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=(siegeTerrain ?? Terrain)(x,y);
        if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile) ||
            (tile.logic_layer&MoatFlag)!=0)return false;
        if(buildings!=null) {
            foreach(var b in buildings) {
                int span=IsKeep(b.Type) || TeamEnclosure.Gate(b.Type) ? 6 : TeamEnclosure.Tower(b.Type) ? 4 : 2;
                if(x>=b.X && x<=b.X+span && y>=b.Y && y<=b.Y+span)return false;
            }
        }
        return true;
    }

    private Building LordCurrentKeep(Soldier lord,List<Building> buildings)
    {
        if(lord==null)return null;
        var tile=(siegeTerrain ?? Terrain)(lord.X,lord.Y);
        if(home!=null && (tile.structure_layer==home.Id ||
            lord.X>=home.X && lord.X<=home.X+6 && lord.Y>=home.Y && lord.Y<=home.Y+6 &&
            (lord.Elevation>0 || tile.height_layer>tile.default_height_layer || tile.structure_layer!=0)))
            return home;
        if(buildings==null)return null;
        return buildings.FirstOrDefault(b=>(b.Owner==seat || frontierBuilders!=null && frontierBuilders.Contains(b.Owner)) &&
            IsKeep(b.Type) && (tile.structure_layer==b.Id ||
            lord.X>=b.X && lord.X<=b.X+6 && lord.Y>=b.Y && lord.Y<=b.Y+6 &&
            (lord.Elevation>0 || tile.height_layer>tile.default_height_layer || tile.structure_layer!=0)));
    }

    private struct KeepExit
    {
        public int DoorX, DoorY, GroundX, GroundY, ApproachSteps, ApproachClearance, ExitClearance;
    }

    private static bool LordLink(int x,int y,int nx,int ny,Func<int,int,E.LogicDebugInfo> read)
    {
        int dx=Math.Sign(nx-x),dy=Math.Sign(ny-y);
        if(dx==0 && dy==0)return false;
        // Native directions run clockwise from north (1), east (4), south (16), west (64).
        int link=dx>0 ? dy<0?2:dy>0?8:4 : dx<0 ? dy<0?128:dy>0?32:64 : dy<0?1:16;
        int reverse=((link<<4)|(link>>4))&255;
        return (read(x,y).path_linkage_layer&link)!=0 &&
            (read(nx,ny).path_linkage_layer&reverse)!=0;
    }

    private bool LordStepWalkable(int x,int y,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=read(x,y);
        if(tile.path_connection_layer<=0 || (tile.logic_layer&(0x4000|MoatFlag))!=0)return false;
        if(tile.structure_layer==0 && !TeamEnclosure.Wall(tile))return true;
        if(buildings==null)return false;
        return buildings.Any(b=>b.Id==tile.structure_layer &&
            (b.Owner==seat || alliedLords!=null && alliedLords.Contains(b.Owner)) &&
            (IsKeepDoor(b.Type) || b.Type==Campground && tile.height_layer==tile.default_height_layer ||
                TeamEnclosure.Gate(b.Type) && (closedWorkerGates==null || !closedWorkerGates.ContainsKey(b.Id))));
    }

    private static bool LordSegmentMeleeSafe(int fromX,int fromY,int toX,int toY,List<Soldier> meleeFoes,out int minClearance)
    {
        minClearance=999;
        int steps=SupportDistance(fromX,fromY,toX,toY);
        if(steps<=0) {
            minClearance=meleeFoes.Select(u=>u.Distance(fromX,fromY)).DefaultIfEmpty(999).Min();
            return true;
        }
        for(int step=1;step<=steps;step++) {
            int nx=fromX+(toX-fromX)*step/steps, ny=fromY+(toY-fromY)*step/steps;
            foreach(var foe in meleeFoes) {
                int startDist=SupportDistance(fromX,fromY,foe.X,foe.Y);
                int dist=SupportDistance(nx,ny,foe.X,foe.Y);
                if(dist<minClearance)minClearance=dist;
                if(startDist<10) {
                    int sdx=fromX-foe.X, sdy=fromY-foe.Y;
                    int ndx=nx-foe.X, ndy=ny-foe.Y;
                    if(dist<startDist || ndx*ndx+ndy*ndy<sdx*sdx+sdy*sdy)return false;
                } else if(dist<10) {
                    return false;
                }
            }
        }
        return true;
    }

    private bool LordWithdrawalLegSafe(int fromX,int fromY,int toX,int toY,List<Soldier> meleeFoes,
        List<Building> buildings,Func<int,int,E.LogicDebugInfo> read,out int minClearance)
    {
        minClearance=999;
        int steps=SupportDistance(fromX,fromY,toX,toY);
        if(steps<=0)return false;
        int px=fromX,py=fromY;
        for(int step=1;step<=steps;step++) {
            int nx=fromX+(toX-fromX)*step/steps, ny=fromY+(toY-fromY)*step/steps;
            if(!LordStepWalkable(nx,ny,buildings,read) || !LordLink(px,py,nx,ny,read))return false;
            if(nx!=px && ny!=py && (!LordStepWalkable(nx,py,buildings,read) || !LordStepWalkable(px,ny,buildings,read)))return false;
            foreach(var foe in meleeFoes) {
                int startDist=SupportDistance(fromX,fromY,foe.X,foe.Y);
                int dist=SupportDistance(nx,ny,foe.X,foe.Y);
                if(dist<minClearance)minClearance=dist;
                int required=startDist<10 ? Math.Min(10,startDist+step/2) : 10;
                if(dist<required)return false;
            }
            px=nx;py=ny;
        }
        return true;
    }

    private static bool KeepCellPassable(int x,int y,HashSet<int> keepCells,Func<int,int,E.LogicDebugInfo> read)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || !keepCells.Contains(x*GameWorld.NativeWidth+y))return false;
        var tile=read(x,y);
        return tile.path_connection_layer>0 && (tile.logic_layer&(0x4000|MoatFlag))==0;
    }

    private void CollectReachableKeepExits(Soldier lord,Building keep,List<Building> buildings,List<Soldier> meleeFoes,
        Func<int,int,E.LogicDebugInfo> read,List<KeepExit> safeExits,List<KeepExit> threatenedExits)
    {
        var body=new HashSet<int>();
        for(int x=keep.X-2;x<=keep.X+12;x++)for(int y=keep.Y-2;y<=keep.Y+12;y++)
            if(GameWorld.ContainsCoordinate(x,y) && read(x,y).structure_layer==keep.Id)
                body.Add(x*GameWorld.NativeWidth+y);
        if(body.Count==0)return;
        var entries=buildings==null ? new Dictionary<int,Building>() :
            buildings.Where(b=>b.Owner==keep.Owner && IsKeepDoor(b.Type) &&
                SupportDistance(b.X,b.Y,keep.X+3,keep.Y+3)<=10).ToDictionary(b=>b.Id);
        var camps=buildings==null ? new HashSet<int>() :
            new HashSet<int>(buildings.Where(b=>b.Type==Campground && b.Owner==keep.Owner &&
                SupportDistance(b.X,b.Y,keep.X+3,keep.Y+3)<=12).Select(b=>b.Id));
        int[][] orth={new[]{0,-1},new[]{1,0},new[]{0,1},new[]{-1,0}};
        var attachedEntries=new HashSet<int>();
        foreach(int cell in body) {
            int cx=cell/GameWorld.NativeWidth, cy=cell%GameWorld.NativeWidth;
            foreach(var dir in orth) {
                int nx=cx+dir[0], ny=cy+dir[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                int id=read(nx,ny).structure_layer;
                if(entries.ContainsKey(id))attachedEntries.Add(id);
            }
        }
        var keepCells=new HashSet<int>(body);
        for(int x=keep.X-3;x<=keep.X+13;x++)for(int y=keep.Y-3;y<=keep.Y+13;y++)
            if(GameWorld.ContainsCoordinate(x,y) && attachedEntries.Contains(read(x,y).structure_layer))
                keepCells.Add(x*GameWorld.NativeWidth+y);
        int startKey=lord.X*GameWorld.NativeWidth+lord.Y;
        keepCells.Add(startKey);
        if(!KeepCellPassable(lord.X,lord.Y,keepCells,read))return;

        // Pass 1: all keep/door cells physically reachable from the lord via observed reciprocal links.
        var reachDist=new Dictionary<int,int>{{startKey,0}};
        var reachQueue=new Queue<int>();
        reachQueue.Enqueue(startKey);
        while(reachQueue.Count>0) {
            int cur=reachQueue.Dequeue();
            int cx=cur/GameWorld.NativeWidth, cy=cur%GameWorld.NativeWidth;
            int nextStep=reachDist[cur]+1;
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
                if(dx==0 && dy==0)continue;
                int nx=cx+dx, ny=cy+dy;
                if(!KeepCellPassable(nx,ny,keepCells,read))continue;
                if(dx!=0 && dy!=0 && !KeepCellPassable(nx,cy,keepCells,read) && !KeepCellPassable(cx,ny,keepCells,read))continue;
                if(!LordLink(cx,cy,nx,ny,read))continue;
                int nKey=nx*GameWorld.NativeWidth+ny;
                if(reachDist.ContainsKey(nKey))continue;
                reachDist[nKey]=nextStep;
                reachQueue.Enqueue(nKey);
            }
        }

        // Pass 2: clear keep/door approach from the lord without ever stepping closer to nearby melee.
        var safeDist=new Dictionary<int,int>{{startKey,0}};
        var safeClearance=new Dictionary<int,int>{{startKey,
            meleeFoes.Select(u=>u.Distance(lord.X,lord.Y)).DefaultIfEmpty(999).Min()}};
        var safeQueue=new Queue<int>();
        safeQueue.Enqueue(startKey);
        while(safeQueue.Count>0) {
            int cur=safeQueue.Dequeue();
            int cx=cur/GameWorld.NativeWidth, cy=cur%GameWorld.NativeWidth;
            int nextStep=safeDist[cur]+1;
            int curClear=safeClearance[cur];
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
                if(dx==0 && dy==0)continue;
                int nx=cx+dx, ny=cy+dy;
                if(!KeepCellPassable(nx,ny,keepCells,read))continue;
                if(dx!=0 && dy!=0 && !KeepCellPassable(nx,cy,keepCells,read) && !KeepCellPassable(cx,ny,keepCells,read))continue;
                if(!LordLink(cx,cy,nx,ny,read))continue;
                int nKey=nx*GameWorld.NativeWidth+ny;
                if(safeDist.ContainsKey(nKey))continue;
                int tileClear=999;
                bool tileSafe=true;
                foreach(var foe in meleeFoes) {
                    int startDist=SupportDistance(lord.X,lord.Y,foe.X,foe.Y);
                    int dist=SupportDistance(nx,ny,foe.X,foe.Y);
                    if(dist<tileClear)tileClear=dist;
                    if(startDist<10) {
                        int sdx=lord.X-foe.X, sdy=lord.Y-foe.Y;
                        int ndx=nx-foe.X, ndy=ny-foe.Y;
                        if(dist<startDist || ndx*ndx+ndy*ndy<sdx*sdx+sdy*sdy) {
                            tileSafe=false;
                            break;
                        }
                    } else if(dist<10) {
                        tileSafe=false;
                        break;
                    }
                }
                if(!tileSafe)continue;
                safeDist[nKey]=nextStep;
                safeClearance[nKey]=Math.Min(curClear,tileClear);
                safeQueue.Enqueue(nKey);
            }
        }

        var seen=new HashSet<int>();
        for(int x=keep.X-3;x<=keep.X+13;x++)for(int y=keep.Y-3;y<=keep.Y+13;y++) {
            if(!GameWorld.ContainsCoordinate(x,y))continue;
            int doorKey=x*GameWorld.NativeWidth+y;
            int reachSteps;
            if(!reachDist.TryGetValue(doorKey,out reachSteps))continue;
            var via=read(x,y);
            bool floor=body.Contains(doorKey) && via.height_layer==via.default_height_layer;
            bool door=entries.ContainsKey(via.structure_layer) && attachedEntries.Contains(via.structure_layer);
            if((!floor && !door) || via.path_connection_layer<=0 || (via.logic_layer&(0x4000|MoatFlag))!=0)continue;
            foreach(var dir in orth) {
                int gx=x+dir[0], gy=y+dir[1];
                if(!GameWorld.ContainsCoordinate(gx,gy))continue;
                var ground=read(gx,gy);
                if(ground.path_connection_layer<=0 || TeamEnclosure.Wall(ground) ||
                    (ground.logic_layer&(0x4000|MoatFlag))!=0 ||
                    ground.structure_layer!=0 && !camps.Contains(ground.structure_layer) ||
                    ground.height_layer!=ground.default_height_layer)continue;
                if(!LordLink(x,y,gx,gy,read))continue;
                if(!seen.Add(gx*GameWorld.NativeWidth+gy))continue;
                int safeSteps, segClearance;
                bool doorClear=meleeFoes.All(u=>u.Distance(x,y)>=10 &&
                    u.Distance(gx,gy)>=10 &&
                    u.Distance(x,y)>=lord.Distance(u.X,u.Y) &&
                    u.Distance(gx,gy)>=lord.Distance(u.X,u.Y));
                if(doorClear && safeDist.TryGetValue(doorKey,out safeSteps) && safeSteps<=reachSteps &&
                    LordSegmentMeleeSafe(lord.X,lord.Y,x,y,meleeFoes,out segClearance)) {
                    safeExits.Add(new KeepExit {
                        DoorX=x, DoorY=y, GroundX=gx, GroundY=gy,
                        ApproachSteps=safeSteps,
                        ApproachClearance=Math.Min(safeClearance[doorKey],segClearance),
                        ExitClearance=meleeFoes.Select(u=>Math.Min(u.Distance(x,y),u.Distance(gx,gy))).DefaultIfEmpty(999).Min()
                    });
                } else {
                    threatenedExits.Add(new KeepExit {
                        DoorX=x, DoorY=y, GroundX=gx, GroundY=gy,
                        ApproachSteps=reachSteps
                    });
                }
            }
        }
    }

    private int[] SelectLordWithdrawalTarget(Soldier lord,List<Soldier> ours,List<Soldier> enemies,
        List<Soldier> meleeFoes,List<Building> buildings)
    {
        var read=siegeTerrain ?? Terrain;
        var currentKeep=LordCurrentKeep(lord,buildings);
        var safeExits=new List<KeepExit>();
        var threatenedExits=new List<KeepExit>();
        if(currentKeep!=null) {
            CollectReachableKeepExits(lord,currentKeep,buildings,meleeFoes,read,safeExits,threatenedExits);
            if(safeExits.Count==0)return null;
        }
        var candidates=new List<int[]>();
        var seen=new HashSet<int>();
        Action<int,int> addCandidate=(cx,cy)=>{
            if(!GameWorld.ContainsCoordinate(cx,cy))return;
            int key=cx*GameWorld.NativeWidth+cy;
            if(!seen.Add(key))return;
            if(IsLordRetreatTileOpen(cx,cy,buildings))candidates.Add(new[]{cx,cy});
        };
        int[][] nearOffsets={new[]{-3,0},new[]{3,0},new[]{0,-3},new[]{0,3},new[]{-4,0},new[]{4,0},new[]{0,-4},new[]{0,4}};
        foreach(var unit in ours.Where(u=>FieldSoldier(u) && lord.Distance(u.X,u.Y)<=90)) {
            if(IsLordRetreatTileOpen(unit.X,unit.Y,buildings))addCandidate(unit.X,unit.Y);
            else foreach(var off in nearOffsets)addCandidate(unit.X+off[0],unit.Y+off[1]);
        }
        if(buildings!=null) {
            int[][] keepOffsets={new[]{-8,0},new[]{8,0},new[]{0,-8},new[]{0,8}};
            foreach(var keep in buildings.Where(b=>(b.Owner==seat || frontierBuilders!=null && frontierBuilders.Contains(b.Owner)) &&
                IsKeep(b.Type) && (currentKeep==null || b.Id!=currentKeep.Id))) {
                foreach(var off in keepOffsets)addCandidate(keep.X+3+off[0],keep.Y+3+off[1]);
            }
        }
        int bestScore=int.MinValue;
        int[] best=null;
        foreach(var pos in candidates) {
            int cx=pos[0], cy=pos[1];
            int dist=lord.Distance(cx,cy);
            if(dist<8 || dist>90)continue;
            if(enemies.Any(u=>u.Distance(cx,cy)<12) || meleeFoes.Any(u=>u.Distance(cx,cy)<14))continue;
            int minClearance;
            if(currentKeep!=null) {
                int bestTotalDist=int.MaxValue, bestGroundDist=int.MaxValue;
                KeepExit chosenExit=default(KeepExit);
                bool foundExit=false;
                foreach(var exit in safeExits) {
                    int groundDist=SupportDistance(exit.GroundX,exit.GroundY,cx,cy);
                    int totalDist=exit.ApproachSteps+groundDist;
                    if(totalDist<bestTotalDist) {
                        bestTotalDist=totalDist;
                        bestGroundDist=groundDist;
                        chosenExit=exit;
                        foundExit=true;
                    }
                }
                if(!foundExit)continue;
                // Native move orders receive only the destination tile; reject destinations
                // where a reachable threatened exit is closer or near-tied with the clear exit.
                if(threatenedExits.Any(t=>
                    t.ApproachSteps+SupportDistance(t.GroundX,t.GroundY,cx,cy)<=bestTotalDist+2 ||
                    SupportDistance(t.GroundX,t.GroundY,cx,cy)<=bestGroundDist+2))continue;
                int pathClearance;
                if(!LordWithdrawalLegSafe(chosenExit.GroundX,chosenExit.GroundY,cx,cy,meleeFoes,buildings,read,out pathClearance))continue;
                minClearance=Math.Min(chosenExit.ExitClearance,Math.Min(chosenExit.ApproachClearance,pathClearance));
            } else {
                int pathClearance;
                if(!LordWithdrawalLegSafe(lord.X,lord.Y,cx,cy,meleeFoes,buildings,read,out pathClearance))continue;
                minClearance=pathClearance;
            }
            int defenders=ours.Count(u=>FieldSoldier(u) && u.Distance(cx,cy)<=10);
            int heavyDefenders=ours.Count(u=>FormationHeavy(u) && u.Distance(cx,cy)<=10);
            bool insideCastle=shared!=null && shared.ContainsInterior(cx,cy,2);
            if(defenders<2 && !insideCastle)continue;
            int nearestEnemy=enemies.Select(u=>u.Distance(cx,cy)).DefaultIfEmpty(30).Min();
            int score=defenders*20+heavyDefenders*15+Math.Min(24,minClearance)*8+
                Math.Min(30,nearestEnemy)*4+(insideCastle ? 40 : 0)-dist;
            if(best==null || score>bestScore || score==bestScore && (cx<best[0] || cx==best[0] && cy<best[1])) {
                bestScore=score;
                best=pos;
            }
        }
        return best;
    }

    private bool FrontierLordEndangered(List<Soldier> foes)
    {
        if(frontierLord==null || foes==null)return false;
        bool wounded=frontierLord.MaxHealth>0 && frontierLord.Health<=frontierLord.MaxHealth*3/4;
        for(int i=0;i<foes.Count;i++) {
            var u=foes[i];
            if(!Opposes(u.Owner))continue;
            if(!FieldSoldier(u) && !Siege(u.Type))continue;
            int d=u.Distance(frontierLord.X,frontierLord.Y);
            bool melee=!CastleShooter(u) && !Ranged(u.Type) && !Siege(u.Type);
            if(melee && d<=14)return true;
            if(wounded && d<=24)return true;
        }
        return false;
    }

    private bool ProtectFrontierLord(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings)
    {
        if(frontierLord==null)return false;
        var enemies=foes.Where(u=>FieldSoldier(u) || Siege(u.Type)).ToList();
        var meleeFoes=enemies.Where(u=>!CastleShooter(u) && !Ranged(u.Type) && !Siege(u.Type)).ToList();
        var threats=meleeFoes.Where(u=>u.Distance(frontierLord.X,frontierLord.Y)<=14)
            .OrderBy(u=>u.Distance(frontierLord.X,frontierLord.Y)).ThenByDescending(CastleUnitStrength).ThenBy(u=>u.Serial).ToList();
        var danger=threats.FirstOrDefault();
        if(danger==null)return false;
        var guards=ours.Where(u=>FieldSoldier(u) && u.Distance(frontierLord.X,frontierLord.Y)<=30).ToList();
        if(tick>=nextCloseScreen) {
            var line=guards.Where(u=>FormationHeavy(u) && u.Distance(danger.X,danger.Y)<=22)
                .OrderBy(u=>u.Distance(danger.X,danger.Y)).ThenBy(u=>u.Serial).Take(12).ToList();
            if(line.Count>=2) {
                Order(tick,"Castle screen lord",line,danger.X,danger.Y,new[]{danger.Id});
                nextCloseScreen=tick+450;return true;
            }
        }
        if(tick>=nextCloseDefense) {
            // A shooter may finish its previous shot. Give a different volley a different
            // target when a second heavy is already on the stair.
            var eligible=guards.Where(u=>GuardArcher(u) && (!closeVolleyUntil.ContainsKey(u.Serial) ||
                closeVolleyUntil[u.Serial]<=tick)).ToList();
            foreach(var attacker in threats.OrderBy(u=>closeVolleyTargets.ContainsKey(u.Serial) && closeVolleyTargets[u.Serial]>tick?1:0)
                .ThenBy(u=>u.Distance(frontierLord.X,frontierLord.Y)).ThenBy(u=>u.Health).ThenBy(u=>u.Serial)) {
                var bow=eligible.Where(u=>u.Distance(attacker.X,attacker.Y)<=18).OrderByDescending(u=>u.Type==Crossbowman)
                    .ThenBy(u=>u.Distance(attacker.X,attacker.Y)).ThenBy(u=>u.Serial).Take(8).ToList();
                if(bow.Count<3)continue;
                Order(tick,"Castle close volley",bow,attacker.X,attacker.Y,new[]{attacker.Id});
                foreach(var member in bow)closeVolleyUntil[member.Serial]=tick+600;
                closeVolleyTargets[attacker.Serial]=tick+350;nextCloseDefense=tick+150;return true;
            }
        }
        if(tick<nextLordMove || frontierLord.Health>frontierLord.MaxHealth*3/4 || danger.Distance(frontierLord.X,frontierLord.Y)>6)
            return false;
        // Never target an occupied building/gate tile or route the lord down keep stairs
        // into oncoming melee. Hold the keep top unless a demonstrably safer retreat exists.
        var haven=SelectLordWithdrawalTarget(frontierLord,ours,enemies,meleeFoes,buildings);
        if(haven==null)return false;
        Order(tick,"Withdraw wounded lord",new[]{frontierLord},haven[0],haven[1],new int[0]);
        nextLordMove=tick+1100;return true;
    }

    private bool StationFrontierGuard(int tick,List<Soldier> ours)
    {
        if(tick<nextGuardPost)return false;
        var guards=ours.Where(u=>frontierHomeGuard.Contains(u.Serial) && !towerWatch.Contains(u.Serial)
            && u.Distance(home.X+3,home.Y+3)>6).ToList();
        if(guards.Count<2)return false;
        Order(tick,"Post keep defenders",guards,home.X+3,home.Y+3,new int[0]);
        nextGuardPost=tick+1100;return true;
    }

    // Reproduce the normal selection, engineer build button and placement gesture.
    // The native build can still fail because of gold, space, range or a lost crew.
    // Low-level DLL_TroopSelection cursor-selection hooks remain here (parallel to
    // Shared/Game/TroopOrder.cs); all GameAction and MapAction calls route through PlayerOrders.
    private bool AdvanceSiegePlacement(int tick,E.PlayStateReturnData* hud)
    {
        if(siegeCrew==null) return false;
        int phase=tick-placementTick;
        fixed(int* group=siegeCrew) {
            if(phase==0) {
                playerOrders.CloseTroopsPanel();
                E.DLL_TroopSelection(1,false,false,0,null,false,false,0,null,10,10,false,siegeCrew.Length,group);
            }
            if(phase==1 || phase==2)
                E.DLL_TroopSelection(phase+1,false,false,siegeCrew.Length,group,true,phase==1,0,null,200,200,false,0,null);
            if(siegeBuild==Enums.GameActionCommand.Troops_AttackHere) {
                if(phase==2) {MouseX=siegeX;MouseY=siegeY;}
                if(phase==4) {
                    playerOrders.SetTroopStance(Enums.eMappers.MAPPER_STANCE_STAND);
                    if(siegeRecharge) {
                        playerOrders.RechargeSiegeAmmo();
                        nextAmmoCheck=tick+1200;
                    }
                    playerOrders.OrderAttackHere();
                }
                if(phase==5 || phase==8)E.DLL_TroopSelection(0,false,false,0,null,false,false,0,null,220,220,false,0,null);
                if(phase==6 || phase==7)E.DLL_TroopSelection(0,phase==6,phase==7,0,null,false,false,0,null,220,220,false,0,null);
                if(phase>=10) {siegeCrew=null;siegeRecharge=false;MouseX=MouseY=-1;}
                return true;
            }
            if(phase==4) {
                var mapper=(Enums.eMappers)playerOrders.RequestSiegeBuild(siegeBuild);
                if(!PlayerOrders.IsValidMapper(mapper)) {
                    if(siegeBuild==Enums.GameActionCommand.EngBuild_Catapult || siegeBuild==Enums.GameActionCommand.EngBuild_Trebuchet)
                        Log(tick,"Native siege build command unavailable after crew selection; waiting before retry.");
                    siegeMapper=Enums.eMappers.MAPPER_NULL;siegeCrew=null;siegeRecharge=false;MouseX=MouseY=-1;return true;
                }
                siegeMapper=mapper;
                MouseX=siegeX; MouseY=siegeY;
            }
            if(phase==6) {
                LogEstateOrder(tick,hud,"siege equipment",(int)siegeMapper,siegeX,siegeY,"crew deployment site");
                playerOrders.BeginMapTool(siegeMapper);
            }
            if(phase>=8 && phase<=10) playerOrders.StepMapTool(siegeMapper,siegeX,siegeY,phase-7);
            if(phase>=13) {siegeMapper=Enums.eMappers.MAPPER_NULL;siegeCrew=null;siegeRecharge=false; MouseX=MouseY=-1;}
        }
        return true;
    }

    private bool ChooseBattery(int tick,Building keep,List<Soldier> foes,List<Building> sites)
    {
        if(batteryOwner!=0 && batteryOwner!=keep.Owner) {
            batteryChosen=0;screenRoute=null;batteryScreen.Clear();breachParty.Clear();
            mobileBatteryRoute.Clear();mobileBatteryLeg.Clear();mobileBatteryProgress.Clear();stalledBatteryTargets.Clear();
            breachOuter=breachTick=breachHoldUntil=lastBatteryTarget=0;breachAssault=false;
            nextSiteReview=screenRouteRetry=0;
        }
        batteryOwner=keep.Owner;
        // Keep one destination for the whole deployment. Expiry is a review time,
        // not permission to move the site underneath an escort in transit.
        if(batteryChosen>0 && (batteryChosen>tick || frontierMarching || screenRoute!=null || batteryScreen.Count>0))return true;
        var forts=sites.Where(b=>b.Owner==keep.Owner && (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type))).ToList();
        if(forts.Count==0)return false;
        bool heavyTowers=forts.Any(f=>f.Type==SquareTower || f.Type==RoundTower);
        int standOff=heavyTowers?74:54;
        int best=int.MaxValue,bx=0,by=0;
        for(int dx=-104;dx<=104;dx+=8)for(int dy=-104;dy<=104;dy+=8) {
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))<32)continue;
            int x=keep.X+dx,y=keep.Y+dy,avoidUntil;
            if(unreachableBatterySites.TryGetValue(x*800+y,out avoidUntil) && avoidUntil>tick)continue;
            if(!SiegeGround(x,y) || !SiegeGround(x-2,y) || !SiegeGround(x+2,y) || !SiegeGround(x,y-2) || !SiegeGround(x,y+2))continue;
            int range=forts.Min(f=>ShotDistance(x,y,f.X+3,f.Y+3));
            if(range<(heavyTowers?68:44) || range>(heavyTowers?78:72))continue;
            int approach=SupportDistance(home.X,home.Y,x,y);
            int risk=BatteryApproachRisk(x,y,forts,foes);
            int cost=risk*3+Math.Abs(range-standOff)*4+approach/3;
            if(cost>=best)continue;
            best=cost;bx=x;by=y;
        }
        if(best==int.MaxValue)return false;
        batteryX=bx;batteryY=by;batteryChosen=tick+18000;
        screenRoute=null;screenLeg=screenRetries=0;
        Log(tick,"Siege battery committed at "+batteryX+","+batteryY+".");
        return true;
    }

    private bool EngineerAvailable(Soldier unit,int tick)
    {
        int until;
        return !IsShieldCrew(unit) && (!crewBusyUntil.TryGetValue(unit.Serial,out until) || until<=tick);
    }

    private bool OperateBattery(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud)
    {
        if(peaceActive || frontierThreat>=Math.Max(7,frontierHomeGuard.Count/2))return false;
        var guns=ours.Where(u=>u.Type==FieldCatapult || u.Type==FieldTrebuchet).OrderBy(u=>u.Serial).ToList();
        var live=new HashSet<uint>(ours.Select(u=>u.Serial));
        if(pendingSiegeBuilders!=null) {
            var built=guns.FirstOrDefault(g=>g.Type==pendingSiegeType && g.Distance(pendingSiegeX,pendingSiegeY)<=5 && !staffedSiegePieces.Contains(g.Serial));
            if(built!=null) {
                // Native construction installs its builders as crew. They become
                // unselectable and their census coordinates can stay at the build
                // site when the piece moves; proximity is not a loss of staffing.
                foreach(var serial in pendingSiegeBuilders)assignedSiegeCrew[serial]=built.Serial;
                staffedSiegePieces.Add(built.Serial);crewedAt[built.Serial]=tick;
                Log(tick,"Native siege piece "+built.Type+" constructed with "+pendingSiegeBuilders.Count+" paid engineers.");
                pendingSiegeBuilders=null;
            } else if(tick-pendingSiegeTick>1800) {
                foreach(var serial in pendingSiegeBuilders)crewBusyUntil[serial]=tick+3000;
                pendingSiegeBuilders=null;Log(tick,"Native siege placement was not confirmed; retaining the crew for another site.");
            }
        }
        staffedSiegePieces.RemoveWhere(id=>guns.All(g=>g.Serial!=id));
        foreach(var serial in assignedSiegeCrew.Keys.ToList()) {
            if(!guns.Any(g=>g.Serial==assignedSiegeCrew[serial]) || !live.Contains(serial) && !staffedSiegePieces.Contains(assignedSiegeCrew[serial]))
                assignedSiegeCrew.Remove(serial);
            else crewBusyUntil[serial]=tick+3000;
        }
        var crew=ours.Where(u=>u.Type==Engineer && !assignedSiegeCrew.ContainsKey(u.Serial) && EngineerAvailable(u,tick) &&
            (!assignedTowerCrew.ContainsKey(u.Serial) || !ours.Any(g=>IsDefensiveTowerMount(g.Type) && g.Serial==assignedTowerCrew[u.Serial]))).ToList();
        if(guns.Count==0 && !frontierMarching && (IsDefensivePosture(posture) || IsBoomPosture(posture)))return false;
        if(designatedEngineer>0 && designatedEngineer!=seat && guns.Count==0)return false;
        if(tick<nextSiteReview && guns.Count==0)return false;
        if(crew.Count<2 && guns.Count==0)return false;
        if(!ChooseBattery(tick,enemy,foes,sites)) {nextSiteReview=tick+2400;return false;}

        // Observe the target on every census, including while a volley is in flight.
        var previousTarget=sites.FirstOrDefault(b=>b.Id==lastBatteryTarget && b.Owner==enemy.Owner);
        if(lastBatteryTarget!=0 && previousTarget!=null && previousTarget.Health<lastBatteryHealth) {
            Log(tick,"Bombardment target health fell from "+lastBatteryHealth+" to "+previousTarget.Health+".");
            batteryLastProgress=tick;lastBatteryHealth=previousTarget.Health;
        }
        if(lastBatteryTarget!=0 && previousTarget==null) {
            Log(tick,"Bombardment target removed; surveying passage before assault.");
            int removedX=destroyedFortX, removedY=destroyedFortY;
            int[] removedPos;
            if(trackedEnemyForts!=null && trackedEnemyForts.TryGetValue(lastBatteryTarget,out removedPos)) {
                removedX=removedPos[0]; removedY=removedPos[1];
                trackedEnemyForts.Remove(lastBatteryTarget);
            }
            if(removedX>0 && !IsBreachBlacklisted(tick,removedX,removedY) && HasVerifiedBreachAround(removedX,removedY,sites)) {
                enemyFortDestroyed=true; destroyedFortX=removedX; destroyedFortY=removedY; nextStorm=0;
            }
            lastBatteryTarget=0;breachTick=0;nextBombard=0;
        }
        foreach(var piece in guns) {
            int assigned=assignedSiegeCrew.Count(pair=>pair.Value==piece.Serial);
            if(assigned<SiegeCrewSize(piece))staffedSiegePieces.Remove(piece.Serial);
            if(assigned>=SiegeCrewSize(piece))continue;
            int retry;
            if(crewedAt.TryGetValue(piece.Serial,out retry) && tick-retry<2400)continue;
            var men=crew.Where(u=>u.Distance(piece.X,piece.Y)<70).OrderBy(u=>u.Distance(piece.X,piece.Y)).ThenBy(u=>u.Serial)
                .Take(SiegeCrewSize(piece)-assigned).ToList();
            if(men.Count==0)continue;
            foreach(var man in men) {assignedSiegeCrew[man.Serial]=piece.Serial;crewBusyUntil[man.Serial]=tick+3000;}
            Order(tick,"Crew siege engine",men,piece.X,piece.Y,new[]{piece.Id});crewedAt[piece.Serial]=tick;return true;
        }
        foreach(var piece in guns) {
            if(assignedSiegeCrew.Count(pair=>pair.Value==piece.Serial)<SiegeCrewSize(piece))continue;
            var actualCrew=ours.Where(u=>assignedSiegeCrew.ContainsKey(u.Serial) && assignedSiegeCrew[u.Serial]==piece.Serial).ToList();
            if(!staffedSiegePieces.Contains(piece.Serial) && actualCrew.Count(u=>u.Distance(piece.X,piece.Y)<=2)<SiegeCrewSize(piece)) {
                int retry=crewedAt[piece.Serial];
                if(tick-retry>=4500) {
                    foreach(var man in actualCrew)assignedSiegeCrew.Remove(man.Serial);
                    crewedAt.Remove(piece.Serial);
                    Log(tick,"Siege crew did not arrive; releasing its assignment for a new approach.");
                }
                continue;
            }
            staffedSiegePieces.Add(piece.Serial);
            int fireReview;
            if(tick<nextBombard || siegeFireReview.TryGetValue(piece.Serial,out fireReview) && tick<fireReview)continue;
            var target=sites.Where(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type)) &&
                    ShotDistance(piece.X,piece.Y,b.X+3,b.Y+3)<=BombardRange(piece) && piece.Distance(b.X+3,b.Y+3)>=16 &&
                    (!stalledBatteryTargets.ContainsKey(b.Id) || tick>=stalledBatteryTargets[b.Id]))
                .OrderByDescending(b=>b.Id==lastBatteryTarget).ThenByDescending(b=>TeamEnclosure.Gate(b.Type))
                .ThenBy(b=>piece.Distance(b.X+3,b.Y+3)).ThenBy(b=>b.Id).FirstOrDefault();
            if(target==null) {
                int wallX,wallY;
                if(FindBlockingEnemyWallInRange(piece,sites,out wallX,out wallY)) {
                    siegeCrew=new[]{piece.Id};siegeX=wallX;siegeY=wallY;placementTick=tick;
                    siegeBuild=Enums.GameActionCommand.Troops_AttackHere;
                    siegeRecharge=hud->resources[GoodStone]>=10 && tick>=nextAmmoCheck;
                    Log(tick,"Bombard blocking enemy wall: native attack-here with "+piece.Type+" at "+siegeX+","+siegeY+".");
                    AdvanceSiegePlacement(tick,hud);
                    siegeFireReview[piece.Serial]=tick+1800;nextBombard=tick+100;return true;
                }
                continue;
            }
            if(lastBatteryTarget==target.Id && tick-batteryLastProgress>=6500) {
                stalledBatteryTargets[target.Id]=tick+9000;lastBatteryTarget=0;nextBombard=tick+600;
                Log(tick,"Bombardment made no measured damage; suspending this target and holding the screen.");
                continue;
            }
            if(lastBatteryTarget!=target.Id) {
                lastBatteryTarget=target.Id;lastBatteryHealth=target.Health;batteryLastProgress=tick;
            }
            // Attack Here changes the native troop mode; it returns no build
            // mapper. Complete its ordinary ground right-click after selection.
            siegeCrew=new[]{piece.Id};siegeX=target.X+3;siegeY=target.Y+3;placementTick=tick;
            siegeBuild=Enums.GameActionCommand.Troops_AttackHere;
            siegeRecharge=hud->resources[GoodStone]>=10 && tick>=nextAmmoCheck;
            Log(tick,"Bombard fortification: native attack-here with "+piece.Type+" at "+siegeX+","+siegeY+"; target health "+target.Health+".");
            AdvanceSiegePlacement(tick,hud);
            siegeFireReview[piece.Serial]=tick+1800;nextBombard=tick+100;return true;
        }

        // Reserve a stable company; replacing it on every tick resets the native formation.
        batteryScreen.IntersectWith(live);
        batteryScreen.RemoveWhere(id=>frontierHomeGuard.Contains(id) || reliefParty.Contains(id) || reliefHomeGuard.Contains(id) ||
            ours.Any(u=>u.Serial==id && (FrontierSupportReserved(u) || GateApproachReserved(u) || towerWatch.Contains(id))));
        var escorts=ours.Where(u=>batteryScreen.Contains(u.Serial)).ToList();
        if(escorts.Count<4) {
            escorts=ours.Where(u=>FieldSoldier(u) && !frontierHomeGuard.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial) &&
                !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) &&
                !GateApproachReserved(u) && !towerWatch.Contains(u.Serial) &&
                (BatteryShooter(u) || BatteryHeavy(u)))
                .OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).ToList();
            int limit=Math.Min(16,Math.Max(4,escorts.Count/2));
            var heavy=escorts.Where(BatteryHeavy).Take(Math.Min(6,Math.Max(2,(limit+1)/2))).ToList();
            escorts=heavy.Concat(escorts.Where(BatteryShooter).Take(limit-heavy.Count))
                .Concat(escorts.Where(BatteryHeavy).Skip(heavy.Count)).Take(limit).ToList();
            if(escorts.Count<4)return false;
            batteryScreen.Clear();batteryScreen.UnionWith(escorts.Select(u=>u.Serial));screenRoute=null;
        }
        screeningUntil=tick+4000;
        int quorum=Math.Max(4,(escorts.Count+1)/2);
        bool covered=escorts.Count(u=>u.Distance(batteryX,batteryY)<=14)>=quorum;
        // A long approach should carry a mobile piece with its paid crew. Waiting
        // for the escort to finish the entire march strands all engineers at home.
        if(!covered && guns.Count==0 && crew.Count>=2 && hud->gold>=260 && tick>=nextBattery && pendingSiegeBuilders==null) {
            var builders=crew.OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).Take(2).ToList();
            var place=(from dx in Enumerable.Range(-5,11) from dy in Enumerable.Range(-5,11)
                let x0=builders[0].X+dx let y0=builders[0].Y+dy
                where Math.Max(Math.Abs(dx),Math.Abs(dy))>=2 && SiegeBuildGround(x0,y0) &&
                    !foes.Any(u=>FieldSoldier(u) && u.Distance(x0,y0)<35)
                orderby Math.Abs(Math.Max(Math.Abs(dx),Math.Abs(dy))-3),x0,y0 select new[]{x0,y0}).FirstOrDefault();
            if(place!=null) {
                int x=place[0],y=place[1];
                foreach(var man in builders)crewBusyUntil[man.Serial]=tick+700;
                pendingSiegeBuilders=builders.Select(u=>u.Serial).ToList();pendingSiegeType=FieldCatapult;
                pendingSiegeX=x;pendingSiegeY=y;pendingSiegeTick=tick;
                siegeCrew=builders.Select(u=>u.Id).ToArray();siegeX=x;siegeY=y;placementTick=tick;
                siegeBuild=Enums.GameActionCommand.EngBuild_Catapult;AdvanceSiegePlacement(tick,hud);nextBattery=tick+2400;
                Log(tick,"Construct mobile catapult before the screened march.");return true;
            }
        }
        int screenStepCooldown=IsSiegeFocus(focus) || IsAggressivePosture(posture) ? 1200 : 1500;
        int batteryStepCooldown=IsSiegeFocus(focus) || IsAggressivePosture(posture) ? 1400 : 1800;
        int maxBatteryGuns=IsSiegeFocus(focus) ? 4 : 3;
        if(!covered) {
            bool enemyFortress=sites.Any(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type)));
            if(!frontierMarching && !OwnKeepReadyForOffensiveSiege(tick,sites,ours,frontierFoes,enemyFortress))return false;
            if(tick<nextBatteryScreen || tick<screenRouteRetry)return false;
            if(screenRoute==null) {
                var lead=escorts.OrderBy(u=>u.Distance(batteryX,batteryY)).ElementAt(escorts.Count/2);
                var forts=sites.Where(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type))).ToList();
                screenRoute=FindGateRoute(lead.X,lead.Y,batteryX,batteryY,forts,foes,sites);
                if(screenRoute==null) {
                    // Only blacklist truly disconnected island/cliff battery sites; do not poison
                    // valid battery sites when our own worker gates are temporarily closed.
                    if(!OwnPerimeterBlockedByClosedGates(lead.X,lead.Y,sites)) {
                        unreachableBatterySites[batteryX*800+batteryY]=tick+18000;
                        batteryChosen=0;
                    }
                    screenRouteRetry=tick+1800;nextSiteReview=tick+1800;
                    Log(tick,"Battery route unavailable; holding engineers at home.");return false;
                }
                screenLeg=0;screenRouteX=batteryX;screenRouteY=batteryY;screenLastProgress=tick;screenDistance=int.MaxValue;
            }
            while(screenLeg<screenRoute.Count-1 && escorts.Count(u=>u.Distance(screenRoute[screenLeg][0],screenRoute[screenLeg][1])<=9)>=quorum) {
                screenLeg++;screenDistance=int.MaxValue;screenLastProgress=tick;screenRetries=0;
            }
            var waypoint=screenRoute[screenLeg];
            int distance=escorts.OrderBy(u=>u.Distance(waypoint[0],waypoint[1])).ElementAt(quorum-1).Distance(waypoint[0],waypoint[1]);
            if(distance<=screenDistance-3) {screenDistance=distance;screenLastProgress=tick;}
            if(tick-screenLastProgress>=6000) {
                screenRetries++;screenLastProgress=tick;
                if(screenRetries>=2) {
                    Order(tick,"Regroup siege column",escorts,home.X+3,home.Y+3,new int[0]);
                    batteryScreen.Clear();screenRoute=null;nextSiteReview=screenRouteRetry=tick+9000;
                    Log(tick,"Battery escort stalled twice; recalling it before another deployment.");return true;
                }
                screenRoute=null;screenRouteRetry=tick+900;return false;
            }
            // Keep mobile artillery one verified waypoint behind its screen.
            // Its engineers stay assigned while the native piece moves.
            var follow=screenRoute[Math.Max(0,screenLeg-1)];
            var mobile=guns.FirstOrDefault(g=>g.Type==FieldCatapult && g.Distance(follow[0],follow[1])>8 &&
                assignedSiegeCrew.Count(pair=>pair.Value==g.Serial)>=2);
            if(mobile!=null && tick>=nextBattery && (screenLeg>0 || escorts.Count(u=>u.Distance(follow[0],follow[1])<=10)>=quorum)) {
                if(MoveBatteryPiece(tick,mobile,follow[0],follow[1]))return true;
            }
            Order(tick,"Screen battery site",escorts,waypoint[0],waypoint[1],new int[0]);
            nextBatteryScreen=tick+screenStepCooldown;return true;
        }
        if(tick<nextBattery)return false;
        // Catapults are mobile; trebuchets must be built at the final firing site.
        // Give available engineers a turn to advance and assemble a stationary
        // battery even while a mobile catapult is still on a long approach.
        foreach(var gun in guns.Where(g=>g.Type==FieldCatapult && g.Distance(batteryX,batteryY)>10 &&
            (crew.Count<3 || guns.Any(u=>u.Type==FieldTrebuchet) || (tick/1800)%2==0))) {
            List<int[]> route;
            if(!mobileBatteryRoute.TryGetValue(gun.Serial,out route)) {
                route=FindGateRoute(gun.X,gun.Y,batteryX,batteryY,sites.Where(b=>b.Owner==enemy.Owner &&
                    (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type))).ToList(),foes,sites);
                if(route==null)continue;
                mobileBatteryRoute[gun.Serial]=route;mobileBatteryLeg[gun.Serial]=0;
            }
            int leg=mobileBatteryLeg[gun.Serial];
            while(leg<route.Count-1 && gun.Distance(route[leg][0],route[leg][1])<=7)leg++;
            mobileBatteryLeg[gun.Serial]=leg;
            if(MoveBatteryPiece(tick,gun,route[leg][0],route[leg][1]))return true;
        }
        if(guns.Count>=maxBatteryGuns || crew.Count<2 || hud->gold<260 || pendingSiegeBuilders!=null)return false;
        var near=crew.Where(u=>u.Distance(batteryX,batteryY)<13).OrderBy(u=>u.Distance(batteryX,batteryY)).ThenBy(u=>u.Serial).ToList();
        int range=sites.Where(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type)))
            .Select(b=>ShotDistance(batteryX,batteryY,b.X+3,b.Y+3)).DefaultIfEmpty(100).Min();
        bool trebuchet=range>54 || guns.Any(g=>g.Type==FieldCatapult);
        int needed=trebuchet?3:2;
        if(near.Count>=needed) {
            var builders=near.Take(needed).ToList();
            var pad=ForwardSiegePad(builders[0],ours,foes,batteryX,batteryY);
            if(pad!=null) {
                int x=pad[0],y=pad[1];
                foreach(var man in builders)crewBusyUntil[man.Serial]=tick+700;
                pendingSiegeBuilders=builders.Select(u=>u.Serial).ToList();pendingSiegeType=trebuchet?FieldTrebuchet:FieldCatapult;
                pendingSiegeX=x;pendingSiegeY=y;pendingSiegeTick=tick;
                siegeCrew=builders.Select(u=>u.Id).ToArray();siegeX=x;siegeY=y;placementTick=tick;
                siegeBuild=trebuchet?Enums.GameActionCommand.EngBuild_Trebuchet:Enums.GameActionCommand.EngBuild_Catapult;
                AdvanceSiegePlacement(tick,hud);nextBattery=tick+batteryStepCooldown;return true;
            }
            nextBattery=tick+1200;return false;
        }
        var deploying=crew.Where(u=>u.Distance(batteryX,batteryY)>=13).OrderBy(u=>u.Distance(batteryX,batteryY))
            .ThenBy(u=>u.Serial).Take(needed-near.Count).ToList();
        if(deploying.Count==0)return false;
        // Use the surveyed route for engineers too; a direct move can cross the castle.
        var routeToSite=FindGateRoute(deploying[0].X,deploying[0].Y,batteryX,batteryY,
            sites.Where(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type))).ToList(),foes,sites);
        if(routeToSite==null) {nextBattery=tick+3000;return false;}
        var point=routeToSite.FirstOrDefault(p=>deploying.Any(u=>u.Distance(p[0],p[1])>8)) ?? new[]{batteryX,batteryY};
        Order(tick,"Castle deploy siege engineers",deploying,point[0],point[1],new int[0]);nextBattery=tick+1500;return true;
    }

    private bool ProtectEconomicSites(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites)
    {
        if(tick<peaceEndTick)return false;
        if(tick>=nextOutpostSurvey) {
            nextOutpostSurvey=tick+1400;resourceUndefended=0;
            var industry=sites.Where(b=>b.Owner==seat && FrontierResourceBuilding(b)
                && Math.Max(Math.Abs(home.X-b.X),Math.Abs(home.Y-b.Y))>28).ToList();
            var danger=foes.Where(u=>FieldSoldier(u) || Siege(u.Type)).ToList();
            var hub=industry.Select(b=>new {site=b, value=industry.Count(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y))<24),
                    pressure=danger.Count(u=>u.Distance(b.X,b.Y)<40)})
                .Where(b=>b.value>=2 && b.pressure>0).OrderByDescending(b=>b.value).ThenByDescending(b=>b.pressure)
                .ThenBy(b=>b.site.Id).FirstOrDefault();
            if(hub!=null) {resourceAnchorX=hub.site.X;resourceAnchorY=hub.site.Y;resourceUndefended=hub.pressure;}
        }
        if(resourceUndefended==0) {resourcePatrol.RemoveWhere(id=>!IsTierAPatrolRider(id));return false;}
        if(tierAPatrolActive && patrolShieldByRider!=null && patrolShieldByRider.Count>0 && resourceUndefended<=patrolShieldByRider.Count*2)
            return false;
        var forts=sites.Where(CastleOwnFort).ToList();
        var patrol=ours.Where(u=>(Ranged(u.Type)||u.Type==Pikeman) && !frontierColumn.Contains(u.Serial) &&
                !frontierHomeGuard.Contains(u.Serial) && !castleFlank.Contains(u.Serial) && !castlePosting.Contains(u.Serial) &&
                !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !towerWatch.Contains(u.Serial) &&
                !batteryScreen.Contains(u.Serial) && !FrontierSupportReserved(u) && !GateApproachReserved(u) && !ClearancePartyReserved(u) &&
                !IsTierAPatrolRider(u.Serial) && !CastleOnTower(u,forts))
            .OrderByDescending(u=>resourcePatrol.Contains(u.Serial)).ThenByDescending(u=>u.Type==Horse)
            .ThenBy(u=>u.Distance(resourceAnchorX,resourceAnchorY)).ThenBy(u=>u.Serial)
            .Take(Math.Min(ours.Count/3,Math.Min(40,Math.Max(10,resourceUndefended)))).ToList();
        var homeThreat=foes.Where(u=>(FieldSoldier(u)||Siege(u.Type)) && u.Distance(home.X,home.Y)<=55).ToList();
        var homeReserve=ours.Where(u=>FieldSoldier(u) && !patrol.Contains(u) && u.Distance(home.X,home.Y)<=75).ToList();
        var fieldThreat=foes.Where(u=>(FieldSoldier(u)||Siege(u.Type)) && u.Distance(resourceAnchorX,resourceAnchorY)<35).ToList();
        if(homeReserve.Count<16 || CastleStrength(homeReserve)<CastleStrength(homeThreat)*1.25 ||
            CastleStrength(patrol)<CastleStrength(fieldThreat)*1.35) {
            var returning=ours.Where(u=>resourcePatrol.Contains(u.Serial) && !IsTierAPatrolRider(u.Serial) && u.Distance(home.X,home.Y)>16).ToList();
            resourcePatrol.RemoveWhere(id=>!IsTierAPatrolRider(id));
            if(returning.Count>=3 && tick>=nextOutpostGuard) {
                Order(tick,"Recall resource defense",returning,home.X+3,home.Y+3,new int[0]);nextOutpostGuard=tick+1200;return true;
            }
            return false;
        }
        resourcePatrol.RemoveWhere(id=>!IsTierAPatrolRider(id));resourcePatrol.UnionWith(patrol.Select(u=>u.Serial));
        if(patrol.Count<4 || tick<nextOutpostGuard)return false;
        var threat=foes.Where(u=>(FieldSoldier(u)||Siege(u.Type)) && u.Distance(resourceAnchorX,resourceAnchorY)<35)
            .OrderByDescending(u=>Siege(u.Type)).ThenBy(u=>u.Distance(resourceAnchorX,resourceAnchorY)).FirstOrDefault();
        if(threat==null) return false;
        Order(tick,"Defend working farms and mines",patrol,threat.X,threat.Y,new[]{threat.Id});
        nextOutpostGuard=tick+950;return true;
    }

    private bool BatteryFormationPoint(int x,int y,out int px,out int py)
    {
        for(int radius=0;radius<=3;radius++)for(int dx=-radius;dx<=radius;dx++)for(int dy=-radius;dy<=radius;dy++) {
            if(!SiegeGround(x+dx,y+dy))continue;
            px=x+dx;py=y+dy;return true;
        }
        px=py=0;return false;
    }

    private bool FormBatteryScreen(int tick,Soldier train,List<Soldier> screen,List<Soldier> foes)
    {
        var heavy=screen.Where(BatteryHeavy).OrderBy(u=>u.Serial).ToList();
        var shooters=screen.Where(BatteryShooter).OrderBy(u=>u.Serial).ToList();
        if(heavy.Count<2 || shooters.Count<2)return false;
        var threat=foes.Where(u=>(FieldSoldier(u)||Siege(u.Type)) && u.Distance(train.X,train.Y)<=42)
            .OrderBy(u=>u.Distance(train.X,train.Y)).ThenBy(u=>u.Serial).FirstOrDefault();
        if(threat==null && (train.Distance(batteryX,batteryY)>18 || screen.Count(u=>u.Distance(train.X,train.Y)<=24)<4))return false;
        if(tick<nextBatteryFormation)return false;
        int tx=threat==null?enemy.X:threat.X,ty=threat==null?enemy.Y:threat.Y;
        int dx=tx-train.X,dy=ty-train.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
        int fx,fy,rx,ry,bx,by;
        if(!BatteryFormationPoint(train.X+dx*8/span,train.Y+dy*8/span,out fx,out fy) ||
            !BatteryFormationPoint(train.X+dx*2/span,train.Y+dy*2/span,out rx,out ry) ||
            !BatteryFormationPoint(train.X-dx*6/span,train.Y-dy*6/span,out bx,out by) ||
            SupportDistance(fx,fy,rx,ry)>14 || (fx-rx)*dx+(fy-ry)*dy<=0)return false;
        for(int step=1;step<=8;step++)if(!SiegeGround(rx+(fx-rx)*step/8,ry+(fy-ry)*step/8))return false;
        batteryFrontX=fx;batteryFrontY=fy;batteryRangedX=rx;batteryRangedY=ry;batteryReserveX=bx;batteryReserveY=by;
        int reserveCount=heavy.Count>=3?Math.Max(1,heavy.Count/3):0;
        var line=heavy.Take(heavy.Count-reserveCount).ToList();var reserve=heavy.Skip(line.Count).ToList();
        var pressure=foes.Where(u=>FieldSoldier(u) && u.Distance(train.X,train.Y)<=20).ToList();
        bool covered=shooters.Count(u=>u.Distance(rx,ry)<=4)>=2;
        bool weak=line.Average(u=>u.MaxHealth==0?1:(double)u.Health/u.MaxHealth)<0.45 ||
            pressure.Count>0 && CastleStrength(pressure)>CastleStrength(screen)*1.4;
        if(weak || !covered && pressure.Count>0 && line.Any(u=>shooters.All(r=>r.Distance(u.X,u.Y)>18))) {
            Order(tick,"Castle battery regroup",screen,bx,by,new int[0]);nextBatteryFormation=tick+1500;
            batteryFormationReady=false;screeningUntil=tick+2500;
            Log(tick,"Battery screen regrouping behind the guns to restore ranged cover.");return true;
        }
        if(!covered) {
            Order(tick,"Castle battery ranged line",shooters,rx,ry,new int[0]);nextBatteryFormation=tick+650;
            batteryFormationReady=false;return true;
        }
        // Stand at a bounded point facing the threat. No chase order can draw
        // the heavy infantry beyond the shooters' measured supporting distance.
        var forward=line.Where(u=>u.Distance(fx,fy)>3).ToList();
        if(forward.Count>0) {
            Order(tick,"Castle battery heavy line",forward,fx,fy,new int[0]);nextBatteryFormation=tick+650;
            batteryFormationReady=false;return true;
        }
        var rear=reserve.Where(u=>u.Distance(bx,by)>4).ToList();
        if(rear.Count>0) {
            Order(tick,"Castle battery reserve",rear,bx,by,new int[0]);nextBatteryFormation=tick+650;return true;
        }
        bool realCover=line.All(u=>shooters.Count(r=>r.Distance(u.X,u.Y)<=18)>=2);
        if(realCover && !batteryFormationReady) {
            Log(tick,"Battery formation confirmed: "+line.Count+" heavy infantry ahead of "+shooters.Count+
                " shooters, "+reserve.Count+" in reserve; engineers behind the line.");
            batteryFormationReady=true;
        }
        nextBatteryFormation=tick+500;return false;
    }

    private bool ProtectOwnBattery(int tick,List<Soldier> ours,List<Soldier> foes)
    {
        if(peaceActive)return false;
        var train=ours.Where(u=>(u.Type==FieldCatapult || u.Type==FieldTrebuchet ||
            u.Type==Engineer && !assignedTowerCrew.ContainsKey(u.Serial) && !IsShieldCrew(u) && u.Elevation==0) && u.Distance(home.X,home.Y)>55)
            .OrderByDescending(u=>u.Type!=Engineer).ThenBy(u=>u.Distance(enemy.X,enemy.Y)).ThenBy(u=>u.Serial).FirstOrDefault();
        if(frontierThreat>=8 || coverOwner>0) {batteryScreen.Clear();screeningUntil=0;batteryFormationReady=false;return false;}
        if(train==null) {
            if(tick>=screeningUntil)batteryScreen.Clear();
            return false;
        }
        var available=ours.Where(u=>(BatteryShooter(u)||BatteryHeavy(u)) && !frontierHomeGuard.Contains(u.Serial) &&
            !resourcePatrol.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) &&
            !FrontierSupportReserved(u) && !GateApproachReserved(u) && !towerWatch.Contains(u.Serial)).ToList();
        var screen=available.Where(u=>batteryScreen.Contains(u.Serial)).ToList();
        if(screen.Count<4) {
            var heavy=available.Where(BatteryHeavy).OrderBy(u=>u.Distance(train.X,train.Y)).Take(6).ToList();
            screen=heavy.Concat(available.Where(BatteryShooter).OrderBy(u=>u.Distance(train.X,train.Y)).Take(10)).ToList();
            if(screen.Count<4)return false;
            batteryScreen.Clear();batteryScreen.UnionWith(screen.Select(u=>u.Serial));
        } else if(!screen.Any(BatteryHeavy)) {
            // Add nearby heavy reinforcements without replacing a company in transit.
            var join=available.Where(u=>BatteryHeavy(u) && u.Distance(train.X,train.Y)<=30).Take(Math.Max(0,16-screen.Count)).ToList();
            screen.AddRange(join);batteryScreen.UnionWith(join.Select(u=>u.Serial));
        }
        if(FormBatteryScreen(tick,train,screen,foes))return true;
        if(tick<screeningUntil && !foes.Any(u=>FieldSoldier(u) && u.Distance(train.X,train.Y)<30))return false;
        if(screen.Count<4 || tick<nextBatteryScreen)return false;
        // Keep the formation intact while it shadows a close threat. Melee hold
        // in front; shooters and the reserve never receive the same attack target.
        if(screen.Count(BatteryHeavy)>=2 && screen.Count(BatteryShooter)>=2)return false;
        int x,y;
        if(!SupportPoint(train.X,train.Y,home.X,home.Y,foes,6,out x,out y))return false;
        var marching=screen.Where(u=>u.Distance(x,y)>10).ToList();
        if(marching.Count==0)return false;
        Order(tick,"Castle escort siege crew",marching,x,y,new int[0]);nextBatteryScreen=tick+1250;return true;
    }

    private bool IsBreachBlacklisted(int tick,int x,int y,int radius=12)
    {
        if(breachBlacklistedPoints==null || breachBlacklistedPoints.Count==0 || x<=0 && y<=0)return false;
        for(int i=breachBlacklistedPoints.Count-1;i>=0;i--) {
            var entry=breachBlacklistedPoints[i];
            if(tick>=entry[2]) {
                breachBlacklistedPoints.RemoveAt(i);
                continue;
            }
            if(Math.Max(Math.Abs(x-entry[0]),Math.Abs(y-entry[1]))<=radius)return true;
        }
        return false;
    }

    private void BlacklistBreachPoint(int tick,int x,int y)
    {
        if(x<=0 && y<=0)return;
        if(breachBlacklistedPoints==null)breachBlacklistedPoints=new List<int[]>();
        int until=tick+BreachBlacklistTicks;
        for(int i=breachBlacklistedPoints.Count-1;i>=0;i--) {
            if(tick>=breachBlacklistedPoints[i][2]) breachBlacklistedPoints.RemoveAt(i);
            else if(Math.Max(Math.Abs(x-breachBlacklistedPoints[i][0]),Math.Abs(y-breachBlacklistedPoints[i][1]))<=6) {
                breachBlacklistedPoints[i][2]=Math.Max(breachBlacklistedPoints[i][2],until);
                return;
            }
        }
        breachBlacklistedPoints.Add(new[]{x,y,until});
    }

    private void ClearStalledBreachAndResumeSiege(int tick,int x1,int y1,int x2,int y2,string reason)
    {
        BlacklistBreachPoint(tick,x1,y1);
        BlacklistBreachPoint(tick,x2,y2);
        if(breachOuter>0)
            BlacklistBreachPoint(tick,breachX+breachOuter*breachDx,breachY+breachOuter*breachDy);
        enemyFortDestroyed=false;
        destroyedFortX=destroyedFortY=0;
        breachPassable=false;
        breachAssault=false;
        breachParty.Clear();
        breachHoldUntil=0;
        breachLastProgress=0;
        breachDistance=0;
        breachTick=0;
        nextBombard=0;
        if(siegeFireReview!=null)siegeFireReview.Clear();
        nextStorm=tick+1800;
        Log(tick,reason+"; clearing breach flag, blacklisting false breach for "+BreachBlacklistTicks+" ticks, and resuming siege bombardment.");
    }

    private static bool IsLargeGateStructureType(int type)
    {
        return type==47 || type==48 || type>=131 && type<=134;
    }

    private void BuildEnemyBreachObstacleSets(List<Building> sites,out HashSet<int> blockedEnemyGateCells,
        out HashSet<int> blockedEnemyFortIds,out HashSet<int> walkableEnemyStructureIds)
    {
        blockedEnemyGateCells=new HashSet<int>();
        blockedEnemyFortIds=new HashSet<int>();
        walkableEnemyStructureIds=new HashSet<int>();
        var list=sites ?? lastSurveyBuildings;
        if(enemy==null || list==null)return;
        for(int i=0;i<list.Count;i++) {
            var b=list[i];
            if(b==null)continue;
            if(IsKeepDoor(b.Type) || b.Type==WheatFarm || b.Type==Orchard || b.Type==HopsFarm || b.Type==DairyFarm) {
                walkableEnemyStructureIds.Add(b.Id);
            }
            if(b.Owner!=enemy.Owner)continue;
            if(TeamEnclosure.Gate(b.Type)) {
                blockedEnemyFortIds.Add(b.Id);
                int span=IsLargeGateStructureType(b.Type) ? 7 : 5;
                for(int dx=0;dx<span;dx++) for(int dy=0;dy<span;dy++) {
                    int gx=b.X+dx, gy=b.Y+dy;
                    if(GameWorld.ContainsCoordinate(gx,gy))
                        blockedEnemyGateCells.Add(gx*GameWorld.NativeWidth+gy);
                }
            } else if(TeamEnclosure.Tower(b.Type)) {
                blockedEnemyFortIds.Add(b.Id);
            }
        }
    }

    private static bool BreachTilePassable(int x,int y,E.LogicDebugInfo tile,int enemyKeepId,
        HashSet<int> blockedEnemyGateCells,HashSet<int> blockedEnemyFortIds,HashSet<int> walkableEnemyStructureIds)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        if(tile.path_connection_layer<=0)return false;
        if(TeamEnclosure.Wall(tile))return false;
        if((tile.logic_layer & BreachBlockedTerrainMask)!=0)return false;
        int key=x*GameWorld.NativeWidth+y;
        if(blockedEnemyGateCells!=null && blockedEnemyGateCells.Contains(key))return false;
        if(tile.structure_layer!=0 && tile.structure_layer!=enemyKeepId) {
            if(blockedEnemyFortIds!=null && blockedEnemyFortIds.Contains(tile.structure_layer))return false;
            if(walkableEnemyStructureIds==null || !walkableEnemyStructureIds.Contains(tile.structure_layer))return false;
        }
        return true;
    }

    private static int BreachTileElevation(E.LogicDebugInfo tile)
    {
        return tile.default_height_layer>0 ? tile.default_height_layer : tile.height_layer;
    }

    private HashSet<int> ComputeEnemyKeepReachableGround(List<Building> sites,int maxRadius=115)
    {
        var reachable=new HashSet<int>();
        if(enemy==null)return reachable;
        var read=SiegeTerrainRead();
        if(read==null)return reachable;
        HashSet<int> blockedEnemyGateCells, blockedEnemyFortIds, walkableEnemyStructureIds;
        BuildEnemyBreachObstacleSets(sites,out blockedEnemyGateCells,out blockedEnemyFortIds,out walkableEnemyStructureIds);
        int cx=enemy.X+3, cy=enemy.Y+3;
        int minX=Math.Max(0,cx-maxRadius), maxX=Math.Min(GameWorld.NativeWidth-1,cx+maxRadius);
        int minY=Math.Max(0,cy-maxRadius), maxY=Math.Min(GameWorld.NativeWidth-1,cy+maxRadius);
        int spanX=maxX-minX+1, spanY=maxY-minY+1;
        var cache=new E.LogicDebugInfo[spanX*spanY];
        var cached=new bool[spanX*spanY];
        Func<int,int,E.LogicDebugInfo> readCached=(px,py)=>{
            int idx=(px-minX)*spanY+(py-minY);
            if(!cached[idx]) { cached[idx]=true; cache[idx]=read(px,py); }
            return cache[idx];
        };
        var queue=new Queue<int>();
        Action<int,int> trySeed=(sx,sy)=>{
            if(sx<minX || sx>maxX || sy<minY || sy>maxY)return;
            var tile=readCached(sx,sy);
            if(!BreachTilePassable(sx,sy,tile,enemy.Id,blockedEnemyGateCells,blockedEnemyFortIds,walkableEnemyStructureIds))return;
            int key=sx*GameWorld.NativeWidth+sy;
            if(reachable.Add(key)) queue.Enqueue(key);
        };
        // Seed all walkable ground tiles immediately around the enemy keep footprint and enemy lord.
        for(int sx=enemy.X-1;sx<=enemy.X+7;sx++) for(int sy=enemy.Y-1;sy<=enemy.Y+7;sy++) trySeed(sx,sy);
        if(enemyLord!=null) {
            for(int sx=enemyLord.X-3;sx<=enemyLord.X+3;sx++) for(int sy=enemyLord.Y-3;sy<=enemyLord.Y+3;sy++) trySeed(sx,sy);
        }
        int[] dxs={0,1,0,-1}, dys={-1,0,1,0};
        int[] outBits={1,4,16,64}, inBits={16,64,1,4};
        while(queue.Count>0) {
            int cur=queue.Dequeue();
            int x=cur/GameWorld.NativeWidth, y=cur%GameWorld.NativeWidth;
            var curTile=readCached(x,y);
            int curH=BreachTileElevation(curTile);
            for(int dir=0;dir<4;dir++) {
                int nx=x+dxs[dir], ny=y+dys[dir];
                if(nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                int nKey=nx*GameWorld.NativeWidth+ny;
                if(reachable.Contains(nKey))continue;
                if(curTile.path_linkage_layer!=0 && (curTile.path_linkage_layer & outBits[dir])==0)continue;
                var nextTile=readCached(nx,ny);
                if(!BreachTilePassable(nx,ny,nextTile,enemy.Id,blockedEnemyGateCells,blockedEnemyFortIds,walkableEnemyStructureIds))continue;
                if(nextTile.path_linkage_layer!=0 && (nextTile.path_linkage_layer & inBits[dir])==0)continue;
                if(Math.Abs(BreachTileElevation(nextTile)-curH)>16)continue;
                reachable.Add(nKey);
                queue.Enqueue(nKey);
            }
        }
        return reachable;
    }

    private static bool IsNearReachableSet(int x,int y,HashSet<int> reachable,int radius=1)
    {
        if(reachable==null || reachable.Count==0)return false;
        for(int dx=-radius;dx<=radius;dx++) for(int dy=-radius;dy<=radius;dy++) {
            int px=x+dx, py=y+dy;
            if(GameWorld.ContainsCoordinate(px,py) && reachable.Contains(px*GameWorld.NativeWidth+py))return true;
        }
        return false;
    }

    internal bool BreachPathClear(int startX,int startY,List<Building> sites=null)
    {
        if(enemy==null || !GameWorld.ContainsCoordinate(startX,startY))return false;
        int dist=Math.Max(Math.Abs(startX-(enemy.X+3)),Math.Abs(startY-(enemy.Y+3)));
        int radius=Math.Min(160,Math.Max(115,dist+16));
        var reachable=ComputeEnemyKeepReachableGround(sites,radius);
        return IsNearReachableSet(startX,startY,reachable,1);
    }

    private bool HasVerifiedBreachAround(int fx,int fy,List<Building> sites)
    {
        if(enemy==null)return false;
        var reachable=ComputeEnemyKeepReachableGround(sites,115);
        if(reachable.Count==0)return false;
        int cx=enemy.X+3, cy=enemy.Y+3;
        int vx=fx-cx, vy=fy-cy;
        int len=Math.Max(1,Math.Max(Math.Abs(vx),Math.Abs(vy)));
        for(int step=4;step<=16;step+=4) {
            int ox=fx+vx*step/len, oy=fy+vy*step/len;
            if(GameWorld.ContainsCoordinate(ox,oy) && IsNearReachableSet(ox,oy,reachable,2))return true;
        }
        if(batteryX>0 && batteryY>0 && IsNearReachableSet(batteryX,batteryY,reachable,2))return true;
        return false;
    }

    private bool FindBlockingEnemyWallInRange(Soldier piece,List<Building> sites,out int wallX,out int wallY)
    {
        wallX=wallY=0;
        if(enemy==null || piece==null)return false;
        var read=SiegeTerrainRead();
        if(read==null)return false;
        int cx=enemy.X+3, cy=enemy.Y+3;
        int vx=piece.X-cx, vy=piece.Y-cy;
        int dist=Math.Max(1,Math.Max(Math.Abs(vx),Math.Abs(vy)));
        double nx=(double)vx/dist, ny=(double)vy/dist;
        double px=-ny, py=nx;
        int range=BombardRange(piece);
        int bestScore=int.MaxValue;
        for(int off=-21;off<=21;off+=3) {
            for(int d=Math.Min(90,dist-4);d>=10;d--) {
                int x=(int)Math.Round(cx+d*nx+off*px);
                int y=(int)Math.Round(cy+d*ny+off*py);
                if(!GameWorld.ContainsCoordinate(x,y))continue;
                if(piece.Distance(x,y)<16 || ShotDistance(piece.X,piece.Y,x,y)>range)continue;
                var tile=read(x,y);
                if(!TeamEnclosure.Wall(tile))continue;
                int score=Math.Abs(off)*4+piece.Distance(x,y);
                if(score<bestScore) {
                    bestScore=score; wallX=x; wallY=y;
                }
                break;
            }
        }
        return bestScore<int.MaxValue;
    }

    private bool BreachLaneClear(int depth,List<Building> sites=null,HashSet<int> enemyReachable=null)
    {
        if(enemy==null || depth<=0)return false;
        var read=SiegeTerrainRead();
        HashSet<int> blockedEnemyGateCells, blockedEnemyFortIds, walkableEnemyStructureIds;
        BuildEnemyBreachObstacleSets(sites,out blockedEnemyGateCells,out blockedEnemyFortIds,out walkableEnemyStructureIds);
        // A damaged outer course is not a passage. Check a three-tile lane all
        // the way to the inner landing, including every moat, gatehouse, and masonry layer.
        for(int d=depth;d>=Math.Max(3,breachInner);d--)for(int width=-1;width<=1;width++) {
            int x=breachX+d*breachDx-width*breachDy,y=breachY+d*breachDy+width*breachDx;
            if(!GameWorld.ContainsCoordinate(x,y))return false;
            var tile=read(x,y);
            if(!BreachTilePassable(x,y,tile,enemy.Id,blockedEnemyGateCells,blockedEnemyFortIds,walkableEnemyStructureIds))return false;
        }
        int landingX=breachX+depth*breachDx, landingY=breachY+depth*breachDy;
        int innerX=breachX+Math.Max(3,breachInner)*breachDx, innerY=breachY+Math.Max(3,breachInner)*breachDy;
        var reachable=enemyReachable ?? ComputeEnemyKeepReachableGround(sites,Math.Min(160,Math.Max(115,depth+20)));
        return IsNearReachableSet(landingX,landingY,reachable,1) && IsNearReachableSet(innerX,innerY,reachable,1);
    }

    private bool FindBreach(int tick,List<Soldier> foes,List<Building> sites=null)
    {
        var effSites=sites ?? lastSurveyBuildings;
        if(tick<breachTick && breachOuter>0) {
            int curInnerX=breachX+breachInner*breachDx, curInnerY=breachY+breachInner*breachDy;
            int curOuterX=breachX+breachOuter*breachDx, curOuterY=breachY+breachOuter*breachDy;
            if(IsBreachBlacklisted(tick,curInnerX,curInnerY) || IsBreachBlacklisted(tick,curOuterX,curOuterY)) {
                breachPassable=false;
            } else {
                breachPassable=BreachLaneClear(breachOuter,effSites);
            }
            return true;
        }
        var read=SiegeTerrainRead();
        var enemyReachable=ComputeEnemyKeepReachableGround(effSites,115);
        HashSet<int> blockedEnemyGateCells, blockedEnemyFortIds, walkableEnemyStructureIds;
        BuildEnemyBreachObstacleSets(effSites,out blockedEnemyGateCells,out blockedEnemyFortIds,out walkableEnemyStructureIds);
        int best=int.MaxValue;
        for(int side=0;side<4;side++) {
            int dx=side==0?1:side==1?-1:0,dy=side==2?1:side==3?-1:0;
            for(int offset=-27;offset<=27;offset+=3) {
                int ax=enemy.X+3-dy*offset,ay=enemy.Y+3+dx*offset;
                int walls=0,moats=0,outer=0;bool blocked=false;
                // Stop at an inner landing outside the keep's own footprint.
                // Keep foundations are not an infantry path through the curtain.
                for(int d=96;d>=10;d--) {
                    int x=ax+d*dx,y=ay+d*dy;
                    if(!GameWorld.ContainsCoordinate(x,y)){blocked=true;break;}
                    var tile=read(x,y);
                    bool wet=(tile.logic_layer&MoatFlag)!=0;
                    bool gateCell=blockedEnemyGateCells.Contains(x*GameWorld.NativeWidth+y);
                    bool wall=TeamEnclosure.Wall(tile) || gateCell;
                    if(!wall && !wet && !BreachTilePassable(x,y,tile,enemy.Id,blockedEnemyGateCells,blockedEnemyFortIds,walkableEnemyStructureIds)) {blocked=true;break;}
                    if(wet || wall) {outer=Math.Max(outer,d);if(wet)moats++;else walls++;}
                }
                if(blocked || walls+moats>18)continue;
                int landing=Math.Max(54,outer+4),x0=ax+landing*dx,y0=ay+landing*dy;
                if(!SiegeGround(x0,y0))continue;
                int ix0=ax+10*dx, iy0=ay+10*dy;
                bool verifiedOpen=walls==0 && moats==0 &&
                    IsNearReachableSet(x0,y0,enemyReachable,1) &&
                    IsNearReachableSet(ix0,iy0,enemyReachable,1) &&
                    !IsBreachBlacklisted(tick,ix0,iy0) &&
                    !IsBreachBlacklisted(tick,x0,y0);
                // Reject off-center rays that miss a compact intact castle (0 walls crossed along ray,
                // yet no walkable ground path exists from outer landing into the enemy keep!).
                if(walls==0 && moats==0 && !verifiedOpen)continue;
                int destroyedBonus=enemyFortDestroyed && destroyedFortX>0 &&
                    Math.Abs((destroyedFortX-ax)*dy-(destroyedFortY-ay)*dx)<=8 &&
                    (destroyedFortX-ax)*dx+(destroyedFortY-ay)*dy>0 ? -16 : 0;
                int openBonus=verifiedOpen ? -40 : 0;
                int cost=walls*8+moats*12+destroyedBonus+openBonus+SupportDistance(batteryX,batteryY,x0,y0)/2+
                    foes.Count(u=>(Ranged(u.Type)||Siege(u.Type)) && u.Distance(x0,y0)<35)*10;
                if(cost>=best)continue;
                best=cost;breachX=ax;breachY=ay;breachDx=dx;breachDy=dy;breachDepth=outer;breachOuter=landing;breachInner=10;
            }
        }
        breachTick=tick+1800;
        if(best==int.MaxValue){breachOuter=0;breachPassable=false;return false;}
        int selInnerX=breachX+breachInner*breachDx, selInnerY=breachY+breachInner*breachDy;
        int selOuterX=breachX+breachOuter*breachDx, selOuterY=breachY+breachOuter*breachDy;
        breachPassable=!IsBreachBlacklisted(tick,selInnerX,selInnerY) &&
            !IsBreachBlacklisted(tick,selOuterX,selOuterY) &&
            BreachLaneClear(breachOuter,effSites,enemyReachable);
        return true;
    }

    private bool WorkBreach(int tick,List<Soldier> field,List<Soldier> foes,bool decisiveBreach=false,bool overwhelmingBreach=false,List<Building> sites=null)
    {
        if(peaceActive)return false;
        var effSites=sites ?? lastSurveyBuildings;
        if(enemyFortDestroyed && destroyedFortX>0 && IsBreachBlacklisted(tick,destroyedFortX,destroyedFortY)) {
            enemyFortDestroyed=false; destroyedFortX=destroyedFortY=0;
        }
        bool foundLane=FindBreach(tick,foes,effSites);
        bool openPassage=foundLane && breachPassable || enemyFortDestroyed && decisiveBreach;
        var suitable=field.Where(u=>BreachAssaultUnit(u) && !frontierHomeGuard.Contains(u.Serial) &&
            !batteryScreen.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial) && !reliefParty.Contains(u.Serial) &&
            !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) && !GateApproachReserved(u)).ToList();
        if(!openPassage) {
            breachParty.Clear();breachHoldUntil=0;breachAssault=false;breachLastProgress=0;breachDistance=0;
            if(!foundLane)return false;
            var read=SiegeTerrainRead();
            // Stone is the battery's job. Send dedicated sappers only to fill a
            // nearby, screened moat; ordinary infantry hold outside the curtain.
            int wetDepth=0;
            for(int d=breachOuter;d>=Math.Max(3,breachInner);d--)if((read(breachX+d*breachDx,breachY+d*breachDy).logic_layer&MoatFlag)!=0){wetDepth=d;break;}
            if(wetDepth==0 || tick<nextStorm)return false;
            int wx=breachX+wetDepth*breachDx,wy=breachY+wetDepth*breachDy;
            var sappers=suitable.Where(u=>u.Type==Sapper && u.Distance(wx,wy)<=18).Take(8).ToList();
            if(sappers.Count<4 || foes.Any(u=>(Ranged(u.Type)||Siege(u.Type)) && u.Distance(wx,wy)<34))return false;
            Order(tick,"Fill siege crossing",sappers,wx,wy,new int[0]);nextStorm=tick+1800;return true;
        }
        int innerX,innerY;
        if(foundLane && breachPassable && breachOuter>0) {
            innerX=breachX+breachInner*breachDx;
            innerY=breachY+breachInner*breachDy;
        } else if(destroyedFortX>0 && enemy!=null) {
            innerX=(destroyedFortX+enemy.X+3)/2;
            innerY=(destroyedFortY+enemy.Y+3)/2;
        } else {
            innerX=enemyLord!=null ? enemyLord.X : enemy.X+3;
            innerY=enemyLord!=null ? enemyLord.Y : enemy.Y+3;
        }
        if(decisiveBreach && enemyLord!=null) {
            var assaultMelee=field.Where(u=>BreachAssaultUnit(u) && !frontierHomeGuard.Contains(u.Serial) &&
                !resourcePatrol.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) &&
                !FrontierSupportReserved(u) && !GateApproachReserved(u))
                .OrderBy(u=>u.Distance(innerX,innerY)).ThenBy(u=>u.Serial).ToList();
            var assaultSupport=field.Where(u=>!BreachAssaultUnit(u) && !frontierHomeGuard.Contains(u.Serial) &&
                !batteryScreen.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial) && !reliefParty.Contains(u.Serial) &&
                !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) && !GateApproachReserved(u))
                .OrderBy(u=>u.Distance(innerX,innerY)).ThenBy(u=>u.Serial).ToList();
            var column=assaultMelee.Concat(assaultSupport).ToList();
            if(column.Count<4)return false;
            var enemyReachable=ComputeEnemyKeepReachableGround(effSites,115);
            var orderedByLord=column.OrderBy(u=>u.Distance(enemyLord.X,enemyLord.Y)).ToList();
            int vanguardIndex=Math.Min(orderedByLord.Count-1,Math.Min(3,orderedByLord.Count/4));
            int curDist=orderedByLord[vanguardIndex].Distance(enemyLord.X,enemyLord.Y);
            var insideKeep=orderedByLord.Where(u=>u.Distance(enemyLord.X,enemyLord.Y)<=20 &&
                IsNearReachableSet(u.X,u.Y,enemyReachable,2)).ToList();
            if(breachLastProgress==0 || curDist<=breachDistance-4 || insideKeep.Count>=4) {
                breachDistance=breachLastProgress==0 ? curDist : Math.Min(breachDistance,curDist);
                breachLastProgress=tick;
            } else if(tick-breachLastProgress>=BreachStallTimeoutTicks && insideKeep.Count<4) {
                ClearStalledBreachAndResumeSiege(tick,innerX,innerY,destroyedFortX,destroyedFortY,
                    "Breach exploitation stalled outside enemy keep perimeter (dist "+curDist+" for "+(tick-breachLastProgress)+" ticks)");
                return false;
            }
            if(tick<nextStorm)return false;
            breachParty.UnionWith(column.Select(u=>u.Serial));
            var blockers=foes.Where(u=>(FieldSoldier(u) || Siege(u.Type)) &&
                (u.Distance(innerX,innerY)<=14 || u.Distance(enemyLord.X,enemyLord.Y)<=20))
                .OrderBy(u=>u.Distance(innerX,innerY)).ThenBy(u=>u.Serial).ToList();
            int stormCooldown=FrontierSiegeBreachCooldown();
            if(insideKeep.Count>=4) {
                if(blockers.Count>=4 && !insideKeep.Any(u=>u.Distance(enemyLord.X,enemyLord.Y)<=16) && assaultMelee.Count<blockers.Count*2) {
                    var lead=blockers[0];
                    Order(tick,"Clear breach defenders",column,lead.X,lead.Y,new[]{lead.Id});
                    breachAssault=true;nextStorm=tick+Math.Min(1200,stormCooldown);return true;
                }
                Order(tick,"Strike enemy lord",column,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                breachAssault=true;nextStorm=tick+stormCooldown;return true;
            }
            if(blockers.Count>=4 && column.Any(u=>u.Distance(blockers[0].X,blockers[0].Y)<=32) && assaultMelee.Count<blockers.Count*2) {
                var lead=blockers[0];
                Order(tick,"Clear breach defenders",column,lead.X,lead.Y,new[]{lead.Id});
            } else if(overwhelmingBreach) {
                Order(tick,"Strike enemy lord",column,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
            } else {
                Order(tick,"Exploit verified breach",column,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
            }
            breachAssault=true;nextStorm=tick+stormCooldown;return true;
        }
        if(breachAssault) {
            var active=suitable.Where(u=>breachParty.Contains(u.Serial)).ToList();
            if(active.Count<4) {
                breachAssault=false;breachParty.Clear();breachHoldUntil=0;breachLastProgress=0;breachDistance=0;nextStorm=tick+2400;return false;
            }
            int goalX=enemyLord!=null ? enemyLord.X : innerX;
            int goalY=enemyLord!=null ? enemyLord.Y : innerY;
            var enemyReachable=ComputeEnemyKeepReachableGround(effSites,115);
            int activeDist=active.OrderBy(u=>u.Distance(goalX,goalY)).ElementAt(Math.Min(3,active.Count-1)).Distance(goalX,goalY);
            int insideCount=active.Count(u=>u.Distance(goalX,goalY)<=20 && IsNearReachableSet(u.X,u.Y,enemyReachable,2));
            if(breachLastProgress==0 || activeDist<=breachDistance-4 || insideCount>=4) {
                breachDistance=breachLastProgress==0 ? activeDist : Math.Min(breachDistance,activeDist);
                breachLastProgress=tick;
            } else if(tick-breachLastProgress>=BreachStallTimeoutTicks && insideCount<4) {
                ClearStalledBreachAndResumeSiege(tick,innerX,innerY,destroyedFortX,destroyedFortY,
                    "Breach assault stalled outside enemy keep perimeter (dist "+activeDist+" for "+(tick-breachLastProgress)+" ticks)");
                return false;
            }
            return false;
        }
        if(tick<nextStorm)return false;
        var arrived=suitable.Where(u=>breachParty.Contains(u.Serial) && u.Distance(innerX,innerY)<=7).ToList();
        if(breachParty.Count>0 && arrived.Count>=4) {
            if(breachHoldUntil==0) {
                breachHoldUntil=tick+900;
                Log(tick,"Breach infantry reached the inner landing; holding to verify the crossing.");
                nextStorm=tick+900;return false;
            }
            if(tick>=breachHoldUntil && foes.Count(u=>FieldSoldier(u) && u.Distance(innerX,innerY)<12)<=arrived.Count && enemyLord!=null) {
                Order(tick,"Exploit verified breach",arrived,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                breachAssault=true;breachLastProgress=tick;
                breachDistance=arrived.OrderBy(u=>u.Distance(enemyLord.X,enemyLord.Y)).ElementAt(Math.Min(3,arrived.Count-1)).Distance(enemyLord.X,enemyLord.Y);
                nextStorm=tick+1800;return true;
            }
            return false;
        }
        if(breachParty.Count>0) {
            var crossing=suitable.Where(u=>breachParty.Contains(u.Serial)).ToList();
            if(crossing.Count<4) {breachParty.Clear();breachHoldUntil=0;breachLastProgress=0;breachDistance=0;nextStorm=tick+2400;return false;}
            int distance=crossing.OrderBy(u=>u.Distance(innerX,innerY)).ElementAt(3).Distance(innerX,innerY);
            if(distance<=breachDistance-4){breachDistance=distance;breachLastProgress=tick;}
            if(tick-breachLastProgress>=BreachStallTimeoutTicks) {
                if(breachOuter>0)
                    Order(tick,"Regroup siege column",crossing,breachX+breachOuter*breachDx,breachY+breachOuter*breachDy,new int[0]);
                ClearStalledBreachAndResumeSiege(tick,innerX,innerY,destroyedFortX,destroyedFortY,
                    "Breach crossing stalled before reaching inner landing");
                return true;
            }
            return false;
        }
        var party=suitable.Where(u=>u.Distance(batteryX,batteryY)<=65 || u.Distance(innerX,innerY)<=40)
            .OrderBy(u=>u.Distance(innerX,innerY)).ThenBy(u=>u.Serial).Take(24).ToList();
        if(party.Count<4)return false;
        breachParty.UnionWith(party.Select(u=>u.Serial));
        breachLastProgress=tick;breachDistance=party.OrderBy(u=>u.Distance(innerX,innerY)).ElementAt(3).Distance(innerX,innerY);
        Order(tick,"Castle cross verified breach",party,innerX,innerY,new int[0]);nextStorm=tick+1800;return true;
    }

    internal int FrontierSiegeMusterTarget(int defenders,bool fortress,bool decisiveBreach)
    {
        int desired;
        if(!fortress) {
            desired=Math.Max(28,Math.Min(70,defenders*2));
        } else if(decisiveBreach) {
            desired=Math.Min(60,Math.Max(40,defenders*3/2));
        } else {
            int cap=frontierMilestone=="muster" ? 140 :
                (specialty==FrontierLords.Specialty.Siege || specialty==FrontierLords.Specialty.Food) ? 120 : 110;
            int floor=frontierMilestone=="muster" ? 90 :
                (specialty==FrontierLords.Specialty.Siege || specialty==FrontierLords.Specialty.Food) ? 70 : 60;
            desired=Math.Min(cap,Math.Max(floor,defenders*2+12));
        }
        if(IsDefensivePosture(posture)) {
            desired=Math.Min(140,(desired*5+3)/4);
        } else if(IsBoomPosture(posture)) {
            desired=Math.Min(130,Math.Max(36,(desired*6+4)/5));
        } else if(IsRaidPosture(posture)) {
            if(fortress && !decisiveBreach && !IsSiegeFocus(focus)) desired=Math.Min(130,(desired*23+19)/20);
            else if(!fortress) desired=Math.Max(24,(desired*9)/10);
        } else if(IsAggressivePosture(posture)) {
            int minFloor=fortress && !decisiveBreach ? 44 : 24;
            desired=Math.Max(minFloor,(desired*4)/5);
        }
        if(IsSiegeFocus(focus) && fortress && !decisiveBreach && !IsDefensivePosture(posture) && !IsBoomPosture(posture))
            desired=Math.Max(44,desired-6);
        return Math.Max(24,desired-Math.Min(desired/2,frontierAllies));
    }

    private int FrontierSiegeMarchCooldown()
    {
        if(IsAggressivePosture(posture)) return 1800;
        if(IsDefensivePosture(posture) || IsBoomPosture(posture)) return 3000;
        return 2400;
    }

    private int FrontierSiegeBreachCooldown()
    {
        return IsAggressivePosture(posture) ? 1200 : 1500;
    }

    private bool OffensiveSiegePriorityActive(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites)
    {
        if(peaceActive || home==null || enemy==null || enemyLord==null)return false;
        if(frontierThreat>0 || closeWorkforceThreat>0 || castleDefenseStarted>0)return false;
        if(foes.Any(u=>(FieldSoldier(u) || Siege(u.Type)) && u.Distance(home.X,home.Y)<=75))return false;
        if(DetectThreateningSiegeEngines(foes,sites,false).Count>0)return false;
        var field=ours.Where(u=>FieldSoldier(u) && !frontierHomeGuard.Contains(u.Serial) && !castleFlank.Contains(u.Serial)).ToList();
        if(frontierMarching && field.Count>=12)return true;
        if(IsDefensivePosture(posture) || IsBoomPosture(posture))return false;
        bool fortress=sites!=null && sites.Any(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type)));
        if(!OwnKeepReadyForOffensiveSiege(tick,sites,ours,frontierFoes,fortress))return false;
        int minField=IsAggressivePosture(posture) ? 32 : 40;
        int minCombined=IsAggressivePosture(posture) ? 24 : 30;
        return field.Count>=minField && field.Count+frontierAllies>=Math.Max(minCombined,frontierFoes*3/2);
    }

    private bool DispatchSiegeReplacements(int tick,List<Soldier> replacements,List<Soldier> foes,List<Building> sites,bool fortress,bool decisiveBreach)
    {
        if(replacements==null || replacements.Count==0)return false;
        if(!fortress || decisiveBreach) {
            foreach(var u in replacements)frontierColumn.Add(u.Serial);
            Order(tick,"Strike enemy lord",replacements,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
            nextReplacementMarch=tick+FrontierSiegeMarchCooldown();
            return true;
        }
        if(!ChooseBattery(tick,enemy,foes,sites))return false;
        foreach(var u in replacements)frontierColumn.Add(u.Serial);
        Order(tick,"Castle rally outside fire",replacements,batteryX,batteryY,new int[0]);
        nextReplacementMarch=tick+FrontierSiegeMarchCooldown();
        return true;
    }

    private bool RunFrontierSiege(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud,List<Soldier> allOurs=null)
    {
        if(peaceActive || enemyLord==null)return false;
        var field=ours.Where(u=>FieldSoldier(u) && !frontierHomeGuard.Contains(u.Serial) && !castleFlank.Contains(u.Serial)).OrderByDescending(u=>frontierColumn.Contains(u.Serial))
            .ThenBy(u=>u.Distance(enemy.X,enemy.Y)).ThenBy(u=>u.Serial).ToList();
        bool danger=frontierThreat>=Math.Max(7,frontierHomeGuard.Count/2);
        if(danger) {
            if(tick<nextMarch)return false;
            var enemyColumn=foes.Where(u=>u.Distance(home.X,home.Y)<50 && (FieldSoldier(u)||Siege(u.Type)))
                .OrderBy(u=>u.Distance(home.X,home.Y)).FirstOrDefault();
            if(enemyColumn!=null) {
                var response=field.Where(u=>u.Distance(home.X,home.Y)<100).ToList();
                var approaching=foes.Where(u=>(FieldSoldier(u) || Siege(u.Type)) && u.Distance(enemyColumn.X,enemyColumn.Y)<35).ToList();
                var intercept=response.OrderBy(u=>u.Distance(enemyColumn.X,enemyColumn.Y)).ThenBy(u=>u.Serial)
                    .Take((response.Count+1)/2).ToList();
                if(intercept.Count>=4 && CastleStrength(intercept)>=1.5*CastleStrength(approaching)) {
                    Order(tick,"Intercept attack on keep",intercept,enemyColumn.X,enemyColumn.Y,new[]{enemyColumn.Id});
                    nextMarch=tick+650;return true;
                }
            }
        }
        if(danger) {
            if(FrontierLordEndangered(foes) || frontierThreat>=12) ReleaseTierAPatrol(tick,"keep under severe assault");
            resourcePatrol.RemoveWhere(id=>!IsTierAPatrolRider(id));
        }
        else if(ProtectEconomicSites(tick,ours,foes,sites)) return true;
        if(resourcePatrol.Count>0)field.RemoveAll(u=>resourcePatrol.Contains(u.Serial));
        if(!danger && RunFrontierShields(tick,ours,foes,sites,hud,allOurs))return true;
        if(resourcePatrol.Count>0)field.RemoveAll(u=>resourcePatrol.Contains(u.Serial));
        if(!danger && OperateBattery(tick,ours,foes,sites,hud))return true;
        if(ProtectOwnBattery(tick,ours,foes))return true;
        if(batteryScreen.Count>0)field.RemoveAll(u=>batteryScreen.Contains(u.Serial));
        if(field.Count==0 || danger)return false;
        var replacements=field.Where(u=>!frontierColumn.Contains(u.Serial)).ToList();
        bool canDispatchReplacements=frontierMarching && replacements.Count>=18 && frontierColumn.Count>=18 && tick>=nextReplacementMarch;
        if(tick<nextMarch && !canDispatchReplacements)return false;
        int defenders=frontierFoes;
        bool fortress=sites.Any(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type)));
        bool hasSiegeEngines=ours.Any(OffensiveSiegeEngine);
        bool breachOpen=enemyFortDestroyed || fortress && FindBreach(tick,foes,sites) && breachPassable;
        double enemyGarrisonPower=CastleStrength(foes.Where(u=>u.Owner==enemy.Owner && FieldSoldier(u) && u.Distance(enemy.X,enemy.Y)<62));
        double fieldPower=CastleStrength(field);
        bool clearSuperiority=(field.Count>=40 || field.Count+frontierAllies>=40) &&
            field.Count+frontierAllies>=Math.Max(24,defenders*3/2) && fieldPower>=enemyGarrisonPower*1.35 ||
            defenders<=12 && field.Count>=32;
        bool decisiveBreach=breachOpen && (field.Count>=40 || clearSuperiority) &&
            (hasSiegeEngines || breachPassable || enemyFortDestroyed);
        // Dispatch reinforcement batches on their own separate cooldown so they never
        // burn or delay the main column's nextMarch cooldown.
        if(tick<nextMarch) {
            return DispatchSiegeReplacements(tick,replacements,foes,sites,fortress,decisiveBreach);
        }
        bool holdForTurtle=!frontierMarching && IsDefensivePosture(posture) &&
            !EnemyCrippledOrExposed(sites,defenders,fortress) && !AllyActivelyUnderSiege() &&
            !(decisiveBreach && clearSuperiority);
        if(holdForTurtle)return false;
        int desired=FrontierSiegeMusterTarget(defenders,fortress,decisiveBreach);
        if(!frontierMarching && !OwnKeepReadyForOffensiveSiege(tick,sites,ours,defenders,fortress))return false;
        if(!frontierMarching && field.Count<desired)return false;
        if(!frontierMarching) {
            frontierMarching=true;
            columnDepartureSize=field.Count;
            RecordGuardMuster(tick);
            Log(tick,"Mustered "+field.Count+" field troops for a siege (target "+desired+", "+frontierHomeGuard.Count+" keep defenders).");
        }
        if(fortress && defenders>15 && field.Count<columnDepartureSize/2 &&
            field.Count(u=>u.Distance(enemyLord.X,enemyLord.Y)<18)<6 &&
            !decisiveBreach) {
            frontierMarching=false; frontierColumn.Clear(); musterStart=tick;
            nextMarch=tick+1500; nextReplacementMarch=0;
            return GuardKeep(tick,home,field,"Regroup siege column",true);
        }
        int breachCooldown=FrontierSiegeBreachCooldown();
        bool atKeep=field.Count(u=>u.Distance(enemyLord.X,enemyLord.Y)<18)>=6;
        bool stagedNearBreach=field.Count(u=>u.Distance(enemy.X,enemy.Y)<=115 ||
            (batteryX>0 && batteryY>0 && u.Distance(batteryX,batteryY)<=32) ||
            (destroyedFortX>0 && destroyedFortY>0 && u.Distance(destroyedFortX,destroyedFortY)<=45) ||
            (breachOuter>0 && u.Distance(breachX+breachOuter*breachDx,breachY+breachOuter*breachDy)<=45))>=12;
        if(!fortress) {
            foreach(var u in field)frontierColumn.Add(u.Serial);
            Order(tick,"Strike enemy lord",field,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
        } else if(atKeep) {
            var finish=field.Where(u=>(BreachAssaultUnit(u) || u.Distance(enemyLord.X,enemyLord.Y)<24) &&
                u.Distance(enemyLord.X,enemyLord.Y)<40).ToList();
            if(finish.Count<4)finish=field.Where(u=>u.Distance(enemyLord.X,enemyLord.Y)<30).ToList();
            if(finish.Count<4)return false;
            foreach(var u in finish)frontierColumn.Add(u.Serial);
            Order(tick,"Strike enemy lord",finish,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
        } else if(decisiveBreach && stagedNearBreach) {
            if(!breachAssault && nextStorm>tick)nextStorm=tick;
            if(WorkBreach(tick,field,foes,true,clearSuperiority,sites)) {
                foreach(var u in field)frontierColumn.Add(u.Serial);
                nextMarch=tick+breachCooldown;
                if(lastCompany!=objectiveSeat) {InviteSiege(tick,objectiveSeat,AlliedKeeps(sites,hud),hud);lastCompany=objectiveSeat;}
                return true;
            }
            nextMarch=nextStorm>tick ? Math.Min(tick+1200,nextStorm) : tick+1200;
            return false;
        } else {
            if(!ChooseBattery(tick,enemy,foes,sites)) {
                if(decisiveBreach && WorkBreach(tick,field,foes,true,clearSuperiority,sites)) {
                    foreach(var u in field)frontierColumn.Add(u.Serial);
                    nextMarch=tick+breachCooldown;return true;
                }
                return false;
            }
            var vanguard=field.Where(u=>u.Distance(batteryX,batteryY)<=28 || u.Distance(enemy.X,enemy.Y)<=95).ToList();
            if(vanguard.Count<10) {
                foreach(var u in field)frontierColumn.Add(u.Serial);
                Order(tick,"Castle rally outside fire",field,batteryX,batteryY,new int[0]);
            } else {
                if(WorkBreach(tick,field,foes,decisiveBreach,clearSuperiority,sites)) {
                    foreach(var u in field)frontierColumn.Add(u.Serial);
                    nextMarch=tick+breachCooldown;
                    if(lastCompany!=objectiveSeat) {InviteSiege(tick,objectiveSeat,AlliedKeeps(sites,hud),hud);lastCompany=objectiveSeat;}
                    return true;
                }
                // Main column is staged outside an intact curtain; rally waiting replacements
                // using their own cooldown without consuming nextMarch.
                if(canDispatchReplacements && DispatchSiegeReplacements(tick,replacements,foes,sites,fortress,decisiveBreach))
                    return true;
                // Hold the battery line until the terrain and the landing have
                // been observed passable. A surviving gate never triggers a blind storm.
                nextMarch=tick+1200;
                return false;
            }
        }
        nextMarch=tick+FrontierSiegeMarchCooldown();
        if(lastCompany!=objectiveSeat) {InviteSiege(tick,objectiveSeat,AlliedKeeps(sites,hud),hud);lastCompany=objectiveSeat;}
        return true;
    }
}
