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
        cap.RecruitFrontier(87110, &hud);
        CheckCombat(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "unblock stocked-crossbow defensive recruitment when foodServed is false and cash is 180g");

        // Even during a raid lull (frontierThreat == 0), post-opening Copper with 20 idle peasants
        // and stocked crossbows must not freeze recruitment at 12 crossbows.
        sink.Recruited.Clear();
        cap.frontierThreat = 0;
        cap.nextFrontierHire = 0;
        hud.game_time = 87200;
        cap.RecruitFrontier(87200, &hud);
        CheckCombat(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "keep hiring stocked crossbows in raid lulls when idle peasants and armoury stock are available");

        // Regular path with foodServed == true, food < 40 (225g reserve), and CopperPaidSupplyReserve (200g)
        // at gold = 210 must still hire stocked crossbowmen after opening hire.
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
        CheckCombat(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "unblock stocked-crossbow recruitment when food<40 and paid-supply reserves pin cash at 210g");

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

        // Case 7 (Positive): Keep lord with uncontested opposite-side KeepDoor (west at 653,451) and melee only on east (666,451).
        cap.nextLordMove = 0;
        cap.orderName = null;
        var westDoor = new Building { Id = 6, Owner = 1, Type = 71, X = 653, Y = 451 };
        tiles[EstateCell(653, 451)] = new E.LogicDebugInfo {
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
            "allow keep withdrawal through an uncontested opposite-side keep door to open ground behind defenders (got " + cap.orderX + "," + cap.orderY + ")");

        // Case 8: Close melee at distance 3 on open ground still allows straight-away retreat behind western defenders,
        // while rejecting a perpendicular route that skirts past a closer melee threat.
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
    }

    private static void CheckTradeFrontierStoneOrchardThresholds()
    {
        // Trial 6b59cc8d reproduction: Copper uses orchards (0 bakeries all match), has healthy food,
        // and EnsureCastleLayers sets shared != null, ringStage = 1, enclosed = false for the FIRST ring.
        RecordingOrderSink sink;
        var cap = CreateCombatCaptain("The Copper Rider", out sink);
        cap.SetPeaceMinutes(30); // peaceActive = true, peaceEndClock = 72001
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Inn] = 1;
        cap.counts[Bakery] = 0;
        cap.counts[Orchard] = 5;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(18000, 100, true);
        cap.timberOutput.Observe(19500, 110, true);
        cap.foodOutput.Observe(18000, 80, true);
        cap.foodOutput.Observe(19500, 96, true);
        cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        cap.ringStage = 1;
        cap.enclosed = false;
        cap.frontierStoneTarget = 70;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.gold = 650;
        hud.population = 40;
        hud.total_food = 50;
        hud.popularity = 80;
        hud.resources[GoodStone] = 25;
        hud.trade_buy_costs[GoodStone] = 70;
        hud.trade_sell_amounts[GoodStone] = 5;

        CheckCombat(cap.TradeFrontierStone(20000, &hud) &&
            sink.Bought.Count == 1 && sink.Bought[0] == Enums.Goods.STORED_STONE_BLOCKS,
            "allow orchard-economy Copper (0 bakeries, 5 orchards, healthy food, unsealed ringStage 1) to buy first-ring stone at 650g");

        // Also allow first-ring stone when early firing post is confirmed and Inn == 0 if orchards/food are healthy.
        sink.Bought.Clear();
        cap.counts[Inn] = 0;
        cap.frontierEarlyPost = new List<Site> { new Site { X = 665, Y = 448, Mapper = SquareTowerMapper, Confirmed = true } };
        cap.nextStoneTrade = 0;
        CheckCombat(cap.TradeFrontierStone(20400, &hud) &&
            sink.Bought.Count == 1 && sink.Bought[0] == Enums.Goods.STORED_STONE_BLOCKS,
            "do not stall unsealed first-ring stone imports behind postPaid 1500g or missing-inn 900g gate when orchards/food are healthy");
        cap.counts[Inn] = 1;

        // Negative 1: unhealthy food (< population) must still enforce the 900g gate.
        sink.Bought.Clear();
        cap.nextStoneTrade = 0;
        hud.total_food = 34; // < pop 40
        CheckCombat(!cap.TradeFrontierStone(20800, &hud) && sink.Bought.Count == 0,
            "retain 900g stone-import gate for orchard lords when food is below population");
        hud.total_food = 50;

        // Negative 2: too few orchards (< 3) and < 2 bakeries must still enforce the 900g gate.
        sink.Bought.Clear();
        cap.counts[Orchard] = 2;
        cap.nextStoneTrade = 0;
        CheckCombat(!cap.TradeFrontierStone(21200, &hud) && sink.Bought.Count == 0,
            "retain 900g stone-import gate when fewer than 3 orchards and fewer than 2 bakeries exist");
        cap.counts[Orchard] = 5;

        // Negative 3: once first ring is sealed (enclosed == true) or expanding to outer ring (ringStage >= 2),
        // retain the 1500 + 6*pop outer-ring reserve.
        sink.Bought.Clear();
        cap.enclosed = true;
        cap.nextStoneTrade = 0;
        hud.gold = 1200;
        CheckCombat(!cap.TradeFrontierStone(21600, &hud) && sink.Bought.Count == 0,
            "retain 1500 + 6*pop reserve once the first ring is sealed");
        cap.enclosed = false;
        cap.ringStage = 2;
        cap.previousPerimeters.Add(cap.shared);
        cap.nextStoneTrade = 0;
        CheckCombat(!cap.TradeFrontierStone(22000, &hud) && sink.Bought.Count == 0,
            "retain 1500 + 6*pop reserve for outer ringStage 2");
        cap.previousPerimeters.Clear();
        cap.ringStage = 1;

        // Negative 4: late peace (<= 9,000 ticks before peace bell) with confirmed early post still protects war-start army cash.
        sink.Bought.Clear();
        cap.nextStoneTrade = 0;
        hud.game_time = 65000; // 72001 - 65000 = 7001 <= 9000
        hud.gold = 1200;
        CheckCombat(!cap.TradeFrontierStone(65000, &hud) && sink.Bought.Count == 0,
            "preserve war-start cash reserve in the last 9,000 ticks of peace when early post is confirmed");

        // Negative 5: respect pending gold debits via CopperCanSpend inside TryBuyFrontierGoods.
        sink.Bought.Clear();
        cap.nextStoneTrade = 0;
        hud.game_time = 20000;
        hud.gold = 550; // reserve = 350, quote = 70, 550 > 450, but pending 150 -> 550 - 150 - 70 = 330 < 350
        cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 20000, Good = GoodBread, Quantity = 5, QuotedGold = -150 });
        CheckCombat(!cap.TradeFrontierStone(20000, &hud) && sink.Bought.Count == 0,
            "honor pending gold debits before approving Copper stone import");
        cap.pendingTrades.Clear();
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
        set("counts", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("supportCounts", new Dictionary<int, int>());
        set("frontierMoat", new List<MoatCell>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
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
