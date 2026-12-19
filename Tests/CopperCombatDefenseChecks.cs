using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class CopperCombatDefenseChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Copper combat/defense checks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckCopperCombatDefense(); }
}

public sealed unsafe partial class Captain
{
    private sealed class RecordingOrderSink : INativeOrderSink
    {
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.MakeTroop) Recruited.Add((Enums.eChimps)value);
            else if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckCopperCombatDefense()
    {
        CheckPostPeaceRaidRecruitmentUnblocked();
        CheckHeavyMeleeScreenAndHorseArcherRecruitment();
        CheckProtectFrontierLordSafeWithdrawal();
        CheckTradeFrontierStoneOrchardThresholds();
        CheckTradeFrontierStoneQuarryOpeningCap();
    }

    private static void CheckPostPeaceRaidRecruitmentUnblocked()
    {
        // Trial 6b59cc8d reproduction: raids stalled Copper's orchards after 84,361,
        // foodServed went false at 87,101, cash was pinned at 160..271g, yet 17..25 idle
        // peasants and 20..24 crossbows+leather sat unused in the armoury.
        RecordingOrderSink sink;
        var cap = CreateCombatCaptain("The Copper Rider", out sink);
        cap.SetPeaceMinutes(30);
        cap.peaceActive = false;
        cap.peaceEndTick = 72000;
        cap.firstRegularHireObserved = true;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Stockpile] = 1;
        cap.counts[MercenaryPost] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[Woodcutter] = 4;
        cap.counts[Orchard] = 8;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(80000, 100, true);
        cap.timberOutput.Observe(86000, 110, true); // fresh timber
        cap.foodOutput.Observe(80000, 80, true);
        cap.foodOutput.Observe(84000, 84, true); // stalled by 87,101 due to raids
        cap.frontierRoster[Crossbowman] = 12; // already at baseline HomeDefenders(12)==12
        cap.frontierThreat = 3;
        cap.closeWorkforceThreat = 0;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 87110;
        hud.gold = 180;
        hud.population = 56;
        hud.total_food = 30;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodCrossbows] = 24;
        hud.resources[GoodLeatherArmour] = 24;
        hud.peasants_available_for_troops = 20;
        hud.trade_buy_costs[GoodBread] = 40;

        CheckCombat(!cap.FrontierFoodServed(&hud), "precondition: foodServed is false under raid food disruption");
        hud.gold = 140; // below 80+80 for Sword/Horse, above 80+20 for stocked Crossbowman
        cap.RecruitFrontier(87110, &hud);
        CheckCombat(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "unblock stocked-crossbow defensive recruitment when foodServed is false and cash is 140g");

        // Even during a raid lull (frontierThreat == 0), post-opening Copper with 20 idle peasants
        // and stocked crossbows must not freeze recruitment at 12 crossbows.
        sink.Recruited.Clear();
        cap.frontierThreat = 0;
        cap.nextFrontierHire = 0;
        hud.game_time = 87200;
        hud.gold = 140;
        cap.RecruitFrontier(87200, &hud);
        CheckCombat(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "keep hiring stocked crossbows in raid lulls when idle peasants and armoury stock are available");

        // Regular path with foodServed == true, food < 40 (225g reserve), and CopperPaidSupplyReserve (200g)
        // at gold = 210 must still hire defensive troops after opening hire.
        sink.Recruited.Clear();
        cap.previousFoodBuy = 86500;
        cap.lastFoodBuy = 87000;
        cap.nextFrontierHire = 0;
        hud.game_time = 87300;
        hud.gold = 210;
        hud.population = 35;
        hud.total_food = 35;
        CheckCombat(cap.FrontierFoodServed(&hud) && cap.CopperPaidSupplyActive(&hud),
            "precondition: foodServed true via paid supply with food < 40 and paidSupplyActive");
        cap.RecruitFrontier(87300, &hud);
        CheckCombat(sink.Recruited.Count == 1 &&
            (sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN || sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN),
            "unblock defensive recruitment when food<40 and paid-supply reserves pin cash at 210g");

        // QA Finding 1: Disrupted food service (MayHireRegular == false) at 235g, 35 food, 20 idle peasants,
        // MercenaryPost, and sustained stocked crossbows must still build Copper's mixed composition.
        // Run A: existing 4-sword screen across 10 opportunities -> must hire Horse Archers alongside Crossbowmen.
        RecordingOrderSink mixSinkA;
        var capMixA = CreateCombatCaptain("The Copper Rider", out mixSinkA);
        capMixA.SetPeaceMinutes(30); capMixA.peaceActive = false; capMixA.firstRegularHireObserved = true;
        capMixA.counts[Granary] = 1; capMixA.counts[Market] = 1; capMixA.counts[Stockpile] = 1;
        capMixA.counts[MercenaryPost] = 1; capMixA.counts[StoneBarracks] = 1; capMixA.counts[Armoury] = 1;
        capMixA.workforce.Observe(Woodcutter, 0, 1, 1); capMixA.workforce.Observe(Orchard, 0, 1, 1);
        capMixA.timberOutput.Observe(80000, 100, true); capMixA.timberOutput.Observe(86000, 110, true);
        capMixA.foodOutput.Observe(80000, 80, true); capMixA.foodOutput.Observe(84000, 84, true); // foodServed == false
        capMixA.frontierRoster[Sword] = 4;
        capMixA.frontierThreat = 3; capMixA.closeWorkforceThreat = 0;
        var mixHudA = default(E.PlayStateReturnData);
        mixHudA.population = 56; mixHudA.total_food = 35; mixHudA.resources[GoodWood] = 60;
        mixHudA.peasants_available_for_troops = 20; mixHudA.trade_buy_costs[GoodBread] = 40;
        int mixProdA = 0;
        for (int step = 0; step < 10; step++) {
            int t = 87400 + step * 30;
            mixHudA.game_time = t;
            mixHudA.gold = 235;
            mixHudA.resources[GoodCrossbows] = 24; mixHudA.resources[GoodLeatherArmour] = 24;
            int before = mixSinkA.Recruited.Count;
            capMixA.RecruitFrontier(t, &mixHudA);
            CheckCombat(mixSinkA.Recruited.Count == before + 1, "disrupted-supply mixed-army run A must recruit on step " + step);
            int hiredType = (int)mixSinkA.Recruited[mixSinkA.Recruited.Count - 1];
            capMixA.frontierRoster[hiredType] = Count(capMixA.frontierRoster, hiredType) + 1;
            int idx = Array.IndexOf(mercTypes, hiredType);
            if (idx >= 0) capMixA.ownMix[idx]++;
            capMixA.ObserveRegularHireCompletion(t + 2, ++mixProdA);
        }
        CheckCombat(Count(capMixA.frontierRoster, Horse) >= 2 && Count(capMixA.frontierRoster, Crossbowman) >= 4,
            "train horse archers alongside stocked crossbows during disrupted food service with existing sword screen (horses=" +
            Count(capMixA.frontierRoster, Horse) + ", xbows=" + Count(capMixA.frontierRoster, Crossbowman) + ")");

        // Run B: zero heavy melee and no pikes across 10 opportunities (raid outside close-workforce radius)
        // -> must recruit heavy melee screen (Sword) AND Horse Archers alongside Crossbowmen.
        RecordingOrderSink mixSinkB;
        var capMixB = CreateCombatCaptain("The Copper Rider", out mixSinkB);
        capMixB.SetPeaceMinutes(30); capMixB.peaceActive = false; capMixB.firstRegularHireObserved = true;
        capMixB.counts[Granary] = 1; capMixB.counts[Market] = 1; capMixB.counts[Stockpile] = 1;
        capMixB.counts[MercenaryPost] = 1; capMixB.counts[StoneBarracks] = 1; capMixB.counts[Armoury] = 1;
        capMixB.workforce.Observe(Woodcutter, 0, 1, 1); capMixB.workforce.Observe(Orchard, 0, 1, 1);
        capMixB.timberOutput.Observe(80000, 100, true); capMixB.timberOutput.Observe(86000, 110, true);
        capMixB.foodOutput.Observe(80000, 80, true); capMixB.foodOutput.Observe(84000, 84, true); // foodServed == false
        capMixB.frontierThreat = 3; capMixB.closeWorkforceThreat = 0;
        var mixHudB = default(E.PlayStateReturnData);
        mixHudB.population = 56; mixHudB.total_food = 35; mixHudB.resources[GoodWood] = 60;
        mixHudB.peasants_available_for_troops = 20; mixHudB.trade_buy_costs[GoodBread] = 40;
        int mixProdB = 0;
        for (int step = 0; step < 10; step++) {
            int t = 87400 + step * 30;
            mixHudB.game_time = t;
            mixHudB.gold = 235;
            mixHudB.resources[GoodCrossbows] = 24; mixHudB.resources[GoodLeatherArmour] = 24;
            int before = mixSinkB.Recruited.Count;
            capMixB.RecruitFrontier(t, &mixHudB);
            CheckCombat(mixSinkB.Recruited.Count == before + 1, "disrupted-supply mixed-army run B must recruit on step " + step);
            int hiredType = (int)mixSinkB.Recruited[mixSinkB.Recruited.Count - 1];
            capMixB.frontierRoster[hiredType] = Count(capMixB.frontierRoster, hiredType) + 1;
            int idx = Array.IndexOf(mercTypes, hiredType);
            if (idx >= 0) capMixB.ownMix[idx]++;
            capMixB.ObserveRegularHireCompletion(t + 2, ++mixProdB);
        }
        CheckCombat(Count(capMixB.frontierRoster, Sword) >= 2 && Count(capMixB.frontierRoster, Horse) >= 1 &&
            Count(capMixB.frontierRoster, Crossbowman) >= 4,
            "train heavy melee screen and horse archers alongside crossbows during disrupted food service (swords=" +
            Count(capMixB.frontierRoster, Sword) + ", horses=" + Count(capMixB.frontierRoster, Horse) +
            ", xbows=" + Count(capMixB.frontierRoster, Crossbowman) + ")");

        // Also check flat-budget 235g (no cash replenishment) with 4-sword screen starting from 0 shooters -> still hires a Horse Archer above 80g bread floor.
        RecordingOrderSink flatSink;
        var capFlat = CreateCombatCaptain("The Copper Rider", out flatSink);
        capFlat.SetPeaceMinutes(30); capFlat.peaceActive = false; capFlat.firstRegularHireObserved = true;
        capFlat.counts[Granary] = 1; capFlat.counts[Market] = 1; capFlat.counts[Stockpile] = 1;
        capFlat.counts[MercenaryPost] = 1; capFlat.counts[StoneBarracks] = 1; capFlat.counts[Armoury] = 1;
        capFlat.workforce.Observe(Woodcutter, 0, 1, 1); capFlat.workforce.Observe(Orchard, 0, 1, 1);
        capFlat.timberOutput.Observe(80000, 100, true); capFlat.timberOutput.Observe(86000, 110, true);
        capFlat.foodOutput.Observe(80000, 80, true); capFlat.foodOutput.Observe(84000, 84, true);
        capFlat.frontierRoster[Sword] = 4;
        capFlat.frontierThreat = 3; capFlat.closeWorkforceThreat = 0;
        var flatHud = default(E.PlayStateReturnData);
        flatHud.gold = 235; flatHud.population = 56; flatHud.total_food = 35; flatHud.resources[GoodWood] = 60;
        flatHud.resources[GoodCrossbows] = 24; flatHud.resources[GoodLeatherArmour] = 24;
        flatHud.peasants_available_for_troops = 20; flatHud.trade_buy_costs[GoodBread] = 40;
        int flatProd = 0;
        for (int step = 0; step < 10; step++) {
            int t = 87400 + step * 30;
            flatHud.game_time = t;
            int before = flatSink.Recruited.Count;
            capFlat.RecruitFrontier(t, &flatHud);
            if (flatSink.Recruited.Count == before) break;
            var hired = flatSink.Recruited[flatSink.Recruited.Count - 1];
            flatHud.gold -= UnitGoldCost(hired, &flatHud);
            flatHud.peasants_available_for_troops--;
            int hiredType = (int)hired;
            if (hiredType == Crossbowman) { flatHud.resources[GoodCrossbows]--; flatHud.resources[GoodLeatherArmour]--; }
            capFlat.frontierRoster[hiredType] = Count(capFlat.frontierRoster, hiredType) + 1;
            int idx = Array.IndexOf(mercTypes, hiredType);
            if (idx >= 0) capFlat.ownMix[idx]++;
            capFlat.ObserveRegularHireCompletion(t + 2, ++flatProd);
        }
        CheckCombat(Count(capFlat.frontierRoster, Horse) >= 1 && flatHud.gold >= 80,
            "hire at least one horse archer on a flat 235g disrupted-supply budget while preserving 80g bread floor (horses=" +
            Count(capFlat.frontierRoster, Horse) + ", gold=" + flatHud.gold + ")");

        // Round 2 QA Finding 2: Real Captain.cs census cadence (ReadArmies + SurveyFrontierArmy every 50 ticks,
        // RecruitFrontier every 10 ticks, 20-tick native hire cooldown) across all 5 start phases (+0..+40)
        // on a flat 235g disrupted-supply budget must hire a Horse Archer (with 4 swords) and Sword (with 0 melee)
        // even when a hire settles after the 50-tick census boundary.
        int[] settlementDelays = { 2, 12 };
        foreach (int settleDelay in settlementDelays) {
            for (int phase = 0; phase < 50; phase += 10) {
                RecordingOrderSink cadSink;
                var capCad = CreateCombatCaptain("The Copper Rider", out cadSink);
                capCad.SetPeaceMinutes(30); capCad.peaceActive = false; capCad.firstRegularHireObserved = true;
                capCad.counts[Granary] = 1; capCad.counts[Market] = 1; capCad.counts[Stockpile] = 1;
                capCad.counts[MercenaryPost] = 1; capCad.counts[StoneBarracks] = 1; capCad.counts[Armoury] = 1;
                capCad.workforce.Observe(Woodcutter, 0, 1, 1); capCad.workforce.Observe(Orchard, 0, 1, 1);
                capCad.timberOutput.Observe(80000, 100, true); capCad.timberOutput.Observe(86000, 110, true);
                capCad.foodOutput.Observe(80000, 80, true); capCad.foodOutput.Observe(84000, 84, true); // foodServed == false
                var sitesCad = new List<Building> { capCad.home, capCad.enemy };
                var troopsCad = new List<Soldier> {
                    new Soldier { Id = 101, Serial = 101, Owner = 1, Type = Sword, X = 660, Y = 456, Health = 1000, MaxHealth = 1000 },
                    new Soldier { Id = 102, Serial = 102, Owner = 1, Type = Sword, X = 661, Y = 456, Health = 1000, MaxHealth = 1000 },
                    new Soldier { Id = 103, Serial = 103, Owner = 1, Type = Sword, X = 662, Y = 456, Health = 1000, MaxHealth = 1000 },
                    new Soldier { Id = 104, Serial = 104, Owner = 1, Type = Sword, X = 663, Y = 456, Health = 1000, MaxHealth = 1000 },
                    new Soldier { Id = 201, Serial = 201, Owner = 2, Type = Swordsman, X = 695, Y = 450, Health = 1000, MaxHealth = 1000 },
                    new Soldier { Id = 202, Serial = 202, Owner = 2, Type = Swordsman, X = 696, Y = 450, Health = 1000, MaxHealth = 1000 },
                    new Soldier { Id = 203, Serial = 203, Owner = 2, Type = Swordsman, X = 697, Y = 450, Health = 1000, MaxHealth = 1000 }
                };
                var pendingSpawns = new List<KeyValuePair<int, int>>(); // (spawnTick, chimpType)
                uint nextSerial = 300;
                int cadProduced = 0;
                var cadHud = default(E.PlayStateReturnData);
                cadHud.gold = 235; cadHud.population = 56; cadHud.total_food = 35; cadHud.resources[GoodWood] = 60;
                cadHud.resources[GoodCrossbows] = 24; cadHud.resources[GoodLeatherArmour] = 24;
                cadHud.peasants_available_for_troops = 20; cadHud.trade_buy_costs[GoodBread] = 40;
                // Initial census at 87400 (mirroring Captain.cs tick % 50 == 0 before recruitment begins at 87400 + phase).
                capCad.ReadArmies(troopsCad);
                capCad.SurveyFrontierArmy(87400, troopsCad, sitesCad);
                for (int t = 87400 + phase; t <= 87400 + phase + 250; t += 10) {
                    for (int i = pendingSpawns.Count - 1; i >= 0; i--) {
                        if (t >= pendingSpawns[i].Key) {
                            int sType = pendingSpawns[i].Value;
                            troopsCad.Add(new Soldier { Id = (int)nextSerial, Serial = nextSerial, Owner = 1, Type = sType, X = 660, Y = 457, Health = 1000, MaxHealth = 1000 });
                            nextSerial++;
                            cadProduced++;
                            capCad.ObserveRegularHireCompletion(pendingSpawns[i].Key, cadProduced);
                            pendingSpawns.RemoveAt(i);
                        }
                    }
                    cadHud.game_time = t;
                    if (t % 50 == 0) {
                        capCad.ReadArmies(troopsCad);
                        capCad.SurveyFrontierArmy(t, troopsCad, sitesCad);
                    }
                    int before = cadSink.Recruited.Count;
                    capCad.RecruitFrontier(t, &cadHud);
                    if (cadSink.Recruited.Count > before) {
                        var hired = cadSink.Recruited[cadSink.Recruited.Count - 1];
                        int hType = (int)hired;
                        cadHud.gold -= UnitGoldCost(hired, &cadHud);
                        cadHud.peasants_available_for_troops--;
                        if (hType == Crossbowman) { cadHud.resources[GoodCrossbows]--; cadHud.resources[GoodLeatherArmour]--; }
                        pendingSpawns.Add(new KeyValuePair<int, int>(t + settleDelay, hType));
                    }
                }
                int hiredHorses = cadSink.Recruited.Count(u => u == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN);
                int hiredXbows = cadSink.Recruited.Count(u => u == Enums.eChimps.CHIMP_TYPE_XBOWMAN);
                CheckCombat(hiredHorses >= 1 && hiredXbows >= 3 && cadHud.gold >= 80,
                    "real 50-tick census cadence must hire >=1 horse archer and >=3 crossbows while keeping >=80g bread floor " +
                    "(phase=+" + phase + ", settleDelay=" + settleDelay + ", horses=" + hiredHorses + ", xbows=" + hiredXbows + ", gold=" + cadHud.gold + ")");
            }
        }

        // Also check zero-melee flat 235g under real 50-tick cadence across all 5 phases -> hires heavy-melee Sword screen.
        for (int phase = 0; phase < 50; phase += 10) {
            RecordingOrderSink zmSink;
            var capZm = CreateCombatCaptain("The Copper Rider", out zmSink);
            capZm.SetPeaceMinutes(30); capZm.peaceActive = false; capZm.firstRegularHireObserved = true;
            capZm.counts[Granary] = 1; capZm.counts[Market] = 1; capZm.counts[Stockpile] = 1;
            capZm.counts[MercenaryPost] = 1; capZm.counts[StoneBarracks] = 1; capZm.counts[Armoury] = 1;
            capZm.workforce.Observe(Woodcutter, 0, 1, 1); capZm.workforce.Observe(Orchard, 0, 1, 1);
            capZm.timberOutput.Observe(80000, 100, true); capZm.timberOutput.Observe(86000, 110, true);
            capZm.foodOutput.Observe(80000, 80, true); capZm.foodOutput.Observe(84000, 84, true);
            var sitesZm = new List<Building> { capZm.home, capZm.enemy };
            var troopsZm = new List<Soldier> {
                new Soldier { Id = 201, Serial = 201, Owner = 2, Type = Swordsman, X = 695, Y = 450, Health = 1000, MaxHealth = 1000 },
                new Soldier { Id = 202, Serial = 202, Owner = 2, Type = Swordsman, X = 696, Y = 450, Health = 1000, MaxHealth = 1000 },
                new Soldier { Id = 203, Serial = 203, Owner = 2, Type = Swordsman, X = 697, Y = 450, Health = 1000, MaxHealth = 1000 }
            };
            var pendingSpawns = new List<KeyValuePair<int, int>>();
            uint nextSerial = 400;
            int zmProd = 0;
            var zmHud = default(E.PlayStateReturnData);
            zmHud.gold = 235; zmHud.population = 56; zmHud.total_food = 35; zmHud.resources[GoodWood] = 60;
            zmHud.resources[GoodCrossbows] = 24; zmHud.resources[GoodLeatherArmour] = 24;
            zmHud.peasants_available_for_troops = 20; zmHud.trade_buy_costs[GoodBread] = 40;
            capZm.ReadArmies(troopsZm);
            capZm.SurveyFrontierArmy(87400, troopsZm, sitesZm);
            for (int t = 87400 + phase; t <= 87400 + phase + 250; t += 10) {
                for (int i = pendingSpawns.Count - 1; i >= 0; i--) {
                    if (t >= pendingSpawns[i].Key) {
                        int sType = pendingSpawns[i].Value;
                        troopsZm.Add(new Soldier { Id = (int)nextSerial, Serial = nextSerial, Owner = 1, Type = sType, X = 660, Y = 457, Health = 1000, MaxHealth = 1000 });
                        nextSerial++;
                        capZm.ObserveRegularHireCompletion(pendingSpawns[i].Key, ++zmProd);
                        pendingSpawns.RemoveAt(i);
                    }
                }
                zmHud.game_time = t;
                if (t % 50 == 0) {
                    capZm.ReadArmies(troopsZm);
                    capZm.SurveyFrontierArmy(t, troopsZm, sitesZm);
                }
                int before = zmSink.Recruited.Count;
                capZm.RecruitFrontier(t, &zmHud);
                if (zmSink.Recruited.Count > before) {
                    var hired = zmSink.Recruited[zmSink.Recruited.Count - 1];
                    int hType = (int)hired;
                    zmHud.gold -= UnitGoldCost(hired, &zmHud);
                    zmHud.peasants_available_for_troops--;
                    if (hType == Crossbowman) { zmHud.resources[GoodCrossbows]--; zmHud.resources[GoodLeatherArmour]--; }
                    pendingSpawns.Add(new KeyValuePair<int, int>(t + 2, hType));
                }
            }
            int hiredSwords = zmSink.Recruited.Count(u => u == Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN);
            CheckCombat(hiredSwords >= 1 && zmHud.gold >= 80,
                "real 50-tick census cadence with zero heavy melee must hire >=1 heavy-melee Sword screen on 235g flat budget " +
                "(phase=+" + phase + ", swords=" + hiredSwords + ", gold=" + zmHud.gold + ")");
        }

        // QA Finding 2: Close defense at 15..19 food MUST NOT spend the last affordable emergency bread purchase.
        RecordingOrderSink breadFloorSink;
        var capBreadFloor = CreateCombatCaptain("The Copper Rider", out breadFloorSink);
        capBreadFloor.SetPeaceMinutes(30); capBreadFloor.peaceActive = false; capBreadFloor.firstRegularHireObserved = true;
        capBreadFloor.counts[Granary] = 1; capBreadFloor.counts[Market] = 1; capBreadFloor.counts[Stockpile] = 1;
        capBreadFloor.counts[MercenaryPost] = 1; capBreadFloor.counts[StoneBarracks] = 1; capBreadFloor.counts[Armoury] = 1;
        capBreadFloor.workforce.Observe(Woodcutter, 0, 1, 1); capBreadFloor.workforce.Observe(Orchard, 0, 1, 1);
        capBreadFloor.timberOutput.Observe(80000, 100, true); capBreadFloor.timberOutput.Observe(86000, 110, true);
        capBreadFloor.foodOutput.Observe(80000, 80, true); capBreadFloor.foodOutput.Observe(84000, 84, true);
        capBreadFloor.frontierRoster[Crossbowman] = 12;
        capBreadFloor.closeWorkforceThreat = 4; capBreadFloor.frontierThreat = 4;
        var bfHud = default(E.PlayStateReturnData);
        bfHud.game_time = 87900; bfHud.gold = 55; bfHud.population = 56; bfHud.total_food = 17;
        bfHud.resources[GoodWood] = 60; bfHud.resources[GoodCrossbows] = 20; bfHud.resources[GoodLeatherArmour] = 20;
        bfHud.peasants_available_for_troops = 20; bfHud.trade_buy_costs[GoodBread] = 40;
        capBreadFloor.RecruitFrontier(87900, &bfHud);
        CheckCombat(breadFloorSink.Recruited.Count == 0,
            "refuse 20g crossbow hire at 17 food and 55g under close assault so 40g emergency bread stays affordable");
        // Live higher bread quote (50g) at 65g must also block a 20g hire (65 - 20 = 45 < 50).
        bfHud.gold = 65; bfHud.trade_buy_costs[GoodBread] = 50;
        capBreadFloor.RecruitFrontier(87910, &bfHud);
        CheckCombat(breadFloorSink.Recruited.Count == 0,
            "honor live 50g bread quote at 17 food and 65g under close assault");
        // Pending 10g debit at 65g with 40g bread quote leaves 65 - 10 - 40 = 15 < 20 -> must block.
        bfHud.trade_buy_costs[GoodBread] = 40;
        capBreadFloor.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 87920, Good = GoodWood, Quantity = 5, QuotedGold = -10 });
        bfHud.game_time = 87920;
        capBreadFloor.RecruitFrontier(87920, &bfHud);
        CheckCombat(breadFloorSink.Recruited.Count == 0,
            "include pending debits when enforcing emergency bread floor at 17 food under close assault");
        capBreadFloor.pendingTrades.Clear();
        // Exact 60g with 40g bread quote leaves 40g after 20g crossbow -> allowed.
        bfHud.gold = 60; bfHud.game_time = 87930;
        capBreadFloor.RecruitFrontier(87930, &bfHud);
        CheckCombat(breadFloorSink.Recruited.Count == 1 && breadFloorSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "allow 20g stocked crossbow at 17 food and 60g under close assault, leaving 40g for emergency bread");
        // Direct RecruitWorkforceEmergency check (low spare peasants = 2, closeWorkforceThreat = 7, 17 food, 55g vs 60g).
        breadFloorSink.Recruited.Clear();
        capBreadFloor.closeWorkforceThreat = 7; capBreadFloor.defendersAtKeep = 0;
        capBreadFloor.emergencyWorkforceHires = 0; capBreadFloor.nextEmergencyHire = 0; capBreadFloor.nextFrontierHire = 0;
        capBreadFloor.ObserveRegularHireCompletion(87935, 1);
        bfHud.peasants_available_for_troops = 2; bfHud.gold = 55; bfHud.game_time = 87940;
        capBreadFloor.RecruitWorkforceEmergency(87940, &bfHud);
        CheckCombat(breadFloorSink.Recruited.Count == 0,
            "RecruitWorkforceEmergency must refuse 20g crossbow at 17 food and 55g to protect 40g emergency bread");
        bfHud.gold = 60; bfHud.game_time = 87950;
        capBreadFloor.RecruitWorkforceEmergency(87950, &bfHud);
        CheckCombat(breadFloorSink.Recruited.Count == 1 && breadFloorSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "RecruitWorkforceEmergency allows 20g crossbow at 17 food and 60g leaving 40g for emergency bread");

        // Round 3 QA Finding (Bram & Gideon): Preserve the next emergency bread purchase as food approaches 20
        // during close assault (21 -> 19 food at 160g and 20 -> 19 food at 55g vs 60g).
        RecordingOrderSink transSink;
        var capTrans = CreateCombatCaptain("The Copper Rider", out transSink);
        capTrans.SetPeaceMinutes(30); capTrans.peaceActive = false; capTrans.firstRegularHireObserved = true;
        capTrans.counts[Granary] = 1; capTrans.counts[Market] = 1; capTrans.counts[Stockpile] = 1;
        capTrans.counts[MercenaryPost] = 1; capTrans.counts[StoneBarracks] = 1; capTrans.counts[Armoury] = 1;
        capTrans.workforce.Observe(Woodcutter, 0, 1, 1); capTrans.workforce.Observe(Orchard, 0, 1, 1);
        capTrans.timberOutput.Observe(80000, 100, true); capTrans.timberOutput.Observe(86000, 110, true);
        capTrans.foodOutput.Observe(80000, 80, true); capTrans.foodOutput.Observe(84000, 84, true); // stalled food delivery
        capTrans.frontierRoster[Crossbowman] = 12;
        capTrans.frontierRoster[Sword] = 4;
        capTrans.closeWorkforceThreat = 4; capTrans.frontierThreat = 4;
        var trHud = default(E.PlayStateReturnData);
        trHud.gold = 160; trHud.population = 56; trHud.total_food = 21; trHud.resources[GoodWood] = 60;
        trHud.resources[GoodCrossbows] = 20; trHud.resources[GoodLeatherArmour] = 20;
        trHud.peasants_available_for_troops = 20; trHud.trade_buy_costs[GoodBread] = 40; trHud.rationing = 2;
        int trProd = 0;
        for (int t = 88000; t <= 88200; t += 10) {
            trHud.game_time = t;
            if (t % 50 == 0) capTrans.RunFrontierEconomy(t, &trHud);
            int before = transSink.Recruited.Count;
            capTrans.RecruitFrontier(t, &trHud);
            if (transSink.Recruited.Count > before) {
                var hired = transSink.Recruited[transSink.Recruited.Count - 1];
                int hType = (int)hired;
                trHud.gold -= UnitGoldCost(hired, &trHud);
                trHud.peasants_available_for_troops--;
                if (hType == Crossbowman) { trHud.resources[GoodCrossbows]--; trHud.resources[GoodLeatherArmour]--; }
                capTrans.frontierRoster[hType] = Count(capTrans.frontierRoster, hType) + 1;
                capTrans.ObserveRegularHireCompletion(t + 2, ++trProd);
            }
        }
        CheckCombat(transSink.Recruited.Count >= 4 && trHud.gold >= 40,
            "hire stocked defenders from funds above 40g bread floor at 21 food while preserving >=40g for famine transition (hired=" +
            transSink.Recruited.Count + ", gold=" + trHud.gold + ")");
        // On the next economy turn, food crosses below 20 -> emergency bread order MUST succeed.
        transSink.Bought.Clear();
        trHud.total_food = 19;
        trHud.game_time = 88250;
        capTrans.RunFrontierEconomy(88250, &trHud);
        CheckCombat(transSink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "issue emergency bread purchase at 19 food after close-assault recruitment at 21 food (gold=" + trHud.gold + ")");

        // Boundary at 20 food: 55g must refuse 20g hire so 19-food bread succeeds; 60g allows 1 hire leaving 40g for 19-food bread.
        RecordingOrderSink b20Sink;
        var capB20 = CreateCombatCaptain("The Copper Rider", out b20Sink);
        capB20.SetPeaceMinutes(30); capB20.peaceActive = false; capB20.firstRegularHireObserved = true;
        capB20.counts[Granary] = 1; capB20.counts[Market] = 1; capB20.counts[Stockpile] = 1;
        capB20.counts[MercenaryPost] = 1; capB20.counts[StoneBarracks] = 1; capB20.counts[Armoury] = 1;
        capB20.workforce.Observe(Woodcutter, 0, 1, 1); capB20.workforce.Observe(Orchard, 0, 1, 1);
        capB20.timberOutput.Observe(80000, 100, true); capB20.timberOutput.Observe(86000, 110, true);
        capB20.foodOutput.Observe(80000, 80, true); capB20.foodOutput.Observe(84000, 84, true);
        capB20.frontierRoster[Crossbowman] = 12; capB20.frontierRoster[Sword] = 4;
        capB20.closeWorkforceThreat = 4; capB20.frontierThreat = 4;
        var b20Hud = default(E.PlayStateReturnData);
        b20Hud.game_time = 88300; b20Hud.gold = 55; b20Hud.population = 56; b20Hud.total_food = 20;
        b20Hud.resources[GoodWood] = 60; b20Hud.resources[GoodCrossbows] = 20; b20Hud.resources[GoodLeatherArmour] = 20;
        b20Hud.peasants_available_for_troops = 20; b20Hud.trade_buy_costs[GoodBread] = 40; b20Hud.rationing = 2;
        capB20.RecruitFrontier(88300, &b20Hud);
        CheckCombat(b20Sink.Recruited.Count == 0,
            "refuse 20g hire at 20 food and 55g under close assault so 19-food bread remains affordable");
        // Live 50g quote at 20 food and 65g must also block.
        b20Hud.gold = 65; b20Hud.trade_buy_costs[GoodBread] = 50; b20Hud.game_time = 88310;
        capB20.RecruitFrontier(88310, &b20Hud);
        CheckCombat(b20Sink.Recruited.Count == 0,
            "honor live 50g bread quote at 20 food and 65g under close assault");
        // Pending 10g debit at 20 food and 65g (40g quote) must also block.
        b20Hud.trade_buy_costs[GoodBread] = 40; b20Hud.game_time = 88320;
        capB20.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 88320, Good = GoodWood, Quantity = 5, QuotedGold = -10 });
        capB20.RecruitFrontier(88320, &b20Hud);
        CheckCombat(b20Sink.Recruited.Count == 0,
            "include pending debits in close-assault bread floor at 20 food");
        capB20.pendingTrades.Clear();
        // Exact 60g at 20 food allows 1 crossbow hire leaving 40g, and 19-food emergency bread still triggers.
        b20Hud.gold = 60; b20Hud.game_time = 88330;
        capB20.RecruitFrontier(88330, &b20Hud);
        CheckCombat(b20Sink.Recruited.Count == 1 && b20Sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "allow 20g stocked crossbow at 20 food and 60g leaving 40g for 19-food bread");
        b20Hud.gold -= 20;
        capB20.ObserveRegularHireCompletion(88332, 1);
        b20Hud.total_food = 19; b20Hud.game_time = 88350;
        capB20.RunFrontierEconomy(88350, &b20Hud);
        CheckCombat(b20Sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "buy emergency bread at 19 food with the 40g preserved after the 60g close-assault hire");
        // Direct RecruitWorkforceEmergency at 20 food: refuse 55g, allow 60g.
        b20Sink.Recruited.Clear();
        capB20.closeWorkforceThreat = 7; capB20.defendersAtKeep = 0;
        capB20.emergencyWorkforceHires = 0; capB20.nextEmergencyHire = 0; capB20.nextFrontierHire = 0;
        b20Hud.total_food = 20; b20Hud.peasants_available_for_troops = 2; b20Hud.gold = 55; b20Hud.game_time = 88360;
        capB20.RecruitWorkforceEmergency(88360, &b20Hud);
        CheckCombat(b20Sink.Recruited.Count == 0,
            "RecruitWorkforceEmergency must refuse 20g hire at 20 food and 55g to protect 40g emergency bread");
        b20Hud.gold = 60; b20Hud.game_time = 88370;
        capB20.RecruitWorkforceEmergency(88370, &b20Hud);
        CheckCombat(b20Sink.Recruited.Count == 1 && b20Sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "RecruitWorkforceEmergency allows 20g hire at 20 food and 60g leaving 40g for emergency bread");

        // Negative guardrail 1: preserve famine bread cash when food < 20 and gold is too low (85g) with no close assault.
        sink.Recruited.Clear();
        cap.previousFoodBuy = -1;
        cap.lastFoodBuy = -1;
        cap.closeWorkforceThreat = 0;
        cap.frontierThreat = 0;
        cap.nextFrontierHire = 0;
        hud.game_time = 88000;
        hud.gold = 85;
        hud.total_food = 15;
        cap.RecruitFrontier(88000, &hud);
        CheckCombat(sink.Recruited.Count == 0,
            "preserve famine bread cash at 85g with food < 20 when no close keep assault is active");

        // Negative guardrail 2: honor pending bread debit so defensive hire never double-spends bread cash.
        sink.Recruited.Clear();
        hud.gold = 120;
        cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 88000, Good = GoodBread, Quantity = 5, QuotedGold = -40 });
        cap.RecruitFrontier(88000, &hud);
        CheckCombat(sink.Recruited.Count == 0,
            "subtract pending gold debits before approving defensive stocked recruitment");
        cap.pendingTrades.Clear();

        // Negative guardrail 3: do not starve workplaces when idle peasants <= workforce.Reserve.
        sink.Recruited.Clear();
        hud.gold = 180;
        hud.total_food = 30;
        hud.peasants_available_for_troops = 2;
        cap.RecruitFrontier(88100, &hud);
        CheckCombat(sink.Recruited.Count == 0,
            "preserve peasant workforce reserve when idle peasants are scarce");

        // Negative guardrail 4: preserve Oren's opening paid-supply guardrail before first regular hire without threat.
        RecordingOrderSink openSink;
        var capOpen = CreateCombatCaptain("The Copper Rider", out openSink);
        capOpen.SetPeaceMinutes(30);
        capOpen.peaceActive = false;
        capOpen.firstRegularHireObserved = false;
        capOpen.counts[MercenaryPost] = 1;
        capOpen.counts[Granary] = 1;
        capOpen.counts[Market] = 1;
        capOpen.counts[Stockpile] = 1;
        capOpen.counts[Woodcutter] = 2;
        capOpen.counts[Orchard] = 4;
        capOpen.workforce.Observe(Woodcutter, 0, 1, 1);
        capOpen.workforce.Observe(Orchard, 0, 1, 1);
        capOpen.timberOutput.Observe(69000, 100, true);
        capOpen.timberOutput.Observe(71500, 108, true);
        capOpen.previousFoodBuy = 71802;
        capOpen.lastFoodBuy = 71902;
        var openHud = default(E.PlayStateReturnData);
        openHud.game_time = 72001;
        openHud.gold = 200;
        openHud.population = 56;
        openHud.total_food = 60;
        openHud.resources[GoodWood] = 60;
        openHud.peasants_available_for_troops = 24;
        capOpen.RecruitFrontier(72000, &openHud);
        CheckCombat(openSink.Recruited.Count == 0,
            "preserve Oren opening paid-supply 200g reserve before first regular hire without active threat");

        // Active threat without stocked weapons still hires a cheap defender while protecting famine bread cash.
        sink.Recruited.Clear();
        cap.counts[StoneBarracks] = 0;
        cap.frontierRoster[Crossbowman] = 4;
        cap.frontierThreat = 6;
        cap.closeWorkforceThreat = 2;
        cap.nextFrontierHire = 0;
        hud.game_time = 88200;
        hud.gold = 160;
        hud.total_food = 30;
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        hud.peasants_available_for_troops = 18;
        cap.RecruitFrontier(88200, &hud);
        CheckCombat(sink.Recruited.Count == 1,
            "hire a mercenary defender under active raid threat even without stocked barracks weapons");

        // Close keep assault by 4 swordsmen (< 7) with emergencyWorkforceHires already >= 3 and food < 20
        // must still allow stocked defensive recruitment while keeping emergency bread cash.
        sink.Recruited.Clear();
        cap.counts[StoneBarracks] = 1;
        cap.frontierRoster[Crossbowman] = 12;
        cap.emergencyWorkforceHires = 5;
        cap.closeWorkforceThreat = 4;
        cap.frontierThreat = 4;
        cap.nextFrontierHire = 0;
        hud.game_time = 108100;
        hud.gold = 160;
        hud.total_food = 18;
        hud.resources[GoodCrossbows] = 20;
        hud.resources[GoodLeatherArmour] = 20;
        hud.peasants_available_for_troops = 20;
        cap.RecruitFrontier(108100, &hud);
        CheckCombat(sink.Recruited.Count == 1 &&
            (sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN || sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN),
            "unblock close-assault defensive recruitment below 7 threat and past 3 emergency hires");
    }

    private static void CheckHeavyMeleeScreenAndHorseArcherRecruitment()
    {
        // Replicate trial 6b59cc8d peace bell: 776g, 58 food, 24 idle peasants, 24 crossbows+leather,
        // MercenaryPost + StoneBarracks + BedouinStockade, even before enemy heavy armour is spotted.
        RecordingOrderSink sink;
        var cap = CreateCombatCaptain("The Copper Rider", out sink);
        cap.SetPeaceMinutes(30);
        cap.peaceActive = false;
        cap.peaceEndTick = 72000;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Stockpile] = 1;
        cap.counts[MercenaryPost] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[BedouinStockade] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[Woodcutter] = 4;
        cap.counts[Orchard] = 8;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(70000, 100, true);
        cap.timberOutput.Observe(71800, 110, true);
        cap.foodOutput.Observe(70000, 60, true);
        cap.foodOutput.Observe(71800, 72, true);
        cap.heavyEnemies = 0;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 72010;
        hud.gold = 776;
        hud.population = 56;
        hud.total_food = 58;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodCrossbows] = 24;
        hud.resources[GoodLeatherArmour] = 24;
        hud.peasants_available_for_troops = 24;
        hud.trade_buy_costs[GoodBread] = 40;

        int produced = 0;
        for (int step = 0; step < 16; step++) {
            int tick = 72010 + step * 20;
            hud.game_time = tick;
            int before = sink.Recruited.Count;
            cap.RecruitFrontier(tick, &hud);
            if (sink.Recruited.Count == before) break;
            var hired = sink.Recruited[sink.Recruited.Count - 1];
            int type = (int)hired;
            hud.gold -= UnitGoldCost(hired, &hud);
            hud.peasants_available_for_troops--;
            if (type == Crossbowman) { hud.resources[GoodCrossbows]--; hud.resources[GoodLeatherArmour]--; }
            cap.frontierRoster[type] = Count(cap.frontierRoster, type) + 1;
            int mixIdx = Array.IndexOf(mercTypes, type);
            if (mixIdx >= 0) cap.ownMix[mixIdx]++;
            produced++;
            cap.ObserveRegularHireCompletion(tick + 2, produced);
        }

        int crossbows = Count(cap.frontierRoster, Crossbowman);
        int heavyMelee = Count(cap.frontierRoster, Pikeman) + Count(cap.frontierRoster, Swordsman) +
            Count(cap.frontierRoster, Sword) + Count(cap.frontierRoster, BedouinEunuch);
        int horseArchers = Count(cap.frontierRoster, Horse);
        CheckCombat(crossbows >= 6, "keep recruiting stocked crossbows at peace bell (got " + crossbows + ")");
        CheckCombat(heavyMelee >= 2, "train a minimum heavy-melee keep screen from peace bell funds (got " + heavyMelee + ")");
        CheckCombat(horseArchers >= 2, "train Copper's signature horse archers alongside crossbows (got " + horseArchers + ")");

        // Confirm recruited heavy melee satisfies FormationHeavy and triggers Castle screen lord.
        var lord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 453, Health = 120000, MaxHealth = 120000 };
        cap.frontierLord = lord;
        var ours = new List<Soldier>();
        uint serial = 100;
        for (int i = 0; i < heavyMelee; i++) {
            int mType = Count(cap.frontierRoster, Sword) > 0 ? Sword : Pikeman;
            ours.Add(new Soldier { Id = (int)serial, Serial = serial, Owner = 1, Type = mType, X = 656 + i, Y = 456, Health = 1000, MaxHealth = 1000 });
            serial++;
        }
        var foe = new Soldier { Id = 200, Serial = 200, Owner = 2, Type = Swordsman, X = 657, Y = 458, Health = 1000, MaxHealth = 1000 };
        CheckCombat(cap.ProtectFrontierLord(73000, ours, new List<Soldier> { foe }, new List<Building> { cap.home }) &&
            cap.orderName == "Castle screen lord",
            "recruited heavy melee must trigger Castle screen lord when an enemy approaches the keep");

        // Discretionary Cavalry pool: Copper with BedouinStockade must prioritize Horse Archers ahead of CamelLancer.
        RecordingOrderSink cavSink;
        var capCav = CreateCombatCaptain("The Copper Rider", out cavSink);
        capCav.SetPeaceMinutes(30);
        capCav.peaceActive = false;
        capCav.firstRegularHireObserved = true;
        capCav.counts[Granary] = 1; capCav.counts[Market] = 1; capCav.counts[Stockpile] = 1;
        capCav.counts[MercenaryPost] = 1; capCav.counts[BedouinStockade] = 1;
        capCav.workforce.Observe(Woodcutter, 0, 1, 1);
        capCav.workforce.Observe(Orchard, 0, 1, 1);
        capCav.timberOutput.Observe(70000, 100, true); capCav.timberOutput.Observe(71800, 110, true);
        capCav.foodOutput.Observe(70000, 60, true); capCav.foodOutput.Observe(71800, 72, true);
        capCav.frontierRoster[Crossbowman] = 14;
        capCav.frontierRoster[Sword] = 4;
        var cavHud = default(E.PlayStateReturnData);
        cavHud.game_time = 75010;
        cavHud.gold = 500;
        cavHud.population = 56;
        cavHud.total_food = 60;
        cavHud.resources[GoodWood] = 60;
        cavHud.peasants_available_for_troops = 18;
        capCav.RecruitFrontier(75010, &cavHud);
        CheckCombat(cavSink.Recruited.Count == 1 && cavSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "prioritize Copper's signature horse archers ahead of Bedouin stockade camel lancers");

        // Stocked pikes + metal armour must be preferred (20g) over 80g Sword for the heavy-melee screen.
        cavSink.Recruited.Clear();
        capCav.counts[StoneBarracks] = 1;
        capCav.frontierRoster[Sword] = 0;
        capCav.nextFrontierHire = 0;
        cavHud.game_time = 75110;
        cavHud.resources[GoodPikes] = 5;
        cavHud.resources[GoodMetalArmour] = 5;
        capCav.RecruitFrontier(75110, &cavHud);
        CheckCombat(cavSink.Recruited.Count == 1 && cavSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_PIKEMAN,
            "prefer 20g stocked pikeman over 80g mercenary swordsman for the keep screen when armed");

        // Tight funds (50g after reserve, fresh local outputs -> regular path): fall through to 20g Crossbowman.
        cavSink.Recruited.Clear();
        capCav.timberOutput.Observe(75000, 120, true);
        capCav.foodOutput.Observe(75000, 80, true);
        capCav.nextFrontierHire = 0;
        cavHud.game_time = 75210;
        cavHud.gold = 210; // reserve = 160 -> funds = 50g (< 80g for Sword/Horse, >= 20g for Crossbowman)
        cavHud.resources[GoodPikes] = 0;
        cavHud.resources[GoodMetalArmour] = 0;
        cavHud.resources[GoodCrossbows] = 10;
        cavHud.resources[GoodLeatherArmour] = 10;
        capCav.frontierRoster[Crossbowman] = 8;
        capCav.RecruitFrontier(75210, &cavHud);
        CheckCombat(cavSink.Recruited.Count == 1 && cavSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "fall through to 20g stocked crossbowman instead of stalling when 80g melee/horse is unaffordable");
    }

    private static E.LogicDebugInfo OpenGroundTile()
    {
        return new E.LogicDebugInfo {
            height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 255, logic_layer = 0x8000
        };
    }

    private static void CheckProtectFrontierLordSafeWithdrawal()
    {
        var open = OpenGroundTile();
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> readTile = (x, y) => {
            E.LogicDebugInfo cell;
            return tiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };

        var keep = new Building { Id = 1, Owner = 1, Type = 40, X = 655, Y = 448 };
        var keepDoor = new Building { Id = 5, Owner = 1, Type = 73, X = 657, Y = 455 };
        var eastGate = new Building { Id = 201, Owner = 1, Type = 46, X = 688, Y = 446 };

        // Stamp keep 7x7 [655..661, 448..454], keepDoor (657,455), and eastGate 7x7 [688..694, 446..452].
        for (int kx = 655; kx <= 661; kx++)
            for (int ky = 448; ky <= 454; ky++)
                tiles[EstateCell(kx, ky)] = new E.LogicDebugInfo {
                    structure_layer = 1, height_layer = 220, default_height_layer = 8,
                    path_connection_layer = 1, path_linkage_layer = 255
                };
        tiles[EstateCell(657, 455)] = new E.LogicDebugInfo {
            structure_layer = 5, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 255
        };
        for (int gx = 688; gx <= 694; gx++)
            for (int gy = 446; gy <= 452; gy++)
                tiles[EstateCell(gx, gy)] = new E.LogicDebugInfo {
                    structure_layer = 201, height_layer = 220, default_height_layer = 8,
                    wall_gfx_layer = 1, path_connection_layer = 1, path_linkage_layer = 255
                };

        // Case 1 (Trial 6b59cc8d tick 106,200): occupied east gate 201 center (691,449) MUST NEVER be targeted.
        RecordingOrderSink sink;
        var cap = CreateCombatCaptain("The Copper Rider", out sink);
        cap.home = keep;
        cap.siegeTerrain = readTile;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 453, Elevation = 212, Health = 110459, MaxHealth = 160000 };
        var closeSwords = new List<Soldier> {
            new Soldier { Id = 301, Serial = 301, Owner = 2, Type = Swordsman, X = 657, Y = 456, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 302, Serial = 302, Owner = 2, Type = Swordsman, X = 656, Y = 456, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 303, Serial = 303, Owner = 2, Type = Swordsman, X = 658, Y = 455, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 304, Serial = 304, Owner = 2, Type = Swordsman, X = 655, Y = 457, Health = 1000, MaxHealth = 1000 }
        };
        var buildingsWithDoor = new List<Building> { keep, keepDoor, eastGate };
        bool moved1 = cap.ProtectFrontierLord(106200, new List<Soldier>(), closeSwords, buildingsWithDoor);
        CheckCombat(!moved1 || !(cap.orderX >= 688 && cap.orderX <= 694 && cap.orderY >= 446 && cap.orderY <= 452),
            "never target occupied east gate 201 center (691,449) for wounded lord withdrawal (got " + cap.orderX + "," + cap.orderY + ")");
        CheckCombat(!moved1,
            "hold keep top when no safe uncontested ground exit exists past swordsmen at the keep stairs");

        // Case 2 (Trial 6b59cc8d tick 108,100): friendly guard north at (659,426) with 4 swordsmen at keep stairs (657,455).
        // Must NOT route wounded lord down keep stairs into oncoming swordsmen.
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 453, Elevation = 212, Health = 90044, MaxHealth = 160000 };
        var northGuards = new List<Soldier> {
            new Soldier { Id = 501, Serial = 501, Owner = 1, Type = Crossbowman, X = 659, Y = 426, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 502, Serial = 502, Owner = 1, Type = Crossbowman, X = 658, Y = 426, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 503, Serial = 503, Owner = 1, Type = Crossbowman, X = 660, Y = 426, Health = 1000, MaxHealth = 1000 }
        };
        bool moved2 = cap.ProtectFrontierLord(108100, northGuards, closeSwords, buildingsWithDoor);
        CheckCombat(!moved2,
            "do not send wounded lord down keep stairs into 4 oncoming Warden swordsmen toward (659,426) (ordered " + cap.orderName + " to " + cap.orderX + "," + cap.orderY + ")");

        // Case 3: Keep siege without explicit KeepDoor building in list still holds keep top when melee crowds the keep.
        cap.nextLordMove = 0;
        cap.orderName = null;
        bool moved3 = cap.ProtectFrontierLord(108200, northGuards, closeSwords, new List<Building> { keep, eastGate });
        CheckCombat(!moved3,
            "hold keep top even without explicit KeepDoor entry when enemy melee crowds the keep");

        // Case 4: Ground lord must reject a withdrawal target whose straight/step path goes through closer enemy melee.
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 640, Y = 450, Elevation = 0, Health = 90000, MaxHealth = 160000 };
        var blockingEnemy = new List<Soldier> {
            new Soldier { Id = 310, Serial = 310, Owner = 2, Type = Swordsman, X = 635, Y = 450, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 311, Serial = 311, Owner = 2, Type = Swordsman, X = 645, Y = 450, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 312, Serial = 312, Owner = 2, Type = Swordsman, X = 640, Y = 445, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 313, Serial = 313, Owner = 2, Type = Swordsman, X = 640, Y = 455, Health = 1000, MaxHealth = 1000 }
        };
        var behindEnemyGuards = new List<Soldier> {
            new Soldier { Id = 510, Serial = 510, Owner = 1, Type = Crossbowman, X = 618, Y = 450, Health = 1000, MaxHealth = 1000 }
        };
        bool moved4 = cap.ProtectFrontierLord(108300, behindEnemyGuards, blockingEnemy, new List<Building> { keep });
        CheckCombat(!moved4,
            "reject ground withdrawal when every path to friendly guards crosses closer enemy melee");

        // Case 5 (Positive): Ground lord withdraws cleanly away from eastern melee to safe open ground behind western defenders.
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 640, Y = 450, Elevation = 0, Health = 90000, MaxHealth = 160000 };
        var eastAttacker = new List<Soldier> {
            new Soldier { Id = 320, Serial = 320, Owner = 2, Type = Swordsman, X = 645, Y = 450, Health = 1000, MaxHealth = 1000 }
        };
        var westDefenders = new List<Soldier> {
            new Soldier { Id = 520, Serial = 520, Owner = 1, Type = Crossbowman, X = 624, Y = 450, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 521, Serial = 521, Owner = 1, Type = Crossbowman, X = 623, Y = 451, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 522, Serial = 522, Owner = 1, Type = Pikeman, X = 625, Y = 449, Health = 1000, MaxHealth = 1000 }
        };
        bool moved5 = cap.ProtectFrontierLord(108400, westDefenders, eastAttacker, new List<Building> { keep });
        CheckCombat(moved5 && cap.orderName == "Withdraw wounded lord" &&
            cap.orderX < 636 && readTile(cap.orderX, cap.orderY).structure_layer == 0,
            "withdraw ground lord safely west away from eastern melee to open ground behind defenders (got " + cap.orderX + "," + cap.orderY + ")");

        // Case 6: Guard standing on an occupied tower tile must never produce an occupied tower target.
        var tower = new Building { Id = 305, Owner = 1, Type = LookoutTower, X = 622, Y = 448 };
        for (int tx = 622; tx <= 626; tx++)
            for (int ty = 448; ty <= 452; ty++)
                tiles[EstateCell(tx, ty)] = new E.LogicDebugInfo {
                    structure_layer = 305, height_layer = 220, default_height_layer = 8,
                    path_connection_layer = 1, path_linkage_layer = 255
                };
        cap.nextLordMove = 0;
        cap.orderName = null;
        var towerGuard = new List<Soldier> {
            new Soldier { Id = 530, Serial = 530, Owner = 1, Type = Crossbowman, X = 624, Y = 450, Elevation = 212, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 531, Serial = 531, Owner = 1, Type = Crossbowman, X = 624, Y = 451, Elevation = 212, Health = 1000, MaxHealth = 1000 }
        };
        bool moved6 = cap.ProtectFrontierLord(108500, towerGuard, eastAttacker, new List<Building> { keep, tower });
        CheckCombat(!moved6 || (readTile(cap.orderX, cap.orderY).structure_layer == 0 &&
            !(cap.orderX >= 622 && cap.orderX <= 626 && cap.orderY >= 448 && cap.orderY <= 452)),
            "never target an occupied tower tile where a guard stands (got " + cap.orderX + "," + cap.orderY + ")");

        // Case 7 (Positive): Keep lord with attached, ground-linked opposite-side KeepDoor (west at 654,451 touching keep 655..661)
        // and melee only on east (666,451).
        cap.nextLordMove = 0;
        cap.orderName = null;
        var westDoor = new Building { Id = 6, Owner = 1, Type = 71, X = 654, Y = 451 };
        tiles[EstateCell(654, 451)] = new E.LogicDebugInfo {
            structure_layer = 6, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 255
        };
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 661, Y = 451, Elevation = 212, Health = 90000, MaxHealth = 160000 };
        var farEastFoe = new List<Soldier> {
            new Soldier { Id = 330, Serial = 330, Owner = 2, Type = Swordsman, X = 666, Y = 451, Health = 1000, MaxHealth = 1000 }
        };
        var farWestDefenders = new List<Soldier> {
            new Soldier { Id = 540, Serial = 540, Owner = 1, Type = Crossbowman, X = 638, Y = 451, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 541, Serial = 541, Owner = 1, Type = Crossbowman, X = 637, Y = 450, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 542, Serial = 542, Owner = 1, Type = Pikeman, X = 639, Y = 452, Health = 1000, MaxHealth = 1000 }
        };
        bool moved7 = cap.ProtectFrontierLord(108600, farWestDefenders, farEastFoe, new List<Building> { keep, westDoor });
        CheckCombat(moved7 && cap.orderName == "Withdraw wounded lord" &&
            cap.orderX < 650 && readTile(cap.orderX, cap.orderY).structure_layer == 0,
            "allow keep withdrawal through an attached, linked opposite-side keep door to open ground behind defenders (got " + cap.orderX + "," + cap.orderY + ")");

        // Case 8: Close melee at distance 3 on open ground still allows straight-away retreat behind western defenders.
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 640, Y = 450, Elevation = 0, Health = 90000, MaxHealth = 160000 };
        var veryCloseEastFoe = new List<Soldier> {
            new Soldier { Id = 340, Serial = 340, Owner = 2, Type = Swordsman, X = 643, Y = 450, Health = 1000, MaxHealth = 1000 }
        };
        bool moved8 = cap.ProtectFrontierLord(108700, westDefenders, veryCloseEastFoe, new List<Building> { keep });
        CheckCombat(moved8 && cap.orderName == "Withdraw wounded lord" &&
            cap.orderX < 636 && readTile(cap.orderX, cap.orderY).structure_layer == 0,
            "allow straight-away ground withdrawal when melee starts at distance 3 (got " + cap.orderX + "," + cap.orderY + ")");

        // QA Finding 3A: Retreat leg crossing cells with zero native path_linkage_layer MUST be rejected.
        var unlinkedTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        var unlinkedGround = open;
        unlinkedGround.path_linkage_layer = 0;
        for (int uy = 440; uy <= 460; uy++) unlinkedTiles[EstateCell(632, uy)] = unlinkedGround;
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return unlinkedTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 640, Y = 450, Elevation = 0, Health = 90000, MaxHealth = 160000 };
        bool moved9 = cap.ProtectFrontierLord(108800, westDefenders, eastAttacker, new List<Building> { keep });
        CheckCombat(!moved9,
            "reject withdrawal leg across tiles with zero native path_linkage_layer (got " + cap.orderX + "," + cap.orderY + ")");

        // QA Finding 3B: Detached unlinked KeepDoor across the keep while attached stairs (657,455) are threatened
        // MUST NOT allow a destination-only withdrawal to (682,450).
        var detachedTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        detachedTiles.Remove(EstateCell(654, 451));
        var detachedDoor = new Building { Id = 99, Owner = 1, Type = 72, X = 666, Y = 450 };
        detachedTiles[EstateCell(666, 450)] = new E.LogicDebugInfo {
            structure_layer = 99, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 0
        };
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return detachedTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 453, Elevation = 212, Health = 90000, MaxHealth = 160000 };
        var eastDefenders = new List<Soldier> {
            new Soldier { Id = 560, Serial = 560, Owner = 1, Type = Crossbowman, X = 682, Y = 450, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 561, Serial = 561, Owner = 1, Type = Crossbowman, X = 682, Y = 451, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 562, Serial = 562, Owner = 1, Type = Pikeman, X = 681, Y = 450, Health = 1000, MaxHealth = 1000 }
        };
        bool moved10 = cap.ProtectFrontierLord(108900, eastDefenders, closeSwords, new List<Building> { keep, keepDoor, detachedDoor });
        CheckCombat(!moved10,
            "hold keep when attached stairs (657,455) are threatened even if a detached unlinked KeepDoor exists across the keep (got " + cap.orderX + "," + cap.orderY + ")");

        // QA Finding 3C: Even an attached KeepDoor must be rejected if it lacks reciprocal ground linkage
        // OR if enemy melee sits on the lord-to-exit segment.
        var unlinkedDoorTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        unlinkedDoorTiles[EstateCell(654, 451)] = new E.LogicDebugInfo {
            structure_layer = 6, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 0
        };
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return unlinkedDoorTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 661, Y = 451, Elevation = 212, Health = 90000, MaxHealth = 160000 };
        bool moved11 = cap.ProtectFrontierLord(109000, farWestDefenders, farEastFoe, new List<Building> { keep, westDoor });
        CheckCombat(!moved11,
            "reject attached KeepDoor whose door tile has zero reciprocal linkage to ground");

        // Attached linked door at (654,451), but enemy melee stands between lord (661,451) and door on the keep at (658,451)
        // plus a closer east foe -> lord-to-exit segment passes through closer melee at (658,451) -> MUST hold keep.
        cap.siegeTerrain = readTile;
        cap.nextLordMove = 0;
        cap.orderName = null;
        var midKeepMelee = new List<Soldier> {
            new Soldier { Id = 350, Serial = 350, Owner = 2, Type = Swordsman, X = 658, Y = 451, Health = 1000, MaxHealth = 1000 }
        };
        bool moved12 = cap.ProtectFrontierLord(109100, farWestDefenders, midKeepMelee, new List<Building> { keep, westDoor });
        CheckCombat(!moved12,
            "reject keep withdrawal when enemy melee stands on the lord-to-exit segment");

        // Keep with TWO attached linked doors: threatened south door (657,455) and clear west door (654,451).
        // A southern target closer to threatened door (657,455) than to clear west door (654,451) must be rejected
        // because native move orders carry no exit waypoint.
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 659, Y = 451, Elevation = 212, Health = 90000, MaxHealth = 160000 };
        var southThreat = new List<Soldier> {
            new Soldier { Id = 360, Serial = 360, Owner = 2, Type = Swordsman, X = 659, Y = 457, Health = 1000, MaxHealth = 1000 }
        };
        var southDefenders = new List<Soldier> {
            new Soldier { Id = 570, Serial = 570, Owner = 1, Type = Crossbowman, X = 659, Y = 475, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 571, Serial = 571, Owner = 1, Type = Crossbowman, X = 658, Y = 475, Health = 1000, MaxHealth = 1000 }
        };
        bool moved13 = cap.ProtectFrontierLord(109200, southDefenders, southThreat, new List<Building> { keep, keepDoor, westDoor });
        CheckCombat(!moved13,
            "reject destination closer to a threatened attached keep exit than to the clear exit (got " + cap.orderX + "," + cap.orderY + ")");

        // Round 2 QA Finding 1A (Cora probe): Lord at (661,451) on keep [655..661, 448..454], single reciprocal descent
        // through threatened south stair (657,455); west door (654,451) touches keep (655,451) and reciprocally links
        // ONLY to ground (653,451) (west bit 64), with NO link to the roof -> MUST hold keep.
        var noRoofWestTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        noRoofWestTiles[EstateCell(654, 451)] = new E.LogicDebugInfo {
            structure_layer = 6, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 64 // west to ground (653,451) ONLY; no east/roof link
        };
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return noRoofWestTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 661, Y = 451, Elevation = 212, Health = 90000, MaxHealth = 160000 };
        bool moved14 = cap.ProtectFrontierLord(109300, farWestDefenders, closeSwords, new List<Building> { keep, keepDoor, westDoor });
        CheckCombat(!moved14,
            "hold keep when west door (654,451) touches keep and links to ground but has NO roof link (Cora probe; got " +
            cap.orderName + " " + cap.orderX + "," + cap.orderY + ")");

        // Round 2 QA Finding 1B (Gideon probe): Tick 108100, lord at (660,451), single reciprocal descent at (661,455)
        // near swordsman (665,454); west door (654,451) has reciprocal ground link ONLY (no roof link) -> MUST hold keep.
        var gideonTiles = new Dictionary<int, E.LogicDebugInfo>(noRoofWestTiles);
        gideonTiles.Remove(EstateCell(657, 455));
        var southEastStair = new Building { Id = 7, Owner = 1, Type = 73, X = 661, Y = 455 };
        gideonTiles[EstateCell(661, 455)] = new E.LogicDebugInfo {
            structure_layer = 7, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 1 | 16 // north to keep roof (661,454) + south to ground (661,456)
        };
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return gideonTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 451, Elevation = 212, Health = 90044, MaxHealth = 160000 };
        var gideonSwordsman = new List<Soldier> {
            new Soldier { Id = 370, Serial = 370, Owner = 2, Type = Swordsman, X = 665, Y = 454, Health = 1000, MaxHealth = 1000 }
        };
        bool moved15 = cap.ProtectFrontierLord(108100, farWestDefenders, gideonSwordsman, new List<Building> { keep, southEastStair, westDoor });
        CheckCombat(!moved15,
            "hold keep when only reachable descent (661,455) is threatened by swordsman (665,454) and west door lacks roof link (Gideon probe; got " +
            cap.orderName + " " + cap.orderX + "," + cap.orderY + ")");

        // Round 2 QA Finding 1C: West door (654,451) IS reciprocally linked to the keep roof, ONLY via a southern roof
        // corridor (660,451)->(660,454)->(655,454)->(655,451)->(654,451) that steps closer to swordsman (665,454) -> MUST hold keep.
        var detourTiles = new Dictionary<int, E.LogicDebugInfo>();
        for (int kx = 655; kx <= 661; kx++)
            for (int ky = 448; ky <= 454; ky++)
                detourTiles[EstateCell(kx, ky)] = new E.LogicDebugInfo {
                    structure_layer = 1, height_layer = 220, default_height_layer = 8,
                    path_connection_layer = 1, path_linkage_layer = 0
                };
        // Wire ONLY the southern detour: (660,451)->(660,454), (660,454)->(655,454), (655,454)->(655,451), (655,451)->(654,451)->(653,451).
        Action<int, int, int, int> linkKeepPair = (ax, ay, bx, by) => {
            int dx = Math.Sign(bx - ax), dy = Math.Sign(by - ay);
            int bit = dx > 0 ? (dy < 0 ? 2 : dy > 0 ? 8 : 4) : dx < 0 ? (dy < 0 ? 128 : dy > 0 ? 32 : 64) : (dy < 0 ? 1 : 16);
            int rev = ((bit << 4) | (bit >> 4)) & 255;
            var ta = detourTiles.ContainsKey(EstateCell(ax, ay)) ? detourTiles[EstateCell(ax, ay)] : open;
            var tb = detourTiles.ContainsKey(EstateCell(bx, by)) ? detourTiles[EstateCell(bx, by)] : open;
            ta.path_linkage_layer |= bit;
            tb.path_linkage_layer |= rev;
            detourTiles[EstateCell(ax, ay)] = ta;
            detourTiles[EstateCell(bx, by)] = tb;
        };
        detourTiles[EstateCell(654, 451)] = new E.LogicDebugInfo {
            structure_layer = 6, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 64 // linked to ground (653,451)
        };
        for (int y = 451; y < 454; y++) linkKeepPair(660, y, 660, y + 1);
        for (int x = 660; x > 655; x--) linkKeepPair(x, 454, x - 1, 454);
        for (int y = 454; y > 451; y--) linkKeepPair(655, y, 655, y - 1);
        linkKeepPair(655, 451, 654, 451);
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return detourTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 451, Elevation = 212, Health = 90044, MaxHealth = 160000 };
        bool moved16 = cap.ProtectFrontierLord(109400, farWestDefenders, gideonSwordsman, new List<Building> { keep, westDoor });
        CheckCombat(!moved16,
            "hold keep when the only linked roof path to west door detours closer to melee swordsman (got " +
            cap.orderName + " " + cap.orderX + "," + cap.orderY + ")");

        // Round 2 Positive dual-door check: keep with BOTH reachable threatened southDoor (657,455) and reachable clear
        // westDoor (654,451) still withdraws cleanly west to (637,450) when danger is within 6 tiles of the lord,
        // threatens southDoor (<10), leaves westDoor clear (>=10), and westDoor total route is strictly shorter.
        cap.siegeTerrain = readTile;
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 659, Y = 450, Elevation = 212, Health = 90000, MaxHealth = 160000 };
        var southExitThreat = new List<Soldier> {
            new Soldier { Id = 361, Serial = 361, Owner = 2, Type = Swordsman, X = 665, Y = 454, Health = 1000, MaxHealth = 1000 }
        };
        bool moved17 = cap.ProtectFrontierLord(109500, farWestDefenders, southExitThreat, new List<Building> { keep, keepDoor, westDoor });
        CheckCombat(moved17 && cap.orderName == "Withdraw wounded lord" && cap.orderX < 650,
            "allow safe western withdrawal when clear linked westDoor is strictly closer than threatened southDoor (got " +
            cap.orderName + " " + cap.orderX + "," + cap.orderY + ")");

        // Round 3 follow-up (Bram same-door shortest-approach variant): westDoor (654,451) has BOTH an 8-step linked
        // approach that steps closer to swordsman (665,454) AND a 12-step safe north loop to the same westDoor ->
        // because native move orders carry no waypoint and will prefer the shorter unsafe 8-step route, MUST hold keep.
        var dualApproachTiles = new Dictionary<int, E.LogicDebugInfo>(detourTiles);
        Action<int, int, int, int> linkDual = (ax, ay, bx, by) => {
            int dx = Math.Sign(bx - ax), dy = Math.Sign(by - ay);
            int bit = dx > 0 ? (dy < 0 ? 2 : dy > 0 ? 8 : 4) : dx < 0 ? (dy < 0 ? 128 : dy > 0 ? 32 : 64) : (dy < 0 ? 1 : 16);
            int rev = ((bit << 4) | (bit >> 4)) & 255;
            var ta = dualApproachTiles.ContainsKey(EstateCell(ax, ay)) ? dualApproachTiles[EstateCell(ax, ay)] : open;
            var tb = dualApproachTiles.ContainsKey(EstateCell(bx, by)) ? dualApproachTiles[EstateCell(bx, by)] : open;
            ta.path_linkage_layer |= bit;
            tb.path_linkage_layer |= rev;
            dualApproachTiles[EstateCell(ax, ay)] = ta;
            dualApproachTiles[EstateCell(bx, by)] = tb;
        };
        // Short 8-step unsafe south route: (660,451)->(660,452)->(659,452)->(658,452)->(657,452)->(656,452)->(655,452)->(655,451)->(654,451).
        for (int kx = 655; kx <= 661; kx++)
            for (int ky = 448; ky <= 454; ky++)
                dualApproachTiles[EstateCell(kx, ky)] = new E.LogicDebugInfo {
                    structure_layer = 1, height_layer = 220, default_height_layer = 8,
                    path_connection_layer = 1, path_linkage_layer = 0
                };
        dualApproachTiles[EstateCell(654, 451)] = new E.LogicDebugInfo {
            structure_layer = 6, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 64
        };
        linkDual(660, 451, 660, 452);
        for (int x = 660; x > 655; x--) linkDual(x, 452, x - 1, 452);
        linkDual(655, 452, 655, 451);
        linkDual(655, 451, 654, 451);
        // Longer 12-step safe north loop: (660,451)->(660,448)->(655,448)->(655,451)->(654,451).
        for (int y = 451; y > 448; y--) linkDual(660, y, 660, y - 1);
        for (int x = 660; x > 655; x--) linkDual(x, 448, x - 1, 448);
        for (int y = 448; y < 451; y++) linkDual(655, y, 655, y + 1);
        cap.siegeTerrain = (x, y) => {
            E.LogicDebugInfo cell;
            return dualApproachTiles.TryGetValue(EstateCell(x, y), out cell) ? cell : open;
        };
        cap.nextLordMove = 0;
        cap.orderName = null;
        cap.frontierLord = new Soldier { Id = 10, Serial = 10, Owner = 1, Type = LordChimp, X = 660, Y = 451, Elevation = 212, Health = 90044, MaxHealth = 160000 };
        bool moved18 = cap.ProtectFrontierLord(109600, farWestDefenders, gideonSwordsman, new List<Building> { keep, westDoor });
        CheckCombat(!moved18,
            "hold keep when west door has a shorter unsafe 8-step roof approach alongside a longer 12-step safe detour (got " +
            cap.orderName + " " + cap.orderX + "," + cap.orderY + ")");
    }

    private static void CheckTradeFrontierStoneOrchardThresholds()
    {
        // Trial 6b59cc8d reproduction: Copper uses orchards (0 bakeries all match), has healthy food,
        // and EnsureCastleLayers sets shared != null, ringStage = 1, enclosed = false for the FIRST ring.
        RecordingOrderSink sink;
        var cap = CreateCombatCaptain("The Copper Rider", out sink);
        // Evaluate orchard stone-buy thresholds in P1 Pre-Bell Fortify (rem <= 7200) where stone buying is unlocked.
        cap.SetPeaceMinutes(30); // peaceActive = true, peaceEndClock = 72001
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Inn] = 1;
        cap.counts[Bakery] = 0;
        cap.counts[Orchard] = 5;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(64000, 100, true);
        cap.timberOutput.Observe(65500, 110, true);
        cap.foodOutput.Observe(64000, 80, true);
        cap.foodOutput.Observe(65500, 96, true);
        cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        cap.ringStage = 1;
        cap.enclosed = false;
        cap.frontierStoneTarget = 70;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 66000;
        hud.gold = 650;
        hud.population = 40;
        hud.total_food = 50;
        hud.popularity = 80;
        hud.resources[GoodStone] = 25;
        hud.trade_buy_costs[GoodStone] = 70;
        hud.trade_sell_amounts[GoodStone] = 5;

        CheckCombat(cap.TradeFrontierStone(66000, &hud) &&
            sink.Bought.Count == 1 && sink.Bought[0] == Enums.Goods.STORED_STONE_BLOCKS,
            "allow orchard-economy Copper (0 bakeries, 5 orchards, healthy food, unsealed ringStage 1) to buy first-ring stone at 650g");

        // Also allow first-ring stone in P1 when Inn == 0 if orchards/food are healthy.
        sink.Bought.Clear();
        cap.counts[Inn] = 0;
        cap.nextStoneTrade = 0;
        hud.game_time = 66400;
        CheckCombat(cap.TradeFrontierStone(66400, &hud) &&
            sink.Bought.Count == 1 && sink.Bought[0] == Enums.Goods.STORED_STONE_BLOCKS,
            "do not stall unsealed first-ring stone imports behind missing-inn 900g gate when orchards/food are healthy");
        cap.counts[Inn] = 1;

        // Negative 1: unhealthy food (< population) must still enforce the 900g gate.
        sink.Bought.Clear();
        cap.nextStoneTrade = 0;
        hud.game_time = 66800;
        hud.total_food = 34; // < pop 40
        CheckCombat(!cap.TradeFrontierStone(66800, &hud) && sink.Bought.Count == 0,
            "retain 900g stone-import gate for orchard lords when food is below population");
        hud.total_food = 50;

        // Negative 2: too few orchards (< 3) and < 2 bakeries must still enforce the 900g gate.
        sink.Bought.Clear();
        cap.counts[Orchard] = 2;
        cap.nextStoneTrade = 0;
        hud.game_time = 67200;
        CheckCombat(!cap.TradeFrontierStone(67200, &hud) && sink.Bought.Count == 0,
            "retain 900g stone-import gate when fewer than 3 orchards and fewer than 2 bakeries exist");
        cap.counts[Orchard] = 5;

        // Negative 3: once first ring is sealed (enclosed == true) or expanding to outer ring (ringStage >= 2),
        // retain the 1500 + 6*pop outer-ring reserve.
        sink.Bought.Clear();
        cap.enclosed = true;
        cap.nextStoneTrade = 0;
        hud.game_time = 67600;
        hud.gold = 1200;
        CheckCombat(!cap.TradeFrontierStone(67600, &hud) && sink.Bought.Count == 0,
            "retain 1500 + 6*pop reserve once the first ring is sealed");
        cap.enclosed = false;
        cap.ringStage = 2;
        cap.previousPerimeters.Add(cap.shared);
        cap.nextStoneTrade = 0;
        hud.game_time = 68000;
        CheckCombat(!cap.TradeFrontierStone(68000, &hud) && sink.Bought.Count == 0,
            "retain 1500 + 6*pop reserve for outer ringStage 2");
        cap.previousPerimeters.Clear();
        cap.ringStage = 1;

        // Negative 4: late peace (<= 9,000 ticks before peace bell, in P1 Pre-Bell Fortify) with confirmed early post still protects war-start army cash.
        sink.Bought.Clear();
        cap.frontierEarlyPost = new List<Site> { new Site { X = 665, Y = 448, Mapper = SquareTowerMapper, Confirmed = true } };
        cap.nextStoneTrade = 0;
        hud.game_time = 65000; // 72001 - 65000 = 7001 <= 7200 (P1) and <= 9000
        hud.gold = 1200;
        CheckCombat(!cap.TradeFrontierStone(65000, &hud) && sink.Bought.Count == 0,
            "preserve war-start cash reserve in the last 9,000 ticks of peace when early post is confirmed");

        // Negative 5: respect pending gold debits via CopperCanSpend inside TryBuyFrontierGoods.
        sink.Bought.Clear();
        cap.frontierEarlyPost = null;
        cap.nextStoneTrade = 0;
        hud.game_time = 68400;
        hud.gold = 550; // reserve = 350, quote = 70, 550 > 450, but pending 150 -> 550 - 150 - 70 = 330 < 350
        cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 68400, Good = GoodBread, Quantity = 5, QuotedGold = -150 });
        CheckCombat(!cap.TradeFrontierStone(68400, &hud) && sink.Bought.Count == 0,
            "honor pending gold debits before approving Copper stone import");
        cap.pendingTrades.Clear();
    }

    private static void CheckTradeFrontierStoneQuarryOpeningCap()
    {
        // Benchmark 9e41253e reproduction (Crater Lake quarry-backed orchard opening):
        // With stone deposits on the map (frontierStone == true), Copper's unsealed first ring
        // must NOT drain opening cash below EngineersGuild (> 750g), OptionalDefenseFunded (>= 650g),
        // and fletcher (>= 250g), and must cap pre-quarry first-ring buys at <= 5 batches (25 stone / -350g).
        foreach (int startGold in new[] { 800, 1000, 1200, 1500 }) {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(30);
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Bakery] = 0;
            cap.counts[Orchard] = 5;
            cap.counts[StoneBarracks] = 1;
            cap.counts[Armoury] = 1;
            cap.frontierStone = true;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(4000, 100, true);
            cap.timberOutput.Observe(6000, 110, true);
            cap.foodOutput.Observe(4000, 80, true);
            cap.foodOutput.Observe(6000, 96, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;

            var hud = default(E.PlayStateReturnData);
            hud.gold = startGold;
            hud.population = 40;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodWood] = 40;
            hud.resources[GoodStone] = 20;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            for (int tick = 200; tick <= 10400; tick += 300) {
                hud.game_time = tick;
                if (cap.TradeFrontierStone(tick, &hud)) {
                    hud.gold -= 70;
                    hud.resources[GoodStone] = 20; // masonry consumes newly bought stone
                }
            }
            int stoneBought = sink.Bought.Count * 5;
            CheckCombat(sink.Bought.Count <= 5 && stoneBought <= 25 && hud.gold > 750 &&
                CastleServicePolicy.OptionalDefenseFunded(true, true, hud.gold, hud.total_food) &&
                CastleServicePolicy.CanBuild("fletcher", hud.resources[GoodWood], hud.resources[GoodStone], hud.gold, hud.total_food),
                "quarry-backed orchard opening at " + startGold + "g must not drain opening infrastructure cash " +
                "(batches=" + sink.Bought.Count + ", gold=" + hud.gold + ")");
        }

        // Exact Crater Lake 2,000g trajectory sweep across nt=202..10,402:
        // must stop at <= 5 batches (<= 25 stone, <= -350g) leaving >= 1,650g before normal infrastructure spend.
        {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(30);
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 0;
            cap.counts[Bakery] = 0;
            cap.counts[Orchard] = 1;
            cap.frontierStone = true;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(200, 60, true);
            cap.timberOutput.Observe(500, 70, true);
            cap.foodOutput.Observe(200, 40, true);
            cap.foodOutput.Observe(500, 50, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;

            var hud = default(E.PlayStateReturnData);
            hud.gold = 2000;
            hud.population = 8;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodWood] = 40;
            hud.resources[GoodStone] = 15;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            for (int tick = 202; tick <= 10402; tick += 300) {
                hud.game_time = tick;
                if (tick >= 3500) { cap.counts[Orchard] = 4; hud.population = 24; }
                if (tick >= 7000) { cap.counts[Orchard] = 5; cap.counts[Inn] = 1; hud.population = 40; }
                if (cap.TradeFrontierStone(tick, &hud)) {
                    hud.gold -= 70;
                    hud.resources[GoodStone] = 15;
                }
            }
            CheckCombat(sink.Bought.Count <= 5 && hud.gold >= 1650 &&
                CastleServicePolicy.OptionalDefenseFunded(true, true, hud.gold, hud.total_food),
                "Crater Lake 2000g quarry-backed opening must cap pre-quarry stone buys at <=5 batches / -350g " +
                "(batches=" + sink.Bought.Count + ", gold=" + hud.gold + ")");
        }

        // High-gold pre-quarry opening in P1 Pre-Bell Fortify (10m peace -> peaceEndClock 24001, FortifyLead 6000,
        // P1 = 18001..24000 < QuarryOpeningStallClock): must still cap pre-quarry first-ring stone buys at <= 5 batches (25 stone).
        {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(10);
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Orchard] = 5;
            cap.frontierStone = true;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(16000, 80, true);
            cap.timberOutput.Observe(17500, 90, true);
            cap.foodOutput.Observe(16000, 60, true);
            cap.foodOutput.Observe(17500, 70, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 100;

            var hud = default(E.PlayStateReturnData);
            hud.gold = 2600;
            hud.population = 12;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodStone] = 15;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            for (int tick = 18100; tick <= 23800; tick += 300) {
                hud.game_time = tick;
                if (cap.TradeFrontierStone(tick, &hud)) {
                    hud.gold -= 70;
                    hud.resources[GoodStone] = 15;
                }
            }
            CheckCombat(sink.Bought.Count == 5 && hud.gold == 2250,
                "high-gold quarry-backed pre-quarry opening must cap first-ring buys at exactly 5 batches / 25 stone " +
                "(batches=" + sink.Bought.Count + ", gold=" + hud.gold + ")");
        }

        // Quarry built (counts[Quarry] = 1) during opening at 900g..1,500g must also protect opening cash.
        {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(30);
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Orchard] = 5;
            cap.counts[Quarry] = 1;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(8000, 100, true);
            cap.timberOutput.Observe(9500, 110, true);
            cap.foodOutput.Observe(8000, 80, true);
            cap.foodOutput.Observe(9500, 96, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;

            var hud = default(E.PlayStateReturnData);
            hud.game_time = 10000;
            hud.gold = 1200;
            hud.population = 40;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodStone] = 20;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            CheckCombat(!cap.TradeFrontierStone(10000, &hud) && sink.Bought.Count == 0,
                "standing opening quarry at 1200g must not drain opening infrastructure cash");
        }

        // Contrast: genuinely quarry-less orchard opening in P1 Pre-Bell Fortify (frontierStone == false, 0 quarries)
        // must NOT be capped at 25 stone and continues importing stone to seal the first ring.
        {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(10);
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Orchard] = 5;
            cap.frontierStone = false;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(16000, 100, true);
            cap.timberOutput.Observe(17500, 110, true);
            cap.foodOutput.Observe(16000, 80, true);
            cap.foodOutput.Observe(17500, 96, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;

            var hud = default(E.PlayStateReturnData);
            hud.gold = 950;
            hud.population = 40;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodStone] = 15;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            for (int tick = 18100; tick <= 21100; tick += 300) {
                hud.game_time = tick;
                if (cap.TradeFrontierStone(tick, &hud)) {
                    hud.gold -= 70;
                    hud.resources[GoodStone] = 15;
                }
            }
            CheckCombat(sink.Bought.Count >= 6,
                "genuinely quarry-less orchard opening must buy >5 stone batches to seal first ring (got " +
                sink.Bought.Count + ")");
        }

        // PendingGoldDebits respected on quarry-backed openings in P1 Pre-Bell Fortify (both Copper and other Frontier lords).
        foreach (string lord in new[] { "The Copper Rider", "The Orchard Keeper" }) {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain(lord, out sink);
            cap.SetPeaceMinutes(10); // peaceEndClock=24001, FortifyLead=6000 -> P1=18001..24000
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Orchard] = 5;
            cap.frontierStone = true;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(18000, 80, true);
            cap.timberOutput.Observe(19500, 90, true);
            cap.foodOutput.Observe(18000, 60, true);
            cap.foodOutput.Observe(19500, 70, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;

            var hud = default(E.PlayStateReturnData);
            hud.game_time = 20000;
            hud.gold = 1800; // pop=8 -> reserve=1548, threshold=1648; pending=200 -> available=1600 <= 1648
            hud.population = 8;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodStone] = 15;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 20000, Good = GoodWood, Quantity = 5, QuotedGold = -200 });
            CheckCombat(!cap.TradeFrontierStone(20000, &hud) && sink.Bought.Count == 0,
                lord + " must respect PendingGoldDebits on quarry-backed stone import");
            cap.pendingTrades.Clear();
            CheckCombat(cap.TradeFrontierStone(20000, &hud) && sink.Bought.Count == 1,
                lord + " may buy pre-quarry opening stone once pending debits clear above 1500+6*pop reserve");
        }

        // Quarry placement failed: map had frontierStone == true, but real FrontierMineralSite fails
        // twice across its 1,200-tick cooldown (no valid quarry footprint/route) -> activates first-ring
        // stone import rescue cleanly in P1 (and lifts the 25-stone pre-quarry cap even if 5 batches were bought earlier).
        {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(10); // peaceEndClock=24001, FortifyLead=6000 -> P1=18001..24000
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Orchard] = 5;
            cap.frontierStone = true;
            cap.preQuarryFirstRingStoneBought = 25; // already hit opening cap earlier
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(17000, 100, true);
            cap.timberOutput.Observe(18500, 110, true);
            cap.foodOutput.Observe(17000, 80, true);
            cap.foodOutput.Observe(18500, 96, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;
            cap.mineralTerrain = (px, py) => new E.LogicDebugInfo { structure_layer = 99 }; // all rock blocked
            var quarryPlan = new Plan("quarry", 4, 95);
            var cells = new List<int> { 660 * GameWorld.NativeWidth + 460 };
            var buildings = new List<Building> { cap.home, new Building { Id = 10, Owner = 1, Type = Stockpile, X = 656, Y = 452 } };
            int qx = 0, qy = 0;

            var hud = default(E.PlayStateReturnData);
            hud.game_time = 19000;
            hud.gold = 650;
            hud.population = 40;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodStone] = 15;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            // Single transient miss must not prematurely drop quarry protection.
            cap.lastTrial[Quarry] = 19000;
            CheckCombat(!cap.FrontierMineralSite(quarryPlan, cells, buildings, ref qx, ref qy),
                "precondition: first quarry survey fails on blocked rock");
            CheckCombat(!cap.TradeFrontierStone(19000, &hud) && sink.Bought.Count == 0,
                "single transient quarry survey miss must not prematurely drop quarry protection");

            // Second survey miss after 1,200-tick cooldown confirms no viable quarry site -> rescue activates.
            cap.lastTrial[Quarry] = 20300;
            hud.game_time = 20300;
            CheckCombat(!cap.FrontierMineralSite(quarryPlan, cells, buildings, ref qx, ref qy),
                "precondition: second quarry survey fails after cooldown");
            CheckCombat(cap.TradeFrontierStone(20300, &hud) && sink.Bought.Count == 1,
                "repeated quarry placement failure must activate first-ring stone import rescue even after 25 opening stone bought");
        }

        // Quarry stalled past opening development (clock >= 24,000, evaluated in P1 of 12m peace = 21,601..28,800):
        // (a) zero quarries built with no quarry build in flight -> rescue activates,
        // (b) quarry build currently in flight -> stays protected,
        // (c) standing quarry built at 14,000 with zero stone delivered by 24,500 -> rescue activates,
        // (d) standing quarry delivered at 18,400 then stalled by 24,500 -> rescue activates,
        // (e) standing quarry actively delivering at 23,000 -> stays protected,
        // (f) destroyed quarry rebuilt at 26,000 -> fresh grace window stays protected,
        // (g) scanned quarry deposits empty -> rescue activates immediately in P1.
        {
            RecordingOrderSink sink;
            var cap = CreateCombatCaptain("The Copper Rider", out sink);
            cap.SetPeaceMinutes(12); // peaceEndClock=28801, FortifyLead=7200 -> P1=21601..28800
            cap.counts[Market] = 1;
            cap.counts[Granary] = 1;
            cap.counts[Inn] = 1;
            cap.counts[Orchard] = 5;
            cap.frontierStone = true;
            cap.workforce.Observe(Woodcutter, 0, 1, 1);
            cap.workforce.Observe(Orchard, 0, 1, 1);
            cap.timberOutput.Observe(23000, 100, true);
            cap.timberOutput.Observe(24000, 110, true);
            cap.foodOutput.Observe(23000, 80, true);
            cap.foodOutput.Observe(24000, 96, true);
            cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
            cap.ringStage = 1;
            cap.enclosed = false;
            cap.frontierStoneTarget = 80;

            var hud = default(E.PlayStateReturnData);
            hud.game_time = 24500;
            hud.gold = 650;
            hud.population = 40;
            hud.total_food = 50;
            hud.popularity = 80;
            hud.resources[GoodStone] = 15;
            hud.trade_buy_costs[GoodStone] = 70;
            hud.trade_buy_amounts[GoodStone] = 5;
            hud.trade_sell_amounts[GoodStone] = 5;

            // (b) In-flight quarry build keeps quarry supply viable.
            cap.settlementRequests[Quarry] = new SettlementRequest { X = 660, Y = 460, Expires = 24580, Name = "quarry", StoneHaul = true, Existing = new HashSet<uint>() };
            CheckCombat(!cap.TradeFrontierStone(24500, &hud) && sink.Bought.Count == 0,
                "in-flight quarry build must keep quarry supply viable");
            cap.settlementRequests.Clear();

            // (a) No quarry built by 24,500 -> rescue activates.
            CheckCombat(cap.TradeFrontierStone(24500, &hud) && sink.Bought.Count == 1,
                "zero quarries built past 24,000 opening grace must activate first-ring stone import rescue");

            // Unhealthy food / outer ring / late peace guards still hold on stalled quarry maps.
            sink.Bought.Clear();
            cap.nextStoneTrade = 0;
            hud.total_food = 34;
            CheckCombat(!cap.TradeFrontierStone(24600, &hud) && sink.Bought.Count == 0,
                "stalled-quarry rescue must preserve unhealthy-food 900g guard");
            hud.total_food = 50;
            cap.enclosed = true;
            hud.gold = 1200;
            CheckCombat(!cap.TradeFrontierStone(24700, &hud) && sink.Bought.Count == 0,
                "stalled-quarry rescue must preserve sealed-ring 1500+6*pop reserve");
            cap.enclosed = false;
            cap.frontierEarlyPost = new List<Site> { new Site { X = 665, Y = 448, Mapper = SquareTowerMapper, Confirmed = true } };
            hud.game_time = 24800; // 28801 - 24800 = 4001 <= 9000
            CheckCombat(!cap.TradeFrontierStone(24800, &hud) && sink.Bought.Count == 0,
                "stalled-quarry rescue must preserve late-peace war-start cash reserve");
            cap.frontierEarlyPost = null;

            // (c) Standing quarry built at 14,000 with 0 deliveries -> protected at 18,000, rescue at 24,500.
            sink.Bought.Clear();
            cap.counts[Quarry] = 1;
            cap.ObserveQuarryStoneOutput(14000, 0, 1);
            cap.nextStoneTrade = 0;
            hud.game_time = 18000;
            hud.gold = 1200;
            CheckCombat(!cap.TradeFrontierStone(18000, &hud) && sink.Bought.Count == 0,
                "standing quarry ramping up at 18,000 must stay protected");
            cap.nextStoneTrade = 0;
            hud.game_time = 24500;
            hud.gold = 650;
            CheckCombat(cap.TradeFrontierStone(24500, &hud) && sink.Bought.Count == 1,
                "standing quarry with zero stone delivered for >=8,000 ticks past 24,000 must activate rescue");

            // (d) Delivered at 18,400 -> healthy at 24,100 (< 6,000 gap), stalled at 24,500 (>= 6,000 gap).
            sink.Bought.Clear();
            cap.ObserveQuarryStoneOutput(18400, 24, 1);
            cap.nextStoneTrade = 0;
            hud.game_time = 24100;
            hud.gold = 1200;
            CheckCombat(!cap.TradeFrontierStone(24100, &hud) && sink.Bought.Count == 0,
                "quarry with stone delivery <6,000 ticks ago must stay protected");
            cap.nextStoneTrade = 0;
            hud.game_time = 24500;
            hud.gold = 650;
            CheckCombat(cap.TradeFrontierStone(24500, &hud) && sink.Bought.Count == 1,
                "quarry stalled >=6,000 ticks after last delivery must activate rescue");

            // (e) Actively delivering at 23,000 -> protected at 25,000.
            sink.Bought.Clear();
            cap.ObserveQuarryStoneOutput(23000, 48, 1);
            cap.nextStoneTrade = 0;
            hud.game_time = 25000;
            hud.gold = 1200;
            CheckCombat(!cap.TradeFrontierStone(25000, &hud) && sink.Bought.Count == 0,
                "actively hauling quarry must stay protected at 1200g");

            // (f) Destroyed at 25,000 then rebuilt at 26,000 -> fresh grace window at 27,000.
            sink.Bought.Clear();
            cap.counts[Quarry] = 0;
            cap.ObserveQuarryStoneOutput(25000, 48, 0);
            cap.counts[Quarry] = 1;
            cap.ObserveQuarryStoneOutput(26000, 48, 1);
            cap.nextStoneTrade = 0;
            hud.game_time = 27000;
            hud.gold = 1200;
            CheckCombat(!cap.TradeFrontierStone(27000, &hud) && sink.Bought.Count == 0,
                "rebuilt quarry must receive fresh haul grace window");

            // (g) Scanned quarry deposits empty -> rescue activates immediately in P1 at 10,000 (5m peace: P1 = 9,001..12,000).
            sink.Bought.Clear();
            cap.SetPeaceMinutes(5);
            cap.counts[Quarry] = 0;
            cap.ObserveQuarryStoneOutput(10000, 0, 0);
            cap.deposits[Quarry] = new List<int>();
            cap.nextStoneTrade = 0;
            hud.game_time = 10000;
            hud.gold = 650;
            CheckCombat(cap.TradeFrontierStone(10000, &hud) && sink.Bought.Count == 1,
                "empty scanned quarry deposits must activate first-ring stone import rescue");
        }
    }

    private static Captain CreateCombatCaptain(string lord, out RecordingOrderSink sink)
    {
        sink = new RecordingOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        var orders = new PlayerOrders(1, sink);
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("playerOrders", orders);
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("alliedLords", new HashSet<int>());
        set("frontierBuilders", new[] { 1 });
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("home", new Building { Id = 1, Owner = 1, Type = 40, X = 655, Y = 448 });
        set("enemy", new Building { Id = 2, Owner = 2, Type = 40, X = 120, Y = 120 });
        set("counts", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("supportCounts", new Dictionary<int, int>());
        set("frontierMoat", new List<MoatCell>());
        set("frontierDiggers", new HashSet<uint>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("assignedTowerCrew", new Dictionary<uint, uint>());
        set("assignedSiegeCrew", new Dictionary<uint, uint>());
        set("reliefParty", new HashSet<uint>());
        set("batteryScreen", new HashSet<uint>());
        set("breachParty", new HashSet<uint>());
        set("resourcePatrol", new HashSet<uint>());
        set("castleFlank", new HashSet<uint>());
        set("raidTroops", new HashSet<uint>());
        set("raidScreen", new HashSet<uint>());
        set("siegeCoverTroops", new HashSet<uint>());
        set("gateCompany", new HashSet<uint>());
        set("riderMoves", new List<RiderMove>());
        set("ownMix", new int[5]);
        set("events", new List<object>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("economyLedger", new List<object>());
        set("economySamples", new List<object>());
        set("publicEconomySamples", new List<object>());
        set("priorStocks", new int[EconomyGoods]);
        set("buyAmounts", new int[EconomyGoods]);
        set("sellAmounts", new int[EconomyGoods]);
        set("buyPrices", new int[EconomyGoods]);
        set("sellPrices", new int[EconomyGoods]);
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("previousPerimeters", new List<TeamEnclosure>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("closeVolleyUntil", new Dictionary<uint, int>());
        set("closeVolleyTargets", new Dictionary<uint, int>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("economyClock", -1);
        set("sampleClock", -1);
        set("previousFoodBuy", -1);
        set("lastFoodBuy", -1);
        set("previousWoodBuy", -1);
        set("lastWoodBuy", -1);
        return cap;
    }

    private static void CheckCombat(bool passed, string context)
    {
        if (!passed) throw new InvalidOperationException("Check failed: " + context);
    }
}
