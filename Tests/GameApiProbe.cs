using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using Crusader.Offline;
using Crusader.Online;
using E = EngineInterface;

internal static unsafe class GameApiProbe
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static void Main(string[] args)
    {
        string data = args[0];
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            Assembly.LoadFrom(Path.Combine(data, "Managed", new AssemblyName(request.Name).Name + ".dll"));
        if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64"))) throw new IOException("Missing native DLL directory.");
        Run(data, args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string data, string[] args)
    {
        if (args.Length > 3 && args[3] == "recruit")
        {
            CheckRecruitSimulation(data, args[1], args[2]);
            return;
        }
        CheckOrders();
        CheckTeamEnclosure();
        CheckFrontierRules();
        CheckSimulation(data, args[1], args[2]);
        Captain.CheckAllyRelief();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckFrontierRules()
    {
        foreach (string unconfigured in new[] { null, "", "   \r\n# default=both\nshared_distance=64\n" })
        {
            var blank = new FrontierLords.Rules(unconfigured);
            Require(blank.Adviser(1, 2) == "local" && blank.Adviser(0, 3) == "local",
                "Unconfigured Frontier rules must default to local adviser.");
        }
        var invalid = new FrontierLords.Rules("default=unknown\nteam.2=invalid\nseat.5=");
        Require(invalid.Adviser(1, 2) == "local" && invalid.Adviser(2, 3) == "local" && invalid.Adviser(1, 5) == "local",
            "Unknown or blank adviser modes must fall back to local.");
        foreach (string mode in new[] { "both", "luna", "terra", "local" })
        {
            var explicitDefault = new FrontierLords.Rules(" default = " + mode.ToUpperInvariant() + " \r\n");
            Require(explicitDefault.Adviser(1, 2) == mode, "Explicit default=" + mode + " override failed.");
        }
        var layered = new FrontierLords.Rules("default=both\nteam.2=terra\nseat.4=luna\nseat.5=local\n");
        Require(layered.Adviser(1, 2) == "both" && layered.Adviser(2, 3) == "terra" &&
            layered.Adviser(2, 4) == "luna" && layered.Adviser(2, 5) == "local",
            "Explicit seat/team/default adviser override precedence failed.");
        var rules=new FrontierLords.Rules("default=local\nseat.4=luna\nseat.6=both\nteam.2.leader=2");
        Require(rules.Leader(2,new[]{2,4})==4 && rules.Leader(3,new[]{5,6})==6 &&
            rules.Adviser(2,4)=="luna" && rules.Adviser(3,6)=="both","Independent explicitly model-linked party leaders failed.");
        Require(rules.Leader(4,new[]{8,7})==7 && rules.Adviser(4,7)=="local" &&
            rules.Leader(0,new[]{8})==8,"Local or free-for-all leader selection failed.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckRecruitGuardrails(PlayerOrders actions)
    {
        foreach (int id in new[] { 22, 31, 70, 76, 78, 85 })
            Require(PlayerOrders.IsRecruitable((Enums.eChimps)id), "Recruitable troop ID was rejected: " + id);
        foreach (int id in new[] { 0, 21, 32, 39, 40, 58, 59, 60, 61, 69, 77, 86 })
            Require(!PlayerOrders.IsRecruitable((Enums.eChimps)id), "Non-recruitable troop ID was accepted: " + id);
        Require(!PlayerOrders.IsRecruitable(Enums.eChimps.CHIMP_TYPE_ARAB_BALLISTA),
            "Fire ballista (ID 77) must not be accepted as a MakeTroop recruit.");

        foreach (int badCount in new[] { -1, 0, 2, 4, 6, 10, 999, 1001 })
        {
            string param = null;
            try { actions.Recruit(Enums.eChimps.CHIMP_TYPE_ARCHER, badCount); }
            catch (ArgumentOutOfRangeException ex) { param = ex.ParamName; }
            Require(param == "count", "Invalid recruit count was not rejected: " + badCount);
        }
        foreach (int badTroop in new[] { 21, 32, 39, 40, 69, 77, 86 })
        {
            foreach (int count in new[] { 1, 5, 1000 })
            {
                string param = null;
                try { actions.Recruit((Enums.eChimps)badTroop, count); }
                catch (ArgumentOutOfRangeException ex) { param = ex.ParamName; }
                Require(param == "troop", "Invalid troop ID was not rejected: " + badTroop);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckRecruitSimulation(string data, string work, string lordFolder)
    {
        string assets = Path.Combine(data, "StreamingAssets");
        var rules = OfflineSimulation.BeginSetup(assets, work);
        rules.peacetime = 0;
        rules.starting_goods_level = 3;
        rules.starting_gamespeed = 40;
        rules.autosave = 0;
        for (int i = 0; i < 8; i++) rules.start_keep_location_order[i] = i < 2 ? i : -10;
        E.setMultiplayerStartingData(rules);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1, "Recruit probe", 0, true, -1);
        CustomLord.Register(2, 30, 0, Path.Combine(lordFolder, "The Iron Warden.lordjson"),
            Path.Combine(lordFolder, "Iron Gate.aivjson"));
        var loaded = OfflineSimulation.LoadMap(Path.Combine(assets, "Maps", "Border Patrol.map"), 1234);
        Require(loaded.mapSize == 400 && loaded.computer_register1 == 31, "Recruit probe map or seat setup failed.");
        var simulation = OfflineSimulation.Start(1234);
        var board = new Battlefield();
        var actions = new PlayerOrders(1);
        CheckRecruitGuardrails(actions);
        var post = BuildOption.Find("post");
        var stockade = BuildOption.Find("stockade");
        var hovel = BuildOption.Find("hovel");
        int baseBow = -1, baseLancer = -1;
        bool hiredBow = false, hiredLancer = false;
        for (int tick = 1; tick <= 1200; tick++)
        {
            simulation.Step(-1, -1, delegate(E.PlayStateReturnData* hud, int* selection) {
                if (tick == 1) {
                    var initial = board.Army(false);
                    baseBow = initial.Count(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_ARAB_BOW);
                    baseLancer = initial.Count(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER);
                    return;
                }
                if (tick % 40 != 0) return;
                var buildings = board.Buildings();
                var keep = buildings.First(b => b.Owner == 1 && b.Type >= 40 && b.Type <= 44);
                bool hasPost = buildings.Any(b => b.Owner == 1 && b.Type == (int)post.Structure);
                bool hasStockade = buildings.Any(b => b.Owner == 1 && b.Type == (int)stockade.Structure);
                bool hasHovel = buildings.Any(b => b.Owner == 1 && b.Type == (int)hovel.Structure);
                if (!hasPost) { actions.Build(post, keep.X - 15, keep.Y - 15); return; }
                if (!hasStockade) { actions.Build(stockade, keep.X - 15, keep.Y + 15); return; }
                if (!hasHovel) { actions.Build(hovel, keep.X + 15, keep.Y + 15); return; }
                if (hud->gold < 200 || hud->peasants_available_for_troops < 2) return;
                if (!hiredBow) {
                    actions.Recruit(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, 1);
                    hiredBow = true;
                } else if (!hiredLancer) {
                    actions.Recruit(Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER, 1);
                    hiredLancer = true;
                }
            });
        }
        int bows = board.Army(false).Count(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_ARAB_BOW);
        int lancers = board.Army(false).Count(u => u.Owner == 1 && u.Type == (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER);
        Require(baseBow >= 0 && hiredBow && bows > baseBow, "Eligible Mercenary Post recruitment did not spawn an Arab bow.");
        Require(baseLancer >= 0 && hiredLancer && lancers > baseLancer, "Eligible Bedouin Stockade recruitment did not spawn a camel lancer.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckTeamEnclosure()
    {
        var home=new Building{Id=1,Owner=1,Type=40,X=300,Y=300};
        var second=new Building{Id=2,Owner=2,Type=40,X=332,Y=309};
        var third=new Building{Id=3,Owner=3,Type=40,X=340,Y=326};
        var far=new Building{Id=4,Owner=4,Type=40,X=500,Y=420};
        var buildings=new[]{home,second,third,far};
        var wall=new E.LogicDebugInfo{logic_layer=0x100,height_layer=98,default_height_layer=8};
        Require(TeamEnclosure.Wall(wall),"The raised physical wall without a sprite was missed.");
        wall.height_layer=8;
        Require(!TeamEnclosure.Wall(wall),"An unraised tile was counted as a physical wall.");
        wall.height_layer=98; wall.structure_layer=1;
        Require(!TeamEnclosure.Wall(wall),"A building footprint was counted as a curtain wall.");
        var water=new E.LogicDebugInfo{logic_layer=0x100000};
        var ford=new E.LogicDebugInfo{logic_layer=0x200000,path_connection_layer=1};
        var open=new E.LogicDebugInfo{path_connection_layer=1};
        Require(TeamEnclosure.NaturalBarrier(water) && !TeamEnclosure.NaturalBarrier(ford) &&
            !TeamEnclosure.NaturalBarrier(new E.LogicDebugInfo()),"A ford or unknown blockage became a permanent defense.");
        Require(TeamEnclosure.NaturalBarrier(new E.LogicDebugInfo{logic_layer=128,default_height_layer=80}) &&
            !TeamEnclosure.NaturalBarrier(new E.LogicDebugInfo{logic_layer=128,default_height_layer=80,path_connection_layer=1}),
            "A traversable slope was counted as a cliff.");
        Func<int,int,E.LogicDebugInfo> read=(x,y)=>x<=287?water:open;
        var plan=TeamEnclosure.Plan(home,new[]{far,third,second},far,buildings,read);
        Require(plan!=null && plan.Keeps.Count==3 && plan.NaturalTiles>=40 &&
            plan.Sites.All(p=>p.X>287),"Nearby allies did not share the riverbank.");
        var mine=plan.WorkFor(1,new[]{1,2}).ToArray();
        var theirs=plan.WorkFor(2,new[]{1,2}).ToArray();
        Require(mine.Length>0 && theirs.Length>0 && mine.Length+theirs.Length==plan.Sites.Count &&
            !mine.Intersect(theirs).Any(),"A shared site had zero or multiple builders.");
        Require(plan.Sites.Any(s=>s.KeepPost) && !plan.WorkFor(4,new[]{1,2}).Any(),"Keep defenses or seat filter failed.");
        // Pick the east wall away from the gate if the enemy-facing gate sits here.
        var blocked=plan.Sites.First(p=>p.Mapper==25 && p.X==352 && p.Y>290 && p.Y<330 &&
            Math.Abs(p.Y-plan.Sites[0].Y)>8);
        Func<int,int,E.LogicDebugInfo> occupied=(x,y)=>x==blocked.X && y==blocked.Y?
            new E.LogicDebugInfo{structure_layer=42}:read(x,y);
        Require(plan.TryBypass(blocked.X,blocked.Y,buildings,occupied) && !plan.Sites.Contains(blocked) &&
            plan.Sites.Any(s=>s.X>352),"The wall did not reconnect around new construction.");
        var dry=TeamEnclosure.Plan(home,new[]{second},far,buildings,(x,y)=>open);
        var corner=dry.Sites.First(p=>p.Mapper==25 && p.X==288 && p.Y==321);
        Require(dry.TryBypass(corner.X,corner.Y,buildings,(x,y)=>x==288 && y==321?
            new E.LogicDebugInfo{structure_layer=42}:open) && !dry.Sites.Contains(corner),"Blocked corner was left open.");
        Require(TeamEnclosure.Plan(home,new[]{far},far,buildings,read)==null,"A distant keep joined the enclosure.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckOrders()
    {
        byte[] native = { 1,0,0,0, 0,10, 1,0,0,0, 2,20, 1,0,0,0, 3,30, 255,255,255,255, 170 };
        var batch = OrderBatch.Pack(native);
        var delivered = new List<byte>();
        Action<int, byte[]> receive = (sender, bytes) => {
            Require(sender == 1, "Wrong sender");
            delivered.Add(bytes.Single());
        };
        OrderBatch.Dispatch(batch, 1, 3, receive);
        Require(delivered.SequenceEqual(new byte[]{10, 30}), "Incorrect broadcast or seat filtering.");
        delivered.Clear();
        bool rejected = false;
        try { OrderBatch.Dispatch(batch.Concat(new byte[]{1}).ToArray(), 1, 3, receive); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected && delivered.Count == 0, "Malformed batch was partially delivered.");
        Require(OrderBatch.Pack(new byte[]{255,255,255,255}).Length == 0, "Empty frame changed.");
        foreach (var invalid in new[] { new byte[]{1,0,0,0,9,1}, new byte[]{1,0,0,0,1},
                new byte[]{0,0,0,0,0}, new byte[OrderBatch.MaxBytes + 1] }) {
            rejected = false;
            try { OrderBatch.Validate(invalid); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "Invalid record was accepted.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckSimulation(string data, string work, string lordFolder)
    {
        string assets = Path.Combine(data, "StreamingAssets");
        var rules = OfflineSimulation.BeginSetup(assets, work);
        rules.peacetime = 5;
        rules.starting_goods_level = 1;
        rules.starting_gamespeed = 40;
        rules.autosave = 0;
        for (int i = 0; i < 8; i++) rules.start_keep_location_order[i] = i < 2 ? i : -10;
        E.setMultiplayerStartingData(rules);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1, "API probe", 0, true, -1);
        CustomLord.Register(2, 30, 0, Path.Combine(lordFolder, "The Iron Warden.lordjson"),
            Path.Combine(lordFolder, "Iron Gate.aivjson"));
        var loaded = OfflineSimulation.LoadMap(Path.Combine(assets, "Maps", "Border Patrol.map"), 1234);
        Require(loaded.mapSize == 400 && loaded.computer_register1 == 31, "Custom lord or map setup failed.");
        var simulation = OfflineSimulation.Start(1234);
        var board = new Battlefield();
        var actions = new PlayerOrders(1);
        CheckRecruitGuardrails(actions);
        var granary = BuildOption.Find("granary");
        PlayerEconomy first = null, last = null;
        Building localKeep = null;
        bool built = false, peace = false;
        for (int tick = 1; tick <= 600; tick++) {
            simulation.Step(-1, -1, delegate(E.PlayStateReturnData* hud, int* selection) {
                last = new PlayerEconomy(hud);
                if (first == null) first = last;
                int remaining;
                if (!peace && simulation.TryReadPeaceTimer(out remaining)) peace = remaining > 0;
                if (tick == 501) actions.OpenKeep(localKeep);
                if (tick == 502) actions.SetTax(localKeep, 3);
                if (tick == 506) actions.CloseKeep();
                if (tick % 40 != 0) return;
                var buildings = board.Buildings();
                var keep = buildings.First(b => b.Owner == 1 && b.Type >= 40 && b.Type <= 44);
                localKeep = keep;
                E.LogicDebugInfo tile;
                Require(!GameWorld.TryReadTile(800, 400, out tile) && GameWorld.TryReadTile(keep.X, keep.Y, out tile),
                    "Native tile bounds changed.");
                built = buildings.Any(b => b.Owner == 1 && b.Type == (int)granary.Structure);
                if (!built) actions.Build(granary, keep.X - 10 + tick / 120, keep.Y - 10);
            });
        }
        Require(first.Clock < last.Clock && last.Stock(Enums.Goods.STORED_WOOD_PLANKS) >= 0, "HUD snapshots invalid.");
        Require(last.TaxRate == 3, "Keep tax change was not applied.");
        Require(built && peace, "Missing granary or engine peace timer.");
        Require(board.Army(true).Any(u => u.Owner == 1 && u.Type == 55 && u.Health > 0 && u.MaxHealth >= u.Health),
            "Could not read the local lord's health.");
        var score = GameWorld.ReadScore();
        Require(score.time_lord_killed[1] == 0 && score.time_lord_killed[2] == 0, "Unexpected elimination.");
    }
}
