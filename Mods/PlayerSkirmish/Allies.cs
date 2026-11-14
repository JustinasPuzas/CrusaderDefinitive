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

    private List<Building> AlliedKeeps(List<Building> buildings, E.PlayStateReturnData* hud)
    {
        if (alliedLords.Count == 0 || hud->lord_alive[seat-1] == 0) return new List<Building>();
        return buildings.Where(b => b.Type >= 40 && b.Type <= 44 && alliedLords.Contains(b.Owner)
            && hud->lord_alive[b.Owner-1] != 0 && hud->teams[seat-1] > 0
            && hud->teams[seat-1] == hud->teams[b.Owner-1]).OrderBy(b => b.Owner).ToList();
    }

    private static bool Food(int good) { return good >= 10 && good <= 13; }

    private static int Spare(E.PlayStateReturnData* hud, int good)
    {
        if (good < 1 || good > 24 || good == (int)Goods.STORED_GOLD) return 0;
        int stock = hud->resources[good];
        if (Food(good)) return Math.Max(0, Math.Min(stock - 5, hud->total_food - Math.Max(35,hud->population)));
        int reserve = good == 2 ? 35 : good == 4 ? 30 : good >= 17 ? 10 : 5;
        return Math.Max(0, stock - reserve);
    }

    private void Gift(int tick, int ally, int good, int amount)
    {
        E.DLL_GameAction((int)Enums.GameActionCommand.Ally_SendGoods, ally, good, amount);
        lastGift[ally] = tick;
        Log(tick, "Sent " + amount + " " + ((Goods)good) + " to allied seat " + ally);
    }

    private void TeamSupplies(int tick, E.PlayStateReturnData* hud, List<Building> buildings)
    {
        if (alliedLords.Count == 0 || tick < nextSupply) return;
        nextSupply = tick + 600;
        var allies = AlliedKeeps(buildings,hud);
        forgingForTeam = allies.Count > 0 && buildings.Any(b => b.Owner == seat && b.Type == 5)
            && allies.Any(k => buildings.Any(b => b.Owner == k.Owner && b.Type == 9)
                && !buildings.Any(b => b.Owner == k.Owner && b.Type == 15));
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
            var food=Enumerable.Range(10,4).OrderByDescending(g=>Spare(hud,g)).First();
            int[] goods={(int)Goods.STORED_STONE_BLOCKS,(int)Goods.STORED_WOOD_PLANKS,food};
            for(int i=0;i<goods.Length;i++) {
                int index=(defense.AidTurn+i)%goods.Length, good=goods[index];
                if(Food(good) && !buildings.Any(b=>b.Owner==keep.Owner && b.Type==19)) continue;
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
            if (local.Any(b => b.Type == 19) && (hud->skirmish_needs_help[ally-1] != 0 ||
                score.food_produced[ally] < score.food_produced[seat])) {
                good = Enumerable.Range(10,4).OrderByDescending(g => Spare(hud,g)).First();
                if (Spare(hud,good) < 5) good = 0;
            }
            if (local.Any(b => b.Type == 9) && local.Any(b => b.Type == 11)
                && !local.Any(b => b.Type == 15) && Spare(hud,24) >= 5) good = 24;
            if (good == 0 && local.Any(b => b.Type == 15) && !local.Any(b => b.Type == 5)
                && Spare(hud,6) >= 5) good = 6;
            if (good != 0) { Gift(tick,ally,good,Math.Min(15,Spare(hud,good))); return; }
        }

        if (tick < nextRequest) return;
        int wanted = hud->total_food < 22 ? 10 : 0;
        if (wanted==0 && shared!=null && !enclosed && hud->resources[(int)Goods.STORED_STONE_BLOCKS]<10) {
            // The quarry is observable. Its owner decides whether it has stone to spare.
            var partner=allies.Where(k=>!NeedsRelief(k.Owner) && shared.Keeps.Any(s=>s.Owner==k.Owner) &&
                buildings.Any(b=>b.Owner==k.Owner && b.Type==(int)Enums.eStructs.STRUCT_QUARRY))
                .OrderBy(k=>Math.Max(Math.Abs(k.X-home.X),Math.Abs(k.Y-home.Y))).ThenBy(k=>k.Owner).FirstOrDefault();
            if(partner!=null) {
                RequestGoods(tick,partner.Owner,(int)Goods.STORED_STONE_BLOCKS);
                return;
            }
        }
        if (wanted == 0 && buildings.Any(b => b.Owner == seat && b.Type == 9) &&
            buildings.Any(b => b.Owner == seat && b.Type == 11) && hud->resources[24] < 5) wanted = 24;
        if (wanted == 0) return;
        // Use observed workshops and production because the HUD only exposes our own stock.
        int supplier = 0, bestOutput = -1;
        foreach (var keep in allies) {
            int ally = keep.Owner;
            if(NeedsRelief(ally)) continue;
            if (!buildings.Any(b => b.Owner == ally && b.Type == (wanted == 10 ? 17 : 15))) continue;
            int output = wanted == 10 ? score.food_produced[ally] : score.iron_produced[ally];
            if (output > bestOutput) { bestOutput = output; supplier = ally; }
        }
        if (supplier == 0) return;
        RequestGoods(tick,supplier,wanted);
    }

    private void RequestGoods(int tick,int supplier,int wanted)
    {
        E.DLL_GameAction((int)Enums.GameActionCommand.Ally_RequestGoods,supplier,wanted,5);
        nextRequest = tick + 4800;
        Log(tick,"Requested 5 " + ((Goods)wanted) + " from allied seat " + supplier);
    }

    private static bool FieldFighter(Soldier u)
    {
        return u.Type >= 22 && u.Type <= 28 || u.Type >= 70 && u.Type <= 76 || u.Type >= 78 && u.Type <= 85;
    }

    private bool TeamRelief(int tick, List<Soldier> ours, List<Soldier> foes, List<Building> keeps)
    {
        var field=ours.Where(u=>FieldFighter(u) && !towerWatch.Contains(u.Serial)).ToList();
        var living=new HashSet<uint>(field.Select(u=>u.Serial));
        reliefParty.IntersectWith(living);
        if(!keeps.Any(k=>k.Owner==reliefSeat && NeedsRelief(k.Owner))) {
            reliefParty.Clear(); reliefSeat=0;
        }
        if (keeps.Count == 0) return false;
        if (threatCount >= 8 && foes.Count(u=>u.Distance(home.X,home.Y)<=35 && (FieldFighter(u)||Siege(u.Type)))>=6) {
            if (tick >= nextDefend) {
                var nearest = keeps.Where(k=>!NeedsRelief(k.Owner)).OrderBy(k =>
                    Math.Max(Math.Abs(k.X-home.X),Math.Abs(k.Y-home.Y))).FirstOrDefault();
                nextDefend = tick + 1800;
                if(nearest!=null) {
                    E.DLL_GameAction((int)Enums.GameActionCommand.Ally_Orders,11,nearest.Owner,0);
                    Log(tick,"Called allied seat " + nearest.Owner + " to defend the keep");
                }
            }
            var recalled=field.Where(u=>reliefParty.Contains(u.Serial)).ToList();
            reliefParty.Clear(); reliefSeat=0;
            if(recalled.Count==0) return false;
            var closest=foes.Where(u=>FieldFighter(u)||Siege(u.Type)).OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).First();
            Order(tick,"Recall relief to defend home",recalled,closest.X,closest.Y,new[]{closest.Id});
            return true;
        }
        if (reliefSeat!=0 && tick < reliefUntil) return false;
        var threat = keeps.Where(k=>NeedsRelief(k.Owner)).Select(k => new {Keep=k,
            Attackers=foes.Where(u => u.Distance(k.X,k.Y) <= 50 && (FieldFighter(u)||Siege(u.Type))).ToList()})
            .OrderByDescending(x => AttackOnKeep(x.Attackers)).ThenByDescending(x=>x.Keep.Owner==reliefSeat)
            .ThenByDescending(x=>x.Attackers.Count).ThenBy(x=>x.Keep.Owner).FirstOrDefault();
        if (threat == null) return false;
        var guard = new HashSet<uint>(field.OrderBy(u => u.Distance(home.X,home.Y)).ThenBy(u => u.Serial)
            .Take(Math.Max(8,field.Count/3)).Select(u => u.Serial));
        var force = field.Where(u => !guard.Contains(u.Serial)).OrderByDescending(u=>threat.Keep.Owner==reliefSeat && reliefParty.Contains(u.Serial))
            .ThenBy(u => u.Distance(threat.Keep.X,threat.Keep.Y)).ThenBy(u => u.Serial)
            .Take(Math.Min(30,Math.Max(8,threat.Attackers.Count+4))).ToList();
        reliefParty.Clear();
        if (force.Count < 5) { reliefSeat=0; return false; }
        reliefSeat=threat.Keep.Owner;
        reliefParty.UnionWith(force.Select(u => u.Serial));
        reliefUntil=tick+600;
        if(threat.Attackers.Count==0) return GuardAlly(tick,threat.Keep,force);
        var target = threat.Attackers.OrderBy(u => u.Distance(threat.Keep.X,threat.Keep.Y)).ThenBy(u => u.Serial).First();
        Order(tick,"Reinforce allied seat " + threat.Keep.Owner,force,target.X,target.Y,new[]{target.Id});
        return true;
    }

    private void InviteSiege(int tick, int target, List<Building> keeps, E.PlayStateReturnData* hud)
    {
        keeps=keeps.Where(k=>!NeedsRelief(k.Owner)).ToList();
        if (keeps.Count == 0 || tick < nextJointAttack || !Opposes(target)) return;
        int index = opponents.Where(s => hud->lord_alive[s-1] != 0).OrderBy(s => s).ToList().IndexOf(target);
        if (index < 0 || index >= 6) return;
        foreach (var keep in keeps)
            E.DLL_GameAction((int)Enums.GameActionCommand.Ally_Orders,index+1,keep.Owner,target);
        nextJointAttack = tick + 3600;
        Log(tick,"Called " + keeps.Count + " allies to join the siege of seat " + target);
    }
}
