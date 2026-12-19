using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Crusader.Game;
using E = EngineInterface;

internal sealed class RecordingNativeOrderSink : INativeOrderSink
{
    internal readonly List<string> Calls = new List<string>();
    internal int NextGameActionResult = 190;
    internal int NextStartMapActionResult = 1;
    internal int NextMapActionResult = 7;

    public int GameAction(int action, int structureId, int value, int value2)
    {
        Calls.Add(String.Format("GameAction({0},{1},{2},{3})", action, structureId, value, value2));
        return NextGameActionResult;
    }

    public int StartMapAction(int mapper)
    {
        Calls.Add(String.Format("StartMapAction({0})", mapper));
        return NextStartMapActionResult;
    }

    public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
    {
        Calls.Add(String.Format("MapAction({0},{1},{2},{3},{4},{5},{6},{7})",
            mapper, x, y, brushSize, playerId, inGameNotMapEditor ? 1 : 0, constructingOnly ? 1 : 0, mouseState));
        return NextMapActionResult;
    }

    public void SetAppMode(int appMode, int appSubMode)
    {
        Calls.Add(String.Format("SetAppMode({0},{1})", appMode, appSubMode));
    }
}

internal static class PlayerOrdersChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: PlayerOrders typed dispatch, bounds/seat/slot validation, Captain ID constants, and end-to-end Captain routing verified.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        CheckDispatch();
        CheckValidation();
        Captain.CheckPlayerOrdersRouting();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void RequireThrows<TException>(Action action, RecordingNativeOrderSink sink, string label)
        where TException : Exception
    {
        int before = sink.Calls.Count;
        bool threw = false;
        try { action(); }
        catch (TException) { threw = true; }
        Require(threw, "Expected " + typeof(TException).Name + " for " + label);
        Require(sink.Calls.Count == before, "Rejected call emitted native actions for " + label);
    }

    private static void RequireCalls(RecordingNativeOrderSink sink, params string[] expected)
    {
        Require(sink.Calls.SequenceEqual(expected),
            "Unexpected native calls. Expected [" + String.Join("; ", expected) + "] got [" + String.Join("; ", sink.Calls) + "]");
        sink.Calls.Clear();
    }

    private static void CheckDispatch()
    {
        var sink = new RecordingNativeOrderSink();
        var orders = new PlayerOrders(2, sink);
        Require(orders.LocalSeat == 2, "LocalSeat mismatch.");

        orders.Build(BuildOption.Find("granary"), 310, 420);
        RequireCalls(sink,
            "StartMapAction(" + (int)Enums.eMappers.MAPPER_GRANARY + ")",
            "MapAction(" + (int)Enums.eMappers.MAPPER_GRANARY + ",310,420,0,2,1,0,1)");

        sink.NextMapActionResult = 42;
        Require(orders.RequestBuild(BuildOption.Find("orchard"), 312, 422) == 42, "RequestBuild did not return status.");
        RequireCalls(sink,
            "StartMapAction(" + (int)Enums.eMappers.MAPPER_APPLEFARM + ")",
            "MapAction(" + (int)Enums.eMappers.MAPPER_APPLEFARM + ",312,422,0,2,1,0,1)");

        orders.BeginMapTool(Enums.eMappers.MAPPER_WALL);
        RequireCalls(sink, "StartMapAction(" + (int)Enums.eMappers.MAPPER_WALL + ")");

        sink.NextMapActionResult = 9;
        Require(orders.StepMapTool(Enums.eMappers.MAPPER_WALL, 300, 301, 2, true) == 9, "StepMapTool return mismatch.");
        RequireCalls(sink, "MapAction(" + (int)Enums.eMappers.MAPPER_WALL + ",300,301,0,2,1,1,2)");

        orders.StepMapTool(Enums.eMappers.MAPPER_MOAT, 305, 306, 0);
        RequireCalls(sink, "MapAction(" + (int)Enums.eMappers.MAPPER_MOAT + ",305,306,0,2,1,0,0)");

        sink.NextMapActionResult = 13;
        Require(orders.PlaceMapTool(Enums.eMappers.MAPPER_BALLISTA, 350, 360) == 13, "PlaceMapTool return mismatch.");
        RequireCalls(sink,
            "StartMapAction(" + (int)Enums.eMappers.MAPPER_BALLISTA + ")",
            "MapAction(" + (int)Enums.eMappers.MAPPER_BALLISTA + ",350,360,0,2,1,0,1)");

        var cessPit = new Building { Id = 77, Owner = 2, Type = (int)Enums.eStructs.STRUCT_CESS_PIT, X = 320, Y = 330 };
        sink.NextMapActionResult = 1;
        Require(orders.DeleteBuilding(cessPit) == 1, "DeleteBuilding return mismatch.");
        Require(orders.DeleteBuilding(cessPit, 321, 331) == 1, "DeleteBuilding(x,y) return mismatch.");
        RequireCalls(sink,
            "StartMapAction(" + (int)Enums.eMappers.MAPPER_DELETE + ")",
            "MapAction(" + (int)Enums.eMappers.MAPPER_DELETE + ",320,330,0,2,1,0,1)",
            "StartMapAction(" + (int)Enums.eMappers.MAPPER_DELETE + ")",
            "MapAction(" + (int)Enums.eMappers.MAPPER_DELETE + ",321,331,0,2,1,0,1)");

        orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARCHER, 1);
        orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARAB_BOW, 5);
        orders.Recruit(Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER, 1000);
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.MakeTroop + ",1," + (int)Enums.eChimps.CHIMP_TYPE_ARCHER + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.MakeTroop + ",5," + (int)Enums.eChimps.CHIMP_TYPE_ARAB_BOW + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.MakeTroop + ",1000," + (int)Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER + ",0)");

        var trades = new List<string>();
        orders.TradeSubmitted = (good, isBuy) => trades.Add((isBuy ? "B:" : "S:") + (int)good);
        orders.Buy(Enums.Goods.STORED_WOOD_PLANKS);
        orders.Sell(Enums.Goods.STORED_STONE_BLOCKS);
        Require(trades.SequenceEqual(new[] { "B:2", "S:4" }), "TradeSubmitted observer mismatch.");
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.BuyGoods + ",0," + (int)Enums.Goods.STORED_WOOD_PLANKS + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.SellGoods + ",0," + (int)Enums.Goods.STORED_STONE_BLOCKS + ",0)");

        orders.SendAllyGoods(3, Enums.Goods.STORED_STONE_BLOCKS, 15);
        orders.RequestAllyGoods(3, Enums.Goods.STORED_FOOD_BREAD, 5);
        orders.RequestAllyDefense(3);
        orders.RequestAllyAttack(3, 5, 2);
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.Ally_SendGoods + ",3," + (int)Enums.Goods.STORED_STONE_BLOCKS + ",15)",
            "GameAction(" + (int)Enums.GameActionCommand.Ally_RequestGoods + ",3," + (int)Enums.Goods.STORED_FOOD_BREAD + ",5)",
            "GameAction(" + (int)Enums.GameActionCommand.Ally_Orders + ",11,3,0)",
            "GameAction(" + (int)Enums.GameActionCommand.Ally_Orders + ",2,3,5)");

        var gate = new Building { Id = 88, Owner = 2, Type = (int)Enums.eStructs.STRUCT_GATE_INNER };
        orders.SetGateOpen(gate, true);
        orders.SetGateOpen(gate, false);
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.GateHouseState + ",88," + (int)Enums.GameActionValues.OPEN_GATE + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.GateHouseState + ",88," + (int)Enums.GameActionValues.CLOSE_GATE + ",0)");

        orders.SetDrawbridgeRaised(92, true);
        orders.SetDrawbridgeRaised(92, false);
        var drawbridge = new Building { Id = 93, Owner = 2, Type = (int)Enums.eStructs.STRUCT_DRAWBRIDGE };
        orders.SetDrawbridgeRaised(drawbridge, true);
        orders.SetDrawbridgeRaised(drawbridge, false);
        RequireCalls(sink,
            "GameAction(1008,92,10,0)",
            "GameAction(1008,92,11,0)",
            "GameAction(1008,93,10,0)",
            "GameAction(1008,93,11,0)");

        orders.OpenBuilding(Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP, Enums.InBuildingModes.INSIDE_FLETCHERS_WORKSHOP);
        orders.CloseBuilding();
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.SelectBuildingType + "," + (int)Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP + ",0,0)",
            "SetAppMode(" + (int)Enums.AppModes.APP_MODE_IN_BUILDING + "," + (int)Enums.InBuildingModes.INSIDE_FLETCHERS_WORKSHOP + ")",
            "SetAppMode(" + (int)Enums.AppModes.APP_MODE_MAIN_GAME + ",0)");

        var keep = new Building { Id = 12, Owner = 2, Type = (int)Enums.eStructs.STRUCT_KEEP_ONE };
        orders.OpenKeep(keep);
        orders.SetTax(keep, 6);
        orders.CloseKeep();
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.SelectBuildingType + "," + (int)Enums.eStructs.STRUCT_KEEP_ONE + ",0,0)",
            "SetAppMode(" + (int)Enums.AppModes.APP_MODE_IN_BUILDING + "," + (int)Enums.InBuildingModes.INSIDE_KEEP + ")",
            "GameAction(" + (int)Enums.GameActionCommand.SetTaxRate + ",12,6,0)",
            "SetAppMode(" + (int)Enums.AppModes.APP_MODE_MAIN_GAME + ",0)");

        var granary = new Building { Id = 19, Owner = 2, Type = (int)Enums.eStructs.STRUCT_GRANARY };
        orders.SetRationing(granary, 3);
        orders.SetNextWeaponMade(42, Enums.Goods.STORED_CROSSBOWS);
        orders.CloseTroopsPanel();
        orders.SetTroopStance(Enums.eMappers.MAPPER_STANCE_STAND);
        orders.SetTroopStance(Enums.eMappers.MAPPER_STANCE_DEFENSIVE);
        orders.SetTroopStance(Enums.eMappers.MAPPER_STANCE_AGGRESSIVE);
        orders.RechargeSiegeAmmo();
        orders.OrderAttackHere();
        RequireCalls(sink,
            "GameAction(" + (int)Enums.GameActionCommand.SetRationing + ",19,3,0)",
            "GameAction(" + (int)Enums.GameActionCommand.SetNextWeaponMade + ",42," + (int)Enums.Goods.STORED_CROSSBOWS + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.CloseTroopsPanel + ",0,0,0)",
            "GameAction(" + (int)Enums.GameActionCommand.Troops_ChangeStance + ",-1," + (int)Enums.eMappers.MAPPER_STANCE_STAND + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.Troops_ChangeStance + ",-1," + (int)Enums.eMappers.MAPPER_STANCE_DEFENSIVE + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.Troops_ChangeStance + ",-1," + (int)Enums.eMappers.MAPPER_STANCE_AGGRESSIVE + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.AmmoRecharge + ",0,0,0)",
            "GameAction(" + (int)Enums.GameActionCommand.Troops_AttackHere + ",0,0,0)");

        var siegeCommands = new[] {
            Enums.GameActionCommand.EngBuild_Catapult,
            Enums.GameActionCommand.EngBuild_Trebuchet,
            Enums.GameActionCommand.EngBuild_SiegeTower,
            Enums.GameActionCommand.EngBuild_Shield,
            Enums.GameActionCommand.EngBuild_BatteringRam,
            Enums.GameActionCommand.EngBuild_ArabBallista
        };
        sink.NextGameActionResult = (int)Enums.eMappers.MAPPER_CATAPULT;
        foreach (var cmd in siegeCommands) {
            Require(orders.RequestSiegeBuild(cmd) == (int)Enums.eMappers.MAPPER_CATAPULT, "RequestSiegeBuild return mismatch.");
            RequireCalls(sink, "GameAction(" + (int)cmd + ",0,0,0)");
        }
    }

    private static void CheckValidation()
    {
        var sink = new RecordingNativeOrderSink();
        RequireThrows<ArgumentOutOfRangeException>(() => new PlayerOrders(0, sink), sink, "seat 0");
        RequireThrows<ArgumentOutOfRangeException>(() => new PlayerOrders(9, sink), sink, "seat 9");
        RequireThrows<ArgumentNullException>(() => new PlayerOrders(1, null), sink, "null sink");

        var orders = new PlayerOrders(2, sink);
        RequireThrows<ArgumentNullException>(() => orders.Build(null, 100, 100), sink, "null build option");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.BeginMapTool(Enums.eMappers.MAPPER_NULL), sink, "null mapper");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.BeginMapTool(Enums.eMappers.END_OF_MAPPERS), sink, "end mapper");
        foreach (var option in BuildOption.Catalog)
            Require(PlayerOrders.IsValidMapper(option.Mapper), "IsValidMapper rejected catalog mapper " + option.Mapper);
        foreach (var validMapper in new[] {
            Enums.eMappers.MAPPER_WALL, Enums.eMappers.MAPPER_STAIR, Enums.eMappers.MAPPER_MOAT,
            Enums.eMappers.MAPPER_TOWER1, Enums.eMappers.MAPPER_TOWER4, Enums.eMappers.MAPPER_TOWER5,
            Enums.eMappers.MAPPER_GATE_STONE1A, Enums.eMappers.MAPPER_GATE_STONE1B,
            Enums.eMappers.MAPPER_CATAPULT, Enums.eMappers.MAPPER_TREBUCHET, Enums.eMappers.MAPPER_SIEGE_TOWER,
            Enums.eMappers.MAPPER_BATTERING_RAM, Enums.eMappers.MAPPER_PORTABLE_SHIELD,
            Enums.eMappers.MAPPER_BALLISTA, Enums.eMappers.MAPPER_ARAB_BALLISTA
        })
            Require(PlayerOrders.IsValidMapper(validMapper), "IsValidMapper rejected valid mapper " + validMapper);
        foreach (int badMapper in new[] { -1, 0, 30, 67, 233, 248, 459, (int)Enums.eMappers.END_OF_MAPPERS, 999 }) {
            var hole = (Enums.eMappers)badMapper;
            Require(!PlayerOrders.IsValidMapper(hole), "IsValidMapper accepted invalid mapper " + badMapper);
            RequireThrows<ArgumentOutOfRangeException>(() => orders.BeginMapTool(hole), sink, "begin undefined mapper " + badMapper);
            RequireThrows<ArgumentOutOfRangeException>(() => orders.StepMapTool(hole, 100, 100, 1), sink, "step undefined mapper " + badMapper);
            RequireThrows<ArgumentOutOfRangeException>(() => orders.PlaceMapTool(hole, 100, 100), sink, "place undefined mapper " + badMapper);
        }
        RequireThrows<ArgumentOutOfRangeException>(() => orders.StepMapTool(Enums.eMappers.MAPPER_WALL, -1, 100, 0), sink, "negative x");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.StepMapTool(Enums.eMappers.MAPPER_WALL, 100, GameWorld.NativeWidth, 0), sink, "out of bounds y");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.StepMapTool(Enums.eMappers.MAPPER_WALL, 100, 100, -1), sink, "mouseState -1");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.StepMapTool(Enums.eMappers.MAPPER_WALL, 100, 100, 4), sink, "mouseState 4");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.PlaceMapTool(Enums.eMappers.MAPPER_WALL, GameWorld.NativeWidth, 10), sink, "place out of bounds");

        var delOwn = new Building { Id = 77, Owner = 2, Type = (int)Enums.eStructs.STRUCT_CESS_PIT, X = 320, Y = 330 };
        var delForeign = new Building { Id = 78, Owner = 1, Type = (int)Enums.eStructs.STRUCT_CESS_PIT, X = 320, Y = 330 };
        var delKeep = new Building { Id = 12, Owner = 2, Type = (int)Enums.eStructs.STRUCT_KEEP_ONE, X = 320, Y = 330 };
        var delBadSlot = new Building { Id = 0, Owner = 2, Type = (int)Enums.eStructs.STRUCT_CESS_PIT, X = 320, Y = 330 };
        RequireThrows<ArgumentException>(() => orders.DeleteBuilding(null), sink, "delete null building");
        RequireThrows<ArgumentException>(() => orders.DeleteBuilding(delForeign), sink, "delete foreign building");
        RequireThrows<ArgumentException>(() => orders.DeleteBuilding(delKeep), sink, "delete keep");
        RequireThrows<ArgumentException>(() => orders.DeleteBuilding(delBadSlot), sink, "delete slot 0");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.DeleteBuilding(delOwn, 326, 330), sink, "delete coord too far from building");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.DeleteBuilding(delOwn, -1, 330), sink, "delete coord out of bounds");

        RequireThrows<ArgumentOutOfRangeException>(() => orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARCHER, 2), sink, "recruit count 2");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.Recruit(Enums.eChimps.CHIMP_TYPE_PEASANT, 1), sink, "recruit peasant");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARAB_BALLISTA, 1), sink, "recruit arab ballista");
        foreach (int id in Enumerable.Range(22, 10).Concat(Enumerable.Range(70, 7)).Concat(Enumerable.Range(78, 8)))
            Require(PlayerOrders.IsRecruitable((Enums.eChimps)id), "IsRecruitable rejected valid troop ID: " + id);
        foreach (int id in new[] { -1, 0, 21, 32, 39, 40, 58, 59, 60, 61, 69, 77, 86 })
            Require(!PlayerOrders.IsRecruitable((Enums.eChimps)id), "IsRecruitable accepted invalid troop ID: " + id);
        Require(!PlayerOrders.IsRecruitable(Enums.eChimps.CHIMP_TYPE_ARAB_BALLISTA), "IsRecruitable accepted fire ballista (77).");
        foreach (int badCount in new[] { -1, 0, 2, 4, 6, 10, 999, 1001 })
            RequireThrows<ArgumentOutOfRangeException>(() => orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARCHER, badCount), sink, "recruit count " + badCount);
        foreach (int badTroop in new[] { 21, 32, 39, 40, 69, 77, 86 })
            foreach (int count in new[] { 1, 5, 1000 })
                RequireThrows<ArgumentOutOfRangeException>(() => orders.Recruit((Enums.eChimps)badTroop, count), sink, "recruit troop " + badTroop);

        RequireThrows<ArgumentOutOfRangeException>(() => orders.Buy(Enums.Goods.STORED_NULL), sink, "buy null good");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.Sell(Enums.Goods.Count), sink, "sell count good");

        RequireThrows<ArgumentException>(() => orders.SendAllyGoods(2, Enums.Goods.STORED_STONE_BLOCKS, 5), sink, "send self");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SendAllyGoods(0, Enums.Goods.STORED_STONE_BLOCKS, 5), sink, "send seat 0");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SendAllyGoods(3, Enums.Goods.STORED_STONE_BLOCKS, 0), sink, "send amount 0");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SendAllyGoods(3, Enums.Goods.STORED_NULL, 5), sink, "send null good");
        RequireThrows<ArgumentException>(() => orders.RequestAllyGoods(2, Enums.Goods.STORED_FOOD_BREAD, 5), sink, "request self");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.RequestAllyGoods(3, Enums.Goods.STORED_FOOD_BREAD, -1), sink, "request negative amount");
        RequireThrows<ArgumentException>(() => orders.RequestAllyDefense(2), sink, "defend self");
        RequireThrows<ArgumentException>(() => orders.RequestAllyAttack(2, 3, 1), sink, "attack self ally");
        RequireThrows<ArgumentException>(() => orders.RequestAllyAttack(3, 2, 1), sink, "attack self target");
        RequireThrows<ArgumentException>(() => orders.RequestAllyAttack(3, 3, 1), sink, "attack ally == target");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.RequestAllyAttack(3, 4, 0), sink, "attack slot 0");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.RequestAllyAttack(3, 4, 7), sink, "attack slot 7");

        var wrongOwnerGate = new Building { Id = 10, Owner = 1, Type = (int)Enums.eStructs.STRUCT_GATE_INNER };
        var notAGate = new Building { Id = 10, Owner = 2, Type = (int)Enums.eStructs.STRUCT_HOVEL };
        var badSlotGate = new Building { Id = Battlefield.MaxBuildingSlots, Owner = 2, Type = (int)Enums.eStructs.STRUCT_GATE_INNER };
        RequireThrows<ArgumentException>(() => orders.SetGateOpen(null, true), sink, "null gate");
        RequireThrows<ArgumentException>(() => orders.SetGateOpen(wrongOwnerGate, true), sink, "foreign gate");
        RequireThrows<ArgumentException>(() => orders.SetGateOpen(notAGate, true), sink, "non-gate");
        RequireThrows<ArgumentException>(() => orders.SetGateOpen(badSlotGate, true), sink, "bad slot gate");

        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetDrawbridgeRaised(0, true), sink, "drawbridge slot 0");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetDrawbridgeRaised(Battlefield.MaxBuildingSlots, false), sink, "drawbridge slot max");
        var wrongOwnerBridge = new Building { Id = 94, Owner = 1, Type = (int)Enums.eStructs.STRUCT_DRAWBRIDGE };
        var notABridge = new Building { Id = 94, Owner = 2, Type = (int)Enums.eStructs.STRUCT_GATE_INNER };
        var badSlotBridge = new Building { Id = Battlefield.MaxBuildingSlots, Owner = 2, Type = (int)Enums.eStructs.STRUCT_DRAWBRIDGE };
        RequireThrows<ArgumentException>(() => orders.SetDrawbridgeRaised(null, true), sink, "null drawbridge");
        RequireThrows<ArgumentException>(() => orders.SetDrawbridgeRaised(wrongOwnerBridge, true), sink, "foreign drawbridge");
        RequireThrows<ArgumentException>(() => orders.SetDrawbridgeRaised(notABridge, true), sink, "non-drawbridge");
        RequireThrows<ArgumentException>(() => orders.SetDrawbridgeRaised(badSlotBridge, false), sink, "bad slot drawbridge");

        RequireThrows<ArgumentOutOfRangeException>(() => orders.OpenBuilding(Enums.eStructs.STRUCT_NULL, Enums.InBuildingModes.INSIDE_KEEP), sink, "open null struct");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.OpenBuilding(Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP, Enums.InBuildingModes.INSIDE_NULL), sink, "open null mode");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.OpenBuilding((Enums.eStructs)9999, Enums.InBuildingModes.INSIDE_KEEP), sink, "open undefined struct");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.OpenBuilding(Enums.eStructs.STRUCT_FLETCHERS_WORKSHOP, (Enums.InBuildingModes)9999), sink, "open undefined mode");

        var keep = new Building { Id = 12, Owner = 2, Type = (int)Enums.eStructs.STRUCT_KEEP_ONE };
        var foreignKeep = new Building { Id = 12, Owner = 3, Type = (int)Enums.eStructs.STRUCT_KEEP_ONE };
        var nonKeep = new Building { Id = 12, Owner = 2, Type = (int)Enums.eStructs.STRUCT_HOVEL };
        RequireThrows<ArgumentException>(() => orders.OpenKeep(foreignKeep), sink, "open foreign keep");
        RequireThrows<ArgumentException>(() => orders.SetTax(nonKeep, 5), sink, "tax non-keep");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetTax(keep, -1), sink, "tax -1");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetTax(keep, 12), sink, "tax 12");

        var granary = new Building { Id = 19, Owner = 2, Type = (int)Enums.eStructs.STRUCT_GRANARY };
        var foreignGranary = new Building { Id = 19, Owner = 1, Type = (int)Enums.eStructs.STRUCT_GRANARY };
        RequireThrows<ArgumentException>(() => orders.SetRationing(null, 2), sink, "null granary");
        RequireThrows<ArgumentException>(() => orders.SetRationing(foreignGranary, 2), sink, "foreign granary");
        RequireThrows<ArgumentException>(() => orders.SetRationing(keep, 2), sink, "non-granary");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetRationing(granary, -1), sink, "rationing -1");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetRationing(granary, 5), sink, "rationing 5");

        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetNextWeaponMade(0, Enums.Goods.STORED_CROSSBOWS), sink, "weapon slot 0");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetNextWeaponMade(Battlefield.MaxBuildingSlots, Enums.Goods.STORED_CROSSBOWS), sink, "weapon slot max");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetNextWeaponMade(15, Enums.Goods.STORED_WOOD_PLANKS), sink, "non-weapon good");

        RequireThrows<ArgumentOutOfRangeException>(() => orders.SetTroopStance(Enums.eMappers.MAPPER_WALL), sink, "invalid stance");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.RequestSiegeBuild(Enums.GameActionCommand.MakeTroop), sink, "invalid siege build");
        RequireThrows<ArgumentOutOfRangeException>(() => orders.RequestSiegeBuild(Enums.GameActionCommand.Troops_AttackHere), sink, "attack here as siege build");
    }
}

