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
        CheckOrders();
        CheckSimulation(data, args[1], args[2]);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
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
