using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private readonly HashSet<uint> raidTroops=new HashSet<uint>();
    private readonly HashSet<uint> raidScreen=new HashSet<uint>();
    private readonly HashSet<uint> siegeCoverTroops=new HashSet<uint>();
    private int nextSupportSurvey,nextRaidOrder,nextEscortOrder,nextCoverOrder,nextRaidOpportunity;
    private int raidTargetId,raidOwner,raidType,raidX,raidY,raidHealth,raidStarted,raidLastProgress,raidDistance,raidInitialSize;
    private int designatedEngineer;
    private int coverOwner,coverX,coverY,raidDemand,coverDemand;
    private bool raidDamaged,raidDispatched;
    private readonly Dictionary<int,int> supportCounts=new Dictionary<int,int>();

    // Call once per tactical census, before recruitment. Teams see the same board.
    private void SurveyFrontierSupport(int tick,List<Soldier> troops,List<Building> buildings)
    {
        if(frontierName==null || home==null || tick<nextSupportSurvey) return;
        nextSupportSurvey=tick+200;
        supportCounts.Clear();
        foreach(var group in troops.Where(u=>u.Owner==seat).GroupBy(u=>u.Type)) supportCounts[group.Key]=group.Count();
        raidDemand=coverDemand=0;
        int previousCoverOwner=coverOwner; coverOwner=0;
        var foes=troops.Where(u=>Opposes(u.Owner)).ToList();
        var own=troops.Where(u=>u.Owner==seat).ToList();
        TrackRaid(tick,own,buildings);
        designatedEngineer=0;
        if(peaceActive || foes.Count(u=>SupportFighter(u) && u.Distance(home.X,home.Y)<=35)>=6) return;
        var target=buildings.FirstOrDefault(b=>b.Owner==(frontierTarget>0?frontierTarget:enemy==null?0:enemy.Owner) && IsKeep(b.Type));
        if(target==null) return;
        var builderSet=new HashSet<int>(frontierBuilders ?? new[]{seat});
        var keeps=buildings.Where(b=>IsKeep(b.Type) && builderSet.Contains(b.Owner)).ToList();
        // Prefer a teammate already operating a forward train. Before departure,
        // favor the keep with an engineer guild and a usable nearby crew.
        designatedEngineer=keeps.Where(k=>foes.Count(u=>SupportFighter(u) && u.Distance(k.X,k.Y)<=35)<6)
            .Select(k=>new {seatId=k.Owner,rank=
                troops.Count(u=>u.Owner==k.Owner && (u.Type==FieldCatapult || u.Type==FieldTrebuchet || u.Type==FireBallista) && u.Distance(target.X,target.Y)<110)*1000+
                troops.Count(u=>u.Owner==k.Owner && u.Type==Engineer && u.Distance(target.X,target.Y)<110)*100+
                Math.Min(16,troops.Count(u=>u.Owner==k.Owner && u.Type==Engineer))*3+
                (buildings.Any(b=>b.Owner==k.Owner && b.Type==EngineersGuild) ? 12 : 0)})
            .OrderByDescending(k=>k.rank).ThenBy(k=>k.seatId).Select(k=>k.seatId).FirstOrDefault();
        var train=troops.Where(u=>builderSet.Contains(u.Owner) && u.Owner!=seat &&
                (u.Type==FieldCatapult || u.Type==FieldTrebuchet || u.Type==FireBallista || u.Type==Engineer) && u.Distance(target.X,target.Y)<110)
            .Where(u=>keeps.Any(k=>k.Owner==u.Owner && u.Distance(k.X,k.Y)>55))
            .OrderByDescending(u=>u.Type!=Engineer).ThenByDescending(u=>u.Owner==previousCoverOwner).ThenBy(u=>u.Distance(target.X,target.Y)).ThenBy(u=>u.Owner).ThenBy(u=>u.Serial).FirstOrDefault();
        bool ownTrain=troops.Any(u=>u.Owner==seat && (u.Type==FieldCatapult || u.Type==FieldTrebuchet || u.Type==FireBallista) && u.Distance(target.X,target.Y)<110);
        if(!ownTrain && train!=null && SelectSiegeCover(train,target,keeps,troops,foes)==seat) {
            coverOwner=train.Owner; coverX=train.X; coverY=train.Y;
            coverDemand=foes.Any(u=>Armored(u.Type) && u.Distance(coverX,coverY)<32) ? Pikeman : Horse;
            return;
        }
        if(tick>=nextRaidOpportunity && raidTargetId==0 && !IsDefensivePosture(posture) && !IsBoomPosture(posture)) {
            var victim=RaidOpportunity(buildings,foes);
            if(victim!=null) raidDemand=SupportSlave;
        }
    }

    private static bool SupportFighter(Soldier u)
    {return u.Type>=Archer && u.Type<=Knight || u.Type>=Bow && u.Type<=SupportFire || u.Type>=CamelLancer && u.Type<=BedouinDemolisher;}

    private static bool CoverFighter(Soldier u)
    {return Ranged(u.Type) || u.Type==Spearman || u.Type==Pikeman || u.Type==Swordsman || u.Type==Sword || u.Type==CamelLancer || u.Type==BedouinHeavyCamel;}

    private static int SupportDistance(int x,int y,int a,int b)
    {return Math.Max(Math.Abs(x-a),Math.Abs(y-b));}

    // Every helper elects the same eligible cover commander. A threatened keep
    // and an army with no spare fighters cannot volunteer another lord's troops.
    private static int SelectSiegeCover(Soldier train,Building target,List<Building> keeps,List<Soldier> troops,List<Soldier> foes)
    {
        var choices=from keep in keeps where keep.Owner!=train.Owner
            let force=troops.Where(u=>u.Owner==keep.Owner && SupportFighter(u)).ToList()
            let shooters=force.Count(CoverFighter)
            let pressure=foes.Count(u=>SupportFighter(u) && u.Distance(keep.X,keep.Y)<=35)
            where pressure<6 && force.Count>=18 && shooters>=8
            orderby shooters*4-SupportDistance(keep.X,keep.Y,train.X,train.Y)/6 descending,keep.Owner
            select keep.Owner;
        return choices.FirstOrDefault();
    }

    private Building RaidOpportunity(List<Building> buildings,List<Soldier> foes)
    {
        return buildings.Where(b=>Opposes(b.Owner) && b.Health>0 &&
                new[]{Woodcutter,IronMine,Hunter,Fletcher,Armourer,Tanner,Bakery,Quarry,WheatFarm,Orchard,Mill}.Contains(b.Type))
            .Where(b=>!foes.Any(u=>Ranged(u.Type) && u.Distance(b.X,b.Y)<=24))
            .Where(b=>!buildings.Any(k=>k.Owner==b.Owner && (TeamEnclosure.Tower(k.Type) || IsKeep(k.Type)) &&
                SupportDistance(b.X,b.Y,k.X,k.Y)<=28))
            .OrderByDescending(b=>b.Type==WheatFarm || b.Type==Bakery || b.Type==Mill)
            .ThenBy(b=>SupportDistance(b.X,b.Y,home.X,home.Y)).ThenBy(b=>b.Id).FirstOrDefault();
    }

    // Recruitment remains paid through the caller's ordinary native recruit API.
    private int FrontierSupportRecruitType(E.PlayStateReturnData* hud)
    {
        if(frontierName==null || peaceActive || hud->total_food<15 || hud->gold<250) return 0;
        if(coverOwner>0) {
            if(coverDemand==Pikeman && hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0 && Count(counts,StoneBarracks)>0 && Count(supportCounts,Pikeman)<12) return Pikeman;
            if(Count(supportCounts,Horse)<12 && Count(counts,MercenaryPost)>0 && hud->gold>400) return Horse;
            if(Count(supportCounts,Bow)<24 && Count(counts,MercenaryPost)>0) return Bow;
        }
        if(!IsDefensivePosture(posture) && !IsBoomPosture(posture) && (raidDemand!=0 || raidTargetId>0)) {
            bool raidPosture=IsRaidPosture(posture);
            int horseCap=raidPosture ? 10 : 6;
            int horseGold=raidPosture ? 300 : 400;
            int incendiaries=Count(supportCounts,SupportSlave)+Count(supportCounts,SupportFire);
            // Build a mounted escort alongside the raiders. A small early raid
            // must not consume every new peasant while the keep is thinly held.
            if(Count(supportCounts,Horse)<Math.Min(horseCap,(incendiaries+1)/2) && Count(counts,MercenaryPost)>0 && hud->gold>horseGold)return Horse;
            int combatTotal=supportCounts.Where(p=>p.Key!=SupportSlave && p.Key!=SupportFire &&
                (p.Key>=Archer && p.Key<=Knight || p.Key>=Bow && p.Key<=BedouinDemolisher)).Sum(p=>p.Value);
            int raiders=raidPosture ? Math.Min(22,Math.Max(6,combatTotal/6)) : Math.Min(18,Math.Max(4,combatTotal/8));
            if(incendiaries<raiders && Count(counts,MercenaryPost)>0) return SupportSlave;
            if(Count(supportCounts,Horse)<horseCap && Count(counts,MercenaryPost)>0 && hud->gold>horseGold) return Horse;
        }
        return 0;
    }

    private bool FrontierSupportReserved(Soldier soldier)
    {return raidTroops.Contains(soldier.Serial) || raidScreen.Contains(soldier.Serial) || siegeCoverTroops.Contains(soldier.Serial);}

    private List<Soldier> SupportSurplus(List<Soldier> ours)
    {
        var field=ours.Where(u=>SupportFighter(u) && !batteryScreen.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial) && !towerWatch.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial)).ToList();
        var guards=new HashSet<uint>(field.OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial)
            .Take(Math.Max(8,(field.Count+2)/3)).Select(u=>u.Serial));
        return field.Where(u=>!guards.Contains(u.Serial)).ToList();
    }

    // After TeamRelief and before generic garrison orders. The caller excludes
    // FrontierSupportReserved soldiers from its separate main assault column.
    private bool RunFrontierSupport(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings,
        E.PlayStateReturnData* hud,bool committedSiege)
    {
        if(frontierName==null || peaceActive || home==null || orderPhase!=0 || drawing!=null) return false;
        var living=new HashSet<uint>(ours.Select(u=>u.Serial));
        raidTroops.IntersectWith(living); raidScreen.IntersectWith(living); siegeCoverTroops.IntersectWith(living);
        bool emergency=foes.Count(u=>SupportFighter(u) && u.Distance(home.X,home.Y)<=35)>=6;
        if(emergency) {
            var recalled=ours.Where(FrontierSupportReserved).ToList();
            EndRaid(tick,"Keep threatened"); siegeCoverTroops.Clear(); coverOwner=0;
            if(recalled.Count==0) return false;
            Order(tick,"Recall support to keep",recalled,home.X+3,home.Y+3,new int[0]); nextCoverOrder=tick+900; return true;
        }
        if(coverOwner>0) return CoverSiege(tick,ours,foes,buildings);
        siegeCoverTroops.Clear();
        if(raidTargetId>0) return AdvanceRaid(tick,ours,foes,buildings);
        if(committedSiege || tick<nextRaidOpportunity || raidDemand==0 || hud->total_food<15 ||
            IsDefensivePosture(posture) || IsBoomPosture(posture)) return false;
        var target=RaidOpportunity(buildings,foes);
        if(target==null) return false;
        var spare=SupportSurplus(ours);
        bool raidPosture=IsRaidPosture(posture);
        var raiders=spare.Where(u=>u.Type==SupportSlave || u.Type==SupportFire).Take(24).ToList();
        int minimum=raidPosture
            ? Math.Max(4,Math.Min(8,ours.Count(FieldSoldier)/10))
            : Math.Max(4,Math.Min(10,ours.Count(FieldSoldier)/8));
        if(raiders.Count<minimum || raiders.Count<10 && !spare.Any(u=>u.Type==Horse))return false;
        raidTroops.UnionWith(raiders.Select(u=>u.Serial));
        raidScreen.UnionWith(spare.Where(u=>u.Type==Horse).Take(raidPosture ? 10 : 8).Select(u=>u.Serial));
        raidTargetId=target.Id; raidOwner=target.Owner; raidType=target.Type; raidX=target.X; raidY=target.Y;
        raidHealth=target.Health; raidDamaged=raidDispatched=false; raidStarted=raidLastProgress=tick; raidInitialSize=raiders.Count;
        raidDistance=raiders.Min(u=>u.Distance(raidX,raidY)); nextRaidOrder=tick; nextEscortOrder=tick;
        Log(tick,"Raid targeting enemy seat "+raidOwner+" structure "+raidType+" with "+raiders.Count+" raiders and "+raidScreen.Count+" mounted escorts.");
        return AdvanceRaid(tick,ours,foes,buildings);
    }

    private void TrackRaid(int tick,List<Soldier> ours,List<Building> buildings)
    {
        if(raidTargetId==0) return;
        var target=buildings.FirstOrDefault(b=>b.Id==raidTargetId && b.Owner==raidOwner && b.Type==raidType && b.X==raidX && b.Y==raidY);
        if(target==null) {EndRaid(tick,"Target removed");return;}
        if(target.Health<raidHealth) {
            if(!raidDamaged) Log(tick,"Raid target health fell for enemy seat "+raidOwner+" structure "+raidType+", health "+raidHealth+" to "+target.Health+".");
            raidDamaged=true; raidHealth=target.Health; raidLastProgress=tick;
        }
        var raiders=ours.Where(u=>raidTroops.Contains(u.Serial)).ToList();
        if(raiders.Count==0) {EndRaid(tick,"Raiders lost");return;}
        int distance=raiders.Min(u=>u.Distance(raidX,raidY));
        if(distance<=raidDistance-3) {raidLastProgress=tick;raidDistance=distance;}
    }

    private void EndRaid(int tick,string reason)
    {
        if(raidTargetId!=0) Log(tick,reason+"; ending raid on seat "+raidOwner+" after "+(tick-raidStarted)+" ticks.");
        int cooldown=IsRaidPosture(posture) ? 2800 : (IsDefensivePosture(posture) || IsBoomPosture(posture)) ? 7000 : 5000;
        raidTargetId=raidDemand=0;raidTroops.Clear();raidScreen.Clear();nextRaidOpportunity=tick+cooldown;
    }

    private bool AdvanceRaid(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings)
    {
        var raiders=ours.Where(u=>raidTroops.Contains(u.Serial)).ToList();
        var escort=ours.Where(u=>raidScreen.Contains(u.Serial)).ToList();
        bool attrition=raiders.Count<Math.Max(4,raidInitialSize/2);
        bool stalled=tick-raidLastProgress>4800;
        if(attrition || stalled) {
            var retreat=raiders.Concat(escort).ToList();EndRaid(tick,attrition?"Raid losses too high":"Raid approach stalled");
            if(retreat.Count==0) return false;
            Order(tick,"Withdraw raid",retreat,home.X+3,home.Y+3,new int[0]);return true;
        }
        if(raiders.Count==0)return false;
        var vanguard=raiders.OrderBy(u=>u.Distance(raidX,raidY)).ThenBy(u=>u.Serial).First();
        var pursuer=foes.Where(u=>SupportFighter(u) && u.Distance(vanguard.X,vanguard.Y)<=22)
            .OrderBy(u=>u.Distance(vanguard.X,vanguard.Y)).ThenBy(u=>u.Serial).FirstOrDefault();
        if(raidDispatched && escort.Count>0 && tick>=nextEscortOrder) {
            int x,y;
            if(pursuer!=null) {
                if(!SupportPoint(vanguard.X,vanguard.Y,home.X,home.Y,foes,8,out x,out y)) return false;
                bool meleeClose=!Ranged(pursuer.Type) && escort.Any(u=>u.Distance(pursuer.X,pursuer.Y)<9);
                if(meleeClose) {
                    if(!SupportPoint(vanguard.X,vanguard.Y,home.X,home.Y,foes,15,out x,out y)) return false;
                    Order(tick,"Raid escort breaks contact",escort,x,y,new int[0]);
                } else Order(tick,"Screen raid from defenders",escort,pursuer.X,pursuer.Y,new[]{pursuer.Id});
            } else {
                if(!SupportPoint(vanguard.X,vanguard.Y,home.X,home.Y,foes,6,out x,out y)) return false;
                Order(tick,"Escort raid column",escort,x,y,new int[0]);
            }
            nextEscortOrder=tick+1000;return true;
        }
        // Let an existing attack continue. Only restart a stalled approach after
        // enough time to distinguish a stuck unit from a long cross-map journey.
        if(raidDispatched && (tick<nextRaidOrder || tick-raidLastProgress<1800)) return false;
        Order(tick,"Raid exposed economy",raiders,raidX+1,raidY+1,new int[0]);
        raidDispatched=true;nextRaidOrder=tick+2400;return true;
    }

    private bool CoverSiege(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> buildings)
    {
        var available=SupportSurplus(ours).Where(CoverFighter).ToList();
        bool mountedThreat=foes.Any(u=>(u.Type==Horse || u.Type==CamelLancer || u.Type==BedouinHeavyCamel) && u.Distance(coverX,coverY)<=32);
        int nearbyMelee=foes.Count(u=>SupportFighter(u) && !Ranged(u.Type) && u.Distance(coverX,coverY)<=26);
        int meleeGoal=Math.Min(16,Math.Max(available.Count/5,nearbyMelee/2));
        var line=available.Where(u=>!Ranged(u.Type)).OrderByDescending(u=>siegeCoverTroops.Contains(u.Serial))
            .ThenByDescending(u=>mountedThreat && (u.Type==Spearman || u.Type==Pikeman)).ThenBy(u=>u.Serial).Take(meleeGoal).ToList();
        var shooters=available.Where(u=>Ranged(u.Type)).OrderByDescending(u=>siegeCoverTroops.Contains(u.Serial))
            .ThenBy(u=>u.Distance(coverX,coverY)).ThenBy(u=>u.Serial).Take(60-line.Count);
        var surplus=line.Concat(shooters).ToList();
        if(surplus.Count<6) {siegeCoverTroops.Clear();return false;}
        siegeCoverTroops.Clear();siegeCoverTroops.UnionWith(surplus.Select(u=>u.Serial));
        if(tick<nextCoverOrder)return false;
        var attacker=foes.Where(u=>SupportFighter(u) && u.Distance(coverX,coverY)<=26)
            .OrderBy(u=>u.Distance(coverX,coverY)).ThenByDescending(u=>Armored(u.Type)).ThenBy(u=>u.Serial).FirstOrDefault();
        if(attacker!=null) {
            Order(tick,"Protect allied siege seat "+coverOwner,surplus,attacker.X,attacker.Y,new[]{attacker.Id});
            nextCoverOrder=tick+800;return true;
        }
        int x,y;
        if(!SupportPoint(coverX,coverY,home.X,home.Y,foes,10,out x,out y))return false;
        var moving=surplus.Where(u=>u.Distance(x,y)>9).ToList();
        if(moving.Count==0)return false;
        Order(tick,"Cover allied siege seat "+coverOwner,moving,x,y,new int[0]);nextCoverOrder=tick+1600;return true;
    }

    private static bool SupportPoint(int anchorX,int anchorY,int homeX,int homeY,List<Soldier> foes,int offset,out int x,out int y)
    {
        int span=Math.Max(1,SupportDistance(homeX,homeY,anchorX,anchorY));
        int baseX=anchorX+(homeX-anchorX)*offset/span,baseY=anchorY+(homeY-anchorY)*offset/span;
        var choices=from dx in new[]{0,-4,4,-8,8} from dy in new[]{0,-4,4,-8,8}
            let px=baseX+dx let py=baseY+dy
            where GameWorld.ContainsCoordinate(px,py)
            let cell=Terrain(px,py)
            where cell.path_connection_layer>0 && cell.structure_layer==0 && !TeamEnclosure.Wall(cell) && (cell.logic_layer&MoatFlag)==0
            let exposure=foes.Count(u=>Ranged(u.Type) && u.Distance(px,py)<26)
            orderby exposure,SupportDistance(px,py,baseX,baseY),px,py
            select new[]{px,py};
        var point=choices.FirstOrDefault();
        x=point==null?0:point[0];y=point==null?0:point[1];return point!=null;
    }
}
