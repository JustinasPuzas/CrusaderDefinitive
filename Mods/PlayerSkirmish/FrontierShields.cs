using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private sealed class PatrolPairContext
    {
        internal uint RiderSerial;
        internal uint ShieldSerial;
        internal PatrolPairState State;
        internal int StateEnteredTick;
        internal int NextShieldOrderTick;
        internal int NextRiderOrderTick;
        internal int AnchorX;
        internal int AnchorY;
        internal int SkirmishAnchorX;
        internal int SkirmishAnchorY;
    }

    private readonly Dictionary<uint,uint> shieldOperators=new Dictionary<uint,uint>();
    private readonly HashSet<uint> observedShields=new HashSet<uint>(),movingShields=new HashSet<uint>();
    private readonly Dictionary<uint,int> shieldNextOrder=new Dictionary<uint,int>();
    private readonly Dictionary<uint,int[]> shieldMoveStart=new Dictionary<uint,int[]>();
    private uint pendingShieldBuilder;
    private int pendingShieldTick,nextShieldBuild,lastShieldCrewSurvey;
    private int FrontierShieldCrewNeeded {get;set;}

    // Phase 5 Tier A — Bijective 1:1 ARAB_HORSEMAN + PORTABLE_SHIELD Paced Patrol tables (lazily initialized for reflection fixtures).
    private Dictionary<uint,uint> patrolShieldByRider;
    private Dictionary<uint,uint> patrolRiderByShield;
    private Dictionary<uint,PatrolPairContext> patrolPairs;
    private HashSet<uint> patrolBreakoutRiders;
    private Func<int,int,E.LogicDebugInfo> shieldTerrain=Terrain;
    private bool tierAPatrolActive;
    private int tierAPatrolAnchorX,tierAPatrolAnchorY,tierAPatrolTargetPairs,lastTierAPatrolSurvey;
    private int TierAPatrolRidersNeeded {get;set;}
    private int TierAPatrolEngineersNeeded {get;set;}

    private Dictionary<uint,uint> PatrolShieldByRider
    {get {return patrolShieldByRider ?? (patrolShieldByRider=new Dictionary<uint,uint>());}}
    private Dictionary<uint,uint> PatrolRiderByShield
    {get {return patrolRiderByShield ?? (patrolRiderByShield=new Dictionary<uint,uint>());}}
    private Dictionary<uint,PatrolPairContext> PatrolPairs
    {get {return patrolPairs ?? (patrolPairs=new Dictionary<uint,PatrolPairContext>());}}
    private HashSet<uint> PatrolBreakoutRiders
    {get {return patrolBreakoutRiders ?? (patrolBreakoutRiders=new HashSet<uint>());}}

    private bool IsTierAPatrolRider(uint serial)
    {return patrolShieldByRider!=null && patrolShieldByRider.ContainsKey(serial);}
    private bool IsTierAPatrolShield(uint serial)
    {return patrolRiderByShield!=null && patrolRiderByShield.ContainsKey(serial);}
    private bool IsPatrolRiderInMeleeBreakout(uint serial)
    {return patrolBreakoutRiders!=null && patrolBreakoutRiders.Contains(serial);}

    private bool IsShieldCrew(Soldier unit)
    {return unit.Serial==pendingShieldBuilder || shieldOperators.Values.Contains(unit.Serial);}

    private Func<int,int,E.LogicDebugInfo> ShieldTerrainRead()
    {
        if(shieldTerrain!=null && shieldTerrain!=Terrain)return shieldTerrain;
        if(siegeTerrain!=null && siegeTerrain!=Terrain)return siegeTerrain;
        if(layerTerrain!=null && layerTerrain!=Terrain)return layerTerrain;
        return Terrain;
    }

    private bool ShieldGroundWalkable(int x,int y)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=ShieldTerrainRead()(x,y);
        return tile.path_connection_layer>0 && tile.structure_layer==0 && !StandingWall(tile) &&
            (tile.logic_layer & MoatFlag)==0 && !TeamEnclosure.NaturalBarrier(tile);
    }

    private List<Soldier> FreeShieldEngineers(int tick,List<Soldier> ours)
    {
        return ours.Where(u=>u.Type==Engineer && EngineerAvailable(u,tick) && !IsShieldCrew(u) &&
            !assignedTowerCrew.ContainsKey(u.Serial) && !assignedSiegeCrew.ContainsKey(u.Serial) &&
            !FrontierMoatReserved(u) && !reliefParty.Contains(u.Serial) && !FrontierSupportReserved(u))
            .OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).ToList();
    }

    private void ReleaseTierAPatrol(int tick,string reason)
    {
        int released=patrolShieldByRider==null ? 0 : patrolShieldByRider.Count;
        if(patrolShieldByRider!=null) {
            if(resourcePatrol!=null) {
                foreach(uint r in patrolShieldByRider.Keys) resourcePatrol.Remove(r);
            }
            patrolShieldByRider.Clear();
        }
        if(patrolRiderByShield!=null) patrolRiderByShield.Clear();
        if(patrolPairs!=null) patrolPairs.Clear();
        if(patrolBreakoutRiders!=null) patrolBreakoutRiders.Clear();
        tierAPatrolActive=false;
        tierAPatrolTargetPairs=0;
        TierAPatrolRidersNeeded=0;
        TierAPatrolEngineersNeeded=0;
        if(released>0)
            Log(tick,"Tier A 1:1 horse+shield patrol released ("+reason+"); freed "+released+" pairs back to main army.");
    }

    private bool IsPatrolRiderEligible(Soldier u)
    {
        if(u==null || u.Owner!=seat || u.Type!=Horse)return false;
        uint s=u.Serial;
        if(frontierHomeGuard!=null && frontierHomeGuard.Contains(s))return false;
        if(frontierColumn!=null && frontierColumn.Contains(s))return false;
        if(castleFlank!=null && castleFlank.Contains(s))return false;
        if(castlePosting!=null && castlePosting.Contains(s))return false;
        if(towerWatch!=null && towerWatch.Contains(s))return false;
        if(reliefParty!=null && reliefParty.Contains(s))return false;
        if(reliefHomeGuard!=null && reliefHomeGuard.Contains(s))return false;
        if(batteryScreen!=null && batteryScreen.Contains(s))return false;
        if(breachParty!=null && breachParty.Contains(s))return false;
        if(GateApproachReserved(u) || FrontierSupportReserved(u) || ClearancePartyReserved(u))return false;
        return true;
    }

    private void SyncCrewedShieldOperators(int tick,List<Soldier> ours,List<Soldier> shields)
    {
        var shieldBySerial=shields.ToDictionary(s=>s.Serial);
        var liveEngs=ours.Where(u=>u.Owner==seat && u.Type==Engineer).ToDictionary(u=>u.Serial);
        foreach(uint serial in shieldOperators.Keys.Where(id=>!shieldBySerial.ContainsKey(id) || !liveEngs.ContainsKey(shieldOperators[id])).ToArray())
            shieldOperators.Remove(serial);
        foreach(var shield in shields) {
            if(observedShields.Add(shield.Serial)) {
                Log(tick,"Portable shield constructed at "+shield.X+","+shield.Y+".");
                if(pendingShieldBuilder!=0 && liveEngs.ContainsKey(pendingShieldBuilder)) {
                    shieldOperators[shield.Serial]=pendingShieldBuilder;
                    pendingShieldBuilder=0;
                }
            }
            if(!shieldOperators.ContainsKey(shield.Serial)) {
                var adjacentEng=liveEngs.Values.Where(e=>e.Distance(shield.X,shield.Y)<=1 &&
                    !shieldOperators.Values.Contains(e.Serial) && !assignedTowerCrew.ContainsKey(e.Serial) &&
                    !assignedSiegeCrew.ContainsKey(e.Serial) && !FrontierMoatReserved(e))
                    .OrderBy(e=>e.Distance(shield.X,shield.Y)).ThenBy(e=>e.Serial).FirstOrDefault();
                if(adjacentEng!=null) shieldOperators[shield.Serial]=adjacentEng.Serial;
            }
            int[] start;
            if(shieldMoveStart.TryGetValue(shield.Serial,out start) && shield.Distance(start[0],start[1])>=3 && movingShields.Add(shield.Serial))
                Log(tick,"Portable shield confirmed advancing with the siege at "+shield.X+","+shield.Y+".");
            uint driver;
            if(shieldOperators.TryGetValue(shield.Serial,out driver)) crewBusyUntil[driver]=tick+3000;
        }
        if(pendingShieldBuilder!=0 && (tick-pendingShieldTick>1800 || !liveEngs.ContainsKey(pendingShieldBuilder)))
            pendingShieldBuilder=0;
    }

    private void ClearPatrolRiderMove(uint riderSerial)
    {
        if(riderMoves==null)return;
        for(int i=riderMoves.Count-1;i>=0;i--) {
            var move=riderMoves[i];
            if(move.Starts!=null && move.Starts.Remove(riderSerial)) {
                if(move.Bests!=null) move.Bests.Remove(riderSerial);
                if(move.Starts.Count==0) riderMoves.RemoveAt(i);
            }
        }
    }

    // Maintain strict 1:1 bijection patrolShieldByRider <-> patrolRiderByShield (Owner Decision 4A: 4 pairs, cap 6).
    private void ReconcileTierAPatrolPairs(int tick,List<Soldier> ours,List<Soldier> fullOurs,List<Soldier> shields,int targetPairs,int anchorX,int anchorY)
    {
        var byRider=PatrolShieldByRider;
        var byShield=PatrolRiderByShield;
        var pairs=PatrolPairs;
        var breakouts=PatrolBreakoutRiders;
        // Preserve already-paired riders from fullOurs while RiderManeuverReserved is active during MeleeBreakout.
        var liveHorses=(fullOurs ?? ours).Where(IsPatrolRiderEligible).ToDictionary(u=>u.Serial);
        var crewedShields=shields.Where(s=>shieldOperators.ContainsKey(s.Serial)).ToDictionary(s=>s.Serial);

        // 1. Prune dead, uncrewed, or reassigned members while preserving strict bijection.
        foreach(var kv in byRider.ToArray()) {
            uint r=kv.Key, s=kv.Value;
            uint back;
            if(!liveHorses.ContainsKey(r) || !crewedShields.ContainsKey(s) || !byShield.TryGetValue(s,out back) || back!=r) {
                byRider.Remove(r);
                if(byShield.TryGetValue(s,out back) && back==r) byShield.Remove(s);
                pairs.Remove(r);
                breakouts.Remove(r);
                if(resourcePatrol!=null) resourcePatrol.Remove(r);
            }
        }
        foreach(var kv in byShield.ToArray()) {
            uint s=kv.Key, r=kv.Value;
            uint fwd;
            if(!byRider.TryGetValue(r,out fwd) || fwd!=s) byShield.Remove(s);
        }
        foreach(uint r in pairs.Keys.Where(id=>!byRider.ContainsKey(id)).ToArray()) pairs.Remove(r);
        breakouts.RemoveWhere(id=>!byRider.ContainsKey(id));

        // 2. Trim if target cap dropped.
        int cappedTarget=Math.Max(0,Math.Min(TierAPatrolPolicy.MaxPairs,targetPairs));
        while(byRider.Count>cappedTarget) {
            uint dropR=byRider.Keys.Max();
            uint dropS=byRider[dropR];
            byRider.Remove(dropR);
            byShield.Remove(dropS);
            pairs.Remove(dropR);
            breakouts.Remove(dropR);
            if(resourcePatrol!=null) resourcePatrol.Remove(dropR);
        }

        // 3. Pair unpaired eligible ARAB_HORSEMAN with unpaired crewed PORTABLE_SHIELD 1:1.
        // Require !RiderManeuverReserved for newly paired riders so retreating non-patrol cavalry are never hijacked.
        var freeRiders=ours.Where(u=>IsPatrolRiderEligible(u) && !byRider.ContainsKey(u.Serial) && !RiderManeuverReserved(u))
            .OrderBy(u=>u.Serial).ToList();
        var freeShields=crewedShields.Values.Where(s=>!byShield.ContainsKey(s.Serial) &&
            (!frontierMarching || !movingShields.Contains(s.Serial))).OrderBy(s=>s.Serial).ToList();
        while(byRider.Count<cappedTarget && freeRiders.Count>0 && freeShields.Count>0) {
            Soldier bestR=null, bestS=null;
            int bestDist=int.MaxValue;
            for(int ri=0;ri<freeRiders.Count;ri++) {
                var r=freeRiders[ri];
                for(int si=0;si<freeShields.Count;si++) {
                    var s=freeShields[si];
                    int d=r.Distance(s.X,s.Y);
                    if(bestR==null || d<bestDist || (d==bestDist && (r.Serial<bestR.Serial || (r.Serial==bestR.Serial && s.Serial<bestS.Serial)))) {
                        bestDist=d; bestR=r; bestS=s;
                    }
                }
            }
            if(bestR==null || bestS==null)break;
            byRider[bestR.Serial]=bestS.Serial;
            byShield[bestS.Serial]=bestR.Serial;
            pairs[bestR.Serial]=new PatrolPairContext {
                RiderSerial=bestR.Serial,
                ShieldSerial=bestS.Serial,
                State=PatrolPairState.Assemble,
                StateEnteredTick=tick,
                AnchorX=anchorX,
                AnchorY=anchorY
            };
            freeRiders.Remove(bestR);
            freeShields.Remove(bestS);
            Log(tick,"Tier A 1:1 patrol paired horse archer "+bestR.Serial+" with portable shield "+bestS.Serial+" ("+byRider.Count+"/"+cappedTarget+" pairs).");
        }

        // 4. Keep anchor and resourcePatrol reservation synchronized.
        foreach(var kv in byRider) {
            if(resourcePatrol!=null) resourcePatrol.Add(kv.Key);
            PatrolPairContext ctx;
            if(!pairs.TryGetValue(kv.Key,out ctx)) {
                ctx=new PatrolPairContext {
                    RiderSerial=kv.Key, ShieldSerial=kv.Value,
                    State=PatrolPairState.Assemble, StateEnteredTick=tick
                };
                pairs[kv.Key]=ctx;
            }
            ctx.ShieldSerial=kv.Value;
            ctx.AnchorX=anchorX;
            ctx.AnchorY=anchorY;
        }
    }

    private static bool PatrolRangedFoe(Soldier u)
    {
        return Ranged(u.Type) || u.Type==BedouinSkirmisher || u.Type==BedouinAmbusher;
    }

    private void EvaluatePatrolPairPerception(Soldier rider,Soldier shield,List<Soldier> foes,
        out Soldier nearestMelee,out int meleeDist,out Soldier nearestRanged,out int rangedDist,
        out Soldier nearestAny,out int anyDist)
    {
        nearestMelee=null; nearestRanged=null; nearestAny=null;
        meleeDist=999; rangedDist=999; anyDist=999;
        if(foes==null || foes.Count==0)return;
        for(int i=0;i<foes.Count;i++) {
            var f=foes[i];
            if(f==null || !Opposes(f.Owner))continue;
            if(!FieldSoldier(f) && !Siege(f.Type) && f.Type!=LordChimp)continue;
            int d=Math.Min(f.Distance(rider.X,rider.Y),f.Distance(shield.X,shield.Y));
            if(d<anyDist || (d==anyDist && nearestAny!=null && f.Serial<nearestAny.Serial)) {
                anyDist=d; nearestAny=f;
            }
            if(RiderMelee(f)) {
                if(d<meleeDist || (d==meleeDist && nearestMelee!=null && f.Serial<nearestMelee.Serial)) {
                    meleeDist=d; nearestMelee=f;
                }
            } else if(PatrolRangedFoe(f)) {
                if(d<rangedDist || (d==rangedDist && nearestRanged!=null && f.Serial<nearestRanged.Serial)) {
                    rangedDist=d; nearestRanged=f;
                }
            }
        }
    }

    private void UpdateAllPatrolPairStates(int tick,Dictionary<uint,Soldier> unitBySerial,List<Soldier> foes)
    {
        var pairs=PatrolPairs;
        var breakouts=PatrolBreakoutRiders;
        breakouts.Clear();
        foreach(var ctx in pairs.Values.OrderBy(p=>p.RiderSerial)) {
            Soldier rider,shield;
            if(!unitBySerial.TryGetValue(ctx.RiderSerial,out rider) || !unitBySerial.TryGetValue(ctx.ShieldSerial,out shield))
                continue;
            Soldier nearestMelee,nearestRanged,nearestAny;
            int meleeDist,rangedDist,anyDist;
            EvaluatePatrolPairPerception(rider,shield,foes,out nearestMelee,out meleeDist,out nearestRanged,out rangedDist,out nearestAny,out anyDist);
            int pairDist=rider.Distance(shield.X,shield.Y);
            var next=TierAPatrolPolicy.NextState(ctx.State,pairDist,meleeDist,rangedDist,anyDist);
            if(next!=ctx.State) {
                var prev=ctx.State;
                Log(tick,"Tier A pair (rider "+ctx.RiderSerial+", shield "+ctx.ShieldSerial+") transition "+prev+" -> "+next+
                    " (pairDist="+pairDist+", meleeDist="+meleeDist+", rangedDist="+rangedDist+").");
                if(prev==PatrolPairState.MeleeBreakout) ClearPatrolRiderMove(ctx.RiderSerial);
                if(next==PatrolPairState.AnchorSkirmish) {
                    ctx.SkirmishAnchorX=shield.X;
                    ctx.SkirmishAnchorY=shield.Y;
                }
                ctx.State=next;
                ctx.StateEnteredTick=tick;
            }
            if(ctx.State==PatrolPairState.MeleeBreakout) breakouts.Add(ctx.RiderSerial);
        }
    }

    // Lightweight sensor/state pass called at Maneuver entry so emergency Riders() sees MeleeBreakout on tick 0.
    private void RefreshTierAPatrolBreakouts(int tick,List<Soldier> ours,List<Soldier> foes)
    {
        if(patrolPairs==null || patrolPairs.Count==0 || ours==null)return;
        var unitBySerial=new Dictionary<uint,Soldier>(ours.Count);
        for(int i=0;i<ours.Count;i++) {
            var u=ours[i];
            if(u!=null && u.Owner==seat) unitBySerial[u.Serial]=u;
        }
        UpdateAllPatrolPairStates(tick,unitBySerial,foes);
    }

    private bool FindRearShieldBuildTile(Soldier builder,List<Soldier> foes,out int buildX,out int buildY)
    {
        buildX=0; buildY=0;
        if(builder==null)return false;
        Func<int,int,bool> ok=(x,y)=>
            ShieldGroundWalkable(x,y) &&
            (foes==null || !foes.Any(u=>Opposes(u.Owner) && (FieldSoldier(u) || Siege(u.Type)) &&
                u.Distance(x,y)<TierAPatrolPolicy.AssembleMinEnemyDist));
        for(int r=2;r<=5;r++) {
            for(int dx=-r;dx<=r;dx++) {
                for(int dy=-r;dy<=r;dy++) {
                    if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=r)continue;
                    int tx=builder.X+dx, ty=builder.Y+dy;
                    if(ok(tx,ty)) { buildX=tx; buildY=ty; return true; }
                }
            }
        }
        return false;
    }

    private bool RunTierAResourcePatrol(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,
        E.PlayStateReturnData* hud,List<Soldier> shields,List<Soldier> freeEngineers,int engineerReserve,List<Soldier> allOurs=null)
    {
        TierAPatrolRidersNeeded=0;
        TierAPatrolEngineersNeeded=0;
        lastTierAPatrolSurvey=tick;
        if(frontierName==null || peaceActive || home==null || sites==null)return false;

        var fullOurs=allOurs ?? ours;
        var read=ShieldTerrainRead();
        // Graduate & release Tier A patrol back to main army once Tier B fortified outpost is standing & manned!
        // Use unstripped fullOurs so tower-roof shooters removed by Strategy.cs:136 are counted accurately.
        if(IsTierBOutpostStandingAndManned(sites,fullOurs,read)) {
            ReleaseTierAPatrol(tick,"Tier B fortified resource outpost standing and manned");
            return false;
        }

        var own=sites.Where(b=>b.Owner==seat).ToList();
        var clusters=FindExposedRemoteResourceClusters(own,sites,read);
        if(clusters.Count==0) {
            if(tierAPatrolActive || (patrolShieldByRider!=null && patrolShieldByRider.Count>0))
                ReleaseTierAPatrol(tick,"no exposed remote resources outside Rings 1-3");
            return false;
        }

        var primaryCluster=clusters[0];
        int anchorX=(primaryCluster.Min(b=>b.X)+primaryCluster.Max(b=>b.X))/2;
        int anchorY=(primaryCluster.Min(b=>b.Y)+primaryCluster.Max(b=>b.Y))/2;
        int remoteThreats=foes==null ? 0 : foes.Count(u=>Opposes(u.Owner) && (FieldSoldier(u) || Siege(u.Type)) &&
            u.Distance(anchorX,anchorY)<=45);

        // Determine if Tier B outpost is unaffordable/unbuilt/ConstrainedFallback -> Tier A activates!
        bool ring1Sealed=IsRing1SealedForOutpost(sites,read);
        bool ring2Sealed=IsRing2SealedForOutpost(sites,read);
        int effectiveThreat=Math.Max(threatCount,frontierThreat);
        int estimatedOutpostBill=resourceOutpostLastBill>0 ? resourceOutpostLastBill : 158;
        bool tierBAffordable=hud!=null && TeamEnclosure.CanAffordTierBOutpost(
            ring1Sealed,hud->gold,hud->total_food,hud->resources[GoodStone],estimatedOutpostBill,
            !IsRemoteClusterContestedByClearance(tick,primaryCluster,anchorX,anchorY,foes,false),
            ring2Sealed,effectiveThreat);
        bool needTierA=resourceOutpostFallback || resourcePerimeter==null && !tierBAffordable ||
            resourcePerimeter!=null; // Keep Tier A covering until Tier B finishes building & manning

        if(!needTierA) {
            // Tier B is affordable and ready to survey on this build cycle; keep existing pairs alive until manned.
            if(patrolShieldByRider==null || patrolShieldByRider.Count==0) {
                tierAPatrolActive=false;
                return false;
            }
        }

        tierAPatrolActive=true;
        tierAPatrolAnchorX=anchorX;
        tierAPatrolAnchorY=anchorY;
        tierAPatrolTargetPairs=TierAPatrolPolicy.TargetPairCount(primaryCluster.Count,remoteThreats,resourceOutpostFallback,hud!=null ? hud->gold : 0);

        ReconcileTierAPatrolPairs(tick,ours,fullOurs,shields,tierAPatrolTargetPairs,anchorX,anchorY);

        bool hasMerc=Count(counts,MercenaryPost)>0 || own.Any(b=>b.Type==MercenaryPost);
        bool hasEngGuild=Count(counts,EngineersGuild)>0 || own.Any(b=>b.Type==EngineersGuild);
        bool canFund=hud!=null && TierAPatrolPolicy.CanFundTierAPatrol(hasMerc,hasEngGuild,hud->gold,hud->total_food);
        if(canFund && !IsTierBOutpostStandingAndManned(sites,fullOurs,read)) {
            int paired=PatrolShieldByRider.Count;
            int freeRiders=ours.Count(u=>IsPatrolRiderEligible(u) && !PatrolShieldByRider.ContainsKey(u.Serial) && !RiderManeuverReserved(u));
            int availableShields=shields.Count(s=>!PatrolRiderByShield.ContainsKey(s.Serial) && (!frontierMarching || !movingShields.Contains(s.Serial)))
                + (pendingShieldBuilder!=0 ? 1 : 0);
            int uncrewedShields=shields.Count(s=>!shieldOperators.ContainsKey(s.Serial));
            TierAPatrolRidersNeeded=Math.Max(0,tierAPatrolTargetPairs-(paired+freeRiders));
            int shieldsToBuild=Math.Max(0,tierAPatrolTargetPairs-(paired+availableShields));
            int needEng=shieldsToBuild+uncrewedShields;
            TierAPatrolEngineersNeeded=needEng==0 ? 0 : Math.Max(0,engineerReserve+needEng-freeEngineers.Count);
        }

        var unitBySerial=new Dictionary<uint,Soldier>(fullOurs.Count);
        for(int i=0;i<fullOurs.Count;i++) unitBySerial[fullOurs[i].Serial]=fullOurs[i];
        UpdateAllPatrolPairStates(tick,unitBySerial,foes);

        if(orderPhase!=0 || drawing!=null || siegeCrew!=null)return false;

        // 1. Crew any uncrewed portable shield so it can join a 1:1 pair.
        foreach(var shield in shields) {
            if(shieldOperators.ContainsKey(shield.Serial))continue;
            if(freeEngineers.Count<=engineerReserve)break;
            var engineer=freeEngineers.OrderBy(u=>u.Distance(shield.X,shield.Y)).ThenBy(u=>u.Serial).First();
            shieldOperators[shield.Serial]=engineer.Serial;
            crewBusyUntil[engineer.Serial]=tick+3000;
            Order(tick,"Crew portable shield",new[]{engineer},shield.X,shield.Y,new[]{shield.Id});
            return true;
        }

        // 2. Build missing portable shields at rear safe ground (>= 24 from foes) when Tier A funded.
        int existingPatrolOrFreeShields=PatrolShieldByRider.Count+
            shields.Count(s=>!PatrolRiderByShield.ContainsKey(s.Serial) && (!frontierMarching || !movingShields.Contains(s.Serial)));
        if(canFund && pendingShieldBuilder==0 && existingPatrolOrFreeShields<tierAPatrolTargetPairs &&
            freeEngineers.Count>engineerReserve && tick>=nextShieldBuild) {
            var builder=freeEngineers.OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).First();
            int buildX,buildY;
            if(FindRearShieldBuildTile(builder,foes,out buildX,out buildY)) {
                pendingShieldBuilder=builder.Serial;
                pendingShieldTick=tick;
                crewBusyUntil[builder.Serial]=tick+3000;
                siegeCrew=new[]{builder.Id};
                siegeX=buildX;
                siegeY=buildY;
                placementTick=tick;
                siegeBuild=Enums.GameActionCommand.EngBuild_Shield;
                AdvanceSiegePlacement(tick,hud);
                nextShieldBuild=tick+300;
                Log(tick,"Tier A patrol: constructing portable shield at rear tile "+buildX+","+buildY+" ("+(existingPatrolOrFreeShields+1)+"/"+tierAPatrolTargetPairs+").");
                return true;
            }
        }

        // 3. Execute 4-state speed-paced FSM across all bijective pairs (MeleeBreakout > AnchorSkirmish > Assemble > PacedTransit).
        var orderedPairs=PatrolPairs.Values
            .OrderBy(p=>p.State==PatrolPairState.MeleeBreakout ? 0 : p.State==PatrolPairState.AnchorSkirmish ? 1 : p.State==PatrolPairState.Assemble ? 2 : 3)
            .ThenBy(p=>p.RiderSerial).ToList();

        foreach(var ctx in orderedPairs) {
            Soldier rider,shield;
            if(!unitBySerial.TryGetValue(ctx.RiderSerial,out rider) || !unitBySerial.TryGetValue(ctx.ShieldSerial,out shield))
                continue;
            Soldier nearestMelee,nearestRanged,nearestAny;
            int meleeDist,rangedDist,anyDist;
            EvaluatePatrolPairPerception(rider,shield,foes,out nearestMelee,out meleeDist,out nearestRanged,out rangedDist,out nearestAny,out anyDist);
            int pairDist=rider.Distance(shield.X,shield.Y);

            if(ctx.State==PatrolPairState.MeleeBreakout) {
                if(nearestMelee!=null && tick>=ctx.NextShieldOrderTick) {
                    int px,py;
                    if(TierAPatrolPolicy.ComputeBreakoutShieldPull(shield.X,shield.Y,nearestMelee.X,nearestMelee.Y,home.X,home.Y,ShieldGroundWalkable,out px,out py)) {
                        Order(tick,"Patrol shield breakout pull",new[]{shield},px,py,new int[0]);
                        ctx.NextShieldOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                        return true;
                    }
                }
                // Rider kites via Riders()!
                if(!RiderManeuverReserved(rider) && Riders(tick,new List<Soldier>{rider},foes,fullOurs,true))
                    return true;
                continue;
            }

            if(ctx.State==PatrolPairState.AnchorSkirmish && nearestRanged!=null) {
                var siblingShields=new List<int[]>();
                foreach(var other in orderedPairs) {
                    if(other.ShieldSerial==ctx.ShieldSerial)continue;
                    Soldier os;
                    if(unitBySerial.TryGetValue(other.ShieldSerial,out os))
                        siblingShields.Add(new[]{os.X,os.Y});
                }
                Func<int,int,bool> safeFromMelee=(x,y)=>foes==null ||
                    !foes.Any(u=>Opposes(u.Owner) && RiderMelee(u) && u.Distance(x,y)<TierAPatrolPolicy.MeleeBreakoutEnterDist);
                int baseX=ctx.SkirmishAnchorX>0 ? ctx.SkirmishAnchorX : shield.X;
                int baseY=ctx.SkirmishAnchorY>0 ? ctx.SkirmishAnchorY : shield.Y;
                int tx,ty;
                bool hasSlot=TierAPatrolPolicy.ComputeSkirmishShieldSlot(baseX,baseY,nearestRanged.X,nearestRanged.Y,
                    siblingShields,ShieldGroundWalkable,safeFromMelee,out tx,out ty);
                bool spacingViolated=siblingShields.Any(o=>TierAPatrolPolicy.Chebyshev(shield.X,shield.Y,o[0],o[1])<TierAPatrolPolicy.SkirmishShieldMinSpacing);
                if(hasSlot && (shield.Distance(tx,ty)>=2 || spacingViolated && shield.Distance(tx,ty)>=1) && tick>=ctx.NextShieldOrderTick) {
                    Order(tick,"Patrol shield anchor",new[]{shield},tx,ty,new int[0]);
                    ctx.NextShieldOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                    return true;
                }
                int rx,ry;
                if(TierAPatrolPolicy.ComputeLeewardRiderSlot(shield.X,shield.Y,nearestRanged.X,nearestRanged.Y,home.X,home.Y,ShieldGroundWalkable,out rx,out ry)) {
                    bool exposedInFront=rider.Distance(nearestRanged.X,nearestRanged.Y)<shield.Distance(nearestRanged.X,nearestRanged.Y);
                    if((pairDist>TierAPatrolPolicy.SkirmishRiderMaxLag || exposedInFront || rider.Distance(rx,ry)>1) && tick>=ctx.NextRiderOrderTick) {
                        Order(tick,"Patrol rider shield cover",new[]{rider},rx,ry,new int[0]);
                        ctx.NextRiderOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                        return true;
                    }
                }
                continue;
            }

            if(ctx.State==PatrolPairState.Assemble) {
                int ax,ay;
                bool hasFoe=nearestAny!=null;
                if(TierAPatrolPolicy.ComputeRearAssemblyPoint(shield.X,shield.Y,home.X,home.Y,
                    hasFoe ? nearestAny.X : 0, hasFoe ? nearestAny.Y : 0, hasFoe, ShieldGroundWalkable, out ax, out ay)) {
                    if(shield.Distance(ax,ay)>2 && tick>=ctx.NextShieldOrderTick) {
                        Order(tick,"Patrol shield assemble",new[]{shield},ax,ay,new int[0]);
                        ctx.NextShieldOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                        return true;
                    }
                    int rx,ry;
                    int refX=hasFoe ? nearestAny.X : ctx.AnchorX;
                    int refY=hasFoe ? nearestAny.Y : ctx.AnchorY;
                    if(TierAPatrolPolicy.ComputeLeewardRiderSlot(ax,ay,refX,refY,home.X,home.Y,ShieldGroundWalkable,out rx,out ry) &&
                        pairDist>TierAPatrolPolicy.AssembleJoinDist && tick>=ctx.NextRiderOrderTick) {
                        Order(tick,"Patrol rider assemble",new[]{rider},rx,ry,new int[0]);
                        ctx.NextRiderOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                        return true;
                    }
                }
                continue;
            }

            // PacedTransit:
            //   - Rider pauses 1-2 tiles leeward of shield if dist > 4 every 240t.
            //   - Shield advances in 10-tile hops toward the remote resource anchor.
            if(TierAPatrolPolicy.ShouldPauseRiderInTransit(pairDist) && tick>=ctx.NextRiderOrderTick) {
                int rx,ry;
                if(TierAPatrolPolicy.ComputeLeewardRiderSlot(shield.X,shield.Y,ctx.AnchorX,ctx.AnchorY,home.X,home.Y,ShieldGroundWalkable,out rx,out ry)) {
                    Order(tick,"Patrol rider pace hold",new[]{rider},rx,ry,new int[0]);
                    ctx.NextRiderOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                    return true;
                }
            }
            if(shield.Distance(ctx.AnchorX,ctx.AnchorY)>3 && tick>=ctx.NextShieldOrderTick) {
                int hopX,hopY;
                TierAPatrolPolicy.ComputeShieldTransitHop(shield.X,shield.Y,ctx.AnchorX,ctx.AnchorY,out hopX,out hopY);
                if(!ShieldGroundWalkable(hopX,hopY)) {
                    var forts=sites.Where(b=>Opposes(b.Owner) && (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type))).ToList();
                    var route=FindGateRoute(shield.X,shield.Y,ctx.AnchorX,ctx.AnchorY,forts,foes,sites);
                    if(route!=null && route.Count>0) {
                        TierAPatrolPolicy.ComputeShieldTransitHop(shield.X,shield.Y,route[0][0],route[0][1],out hopX,out hopY);
                    }
                }
                if(ShieldGroundWalkable(hopX,hopY) && shield.Distance(hopX,hopY)>=1) {
                    Order(tick,"Patrol shield transit",new[]{shield},hopX,hopY,new int[0]);
                    ctx.NextShieldOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                    return true;
                }
            }
            if(tick>=ctx.NextRiderOrderTick) {
                int rx,ry;
                if(TierAPatrolPolicy.ComputeLeewardRiderSlot(shield.X,shield.Y,ctx.AnchorX,ctx.AnchorY,home.X,home.Y,ShieldGroundWalkable,out rx,out ry) &&
                    rider.Distance(rx,ry)>2) {
                    Order(tick,"Patrol rider transit pace",new[]{rider},rx,ry,new int[0]);
                    ctx.NextRiderOrderTick=tick+TierAPatrolPolicy.RiderPaceCadenceTicks;
                    return true;
                }
            }
        }
        return false;
    }

    private bool RunFrontierShields(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud,List<Soldier> allOurs=null)
    {
        FrontierShieldCrewNeeded=0;
        lastShieldCrewSurvey=tick;
        if(frontierName==null || peaceActive || home==null)return false;
        var fullOurs=allOurs ?? ours;
        var shields=fullOurs.Where(u=>u.Owner==seat && u.Type==PortableShield).OrderBy(u=>u.Serial).ToList();
        SyncCrewedShieldOperators(tick,fullOurs,shields);
        var pieces=ours.Where(u=>u.Type==FieldCatapult || u.Type==FieldTrebuchet).ToList();
        var free=FreeShieldEngineers(tick,ours);
        int reserve=pieces.Sum(p=>p.Type==FieldTrebuchet?3:2)+Math.Max(0,ours.Count(u=>IsDefensiveTowerMount(u.Type))*2-assignedTowerCrew.Count);

        // Phase 5 Tier A 1:1 Horse+Shield remote resource patrol runs independently of offensive siege state.
        if(RunTierAResourcePatrol(tick,ours,foes,sites,hud,shields,free,reserve,fullOurs))return true;

        if(enemy==null)return false;
        var siegeShields=shields.Where(s=>!IsTierAPatrolShield(s.Serial)).ToList();
        var field=ours.Where(u=>FieldSoldier(u) && !frontierHomeGuard.Contains(u.Serial) &&
            !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierMoatReserved(u) &&
            !IsTierAPatrolRider(u.Serial)).ToList();
        bool activeSiege=pieces.Any(u=>u.Distance(home.X,home.Y)>25) || frontierMarching;
        bool arrowThreat=foes.Any(u=>(Ranged(u.Type)||u.Type==BedouinSkirmisher) && u.Distance(enemy.X,enemy.Y)<90) ||
            sites.Any(b=>Opposes(b.Owner) && TeamEnclosure.Tower(b.Type));
        if(frontierThreat>=5 || !activeSiege || !arrowThreat || field.Count<12)return false;
        int desired=Math.Max(1,(field.Count+23)/24);
        int uncrewed=siegeShields.Count(s=>!shieldOperators.ContainsKey(s.Serial));
        int missing=Math.Max(0,desired-siegeShields.Count-(pendingShieldBuilder==0?0:1))+uncrewed;
        FrontierShieldCrewNeeded=missing==0?0:Math.Max(0,reserve+missing-free.Count);
        if(orderPhase!=0 || drawing!=null || siegeCrew!=null)return false;
        foreach(var shield in siegeShields) {
            uint driver;
            if(!shieldOperators.TryGetValue(shield.Serial,out driver)) {
                if(free.Count<=reserve)continue;
                var engineer=free.OrderBy(u=>u.Distance(shield.X,shield.Y)).First();
                shieldOperators[shield.Serial]=engineer.Serial;crewBusyUntil[engineer.Serial]=tick+3000;
                Order(tick,"Crew portable shield",new[]{engineer},shield.X,shield.Y,new[]{shield.Id});return true;
            }
            int next;
            if(shieldNextOrder.TryGetValue(shield.Serial,out next) && tick<next)continue;
            var anchor=pieces.Where(u=>u.Distance(home.X,home.Y)>25).OrderBy(u=>u.Distance(enemy.X,enemy.Y)).FirstOrDefault() ??
                field.OrderBy(u=>u.Distance(enemy.X,enemy.Y)).ElementAt(Math.Min(field.Count-1,field.Count/5));
            int dx=enemy.X-anchor.X,dy=enemy.Y-anchor.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
            int x=anchor.X+dx*4/span,y=anchor.Y+dy*4/span;
            var ground=ShieldTerrainRead()(x,y);
            if(!GameWorld.ContainsCoordinate(x,y) || ground.path_connection_layer<=0 || ground.structure_layer!=0 ||
                StandingWall(ground) || (ground.logic_layer&MoatFlag)!=0 || foes.Any(u=>FieldSoldier(u) && !Ranged(u.Type) && u.Distance(x,y)<14))continue;
            if(shield.Distance(x,y)<=4)continue;
            if(shield.Distance(x,y)>14) {
                var forts=sites.Where(b=>Opposes(b.Owner) && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type))).ToList();
                var route=FindGateRoute(shield.X,shield.Y,x,y,forts,foes,sites);
                if(route==null) {shieldNextOrder[shield.Serial]=tick+2400;continue;}
                x=route[0][0];y=route[0][1];
            }
            if(!shieldMoveStart.ContainsKey(shield.Serial))shieldMoveStart[shield.Serial]=new[]{shield.X,shield.Y};
            Order(tick,"Advance portable shield screen",new[]{shield},x,y,new int[0]);
            shieldNextOrder[shield.Serial]=tick+900;return true;
        }
        if(pendingShieldBuilder!=0 || siegeShields.Count>=desired || free.Count<=reserve || tick<nextShieldBuild ||
            hud->gold<450 || hud->total_food<40)return false;
        var builder=free.OrderBy(u=>u.Distance(batteryX,batteryY)).First();
        int buildX=builder.X+2,buildY=builder.Y+2;
        var tile=ShieldTerrainRead()(buildX,buildY);
        if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || StandingWall(tile) ||
            (tile.logic_layer&MoatFlag)!=0 || foes.Any(u=>FieldSoldier(u) && u.Distance(buildX,buildY)<24))return false;
        pendingShieldBuilder=builder.Serial;pendingShieldTick=tick;crewBusyUntil[builder.Serial]=tick+3000;
        siegeCrew=new[]{builder.Id};siegeX=buildX;siegeY=buildY;placementTick=tick;
        siegeBuild=Enums.GameActionCommand.EngBuild_Shield;AdvanceSiegePlacement(tick,hud);nextShieldBuild=tick+1800;
        return true;
    }
}
