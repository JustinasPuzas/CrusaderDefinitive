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
        foreach(var workplace in own) {
            int asleep,assigned,required;
            board.ReadWorkplace(workplace,out asleep,out assigned,out required);
            if(required>0)observedWorkplaceSlots[workplace.Type]=required;
            budget.Observe(workplace.Type,asleep,assigned,required,workplace.Type!=Hunter || localDeer>0);
        }
        workforce=budget;
        if(hud->game_time<nextWorkforceLog)return;
        nextWorkforceLog=hud->game_time+600;
        var score=GameWorld.ReadScore();
        timberOutput.Observe(hud->game_time,score.wood_produced[seat],budget.TimberStaffed);
        foodOutput.Observe(hud->game_time,score.food_produced[seat],budget.FoodStaffed);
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
            case 20: case 34: return 3; // Quarry workers and millers.
            case 5: return 2;
            case 3: case 4: case 7: case 8: case 9: case 12: case 13: case 14:
            case 15: case 16: case 17: case 18: case 22: case 27: case 30: case 31:
            case 32: case 33: return 1;
            default: return 0;
        }
    }

    private int PendingWorkplace(int nativeClock)
    { return nativeClock<nextWorkplaceIssue ? workforceCommitted : 0; }

    private bool WorkforceMayBuild(Plan plan,E.PlayStateReturnData* hud)
    {
        bool stalled=workforce.FoodStaffed && hud->total_food<20 && foodOutput.Stalled(hud->game_time) ||
            workforce.TimberStaffed && hud->resources[2]<10 && timberOutput.Stalled(hud->game_time);
        return frontierName==null || workforce.MayOpen(plan.Type,WorkplaceSlots(plan.Type),
            hud->peasants_available_for_troops,PendingWorkplace(hud->game_time),stalled);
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
        switch ((int)type) {
            case 22: return 12; // CHIMP_TYPE_ARCHER
            case 23: return 20; // CHIMP_TYPE_XBOWMAN
            case 24: return 8;  // CHIMP_TYPE_SPEARMAN
            case 25: return 20; // CHIMP_TYPE_PIKEMAN
            case 26: return 20; // CHIMP_TYPE_MACEMAN
            case 27: return 40; // CHIMP_TYPE_SWORDSMAN
            case 28: return 40; // CHIMP_TYPE_KNIGHT
            case 29: return laddermanCost > 0 ? laddermanCost : 4; // CHIMP_TYPE_LADDERMAN
            case 30: return 30; // CHIMP_TYPE_ENGINEER
            case 70: return 75; // CHIMP_TYPE_ARAB_BOW
            case 71: return 5;  // CHIMP_TYPE_ARAB_SLAVE
            case 72: return 12; // CHIMP_TYPE_ARAB_SLINGER
            case 73: return 60; // CHIMP_TYPE_ARAB_ASSASIN
            case 74: return 80; // CHIMP_TYPE_ARAB_HORSEMAN
            case 75: return 80; // CHIMP_TYPE_ARAB_SWORDSMAN
            case 76: return 100; // CHIMP_TYPE_ARAB_GRENADIER
            case 78: return 40; // CHIMP_TYPE_BEDOUIN_CAMEL_LANCER
            case 79: return 100; // CHIMP_TYPE_BEDOUIN_HEALER
            case 80: return eunuchCost > 0 ? eunuchCost : 100; // CHIMP_TYPE_BEDOUIN_EUNUCH
            case 81: return 130; // CHIMP_TYPE_BEDOUIN_AMBUSHER
            case 82: return 25; // CHIMP_TYPE_BEDOUIN_SKIRMISHER
            case 83: return 100; // CHIMP_TYPE_BEDOUIN_HEAVY_CAMEL
            case 84: return 50; // CHIMP_TYPE_BEDOUIN_SAPPER
            case 85: return 80; // CHIMP_TYPE_BEDOUIN_DEMOLISHER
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
        int unitCost = frontierName == "The Copper Rider" ? UnitGoldCost(type, hud) : 0;
        if (!CopperRegularHirePreservesPaidSupply(frontierName, emergency, paidSupplyActive,
            hud->gold, PendingGoldDebits(hud->game_time), unitCost))
            return false;
        if (frontierName == "The Copper Rider" && ((!emergency && !firstRegularHireObserved) || (paidSupplyActive && unitCost > 0))) {
            var score = GameWorld.ReadScore();
            if (!emergency)
                ObserveRegularHireRequest(hud->game_time, score.troops_produced[seat], unitCost);
            else
                ObserveHireGoldDebit(hud->game_time, score.troops_produced[seat], unitCost);
        }
        playerOrders.Recruit(type,1);
        nextFrontierHire=hud->game_time+HireSettlementTicks;
        Log(tick,"Estate seat "+seat+", keep owner "+home.Owner+", native "+hud->game_time+
            ", "+(emergency ? "emergency" : "regular")+" recruit request "+type+
            ", available "+hud->peasants_available_for_troops+", reserve "+workforce.Reserve+".");
        return true;
    }

    private void RecruitWorkforceEmergency(int tick,E.PlayStateReturnData* hud)
    {
        int clock=hud->game_time;
        if(peaceActive || !WorkforceBudget.EmergencyAllowance(emergencyWorkforceHires,clock,nextEmergencyHire) ||
            !workforce.MayHireDefender(hud->peasants_available_for_troops,
                PendingWorkplace(clock),closeWorkforceThreat,defendersAtKeep))return;
        int cash=hud->gold-(hud->total_food<20 ? 300 : hud->total_food<40 ? 225 : 75);
        int type=0;
        if(Count(counts,9)>0 && hud->resources[18]>0 && hud->resources[23]>0 && cash>=20)
            type=(int)Enums.eChimps.CHIMP_TYPE_XBOWMAN;
        else if(Count(counts,9)>0 && hud->resources[20]>0 && hud->resources[24]>0 && cash>=20)
            type=(int)Enums.eChimps.CHIMP_TYPE_PIKEMAN;
        else if(Count(counts,8)>0 && cash>=85)type=Bow;
        else if(Count(counts,108)>0 && cash>=40)type=82;
        else if(Count(counts,8)>0 && cash>=40)type=Sling;
        if(type==0)return;
        RecruitFrontierUnit(tick,hud,(Enums.eChimps)type,true);
        emergencyWorkforceHires++;
        nextEmergencyHire=clock+EmergencyHireTicks;
        Log(tick,"Emergency defender requested at native "+clock+" under close pressure from "+closeWorkforceThreat+".");
    }
}
