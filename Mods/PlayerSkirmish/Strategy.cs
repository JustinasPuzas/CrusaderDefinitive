using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private const int Bow=70, Sling=72, Assassin=73, Horse=74, Sword=75;
    private static readonly int[] mercTypes = {Sling,Bow,Horse,Assassin,Sword};
    private readonly int[] ownMix = new int[5];
    private int threatCount, rangedEnemies, heavyEnemies, siegeEngines, enemyCount;
    private int nextRiderOrder, lastRetreat = -1000;
    private Soldier enemyLord;
    private uint trackedRider;
    private int nextGarrison, nextAssault, nextTowerWatch;
    private readonly HashSet<uint> towerWatch=new HashSet<uint>();
    private const int Sapper=(int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER;
    private const int WallFlag=1 << 8, MoatFlag=1 << 30;
    private int assaultSeat, firstBarrierDistance, nextCharge;
    private bool committed;
    private readonly HashSet<uint> charging=new HashSet<uint>();
    private int retreatX, retreatY, kiteDistance;
    private bool measuredKite;
    private static bool Siege(int type) { return type==39 || type==40 || type==58 || type==59 || type==61 || type==77; }
    private static bool Ranged(int type) { return type==22 || type==23 || type==Bow || type==Sling || type==Horse; }
    private static bool Armored(int type) { return type==25 || type==27 || type==28 || type==75 || type==78; }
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
        if(openStart && shared==null && frontierName==null) {
            if(Count(counts,8)>0 && hud->peasants_available_for_troops>0 && hud->gold>=60) playerOrders.Recruit((Enums.eChimps)Assassin, 1);
            return;
        }
        if(hud->peasants_available_for_troops<(tick<5000 && frontierName==null ? 6 : 1)) return;
        int reserve=tick<6000 ? 450 : hud->total_food<15 ? 75 : 20;
        if(specialty==FrontierLords.Specialty.Armour && Count(counts,9)>0 && hud->gold>35 &&
            hud->resources[20]>0 && hud->resources[24]>0 && tick%100==0) {
            playerOrders.Recruit(Enums.eChimps.CHIMP_TYPE_PIKEMAN,1);
            return;
        }
        if(StockCrossbows && Count(counts,9)>0 && hud->resources[18]>0 && hud->resources[23]>0 && hud->gold>30 && tick%40!=0) {
            playerOrders.Recruit(Enums.eChimps.CHIMP_TYPE_XBOWMAN, 1);
            return;
        }
        if(Count(counts,8)==0) return;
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
        if(available<60 || Count(counts,108)==0) return;
        if((focus=="mobile" || specialty==FrontierLords.Specialty.Cavalry || frontierName!=null && siegeEngines>=2) && ownMix[2]<(specialty==FrontierLords.Specialty.Cavalry?14:3) && available>=160 && tick%100==0)
            playerOrders.Recruit((Enums.eChimps)Horse, 1);
        else if(focus=="ranged" && ownMix[1]<4 && available>=150 && tick%100==0)
            playerOrders.Recruit((Enums.eChimps)Bow, 1);
        else
            playerOrders.Recruit((Enums.eChimps)(tick%100<(specialty==FrontierLords.Specialty.Siege ? 70 : focus=="heavy" ? 50 : 40) ? Sapper : Assassin), 1);
    }

    private bool Riders(int tick,List<Soldier> ours,List<Soldier> foes)
    {
        if (tick<nextRiderOrder || foes.Count==0) return false;
        var riders=ours.Where(u=>u.Type==Horse).ToList();
        if (riders.Count==0) return false;
        // Pick the rider actually in contact. Use only its local squad for this maneuver.
        Soldier lead=null, threat=null;
        int distance=23;
        foreach(var rider in riders) foreach(var foe in foes) {
            int d=rider.Distance(foe.X,foe.Y);
            if(d<distance) { distance=d; lead=rider; threat=foe; }
        }
        if (lead==null) return false;
        var squad=riders.Where(u=>u.Distance(lead.X,lead.Y)<=16).ToList();
        if (distance<=9 && !Ranged(threat.Type) && !Siege(threat.Type)) {
            int bestScore=distance, destX=lead.X, destY=lead.Y;
            for (int dx=-1; dx<=1; dx++) for(int dy=-1; dy<=1; dy++) {
                int x=lead.X+dx*14, y=lead.Y+dy*14;
                var tile=Terrain(x,y);
                if (tile.path_connection_layer<=0 || tile.structure_layer!=0) continue;
                int nearest=foes.Where(u=>u.Distance(lead.X,lead.Y)<40).Min(u=>u.Distance(x,y));
                int score=nearest*4-Math.Min(120,Math.Max(Math.Abs(x-home.X),Math.Abs(y-home.Y)))/10;
                if(nearest>distance+3 && score>bestScore) {bestScore=score; destX=x;destY=y;}
            }
            if (destX==lead.X && destY==lead.Y) return false;
            Order(tick,"Kite back",squad,destX,destY,new int[0]);
            lastRetreat=tick;
            if(!measuredKite) {
                trackedRider=lead.Serial; retreatX=destX; retreatY=destY; kiteDistance=lead.Distance(destX,destY);
            }
        } else {
            if (tick-lastRetreat<80) return false;
            Order(tick,"Mounted skirmish",squad,threat.X,threat.Y,new[]{threat.Id});
        }
        nextRiderOrder=tick+100;
        return true;
    }

    private bool PostTowerWatch(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings)
    {
        if(shared==null || tick<nextTowerWatch) return false;
        nextTowerWatch=tick+200;
        towerWatch.Clear();
        var ranged=ours.Where(u=>u.Type==22 || u.Type==23 || u.Type==Bow || u.Type==Sling)
            .OrderBy(u=>u.Distance(home.X+3,home.Y+3)).ThenBy(u=>u.Serial).ToList();
        // Four nearest shooters stay with the lord. Only the surplus can be posted.
        var relief=ranged.Skip(4).ToList();
        if(relief.Count==0) return false;
        var posts=from tower in buildings where tower.Owner==seat && TeamEnclosure.Tower(tower.Type)
            && curtain.Any(s=>s.Mapper==110 && Math.Abs(s.X-tower.X)<=3 && Math.Abs(s.Y-tower.Y)<=3)
            let pressure=foes.Count(u=>u.Distance(tower.X+1,tower.Y+1)<=28 && u.Type!=30 && u.Type!=31 && u.Type!=32)
            orderby pressure descending,tower.Id select new {tower,pressure};
        bool sent=false;
        foreach(var post in posts) {
            int x=post.tower.X+1,y=post.tower.Y+1;
            var squad=relief.OrderBy(u=>u.Distance(x,y)).ThenBy(u=>u.Serial)
                .Take(post.pressure>=3?6:2).ToList();
            foreach(var u in squad) {towerWatch.Add(u.Serial);relief.Remove(u);}
            var moving=squad.Where(u=>Terrain(u.X,u.Y).structure_layer!=post.tower.Id).ToList();
            if(!sent && moving.Count>0) {
                Order(tick,post.pressure>=3?"Reinforce threatened tower":"Post tower watch",moving,x,y,new int[0]);
                sent=true;
            }
        }
        return sent;
    }

    private void Maneuver(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings,E.PlayStateReturnData* hud)
    {
        if(peaceActive) return;
        if (!measuredKite && trackedRider!=0) {
            var rider=ours.FirstOrDefault(u=>u.Serial==trackedRider);
            if (rider!=null && kiteDistance-rider.Distance(retreatX,retreatY)>=3) {
                measuredKite=true;
                Log(tick,"Horse archer confirmed moving toward its retreat tile.");
            }
        }
        if (orderPhase!=0 || drawing!=null || ours.Count==0) return;
        var keeps = AlliedKeeps(buildings,hud);
        if(TeamRelief(tick,ours,foes,keeps)) return;
        if(reliefParty.Count>0) ours=ours.Where(u=>!reliefParty.Contains(u.Serial)).ToList();
        if(reliefHomeGuard.Count>0) ours=ours.Where(u=>!reliefHomeGuard.Contains(u.Serial)).ToList();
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
            var guards=ours.Where(u=>(u.Type==Sling || u.Type==Bow || u.Type==22 || u.Type==23) &&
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
        var force=ours.Where(u=>u.Type==Sapper || u.Type==Assassin || u.Type==24 || u.Type==85 || frontierName!=null && u.Type==25).Take(500).ToList();
        int threshold=posture=="assault" ? 36 : posture=="fortify" && threatCount>=8 ? 46 : 42;
        if(peaceEndTick>0 && opponents.Count>1) threshold=78;
        if(frontierMilestone=="muster") threshold=Math.Max(96,threshold);
        if(force.Count==0 || (!committed && force.Count<threshold)) { Riders(tick,ours,foes); return; }
        committed=true;
        InviteSiege(tick,enemy.Owner,keeps,hud);
        var gate=buildings.Where(b=>b.Owner==enemy.Owner && ((b.Type>=45 && b.Type<=48)||(b.Type>=127 && b.Type<=134)))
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
