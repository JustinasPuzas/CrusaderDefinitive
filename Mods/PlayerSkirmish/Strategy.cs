using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;
using Action = Enums.GameActionCommand;

public sealed unsafe partial class Captain
{
    private const int Bow=70, Sling=72, Assassin=73, Horse=74, Sword=75;
    private static readonly int[] mercTypes = {Sling,Bow,Horse,Assassin,Sword};
    private static readonly int[] mercCosts = {12,75,80,60,80};
    private readonly int[] ownMix = new int[5];
    private int threatCount, rangedEnemies, heavyEnemies, siegeEngines, enemyCount, nextSpecialist;
    private int nextManeuver, nextRiderOrder, lastRetreat = -1000;
    private Soldier enemyLord;
    private uint trackedRider;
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
        if (Count(counts,8)==0 || hud->peasants_available_for_troops < (tick<3500 && threatCount<4 ? 3 : 1)) return;
        int reserve = hud->total_food<12 ? 45 : 20;
        int available=hud->gold-reserve;
        int total=ownMix.Sum();
        if (available<mercCosts[0]) return;
        // Smooth desired mix as enemy units arrive or die. New recruits count immediately until the next census.
        int[] weight={55,12,16,10,10};
        if (tick<3500) weight[0]+=35;
        if (heavyEnemies*3>=Math.Max(1,enemyCount)) { weight[2]+=28; weight[4]+=15; weight[0]-=12; }
        if (rangedEnemies*2>=Math.Max(1,enemyCount)) { weight[3]+=26; weight[4]+=12; }
        if (siegeEngines>0) {weight[2]+=15; weight[3]+=10;}
        if (focus=="mobile") weight[2]+=35;
        if (focus=="ranged") weight[1]+=35;
        if (focus=="heavy") weight[4]+=35;
        int best=0;
        double priority=Double.MinValue;
        for (int i=0;i<weight.Length;i++) {
            double score=(double)weight[i]/(1+ownMix[i]);
            if (score>priority) {best=i; priority=score;}
        }
        // Keep a cheap emergency screen. Once secure, bank gold for the counter unit.
        if (available<mercCosts[best]) {
            if (total>=18 && tick>=nextSpecialist && tick%1800<700 && threatCount*2<total && hud->total_food>=20) return;
            best=0;
        }
        Command(Action.MakeTroop,1,mercTypes[best]);
        ownMix[best]++;
        if(best!=0) nextSpecialist=tick+1400;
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

    private void Maneuver(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings)
    {
        if (!measuredKite && trackedRider!=0) {
            var rider=ours.FirstOrDefault(u=>u.Serial==trackedRider);
            if (rider!=null && kiteDistance-rider.Distance(retreatX,retreatY)>=3) {
                measuredKite=true;
                Log(tick,"Horse archer confirmed moving toward its retreat tile.");
            }
        }
        if (orderPhase!=0 || drawing!=null || ours.Count==0) return;
        var nearby=foes.Where(u=>u.Distance(home.X,home.Y)<=75).ToList();
        if (tick>=nextManeuver) {
            if (nearby.Count>=4) {
                var target=nearby.OrderBy(u=>Siege(u.Type)?0:1).ThenBy(u=>u.Distance(home.X,home.Y)).First();
                var guards=ours.Where(u=>u.Type!=Horse && u.Distance(home.X,home.Y)<=90).ToList();
                if (guards.Count>0) {
                    Order(tick,"Intercept",guards,target.X,target.Y,new[]{target.Id});
                    nextManeuver=tick+400; return;
                }
            } else if (tick>=3500 && ours.Count>=24) {
                int reserve=Math.Max(12,ours.Count/(posture=="fortify"?2:3));
                var guard=new HashSet<int>(ours.OrderBy(u=>u.Distance(home.X,home.Y)).Take(reserve).Select(u=>u.Id));
                var force=ours.Where(u=>!guard.Contains(u.Id)).OrderByDescending(u=>u.Type==Assassin).Take(500).ToList();
                bool assault=tick>=16000 && force.Count>=(posture=="assault"?32:52) &&
                    (force.Count*2>=enemyCount || siegeRepelled);
                var target=buildings.Where(b=>Opposes(b.Owner) && (b.Type==3 || b.Type==5 || b.Type==19 || b.Type==20 || b.Type==32))
                    .OrderBy(b=>foes.Count(u=>u.Distance(b.X,b.Y)<24)*6+Math.Abs(b.X-home.X)+Math.Abs(b.Y-home.Y)).FirstOrDefault();
                if (assault || (target!=null && posture!="fortify" && force.Count>=(posture=="raid"?10:15))) {
                    bool atKeep=assault && (target==null || force.Count(u=>u.Distance(enemy.X,enemy.Y)<45)>18 ||
                        force.Count>=110);
                    int x=atKeep || target==null ? enemy.X : target.X;
                    int y=atKeep || target==null ? enemy.Y : target.Y;
                    if (!assault) force=force.OrderByDescending(u=>u.Type==Horse || u.Type==Assassin).Take(posture=="raid"?28:18).ToList();
                    int[] targets=new int[0];
                    if(atKeep && enemyLord!=null && force.Count(u=>u.Distance(enemyLord.X,enemyLord.Y)<25)>=6) {
                        x=enemyLord.X; y=enemyLord.Y; targets=new[]{enemyLord.Id};
                    }
                    // Aim at a reachable approach when the column is far away. Once
                    // troops are beside the target, a click on its footprint attacks it.
                    if(targets.Length==0 && force.Count(u=>u.Distance(x,y)<16)<3) {
                        int best=int.MaxValue, approachX=x, approachY=y;
                        for(int dx=-7; dx<=7; dx+=2) for(int dy=-7; dy<=7; dy+=2) {
                            var cell=Terrain(x+dx,y+dy);
                            if(cell.path_connection_layer<=0 || cell.structure_layer!=0 || cell.wall_owner_layer!=0) continue;
                            int cost=Math.Abs(x+dx-home.X)+Math.Abs(y+dy-home.Y);
                            if(cost<best) {best=cost; approachX=x+dx; approachY=y+dy;}
                        }
                        x=approachX; y=approachY;
                    }
                    Order(tick,assault ? (siegeRepelled?"Counterattack":"Assault") : "Economy raid",force,x,y,targets);
                    nextManeuver=tick+(assault?1200:900); return;
                }
            }
            nextManeuver=tick+100;
        }
        Riders(tick,ours,foes);
    }
}
