using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Goods = Enums.Goods;

public sealed unsafe partial class Captain
{
    private static readonly Plan teamArmoury = new Plan("armoury",1,26);
    private static readonly Plan teamArmourer = new Plan("armourer",2,33);
    private bool forgingForTeam;
    private int nextSupply, nextRequest, nextJointAttack, nextDefend, reliefUntil;
    private readonly Dictionary<int,int> lastGift = new Dictionary<int,int>();
    private readonly HashSet<uint> reliefParty = new HashSet<uint>();
    private readonly HashSet<uint> reliefHomeGuard = new HashSet<uint>();
    private int nextHomeOrder;

    private List<Building> AlliedKeeps(List<Building> buildings, E.PlayStateReturnData* hud)
    {
        if (alliedLords.Count == 0 || hud->lord_alive[seat-1] == 0) return new List<Building>();
        return buildings.Where(b => IsKeep(b.Type) && alliedLords.Contains(b.Owner)
            && hud->lord_alive[b.Owner-1] != 0 && hud->teams[seat-1] > 0
            && hud->teams[seat-1] == hud->teams[b.Owner-1]).OrderBy(b => b.Owner).ToList();
    }

    private static bool Food(int good) { return good >= GoodBread && good <= GoodFruit; }

    private int Spare(E.PlayStateReturnData* hud, int good)
    {
        if (good <= (int)Goods.STORED_NULL || good >= (int)Goods.Count || good == (int)Goods.STORED_GOLD) return 0;
        int stock = hud->resources[good];
        if (Food(good)) return Math.Max(0, Math.Min(stock - 5, hud->total_food - Math.Max(35,hud->population)));
        int reserve = good == GoodWood ? (frontierName==null ? 35 : FrontierWoodReserve) :
            good==GoodStone ? (frontierName==null ? 30 : frontierStoneTarget) :
            good==GoodIron && frontierName!=null ? forgeCount*5 : good>=GoodBows ? 10 : 5;
        return Math.Max(0, stock - reserve);
    }

    private void Gift(int tick, int ally, int good, int amount)
    {
        playerOrders.SendAllyGoods(ally, (Goods)good, amount);
        RecordReplayGift(ally,good,amount);
        lastGift[ally] = tick;
        Log(tick, "Sent " + amount + " " + ((Goods)good) + " to allied seat " + ally);
    }

