using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private int orderPhase, orderX, orderY, lastOrder;
    private int[] orderUnits = new int[0];
    private int[] targetUnits = new int[0];
    private bool siegeSeen, siegeRepelled, counterOrdered, counterArrived;
    private int lastThreat, peakThreat, previousConfirmed;
    private string orderName;
    private int dispatched;
    private readonly HashSet<uint> expeditionMembers = new HashSet<uint>();
    private Dictionary<int, uint> orderSerials = new Dictionary<int,uint>();
    private Dictionary<uint, int> startDistances = new Dictionary<uint,int>();
    private int observations;

    private void Order(int tick, string name, IEnumerable<Soldier> troops, int x, int y, int[] targets)
    {
        var force = troops.ToList();
        orderUnits = force.Select(u => u.Id).OrderBy(id => id).ToArray();
        if (orderUnits.Length == 0) return;
        orderX = x; orderY = y; orderName = name; targetUnits = targets;
        orderPhase = 1;
        orderSerials = force.ToDictionary(u => u.Id, u => u.Serial);
        startDistances = force.ToDictionary(u => u.Serial, u => u.Distance(x,y));
        observations = 0;
        lastOrder = tick;
        Log(tick, name + ": ordering " + orderUnits.Length + " troops to " + x + "," + y);
    }
    private void AdvanceOrder(int tick, E.PlayStateReturnData* hud, int* selected)
    {
        // Same box-select / release and right-click transitions as the human UI.
        fixed (int* group = orderUnits) fixed (int* targets = targetUnits)
        {
            int phase = orderPhase++;
            if (phase == 1) {
                Command(Enums.GameActionCommand.CloseTroopsPanel,0,0);
                MouseX=MouseY=-1;
                E.DLL_TroopSelection(1, false, false, 0, null, false, false, 0,null,10,10,false,orderUnits.Length,group);
            } else if (phase == 2 || phase == 3) {
                E.DLL_TroopSelection(phase, false,false,orderUnits.Length,group,true,phase == 2,0,null,200,200,false,0,null);
                MouseX = orderX; MouseY = orderY;
            } else if (phase == 5 || phase == 6) {
                if (phase == 5) {
                    if(!openStart) Command(Enums.GameActionCommand.Troops_ChangeStance,-1,289);
                    previousConfirmed = 0;
                    for (int i=0; i<hud->numSelectedChimps; i++) {
                        uint serial;
                        if (!orderSerials.TryGetValue(selected[2*i],out serial)) continue;
                        previousConfirmed++;
                        if (orderName == "Counterattack") expeditionMembers.Add(serial);
                    }
                }
                E.DLL_TroopSelection(0,phase==5,phase==6,0,null,false,false,targetUnits.Length,targets,220,220,false,0,null);
            } else if (phase==4 || phase==7) {
                E.DLL_TroopSelection(0,false,false,0,null,false,false,targetUnits.Length,targets,220,220,false,0,null);
            } else if (phase == 8) {
                Log(tick, orderName + ": game selected " + previousConfirmed + " troops");
                if (orderName == "Counterattack" && previousConfirmed > 0) {
                    counterOrdered = true;
                    dispatched = previousConfirmed;
                }
                MouseX = MouseY = -1;
                orderPhase = 0;
            }
        }
    }
    private void Tactics(int tick, List<Soldier> troops, List<Building> buildings)
    {
        var ours = troops.Where(u => u.Owner == seat).ToList();
        if (startDistances.Count > 0 && tick-lastOrder >= 500 && observations == 0) {
            int moved = ours.Count(u=> startDistances.ContainsKey(u.Serial) && startDistances[u.Serial] - u.Distance(orderX,orderY) >= 3);
            int closest = ours.Where(u=>startDistances.ContainsKey(u.Serial)).Select(u=>u.Distance(orderX,orderY)).DefaultIfEmpty(999).Min();
            Log(tick, orderName + ": " + moved + " advanced at least 3 tiles; nearest is " + closest + " tiles from the order.");
            observations++;
        }
        var nearby = troops.Where(u => Opposes(u.Owner) && u.Distance(home.X,home.Y) <= 75).ToList();
        peakThreat = Math.Max(peakThreat, nearby.Count);
        int engines = nearby.Count(u => u.Type==39 || u.Type==40 || u.Type==77);
        int assault = nearby.Count(u => u.Type==25 || u.Type==27);
        if ((nearby.Count >= 8 && engines > 0) || (nearby.Count >= 10 && assault >= 3)) {
            if (!siegeSeen) Log(tick, String.Format("{0} siege detected: {1} approaching, including {2} siege engines and {3} pikemen/swordsmen.",rivalName,nearby.Count,engines,assault));
            siegeSeen = true;
            lastThreat = tick;
        }
        if (nearby.Count > 2 && siegeSeen) lastThreat = tick;
        if (siegeSeen && !siegeRepelled && tick-lastThreat > 1800) {
            siegeRepelled = true;
            Log(tick,"First siege cleared; the Captain's keep is standing.");
        }
        if (counterOrdered && !counterArrived && ours.Count(u=>expeditionMembers.Contains(u.Serial) && u.Distance(enemy.X,enemy.Y)<65) >= 5) {
            counterArrived = true;
            Log(tick,"Counterattack reached the " + rivalName + "'s castle approaches.");
        }
        Maneuver(tick,ours,troops.Where(u=>Opposes(u.Owner)).ToList(),buildings);
    }
}
