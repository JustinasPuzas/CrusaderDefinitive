using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

namespace Crusader.Game
{
    public sealed class PlayerOrders { internal Action<Enums.Goods,bool> TradeSubmitted; }
    public static unsafe class GameWorld
    {
        public static E.multiplayer_stats_export ReadScore()
        {
            var score = new E.multiplayer_stats_export();
            score.iron_produced[4] = 18;
            return score;
        }
    }
}

public sealed unsafe partial class Captain
{
    private readonly bool recordMatch = true, replayWorldPublisher = true;
    private readonly int seat = 2;
    private readonly PlayerOrders playerOrders = new PlayerOrders();
    private readonly SortedDictionary<int,string> replayNames =
        new SortedDictionary<int,string> { { 2, "Copper" }, { 4, "Orchard" } };

    public static void Main()
    {
        var c = new Captain();
        var h = new E.PlayStateReturnData();
        h.game_time = 1; h.gold = 100; h.total_food = 60; h.resources[10] = 60; h.resources[4] = 40;
        h.tax_popularity = -50; h.upcoming_total_popularity = 50;
        h.trade_buy_amounts[4] = 5; h.trade_buy_costs[4] = 25;
        h.trade_sell_amounts[4] = 5; h.trade_sell_costs[4] = 10;
        c.ObserveReplayEconomy(&h);
        c.playerOrders.TradeSubmitted((Enums.Goods)4, true);
        h.game_time++; h.resources[4] += 5; h.gold -= 25; c.ObserveReplayEconomy(&h);
        c.playerOrders.TradeSubmitted((Enums.Goods)4, false);
        h.game_time++; h.resources[4] -= 5; h.gold += 10; c.ObserveReplayEconomy(&h);
        c.playerOrders.TradeSubmitted((Enums.Goods)4, true);
        for (int i = 0; i < 16; i++) { h.game_time++; c.ObserveReplayEconomy(&h); }
        c.playerOrders.TradeSubmitted((Enums.Goods)4, false);
        c.playerOrders.TradeSubmitted((Enums.Goods)4, true);
        h.game_time++; c.ObserveReplayEconomy(&h);
        c.RecordReplayGift(4, 10, 15);
        h.game_time++; h.resources[10] -= 15; h.total_food -= 15; c.ObserveReplayEconomy(&h);
        h.game_time++; c.ObserveReplayEconomy(&h);
        c.playerOrders.TradeSubmitted((Enums.Goods)4, true);
        h.game_time++; h.month++; h.resources[4] += 5; h.gold -= 25; c.ObserveReplayEconomy(&h);
        h.game_time++; h.resources[4] += 5; c.ObserveReplayEconomy(&h, true);
        c.ObserveReplayEconomy(&h, true);
        // Reproduce the real settlement pattern. The treasury receives unrelated
        // income twice before the buy clears eight game ticks after submission.
        c.playerOrders.TradeSubmitted((Enums.Goods)4, true);
        for (int i = 1; i <= 8; i++)
        {
            h.game_time++;
            if (i == 3 || i == 7) h.gold += 100;
            if (i == 8) { h.resources[4] += 5; h.gold -= 25; }
            c.ObserveReplayEconomy(&h, i == 8);
        }
        Console.WriteLine(new JavaScriptSerializer().Serialize(c.ReplayEconomyPayload()));
    }
}
