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
    }

    private readonly Dictionary<int,ClosedWorkerGate> closedWorkerGates=new Dictionary<int,ClosedWorkerGate>();

    private void ManageFrontierGates(int tick,List<Soldier> troops,List<Building> buildings,Battlefield board)
    {
        if(frontierName==null || peaceActive || tick%100!=0)return;
        var attackers=troops.Where(u=>Opposes(u.Owner)).ToList();
        foreach(var id in closedWorkerGates.Keys.ToArray()) {
            var entry=closedWorkerGates[id];
            if(!buildings.Any(b=>b.Id==id && b.Owner==seat && TeamEnclosure.Gate(b.Type) && b.X==entry.X && b.Y==entry.Y))
                closedWorkerGates.Remove(id);
        }
        if(attackers.Count==0 && closedWorkerGates.Count==0)return;
        // Each completed or developing ring has its own alternatives. A gate in
        // a distant mine district cannot replace the sole entrance of the keep.
        foreach(var ring in previousPerimeters)ManageFrontierGateRing(tick,ring.Sites,buildings,attackers,board);
        if(shared!=null)ManageFrontierGateRing(tick,shared.Sites,buildings,attackers,board);
        if(resourcePerimeter!=null)ManageFrontierGateRing(tick,resourcePerimeter.Sites,buildings,attackers,board);
    }

    private void ManageFrontierGateRing(int tick,IEnumerable<TeamEnclosure.Site> planned,List<Building> buildings,
        List<Soldier> attackers,Battlefield board)
    {
        if(frontierName==null || peaceActive)return;
        var exits=new List<WorkerExit>();
        foreach(var site in planned.Where(s=>IsStoneGateMapper(s.Mapper))) {
            var gate=buildings.FirstOrDefault(b=>(b.Owner==seat || alliedLords.Contains(b.Owner)) &&
                b.Type==InnerGate && b.X+2==site.X && b.Y+2==site.Y);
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
                !closedWorkerGates.ContainsKey(e.Gate.Id) && WorkerGatePassable(e));
            if(spare==null || board.GateOccupied(gate) || !WorkerGatePassable(exit))continue;
            playerOrders.SetGateOpen(gate,false);
            closedWorkerGates[gate.Id]=new ClosedWorkerGate{X=gate.X,Y=gate.Y,LastDanger=tick};
            Log(tick,"Closing besieged worker gate at "+exit.Site.X+","+exit.Site.Y+
                ". Workers can use the gate at "+spare.Site.X+","+spare.Site.Y+".");
        }
    }

    private bool WorkerGatePassable(WorkerExit exit)
    {
        int dx=exit.Site.Mapper==GateEastWestMapper?1:0,dy=1-dx;
        int x=exit.Gate.X+2,y=exit.Gate.Y+2;
        int forward=dx==1?0x04:0x10,back=dx==1?0x40:0x01;
        // Native small gatehouses keep their positive path_connection_layer
        // even when locked. Both directional links disappear at each doorway.
        for(int step=-6;step<=6;step++) {
            var t=Terrain(x+dx*step,y+dy*step);
            if(t.path_connection_layer<=0 || (t.logic_layer&MoatFlag)!=0 ||
                t.structure_layer!=0 && t.structure_layer!=exit.Gate.Id ||
                t.structure_layer!=exit.Gate.Id && TeamEnclosure.Wall(t))return false;
            if((step==-3 || step==2) && (t.path_linkage_layer&forward)==0 ||
                (step==-2 || step==3) && (t.path_linkage_layer&back)==0)return false;
        }
        return true;
    }
}
