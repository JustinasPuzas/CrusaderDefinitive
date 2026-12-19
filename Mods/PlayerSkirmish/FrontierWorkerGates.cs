using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;

public sealed unsafe partial class Captain
{
    private sealed class WorkerExit
    {
        internal TeamEnclosure.Site Site;
        internal Building Gate;
        internal bool UnderAttack,ClearOfEnemies;
    }

    private sealed class ClosedWorkerGate
    {
        internal int X,Y,LastDanger;
        internal bool IsDivider;
    }

    private readonly Dictionary<int,ClosedWorkerGate> closedWorkerGates=new Dictionary<int,ClosedWorkerGate>();
    private Dictionary<int,ClosedWorkerGate> raisedDrawbridges;
    private Dictionary<int,ClosedWorkerGate> RaisedDrawbridges
    {
        get { return raisedDrawbridges ?? (raisedDrawbridges = new Dictionary<int,ClosedWorkerGate>()); }
    }

    private Building FindStandingDrawbridgeForSite(TeamEnclosure ring,TeamEnclosure.Site gateSite,List<Building> buildings)
    {
        if(ring==null || gateSite==null || buildings==null || gateSite.DividerSite)return null;
        int dbX,dbY,ox,oy;
        if(!TryGetRingGateDrawbridgeCursor(ring,gateSite,out dbX,out dbY,out ox,out oy))return null;
        return FindStandingDrawbridgeAt(dbX,dbY,buildings);
    }

    private bool DrawbridgeOccupiedByFriendly(Building bridge,List<Soldier> troops)
    {
        if(bridge==null || troops==null)return false;
        for(int i=0;i<troops.Count;i++) {
            var u=troops[i];
            if(u==null || Opposes(u.Owner))continue;
            if(u.X>=bridge.X-1 && u.X<=bridge.X+5 && u.Y>=bridge.Y-1 && u.Y<=bridge.Y+5)return true;
        }
        return false;
    }

    private void ManageFrontierGates(int tick,List<Soldier> troops,List<Building> buildings,Battlefield board)
    {
        if(frontierName==null || peaceActive || tick%100!=0)return;
        var attackers=troops.Where(u=>Opposes(u.Owner)).ToList();
        foreach(var id in closedWorkerGates.Keys.ToArray()) {
            var entry=closedWorkerGates[id];
            if(!buildings.Any(b=>b.Id==id && b.Owner==seat && TeamEnclosure.Gate(b.Type) && b.X==entry.X && b.Y==entry.Y))
                closedWorkerGates.Remove(id);
        }
        var raised=RaisedDrawbridges;
        foreach(var id in raised.Keys.ToArray()) {
            var entry=raised[id];
            if(!buildings.Any(b=>b.Id==id && b.Owner==seat && b.Type==Drawbridge && b.X==entry.X && b.Y==entry.Y))
                raised.Remove(id);
        }
        bool allyNeedsRelief=allyDefenses!=null && allyDefenses.Values.Any(a=>a.Helping);
        if(attackers.Count==0 && closedWorkerGates.Count==0 && raised.Count==0 && !allyNeedsRelief)return;
        // Each completed or developing ring has its own alternatives. A gate in
        // a distant mine district cannot replace the sole entrance of the keep.
        if(previousPerimeters!=null) {
            foreach(var ring in previousPerimeters) {
                if(ring==null)continue;
                ManageFrontierGateRing(tick,ring.Sites,buildings,attackers,board);
                ManageFrontierDrawbridges(tick,ring,buildings,troops,attackers,board);
            }
        }
        if(shared!=null) {
            ManageFrontierGateRing(tick,shared.Sites,buildings,attackers,board);
            ManageFrontierDrawbridges(tick,shared,buildings,troops,attackers,board);
        }
        var activeDividerRing=(shared!=null && shared.HasDivider) ? shared
            : (previousPerimeters!=null ? previousPerimeters.LastOrDefault(r=>r!=null && r.HasDivider) : null);
        if(activeDividerRing!=null)ManageAlliedDividerGates(tick,activeDividerRing,buildings,troops,attackers,board);
        if(resourcePerimeter!=null)ManageFrontierGateRing(tick,resourcePerimeter.Sites,buildings,attackers,board);
    }