    private void TeamSupplies(int tick, E.PlayStateReturnData* hud, List<Building> buildings)
    {
        if (alliedLords.Count == 0 || tick < nextSupply) return;
        nextSupply = tick + 600;
        var allies = AlliedKeeps(buildings,hud);
        forgingForTeam = allies.Count > 0 && buildings.Any(b => b.Owner == seat && b.Type == IronMine)
            && allies.Any(k => buildings.Any(b => b.Owner == k.Owner && b.Type == StoneBarracks)
                && !buildings.Any(b => b.Owner == k.Owner && b.Type == Armourer));
        allyIronBuffer=allies.Any(k=>buildings.Any(b=>b.Owner==k.Owner && (b.Type==Blacksmith || b.Type==Armourer)) &&
            !buildings.Any(b=>b.Owner==k.Owner && b.Type==IronMine)) ? 15 : 0;
        if (allies.Count == 0) return;
        var score = GameWorld.ReadScore();
        // Eligible allies rotate when needs are equal. A request takes priority over estimates.
        var rotation = allies.OrderBy(k => Count(lastGift,k.Owner)).ThenBy(k => k.Owner).ToList();
        foreach (var keep in rotation) {
            int ally = keep.Owner;
            int good = hud->skirmish_player_requesting_type[ally]; // The request arrays include a seat-zero entry.
            int amount = Math.Min(hud->skirmish_player_requesting_amount[ally], Math.Min(25,Spare(hud,good)));
            if (amount > 0 && tick - Count(lastGift,ally) >= 1200) { Gift(tick,ally,good,amount); return; }
        }

        foreach(var keep in rotation) {
            AllyDefenses defense;
            if(!allyDefenses.TryGetValue(keep.Owner,out defense) || !defense.Helping ||
                tick-Count(lastGift,keep.Owner)<1200) continue;
            var food=Enumerable.Range(GoodBread,GoodFruit-GoodBread+1).OrderByDescending(g=>Spare(hud,g)).First();
            int[] goods={GoodStone,GoodWood,food};
            for(int i=0;i<goods.Length;i++) {
                int index=(defense.AidTurn+i)%goods.Length, good=goods[index];
                if(Food(good) && !buildings.Any(b=>b.Owner==keep.Owner && b.Type==Granary)) continue;
                int amount=Math.Min(15,Spare(hud,good));
                if(amount<5) continue;
                Gift(tick,keep.Owner,good,amount);
                defense.AidTurn=(index+1)%goods.Length;
                return;
            }
        }

        foreach (var keep in rotation) {
            int ally = keep.Owner;
            if (tick - Count(lastGift,ally) < 2400) continue;
            var local = buildings.Where(b => b.Owner == ally).ToList();
            int good = 0;
            if (local.Any(b => b.Type == Granary) && (hud->skirmish_needs_help[ally-1] != 0 ||
                score.food_produced[ally] < score.food_produced[seat])) {
                good = Enumerable.Range(GoodBread,GoodFruit-GoodBread+1).OrderByDescending(g => Spare(hud,g)).First();
                if (Spare(hud,good) < 5) good = 0;
            }
            if (local.Any(b => b.Type == StoneBarracks) && local.Any(b => b.Type == Armoury)
                && !local.Any(b => b.Type == Armourer) && Spare(hud,GoodMetalArmour) >= 5) good = GoodMetalArmour;
            if (good == 0 && local.Any(b => b.Type == Armourer || b.Type == Blacksmith) && !local.Any(b => b.Type == IronMine)
                && Spare(hud,GoodIron) >= 5) good = GoodIron;
            if (good != 0) { Gift(tick,ally,good,Math.Min(15,Spare(hud,good))); return; }
        }

        if (tick < nextRequest) return;
        int wanted = hud->total_food < 22 ? GoodBread : 0;
        if (wanted==0 && shared!=null && !enclosed && hud->resources[GoodStone]<10) {
            // The quarry is observable. Its owner decides whether it has stone to spare.
            var partner=allies.Where(k=>!NeedsRelief(k.Owner) && shared.Keeps.Any(s=>s.Owner==k.Owner) &&
                buildings.Any(b=>b.Owner==k.Owner && b.Type==Quarry))
                .OrderBy(k=>Math.Max(Math.Abs(k.X-home.X),Math.Abs(k.Y-home.Y))).ThenBy(k=>k.Owner).FirstOrDefault();
            if(partner!=null) {
                RequestGoods(tick,partner.Owner,GoodStone);
                return;
            }
        }
        if (wanted == 0 && buildings.Any(b => b.Owner == seat && b.Type == StoneBarracks) &&
            buildings.Any(b => b.Owner == seat && b.Type == Armoury) && hud->resources[GoodMetalArmour] < 5) wanted = GoodMetalArmour;
        if (wanted == 0) return;
        // Use observed workshops and production because the HUD only exposes our own stock.
        int supplier = 0, bestOutput = -1;
        foreach (var keep in allies) {
            int ally = keep.Owner;
            if(NeedsRelief(ally)) continue;
            if (!buildings.Any(b => b.Owner == ally && b.Type == (wanted == GoodBread ? Bakery : Armourer))) continue;
            int output = wanted == GoodBread ? score.food_produced[ally] : score.iron_produced[ally];
            if (output > bestOutput) { bestOutput = output; supplier = ally; }
        }
        if (supplier == 0) return;
        RequestGoods(tick,supplier,wanted);
    }

    private void RequestGoods(int tick,int supplier,int wanted)
    {
        playerOrders.RequestAllyGoods(supplier,(Goods)wanted,5);
        nextRequest = tick + 4800;
        Log(tick,"Requested 5 " + ((Goods)wanted) + " from allied seat " + supplier);
    }

    private static bool FieldFighter(Soldier u)
    {
        return u.Type >= Archer && u.Type <= Knight || u.Type >= Bow && u.Type <= SupportFire || u.Type >= CamelLancer && u.Type <= BedouinDemolisher;
    }

