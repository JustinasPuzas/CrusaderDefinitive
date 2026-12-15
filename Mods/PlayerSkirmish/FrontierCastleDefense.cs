using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> castleTerrain=Terrain;
    private int castleDefenseStarted,castleLastPressure,castleNextOrder,castleNextPost,castleLastContact;
    private double castlePeakPressure;
    private bool castleEngaged;
    private readonly Dictionary<uint,int> castleApproach=new Dictionary<uint,int>();
    private readonly Dictionary<int,int> castleRejectedPosts=new Dictionary<int,int>();
    private readonly HashSet<uint> castleFlank=new HashSet<uint>(),castlePosting=new HashSet<uint>();
    private int castleFlankPhase,castleFlankStarted,castleFlankNext,castleFlankX,castleFlankY,castleFlankInitial;
    private int castleFlankApproachX,castleFlankApproachY;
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

    private static bool CastleMobile(Soldier unit)
    {return unit.Type==Horse || unit.Type==CamelLancer || unit.Type==Knight || unit.Type==BedouinHeavyCamel || unit.Type==BedouinSkirmisher || unit.Type==Bow;}

    private bool CastleOwnFort(Building site)
    {return site.Owner==seat && (TeamEnclosure.Tower(site.Type) || TeamEnclosure.Gate(site.Type));}

    private bool CastleHasStairs(Building tower)
    {
        if(curtain==null)return false;
        var access=frontierEarlyPost==null ? curtain : frontierEarlyPost.Concat(curtain);
        if(firstCurtain!=null)access=access.Concat(firstCurtain);
        if(resourceCurtain!=null)access=access.Concat(resourceCurtain);
        return access.Any(s=>s.Mapper==StairMapper && Math.Abs(s.X-tower.X)<=12 && Math.Abs(s.Y-tower.Y)<=12 &&
            TeamEnclosure.Stair(castleTerrain(s.X,s.Y)));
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
        foreach(var unit in threats) {
            int distance=unit.Distance(home.X,home.Y),previous;
            bool advancing=castleApproach.TryGetValue(unit.Serial,out previous) && distance+2<previous;
            if(distance<=52 || advancing || forts.Any(b=>unit.Distance(b.X,b.Y)<=32))incoming.Add(unit);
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
        bool urgent=incoming.Count>=5 || incoming.Any(u=>Siege(u.Type)) && incoming.Count>=2;
        if(urgent) {
            castleLastPressure=tick;
            castlePeakPressure=Math.Max(castlePeakPressure,pressure);
            if(castleDefenseStarted==0) {
                castleDefenseStarted=tick;
                castleEngaged=false;
                frontierMarching=false;frontierColumn.Clear();
                Log(tick,"Castle defense: holding the garrison against "+incoming.Count+" approaching troops.");
            }
        }
        if(castleDefenseStarted==0) {
            // The first online garrison may arrive as a handful of shooters.
            bool firstGarrison=onlineMatch && peaceEndTick>0 && tick-peaceEndTick<=2400;
            if(StationCastleShooters(tick,local,incoming,sites,forts,firstGarrison))return true;
            return false;
        }
        bool close=incoming.Any(u=>u.Distance(home.X,home.Y)<=29 || forts.Any(b=>u.Distance(b.X,b.Y)<=22));
        if(close) {castleEngaged=true;castleLastContact=tick;}
        // A stationary army outside the defenses must not pin a whole settlement
        // indefinitely. Keep a short recovery interval after a real engagement.
        bool ended=tick-castleLastPressure>1200 || !close && tick-castleLastContact>6500 && tick-castleDefenseStarted>6500;
        if(ended && castleFlank.Count==0) {
            Log(tick,"Castle defense: approaches cleared; releasing the field reserve.");
            castleDefenseStarted=castleLastContact=0;castlePeakPressure=0;castleEngaged=false;
            castlePosting.Clear();return false;
        }
        if(RunCastleFlank(tick,fighters,incoming,foes,forts,pressure))return true;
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
        var shooters=ours.Where(u=>CastleShooter(u) && !castleFlank.Contains(u.Serial))
            .OrderByDescending(u=>u.Type==Crossbowman).ThenBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).ToList();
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

    private bool RunCastleFlank(int tick,List<Soldier> ours,List<Soldier> incoming,List<Soldier> foes,List<Building> forts,double pressure)
    {
        var men=ours.Where(u=>castleFlank.Contains(u.Serial)).ToList();
        var target=foes.FirstOrDefault(u=>u.Serial==castleFlankTarget && Siege(u.Type));
        if(castleFlank.Count>0) {
            bool wounded=men.Count>0 && men.Average(u=>u.MaxHealth==0?1:(double)u.Health/u.MaxHealth)<0.6;
            double screen=target==null ? 0 : CastleScreenStrength(foes.Where(u=>!Siege(u.Type) && u.Distance(target.X,target.Y)<=18),men);
            bool endangered=incoming.Count(u=>u.Distance(home.X,home.Y)<14)>=5;
            bool recall=target==null || wounded || men.Count*3<castleFlankInitial*2 || screen>CastleStrength(men)*0.85 || endangered || tick-castleFlankStarted>5500;
            if(recall && castleFlankPhase!=4) {
                castleFlankPhase=4;castleFlankNext=0;
                Log(tick,"Castle defense: recalling flank after losses, screening or pressure on the keep.");
            }
            if(men.Count==0) {castleFlank.Clear();castleFlankPhase=0;return false;}
            if(tick<castleFlankNext)return false;
            if(castleFlankPhase==4) {
                var away=men.Where(u=>u.Distance(home.X+3,home.Y+3)>10).ToList();
                if(away.Count==0 || tick-castleFlankStarted>8500) {castleFlank.Clear();castleFlankPhase=0;return false;}
                Order(tick,"Recall castle flank",away,home.X+3,home.Y+3,new int[0]);castleFlankNext=tick+1200;return true;
            }
            int arrived=men.Count(u=>u.Distance(castleFlankX,castleFlankY)<=10);
            if(castleFlankPhase==1 && arrived>=Math.Max(3,men.Count*2/3)) {
                castleFlankPhase=2;
                Log(tick,"Castle defense: flank reached the lateral staging point.");
                castleFlankX=castleFlankApproachX;castleFlankY=castleFlankApproachY;
                Order(tick,"Flank staging",men,castleFlankX,castleFlankY,new int[0]);
                castleFlankNext=tick+500;return true;
            }
            if(castleFlankPhase==2 && arrived>=Math.Max(3,men.Count*2/3))castleFlankPhase=3;
            if(castleFlankPhase==3 && target!=null) {
                Order(tick,"Castle flank siege engine",men,target.X,target.Y,new[]{target.Id});castleFlankNext=tick+1200;return true;
            }
            // A staged march retains its order until arrival or a real recall.
            return false;
        }
        var local=ours.Where(u=>u.Distance(home.X,home.Y)<=75).ToList();
        if(!castleEngaged || tick-castleLastContact>2000 || pressure<=0 || local.Count<24 || forts.Count==0)return false;
        var available=local.Where(u=>CastleMobile(u) && !frontierHomeGuard.Contains(u.Serial) && !castlePosting.Contains(u.Serial) &&
            !CastleOnTower(u,forts) && (u.MaxHealth==0 || (double)u.Health/u.MaxHealth>=0.75)).OrderBy(u=>u.Type==Horse?0:1).ThenBy(u=>u.Serial).ToList();
        int size=Math.Min(24,Math.Min(available.Count,local.Count/4));
        if(size<5)return false;
        var party=available.Take(size).ToList();
        double reserve=CastleStrength(local.Where(u=>!party.Contains(u)));
        bool weakened=pressure<castlePeakPressure*0.8;
        if(reserve<pressure*(weakened?0.8:1.0))return false;
        foreach(var gun in foes.Where(u=>Siege(u.Type) && u.Distance(home.X,home.Y)>25 && u.Distance(home.X,home.Y)<=90).OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial)) {
            double screen=CastleScreenStrength(foes.Where(u=>!Siege(u.Type) && u.Distance(gun.X,gun.Y)<=18),party);
            if(screen>CastleStrength(party)*0.65)continue;
            int x,y,approachX,approachY;
            if(!CastleFlankPoint(gun,foes,out x,out y,out approachX,out approachY))continue;
            castleFlank.Clear();castleFlank.UnionWith(party.Select(u=>u.Serial));
            castleFlankTarget=gun.Serial;castleFlankPhase=1;castleFlankStarted=tick;castleFlankInitial=party.Count;
            castleFlankX=x;castleFlankY=y;castleFlankNext=tick+1000;
            castleFlankApproachX=approachX;castleFlankApproachY=approachY;
            Order(tick,"Flank staging",party,x,y,new int[0]);
            Log(tick,"Castle defense: sending "+party.Count+" troops around the engaged column toward a siege engine.");
            return true;
        }
        return false;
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
