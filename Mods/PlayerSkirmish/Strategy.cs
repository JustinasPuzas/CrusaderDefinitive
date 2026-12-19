using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private static readonly int[] mercTypes = {Sling,Bow,Horse,Assassin,Sword};
    private readonly int[] ownMix = new int[5];
    private int threatCount, rangedEnemies, heavyEnemies, siegeEngines, enemyCount;
    private Soldier enemyLord;
    private int nextGarrison, nextAssault, nextTowerWatch;
    private readonly HashSet<uint> towerWatch=new HashSet<uint>();
    private const int WallFlag=1 << 8, MoatFlag=1 << 30;
    private int assaultSeat, firstBarrierDistance, nextCharge;
    private bool committed;
    private readonly HashSet<uint> charging=new HashSet<uint>();
    private static bool Siege(int type) { return type==FieldCatapult || type==FieldTrebuchet || type==SiegeTowerUnit || type==BatteringRam || type==MountedBallista || type==FireBallista; }
    private static bool Ranged(int type) { return type==Archer || type==Crossbowman || type==Bow || type==Sling || type==Horse; }
    private static bool Armored(int type) { return type==Pikeman || type==Swordsman || type==Knight || type==Sword || type==CamelLancer; }
    private string Phase(int tick) { return tick<3500 ? "opening" : tick<16000 ? "midgame" : "late"; }

    private void ReadArmies(List<Soldier> troops)
    {
        Array.Clear(ownMix,0,ownMix.Length);
        threatCount=rangedEnemies=heavyEnemies=siegeEngines=enemyCount=0;
        foreach (var u in troops) {
            if (u.Owner==seat) {
                int index=Array.IndexOf(mercTypes,u.Type);
                if(index>=0) ownMix[index]++;
            } else if (Opposes(u.Owner)) {
                enemyCount++;
                if (Ranged(u.Type)) rangedEnemies++;
                if (Armored(u.Type)) heavyEnemies++;
                if (Siege(u.Type)) siegeEngines++;
                if (u.Distance(home.X,home.Y)<=75) threatCount++;
            }
        }
    }

    private void Recruit(int tick, E.PlayStateReturnData* hud)
    {
        if(frontierName!=null) { RecruitFrontier(tick,hud); return; }
        if(openStart && shared==null && frontierName==null) {
            if(Count(counts,MercenaryPost)>0 && hud->peasants_available_for_troops>0 && hud->gold>=60) playerOrders.Recruit((Enums.eChimps)Assassin, 1);
            return;
        }
        if(hud->peasants_available_for_troops<(tick<5000 && frontierName==null ? 6 : 1)) return;
        int reserve=tick<6000 ? 450 : hud->total_food<15 ? 75 : 20;
        if(specialty==FrontierLords.Specialty.Armour && Count(counts,StoneBarracks)>0 && hud->gold>35 &&
            hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0 && tick%100==0) {
            playerOrders.Recruit(Enums.eChimps.CHIMP_TYPE_PIKEMAN,1);
            return;
        }
        if(StockCrossbows && Count(counts,StoneBarracks)>0 && hud->resources[GoodCrossbows]>0 && hud->resources[GoodLeatherArmour]>0 && hud->gold>30 && tick%40!=0) {
            playerOrders.Recruit(Enums.eChimps.CHIMP_TYPE_XBOWMAN, 1);
            return;
        }
        if(Count(counts,MercenaryPost)==0) return;
        int available=hud->gold-reserve;
        if(available<12) return;
        int guard=peaceMinutes>0 ? Math.Min(48,12+threatCount) : Math.Min(34,8+threatCount);
        if(posture=="fortify" && threatCount>=8) guard+=4;
        if(ownMix[0]<guard && tick%40==0) {
            playerOrders.Recruit((Enums.eChimps)Sling, 1);
            return;
        }
        if(peaceEndTick>0 && opponents.Count>1 && ownMix[1]<55 && available>=75 &&
            (tick-peaceEndTick<8000 || threatCount>10)) {
            playerOrders.Recruit((Enums.eChimps)Bow, 1);
            return;
        }
        if(frontierName!=null && available>=100 && tick%100==0 &&
            (specialty==FrontierLords.Specialty.Food || heavyEnemies>=8 || focus=="ranged") && ownMix[1]<guard) {
            playerOrders.Recruit((Enums.eChimps)Bow,1);
            return;
        }
        if(available<60 || Count(counts,BedouinStockade)==0) return;
        if((focus=="mobile" || specialty==FrontierLords.Specialty.Cavalry || frontierName!=null && siegeEngines>=2) && ownMix[2]<(specialty==FrontierLords.Specialty.Cavalry?14:3) && available>=160 && tick%100==0)
            playerOrders.Recruit((Enums.eChimps)Horse, 1);
        else if(focus=="ranged" && ownMix[1]<4 && available>=150 && tick%100==0)
            playerOrders.Recruit((Enums.eChimps)Bow, 1);
        else
            playerOrders.Recruit((Enums.eChimps)(tick%100<(specialty==FrontierLords.Specialty.Siege ? 70 : focus=="heavy" ? 50 : 40) ? Sapper : Assassin), 1);
    }

    private bool PostTowerWatch(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings)
    {
        if(shared==null || tick<nextTowerWatch) return false;
        nextTowerWatch=tick+200;
        towerWatch.Clear();
        var ranged=ours.Where(u=>(u.Type==Archer || u.Type==Crossbowman || u.Type==Bow || u.Type==Sling) && !ClearancePartyReserved(u))
            .OrderBy(u=>u.Distance(home.X+3,home.Y+3)).ThenBy(u=>u.Serial).ToList();
        // Four nearest shooters stay with the lord. Only the surplus can be posted.
        var relief=ranged.Skip(4).ToList();
        if(relief.Count==0) return false;
        var read=castleTerrain ?? layerTerrain ?? Terrain;
        var posts=from tower in buildings where tower.Owner==seat && TeamEnclosure.Tower(tower.Type)
            && curtain.Any(s=>s.Mapper==LookoutTowerMapper && Math.Abs(s.X-tower.X)<=3 && Math.Abs(s.Y-tower.Y)<=3)
            let pressure=foes.Count(u=>u.Distance(tower.X+1,tower.Y+1)<=28 && u.Type!=Engineer && u.Type!=Miner1 && u.Type!=Miner2)
            orderby pressure descending,tower.Id select new {tower,pressure};
        bool sent=false;
        foreach(var post in posts) {
            int x=post.tower.X+1,y=post.tower.Y+1;
            var squad=relief.OrderBy(u=>u.Distance(x,y)).ThenBy(u=>u.Serial)
                .Take(post.pressure>=3?6:2).ToList();
            foreach(var u in squad) {towerWatch.Add(u.Serial);relief.Remove(u);}
            var moving=squad.Where(u=>read(u.X,u.Y).structure_layer!=post.tower.Id).ToList();
            if(!sent && moving.Count>0) {
                Order(tick,post.pressure>=3?"Reinforce threatened tower":"Post tower watch",moving,x,y,new int[0]);
                sent=true;
            }
        }
        return sent;
    }

    private void Maneuver(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings,E.PlayStateReturnData* hud)
    {
        ObserveRiders(tick,ours);
        if(frontierName!=null && !peaceActive) RefreshTierAPatrolBreakouts(tick,ours,foes);
        var riderReserves=ours;
        if(frontierName!=null && !peaceActive && orderPhase==0 && drawing==null &&
            ProtectFrontierLord(tick,ours,foes,buildings))return;
        bool deferBallistaCrew=frontierName!=null && OffensiveSiegePriorityActive(tick,ours,foes,buildings);
        if(frontierName!=null && RunTowerBattery(tick,ours,foes,buildings,hud,!deferBallistaCrew))return;
        if(peaceActive) return;
        if (orderPhase!=0 || drawing!=null || ours.Count==0) return;
        if(frontierName!=null && Riders(tick,ours,foes,riderReserves,true))return;
        // Let observed cavalry movement finish while the rest of the army works.
        ours=ours.Where(u=>!RiderManeuverReserved(u)).ToList();
        if(ours.Count==0)return;
        if(frontierName!=null && DefendFrontierCastle(tick,ours,foes,buildings))return;
        if(frontierName!=null) {
            var firingTowers=buildings.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type)).ToList();
            ours=ours.Where(u=>!castleFlank.Contains(u.Serial) && !castlePosting.Contains(u.Serial) && !(CastleShooter(u) && CastleOnTower(u,firingTowers))).ToList();
        }
        var keeps = AlliedKeeps(buildings,hud);
        var mobile=frontierName==null ? ours : ours.Where(u=>!frontierHomeGuard.Contains(u.Serial) && !castleFlank.Contains(u.Serial) && !GateApproachReserved(u) && !ClearancePartyReserved(u) && !resourcePatrol.Contains(u.Serial)).ToList();
        if(TeamRelief(tick,mobile,foes,keeps)) return;
        if(reliefParty.Count>0) ours=ours.Where(u=>!reliefParty.Contains(u.Serial)).ToList();
        if(reliefHomeGuard.Count>0) ours=ours.Where(u=>!reliefHomeGuard.Contains(u.Serial)).ToList();
        if(frontierName!=null) {
            if(PostTowerWatch(tick,ours.Where(u=>!frontierHomeGuard.Contains(u.Serial) &&
                !FrontierSupportReserved(u) && !GateApproachReserved(u) && !ClearancePartyReserved(u) && !batteryScreen.Contains(u.Serial)).ToList(),foes,buildings))return;
            if(towerWatch.Count>0)ours=ours.Where(u=>!towerWatch.Contains(u.Serial)).ToList();
            if(StationFrontierGuard(tick,ours)) return;
            ours=ours.Where(u=>!frontierHomeGuard.Contains(u.Serial)).ToList();
            if(RunContestedBuildClearance(tick,ours,foes,buildings)) return;
            ours=ours.Where(u=>!ClearancePartyReserved(u)).ToList();
            if(RunGateApproach(tick,ours,foes,buildings))return;
            ours=ours.Where(u=>!GateApproachReserved(u)).ToList();
            if(RunFrontierSupport(tick,ours,foes,buildings,hud,frontierMarching)) return;
            ours=ours.Where(u=>!FrontierSupportReserved(u)).ToList();
            if(RunFrontierSiege(tick,ours,foes,buildings,hud,riderReserves)) return;
            if(deferBallistaCrew && RunTowerBattery(tick,riderReserves,foes,buildings,hud,true)) return;
            Riders(tick,ours,foes,riderReserves);
            return;
        }
        if(PostTowerWatch(tick,ours,foes,buildings)) return;
        if(reliefHomeGuard.Count>0) ours=ours.Where(u=>!towerWatch.Contains(u.Serial)).ToList();
        if(openStart && openTarget!=null && frontierName==null) {
            if(tick<nextAssault) return;
            var party=ours.Where(u=>u.Type==Assassin).Take(500).ToList();
            if(party.Count==0 || !committed && party.Count<(peaceEndTick>0 ? 42 : 18)) return;
            committed=true;
            var reinforcements=party.Where(u=>u.Distance(openTarget.X,openTarget.Y)>24).ToList();
            if(reinforcements.Count>=6 && reinforcements.Count<party.Count) party=reinforcements;
            InviteSiege(tick,openTarget.Owner,keeps,hud);
            Order(tick,"Keep strike on seat "+openTarget.Owner,party,openTarget.X,openTarget.Y,new[]{openTarget.Id});
            nextAssault=tick+1000;
            return;
        }
        if(enemyLord==null) return;
        if(tick>=nextGarrison) {
            var guards=ours.Where(u=>(u.Type==Sling || u.Type==Bow || u.Type==Archer || u.Type==Crossbowman) &&
                !towerWatch.Contains(u.Serial) && u.Distance(home.X+3,home.Y+3)>5).ToList();
            if(guards.Count>=4) {
                Order(tick,"Keep garrison",guards,home.X+3,home.Y+3,new int[0]);
                nextGarrison=tick+1000;
                return;
            }
        }
        if(peaceEndTick>0 && opponents.Count>1 && tick-peaceEndTick<8000) return;
        if(tick<nextAssault) { Riders(tick,ours,foes); return; }
        if(assaultSeat!=enemy.Owner) {
            assaultSeat=enemy.Owner; firstBarrierDistance=0; committed=false; charging.Clear();
        }
        var force=ours.Where(u=>u.Type==Sapper || u.Type==Assassin || u.Type==Spearman || u.Type==BedouinDemolisher || frontierName!=null && u.Type==Pikeman).Take(500).ToList();
        int threshold=posture=="assault" ? 36 : posture=="fortify" && threatCount>=8 ? 46 : 42;
        if(peaceEndTick>0 && opponents.Count>1) threshold=78;
        if(frontierMilestone=="muster") threshold=Math.Max(96,threshold);
        if(force.Count==0 || (!committed && force.Count<threshold)) { Riders(tick,ours,foes); return; }
        committed=true;
        InviteSiege(tick,enemy.Owner,keeps,hud);
        var gate=buildings.Where(b=>b.Owner==enemy.Owner && TeamEnclosure.Gate(b.Type))
            .OrderBy(b=>Math.Abs(b.X-home.X)+Math.Abs(b.Y-home.Y)).FirstOrDefault();
        bool atKeep=peaceMinutes>0 ? force.Count(u=>u.Distance(enemyLord.X,enemyLord.Y)<8)>=4
            : force.Any(u=>u.Distance(enemyLord.X,enemyLord.Y)<12);
        if(gate==null || atKeep) {
            Order(tick,"Strike keep",force,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
            nextAssault=tick+200;
            return;
        }

        int dx=Math.Sign(gate.X-enemy.X), dy=Math.Sign(gate.Y-enemy.Y);
        if(Math.Abs(gate.X-enemy.X)>Math.Abs(gate.Y-enemy.Y)) dy=0; else dx=0;
        int x=enemy.X-dy*11, y=enemy.Y+dx*11;
        int barrier=0;
        bool moat=false;
        for(int dist=50;dist>0;dist--) {
            var tile=Terrain(x+dist*dx,y+dist*dy);
            moat=(tile.logic_layer & MoatFlag)!=0;
            if(!moat && ((tile.logic_layer & WallFlag)==0 || tile.structure_layer!=0)) continue;
            x+=dist*dx; y+=dist*dy; barrier=dist; break;
        }
        if(firstBarrierDistance==0 && barrier>0 && !moat) firstBarrierDistance=barrier;
        if(tick>=nextCharge && (barrier==0 || firstBarrierDistance-barrier>=3)) {
            var assassins=force.Where(u=>u.Type==Assassin && (!charging.Contains(u.Serial) || u.Distance(enemyLord.X,enemyLord.Y)>32)).ToList();
            if(assassins.Count>=4) {
                foreach(var unit in assassins) charging.Add(unit.Serial);
                Order(tick,"Exploit crossing",assassins,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                nextCharge=tick+750; nextAssault=tick+50; return;
            }
        }
        var workers=force.Where(u=>u.Type!=Assassin).ToList();
        if(workers.Count>0 && force.Any(u=>u.Distance(x,y)<28)) force=workers;
        if(barrier==0) {
            Order(tick,"Finish lord",force,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
            nextAssault=tick+400; return;
        }
        string name=moat ? "Fill enemy moat" : "Breach outer wall";
        if(force.All(u=>u.Distance(x,y)>25)) {
            x+=dx*6; y+=dy*6; name="March to crossing";
        }
        Order(tick,name,force,x,y,new int[0]);
        nextAssault=tick+200;
    }
}
