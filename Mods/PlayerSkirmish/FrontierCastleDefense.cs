using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> castleTerrain=Terrain;
    private int castleDefenseStarted,castleLastPressure,castleNextOrder,castleNextPost,castleLastContact,castlePinReleaseUntil;
    private double castlePeakPressure;
    private bool castleEngaged;
    private readonly Dictionary<uint,int> castleApproach=new Dictionary<uint,int>();
    private readonly Dictionary<int,int> castleRejectedPosts=new Dictionary<int,int>();
    private readonly HashSet<uint> castleFlank=new HashSet<uint>(),castlePosting=new HashSet<uint>();
    private int castleFlankPhase,castleFlankStarted,castleFlankNext,castleFlankX,castleFlankY,castleFlankInitial;
    private int castleFlankApproachX,castleFlankApproachY,castleFlankCooldownUntil;
    private uint castleFlankTarget;
    private int castlePostId,castlePostTick,castlePostDistance;
    private int castleIncomingCount,castleIncomingTick;

    private bool FrontierCombatImminent(int tick,E.PlayStateReturnData* hud)
    {
        if(frontierThreat>0 || closeWorkforceThreat>0 || castleDefenseStarted>0 || castleEngaged || layerBreachObserved)
            return true;
        if(castleIncomingCount>0 && tick>=castleIncomingTick && tick-castleIncomingTick<=300)
            return true;
        if(frontierMarching)return true;
        if(castleFlank!=null && castleFlank.Count>0)return true;
        if(breachParty!=null && breachParty.Count>0)return true;
        if(reliefParty!=null && reliefParty.Count>0)return true;
        if(!peaceActive && home!=null && observedEnemyTroops!=null) {
            for(int i=0;i<observedEnemyTroops.Count;i++) {
                if(observedEnemyTroops[i].Distance(home.X,home.Y)<=65)return true;
            }
        }
        if(peaceActive && hud!=null && peaceEndClock>0 && peaceEndClock-hud->game_time<=EconomyPolicy.TicksPerMonth)
            return true;
        return false;
    }

    private int CountFrontierCombatTroops(E.PlayStateReturnData* hud)
    {
        int total=0;
        if(frontierRoster!=null && frontierRoster.Count>0) {
            foreach(var kv in frontierRoster) {
                if(!IsNonCombatSupportUnit(kv.Key) && kv.Key!=SupportSlave && kv.Key!=BedouinHealer)
                    total+=kv.Value;
            }
            if(total>0)return total;
        }
        if(hud!=null && !OnlineBuildUp) {
            for(int i=1;i<34;i++) total+=hud->troop_counts[i];
        }
        return total;
    }

    private double FrontierCombatSurgeBonusGold(int tick,E.PlayStateReturnData* hud)
    {
        if(peaceActive)return 0.0;
        bool majorBattle=castleDefenseStarted>0 || castleEngaged || frontierThreat>=6 ||
            (castleIncomingCount>=6 && tick>=castleIncomingTick && tick-castleIncomingTick<=300) ||
            frontierMarching;
        if(!majorBattle)return 0.0;
        int fighters=CountFrontierCombatTroops(hud);
        if(fighters<16)return 0.0;
        return Math.Min(1200.0,fighters*25.0);
    }

    // Health-adjusted combat value is deliberately local. A large army across the
    // map cannot protect this wall while the enemy is already attacking it.
    private static double CastleStrength(IEnumerable<Soldier> units)
    {return units.Sum(u=>CastleUnitStrength(u));}

    private static double CastleUnitStrength(Soldier unit)
    {
        double value=unit.Type==Crossbowman ? 3.5 : unit.Type==Swordsman || unit.Type==Knight || unit.Type==Sword || unit.Type==BedouinEunuch || unit.Type==BedouinHeavyCamel ? 4 :
            unit.Type==Pikeman || unit.Type==Horse || unit.Type==CamelLancer ? 3 : Siege(unit.Type) ? 4 :
            unit.Type==Bow || unit.Type==Assassin || unit.Type==BedouinSkirmisher ? 2 : unit.Type==Sling ? 0.6 :
            FieldSoldier(unit) ? 1.3 : 0;
        double health=unit.MaxHealth==0 ? 1 : Math.Min(1,(double)unit.Health/unit.MaxHealth);
        return value*(0.25+0.75*health);
    }

    private static bool CastleShooter(Soldier unit)
    {return GuardArcher(unit) || unit.Type==BedouinSkirmisher;}

    private static bool IsEnemySiegeEngine(Soldier unit)
    {return unit!=null && Siege(unit.Type);}

    private static int SiegeEngineThreatRange(int type)
    {
        switch(type) {
            case FieldTrebuchet: return 85;
            case FireBallista:
            case MountedBallista: return 70;
            case FieldCatapult: return 65;
            case BatteringRam:
            case SiegeTowerUnit: return 55;
            default: return 60;
        }
    }

    private static bool SiegeSortieRangedMobile(Soldier unit)
    {return unit.Type==Horse;}

    private static bool SiegeSortieMounted(Soldier unit)
    {return unit.Type==Horse || unit.Type==Knight || unit.Type==CamelLancer || unit.Type==BedouinHeavyCamel;}

    private static bool SiegeSortieFastMelee(Soldier unit)
    {return unit.Type==Assassin || unit.Type==Maceman || unit.Type==Sword;}

    private static int SiegeSortieUnitTier(Soldier unit)
    {
        if(unit.Type==Horse)return 0;
        if(unit.Type==Knight || unit.Type==CamelLancer || unit.Type==BedouinHeavyCamel)return 1;
        if(unit.Type==Assassin || unit.Type==Maceman)return 2;
        if(unit.Type==Sword)return 3;
        if(unit.Type==BedouinSkirmisher || unit.Type==Bow)return 4;
        return 99;
    }

    private static bool CastleMobile(Soldier unit)
    {return SiegeSortieUnitTier(unit)<99;}

    private bool CastleOwnFort(Building site)
    {return site.Owner==seat && (TeamEnclosure.Tower(site.Type) || TeamEnclosure.Gate(site.Type));}

    private bool IsSiegeEngineThreateningCastle(Soldier engine,List<Building> forts)
    {
        if(home==null || engine==null || !Opposes(engine.Owner) || !IsEnemySiegeEngine(engine))return false;
        bool elevatedTowerBallista=engine.Type==MountedBallista && engine.Elevation>0;
        int range=elevatedTowerBallista ? 65 : SiegeEngineThreatRange(engine.Type);
        int keepRange=elevatedTowerBallista ? 65 : Math.Max(range+15,85);
        if(engine.Distance(home.X+3,home.Y+3)<=keepRange)return true;
        if(forts!=null && forts.Any(f=>CastleOwnFort(f) && engine.Distance(f.X+2,f.Y+2)<=range))return true;
        if(curtain!=null && curtain.Any(s=>(s.Mapper==WallMapper && !s.TowerAccess || IsStoneGateMapper(s.Mapper)) &&
            s.Confirmed && engine.Distance(s.X,s.Y)<=range))return true;
        return false;
    }

    private List<Soldier> DetectThreateningSiegeEngines(List<Soldier> foes,List<Building> sites,bool includeElevatedTowerBallistas=true)
    {
        var result=new List<Soldier>();
        if(home==null || foes==null || foes.Count==0)return result;
        var forts=sites==null ? null : sites.Where(CastleOwnFort).ToList();
        for(int i=0;i<foes.Count;i++) {
            var u=foes[i];
            if(!includeElevatedTowerBallistas && u.Type==MountedBallista && u.Elevation>0)continue;
            if(IsSiegeEngineThreateningCastle(u,forts))result.Add(u);
        }
        return result;
    }

    private static bool CanSortieEngageSiegeTarget(Soldier engine,List<Soldier> party)
    {
        if(engine==null || party==null || party.Count==0)return false;
        if(engine.Type==MountedBallista && engine.Elevation>0)
            return party.All(u=>u.Type==Horse || u.Type==Bow || u.Type==BedouinSkirmisher);
        return true;
    }

    private double ScoreSiegeSortieTarget(Soldier engine,List<Soldier> party,List<Soldier> foes,List<Building> forts)
    {
        if(home==null || engine==null || party==null || party.Count==0 || !CanSortieEngageSiegeTarget(engine,party))
            return double.NegativeInfinity;
        double partyStrength=CastleStrength(party);
        if(partyStrength<=0)return double.NegativeInfinity;
        double screenStrength=CastleScreenStrength(
            foes.Where(u=>u.Serial!=engine.Serial && !IsEnemySiegeEngine(u) && u.Distance(engine.X,engine.Y)<=18),party);
        double maxScreenRatio=party.All(SiegeSortieRangedMobile) ? 0.80 : 0.65;
        if(screenStrength>partyStrength*maxScreenRatio)return double.NegativeInfinity;
        int wallDist=forts!=null && forts.Count>0
            ? forts.Min(f=>engine.Distance(f.X+2,f.Y+2))
            : engine.Distance(home.X+3,home.Y+3);
        double typeScore;
        switch(engine.Type) {
            case FieldTrebuchet: typeScore=115.0; break;
            case FieldCatapult: typeScore=110.0; break;
            case BatteringRam: typeScore=100.0+(wallDist<=24 ? 30.0 : 0.0); break;
            case SiegeTowerUnit: typeScore=95.0+(wallDist<=24 ? 25.0 : 0.0); break;
            case FireBallista: typeScore=90.0; break;
            case MountedBallista: typeScore=80.0; break;
            default: typeScore=70.0; break;
        }
        double exposureRatio=Math.Min(1.0,screenStrength/partyStrength);
        double hpFrac=engine.MaxHealth==0 ? 1.0 : Math.Min(1.0,(double)engine.Health/engine.MaxHealth);
        return typeScore - exposureRatio*80.0 - Math.Min(80,wallDist)*0.6 + (1.0-hpFrac)*20.0;
    }

    private Soldier SelectSiegeSortieTarget(List<Soldier> party,List<Soldier> foes,List<Building> forts)
    {
        if(party==null || party.Count==0 || foes==null)return null;
        Soldier best=null;
        double bestScore=double.NegativeInfinity;
        foreach(var engine in DetectThreateningSiegeEngines(foes,forts)) {
            double score=ScoreSiegeSortieTarget(engine,party,foes,forts);
            if(double.IsNegativeInfinity(score))continue;
            if(best==null || score>bestScore+0.001 ||
                Math.Abs(score-bestScore)<=0.001 && (engine.Distance(home.X,home.Y)<best.Distance(home.X,home.Y) ||
                    engine.Distance(home.X,home.Y)==best.Distance(home.X,home.Y) && engine.Serial<best.Serial)) {
                best=engine;
                bestScore=score;
            }
        }
        return best;
    }

    private int MinimumKeepGuardCount(List<Soldier> local,List<Soldier> incoming)
    {
        int baseGuard=Math.Max(8,frontierHomeGuard!=null ? frontierHomeGuard.Count : 0);
        int closeFoes=incoming==null ? 0 : incoming.Count(u=>!IsEnemySiegeEngine(u) && u.Distance(home.X+3,home.Y+3)<=34);
        int required=Math.Max(baseGuard,Math.Min(20,8+closeFoes));
        return Math.Min(local.Count,required);
    }

    private List<Soldier> SelectSiegeSortieForce(List<Soldier> local,List<Soldier> incoming,List<Soldier> foes,List<Building> forts)
    {
        var empty=new List<Soldier>();
        if(home==null || local==null || local.Count==0)return empty;
        if(FrontierLordEndangered(foes))return empty;
        if(incoming!=null && incoming.Count(u=>!IsEnemySiegeEngine(u) && u.Distance(home.X+3,home.Y+3)<14)>=5)return empty;
        var available=local.Where(u=>CastleMobile(u) &&
                !frontierHomeGuard.Contains(u.Serial) && !castlePosting.Contains(u.Serial) &&
                !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) &&
                !towerWatch.Contains(u.Serial) && !FrontierSupportReserved(u) &&
                !GateApproachReserved(u) && !FrontierMoatReserved(u) && !ClearancePartyReserved(u) &&
                !batteryScreen.Contains(u.Serial) && !breachParty.Contains(u.Serial) &&
                !resourcePatrol.Contains(u.Serial) && !CastleOnTower(u,forts) &&
                (u.MaxHealth==0 || (double)u.Health/u.MaxHealth>=0.75))
            .OrderBy(SiegeSortieUnitTier).ThenBy(u=>u.Distance(home.X+3,home.Y+3)).ThenBy(u=>u.Serial).ToList();
        if(available.Count==0)return empty;
        int minGuard=MinimumKeepGuardCount(local,incoming);
        int surplus=Math.Max(0,local.Count-minGuard);
        int bound=Math.Min(18,Math.Min(available.Count,Math.Min(surplus,Math.Max(4,local.Count/3))));
        int minSortie=available.Take(Math.Min(3,available.Count)).All(SiegeSortieMounted) ? 3 : 4;
        if(bound<minSortie)return empty;
        var party=available.Take(bound).ToList();
        var partyIds=new HashSet<uint>(party.Select(u=>u.Serial));
        var remaining=local.Where(u=>!partyIds.Contains(u.Serial)).ToList();
        if(remaining.Count<minGuard)return empty;
        var closeKeepAttackers=incoming==null ? new List<Soldier>() : incoming.Where(u=>!IsEnemySiegeEngine(u) &&
            (u.Distance(home.X+3,home.Y+3)<=34 || forts!=null && forts.Any(f=>u.Distance(f.X+2,f.Y+2)<=22))).ToList();
        if(closeKeepAttackers.Count>0 && CastleStrength(remaining)<CastleStrength(closeKeepAttackers)*1.15)return empty;
        if(castleEngaged && incoming!=null) {
            double nonSiegePressure=CastleStrength(incoming.Where(u=>!IsEnemySiegeEngine(u)));
            if(nonSiegePressure>0 && CastleStrength(remaining)<nonSiegePressure*0.85)return empty;
        }
        return party;
    }

    private bool ShouldAbortSiegeSortie(int tick,List<Soldier> men,Soldier target,List<Soldier> incoming,List<Soldier> foes,List<Building> forts,out string reason)
    {
        if(men==null || men.Count==0) {reason="no surviving sortie troops";return true;}
        if(FrontierLordEndangered(foes)) {reason="lord endangered";return true;}
        if(incoming!=null && incoming.Count(u=>!IsEnemySiegeEngine(u) && u.Distance(home.X+3,home.Y+3)<14)>=5) {
            reason="keep inner perimeter under heavy assault";return true;
        }
        if(castleFlankInitial>0 && men.Count*3<castleFlankInitial*2) {reason="sortie sustained heavy casualties";return true;}
        if(men.Average(u=>u.MaxHealth==0 ? 1.0 : (double)u.Health/u.MaxHealth)<0.60) {reason="sortie average health low";return true;}
        if(tick-castleFlankStarted>5500) {reason="sortie duration limit reached";return true;}
        if(target==null) {reason="target destroyed or gone";return true;}
        double sortieStrength=CastleStrength(men);
        double targetScreen=CastleScreenStrength(
            foes.Where(u=>u.Serial!=target.Serial && !IsEnemySiegeEngine(u) && u.Distance(target.X,target.Y)<=18),men);
        int cx=(int)men.Average(u=>u.X), cy=(int)men.Average(u=>u.Y);
        double localPressure=CastleScreenStrength(
            foes.Where(u=>!IsEnemySiegeEngine(u) && u.Distance(cx,cy)<=16),men);
        double maxRatio=men.All(SiegeSortieRangedMobile) ? 0.90 : 0.85;
        if(targetScreen>sortieStrength*maxRatio || localPressure>sortieStrength*maxRatio) {
            reason="sortie overwhelmed by enemy screen";return true;
        }
        if(men.All(SiegeSortieRangedMobile)) {
            double closeMelee=CastleScreenStrength(
                foes.Where(u=>RiderMelee(u) && u.Distance(cx,cy)<=10),men);
            if(closeMelee>sortieStrength*0.55) {reason="mounted sortie threatened by close melee";return true;}
        }
        reason=null;
        return false;
    }

    private bool CastleHasStairs(Building tower)
    {
        if(tower==null)return false;
        var read=castleTerrain ?? layerTerrain ?? Terrain;
        IEnumerable<Site> access=Enumerable.Empty<Site>();
        if(curtain!=null)access=access.Concat(curtain);
        if(frontierEarlyPost!=null)access=access.Concat(frontierEarlyPost);
        if(firstCurtain!=null)access=access.Concat(firstCurtain);
        if(resourceCurtain!=null)access=access.Concat(resourceCurtain);
        if(access.Any(s=>s.Mapper==StairMapper && Math.Abs(s.X-tower.X)<=12 && Math.Abs(s.Y-tower.Y)<=12 &&
            TeamEnclosure.Stair(read(s.X,s.Y))))return true;
        if(previousPerimeters!=null) {
            foreach(var ring in previousPerimeters) {
                if(ring==null || ring.Sites==null)continue;
                if(ring.Sites.Any(s=>s.Mapper==StairMapper && Math.Abs(s.X-tower.X)<=12 && Math.Abs(s.Y-tower.Y)<=12 &&
                    TeamEnclosure.Stair(read(s.X,s.Y))))return true;
            }
        }
        if(shared!=null && shared.Sites!=null && shared.Sites.Any(s=>s.Mapper==StairMapper &&
            Math.Abs(s.X-tower.X)<=12 && Math.Abs(s.Y-tower.Y)<=12 && TeamEnclosure.Stair(read(s.X,s.Y))))return true;
        for(int dx=-4;dx<=9;dx++)for(int dy=-4;dy<=9;dy++) {
            int x=tower.X+dx,y=tower.Y+dy;
            if(GameWorld.ContainsCoordinate(x,y) && TeamEnclosure.Stair(read(x,y)))return true;
        }
        return false;
    }

    private bool DefendFrontierCastle(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites)
    {
        if(frontierName==null || home==null || peaceActive) { castleIncomingCount=0; return false; }
        if(ProtectEconomicSites(tick,ours,foes,sites))return true;
        var fighters=ours.Where(u=>FieldSoldier(u) && !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial)).ToList();
        var local=fighters.Where(u=>u.Distance(home.X,home.Y)<=85).ToList();
        var forts=sites.Where(CastleOwnFort).Where(b=>SupportDistance(home.X,home.Y,b.X,b.Y)<=55).ToList();
        var threats=foes.Where(u=>FieldSoldier(u) || Siege(u.Type)).Where(u=>u.Distance(home.X,home.Y)<=90).ToList();
        var incoming=new List<Soldier>();
        var incomingSerials=new HashSet<uint>();
        foreach(var unit in threats) {
            int distance=unit.Distance(home.X,home.Y),previous;
            bool advancing=castleApproach.TryGetValue(unit.Serial,out previous) && distance+2<previous;
            if(distance<=52 || advancing || forts.Any(b=>unit.Distance(b.X,b.Y)<=32)) {
                incoming.Add(unit);
                incomingSerials.Add(unit.Serial);
            }
        }
        var threateningSiege=DetectThreateningSiegeEngines(foes,forts);
        var activeFieldSiege=threateningSiege.Where(u=>u.Type!=MountedBallista || u.Elevation==0).ToList();
        foreach(var engine in activeFieldSiege) {
            if(incomingSerials.Add(engine.Serial))incoming.Add(engine);
        }
        castleIncomingCount=incoming.Count;
        castleIncomingTick=tick;
        if(incoming.Count>0) {
            var ownSites=sites.Where(b=>b.Owner==seat).ToList();
            NeutralizeFrontierNegativeFear(tick,null,ownSites,sites);
        }
        castleApproach.Clear();
        foreach(var unit in threats)castleApproach[unit.Serial]=unit.Distance(home.X,home.Y);
        double pressure=CastleStrength(incoming);
        double homeGuardPower=CastleStrength(local);
        bool close=incoming.Any(u=>u.Distance(home.X,home.Y)<=29 || forts.Any(b=>u.Distance(b.X,b.Y)<=22));
        bool lordDanger=FrontierLordEndangered(foes);
        bool seriousHomeDanger=lordDanger ||
            incoming.Count>=10 ||
            (layerBreachObserved && incoming.Count>=3) ||
            (incoming.Count>=5 && homeGuardPower>0 && pressure>=homeGuardPower*0.75) ||
            (frontierMarching && incoming.Count>=3 && (homeGuardPower<=0 || pressure>=homeGuardPower*0.75));
        bool urgent=seriousHomeDanger ||
            (!frontierMarching && (activeFieldSiege.Count>=2 || (incoming.Count>=5 && (homeGuardPower<=0 || pressure>=homeGuardPower*0.30 || local.Count<48))));
        if(close)castlePinReleaseUntil=0;
        if(urgent && (close || castleDefenseStarted>0 || tick>=castlePinReleaseUntil)) {
            castleLastPressure=tick;
            castlePeakPressure=Math.Max(castlePeakPressure,pressure);
            if(castleDefenseStarted==0) {
                castleDefenseStarted=tick;
                castleEngaged=false;
                if(seriousHomeDanger) {frontierMarching=false;frontierColumn.Clear();nextReplacementMarch=0;}
                Log(tick,"Castle defense: holding the garrison against "+incoming.Count+" approaching troops"+
                    (activeFieldSiege.Count>0 ? " ("+activeFieldSiege.Count+" siege engines)" : "")+".");
            }
        }
        if(castleDefenseStarted==0) {
            // Check and dispatch counter-sniping sorties against exposed siege engines without
            // permanently pinning the entire field reserve when engines are distant or heavily screened.
            if((castleFlank.Count>0 || threateningSiege.Count>0) &&
                RunCastleFlank(tick,fighters,incoming,foes,forts,sites,pressure))return true;
            // The first online garrison may arrive as a handful of shooters.
            bool firstGarrison=onlineMatch && peaceEndTick>0 && tick-peaceEndTick<=2400;
            if(StationCastleShooters(tick,local,incoming,sites,forts,firstGarrison))return true;
            return false;
        }
        if(close) {castleEngaged=true;castleLastContact=tick;}
        // A stationary army or screened distant siege outside the defenses must not pin a whole
        // settlement indefinitely. Preserve the 6500-tick anti-pinning release when !close.
        bool standoffRelease=!close && tick-castleLastContact>6500 && tick-castleDefenseStarted>6500;
        bool ended=tick-castleLastPressure>1200 || standoffRelease;
        if(ended && castleFlank.Count==0) {
            Log(tick,"Castle defense: approaches cleared; releasing the field reserve.");
            castleDefenseStarted=castleLastContact=0;castlePeakPressure=0;castleEngaged=false;
            if(standoffRelease)castlePinReleaseUntil=tick+1200;
            castlePosting.Clear();return false;
        }
        if(RunCastleFlank(tick,fighters,incoming,foes,forts,sites,pressure))return true;
        if(tick<castleNextOrder)return true;
        if(StationCastleShooters(tick,local,incoming,sites,forts))return true;
        var reserve=fighters.Where(u=>!castleFlank.Contains(u.Serial) && !castlePosting.Contains(u.Serial) &&
            !CastleOnTower(u,forts)).ToList();
        int holdX,holdY;CastleHoldPoint(incoming,forts,out holdX,out holdY);
        // Moving a whole reserve to an outer gate left the lord nearly alone
        // while a second column entered from another direction.
        var bodyguard=reserve.OrderBy(u=>CastleShooter(u)?1:0)
            .ThenBy(u=>u.Distance(home.X+3,home.Y+3)).ThenBy(u=>u.Serial)
            .Take(Math.Max(4,(reserve.Count+4)/5)).ToList();
        var stragglers=bodyguard.Where(u=>u.Distance(home.X+3,home.Y+3)>10).ToList();
        if(stragglers.Count>=2) {
            Order(tick,"Castle protect inner keep",stragglers,home.X+3,home.Y+3,new int[0]);
            castleNextOrder=tick+450;return true;
        }
        var innerGuard=new HashSet<uint>(bodyguard.Select(u=>u.Serial));
        if(RunFrontierFormation(tick,ours,foes,sites,innerGuard))return true;
        // An archer already covering an attacker must not walk to the rally point
        // between shots, even if its firing position is on the ground.
        var displaced=reserve.Where(u=>!innerGuard.Contains(u.Serial) && !formationPosts.ContainsKey(u.Serial) &&
            !(CastleShooter(u) && incoming.Any(target0=>CastleCanFocus(u,target0,null))) &&
            u.Distance(holdX,holdY)>8).ToList();
        if(displaced.Count>=3) {
            Order(tick,"Castle hold reserve",displaced,holdX,holdY,new int[0]);
            castleNextOrder=tick+1100;return true;
        }
        // Shooters already in position can focus a target inside their actual
        // engagement distance. The stance prevents a whole garrison chasing out.
        var firingLine=local.Where(u=>CastleShooter(u) && !castleFlank.Contains(u.Serial)).ToList();
        var posted=new HashSet<uint>(firingLine.Where(u=>CastleOnTower(u,forts)).Select(u=>u.Serial));
        var ready=firingLine.Where(u=>!closeVolleyUntil.ContainsKey(u.Serial) || closeVolleyUntil[u.Serial]<=tick).ToList();
        var fresh=incoming.Where(u=>!closeVolleyTargets.ContainsKey(u.Serial) || closeVolleyTargets[u.Serial]<=tick).ToList();
        var target=CastleFireTarget(ready,fresh,posted) ?? CastleFireTarget(ready,incoming,posted);
        if(target!=null) {
            var battery=ready.Where(u=>CastleCanFocus(u,target,posted)).OrderBy(u=>u.Distance(target.X,target.Y))
                .ThenBy(u=>u.Serial).Take(Siege(target.Type)?16:8).ToList();
            if(battery.Count>=3) {
                Order(tick,"Castle defensive fire",battery,target.X,target.Y,new[]{target.Id});
                foreach(var unit in battery)closeVolleyUntil[unit.Serial]=tick+600;
                closeVolleyTargets[target.Serial]=tick+350;castleNextOrder=tick+150;
            }
        }
        return true;
    }

    private static bool CastleCanFocus(Soldier shooter,Soldier target,HashSet<uint> posted)
    {
        // Stationary archer and crossbow trials hit at 47 tiles along a clear axis.
        // Keep mobile defenders on a shorter leash so a target click does not draw them out.
        bool tower=posted!=null && posted.Contains(shooter.Serial) && (shooter.Type==Archer || shooter.Type==Crossbowman);
        int dx=shooter.X-target.X,dy=shooter.Y-target.Y;
        return tower ? dx*dx+dy*dy<=47*47 : shooter.Distance(target.X,target.Y)<=23;
    }

    private static Soldier CastleFireTarget(List<Soldier> shooters,List<Soldier> incoming,HashSet<uint> posted=null)
    {
        return incoming.Where(u=>shooters.Count(s=>CastleCanFocus(s,u,posted))>=3)
            .OrderByDescending(u=>u.Type==FieldCatapult).ThenByDescending(u=>Siege(u.Type))
            .ThenBy(u=>u.Health).ThenBy(u=>u.Serial).FirstOrDefault();
    }

    private bool CastleOnTower(Soldier unit,List<Building> forts)
    {
        int id=castleTerrain(unit.X,unit.Y).structure_layer;
        return id>0 && forts.Any(b=>b.Id==id && TeamEnclosure.Tower(b.Type));
    }

    private void CastleHoldPoint(List<Soldier> threats,List<Building> forts,out int x,out int y)
    {
        x=home.X+3;y=home.Y+3;
        var threat=threats.OrderBy(u=>u.Distance(home.X,home.Y)).FirstOrDefault();
        if(threat==null)return;
        var gate=forts.Where(b=>TeamEnclosure.Gate(b.Type)).OrderBy(b=>threat.Distance(b.X,b.Y)).FirstOrDefault();
        if(gate==null)return;
        int span=Math.Max(1,SupportDistance(gate.X,gate.Y,home.X,home.Y));
        int px=gate.X+2+(home.X-gate.X)*8/span,py=gate.Y+2+(home.Y-gate.Y)*8/span;
        var tile=castleTerrain(px,py);
        if(GameWorld.ContainsCoordinate(px,py) && tile.path_connection_layer>0 && tile.structure_layer==0 && !TeamEnclosure.Wall(tile)) {x=px;y=py;}
    }

    private bool StationCastleShooters(int tick,List<Soldier> ours,List<Soldier> threats,List<Building> sites,List<Building> forts,bool prepareLookouts=false)
    {
        if(castlePosting.Count>0) {
            var post=sites.FirstOrDefault(b=>b.Id==castlePostId && b.Owner==seat && TeamEnclosure.Tower(b.Type));
            var men=ours.Where(u=>castlePosting.Contains(u.Serial)).ToList();
            int arrived=post==null ? 0 : men.Count(u=>castleTerrain(u.X,u.Y).structure_layer==post.Id);
            int distance=post==null ? 9999 : men.Sum(u=>u.Distance(post.X+1,post.Y+1));
            if(arrived>=Math.Max(1,(2*men.Count+2)/3) || men.Count==0) {
                if(arrived>0)Log(tick,arrived+(arrived==1?" shooter reached ":" shooters reached ")+(post.Type==LookoutTower?"the lookout":"the firing tower")+" at "+post.X+","+post.Y+".");
                castlePosting.Clear();
            }
            else if(tick-castlePostTick>=1800) {
                bool stalled=distance>=castlePostDistance-3*men.Count;
                if(post==null || stalled || tick-castlePostTick>=4500) {
                    castleRejectedPosts[castlePostId]=tick+9000;castlePosting.Clear();
                    Log(tick,"Castle defense: tower access failed; retaining shooters at the keep.");
                    Order(tick,"Castle recall tower guard",men,home.X+3,home.Y+3,new int[0]);
                    castleNextOrder=tick+700;return true;
                }
            }
        }
        if(castlePosting.Count>0 || tick<castleNextPost)return false;
        castleNextPost=tick+650;
        var shooters=ours.Where(u=>CastleShooter(u) && !castleFlank.Contains(u.Serial) && !ClearancePartyReserved(u))
            .OrderBy(u=>u.Type==Crossbowman?0:u.Type==Archer?1:u.Type==Bow?2:3)
            .ThenBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).ToList();
        int keepReserve=prepareLookouts ? Math.Max(2,shooters.Count/3) : Math.Max(6,shooters.Count/3);
        if(shooters.Count<keepReserve+(prepareLookouts?1:3))return false;
        var outerPosts=curtain==null ? new List<Site>() : curtain.Where(p=>p.Mapper==LookoutTowerMapper && !p.KeepPost).ToList();
        var towers=forts.Where(b=>TeamEnclosure.Tower(b.Type) && CastleHasStairs(b))
            .Where(b=>!castleRejectedPosts.ContainsKey(b.Id) || castleRejectedPosts[b.Id]<=tick)
            .OrderByDescending(b=>threats.Count(u=>u.Distance(b.X,b.Y)<35))
            .ThenByDescending(b=>b.Type==LookoutTower && outerPosts.Any(p=>SupportDistance(p.X,p.Y,b.X,b.Y)<=3))
            .ThenByDescending(b=>b.Type==LookoutTower)
            .ThenByDescending(b=>castleTerrain(b.X+1,b.Y+1).height_layer).ThenBy(b=>b.Id);
        foreach(var tower in towers) {
            int stationed=shooters.Count(u=>castleTerrain(u.X,u.Y).structure_layer==tower.Id);
            int groupSize=Math.Max(5,(shooters.Count-keepReserve)/Math.Max(1,forts.Count(b=>TeamEnclosure.Tower(b.Type))));
            int desired=Math.Min(tower.Type==LookoutTower ? 5 : 18,groupSize);
            var onGround=shooters.Where(u=>!CastleOnTower(u,forts)).ToList();
            var men=onGround.Take(Math.Max(0,onGround.Count-keepReserve)).Take(Math.Max(0,desired-stationed)).ToList();
            if(men.Count<(prepareLookouts?1:3))continue;
            castlePosting.Clear();castlePosting.UnionWith(men.Select(u=>u.Serial));
            castlePostId=tower.Id;castlePostTick=tick;castlePostDistance=men.Sum(u=>u.Distance(tower.X+1,tower.Y+1));
            Order(tick,"Castle occupy firing tower",men,tower.X+1,tower.Y+1,new int[0]);
            castleNextOrder=tick+650;return true;
        }
        return false;
    }

    private bool CastleDirectApproachClear(Soldier lead,Soldier target,List<Soldier> foes)
    {
        if(lead==null || target==null)return false;
        var read=castleTerrain ?? Terrain;
        int steps=Math.Max(1,lead.Distance(target.X,target.Y));
        int risk=0;
        for(int i=1;i<=6;i++) {
            int sx=lead.X+(target.X-lead.X)*i/6, sy=lead.Y+(target.Y-lead.Y)*i/6;
            if(!GameWorld.ContainsCoordinate(sx,sy))return false;
            var tile=read(sx,sy);
            if(tile.path_connection_layer<=0 || (tile.logic_layer&MoatFlag)!=0)return false;
            risk+=foes.Count(u=>u.Serial!=target.Serial && !IsEnemySiegeEngine(u) && FieldSoldier(u) && u.Distance(sx,sy)<14);
        }
        return risk<=3 && steps<=85;
    }

    private bool RunCastleFlank(int tick,List<Soldier> ours,List<Soldier> incoming,List<Soldier> foes,List<Building> forts,List<Building> sites,double pressure)
    {
        var men=ours.Where(u=>castleFlank.Contains(u.Serial)).ToList();
        var target=foes.FirstOrDefault(u=>u.Serial==castleFlankTarget && IsEnemySiegeEngine(u));
        if(castleFlank.Count>0) {
            if(men.Count==0) {castleFlank.Clear();castleFlankPhase=0;castleFlankTarget=0;return false;}
            // If our target siege engine was destroyed and the sortie is still healthy and safe,
            // seamlessly retarget an adjacent exposed threatening siege engine before recalling.
            if(target==null && castleFlankPhase!=4 && !FrontierLordEndangered(foes)) {
                int cx=(int)men.Average(u=>u.X), cy=(int)men.Average(u=>u.Y);
                var nearbyEngines=DetectThreateningSiegeEngines(foes,forts)
                    .Where(e=>e.Distance(cx,cy)<=35).ToList();
                var nextTarget=SelectSiegeSortieTarget(men,nearbyEngines.Concat(foes.Where(u=>!IsEnemySiegeEngine(u))).ToList(),forts);
                string nextAbort;
                if(nextTarget!=null && !ShouldAbortSiegeSortie(tick,men,nextTarget,incoming,foes,forts,out nextAbort)) {
                    target=nextTarget;
                    castleFlankTarget=nextTarget.Serial;
                    castleFlankPhase=3;
                    castleFlankNext=0;
                    Log(tick,"Castle defense: counter-sniping sortie retargeting exposed siege engine "+nextTarget.Type+" at "+nextTarget.X+","+nextTarget.Y+".");
                }
            }
            string abortReason;
            bool recall=ShouldAbortSiegeSortie(tick,men,target,incoming,foes,forts,out abortReason);
            if(recall && castleFlankPhase!=4) {
                castleFlankPhase=4;castleFlankNext=0;
                if(target!=null)castleFlankCooldownUntil=tick+400;
                Log(tick,"Castle defense: recalling counter-sniping sortie ("+abortReason+").");
            }
            if(tick<castleFlankNext)return false;
            if(castleFlankPhase==4) {
                var away=men.Where(u=>u.Distance(home.X+3,home.Y+3)>10).ToList();
                if(away.Count==0 || tick-castleFlankStarted>8500) {
                    castleFlank.Clear();castleFlankPhase=0;castleFlankTarget=0;return false;
                }
                Order(tick,"Recall castle flank",away,home.X+3,home.Y+3,new int[0]);castleFlankNext=tick+1200;return true;
            }
            int arrived=men.Count(u=>u.Distance(castleFlankX,castleFlankY)<=10);
            if(castleFlankPhase==1 && arrived>=Math.Max(2,men.Count*2/3)) {
                castleFlankPhase=2;
                Log(tick,"Castle defense: flank reached the lateral staging point.");
                castleFlankX=castleFlankApproachX;castleFlankY=castleFlankApproachY;
                Order(tick,"Flank staging",men,castleFlankX,castleFlankY,new int[0]);
                castleFlankNext=tick+500;return true;
            }
            if(castleFlankPhase==2 && arrived>=Math.Max(2,men.Count*2/3))castleFlankPhase=3;
            if(castleFlankPhase==3 && target!=null) {
                Order(tick,"Castle flank siege engine",men,target.X,target.Y,new[]{target.Id});castleFlankNext=tick+900;return true;
            }
            // A staged march retains its order until arrival or a real recall.
            return false;
        }
        if(tick<castleFlankCooldownUntil)return false;
        var threateningEngines=DetectThreateningSiegeEngines(foes,forts);
        if(threateningEngines.Count==0)return false;
        var local=ours.Where(u=>u.Distance(home.X,home.Y)<=85).ToList();
        var party=SelectSiegeSortieForce(local,incoming,foes,forts);
        if(party.Count==0)return false;
        // Do not launch a ground sortie trapped behind our own closed gates.
        if(sites!=null && OwnKeepSealed(sites) && shared!=null && shared.ContainsInterior(party[0].X,party[0].Y,0) &&
            OwnPerimeterBlockedByClosedGates(party[0].X,party[0].Y,sites))return false;
        var gun=SelectSiegeSortieTarget(party,foes,forts);
        if(gun==null)return false;
        int x,y,approachX,approachY;
        bool directClear=CastleDirectApproachClear(party[0],gun,foes);
        if(directClear) {
            castleFlank.Clear();castleFlank.UnionWith(party.Select(u=>u.Serial));
            castleFlankTarget=gun.Serial;castleFlankPhase=3;castleFlankStarted=tick;castleFlankInitial=party.Count;
            castleFlankX=gun.X;castleFlankY=gun.Y;castleFlankApproachX=gun.X;castleFlankApproachY=gun.Y;
            castleFlankNext=tick+900;
            Order(tick,"Castle flank siege engine",party,gun.X,gun.Y,new[]{gun.Id});
            Log(tick,"Castle defense: dispatching "+party.Count+" mobile counter-snipers directly against exposed siege engine "+gun.Type+" at "+gun.X+","+gun.Y+".");
            return true;
        }
        if(!CastleFlankPoint(gun,foes,out x,out y,out approachX,out approachY))return false;
        castleFlank.Clear();castleFlank.UnionWith(party.Select(u=>u.Serial));
        castleFlankTarget=gun.Serial;castleFlankPhase=1;castleFlankStarted=tick;castleFlankInitial=party.Count;
        castleFlankX=x;castleFlankY=y;castleFlankNext=tick+1000;
        castleFlankApproachX=approachX;castleFlankApproachY=approachY;
        Order(tick,"Flank staging",party,x,y,new int[0]);
        Log(tick,"Castle defense: sending "+party.Count+" troops around the engaged column toward exposed siege engine "+gun.Type+".");
        return true;
    }

    private static double CastleScreenStrength(IEnumerable<Soldier> screen,List<Soldier> flank)
    {
        bool mounted=flank.Count(u=>u.Type==Horse || u.Type==CamelLancer || u.Type==Knight || u.Type==BedouinHeavyCamel)*2>=flank.Count;
        return screen.Sum(u=>CastleUnitStrength(u)*(mounted && u.Type==Pikeman?1.75:1));
    }

    private bool CastleFlankPoint(Soldier target,List<Soldier> foes,out int x,out int y,out int approachX,out int approachY)
    {
        x=y=approachX=approachY=0;int best=int.MaxValue;
        int dx=target.X-home.X,dy=target.Y-home.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
        foreach(int side in new[]{-1,1}) {
            int px=target.X-dy*side*28/span,py=target.Y+dx*side*28/span;
            int sx=home.X-dy*side*40/span,sy=home.Y+dx*side*40/span;
            if(!GameWorld.ContainsCoordinate(px,py) || !GameWorld.ContainsCoordinate(sx,sy))continue;
            var tile=castleTerrain(px,py);
            if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile) || (tile.logic_layer&MoatFlag)!=0)continue;
            var stage=castleTerrain(sx,sy);
            if(stage.path_connection_layer<=0 || stage.structure_layer!=0 || TeamEnclosure.Wall(stage) || (stage.logic_layer&MoatFlag)!=0)continue;
            int risk=0;
            for(int leg=0;leg<2;leg++)for(int step=1;step<=6;step++) {
                int fromX=leg==0?home.X:sx,fromY=leg==0?home.Y:sy;
                int toX=leg==0?sx:px,toY=leg==0?sy:py;
                int sampleX=fromX+(toX-fromX)*step/6,sampleY=fromY+(toY-fromY)*step/6;
                risk+=foes.Count(u=>u.Serial!=target.Serial && (FieldSoldier(u)||Siege(u.Type)) && u.Distance(sampleX,sampleY)<18);
            }
            risk+=foes.Count(u=>u.Serial!=target.Serial && (Ranged(u.Type)||Siege(u.Type)) && u.Distance(px,py)<26)*2;
            if(risk>4)continue;
            int cost=risk*100+SupportDistance(px,py,home.X,home.Y);
            if(cost>=best)continue;
            best=cost;x=sx;y=sy;approachX=px;approachY=py;
        }
        return best<int.MaxValue;
    }
}
