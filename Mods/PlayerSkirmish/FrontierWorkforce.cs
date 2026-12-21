using System;
using System.Collections.Generic;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private const int WorkplaceRetryTicks=50, HireSettlementTicks=20, EmergencyHireTicks=180;
    private WorkforceBudget workforce=new WorkforceBudget();
    private readonly WorkforceOutput timberOutput=new WorkforceOutput(),foodOutput=new WorkforceOutput();
    private readonly Dictionary<int,int> observedWorkplaceSlots=new Dictionary<int,int>();
    private int nextStaffSurvey, nextWorkforceLog, nextWorkplaceIssue, workforceCommitted,
        nextFrontierHire, nextEmergencyHire;
    private Func<E.multiplayer_stats_export> readScore = GameWorld.ReadScore;
    private int defendersAtKeep;
    private bool regularHireRequested, firstRegularHireObserved;
    private int regularHireBaseTroops = -1, regularHireWindowEnd = -1;
    private int pendingHireGold, pendingHireBaseTroops = -1, pendingHireExpires = -1;

    private void ObserveHireGoldDebit(int clock, int nativeTroopsProduced, int goldCost)
    {
        if (goldCost <= 0) return;
        if (pendingHireGold <= 0 || clock > pendingHireExpires) {
            pendingHireGold = goldCost;
            pendingHireBaseTroops = nativeTroopsProduced;
        } else {
            pendingHireGold += goldCost;
        }
        pendingHireExpires = clock + HireSettlementTicks;
    }

    private int PendingHireGoldDebit(int clock)
    {
        return pendingHireGold > 0 && clock <= pendingHireExpires ? pendingHireGold : 0;
    }

    private void ObserveRegularHireRequest(int clock, int nativeTroopsProduced, int goldCost = 0)
    {
        if (!firstRegularHireObserved) {
            if (!regularHireRequested || clock > regularHireWindowEnd)
                regularHireBaseTroops = nativeTroopsProduced;
            regularHireRequested = true;
            regularHireWindowEnd = clock + HireSettlementTicks;
        }
        ObserveHireGoldDebit(clock, nativeTroopsProduced, goldCost);
    }

    private void ObserveRegularHireCompletion(int clock, int nativeTroopsProduced)
    {
        if (regularHireRequested && !firstRegularHireObserved &&
            clock <= regularHireWindowEnd && nativeTroopsProduced > regularHireBaseTroops)
            firstRegularHireObserved = true;
        if (pendingHireGold > 0 && (clock > pendingHireExpires || nativeTroopsProduced > pendingHireBaseTroops)) {
            pendingHireGold = 0;
            pendingHireExpires = -1;
            pendingHireBaseTroops = -1;
        }
    }

    private void SurveyWorkforce(int tick,E.PlayStateReturnData* hud,Battlefield board,List<Building> own)
    {
        if(frontierName==null || hud->game_time<nextStaffSurvey)return;
        nextStaffSurvey=hud->game_time+40;
        var budget=new WorkforceBudget();
        int quarries=0;
        foreach(var workplace in own) {
            if(workplace.Type==Quarry)quarries++;
            int asleep,assigned,required;
            board.ReadWorkplace(workplace,out asleep,out assigned,out required);
            if(required>0)observedWorkplaceSlots[workplace.Type]=required;
            budget.Observe(workplace.Type,asleep,assigned,required,workplace.Type!=Hunter || localDeer>0);
        }
        workforce=budget;
        if(hud->game_time<nextWorkforceLog)return;
        nextWorkforceLog=hud->game_time+600;
        var score=(readScore ?? GameWorld.ReadScore)();
        ObserveLocalWoodProduction(hud->game_time,score.wood_produced[seat]);
        timberOutput.Observe(hud->game_time,score.wood_produced[seat],budget.TimberStaffed);
        foodOutput.Observe(hud->game_time,score.food_produced[seat],budget.FoodStaffed);
        ObserveQuarryStoneOutput(hud->game_time,score.stone_produced[seat],quarries);
        Log(tick,"Workforce at native "+hud->game_time+": awake "+budget.Awake+
            ", assigned "+budget.Assigned+"/"+budget.Required+
            ", essential vacancies "+budget.EssentialVacancies+
            ", available "+hud->peasants_available_for_troops+", reserve "+budget.Reserve+
            ", native food/wood output "+score.food_produced[seat]+"/"+score.wood_produced[seat]+
            ", population "+hud->population+"/"+hud->housing_cap+", popularity "+hud->popularity+
            " forecast "+hud->upcoming_total_popularity/25.0+
            ", core vacancies "+budget.CoreVacancies+", timber served "+FrontierTimberServed(hud)+
            ", food served "+FrontierFoodServed(hud)+
            (hud->upcoming_total_popularity<0 ? ", falling popularity" : "")+
            (budget.CoreVacancies>0 && hud->peasants_available_for_troops==0 ? ", no recruitable peasants" : "")+
            (budget.CoreVacancies>0 && hud->peasants_available_for_troops>0 ? ", unassigned despite available peasants" : "")+
            (timberOutput.Stalled(hud->game_time) || foodOutput.Stalled(hud->game_time) ?
                ", assigned producer with no recent output, check path, input or storage" : "")+".");
    }

    private int WorkplaceSlots(int type)
    {
        int slots;
        if(observedWorkplaceSlots.TryGetValue(type,out slots))return slots;
        switch(type) {
            case Quarry: case Mill: return 3; // Quarry workers and millers.
            case IronMine: return 2;
            case Woodcutter: case OxTether: case Hunter: case MercenaryPost: case StoneBarracks:
            case Fletcher: case Blacksmith: case Poleturner: case Armourer: case Tanner:
            case Bakery: case Brewer: case Inn: case Well: case WheatFarm: case HopsFarm:
            case Orchard: case DairyFarm: case Chapel: case Church: case Cathedral: return 1;
            default: return 0;
        }
    }

    private int PendingWorkplace(int nativeClock)
    { return nativeClock<nextWorkplaceIssue ? workforceCommitted : 0; }

    private bool WorkforceMayBuild(Plan plan,E.PlayStateReturnData* hud)
    {
        bool stalled=workforce.FoodStaffed && hud->total_food<20 && foodOutput.Stalled(hud->game_time) ||
            workforce.TimberStaffed && hud->resources[GoodWood]<10 && timberOutput.Stalled(hud->game_time);
        if(frontierName==null)return true;
        int slots=WorkplaceSlots(plan.Type), pending=PendingWorkplace(hud->game_time);
        if(plan.Type==StoneBarracks && Count(counts,StoneBarracks)==0 && !stalled && pending==0 &&
            hud->peasants_available_for_troops>=workforce.Reserve+workforce.Vacancies+slots)
            return true;
        return workforce.MayOpen(plan.Type,slots,hud->peasants_available_for_troops,pending,stalled);
    }

    private void ReserveWorkplace(Plan plan,int clock)
    {
        if(frontierName==null)return;
        int slots=WorkplaceSlots(plan.Type);
        if(slots==0)return;
        workforceCommitted=slots;
        nextWorkplaceIssue=clock+WorkplaceRetryTicks;
    }

    private static int UnitGoldCost(Enums.eChimps type, int laddermanCost = 4, int eunuchCost = 100)
    {
        // Native gold costs matching GameData.getChimpGoldCost without requiring Director.instance.
        switch (type) {
            case Enums.eChimps.CHIMP_TYPE_ARCHER: return 12;
            case Enums.eChimps.CHIMP_TYPE_XBOWMAN: return 20;
            case Enums.eChimps.CHIMP_TYPE_SPEARMAN: return 8;
            case Enums.eChimps.CHIMP_TYPE_PIKEMAN: return 20;
            case Enums.eChimps.CHIMP_TYPE_MACEMAN: return 20;
            case Enums.eChimps.CHIMP_TYPE_SWORDSMAN: return 40;
            case Enums.eChimps.CHIMP_TYPE_KNIGHT: return 40;
            case Enums.eChimps.CHIMP_TYPE_LADDERMAN: return laddermanCost > 0 ? laddermanCost : 4;
            case Enums.eChimps.CHIMP_TYPE_ENGINEER: return 30;
            case Enums.eChimps.CHIMP_TYPE_ARAB_BOW: return 75;
            case Enums.eChimps.CHIMP_TYPE_ARAB_SLAVE: return 5;
            case Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER: return 12;
            case Enums.eChimps.CHIMP_TYPE_ARAB_ASSASIN: return 60;
            case Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN: return 80;
            case Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN: return 80;
            case Enums.eChimps.CHIMP_TYPE_ARAB_GRENADIER: return 100;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER: return 40;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEALER: return 100;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH: return eunuchCost > 0 ? eunuchCost : 100;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_AMBUSHER: return 130;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER: return 25;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_HEAVY_CAMEL: return 100;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER: return 50;
            case Enums.eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER: return 80;
            default: return 0;
        }
    }

    private static int UnitGoldCost(Enums.eChimps type, E.PlayStateReturnData* hud)
    {
        return hud == null ? UnitGoldCost(type) : UnitGoldCost(type, hud->laddermanCost, hud->eunuchCost);
    }

    private static bool CopperSpendAllowed(string lord, bool paidSupplyActive, int gold, int pendingGoldDebits,
        int cost, int operatingFloor = 0, bool allowEmergency = false)
    {
        if (lord != "The Copper Rider") return true;
        int remaining = gold - pendingGoldDebits - Math.Max(0, cost);
        if (allowEmergency) return remaining >= 0;
        int floor = paidSupplyActive ? Math.Max(operatingFloor, WorkforceBudget.OperatingCashReserve) : operatingFloor;
        return remaining >= floor;
    }

    private bool CopperCanSpend(E.PlayStateReturnData* hud, int cost, int operatingFloor = 0, bool allowEmergency = false)
    {
        if (frontierName != "The Copper Rider") return true;
        return CopperSpendAllowed(frontierName, CopperPaidSupplyActive(hud), hud->gold,
            PendingGoldDebits(hud->game_time), cost, operatingFloor, allowEmergency);
    }

    private int CopperPaidSupplyReserve(E.PlayStateReturnData* hud)
    {
        if (!CopperPaidSupplyActive(hud)) return 0;
        return WorkforceBudget.OperatingCashReserve + PendingGoldDebits(hud->game_time);
    }

    private static bool CopperRegularHirePreservesPaidSupply(string lord, bool emergency,
        bool paidSupplyActive, int gold, int pendingGoldDebits, int unitGoldCost)
    {
        if (emergency || lord != "The Copper Rider" || !paidSupplyActive) return true;
        return CopperSpendAllowed(lord, true, gold, pendingGoldDebits, unitGoldCost, 0, false);
    }

    private bool RecruitFrontierUnit(int tick,E.PlayStateReturnData* hud,Enums.eChimps type,bool emergency=false)
    {
        bool paidSupplyActive = CopperPaidSupplyActive(hud);
        int allUnitCost = UnitGoldCost(type, hud);
        int unitCost = frontierName == "The Copper Rider" ? allUnitCost : 0;
        int pendingDebits = PendingGoldDebits(hud->game_time);
        int wartimeBreadFloor = WartimeBreadEmergencyCashFloor(hud);
        if (wartimeBreadFloor > 0 && (!emergency || hud->total_food <= EmergencyFoodTriggerAtOrBelow) &&
            hud->gold - pendingDebits - allUnitCost < wartimeBreadFloor)
            return false;
        if (!CopperRegularHirePreservesPaidSupply(frontierName, emergency, paidSupplyActive,
            hud->gold, pendingDebits, unitCost))
            return false;
        bool trackBreadHireDebit = wartimeBreadFloor > 0 && allUnitCost > 0;
        if ((frontierName == "The Copper Rider" && ((!emergency && !firstRegularHireObserved) || (paidSupplyActive && unitCost > 0))) ||
            trackBreadHireDebit) {
            var score = readScore != null ? readScore() : default(E.multiplayer_stats_export);
            int debitCost = frontierName == "The Copper Rider" ? unitCost : allUnitCost;
            if (!emergency && frontierName == "The Copper Rider")
                ObserveRegularHireRequest(hud->game_time, score.troops_produced[seat], debitCost);
            else
                ObserveHireGoldDebit(hud->game_time, score.troops_produced[seat], debitCost);
        }
        playerOrders.Recruit(type,1);
        RecordFrontierHireInCensus((int)type,tick);
        nextFrontierHire=hud->game_time+HireSettlementTicks;
        Log(tick,"Estate seat "+seat+", keep owner "+home.Owner+", native "+hud->game_time+
            ", "+(emergency ? "emergency" : "regular")+" recruit request "+type+
            ", available "+hud->peasants_available_for_troops+", reserve "+workforce.Reserve+".");
        return true;
    }

    private int EmergencyBreadCashFloor(E.PlayStateReturnData* hud, bool closeAssault)
    {
        // Match FrontierEconomy.ShouldBuyFrontierBread: always preserve at least one emergency
        // bread purchase at Math.Max(40, live bread quote) under close assault (and >= 55g wartime
        // Bread floor when Market stands at food <= 10), and two bread purchases outside close assault.
        int breadQuote = Math.Max(40, GoodBuyQuote(hud, Enums.Goods.STORED_FOOD_BREAD));
        int baseFloor = closeAssault ? breadQuote : breadQuote * 2;
        if (hud != null && hud->total_food <= EmergencyFoodTriggerAtOrBelow) {
            int wartimeFloor = WartimeBreadEmergencyCashFloor(hud);
            if (wartimeFloor > baseFloor) baseFloor = wartimeFloor;
        }
        return baseFloor;
    }

    private void RecruitWorkforceEmergency(int tick,E.PlayStateReturnData* hud)
    {
        int clock=hud->game_time;
        if(peaceActive || !WorkforceBudget.EmergencyAllowance(emergencyWorkforceHires,clock,nextEmergencyHire) ||
            !workforce.MayHireDefender(hud->peasants_available_for_troops,
                PendingWorkplace(clock),closeWorkforceThreat,defendersAtKeep))return;
        int pendingDebits=PendingGoldDebits(clock);
        int stockedFloor=EmergencyBreadCashFloor(hud,true);
        int stockedCash=hud->gold-pendingDebits-stockedFloor;
        int cash=hud->gold-pendingDebits-(hud->total_food<20 ? 300 : hud->total_food<40 ? 225 : 75);
        int type=0;
        if(Count(counts,StoneBarracks)>0 && hud->resources[GoodCrossbows]>0 && hud->resources[GoodLeatherArmour]>0 && stockedCash>=20)
            type=Crossbowman;
        else if(Count(counts,StoneBarracks)>0 && hud->resources[GoodPikes]>0 && hud->resources[GoodMetalArmour]>0 && stockedCash>=20)
            type=Pikeman;
        else if(Count(counts,MercenaryPost)>0 && cash>=85)type=Bow;
        else if(Count(counts,BedouinStockade)>0 && cash>=40)type=BedouinSkirmisher;
        else if(Count(counts,MercenaryPost)>0 && cash>=40)type=Sling;
        if(type==0)return;
        RecruitFrontierUnit(tick,hud,(Enums.eChimps)type,true);
        emergencyWorkforceHires++;
        nextEmergencyHire=clock+EmergencyHireTicks;
        Log(tick,"Emergency defender requested at native "+clock+" under close pressure from "+closeWorkforceThreat+".");
    }
}