    private bool TeamRelief(int tick, List<Soldier> ours, List<Soldier> foes, List<Building> keeps)
    {
        reliefHomeGuard.Clear();
        if(!keeps.Any(k=>NeedsRelief(k.Owner)) && reliefParty.Count==0 && threatCount<8) return false;
        var field=ours.Where(u=>FieldFighter(u) && !towerWatch.Contains(u.Serial)).ToList();
        var living=new HashSet<uint>(field.Select(u=>u.Serial));
        reliefParty.IntersectWith(living);
        var hostiles=foes.Where(u=>FieldFighter(u)||Siege(u.Type)).ToList();
        var close=hostiles.Where(u=>u.Distance(home.X,home.Y)<=35).ToList();
        if (keeps.Count>0 && close.Count>=6) {
            if (tick >= nextDefend) {
                var nearest = keeps.Where(k=>!NeedsRelief(k.Owner)).OrderBy(k =>
                    Math.Max(Math.Abs(k.X-home.X),Math.Abs(k.Y-home.Y))).FirstOrDefault();
                nextDefend = tick + 1800;
                if(nearest!=null) {
                    playerOrders.RequestAllyDefense(nearest.Owner);
                    Log(tick,"Called allied seat " + nearest.Owner + " to defend the keep");
                }
            }
            // Keep defenders and recalled troops on this assignment until the attack clears.
            reliefHomeGuard.UnionWith(living);
            if(field.Count==0 || tick<nextHomeOrder) return false;
            var closest=close.OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).First();
            Order(tick,"Defend home keep",field,closest.X,closest.Y,new[]{closest.Id});
            nextHomeOrder=tick+400;
            reliefParty.Clear(); reliefSeat=0;
            return true;
        }
        if(!keeps.Any(k=>k.Owner==reliefSeat && NeedsRelief(k.Owner))) {
            reliefParty.Clear(); reliefSeat=0;
        }
        var threat = keeps.Where(k=>NeedsRelief(k.Owner)).Select(k => new {Keep=k,
            Attackers=hostiles.Where(u => u.Distance(k.X,k.Y) <= 50).ToList()})
            .OrderByDescending(x => AttackOnKeep(x.Attackers)).ThenByDescending(x=>x.Keep.Owner==reliefSeat)
            .ThenByDescending(x=>x.Attackers.Count).ThenBy(x=>x.Keep.Owner).FirstOrDefault();
        if (threat == null) return false;
        // Armies near neighboring keeps can appear in both circles. Count the ones
        // on our approach, plus anyone already at our own walls, as home pressure.
        var approach=hostiles.Where(u=>u.Distance(home.X,home.Y)<=75 &&
            (u.Distance(home.X,home.Y)<=35 || u.Distance(home.X,home.Y)<=u.Distance(threat.Keep.X,threat.Keep.Y)));
        int homePressure=approach.Sum(u=>Siege(u.Type)?4:1);
        int reserve=Math.Max((field.Count+2)/3,8+2*homePressure);
        var guard=field.OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).Take(reserve).ToList();
        reliefHomeGuard.UnionWith(guard.Select(u=>u.Serial));
        bool recall=reliefParty.Overlaps(reliefHomeGuard);
        reliefParty.ExceptWith(reliefHomeGuard);
        var returning=guard.Where(u=>u.Distance(home.X,home.Y)>24).ToList();
        if((returning.Count>0 || recall) && (tick>=nextHomeOrder || recall)) {
            nextHomeOrder=tick+400;
            if(GuardKeep(tick,home,recall ? guard : returning,"Rally home guard",recall)) return true;
        }
        if(reliefSeat==threat.Keep.Owner && tick<reliefUntil) return false;
        int pressure=threat.Attackers.Sum(u=>Siege(u.Type)?4:1);
        int wanted=Math.Max(8,(field.Count+9)/10);
        if(pressure>0) {
            int baseline=Math.Min((field.Count+3)/4,2*pressure+8);
            wanted=Math.Max(8,Math.Max((3*pressure+1)/2,baseline));
        }
        // A reserve still marching home cannot cover a fresh dispatch.
        if(frontierMilestone=="relief" && pressure>0) wanted+=field.Count/12;
        var available=field.Where(u=>!reliefHomeGuard.Contains(u.Serial));
        if(returning.Count>0) available=available.Where(u=>reliefParty.Contains(u.Serial));
        var force = available.OrderByDescending(u=>threat.Keep.Owner==reliefSeat && reliefParty.Contains(u.Serial))
            .ThenBy(u => u.Distance(threat.Keep.X,threat.Keep.Y)).ThenBy(u => u.Serial)
            .Take(wanted).ToList();
        reliefParty.Clear();
        if (force.Count < 5) { reliefSeat=0; return false; }
        reliefSeat=threat.Keep.Owner;
        reliefParty.UnionWith(force.Select(u => u.Serial));
        reliefUntil=tick+600;
        if(threat.Attackers.Count==0) return GuardKeep(tick,threat.Keep,force,"Guard allied seat "+reliefSeat+" during repairs");
        var target = threat.Attackers.OrderBy(u => u.Distance(threat.Keep.X,threat.Keep.Y)).ThenBy(u => u.Serial).First();
        Order(tick,"Reinforce allied seat " + threat.Keep.Owner,force,target.X,target.Y,new[]{target.Id});
        return true;
    }

    private void InviteSiege(int tick, int target, List<Building> keeps, E.PlayStateReturnData* hud)
    {
        keeps=keeps.Where(k=>!NeedsRelief(k.Owner)).ToList();
        if (frontierName!=null && !frontierLeader || keeps.Count == 0 || tick < nextJointAttack || !Opposes(target)) return;
        int index = opponents.Where(s => hud->lord_alive[s-1] != 0).OrderBy(s => s).ToList().IndexOf(target);
        if (index < 0 || index >= 6) return;
        foreach (var keep in keeps)
            playerOrders.RequestAllyAttack(keep.Owner,target,index+1);
        nextJointAttack = tick + 3600;
        Log(tick,"Called " + keeps.Count + " allies to join the siege of seat " + target);
    }
}
