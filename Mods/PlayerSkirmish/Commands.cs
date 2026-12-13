using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    public bool Manual { get; private set; }
    private readonly PlayerOrders playerOrders;
    private int mapMin, mapMax=800;
    internal void SetMapBounds(int size) {mapMin=(800-size)/2; mapMax=mapMin+size;}
    private long nextPrompt = 50;

    public Captain(int localSeat = 1, string opponent = "Warden", bool teamMatch=false,int[] enemySeats=null,int[] alliedCpuSeats=null)
        : this(new PlayerOrders(localSeat), opponent, teamMatch, enemySeats, alliedCpuSeats)
    {
    }

    internal Captain(PlayerOrders orders, string opponent = "Warden", bool teamMatch=false,int[] enemySeats=null,int[] alliedCpuSeats=null)
    {
        if (orders == null) throw new ArgumentNullException("orders");
        playerOrders = orders;
        seat = orders.LocalSeat;
        opponents=new HashSet<int>(enemySeats ?? (teamMatch ? new[]{1,3} : new[]{3-orders.LocalSeat}));
        alliedLords=new HashSet<int>(alliedCpuSeats ?? new int[0]);
        rivalName = opponent;
        Manual = true;
    }

    private static readonly Dictionary<string, Enums.eChimps> mercenaries = new Dictionary<string, Enums.eChimps> {
        {"slinger",Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER}, {"assassin",Enums.eChimps.CHIMP_TYPE_ARAB_ASSASIN},
        {"archer",Enums.eChimps.CHIMP_TYPE_ARAB_BOW}, {"horse",Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN},
        {"sword",Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN}
    };
    private void Status(int tick, E.PlayStateReturnData* hud, Battlefield board)
    {
        var buildings = board.Buildings();
        var own = buildings.Where(b=>b.Owner==seat).ToList();
        var keep = own.FirstOrDefault(b=>IsKeep(b.Type));
        var theirKeep = buildings.FirstOrDefault(b=>Opposes(b.Owner) && IsKeep(b.Type));
        var army = board.Army();
        var economy = new PlayerEconomy(hud);
        Console.WriteLine("Tick {0} | gold {1}, wood {2}, food {3}, free peasants {4}, housing {5}/{6}",
            tick,economy.Gold,economy.Stock(Enums.Goods.STORED_WOOD_PLANKS),economy.Food,economy.FreePeasants,economy.Population,economy.Housing);
        if (keep != null && theirKeep != null) Console.WriteLine("Keeps: Captain {0},{1}; {4} {2},{3}", keep.X,keep.Y,theirKeep.X,theirKeep.Y,rivalName);
        Console.WriteLine("Buildings: " + String.Join(", ",own.Where(b=>b.Type<=Drawbridge).GroupBy(b=>b.Type)
            .Select(g=>((Enums.eStructs)g.Key).ToString().Replace("STRUCT_","").ToLowerInvariant()+"="+g.Count())));
        Console.WriteLine("Army: " + String.Join(", ",army.Where(u=>u.Owner==seat).GroupBy(u=>u.Type)
            .Select(g=>((Enums.eChimps)g.Key).ToString().Replace("CHIMP_TYPE_","").ToLowerInvariant()+"="+g.Count()+
            " near "+(int)g.Average(u=>u.X)+","+(int)g.Average(u=>u.Y))));

        if (keep != null) {
            var nearby = army.Where(u=>Opposes(u.Owner) && u.Distance(keep.X,keep.Y)<=75)
                .OrderBy(u=>u.Distance(keep.X,keep.Y)).ToList();
            Console.WriteLine("Hostiles within 75 tiles of home: " + nearby.Count);
            foreach (var u in nearby.Take(3))
                Console.WriteLine("  {0} at {1},{2}", ((Enums.eChimps)u.Type).ToString().Replace("CHIMP_TYPE_",""),u.X,u.Y);
        }
    }
    public bool ManualTurn(int tick, E.PlayStateReturnData* hud, Battlefield board, int* selected)
    {
        if (orderPhase > 0) AdvanceOrder(tick,hud,selected);
        if (tick < nextPrompt) return true;
        Status(tick,hud,board);
        while (true)
        {
            Console.Write("Captain > ");
            string line = Console.ReadLine();
            if (line == null) return false;
            var words = line.ToLowerInvariant().Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            string verb = words[0];
            if(hud->game_time<peaceEndClock && (verb=="recruit" || verb=="engage" || verb=="move")) {
                Console.WriteLine("Military orders resume when peacetime ends.");
                continue;
            }
            if (verb == "quit") return false;
            if (verb == "auto") { Manual=false; Log(tick,"Player handed command to the Captain."); return true; }
            if (verb == "status") { Status(tick,hud,board); continue; }
            int count;
            if (verb == "step" && words.Length == 2 && int.TryParse(words[1],out count) && count > 0)
            { nextPrompt=(long)tick+count; return true; }
            Enums.eChimps type;
            if (verb == "recruit" && (words.Length==2 || words.Length==3) && mercenaries.TryGetValue(words[1],out type))
            {
                count = 1;
                if (words.Length==3 && (!int.TryParse(words[2],out count) || (count!=1 && count!=5)))
                { Console.WriteLine("Recruit one or five at a time."); continue; }
                if (!board.Buildings().Any(b=>b.Owner==seat && b.Type==MercenaryPost))
                { Console.WriteLine("Build a mercenary post first."); continue; }
                playerOrders.Recruit(type, count);
                Log(tick,"Player requested " + count + " " + words[1]);
                nextPrompt=tick+10L; return true;
            }
            int x,y;
            if (words.Length==4 && int.TryParse(words[2],out x) && int.TryParse(words[3],out y) &&
                x>=mapMin && x<mapMax && y>=mapMin && y<mapMax)
            {
                var building = BuildOption.Find(words[1]);
                if (verb=="build" && building != null)
                {
                    playerOrders.Build(building, x, y);
                    Log(tick,"Player requested " + words[1] + " at " + x + "," + y);
                    nextPrompt=tick+10L; return true;
                }
                if ((verb=="move" || verb=="engage") && (words[1]=="all" || mercenaries.ContainsKey(words[1])))
                {
                    var army = board.Army();
                    var force = army.Where(u=>u.Owner==seat && (words[1]=="all" || u.Type==(int)mercenaries[words[1]])).ToList();
                    if (force.Count==0) { Console.WriteLine("No matching soldiers."); continue; }
                    var target=army.Where(u=>Opposes(u.Owner) && u.Distance(x,y)<=4).OrderBy(u=>u.Distance(x,y)).FirstOrDefault();
                    if (verb=="engage" && target==null) { Console.WriteLine("No hostile soldiers at those coordinates."); continue; }
                    if (verb=="engage") Order(tick,"Player attack",force,target.X,target.Y,new[]{target.Id});
                    else Order(tick,"Player move",force,x,y,new int[0]);
                    nextPrompt=tick+12L; return true;
                }
            }
            Console.WriteLine("status | step TICKS | build NAME X Y | recruit TYPE [1 or 5] | move TYPE X Y | engage TYPE X Y | auto | quit");
            Console.WriteLine("Buildings: "+String.Join(", ",BuildOption.Catalog.Select(b => b.Name))+". Troops: "+String.Join(", ",mercenaries.Keys)+". Use all for group orders.");
        }
    }
}