    // Verified DE 2.8.2 (b1cba4cf): GameAction(1008, id, RAISE=10 | LOWER=11, 0) on Ring 2/3 DRAWBRIDGE=105.
    // Ring 1 crossings stay dry (no drawbridges); occupied raises are avoided safely.
    private void ManageFrontierDrawbridges(int tick,TeamEnclosure ring,List<Building> buildings,
        List<Soldier> troops,List<Soldier> attackers,Battlefield board)
    {
        if(frontierName==null || peaceActive || ring==null || ring.Sites==null || MoatRingTier(ring)<=1)return;
        var raised=RaisedDrawbridges;
        var exits=new List<WorkerExit>();
        foreach(var site in ring.Sites.Where(s=>IsStoneGateMapper(s.Mapper) && !s.DividerSite)) {
            var gate=FindStandingGateForSite(site,buildings);
            if(gate==null || exits.Any(e=>e.Gate.Id==gate.Id))continue;
            int close=0; bool siege=false, safe=true;
            foreach(var unit in attackers) {
                if(!Opposes(unit.Owner))continue;
                int d=unit.Distance(site.X,site.Y);
                if(d<=22)close++;
                if(d<=34 && Siege(unit.Type))siege=true;
                if(d<=(Siege(unit.Type)?42:29))safe=false;
            }
            exits.Add(new WorkerExit{Site=site,Gate=gate,UnderAttack=siege || close>=2,ClearOfEnemies=safe});
        }
        foreach(var exit in exits) {
            var bridge=FindStandingDrawbridgeForSite(ring,exit.Site,buildings);
            if(bridge==null || bridge.Owner!=seat)continue;
            bool gateClosed=closedWorkerGates.ContainsKey(exit.Gate.Id);
            ClosedWorkerGate entry;
            if(raised.TryGetValue(bridge.Id,out entry)) {
                if(!exit.ClearOfEnemies) entry.LastDanger=tick;
                else if(!gateClosed && tick-entry.LastDanger>=600) {
                    playerOrders.SetDrawbridgeRaised(bridge.Id,false);
                    raised.Remove(bridge.Id);
                    Log(tick,"Lowering Ring "+MoatRingTier(ring)+" drawbridge "+bridge.Id+" at "+bridge.X+","+bridge.Y+" after approach cleared.");
                }
                continue;
            }
            bool shouldRaise=gateClosed;
            if(!shouldRaise && exit.UnderAttack) {
                var spare=exits.FirstOrDefault(e=>e!=exit && e.ClearOfEnemies &&
                    !closedWorkerGates.ContainsKey(e.Gate.Id) && WorkerGatePassable(e,buildings));
                shouldRaise=spare!=null;
            }
            if(!shouldRaise)continue;
            if(DrawbridgeOccupiedByFriendly(bridge,troops) || (board!=null && board.GateOccupied(exit.Gate)))continue;
            playerOrders.SetDrawbridgeRaised(bridge.Id,true);
            raised[bridge.Id]=new ClosedWorkerGate{X=bridge.X,Y=bridge.Y,LastDanger=tick};
            Log(tick,"Raising Ring "+MoatRingTier(ring)+" drawbridge "+bridge.Id+" at "+bridge.X+","+bridge.Y+" against approaching enemy.");
        }
    }

    private Building FindStandingGateForSite(TeamEnclosure.Site site,List<Building> buildings)
    {
        if(site==null || buildings==null)return null;
        int siteHalf=GateFootprintHalf(site.Mapper);
        return buildings.FirstOrDefault(b=>(b.Owner==seat || alliedLords!=null && alliedLords.Contains(b.Owner)) &&
            TeamEnclosure.Gate(b.Type) &&
            (SupportDistance(b.X+GateStructureHalf(b.Type),b.Y+GateStructureHalf(b.Type),site.X,site.Y)<=1 ||
             SupportDistance(b.X,b.Y,site.X,site.Y)<=siteHalf+1));
    }

