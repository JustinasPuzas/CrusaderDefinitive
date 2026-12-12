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
        if (economyClock < 0 || economyFailed || good <= 0 || good >= EconomyGoods) return;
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

    // Corroborate one or more distinct-good orders settling on the same continuous frame:
    // each matched order must be the sole matching pending order for its good on this frame,
    // and matched market orders must form the unique non-empty subset whose quoted gold deltas
    // sum to the exact frame gold delta (preventing ambiguity and double-counting).
    private static List<ReplayTrade> MatchSettledReplayTrades(IList<ReplayTrade> pending,
        int clock, bool continuous, bool monthChanged, int goldDelta, Func<int, int> stockDelta)
    {
        var settled = new List<ReplayTrade>();
        if (!continuous || monthChanged || pending == null || pending.Count == 0) return settled;

        var byGood = new Dictionary<int, List<ReplayTrade>>();
        for (int i = 0; i < pending.Count; i++)
        {
            ReplayTrade trade = pending[i];
            if (clock - trade.Issued > TradeObservationWindow || trade.Quantity <= 0) continue;
            int expectedStock = trade.Kind == "buy" ? trade.Quantity : -trade.Quantity;
            if (stockDelta(trade.Good) != expectedStock) continue;
            if (trade.Kind != "transfer" && trade.QuotedGold == 0) continue;
            List<ReplayTrade> group;
            if (!byGood.TryGetValue(trade.Good, out group)) byGood[trade.Good] = group = new List<ReplayTrade>();
            group.Add(trade);
        }

        var marketCandidates = new List<ReplayTrade>();
        var transferCandidates = new List<ReplayTrade>();
        foreach (var group in byGood.Values)
        {
            if (group.Count != 1) continue;
            ReplayTrade trade = group[0];
            if (trade.Kind == "transfer") transferCandidates.Add(trade);
            else marketCandidates.Add(trade);
        }

        if (marketCandidates.Count > 0 && marketCandidates.Count <= 12)
        {
            int limit = 1 << marketCandidates.Count;
            int winningMask = 0, matches = 0;
            for (int mask = 1; mask < limit; mask++)
            {
                int sum = 0;
                for (int bit = 0; bit < marketCandidates.Count; bit++)
                    if ((mask & (1 << bit)) != 0) sum += marketCandidates[bit].QuotedGold;
                if (sum == goldDelta)
                {
                    winningMask = mask;
                    matches++;
                    if (matches > 1) break;
                }
            }
            if (matches == 1)
            {
                for (int bit = 0; bit < marketCandidates.Count; bit++)
                    if ((winningMask & (1 << bit)) != 0) settled.Add(marketCandidates[bit]);
            }
        }

        if (settled.Count == 0 && marketCandidates.Count == 0 && transferCandidates.Count == 1)
            settled.Add(transferCandidates[0]);

        return settled;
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
            if (recordMatch)
                economyLedger.Add(TradeEvidence(match, hud->game_time, gift ? "dispatched" : "observed",
                    Math.Abs(hud->resources[match.Good] - priorStocks[match.Good]), gift ? (int?)null : match.QuotedGold));
            pendingTrades.Remove(match);
        }
        for (int i = 0; i < pendingTrades.Count;)
        {
            ReplayTrade trade = pendingTrades[i];
            if (continuous && !monthChanged && hud->game_time - trade.Issued < TradeObservationWindow) { i++; continue; }
            if (recordMatch) economyLedger.Add(TradeEvidence(trade, trade.Issued, "requested", null, null));
            pendingTrades.RemoveAt(i);
        }
    }

    internal void ObserveReplayEconomy(E.PlayStateReturnData* hud, bool forceSample = false)
    {
        if ((!recordMatch && frontierName==null) || economyFailed || hud == null) return;
        try
        {
            bool first = economyClock < 0;
            int clock = hud->game_time;
            if (clock < economyClock || (clock == economyClock && (!forceSample || clock == sampleClock))) return;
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
            if (!recordMatch || !first && !forceSample && !monthChanged && !taxChanged && clock - sampleClock < EconomySampleInterval) return;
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
            playerOrders.TradeSubmitted = null;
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
