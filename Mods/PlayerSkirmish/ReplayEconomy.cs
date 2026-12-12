using System;
using System.Collections.Generic;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private const int EconomyGoods = (int)Enums.Goods.Count;
    private const int EconomySampleInterval = 120;
    // Native orders are queued. In the matched Steam-helper trace the purchase
    // arrived eight advancing ticks later and the sale arrived ten ticks later.
    private const int TradeObservationWindow = 16;
    private readonly List<object> economySamples = new List<object>();
    private readonly List<object> publicEconomySamples = new List<object>();
    private readonly List<object> economyLedger = new List<object>();
    private readonly List<ReplayTrade> pendingTrades = new List<ReplayTrade>();
    private readonly int[] priorStocks = new int[EconomyGoods];
    private readonly int[] buyAmounts = new int[EconomyGoods], sellAmounts = new int[EconomyGoods];
    private readonly int[] buyPrices = new int[EconomyGoods], sellPrices = new int[EconomyGoods];
    private int economyClock = -1, sampleClock = -1, economyGold, economyMonth, economyYear, economyTax;
    private long observedGoldIn, observedGoldOut, observedFoodIn, observedFoodOut;
    private int priorFood;
    private bool economyFailed;

    private sealed class ReplayTrade
    {
        internal string Kind;
        internal int Issued, Good, OtherSeat, Quantity, QuotedGold;
    }

    private void RecordReplayGift(int otherSeat, int good, int quantity)
    {
        if (economyClock < 0 || good <= 0 || good >= EconomyGoods) return;
        QueueReplayTrade("transfer", good, otherSeat, quantity, 0);
    }

    private void RecordMarketOrder(Enums.Goods goodType, bool buy)
    {
        int good = (int)goodType;
        QueueReplayTrade(buy ? "buy" : "sell", good, 0,
            buy ? buyAmounts[good] : sellAmounts[good], buy ? -buyPrices[good] : sellPrices[good]);
    }

    private void QueueReplayTrade(string kind, int good, int otherSeat, int quantity, int quote)
    {
        pendingTrades.Add(new ReplayTrade { Kind = kind, Good = good, OtherSeat = otherSeat,
            Issued = economyClock, Quantity = quantity, QuotedGold = quote });
    }

    private object TradeEvidence(ReplayTrade trade, int tick, string status, int? quantity, int? gold)
    {
        return new { tick, issuedTick = trade.Issued, seat, otherSeat = trade.OtherSeat, kind = trade.Kind,
            good = trade.Good, requestedQuantity = trade.Quantity, quotedGoldDelta = trade.QuotedGold,
            quantity, goldDelta = gold, status };
    }

    private int PendingGoldDebits(int clock)
    {
        int debits = 0;
        for (int i = 0; i < pendingTrades.Count; i++)
        {
            ReplayTrade trade = pendingTrades[i];
            if (trade.Issued <= clock && clock - trade.Issued <= TradeObservationWindow && trade.QuotedGold < 0)
                debits += -trade.QuotedGold;
        }
        foreach (var request in settlementRequests.Values)
        {
            if (clock <= request.Expires && request.GoldCost > 0)
                debits += request.GoldCost;
        }
        debits += PendingHireGoldDebit(clock);
        return debits;
    }

    // Corroborate orders settling on the same continuous frame:
    // - Every stock-matching market order (including duplicate same-good orders) remains a
    //   competing explanation in the gold-sum attribution, choosing at most one order per good.
    //   Market orders are credited only when a unique non-empty combination sums to goldDelta
    //   and no chosen good has a competing stock-matching transfer.
    // - Transfers (which move no gold) are corroborated when unambiguous for their good and no
    //   gold-compatible market assignment uses that good (if goldDelta != 0 has zero compatible
    //   market explanations or exceeds the search cap, all pending market goods stay conservative).
    private static List<ReplayTrade> MatchSettledReplayTrades(IList<ReplayTrade> pending,
        int clock, bool continuous, bool monthChanged, int goldDelta, Func<int, int> stockDelta)
    {
        var settled = new List<ReplayTrade>();
        if (!continuous || monthChanged || pending == null || pending.Count == 0) return settled;

        var marketByGood = new Dictionary<int, List<ReplayTrade>>();
        var transferByGood = new Dictionary<int, List<ReplayTrade>>();
        int totalMarketCandidates = 0;
        for (int i = 0; i < pending.Count; i++)
        {
            ReplayTrade trade = pending[i];
            if (clock - trade.Issued > TradeObservationWindow || trade.Quantity <= 0) continue;
            int expectedStock = trade.Kind == "buy" ? trade.Quantity : -trade.Quantity;
            if (stockDelta(trade.Good) != expectedStock) continue;
            if (trade.Kind == "transfer")
            {
                List<ReplayTrade> group;
                if (!transferByGood.TryGetValue(trade.Good, out group))
                    transferByGood[trade.Good] = group = new List<ReplayTrade>();
                group.Add(trade);
            }
            else if (trade.QuotedGold != 0)
            {
                List<ReplayTrade> group;
                if (!marketByGood.TryGetValue(trade.Good, out group))
                    marketByGood[trade.Good] = group = new List<ReplayTrade>();
                group.Add(trade);
                totalMarketCandidates++;
            }
        }

        int marketMatches = 0;
        List<ReplayTrade> winningMarket = null;
        var marketUsedGoods = new HashSet<int>();
        if (marketByGood.Count > 0 && totalMarketCandidates <= 12)
        {
            var groups = new List<List<ReplayTrade>>(marketByGood.Values);
            var current = new List<ReplayTrade>(groups.Count);
            SearchMarketSettlements(groups, 0, 0, goldDelta, current, ref marketMatches, ref winningMarket, marketUsedGoods);
            if (goldDelta != 0 && marketMatches == 0)
                marketUsedGoods.UnionWith(marketByGood.Keys);
        }
        else if (marketByGood.Count > 0)
        {
            marketMatches = 2;
            marketUsedGoods.UnionWith(marketByGood.Keys);
        }

        if (marketMatches == 1 && winningMarket != null)
        {
            bool conflict = false;
            for (int i = 0; i < winningMarket.Count; i++)
                if (transferByGood.ContainsKey(winningMarket[i].Good)) { conflict = true; break; }
            if (!conflict)
                for (int i = 0; i < winningMarket.Count; i++)
                    settled.Add(winningMarket[i]);
        }

        foreach (var entry in transferByGood)
        {
            if (entry.Value.Count == 1 && !marketUsedGoods.Contains(entry.Key))
                settled.Add(entry.Value[0]);
        }

        return settled;
    }

    private static void SearchMarketSettlements(List<List<ReplayTrade>> groups, int index,
        int sum, int goldDelta, List<ReplayTrade> current, ref int matches,
        ref List<ReplayTrade> winning, HashSet<int> usedGoods)
    {
        if (index == groups.Count)
        {
            if (current.Count > 0 && sum == goldDelta)
            {
                matches++;
                if (matches == 1) winning = new List<ReplayTrade>(current);
                for (int i = 0; i < current.Count; i++) usedGoods.Add(current[i].Good);
            }
            return;
        }
        SearchMarketSettlements(groups, index + 1, sum, goldDelta, current, ref matches, ref winning, usedGoods);
        var group = groups[index];
        for (int i = 0; i < group.Count; i++)
        {
            current.Add(group[i]);
            SearchMarketSettlements(groups, index + 1, sum + group[i].QuotedGold, goldDelta,
                current, ref matches, ref winning, usedGoods);
            current.RemoveAt(current.Count - 1);
        }
    }

    // Compare adjacent observations at settlement. Income can arrive between
    // submission and settlement. Distinct-good orders settling on one frame are
    // corroborated only when their stock deltas and aggregate gold quote match uniquely.
    private void SettleReplayOrders(E.PlayStateReturnData* hud, bool monthChanged)
    {
        if (pendingTrades.Count == 0) return;
        bool continuous = hud->game_time == economyClock + 1;
        int goldDelta = hud->gold - economyGold;
        var settled = MatchSettledReplayTrades(pendingTrades, hud->game_time, continuous, monthChanged,
            goldDelta, good => hud->resources[good] - priorStocks[good]);
        for (int i = 0; i < settled.Count; i++)
        {
            ReplayTrade match = settled[i];
            bool gift = match.Kind == "transfer";
            if (match.Kind == "buy" && frontierName != null) ObserveProvisionPurchase(match.Good, hud->game_time);
            if (recordMatch && !economyFailed)
                economyLedger.Add(TradeEvidence(match, hud->game_time, gift ? "dispatched" : "observed",
                    Math.Abs(hud->resources[match.Good] - priorStocks[match.Good]), gift ? (int?)null : match.QuotedGold));
            pendingTrades.Remove(match);
        }
        for (int i = 0; i < pendingTrades.Count;)
        {
            ReplayTrade trade = pendingTrades[i];
            if (continuous && !monthChanged && hud->game_time - trade.Issued < TradeObservationWindow) { i++; continue; }
            if (recordMatch && !economyFailed) economyLedger.Add(TradeEvidence(trade, trade.Issued, "requested", null, null));
            pendingTrades.RemoveAt(i);
        }
    }

    internal void ObserveReplayEconomy(E.PlayStateReturnData* hud, bool forceSample = false)
    {
        if ((!recordMatch && frontierName==null) || hud == null) return;
        bool first = economyClock < 0;
        int clock = hud->game_time;
        if (clock < economyClock || (clock == economyClock && (!forceSample || clock == sampleClock || economyFailed))) return;
        bool monthChanged = !first && (economyMonth != hud->month || economyYear != hud->year);
        bool taxChanged = !first && economyTax != hud->tax_rate;
        if (clock != economyClock)
        {
            if (first) playerOrders.TradeSubmitted = RecordMarketOrder;
            else
            {
                int goldDelta = hud->gold - economyGold;
                int foodDelta = hud->total_food - priorFood;
                observedGoldIn += Math.Max(0, goldDelta);
                observedGoldOut += Math.Max(0, -goldDelta);
                observedFoodIn += Math.Max(0, foodDelta);
                observedFoodOut += Math.Max(0, -foodDelta);
                SettleReplayOrders(hud, monthChanged);
            }
            for (int i = 0; i < EconomyGoods; i++)
            {
                priorStocks[i] = hud->resources[i];
                buyAmounts[i] = hud->trade_buy_amounts[i];
                sellAmounts[i] = hud->trade_sell_amounts[i];
                buyPrices[i] = hud->trade_buy_costs[i];
                sellPrices[i] = hud->trade_sell_costs[i];
            }
            economyClock = clock;
            economyGold = hud->gold;
            priorFood = hud->total_food;
            economyMonth = hud->month;
            economyYear = hud->year;
            economyTax = hud->tax_rate;
        }
        if (!recordMatch || economyFailed || !first && !forceSample && !monthChanged && !taxChanged && clock - sampleClock < EconomySampleInterval) return;
        try
        {
            var score = GameWorld.ReadScore();
            var counters = ReplayCounters(&score, seat);
            economySamples.Add(new { tick = clock, seat, year = economyYear, month = economyMonth,
                gold = economyGold, food = priorFood, population = hud->population, housing = hud->housing_cap,
                idle = hud->peasants_available_for_troops, popularity = hud->popularity,
                upcomingPopularity = hud->upcoming_total_popularity / 25.0, factors = PopularityFactors(hud),
                taxRate = economyTax, taxAmount = (int)hud->tax_amount, rations = hud->rationing,
                stocks = (int[])priorStocks.Clone(), counters, observedGoldIn, observedGoldOut,
                observedFoodIn, observedFoodOut });
            if (replayWorldPublisher)
                foreach (int id in replayNames.Keys)
                    if (id != seat && id >= 1 && id <= 8)
                        publicEconomySamples.Add(new { tick = clock, seat = id, year = economyYear,
                            month = economyMonth, counters = ReplayCounters(&score, id) });
            sampleClock = clock;
        }
        catch (Exception error)
        {
            economyFailed = true;
            Console.Error.WriteLine("Economy recording stopped: " + error.Message);
        }
    }

    private static object ReplayCounters(E.multiplayer_stats_export* score, int id)
    {
        return new { goldAcquired = score->gold_acquired[id], foodProduced = score->food_produced[id],
            woodProduced = score->wood_produced[id], stoneProduced = score->stone_produced[id],
            ironProduced = score->iron_produced[id], pitchProduced = score->pitch_produced[id],
            weaponsProduced = score->weapons_produced[id] };
    }

    // Food's total overlaps rationing and food variety. Keep the independent components
    // visible alongside the game's authoritative total instead of summing them again.
    private static object PopularityFactors(E.PlayStateReturnData* h)
    {
        return new { tax = h->tax_popularity / 25.0, rationing = h->rationing_popularity / 25.0,
            foodVariety = h->foodsEaten_popularity / 25.0, foodTotal = h->food_popularity / 25.0,
            inn = h->inn_coverage_popularity / 25.0, overcrowding = h->overcrowding_popularity / 25.0,
            fear = h->fearFactor_popularity / 25.0, religion = h->religion_popularity / 25.0,
            blessed = h->blessed_popularity / 25.0, fairs = h->fairs_popularity / 25.0,
            plague = h->plague_popularity / 25.0, wolves = h->wolves_popularity / 25.0,
            bandits = h->bandits_popularity / 25.0, fire = h->fire_popularity / 25.0,
            marriage = h->marriage_popularity / 25.0, jester = h->jester_popularity / 25.0 };
    }

    internal object ReplayEconomyPayload()
    {
        var goods = new Dictionary<string,string>();
        for (int i = 1; i < EconomyGoods; i++)
            goods.Add(i.ToString(), ((Enums.Goods)i).ToString().Replace("STORED_", "").Replace("_", " ").ToLowerInvariant());
        var ledger = new List<object>(economyLedger);
        foreach (ReplayTrade trade in pendingTrades)
            ledger.Add(TradeEvidence(trade, trade.Issued, "requested", null, null));
        return new { goods, samples = economySamples.ToArray(), publicSamples = publicEconomySamples.ToArray(),
            ledger = ledger.ToArray(), incomplete = economyFailed };
    }
}