    private void ManageAlliedDividerGates(int tick,TeamEnclosure ring,List<Building> buildings,
        List<Soldier> troops,List<Soldier> attackers,Battlefield board)
    {
        if(frontierName==null || peaceActive || ring==null || ring.Sites==null || !ring.HasDivider)return;
        var dividerSites=ring.Sites.Where(s=>s.DividerSite && IsStoneGateMapper(s.Mapper)).ToList();
        if(dividerSites.Count==0)return;
        var allyKeeps=ring.Keeps==null ? new List<Building>() : ring.Keeps.Where(k=>k.Owner!=seat).ToList();
        bool allyNeedsRelief=allyKeeps.Any(k=>NeedsRelief(k.Owner));
        bool enemyInsideAllyHalf=false;
        bool ownBreachIncursion=false;
        if(attackers.Count>0 && home!=null) {
            bool ownBreached=HasObservedLayerBreach(buildings);
            for(int i=0;i<attackers.Count;i++) {
                var u=attackers[i];
                if(!ring.ContainsInterior(u.X,u.Y,0))continue;
                int distHome=u.Distance(home.X,home.Y);
                long homeDistSq=(long)(u.X-home.X)*(u.X-home.X)+(long)(u.Y-home.Y)*(u.Y-home.Y);
                bool nearAlly=allyKeeps.Any(k=>{
                    long allyDistSq=(long)(u.X-k.X)*(u.X-k.X)+(long)(u.Y-k.Y)*(u.Y-k.Y);
                    return allyDistSq<homeDistSq || u.Distance(k.X,k.Y)<=32;
                });
                if(nearAlly) enemyInsideAllyHalf=true;
                else if(ownBreached && distHome<=40) ownBreachIncursion=true;
            }
        }
        var standing=new List<Tuple<TeamEnclosure.Site,Building,bool,bool>>();
        bool anyGateAssaulted=false;
        foreach(var site in dividerSites) {
            var gate=FindStandingGateForSite(site,buildings);
            if(gate==null || standing.Any(s=>s.Item2.Id==gate.Id))continue;
            int close=0; bool siege=false, safe=true;
            foreach(var unit in attackers) {
                if(!Opposes(unit.Owner))continue;
                int d=unit.Distance(site.X,site.Y);
                if(d<=22)close++;
                if(d<=34 && Siege(unit.Type))siege=true;
                if(d<=(Siege(unit.Type)?42:28))safe=false;
            }
            bool assaulted=siege || close>=1;
            if(assaulted)anyGateAssaulted=true;
            standing.Add(Tuple.Create(site,gate,assaulted,safe));
        }
        bool breachThreat=allyNeedsRelief || enemyInsideAllyHalf || ownBreachIncursion || anyGateAssaulted;
        foreach(var entry in standing) {
            var site=entry.Item1;
            var gate=entry.Item2;
            bool clearOfEnemies=entry.Item4;
            if(gate.Owner!=seat)continue;
            ClosedWorkerGate closed;
            if(closedWorkerGates.TryGetValue(gate.Id,out closed)) {
                if(breachThreat || !clearOfEnemies) closed.LastDanger=tick;
                else if(tick-closed.LastDanger>=600) {
                    playerOrders.SetGateOpen(gate,true);
                    closedWorkerGates.Remove(gate.Id);
                    Log(tick,"Reopening wide friendly divider gate at "+site.X+","+site.Y+" after allied breach cleared.");
                }
                continue;
            }
            if(!breachThreat)continue;
            bool reliefCrossing=reliefParty!=null && reliefParty.Count>0 && troops!=null &&
                troops.Any(u=>reliefParty.Contains(u.Serial) && u.Distance(site.X,site.Y)<=6);
            if(reliefCrossing || (board!=null && board.GateOccupied(gate)))continue;
            playerOrders.SetGateOpen(gate,false);
            closedWorkerGates[gate.Id]=new ClosedWorkerGate{X=gate.X,Y=gate.Y,LastDanger=tick,IsDivider=true};
            Log(tick,"Closing wide friendly divider gate at "+site.X+","+site.Y+" to isolate allied breach.");
        }
    }

