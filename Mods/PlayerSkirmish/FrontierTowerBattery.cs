using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private const int MountedBallista=(int)Enums.eChimps.CHIMP_TYPE_BALLISTA;
    private const int FieldCatapult=(int)Enums.eChimps.CHIMP_TYPE_CATAPULT;
    private const int FieldTrebuchet=(int)Enums.eChimps.CHIMP_TYPE_TREBUCHET;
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

    private static bool SupportsBallista(Building tower)
    {
        return tower.Type==(int)Enums.eStructs.STRUCT_TOWER4 || tower.Type==(int)Enums.eStructs.STRUCT_TOWER5;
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

    private bool RunTowerBattery(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud)
    {
        if(frontierName==null || orderPhase!=0 || drawing!=null)return false;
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
                siegeRecharge=hud->resources[(int)Enums.Goods.STORED_STONE_BLOCKS]>=10 && tick>=nextAmmoCheck;
                Log(tick,"Defensive field bombardment at "+siegeX+","+siegeY+"; target "+enemyGun.Serial+" health "+enemyGun.Health+".");
                AdvanceSiegePlacement(tick,hud);siegeFireReview[piece.Serial]=tick+1800;return true;
            }
        }
        var towers=sites.Where(b=>b.Owner==seat && SupportsBallista(b)).OrderBy(b=>b.Id).ToList();
        if(towers.Count==0)return false;
        var guns=ours.Where(u=>u.Owner==seat && u.Type==MountedBallista).OrderBy(u=>u.Serial).ToList();
        foreach(var gun in guns) {
            if(observedMounts.Add(gun.Serial))Log(tick,"Mounted tower ballista confirmed at "+gun.X+","+gun.Y+".");
            if(peaceActive)continue;
            int retry;
            int atGun=ours.Count(u=>u.Type==30 && u.Distance(gun.X,gun.Y)<=2 &&
                assignedTowerCrew.ContainsKey(u.Serial) && assignedTowerCrew[u.Serial]==gun.Serial);
            if(atGun>=2 && mannedMounts.Add(gun.Serial))Log(tick,"Two engineers reached the tower ballista at "+gun.X+","+gun.Y+".");
            if(atGun<2 && (!batteryCrewReview.TryGetValue(gun.Serial,out retry) || tick>=retry)) {
                var crew=ours.Where(u=>u.Type==30 && EngineerAvailable(u,tick) && u.Distance(gun.X,gun.Y)<=70 &&
                        !guns.Any(other=>assignedTowerCrew.ContainsKey(u.Serial) && assignedTowerCrew[u.Serial]==other.Serial && u.Distance(other.X,other.Y)<=2) && (!assignedTowerCrew.ContainsKey(u.Serial) ||
                        assignedTowerCrew[u.Serial]==gun.Serial || guns.All(other=>other.Serial!=assignedTowerCrew[u.Serial])))
                    .OrderBy(u=>u.Distance(gun.X,gun.Y)).ThenBy(u=>u.Serial).Take(2-atGun).ToList();
                if(crew.Count>0) {
                    foreach(var man in crew) {
                        crewBusyUntil[man.Serial]=tick+4500;
                        assignedTowerCrew[man.Serial]=gun.Serial;
                    }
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
        if(hud->gold<130 || hud->total_food<15)return false;
        foreach(var tower in towers) {
            int x=tower.X+3,y=tower.Y+3,retry;
            if(guns.Any(u=>u.X==x && u.Y==y) || ours.Any(u=>u.Type==(int)Enums.eChimps.CHIMP_TYPE_MANGONEL && u.X==x && u.Y==y) ||
                mountRetry.TryGetValue(tower.Id,out retry) && tick<retry || Terrain(x,y).structure_layer!=tower.Id)continue;
            LogEstateOrder(tick,hud,"tower battery",(int)Enums.eMappers.MAPPER_BALLISTA,x,y,"artillery mount on tower "+tower.Id);
            E.DLL_StartMapAction((int)Enums.eMappers.MAPPER_BALLISTA);
            E.DLL_MapAction((int)Enums.eMappers.MAPPER_BALLISTA,x,y,0,seat,true,false,1);
            mountRetry[tower.Id]=tick+1200;
            return true;
        }
        return false;
    }
}