public sealed unsafe partial class Captain
{
    private static void RequireEq(int actual, int expected, string name)
    {
        if (actual != expected)
            throw new Exception(name + " mismatch: expected " + expected + ", got " + actual);
    }

    internal static void CheckPlayerOrdersRouting()
    {
        // Confirm enum-backed Captain constants match the exact native game IDs.
        RequireEq(Hovel, 1, "Hovel");
        RequireEq(Woodcutter, 3, "Woodcutter");
        RequireEq(OxTether, 4, "OxTether");
        RequireEq(IronMine, 5, "IronMine");
        RequireEq(Hunter, 7, "Hunter");
        RequireEq(MercenaryPost, 8, "MercenaryPost");
        RequireEq(StoneBarracks, 9, "StoneBarracks");
        RequireEq(Stockpile, 10, "Stockpile");
        RequireEq(Armoury, 11, "Armoury");
        RequireEq(Fletcher, 12, "Fletcher");
        RequireEq(Blacksmith, 13, "Blacksmith");
        RequireEq(Poleturner, 14, "Poleturner");
        RequireEq(Armourer, 15, "Armourer");
        RequireEq(Tanner, 16, "Tanner");
        RequireEq(Bakery, 17, "Bakery");
        RequireEq(Brewer, 18, "Brewer");
        RequireEq(Granary, 19, "Granary");
        RequireEq(Quarry, 20, "Quarry");
        RequireEq(Inn, 22, "Inn");
        RequireEq(EngineersGuild, 24, "EngineersGuild");
        RequireEq(Market, 26, "Market");
        RequireEq(Well, 27, "Well");
        RequireEq(WheatFarm, 30, "WheatFarm");
        RequireEq(HopsFarm, 31, "HopsFarm");
        RequireEq(Orchard, 32, "Orchard");
        RequireEq(DairyFarm, 33, "DairyFarm");
        RequireEq(Mill, 34, "Mill");
        RequireEq(Chapel, 36, "Chapel");
        RequireEq(Church, 37, "Church");
        RequireEq(Cathedral, 38, "Cathedral");
        RequireEq(KeepMin, 40, "KeepMin");
        RequireEq(KeepMax, 44, "KeepMax");
        RequireEq(InnerGate, 46, "InnerGate");
        RequireEq(Drawbridge, 49, "Drawbridge");
        RequireEq(Campground, 55, "Campground");
        RequireEq(Gallows, 62, "Gallows");
        RequireEq(Stocks, 63, "Stocks");
        RequireEq(Maypole, 65, "Maypole");
        RequireEq(Garden, 66, "Garden");
        RequireEq(CessPit, 91, "CessPit");
        RequireEq(Dungeon, 94, "Dungeon");
        RequireEq(DunkingStool, 98, "DunkingStool");
        RequireEq(DancingBear, 103, "DancingBear");
        RequireEq(KeepDoorMin, 71, "KeepDoorMin");
        RequireEq(KeepDoorMax, 73, "KeepDoorMax");
        RequireEq(LookoutTower, 74, "LookoutTower");
        RequireEq(SquareTower, 77, "SquareTower");
        RequireEq(RoundTower, 78, "RoundTower");
        RequireEq(BedouinStockade, 108, "BedouinStockade");

        RequireEq(Peasant, 1, "Peasant");
        RequireEq(WoodcutterWorker, 3, "WoodcutterWorker");
        RequireEq(Archer, 22, "Archer");
        RequireEq(Crossbowman, 23, "Crossbowman");
        RequireEq(Spearman, 24, "Spearman");
        RequireEq(Pikeman, 25, "Pikeman");
        RequireEq(Maceman, 26, "Maceman");
        RequireEq(Swordsman, 27, "Swordsman");
        RequireEq(Knight, 28, "Knight");
        RequireEq(Ladderman, 29, "Ladderman");
        RequireEq(Engineer, 30, "Engineer");
        RequireEq(Miner1, 31, "Miner1");
        RequireEq(Miner2, 32, "Miner2");
        RequireEq(FieldCatapult, 39, "FieldCatapult");
        RequireEq(FieldTrebuchet, 40, "FieldTrebuchet");
        RequireEq(Mangonel, 41, "Mangonel");
        RequireEq(LordChimp, 55, "LordChimp");
        RequireEq(SiegeTowerUnit, 58, "SiegeTowerUnit");
        RequireEq(BatteringRam, 59, "BatteringRam");
        RequireEq(PortableShield, 60, "PortableShield");
        RequireEq(MountedBallista, 61, "MountedBallista");
        RequireEq(Bow, 70, "Bow");
        RequireEq(SupportSlave, 71, "SupportSlave");
        RequireEq(Sling, 72, "Sling");
        RequireEq(Assassin, 73, "Assassin");
        RequireEq(Horse, 74, "Horse");
        RequireEq(Sword, 75, "Sword");
        RequireEq(SupportFire, 76, "SupportFire");
        RequireEq(FireBallista, 77, "FireBallista");
        RequireEq(CamelLancer, 78, "CamelLancer");
        RequireEq(BedouinHealer, 79, "BedouinHealer");
        RequireEq(BedouinEunuch, 80, "BedouinEunuch");
        RequireEq(BedouinAmbusher, 81, "BedouinAmbusher");
        RequireEq(BedouinSkirmisher, 82, "BedouinSkirmisher");
        RequireEq(BedouinHeavyCamel, 83, "BedouinHeavyCamel");
        RequireEq(Sapper, 84, "Sapper");
        RequireEq(BedouinDemolisher, 85, "BedouinDemolisher");

        RequireEq(WallMapper, 25, "WallMapper");
        RequireEq(CrenelMapper, 26, "CrenelMapper");
        RequireEq(StairMapper, 27, "StairMapper");
        RequireEq(DrawbridgeMapper, 105, "DrawbridgeMapper");
        RequireEq(LookoutTowerMapper, 110, "LookoutTowerMapper");
        RequireEq(SquareTowerMapper, 113, "SquareTowerMapper");
        RequireEq(RoundTowerMapper, 114, "RoundTowerMapper");
        RequireEq(GateNorthSouthMapper, 144, "GateNorthSouthMapper");
        RequireEq(GateEastWestMapper, 145, "GateEastWestMapper");

        RequireEq(GoodWood, 2, "GoodWood");
        RequireEq(GoodStone, 4, "GoodStone");
        RequireEq(GoodIron, 6, "GoodIron");
        RequireEq(GoodWheat, 9, "GoodWheat");
        RequireEq(GoodBread, 10, "GoodBread");
        RequireEq(GoodCheese, 11, "GoodCheese");
        RequireEq(GoodMeat, 12, "GoodMeat");
        RequireEq(GoodFruit, 13, "GoodFruit");
        RequireEq(GoodAle, 14, "GoodAle");
        RequireEq(GoodFlour, 16, "GoodFlour");
        RequireEq(GoodBows, 17, "GoodBows");
        RequireEq(GoodCrossbows, 18, "GoodCrossbows");
        RequireEq(GoodSpears, 19, "GoodSpears");
        RequireEq(GoodPikes, 20, "GoodPikes");
        RequireEq(GoodLeatherArmour, 23, "GoodLeatherArmour");
        RequireEq(GoodMetalArmour, 24, "GoodMetalArmour");

        if (!IsKeep(KeepMin) || !IsKeep(KeepMax) || IsKeep(KeepMin - 1) || IsKeep(KeepMax + 1))
            throw new Exception("IsKeep predicate mismatch.");
        if (!IsKeepDoor(KeepDoorMin) || !IsKeepDoor(KeepDoorMax) || IsKeepDoor(KeepDoorMin - 1) || IsKeepDoor(KeepDoorMax + 1))
            throw new Exception("IsKeepDoor predicate mismatch.");
        if (!IsStoneGateMapper(GateNorthSouthMapper) || !IsStoneGateMapper(GateEastWestMapper) || IsStoneGateMapper(WallMapper))
            throw new Exception("IsStoneGateMapper predicate mismatch.");
        if (TowerStructureForMapper(LookoutTowerMapper) != LookoutTower ||
            TowerStructureForMapper(SquareTowerMapper) != SquareTower ||
            TowerStructureForMapper(RoundTowerMapper) != RoundTower)
            throw new Exception("TowerStructureForMapper mismatch.");
        if (FieldFighter(new Soldier { Type = FireBallista }) || !FieldFighter(new Soldier { Type = SupportFire }))
            throw new Exception("FieldFighter boundary mismatch.");
        if (UnitGoldCost(Enums.eChimps.CHIMP_TYPE_XBOWMAN) != 20 || UnitGoldCost(Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER) != 25)
            throw new Exception("UnitGoldCost mismatch.");

        // End-to-end Captain subsystem routing through injected PlayerOrders sink.
        var sink = new RecordingNativeOrderSink();
        var orders = new PlayerOrders(1, sink);
        var bot = new Captain(orders, "Warden", false, new[] { 3, 4 }, new[] { 2 });
        bot.frontierName = "The Copper Rider";
        bot.frontierLeader = true;
        bot.home = new Building { Id = 1, Owner = 1, Type = KeepMin, X = 300, Y = 300 };

        RequireEq(bot.WorkplaceSlots(Quarry), 3, "Quarry slots");
        RequireEq(bot.WorkplaceSlots(IronMine), 2, "IronMine slots");
        RequireEq(bot.WorkplaceSlots(Fletcher), 1, "Fletcher slots");
        RequireEq(bot.WorkplaceSlots(Chapel), 1, "Chapel slots");
        RequireEq(bot.WorkplaceSlots(Church), 1, "Church slots");
        RequireEq(bot.WorkplaceSlots(Cathedral), 1, "Cathedral slots");
        RequireEq(bot.WorkplaceSlots(CessPit), 0, "CessPit slots");
        RequireEq(bot.WorkplaceSlots(DancingBear), 0, "DancingBear slots");

        // 1. Allies: Gift, RequestGoods, InviteSiege
        bot.Gift(100, 2, GoodStone, 15);
        bot.RequestGoods(200, 2, GoodBread);
        var hud = new E.PlayStateReturnData();
        hud.lord_alive[2] = 1; // seat 3 alive
        hud.lord_alive[3] = 1; // seat 4 alive
        bot.InviteSiege(300, 4, new List<Building> { new Building { Id = 2, Owner = 2, Type = KeepMin, X = 340, Y = 300 } }, &hud);
        if (!sink.Calls.SequenceEqual(new[] {
            "GameAction(" + (int)Enums.GameActionCommand.Ally_SendGoods + ",2,4,15)",
            "GameAction(" + (int)Enums.GameActionCommand.Ally_RequestGoods + ",2,10,5)",
            "GameAction(" + (int)Enums.GameActionCommand.Ally_Orders + ",2,2,4)"
        })) throw new Exception("Ally routing mismatch: " + String.Join("; ", sink.Calls));
        sink.Calls.Clear();

        // 2. Castle: DrawWall 4-tick gesture
        bot.drawing = new Site { X = 315, Y = 316, Mapper = WallMapper };
        bot.drawPhase = 0;
        bot.MouseX = 315;
        bot.MouseY = 316;
        for (int i = 0; i < 4; i++) bot.DrawWall();
        if (bot.drawing != null || bot.MouseX != -1 || bot.MouseY != -1)
            throw new Exception("DrawWall did not complete cleanly.");
        if (!sink.Calls.SequenceEqual(new[] {
            "MapAction(25,315,316,0,1,1,1,0)",
            "MapAction(25,315,316,0,1,1,1,1)",
            "MapAction(25,315,316,0,1,1,1,2)",
            "MapAction(25,315,316,0,1,1,1,3)"
        })) throw new Exception("DrawWall routing mismatch: " + String.Join("; ", sink.Calls));
        sink.Calls.Clear();

        // 3. FrontierEconomy: CheckFletcher + RunWorkshopOrder
        var own = new List<Building> { new Building { Id = 55, Owner = 1, Type = Fletcher, X = 305, Y = 305 } };
        if (!bot.CheckFletcher(500, own, &hud))
            throw new Exception("CheckFletcher did not open workshop.");
        hud.in_structure_type = Fletcher;
        hud.in_structure = 55;
        hud.weapon_being_made_next = GoodBows;
        bot.RunWorkshopOrder(503, &hud);
        bot.RunWorkshopOrder(506, &hud);
        if (bot.workshopOpened != 0) throw new Exception("RunWorkshopOrder did not close workshop.");
        if (!sink.Calls.SequenceEqual(new[] {
            "GameAction(" + (int)Enums.GameActionCommand.SelectBuildingType + ",12,0,0)",
            "SetAppMode(" + (int)Enums.AppModes.APP_MODE_IN_BUILDING + "," + (int)Enums.InBuildingModes.INSIDE_FLETCHERS_WORKSHOP + ")",
            "GameAction(" + (int)Enums.GameActionCommand.SetNextWeaponMade + ",55,18,0)",
            "SetAppMode(" + (int)Enums.AppModes.APP_MODE_MAIN_GAME + ",0)"
        })) throw new Exception("Workshop routing mismatch: " + String.Join("; ", sink.Calls));
        sink.Calls.Clear();

        // 4. FrontierMoat: AdvanceFrontierMoat 4-tick gesture
        bot.markingMoat = new MoatCell { X = 325, Y = 326 };
        bot.moatMarkPhase = 0;
        for (int i = 0; i < 4; i++) {
            if (!bot.AdvanceFrontierMoat(600 + i)) throw new Exception("AdvanceFrontierMoat returned false mid-gesture.");
        }
        if (bot.markingMoat != null || bot.moatMarkPhase != 0 || bot.MouseX != -1 || bot.MouseY != -1)
            throw new Exception("AdvanceFrontierMoat did not reset cleanly.");
        if (!sink.Calls.SequenceEqual(new[] {
            "MapAction(106,325,326,0,1,1,0,0)",
            "MapAction(106,325,326,0,1,1,0,1)",
            "MapAction(106,325,326,0,1,1,0,2)",
            "MapAction(106,325,326,0,1,1,0,3)"
        })) throw new Exception("Moat routing mismatch: " + String.Join("; ", sink.Calls));
        sink.Calls.Clear();

        // 5. FrontierSiege: AdvanceSiegePlacement action phases through PlayerOrders
        bot.siegeCrew = new[] { 101, 102 };
        bot.placementTick = 700;
        bot.siegeX = 360;
        bot.siegeY = 365;
        bot.siegeBuild = Enums.GameActionCommand.Troops_AttackHere;
        bot.siegeRecharge = true;
        bot.AdvanceSiegePlacement(704, &hud);
        if (!sink.Calls.SequenceEqual(new[] {
            "GameAction(" + (int)Enums.GameActionCommand.Troops_ChangeStance + ",-1," + (int)Enums.eMappers.MAPPER_STANCE_STAND + ",0)",
            "GameAction(" + (int)Enums.GameActionCommand.AmmoRecharge + ",0,0,0)",
            "GameAction(" + (int)Enums.GameActionCommand.Troops_AttackHere + ",0,0,0)"
        })) throw new Exception("Siege attack-here routing mismatch: " + String.Join("; ", sink.Calls));
        sink.Calls.Clear();

        // Rejected/undefined native siege build mappers must clear pending placement for retry with zero map calls.
        foreach (int rejectedMapper in new[] { 0, 67, 248, (int)Enums.eMappers.END_OF_MAPPERS }) {
            sink.NextGameActionResult = rejectedMapper;
            bot.siegeCrew = new[] { 101, 102 };
            bot.siegeBuild = Enums.GameActionCommand.EngBuild_Catapult;
            bot.siegeRecharge = true;
            bot.placementTick = 750;
            bot.MouseX = 360;
            bot.MouseY = 365;
            if (!bot.AdvanceSiegePlacement(754, &hud))
                throw new Exception("Rejected siege mapper phase 4 did not consume tick for mapper " + rejectedMapper);
            if (bot.siegeCrew != null || bot.siegeMapper != Enums.eMappers.MAPPER_NULL || bot.siegeRecharge || bot.MouseX != -1 || bot.MouseY != -1)
                throw new Exception("Rejected siege mapper did not clear pending placement state for mapper " + rejectedMapper);
            if (bot.AdvanceSiegePlacement(756, &hud) || bot.AdvanceSiegePlacement(758, &hud) ||
                bot.AdvanceSiegePlacement(759, &hud) || bot.AdvanceSiegePlacement(760, &hud))
                throw new Exception("Cleared siege placement still executed later phases for mapper " + rejectedMapper);
            if (!sink.Calls.SequenceEqual(new[] {
                "GameAction(" + (int)Enums.GameActionCommand.EngBuild_Catapult + ",0,0,0)"
            })) throw new Exception("Rejected siege mapper emitted unexpected calls: " + String.Join("; ", sink.Calls));
            sink.Calls.Clear();
        }

        // Valid siege retry still emits the unchanged placement sequence.
        sink.NextGameActionResult = (int)Enums.eMappers.MAPPER_CATAPULT;
        bot.siegeCrew = new[] { 101, 102 };
        bot.siegeBuild = Enums.GameActionCommand.EngBuild_Catapult;
        bot.placementTick = 800;
        bot.AdvanceSiegePlacement(804, &hud);
        bot.AdvanceSiegePlacement(806, &hud);
        bot.AdvanceSiegePlacement(808, &hud);
        bot.AdvanceSiegePlacement(809, &hud);
        bot.AdvanceSiegePlacement(810, &hud);
        bot.AdvanceSiegePlacement(813, &hud);
        if (bot.siegeCrew != null || bot.siegeMapper != Enums.eMappers.MAPPER_NULL || bot.MouseX != -1 || bot.MouseY != -1)
            throw new Exception("Completed siege build did not reset placement state.");
        if (!sink.Calls.SequenceEqual(new[] {
            "GameAction(" + (int)Enums.GameActionCommand.EngBuild_Catapult + ",0,0,0)",
            "StartMapAction(190)",
            "MapAction(190,360,365,0,1,1,0,1)",
            "MapAction(190,360,365,0,1,1,0,2)",
            "MapAction(190,360,365,0,1,1,0,3)"
        })) throw new Exception("Siege build routing mismatch: " + String.Join("; ", sink.Calls));
        sink.Calls.Clear();
    }
}
