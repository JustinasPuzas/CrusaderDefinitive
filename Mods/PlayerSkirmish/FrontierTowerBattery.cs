using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    // Phase 5 Tier B remote outpost ballistas sit up to ~115 tiles from the keep/guild.
    private const int TowerBatteryCrewLookupRange=120;
    private readonly Dictionary<int,int> mountRetry=new Dictionary<int,int>();
    private readonly Dictionary<uint,int> batteryCrewReview=new Dictionary<uint,int>();
    private readonly Dictionary<uint,uint> batteryTargets=new Dictionary<uint,uint>();
    private readonly Dictionary<uint,int> batteryFireReview=new Dictionary<uint,int>();
    private readonly Dictionary<uint,int> batteryNoProgressSince=new Dictionary<uint,int>(), batteryTargetDistance=new Dictionary<uint,int>();
    private readonly Dictionary<Tuple<uint,uint>,int> batteryRetryTarget=new Dictionary<Tuple<uint,uint>,int>();
    private readonly Dictionary<uint,uint> batteryTargetHealth=new Dictionary<uint,uint>();
    private readonly Dictionary<uint,uint> assignedTowerCrew=new Dictionary<uint,uint>();
    private readonly HashSet<uint> mannedMounts=new HashSet<uint>();
    private readonly HashSet<uint> observedMounts=new HashSet<uint>();
    private Dictionary<uint,int> towerCrewDispatchTick=new Dictionary<uint,int>();
    private Dictionary<uint,Dictionary<uint,int>> towerCrewStartDist=new Dictionary<uint,Dictionary<uint,int>>();
    private Dictionary<uint,int> towerCrewFailures=new Dictionary<uint,int>();

    private static bool IsDefensiveTowerMount(int type)
    {
        return type==MountedBallista || type==Mangonel;
    }

    private static bool SupportsBallista(Building tower)
    {
        return tower!=null && (tower.Type==SquareTower || tower.Type==RoundTower);
    }

    private static int BatteryPriority(Soldier unit)
    {return unit.Type==FieldCatapult ? 0 : unit.Type==FieldTrebuchet ? 1 : Siege(unit.Type) ? 2 : 3;}

    private static bool MangonelTargetSafe(Soldier piece,Soldier candidate,List<Soldier> ours)
    {
        if(candidate.Distance(piece.X,piece.Y)<14)return false;
        return ours==null || !ours.Any(f=>f.Owner==piece.Owner && f.Serial!=piece.Serial && f.Distance(candidate.X,candidate.Y)<=4);
    }

    private static Soldier TowerBatteryTarget(Soldier piece,IEnumerable<Soldier> enemies,List<Soldier> ours=null)
    {
        // The native engine decides line of fire and actual weapon reach.
        if(piece.Type==Mangonel) {
            return enemies.Where(u=>u.Owner!=piece.Owner && (FieldSoldier(u) || Siege(u.Type)) &&
                    u.Distance(piece.X,piece.Y)<=55 && MangonelTargetSafe(piece,u,ours))
                .OrderByDescending(u=>enemies.Count(o=>o.Owner!=piece.Owner && o.Distance(u.X,u.Y)<=5))
                .ThenBy(BatteryPriority)
                .ThenBy(u=>u.Distance(piece.X,piece.Y)).ThenBy(u=>u.Health).ThenBy(u=>u.Serial).FirstOrDefault();
        }
        return enemies.Where(u=>u.Owner!=piece.Owner && (FieldSoldier(u) || Siege(u.Type)) && u.Distance(piece.X,piece.Y)<=65)
            .OrderBy(BatteryPriority)
            .ThenBy(u=>u.Distance(piece.X,piece.Y)).ThenBy(u=>u.Health).ThenBy(u=>u.Serial).FirstOrDefault();
    }

    private bool TryTowerMountPoint(Building tower,Func<int,int,E.LogicDebugInfo> read,out int mx,out int my)
    {
        mx=tower.X+3;my=tower.Y+3;
        if(GameWorld.ContainsCoordinate(mx,my) && read(mx,my).structure_layer==tower.Id)return true;
        int bestDist=int.MaxValue;
        bool found=false;
        for(int dx=0;dx<=6;dx++)for(int dy=0;dy<=6;dy++) {
            int px=tower.X+dx,py=tower.Y+dy;
            if(!GameWorld.ContainsCoordinate(px,py) || read(px,py).structure_layer!=tower.Id)continue;
            int dist=Math.Abs(dx-3)+Math.Abs(dy-3);
            if(dist<bestDist) {bestDist=dist;mx=px;my=py;found=true;}
        }
        return found;
    }

    private bool TowerHasSiegeMount(Building tower,List<Soldier> ours,Func<int,int,E.LogicDebugInfo> read)
    {
        if(tower==null || ours==null)return false;
        return ours.Any(u=>u.Owner==seat && IsDefensiveTowerMount(u.Type) &&
            (read(u.X,u.Y).structure_layer==tower.Id || SupportDistance(u.X,u.Y,tower.X+3,tower.Y+3)<=3));
    }

    private bool TowerMountOpeningEconomySafe(List<Building> sites,E.PlayStateReturnData* hud)
    {
        if(hud==null || hud->total_food<30)return false;
        bool hasGranary=Count(counts,Granary)>0 || sites!=null && sites.Any(b=>b.Owner==seat && b.Type==Granary);
        bool hasMarket=Count(counts,Market)>0 || sites!=null && sites.Any(b=>b.Owner==seat && b.Type==Market);
        if(!hasGranary || !hasMarket)return false;
        bool hasBarracks=Count(counts,StoneBarracks)>0 || sites!=null && sites.Any(b=>b.Owner==seat && b.Type==StoneBarracks);
        bool hasArmoury=Count(counts,Armoury)>0 || sites!=null && sites.Any(b=>b.Owner==seat && b.Type==Armoury);
        if(hasBarracks && hasArmoury)return true;
        bool hasPost=Count(counts,MercenaryPost)>0 || sites!=null && sites.Any(b=>b.Owner==seat && b.Type==MercenaryPost);
        return hasPost && hud->gold>=450;
    }

    private bool TowerMountBlockedByEnemy(int mx,int my,List<Soldier> foes)
    {
        if(foes!=null) {
            for(int i=0;i<foes.Count;i++) {
                var u=foes[i];
                if(Opposes(u.Owner) && u.Distance(mx,my)<=16)return true;
            }
        }
        var obs=observedAllEnemyUnits ?? observedEnemyTroops;
        if(obs!=null) {
            for(int i=0;i<obs.Count;i++) {
                var u=obs[i];
                if(Opposes(u.Owner) && u.Distance(mx,my)<=16)return true;
            }
        }
        return false;
    }

    private Enums.eMappers ChooseDefensiveTowerMountMapper(Building tower,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud)
    {
        // Tier B remote resource outpost Square Tower (113) always mounts a precision Ballista (never splash Mangonel).
        if(IsResourceOutpostTower(tower))return Enums.eMappers.MAPPER_BALLISTA;
        int ballistas=ours==null ? 0 : ours.Count(u=>u.Owner==seat && u.Type==MountedBallista);
        int mangonels=ours==null ? 0 : ours.Count(u=>u.Owner==seat && u.Type==Mangonel);
        if(ballistas==0)return Enums.eMappers.MAPPER_BALLISTA;
        int enemySiege=foes==null ? 0 : foes.Count(u=>Opposes(u.Owner) &&
            (u.Type==FieldCatapult || u.Type==FieldTrebuchet || u.Type==FireBallista || u.Type==BatteringRam || u.Type==SiegeTowerUnit));
        if(enemySiege>=2 && ballistas<2)return Enums.eMappers.MAPPER_BALLISTA;
        bool outerCandidate=tower.Type==RoundTower || ballistas>=2;
        bool safeFireArc=sites==null || !sites.Any(b=>b.Owner==seat && !TeamEnclosure.Tower(b.Type) &&
            !TeamEnclosure.Gate(b.Type) && !IsKeep(b.Type) && SupportDistance(b.X,b.Y,tower.X+3,tower.Y+3)<=10);
        if(outerCandidate && mangonels*2<ballistas && hud->gold>=450 && hud->resources[GoodStone]>=25 && safeFireArc)
            return Enums.eMappers.MAPPER_MANGONEL;
        return Enums.eMappers.MAPPER_BALLISTA;
    }

    private bool CanMountTowerArtillery(int tick,Building tower,List<Soldier> ours,List<Soldier> foes,List<Building> sites,
        E.PlayStateReturnData* hud,out int mx,out int my,out Enums.eMappers mapper,out string reason)
    {
        mx=my=0;mapper=Enums.eMappers.MAPPER_BALLISTA;
        if(OnlineBuildUp) {reason="online buildup active";return false;}
        if(IsPeaceEcoBoom(hud)) {reason="peace P0 eco boom active";return false;}
        if(!SupportsBallista(tower)) {reason="tower type does not support artillery mounts";return false;}
        if(hud==null) {reason="hud unavailable";return false;}
        int retry;
        if(mountRetry.TryGetValue(tower.Id,out retry) && tick<retry) {reason="tower mount retry cooling down";return false;}
        var read=castleTerrain ?? layerTerrain ?? Terrain;
        if(TowerHasSiegeMount(tower,ours,read)) {reason="tower already has a siege mount";return false;}
        if(!TryTowerMountPoint(tower,read,out mx,out my)) {reason="tower roof tile not observed";return false;}
        if(!CastleHasStairs(tower)) {reason="tower has no climbable stair access";return false;}
        if(TowerMountBlockedByEnemy(mx,my,foes)) {reason="enemy inside build-block proximity";return false;}
        bool hasGuild=Count(counts,EngineersGuild)>0 || sites!=null && sites.Any(b=>b.Owner==seat && b.Type==EngineersGuild);
        if(!hasGuild) {reason="EngineersGuild required";return false;}
        if(!TowerMountOpeningEconomySafe(sites,hud)) {reason="opening economy safety floors not met";return false;}
        int existingMounts=ours==null ? 0 : ours.Count(u=>u.Owner==seat && IsDefensiveTowerMount(u.Type));
        int freeEng=ours==null ? 0 : ours.Count(u=>u.Owner==seat && u.Type==Engineer && EngineerAvailable(u,tick) &&
            !assignedTowerCrew.ContainsKey(u.Serial) && !assignedSiegeCrew.ContainsKey(u.Serial) && !IsShieldCrew(u));
        int goldFloor=existingMounts==0 ? (freeEng>=2 ? 220 : 280) : (freeEng>=2 ? 320 : 380);
        if(hud->gold<goldFloor) {reason="gold reserve floor not met";return false;}
        bool breach=sites!=null && HasObservedLayerBreach(sites);
        int stoneFloor=breach ? 15 : (existingMounts==0 ? 10 : 20);
        int cashOverride=breach ? 500 : 550;
        if(hud->resources[GoodStone]<stoneFloor && hud->gold<cashOverride) {reason="stone reserve floor not met";return false;}
        mapper=ChooseDefensiveTowerMountMapper(tower,ours,foes,sites,hud);
        reason="eligible";
        return true;
    }

    private int CountEngineersAtBallista(List<Soldier> ours,Soldier gun)
    {
        return ours.Count(u=>u.Type==Engineer && u.Distance(gun.X,gun.Y)<=2 &&
            (!assignedTowerCrew.ContainsKey(u.Serial) || assignedTowerCrew[u.Serial]==gun.Serial));
    }

    private void ObserveTowerBallistaCrews(int tick,List<Soldier> ours,List<Soldier> guns)
    {
        if(towerCrewDispatchTick==null)towerCrewDispatchTick=new Dictionary<uint,int>();
        if(towerCrewStartDist==null)towerCrewStartDist=new Dictionary<uint,Dictionary<uint,int>>();
        if(towerCrewFailures==null)towerCrewFailures=new Dictionary<uint,int>();
        var liveEngineers=ours.Where(u=>u.Type==Engineer).ToDictionary(u=>u.Serial);
        var gunBySerial=guns.ToDictionary(g=>g.Serial);
        foreach(var serial in assignedTowerCrew.Keys.ToList()) {
            if(!liveEngineers.ContainsKey(serial) || !gunBySerial.ContainsKey(assignedTowerCrew[serial]))
                assignedTowerCrew.Remove(serial);
        }
        foreach(var gId in towerCrewDispatchTick.Keys.Where(id=>!gunBySerial.ContainsKey(id)).ToList()) {
            towerCrewDispatchTick.Remove(gId);
            towerCrewStartDist.Remove(gId);
            towerCrewFailures.Remove(gId);
        }
        mannedMounts.RemoveWhere(id=>!gunBySerial.ContainsKey(id));
        foreach(var gun in guns) {
            int atGun=CountEngineersAtBallista(ours,gun);
            if(atGun>=2) {
                foreach(var u in ours.Where(u=>u.Type==Engineer && u.Distance(gun.X,gun.Y)<=2 &&
                    (!assignedTowerCrew.ContainsKey(u.Serial) || assignedTowerCrew[u.Serial]==gun.Serial)).Take(2))
                    assignedTowerCrew[u.Serial]=gun.Serial;
                if(mannedMounts.Add(gun.Serial))
                    Log(tick,"Two engineers reached the tower ballista at "+gun.X+","+gun.Y+".");
                towerCrewDispatchTick.Remove(gun.Serial);
                towerCrewStartDist.Remove(gun.Serial);
                towerCrewFailures.Remove(gun.Serial);
                continue;
            }
            int dispatchedAt;
            Dictionary<uint,int> starts;
            if(!towerCrewDispatchTick.TryGetValue(gun.Serial,out dispatchedAt) ||
                !towerCrewStartDist.TryGetValue(gun.Serial,out starts))continue;
            if(tick-dispatchedAt<500)continue;
            var dispatched=starts.Keys.Where(id=>liveEngineers.ContainsKey(id)).Select(id=>liveEngineers[id]).ToList();
            if(dispatched.Count==0) {
                towerCrewDispatchTick.Remove(gun.Serial);
                towerCrewStartDist.Remove(gun.Serial);
                continue;
            }
            int advanced=dispatched.Count(u=>u.Distance(gun.X,gun.Y)<=2 || starts[u.Serial]-u.Distance(gun.X,gun.Y)>=3);
            if(advanced==0 || tick-dispatchedAt>=3600) {
                foreach(var serial in starts.Keys) {
                    Soldier eng;
                    if(!liveEngineers.TryGetValue(serial,out eng) || eng.Distance(gun.X,gun.Y)>2) {
                        uint bound;
                        if(assignedTowerCrew.TryGetValue(serial,out bound) && bound==gun.Serial)
                            assignedTowerCrew.Remove(serial);
                        crewBusyUntil.Remove(serial);
                    }
                }
                int fails;
                towerCrewFailures.TryGetValue(gun.Serial,out fails);
                fails++;
                towerCrewFailures[gun.Serial]=fails;
                int backoff=fails==1 ? 9000 : fails==2 ? 24000 : 60000;
                batteryCrewReview[gun.Serial]=tick+backoff;
                towerCrewDispatchTick.Remove(gun.Serial);
                towerCrewStartDist.Remove(gun.Serial);
                Log(tick,"Tower ballista crew at "+gun.X+","+gun.Y+
                    (advanced==0 ? " made 0 progress (attempt " : " stalled before arrival (attempt ")+
                    fails+"); releasing engineers and backing off "+backoff+" ticks.");
            }
        }
        // Release stale unassigned-dispatch locks once cooldown ends if engineer never reached the roof.
        foreach(var pair in assignedTowerCrew.ToList()) {
            if(towerCrewDispatchTick.ContainsKey(pair.Value))continue;
            Soldier eng;
            Soldier gun;
            if(!liveEngineers.TryGetValue(pair.Key,out eng) || !gunBySerial.TryGetValue(pair.Value,out gun))continue;
            if(eng.Distance(gun.X,gun.Y)>2 && EngineerAvailable(eng,tick))
                assignedTowerCrew.Remove(pair.Key);
        }
    }

    private bool RunTowerBattery(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud,bool allowCrewing=true)
    {
        if(frontierName==null || orderPhase!=0 || drawing!=null)return false;
        var guns=ours.Where(u=>u.Owner==seat && IsDefensiveTowerMount(u.Type)).OrderBy(u=>u.Serial).ToList();
        ObserveTowerBallistaCrews(tick,ours,guns);
        // Home defense still needs the mobile battery while the main column
        // waits at the walls. Use its native ground bombardment against engines
        // already in reach instead of sending it through the enemy infantry.
        if(!peaceActive) {
            foreach(var piece in ours.Where(u=>u.Owner==seat && (u.Type==FieldCatapult || u.Type==FieldTrebuchet))
                .OrderBy(u=>u.Serial)) {
                int retry;
                if(siegeFireReview.TryGetValue(piece.Serial,out retry) && tick<retry)continue;
                bool staffed=staffedSiegePieces.Contains(piece.Serial) || assignedSiegeCrew.Count(pair=>pair.Value==piece.Serial)>=SiegeCrewSize(piece);
                if(!staffed)continue;
                var enemyGun=foes.Where(u=>Siege(u.Type) && u.Distance(piece.X,piece.Y)<=BombardRange(piece) && u.Distance(piece.X,piece.Y)>=8)
                    .OrderBy(BatteryPriority).ThenBy(u=>u.Health).ThenBy(u=>u.Serial).FirstOrDefault();
                if(enemyGun==null)continue;
                siegeCrew=new[]{piece.Id};siegeX=enemyGun.X;siegeY=enemyGun.Y;placementTick=tick;
                siegeBuild=Enums.GameActionCommand.Troops_AttackHere;
                siegeRecharge=hud->resources[GoodStone]>=10 && tick>=nextAmmoCheck;
                Log(tick,"Defensive field bombardment at "+siegeX+","+siegeY+"; target "+enemyGun.Serial+" health "+enemyGun.Health+".");
                AdvanceSiegePlacement(tick,hud);siegeFireReview[piece.Serial]=tick+1800;return true;
            }
        }
        var towers=sites.Where(b=>b.Owner==seat && SupportsBallista(b)).OrderBy(b=>b.Id).ToList();
        if(towers.Count==0)return false;
        bool preserveFieldEngineers=OffensiveSiegePriorityActive(tick,ours,foes,sites) &&
            ours.Count(u=>u.Owner==seat && (u.Type==FieldCatapult || u.Type==FieldTrebuchet))<2;
        foreach(var gun in guns) {
            if(observedMounts.Add(gun.Serial))Log(tick,"Mounted tower "+(gun.Type==Mangonel ? "mangonel" : "ballista")+" confirmed at "+gun.X+","+gun.Y+".");
            if(peaceActive)continue;
            int retry;
            int atGun=CountEngineersAtBallista(ours,gun);
            if(allowCrewing && atGun<2 && (!batteryCrewReview.TryGetValue(gun.Serial,out retry) || tick>=retry)) {
                var eligible=ours.Where(u=>u.Type==Engineer && EngineerAvailable(u,tick) && u.Distance(gun.X,gun.Y)>2 && u.Distance(gun.X,gun.Y)<=TowerBatteryCrewLookupRange &&
                        !assignedSiegeCrew.ContainsKey(u.Serial) &&
                        !guns.Any(other=>assignedTowerCrew.ContainsKey(u.Serial) && assignedTowerCrew[u.Serial]==other.Serial && u.Distance(other.X,other.Y)<=2) &&
                        (!assignedTowerCrew.ContainsKey(u.Serial) || assignedTowerCrew[u.Serial]==gun.Serial || guns.All(other=>other.Serial!=assignedTowerCrew[u.Serial])))
                    .OrderBy(u=>u.Distance(gun.X,gun.Y)).ThenBy(u=>u.Serial).ToList();
                int takeCount=preserveFieldEngineers ? Math.Min(2-atGun,Math.Max(0,eligible.Count-2)) : (2-atGun);
                var crew=eligible.Take(takeCount).ToList();
                if(crew.Count>0) {
                    var startMap=new Dictionary<uint,int>();
                    foreach(var man in crew) {
                        crewBusyUntil[man.Serial]=tick+4500;
                        assignedTowerCrew[man.Serial]=gun.Serial;
                        startMap[man.Serial]=man.Distance(gun.X,gun.Y);
                    }
                    towerCrewDispatchTick[gun.Serial]=tick;
                    towerCrewStartDist[gun.Serial]=startMap;
                    Order(tick,gun.Type==Mangonel ? "Crew tower mangonel" : "Crew tower ballista",crew,gun.X,gun.Y,new[]{gun.Id});
                    batteryCrewReview[gun.Serial]=tick+4500;
                    return true;
                }
            }
            var available=foes.Where(u=>{
                int until;
                return !batteryRetryTarget.TryGetValue(Tuple.Create(gun.Serial,u.Serial),out until) || tick>=until;
            }).ToList();
            var target=TowerBatteryTarget(gun,available,ours);
            uint assigned;
            int maxRange=gun.Type==Mangonel ? 55 : 65;
            if(target!=null && batteryTargets.TryGetValue(gun.Serial,out assigned)) {
                var incumbent=available.FirstOrDefault(u=>u.Serial==assigned && u.Distance(gun.X,gun.Y)<=maxRange &&
                    (gun.Type!=Mangonel || MangonelTargetSafe(gun,u,ours)));
                // Nearby infantry shuffle distance order each census. Keep an
                // existing shot unless a higher-priority siege target appears.
                if(incumbent!=null && BatteryPriority(incumbent)==BatteryPriority(target))target=incumbent;
            }
            if(target==null) {batteryTargets.Remove(gun.Serial);continue;}
            uint previous;
            bool same=batteryTargets.TryGetValue(gun.Serial,out previous) && previous==target.Serial;
            uint observed;
            int distance=target.Distance(gun.X,gun.Y);
            bool lostHealth=same && batteryTargetHealth.TryGetValue(gun.Serial,out observed) && target.Health<observed;
            if(lostHealth && target.Type==FieldCatapult)
                Log(tick,"Targeted catapult health fell from "+batteryTargetHealth[gun.Serial]+" to "+target.Health+".");
            if(!same || lostHealth || distance<batteryTargetDistance[gun.Serial]-2) {
                batteryNoProgressSince[gun.Serial]=tick; batteryTargetDistance[gun.Serial]=distance;
            } else if(tick-batteryNoProgressSince[gun.Serial]>=1800 && distance>25 && atGun>=2) {
                // A selected gun may still be out of range or have an obstructed shot.
                batteryRetryTarget[Tuple.Create(gun.Serial,target.Serial)]=tick+900;
                batteryTargets.Remove(gun.Serial);
                continue;
            }
            batteryTargetHealth[gun.Serial]=target.Health;
            if(same && batteryFireReview.TryGetValue(gun.Serial,out retry) && tick<retry)continue;
            Order(tick,gun.Type==Mangonel ? "Tower mangonel target" : target.Type==FieldCatapult ? "Tower ballista target catapult" : "Tower ballista target",
                new[]{gun},target.X,target.Y,new[]{target.Id});
            batteryTargets[gun.Serial]=target.Serial;batteryFireReview[gun.Serial]=tick+650;
            return true;
        }
        if(!allowCrewing)return false;
        var orderedTowers=towers.OrderBy(b=>enemy!=null ? Math.Abs(b.X+3-enemy.X)+Math.Abs(b.Y+3-enemy.Y) : b.Id)
            .ThenBy(b=>b.Type==RoundTower ? 0 : 1).ThenBy(b=>b.Id).ToList();
        foreach(var tower in orderedTowers) {
            int x,y;Enums.eMappers mapper;string mountReason;
            if(!CanMountTowerArtillery(tick,tower,ours,foes,sites,hud,out x,out y,out mapper,out mountReason))continue;
            LogEstateOrder(tick,hud,"tower battery",(int)mapper,x,y,
                (mapper==Enums.eMappers.MAPPER_MANGONEL ? "mangonel" : "ballista")+" mount on tower "+tower.Id);
            playerOrders.PlaceMapTool(mapper,x,y);
            mountRetry[tower.Id]=tick+1200;
            return true;
        }
        return false;
    }
}
