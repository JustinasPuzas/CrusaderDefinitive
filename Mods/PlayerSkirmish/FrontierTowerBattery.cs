using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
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

    private static bool SupportsBallista(Building tower)
    {
        return tower.Type==SquareTower || tower.Type==RoundTower;
    }

    private static int BatteryPriority(Soldier unit)
    {return unit.Type==FieldCatapult ? 0 : unit.Type==FieldTrebuchet ? 1 : Siege(unit.Type) ? 2 : 3;}

    private static Soldier TowerBatteryTarget(Soldier piece,IEnumerable<Soldier> enemies)
    {
        // The native engine decides line of fire and actual weapon reach.
        return enemies.Where(u=>u.Owner!=piece.Owner && (FieldSoldier(u) || Siege(u.Type)) && u.Distance(piece.X,piece.Y)<=65)
            .OrderBy(BatteryPriority)
            .ThenBy(u=>u.Distance(piece.X,piece.Y)).ThenBy(u=>u.Health).ThenBy(u=>u.Serial).FirstOrDefault();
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
        var guns=ours.Where(u=>u.Owner==seat && u.Type==MountedBallista).OrderBy(u=>u.Serial).ToList();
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
            if(observedMounts.Add(gun.Serial))Log(tick,"Mounted tower ballista confirmed at "+gun.X+","+gun.Y+".");
            if(peaceActive)continue;
            int retry;
            int atGun=CountEngineersAtBallista(ours,gun);
            if(allowCrewing && atGun<2 && (!batteryCrewReview.TryGetValue(gun.Serial,out retry) || tick>=retry)) {
                var eligible=ours.Where(u=>u.Type==Engineer && EngineerAvailable(u,tick) && u.Distance(gun.X,gun.Y)>2 && u.Distance(gun.X,gun.Y)<=70 &&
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
                    Order(tick,"Crew tower ballista",crew,gun.X,gun.Y,new[]{gun.Id});
                    batteryCrewReview[gun.Serial]=tick+4500;
                    return true;
                }
            }
            var available=foes.Where(u=>{
                int until;
                return !batteryRetryTarget.TryGetValue(Tuple.Create(gun.Serial,u.Serial),out until) || tick>=until;
            }).ToList();
            var target=TowerBatteryTarget(gun,available);
            uint assigned;
            if(target!=null && batteryTargets.TryGetValue(gun.Serial,out assigned)) {
                var incumbent=available.FirstOrDefault(u=>u.Serial==assigned && u.Distance(gun.X,gun.Y)<=65);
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
            Order(tick,target.Type==FieldCatapult ? "Tower ballista target catapult" : "Tower ballista target",
                new[]{gun},target.X,target.Y,new[]{target.Id});
            batteryTargets[gun.Serial]=target.Serial;batteryFireReview[gun.Serial]=tick+650;
            return true;
        }
        if(!allowCrewing || hud->gold<130 || hud->total_food<15)return false;
        var read=castleTerrain ?? Terrain;
        foreach(var tower in towers) {
            int x=tower.X+3,y=tower.Y+3,retry;
            if(guns.Any(u=>u.X==x && u.Y==y) || ours.Any(u=>u.Type==Mangonel && u.X==x && u.Y==y) ||
                mountRetry.TryGetValue(tower.Id,out retry) && tick<retry || read(x,y).structure_layer!=tower.Id)continue;
            LogEstateOrder(tick,hud,"tower battery",(int)Enums.eMappers.MAPPER_BALLISTA,x,y,"artillery mount on tower "+tower.Id);
            playerOrders.PlaceMapTool(Enums.eMappers.MAPPER_BALLISTA,x,y);
            mountRetry[tower.Id]=tick+1200;
            return true;
        }
        return false;
    }
}
