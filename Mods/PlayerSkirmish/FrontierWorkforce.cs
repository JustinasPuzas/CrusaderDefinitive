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

    private void ObserveRegularHireRequest(int clock, int nativeTroopsProduced)
    {
        if (firstRegularHireObserved) return;
        if (!regularHireRequested || clock > regularHireWindowEnd)
            regularHireBaseTroops = nativeTroopsProduced;
        regularHireRequested = true;
        regularHireWindowEnd = clock + HireSettlementTicks;
    }

    private void ObserveRegularHireCompletion(int clock, int nativeTroopsProduced)
    {
        if (regularHireRequested && !firstRegularHireObserved &&
            clock <= regularHireWindowEnd && nativeTroopsProduced > regularHireBaseTroops)
            firstRegularHireObserved = true;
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

    private void RecruitFrontierUnit(int tick,E.PlayStateReturnData* hud,Enums.eChimps type,bool emergency=false)
    {
        if (!emergency && !firstRegularHireObserved) {
            var score = GameWorld.ReadScore();
            ObserveRegularHireRequest(hud->game_time, score.troops_produced[seat]);
        }
        playerOrders.Recruit(type,1);
        nextFrontierHire=hud->game_time+HireSettlementTicks;
        Log(tick,"Estate seat "+seat+", keep owner "+home.Owner+", native "+hud->game_time+
            ", "+(emergency ? "emergency" : "regular")+" recruit request "+type+
            ", available "+hud->peasants_available_for_troops+", reserve "+workforce.Reserve+".");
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
