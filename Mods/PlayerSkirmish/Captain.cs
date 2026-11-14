using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using E = EngineInterface;
using Action = Enums.GameActionCommand;

public sealed unsafe partial class Captain
{
    private readonly int seat;
    private readonly HashSet<int> opponents;
    private bool Opposes(int owner) { return opponents.Contains(owner); }
    private readonly string rivalName;
    public int MouseX = -1, MouseY = -1;
    private readonly List<object> events = new List<object>();
    private readonly List<object> frames = new List<object>();
    private int lastCapture;
    private readonly Dictionary<int, int> trials = new Dictionary<int, int>();
    private readonly Dictionary<int, int> lastTrial = new Dictionary<int, int>();
    private readonly Dictionary<int, int> counts = new Dictionary<int, int>();
    private Building home, enemy;
    private bool hasEconomy;
    private int lastSummary, highestArmy;
    private readonly Random placement = new Random(438);
    private static readonly Plan[] plans = {
        new Plan(80, 19, "granary", 1, 12), new Plan(77, 26, "market", 1, 18),
        new Plan(86, 8, "mercenary post", 1, 20), new Plan(51, 3, "woodcutter", 8, 34),
        new Plan(54, 1, "hovel", 8, 24), new Plan(72, 32, "orchard", 8, 55),
        new Plan(90, 5, "iron mine", 5, 65), new Plan(78, 7, "hunter", 4, 35),
        new Plan(56, 20, "quarry", 2, 65), new Plan(55, 4, "ox tether", 3, 28)
    };
    private sealed class Plan
    {
        public readonly int Mapper, Type, Goal, Radius;
        public readonly string Name;
        public Plan(int mapper, int type, string name, int goal, int radius)
        { Mapper = mapper; Type = type; Name = name; Goal = goal; Radius = radius; }
    }
    private static void Command(Action action, int arg, int value)
    {
        E.DLL_GameAction((int)action, arg, value, 0);
    }
    private void Log(int tick, string message)
    {
        Console.WriteLine("[{0,6}] {1}", tick, message);
        events.Add(new { tick = tick, message = message });
    }
    private static int Count(Dictionary<int,int> table, int key)
    {
        int value;
        return table.TryGetValue(key, out value) ? value : 0;
    }
    private void Build(int tick, E.PlayStateReturnData* hud, List<Building> own)
    {
        foreach (var p in plans)
        {
            int total = own.Count(b => b.Type == p.Type);
            if (total > Count(counts, p.Type))
                Log(tick, "Built " + p.Name + " (" + total + ")");
            counts[p.Type] = total;
        }
        if (BuildCurtain(tick,hud,own)) return;
        var priorities = plans.Where(p => Count(counts,p.Type) < p.Goal)
            .Where(p => p.Type != 4 || Count(counts,20) > 0)
            .Where(p => p.Type != 1 || hud->housing_cap - hud->population < 12)
            .OrderBy(p => Count(counts,p.Type) == 0 && (p.Type==19 || p.Type==26 || p.Type==8) ? 0 : 1)
            .ThenBy(p => Count(lastTrial,p.Type) + Count(counts,p.Type) * 32);
        foreach (var p in priorities)
        {
            if (hud->resources[2] < 5 && p.Type != 19) continue;
            int attempt = Count(trials,p.Type);
            int radius = Math.Min(p.Radius, 12 + attempt / 3);
            int x = home.X + placement.Next(-radius, radius + 1);
            int y = home.Y + placement.Next(-radius, radius + 1);
            lastTrial[p.Type] = tick;
            trials[p.Type] = attempt + 1;
            if (Reserved(x,y)) continue;
            var ground=Terrain(x,y);
            if (ground.structure_layer!=0 || (p.Type==32 && ground.town_oasis==0)) continue;
            E.DLL_StartMapAction(p.Mapper);
            E.DLL_MapAction(p.Mapper, x, y, 0, seat, true, false, 1);
            return;
        }
    }
    private void Economy(int tick, E.PlayStateReturnData* hud)
    {
        if (Count(counts,26) == 0) return;
        if (hud->resources[6] >= 5) Command(Action.SellGoods, 0, 6);
        if (hud->resources[4] > 15) Command(Action.SellGoods, 0, 4);
        if (hud->resources[2] > 40) Command(Action.SellGoods, 0, 2);
        else if (hud->resources[2] < 20 && hud->gold > 220 && tick < 28000) Command(Action.BuyGoods, 0, 2);
        if (hud->total_food < 24 && hud->gold > 35) Command(Action.BuyGoods, 0, 10);
        // Buy a second food type before raising taxes. Lower taxes if people start leaving.
        if (hud->resources[11] < 4 && hud->gold > 180) Command(Action.BuyGoods, 0, 11);
        int tax = hud->popularity < 65 ? 3 : hud->popularity > 85 ? 9 : 6;
        if (hud->tax_rate != tax) Command(Action.SetTaxRate, home.Id, tax);
        if (!hasEconomy && hud->population >= 15 && Count(counts,3) >= 2 && hud->total_food > 0)
        {
            hasEconomy = true;
            Log(tick, "Economy established: housing, food, market and working population.");
        }
    }
    public void Step(int tick, E.PlayStateReturnData* hud, Battlefield board, int* selected)
    {
        if (orderPhase > 0) AdvanceOrder(tick, hud, selected);
        if (drawing!=null) DrawWall();
        if (tick < 50 || tick % 10 != 0) return;
        var buildings = board.Buildings();
        var own = buildings.Where(b => b.Owner == seat).ToList();
        if(home==null || (opponents.Count>1 && tick%100==0) || enemy==null) {
            bool first=home==null || enemy==null;
            home=own.FirstOrDefault(b=>b.Type>=40 && b.Type<=44);
            if(home==null) return;
            enemy=buildings.Where(b=>Opposes(b.Owner) && b.Type>=40 && b.Type<=44)
                .OrderBy(b=>Math.Max(Math.Abs(b.X-home.X),Math.Abs(b.Y-home.Y))).FirstOrDefault();
            if(enemy==null) return;
            if(first) Log(tick, "Keep locations " + home.X + "," + home.Y + " and " + enemy.X + "," + enemy.Y);
        }
        if (orderPhase == 0) Build(tick, hud, own);
        if (tick % 50 == 0) Economy(tick, hud);
        if (tick % 50 == 0) {
            var figures=board.Army(true);
            enemyLord=figures.FirstOrDefault(u=>u.Owner==enemy.Owner && u.Type==55);
            var troops=figures.Where(u=>u.Type!=55).ToList();
            ReadArmies(troops);
            WarRoom(tick,hud,buildings,troops);
            Tactics(tick,troops,buildings);
        }
        Recruit(tick, hud);
        int army = ObserveArmy(hud);
        if (tick - lastSummary >= 5000) {
            Log(tick, String.Format("Population {0}/{1}, food {2}, gold {3}, army {4}, popularity {5}", hud->population,hud->housing_cap,hud->total_food,hud->gold,army,hud->popularity));
            lastSummary = tick;
        }
    }
    public int ObserveArmy(E.PlayStateReturnData* hud)
    {
        int army = 0;
        for (int i=1; i<34; i++) army += hud->troop_counts[i];
        highestArmy = Math.Max(highestArmy, army);
        return army;
    }
    public void Capture(int tick, E.PlayStateReturnData* hud, Battlefield board)
    {
        if (lastCapture == tick) return;
        lastCapture = tick;
        var forts = board.Buildings().Where(b => (b.Owner == 1 || b.Owner == 2) &&
            b.Type != 67 && b.Type != 68 && (b.Type < 49 || b.Type >= 74 && b.Type <= 78));
        var army = board.Army().Where(u => u.Owner == 1 || u.Owner == 2);
        frames.Add(new { tick, population=hud->population, food=hud->total_food, gold=hud->gold,
            buildings=forts.Select(b => new[]{b.Owner,b.Type,b.X,b.Y}).ToArray(),
            troops=army.Select(u => new[]{u.Owner,u.Type,u.X,u.Y}).ToArray() });
    }
    public void Finish(int tick, int seed, E.PlayStateReturnData* hud, E.multiplayer_stats_export* score, string path, bool stopped)
    {
        string outcome = score->time_lord_killed[1] > 0 ? "Captain defeated" : score->time_lord_killed[2] > 0 ? "Warden defeated" : stopped ? "Stopped by player" : "Reached time limit";
        Log(tick, String.Format("{0}. Troops recruited {1} vs {2}. Buildings lost {3} vs {4}.", outcome,score->troops_produced[1],score->troops_produced[2],score->buildings_lost[1],score->buildings_lost[2]));
        if (path.Length > 0) File.WriteAllText(path, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
            map="Border Patrol", seed,tick,outcome,economyEstablished=hasEconomy, siegeSeen, siegeRepelled, counterOrdered, counterArrived,
            captainRecruited=score->troops_produced[1], wardenRecruited=score->troops_produced[2], peakArmy=highestArmy,
            captainBuildingsLost=score->buildings_lost[1], wardenBuildingsLost=score->buildings_lost[2],
            foodProduced=score->food_produced[1], woodProduced=score->wood_produced[1], ironProduced=score->iron_produced[1],
            peakThreat, lastDispatchSize=dispatched, events, frames }));
    }
}
