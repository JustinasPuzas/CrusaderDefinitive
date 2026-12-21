using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private Dictionary<int, ClearanceSector> clearanceSectors;
    private Dictionary<int, ClearanceSector> moatClearanceSectors;
    private HashSet<uint> clearanceParty;
    private int clearanceActiveSectorKey = -1;
    private int clearanceStartedTick;
    private int clearanceInitialCount;
    private int clearanceNextOrder;
    private int clearanceLastProblemTick = -1;

    private Dictionary<int, ClearanceSector> ClearanceSectors
    {
        get { return clearanceSectors ?? (clearanceSectors = new Dictionary<int, ClearanceSector>()); }
    }

    private Dictionary<int, ClearanceSector> MoatClearanceSectors
    {
        get { return moatClearanceSectors ?? (moatClearanceSectors = new Dictionary<int, ClearanceSector>()); }
    }

    private HashSet<uint> ClearanceParty
    {
        get { return clearanceParty ?? (clearanceParty = new HashSet<uint>()); }
    }

    private bool ClearancePartyReserved(Soldier unit)
    {
        return unit != null && clearanceParty != null && clearanceParty.Contains(unit.Serial);
    }

    private static bool ClearanceHasSerial(HashSet<uint> set, uint serial)
    {
        return set != null && set.Contains(serial);
    }

    private bool ClearanceUnitReservedElsewhere(Soldier unit)
    {
        if (unit == null) return true;
        uint serial = unit.Serial;
        if (ClearanceHasSerial(frontierHomeGuard, serial) ||
            ClearanceHasSerial(reliefParty, serial) ||
            ClearanceHasSerial(reliefHomeGuard, serial) ||
            ClearanceHasSerial(towerWatch, serial) ||
            ClearanceHasSerial(castleFlank, serial) ||
            ClearanceHasSerial(castlePosting, serial) ||
            ClearanceHasSerial(batteryScreen, serial) ||
            ClearanceHasSerial(breachParty, serial) ||
            ClearanceHasSerial(resourcePatrol, serial) ||
            ClearanceHasSerial(frontierColumn, serial) ||
            ClearanceHasSerial(frontierDiggers, serial) ||
            ClearanceHasSerial(gateCompany, serial) ||
            ClearanceHasSerial(raidTroops, serial) ||
            ClearanceHasSerial(raidScreen, serial) ||
            ClearanceHasSerial(siegeCoverTroops, serial))
            return true;
        if (riderMoves != null && riderMoves.Any(move => move.Starts != null && move.Starts.ContainsKey(serial)))
            return true;
        return false;
    }

    private bool ClearanceHasEnemy(int x, int y, int mapper, int structureType, int dynamicExtra,
        bool isMoatAction, bool siegeThreat, bool useClearRadius, List<Soldier> foes)
    {
        if (foes == null || foes.Count == 0) return false;
        for (int i = 0; i < foes.Count; i++)
        {
            var foe = foes[i];
            if (foe == null || !Opposes(foe.Owner)) continue;
            bool hit = useClearRadius
                ? ClearancePolicy.IsEnemyWithinClearRadius(x, y, mapper, structureType, foe.X, foe.Y, dynamicExtra, isMoatAction, siegeThreat)
                : ClearancePolicy.IsFootprintEnemyBlocked(x, y, mapper, structureType, foe.X, foe.Y, dynamicExtra, isMoatAction, siegeThreat);
            if (hit) return true;
        }
        return false;
    }

    private bool ClearanceSiegeThreatPresent(List<Soldier> foes)
    {
        if (siegeEngines > 0) return true;
        if (foes == null) return false;
        for (int i = 0; i < foes.Count; i++)
        {
            var foe = foes[i];
            if (foe != null && Opposes(foe.Owner) && Siege(foe.Type)) return true;
        }
        return false;
    }

    // Calibrated DE 2.8.2 (b1cba4cf) live Euclidean check for any build/repair site.
    // Headless problem_build == 0, so we ALWAYS evaluate live enemy distance directly
    // AND also widen dynamically if live problem_build != 0 is observed.
    // During PeaceActive, do NOT deadlock P1 fortification via Clearance FSM pauses over
    // unattackable peace-time map outposts (with 0 recruits); native R=15.0 refusals are
    // handled cleanly via bypass/shift/blacklist instead.
    private bool IsBuildSiteContestedByClearance(int tick, int x, int y, int mapper, int structureType, List<Soldier> foes, bool emergencyBreachRepair = false)
    {
        if (peaceActive) return false;
        int key = ClearancePolicy.SectorKey(x, y);
        var sectors = ClearanceSectors;
        ClearanceSector sector;
        if (!sectors.TryGetValue(key, out sector) || !sector.Active)
            sector = ClearancePolicy.CreateSector(x, y, mapper, structureType, false, false, tick);

        bool inTrigger = ClearanceHasEnemy(x, y, mapper, structureType, sector.DynamicExtra, false, false, false, foes);
        bool inClear = inTrigger || ClearanceHasEnemy(x, y, mapper, structureType, sector.DynamicExtra, false, false, true, foes);

        // Per-site / per-sector isolation: if this sector is tracking a distant contested focus tile (> 6 tiles away)
        // and this specific site has no enemy within R_clear, let this uncontested site build without mutating the
        // contested focus sector's state.
        bool nearFocus = sector.State == ClearanceState.Clear ||
            SupportDistance(x, y, sector.FocusX, sector.FocusY) <= 6;
        if (!nearFocus && !inTrigger && !inClear)
            return false;

        // If the sector is already tracking a nearby focus tile (<= 6 tiles), preserve hysteresis around that focus tile.
        // Never allow moat clearance radii (36-60t) to contaminate masonry wall/gate/tower build sectors.
        if (sector.State != ClearanceState.Clear && nearFocus && (sector.FocusX != x || sector.FocusY != y))
        {
            if (!inClear && ClearanceHasEnemy(sector.FocusX, sector.FocusY, sector.Mapper, sector.StructureType,
                sector.DynamicExtra, false, false, true, foes))
                inClear = true;
        }

        // Observe live non-headless problem_build if terrain reader is wired (never invoke native P/Invoke when null).
        if (layerTerrain != null && GameWorld.ContainsCoordinate(x, y))
        {
            var tile = layerTerrain(x, y);
            if (tile.problem_build != 0 && tick != clearanceLastProblemTick &&
                HasEnemyNearBuildProblemBand(x, y, mapper, foes, structureType))
            {
                clearanceLastProblemTick = tick;
                int baseTrigger = ClearancePolicy.BaseTriggerRadius(mapper, structureType, false, false);
                ClearancePolicy.ReportProblemBuild(ref sector, tick, baseTrigger);
                sector.FocusX = x;
                sector.FocusY = y;
                sector.Mapper = mapper;
                sector.StructureType = structureType;
                sector.IsMoatAction = false;
                sectors[key] = sector;
                return true;
            }
        }

        if (sector.State == ClearanceState.Clear && inTrigger)
        {
            int baseTrigger = ClearancePolicy.BaseTriggerRadius(mapper, structureType, false, false);
            sector.FocusX = x;
            sector.FocusY = y;
            sector.Mapper = mapper;
            sector.StructureType = structureType;
            sector.IsMoatAction = false;
            sector.TriggerRadius = baseTrigger + sector.DynamicExtra;
            sector.ClearRadius = sector.TriggerRadius + ClearancePolicy.ClearanceHysteresisExtra;
        }

        ClearancePolicy.AdvanceSector(ref sector, tick, inTrigger, inClear, false, false);
        sectors[key] = sector;
        // Emergency breach repairs (re-sealing a destroyed gate/wall) register contested sectors so clearance
        // sorties engage campers inside R_trigger, but immediately re-seal once enemies exit R_trigger without
        // waiting out the 300t VerifyClear cooldown used for normal new construction.
        return emergencyBreachRepair ? inTrigger : sector.State != ClearanceState.Clear;
    }

    private bool IsMoatSiteContestedByClearance(int tick, int x, int y, List<Soldier> troops)
    {
        if (peaceActive) return false;
        int key = ClearancePolicy.SectorKey(x, y);
        var sectors = MoatClearanceSectors;
        bool siegeThreat = ClearanceSiegeThreatPresent(troops);
        ClearanceSector sector;
        if (!sectors.TryGetValue(key, out sector) || !sector.Active)
            sector = ClearancePolicy.CreateSector(x, y, ClearancePolicy.MapperMoat, 0, true, siegeThreat, tick);

        bool inTrigger = ClearanceHasEnemy(x, y, ClearancePolicy.MapperMoat, 0, sector.DynamicExtra, true, siegeThreat, false, troops);
        bool inClear = inTrigger || ClearanceHasEnemy(x, y, ClearancePolicy.MapperMoat, 0, sector.DynamicExtra, true, siegeThreat, true, troops);

        if (sector.State == ClearanceState.Clear && inTrigger)
        {
            int baseTrigger = ClearancePolicy.BaseTriggerRadius(ClearancePolicy.MapperMoat, 0, true, siegeThreat);
            sector.FocusX = x;
            sector.FocusY = y;
            sector.Mapper = ClearancePolicy.MapperMoat;
            sector.StructureType = 0;
            sector.IsMoatAction = true;
            sector.TriggerRadius = baseTrigger + sector.DynamicExtra;
            sector.ClearRadius = sector.TriggerRadius + ClearancePolicy.ClearanceHysteresisExtra;
        }

        ClearancePolicy.AdvanceSector(ref sector, tick, inTrigger, inClear, false, false);
        sectors[key] = sector;
        return sector.State != ClearanceState.Clear;
    }

    private bool HasEnemyNearBuildProblemBand(int x, int y, int mapper, List<Soldier> foes, int structureType = 0)
    {
        return ClearanceHasEnemy(x, y, mapper, structureType, ClearancePolicy.MaxDynamicExtra, false, false, false, foes);
    }

    private void ReportBuildSiteProblemBuild(int tick, int x, int y, int mapper, int structureType = 0)
    {
        if (peaceActive) return;
        int key = ClearancePolicy.SectorKey(x, y);
        var sectors = ClearanceSectors;
        ClearanceSector sector;
        if (!sectors.TryGetValue(key, out sector) || !sector.Active)
            sector = ClearancePolicy.CreateSector(x, y, mapper, structureType, false, false, tick);
        sector.FocusX = x;
        sector.FocusY = y;
        sector.Mapper = mapper;
        sector.StructureType = structureType;
        sector.IsMoatAction = false;
        int baseTrigger = ClearancePolicy.BaseTriggerRadius(mapper, structureType, false, false);
        ClearancePolicy.ReportProblemBuild(ref sector, tick, baseTrigger);
        sectors[key] = sector;
    }

    private List<Soldier> CollectSectorClearanceFoes(ClearanceSector sector, List<Soldier> foes, bool siegeThreat)
    {
        var result = new List<Soldier>();
        if (foes == null || foes.Count == 0) return result;
        for (int i = 0; i < foes.Count; i++)
        {
            var foe = foes[i];
            if (foe == null || !Opposes(foe.Owner)) continue;
            if (ClearancePolicy.IsEnemyWithinClearRadius(sector.FocusX, sector.FocusY, sector.Mapper,
                sector.StructureType, foe.X, foe.Y, sector.DynamicExtra, sector.IsMoatAction, siegeThreat))
                result.Add(foe);
        }
        return result;
    }

    private void RefreshClearanceSectorTable(Dictionary<int, ClearanceSector> table, int tick, List<Soldier> foes, bool siegeThreat)
    {
        if (table == null || table.Count == 0) return;
        var keys = table.Keys.ToList();
        for (int i = 0; i < keys.Count; i++)
        {
            int key = keys[i];
            var sector = table[key];
            if (!sector.Active) continue;
            bool inTrigger = ClearanceHasEnemy(sector.FocusX, sector.FocusY, sector.Mapper, sector.StructureType,
                sector.DynamicExtra, sector.IsMoatAction, siegeThreat, false, foes);
            bool inClear = inTrigger || ClearanceHasEnemy(sector.FocusX, sector.FocusY, sector.Mapper, sector.StructureType,
                sector.DynamicExtra, sector.IsMoatAction, siegeThreat, true, foes);
            ClearancePolicy.AdvanceSector(ref sector, tick, inTrigger, inClear, false, false);
            if (sector.State == ClearanceState.Clear && sector.DynamicExtra == 0 && tick - sector.StateEnteredTick > 12000)
                table.Remove(key);
            else
                table[key] = sector;
        }
    }

    private void RefreshClearanceSectors(int tick, List<Soldier> foes, bool siegeThreat)
    {
        RefreshClearanceSectorTable(clearanceSectors, tick, foes, siegeThreat);
        RefreshClearanceSectorTable(moatClearanceSectors, tick, foes, siegeThreat);
    }

    // Wired in Strategy.Maneuver right after StationFrontierGuard.
    // Enforces: <= 40% surplus, >= 1.35x local threat, homeReserve >= 16, and ProtectFrontierLord priority.
    private bool RunContestedBuildClearance(int tick, List<Soldier> ours, List<Soldier> foes, List<Building> buildings)
    {
        if (peaceActive || home == null || ours == null) return false;
        var partySet = ClearanceParty;
        bool siegeThreat = ClearanceSiegeThreatPresent(foes);
        RefreshClearanceSectors(tick, foes, siegeThreat);

        // 1. Manage any active clearance sortie.
        if (partySet.Count > 0)
        {
            var men = ours.Where(u => partySet.Contains(u.Serial)).ToList();
            partySet.IntersectWith(men.Select(u => u.Serial));
            bool lordEndangered = FrontierLordEndangered(foes);
            ClearanceSector activeSector = default(ClearanceSector);
            bool hasSector = clearanceSectors != null && clearanceSectors.TryGetValue(clearanceActiveSectorKey, out activeSector);

            if (men.Count == 0 || !hasSector)
            {
                partySet.Clear();
                clearanceActiveSectorKey = -1;
                return false;
            }

            // Sector reached VerifyClear or Clear: release the sortie cleanly (recall if far from keep).
            if (activeSector.State == ClearanceState.VerifyClear || activeSector.State == ClearanceState.Clear)
            {
                partySet.Clear();
                clearanceActiveSectorKey = -1;
                var far = men.Where(u => u.Distance(home.X + 3, home.Y + 3) > 28).ToList();
                if (far.Count > 0 && activeOrder == null && drawing == null)
                {
                    Order(tick, "Recall clearance sortie", far, home.X + 3, home.Y + 3, new int[0]);
                    return true;
                }
                return false;
            }

            var activeFoes = CollectSectorClearanceFoes(activeSector, foes, siegeThreat);
            double localThreat = activeFoes.Count > 0 ? Math.Max(1.0, CastleStrength(activeFoes)) : 0.0;
            bool heavyLosses = clearanceInitialCount > 0 && men.Count * 3 < clearanceInitialCount * 2;
            bool timedOut = tick - clearanceStartedTick > 3600;
            bool outmatched = localThreat > 0.0 && CastleStrength(men) < localThreat * 1.15;

            if (lordEndangered || castleDefenseStarted > 0 || heavyLosses || timedOut || outmatched)
            {
                ClearancePolicy.AdvanceSector(ref activeSector, tick, true, activeFoes.Count > 0, false, true);
                clearanceSectors[clearanceActiveSectorKey] = activeSector;
                partySet.Clear();
                clearanceActiveSectorKey = -1;
                if (activeOrder == null && drawing == null)
                {
                    var recall = men.Where(u => u.Distance(home.X + 3, home.Y + 3) > 10).ToList();
                    if (recall.Count > 0)
                    {
                        Order(tick, "Recall clearance sortie", recall, home.X + 3, home.Y + 3, new int[0]);
                        Log(tick, "Contested-zone clearance aborted and recalled (" +
                            (lordEndangered ? "lord endangered" : castleDefenseStarted > 0 ? "castle under assault" : heavyLosses ? "casualties" : outmatched ? "outmatched" : "timeout") + ").");
                        return true;
                    }
                }
                return false;
            }

            if (tick >= clearanceNextOrder && activeFoes.Count > 0 && activeOrder == null && drawing == null)
            {
                var target = activeFoes
                    .OrderBy(u => u.Distance(activeSector.FocusX, activeSector.FocusY))
                    .ThenBy(u => u.Serial)
                    .First();
                Order(tick, "Clear contested build zone", men, target.X, target.Y, new[] { target.Id });
                clearanceNextOrder = tick + 400;
                activeSector.LastOrderTick = tick;
                clearanceSectors[clearanceActiveSectorKey] = activeSector;
                return true;
            }
            return false;
        }

        // 2. Do not dispatch a new clearance sortie if lord is endangered, castle defense is active,
        //    or no 16x16 sector is currently Contested.
        if (FrontierLordEndangered(foes) || castleDefenseStarted > 0) return false;
        if (clearanceSectors == null || clearanceSectors.Count == 0) return false;

        var candidates = clearanceSectors
            .Where(kv => kv.Value.Active && kv.Value.State == ClearanceState.Contested)
            .OrderBy(kv => SupportDistance(kv.Value.FocusX, kv.Value.FocusY, home.X + 3, home.Y + 3))
            .ThenBy(kv => kv.Key)
            .ToList();
        if (candidates.Count == 0) return false;

        var readTower = castleTerrain ?? layerTerrain;
        var forts = (buildings != null && readTower != null)
            ? buildings.Where(b => b.Owner == seat && TeamEnclosure.Tower(b.Type)).ToList()
            : null;
        var eligible = ours.Where(u =>
                FieldSoldier(u) &&
                !ClearanceUnitReservedElsewhere(u) &&
                !(forts != null && forts.Count > 0 && CastleShooter(u) &&
                    forts.Any(t => readTower(u.X, u.Y).structure_layer == t.Id)) &&
                (u.MaxHealth == 0 || (double)u.Health / u.MaxHealth >= 0.75))
            .ToList();
        if (eligible.Count == 0) return false;

        int homeGuardCount = frontierHomeGuard != null ? frontierHomeGuard.Count : 0;
        int maxDispatch = ClearancePolicy.ComputeClearanceDispatchBudget(homeGuardCount, eligible.Count);
        if (maxDispatch <= 0) return false;

        for (int i = 0; i < candidates.Count; i++)
        {
            int key = candidates[i].Key;
            var sector = candidates[i].Value;
            var sectorFoes = CollectSectorClearanceFoes(sector, foes, siegeThreat);
            if (sectorFoes.Count == 0) continue;

            double threatStrength = Math.Max(1.0, CastleStrength(sectorFoes));
            double requiredStrength = threatStrength * ClearancePolicy.MinForceRatio;

            var orderedEligible = eligible
                .OrderBy(u => u.Distance(sector.FocusX, sector.FocusY))
                .ThenByDescending(CastleUnitStrength)
                .ThenBy(u => u.Serial)
                .Take(maxDispatch)
                .ToList();

            var party = new List<Soldier>();
            double partyStrength = 0.0;
            for (int j = 0; j < orderedEligible.Count; j++)
            {
                party.Add(orderedEligible[j]);
                partyStrength += CastleUnitStrength(orderedEligible[j]);
                if (partyStrength >= requiredStrength) break;
            }
            if (party.Count == 0 || partyStrength < requiredStrength) continue;

            // Avoid trapping a ground clearance sortie behind closed own gates when clearing outside.
            if (buildings != null && shared != null &&
                shared.ContainsInterior(party[0].X, party[0].Y, 0) &&
                !shared.ContainsInterior(sector.FocusX, sector.FocusY, 0) &&
                OwnPerimeterBlockedByClosedGates(party[0].X, party[0].Y, buildings))
                continue;

            var target = sectorFoes
                .OrderBy(u => u.Distance(sector.FocusX, sector.FocusY))
                .ThenBy(u => u.Serial)
                .First();

            partySet.Clear();
            for (int j = 0; j < party.Count; j++) partySet.Add(party[j].Serial);
            clearanceActiveSectorKey = key;
            clearanceStartedTick = tick;
            clearanceInitialCount = party.Count;
            clearanceNextOrder = tick + 400;

            ClearancePolicy.AdvanceSector(ref sector, tick, true, true, true, false);
            clearanceSectors[key] = sector;

            Order(tick, "Clear contested build zone", party, target.X, target.Y, new[] { target.Id });
            Log(tick, "Contested-zone clearance: dispatched " + party.Count + " surplus troops (strength " +
                Math.Round(partyStrength, 1) + " vs threat " + Math.Round(threatStrength, 1) +
                ") to sector " + sector.SectorX + "," + sector.SectorY + " (" + sector.FocusX + "," + sector.FocusY + ").");
            return true;
        }
        return false;
    }
}
