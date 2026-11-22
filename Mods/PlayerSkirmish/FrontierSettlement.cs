using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Mapper = Enums.eMappers;
using Structure = Enums.eStructs;

public sealed unsafe partial class Captain
{
    private const int Hovel = (int)Structure.STRUCT_HOVEL;
    private const int Hunter = (int)Structure.STRUCT_HUNTERS_HUT;
    private const int HuntingRadius = 75;
    private const int SettlementOrderWindow = 80;
    private int nextWildlifeSurvey, nextSettlementLog, localDeer;
    private bool hovelAvailable, hunterAvailable, surveyedSettlement;
    private readonly Dictionary<int, SettlementRequest> settlementRequests =
        new Dictionary<int, SettlementRequest>();

    private sealed class SettlementRequest
    {
        public int X, Y, Expires;
        public string Name;
        public HashSet<uint> Existing;
    }

    private void SurveyFrontierSettlement(int tick, E.PlayStateReturnData* hud, Battlefield board, List<Building> own)
    {
        if (frontierName == null) return;
        foreach (int type in settlementRequests.Keys.ToArray()) {
            SettlementRequest request;
            if (!settlementRequests.TryGetValue(type, out request)) continue;
            var built = own.FirstOrDefault(b => b.Type == type && !request.Existing.Contains(b.Serial) &&
                Math.Max(Math.Abs(b.X - request.X), Math.Abs(b.Y - request.Y)) <= 4);
            if (built == null && hud->game_time < request.Expires) continue;
            settlementRequests.Remove(type);
            if (built == null) {
                EstateBuildMiss(type, request.Name, tick, hud, "native placement unconfirmed");
            } else {
                estateRetries.Remove(type);
                Log(tick,"Estate seat "+seat+" observed "+request.Name+" at native "+hud->game_time+
                    " for "+request.X+","+request.Y+" as structure "+built.Id+" serial "+built.Serial+".");
            }
        }
        if (hud->game_time >= nextWildlifeSurvey) {
            nextWildlifeSurvey = hud->game_time + 300;
            localDeer = board.CountLivingDeerNear(home.X, home.Y, HuntingRadius);
            hunterAvailable = E.IsMapperAvailable((int)Mapper.MAPPER_HUNTER);
            hovelAvailable = E.IsMapperAvailable((int)Mapper.MAPPER_HOVEL);
        }
        if (hud->game_time < nextSettlementLog) return;
        nextSettlementLog = hud->game_time + 600;
        Log(tick, "Settlement " + (surveyedSettlement ? "survey" : "before automation") + " at native " +
            hud->game_time + ": population " + hud->population + "/" + hud->housing_cap +
            ", available " + hud->peasants_available_for_troops + ", popularity " + hud->popularity +
            ", food " + hud->total_food + ", wood " + hud->resources[2] + ", local deer " + localDeer +
            ", hunter mapper " + hunterAvailable + ", hovel mapper " + hovelAvailable +
            ", hovels " + own.Count(b => b.Type == Hovel) + ", hunters " + own.Count(b => b.Type == Hunter) +
            ", hovel sites tried " + Count(trials, Hovel) + ".");
        surveyedSettlement = true;
    }

    private bool CanPlanFrontierHousing(int tick, E.PlayStateReturnData* hud)
    {
        int last;
        return hovelAvailable && EstateBuildReadyForHovel(hud) && SettlementBuildPolicy.MayAddHousing(hud->population, hud->housing_cap) &&
            !settlementRequests.ContainsKey(Hovel) &&
            (!lastTrial.TryGetValue(Hovel, out last) || tick - last >= 40);
    }

    private bool EstateBuildReadyForHovel(E.PlayStateReturnData* hud)
    {
        EstateRetry retry;
        return !estateRetries.TryGetValue(Hovel,out retry) || retry.Ready(hud->game_time);
    }

    private bool TryFrontierSettlementBuild(Plan plan, int tick, E.PlayStateReturnData* hud, List<Building> own,
        Battlefield board, int x, int y, string why)
    {
        // The human build menu calls the same managed availability check.
        bool permitted = E.IsMapperAvailable((int)plan.Building.Mapper);
        if (plan.Type == Hovel) {
            hovelAvailable = permitted;
        } else if (plan.Type == Hunter) {
            hunterAvailable = permitted;
            if (permitted) localDeer = board.CountLivingDeerNear(home.X, home.Y, HuntingRadius);
            if (permitted && SettlementBuildPolicy.HuntingGoal(plan.Goal + ExtraCapacity(plan), localDeer, permitted) <=
                Count(counts, Hunter)) {
                EstateBuildMiss(plan,tick,hud,"local deer can no longer support another hut");
                return false;
            }
        }
        if (!permitted) {
            EstateBuildMiss(plan,tick,hud,"native mapper unavailable");
            return false;
        }

        var existing = new HashSet<uint>(own.Where(b => b.Type == plan.Type).Select(b => b.Serial));
        int status = playerOrders.RequestBuild(plan.Building, x, y);
        LogEstateOrder(tick,hud,plan.Name,(int)plan.Building.Mapper,x,y,why+
            ", native mapper allowed, raw status "+status+", population "+hud->population+"/"+hud->housing_cap);
        if (status < 0) {
            EstateBuildMiss(plan,tick,hud,"native placement response "+status);
            return true;
        }
        settlementRequests[plan.Type] = new SettlementRequest {
            X = x, Y = y, Expires = hud->game_time + SettlementOrderWindow, Existing = existing, Name = plan.Name
        };
        ReserveWorkplace(plan, hud->game_time);
        return true;
    }

}
