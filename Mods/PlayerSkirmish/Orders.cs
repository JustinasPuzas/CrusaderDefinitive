using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private int orderX, orderY, lastOrder;
    private TroopOrder activeOrder;
    private int orderPhase { get { return activeOrder == null ? 0 : activeOrder.NextPhase; } }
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
        if (force.Count == 0) return;
        activeOrder = new TroopOrder(seat, force, x, y, targets);
        RecordFormationOrder(tick,name,force,x,y);
        orderX = x; orderY = y; orderName = name;
        orderSerials = force.ToDictionary(u => u.Id, u => u.Serial);
        startDistances = force.ToDictionary(u => u.Serial, u => u.Distance(x,y));
        observations = 0;
        lastOrder = tick;
        Log(tick, name + ": ordering " + force.Count + " troops to " + x + "," + y);
    }
    private void AdvanceOrder(int tick, E.PlayStateReturnData* hud, int* selected)
    {
        if (activeOrder.NextPhase == 5) {
            previousConfirmed = 0;
            for (int i = 0; i < hud->numSelectedChimps; i++) {
                uint serial;
                if (!orderSerials.TryGetValue(selected[2*i], out serial)) continue;
                previousConfirmed++;
                if (orderName == "Counterattack") expeditionMembers.Add(serial);
            }
        }
        bool fixedPost=orderName=="Post keep defenders" || orderName=="Bombard fortification" ||
            orderName.StartsWith("Castle ",StringComparison.Ordinal) || orderName.StartsWith("Flank staging",StringComparison.Ordinal) ||
            orderName.StartsWith("Recall castle flank",StringComparison.Ordinal) || orderName=="Screen battery site" ||
            orderName=="Regroup siege column" || orderName=="Gate approach" || orderName=="Gate retreat" ||
            orderName.StartsWith("Patrol ",StringComparison.Ordinal);
        if(activeOrder.NextPhase==5 && orderName=="Bombard fortification" && previousConfirmed>0) {
            if(hud->troops_show_get_ammo>0 && hud->troops_show_attack_here_number_rocks<5 &&
                hud->resources[GoodStone]>=10 && tick>=nextAmmoCheck) {
                playerOrders.RechargeSiegeAmmo();
                nextAmmoCheck=tick+1200;
            }
        }
        activeOrder.Advance(releaseBetweenClicks: true, changeStance: !openStart,
            stance: fixedPost ? Enums.eMappers.MAPPER_STANCE_STAND : Enums.eMappers.MAPPER_STANCE_AGGRESSIVE);
        MouseX = activeOrder.MouseX;
        MouseY = activeOrder.MouseY;
        if (activeOrder.Complete) {
            Log(tick, orderName + ": game selected " + previousConfirmed + " troops");
            if (orderName == "Counterattack" && previousConfirmed > 0) {
                counterOrdered = true;
                dispatched = previousConfirmed;
            }
            activeOrder = null;
        }
    }
    private void Tactics(int tick, List<Soldier> troops, List<Building> buildings, E.PlayStateReturnData* hud)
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
        int engines = nearby.Count(u => u.Type==FieldCatapult || u.Type==FieldTrebuchet || u.Type==FireBallista);
        int assault = nearby.Count(u => u.Type==Pikeman || u.Type==Swordsman);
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
        var foes=troops.Where(u=>Opposes(u.Owner)).ToList();
        SurveyAllies(tick,buildings,foes,hud);
        SurveyFrontierSupport(tick,troops,buildings);
        if(OnlineBuildUp) {
            SurveyFrontierMoat(tick,buildings);
            return;
        }
        if(frontierName!=null && peaceActive && peaceEndClock-hud->game_time<=12000 && orderPhase==0 && drawing==null) {
            var forts=buildings.Where(b=>CastleOwnFort(b) && SupportDistance(home.X,home.Y,b.X,b.Y)<=85).ToList();
            if(StationCastleShooters(tick,ours,new List<Soldier>(),buildings,forts,true))return;
        }
        if(RunFrontierMoat(tick,hud,troops,buildings))return;
        if(frontierDiggers.Count>0)ours.RemoveAll(FrontierMoatReserved);
        if(LayerStaff(tick,ours,foes,buildings))return;
        Maneuver(tick,ours,foes,buildings,hud);
    }
}