    private void ManageFrontierGateRing(int tick,IEnumerable<TeamEnclosure.Site> planned,List<Building> buildings,
        List<Soldier> attackers,Battlefield board)
    {
        if(frontierName==null || peaceActive)return;
        var exits=new List<WorkerExit>();
        foreach(var site in planned.Where(s=>IsStoneGateMapper(s.Mapper) && !s.DividerSite)) {
            var gate=FindStandingGateForSite(site,buildings);
            if(gate==null || exits.Any(e=>e.Gate.Id==gate.Id))continue;
            int close=0;bool siege=false,safe=true;
            foreach(var unit in attackers) {
                if(!Opposes(unit.Owner))continue;
                int d=unit.Distance(site.X,site.Y);
                if(d<=22)close++;
                if(d<=34 && Siege(unit.Type))siege=true;
                if(d<=(Siege(unit.Type)?42:29))safe=false;
            }
            exits.Add(new WorkerExit{Site=site,Gate=gate,UnderAttack=siege || close>=2,ClearOfEnemies=safe});
        }
        foreach(var exit in exits.Where(e=>e.Gate.Owner==seat)) {
            var gate=exit.Gate;
            ClosedWorkerGate closed;
            if(closedWorkerGates.TryGetValue(gate.Id,out closed)) {
                if(!exit.ClearOfEnemies)closed.LastDanger=tick;
                else if(tick-closed.LastDanger>=600) {
                    playerOrders.SetGateOpen(gate,true);
                    closedWorkerGates.Remove(gate.Id);
                    Log(tick,"Reopening worker gate at "+exit.Site.X+","+exit.Site.Y+" after the approach cleared.");
                }
                continue;
            }
            if(!exit.UnderAttack)continue;
            // Match a paid, clear alternate in this ring before closing the front.
            var spare=exits.FirstOrDefault(e=>e!=exit && e.ClearOfEnemies &&
                !closedWorkerGates.ContainsKey(e.Gate.Id) && WorkerGatePassable(e,buildings));
            if(spare==null || (board!=null && board.GateOccupied(gate)) || !WorkerGatePassable(exit,buildings))continue;
            playerOrders.SetGateOpen(gate,false);
            closedWorkerGates[gate.Id]=new ClosedWorkerGate{X=gate.X,Y=gate.Y,LastDanger=tick};
            Log(tick,"Closing besieged worker gate at "+exit.Site.X+","+exit.Site.Y+
                ". Workers can use the gate at "+spare.Site.X+","+spare.Site.Y+".");
        }
    }

    private bool WorkerGatePassable(WorkerExit exit,List<Building> buildings=null)
    {
        var read=gateTerrain ?? layerTerrain ?? Terrain;
        int dx=IsEastWestGateMapper(exit.Site.Mapper)?1:0,dy=1-dx;
        int half=GateStructureHalf(exit.Gate.Type);
        int x=exit.Gate.X+half,y=exit.Gate.Y+half;
        int forward=dx==1?0x04:0x10,back=dx==1?0x40:0x01;
        // Native gatehouses keep their positive path_connection_layer
        // even when locked. Both directional links disappear at each doorway.
        // A lowered friendly drawbridge (STRUCT=49) immediately outside the gate is passable;
        // a raised drawbridge (logic & 0x40000000 or tracked in raisedDrawbridges) is impassable.
        int span=half+4;
        for(int step=-span;step<=span;step++) {
            var t=read(x+dx*step,y+dy*step);
            bool loweredBridge=t.structure_layer!=0 && t.structure_layer!=exit.Gate.Id &&
                (t.logic_layer & TeamEnclosure.DrawbridgeRaisedLogicFlag)==0 &&
                buildings!=null && buildings.Any(b=>b.Id==t.structure_layer && b.Type==Drawbridge &&
                    (b.Owner==seat || alliedLords!=null && alliedLords.Contains(b.Owner)) &&
                    (raisedDrawbridges==null || !raisedDrawbridges.ContainsKey(b.Id)));
            if(t.path_connection_layer<=0 || (t.logic_layer&MoatFlag)!=0 ||
                t.structure_layer!=0 && t.structure_layer!=exit.Gate.Id && !loweredBridge ||
                t.structure_layer!=exit.Gate.Id && TeamEnclosure.Wall(t))return false;
            if((step==-(half+1) || step==half) && (t.path_linkage_layer&forward)==0 ||
                (step==-half || step==half+1) && (t.path_linkage_layer&back)==0)return false;
        }
        return true;
    }
}
