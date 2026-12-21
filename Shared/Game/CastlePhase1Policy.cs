using System;

namespace Crusader.Game
{
    public enum PeaceMacroPhase
    {
        ZeroPeaceWar = 0,
        P0_EcoBoom = 1,
        P1_PreBellFortify = 2,
        P2_WarUnlock = 3
    }

    // Owner-Approved All-A Peace-Time Eco-Boom -> Pre-Bell Fortify & Readiness -> War-Bell Unlock policy.
    // Pure C# 5 / .NET 4.x with zero heap allocations.
    public static class PeacePhasePolicy
    {
        public const int TicksPerPeaceMinute = 2400; // 40 TPS * 60s
        public const int FortifyLeadPerPeaceMinute = 600; // 15s per peace minute
        public const int MaxFortifyLeadTicks = 10800; // 4.5m cap
        public const int UrgentCurtainBuildCadenceTicks = 20;
        public const int NormalCurtainBuildCadenceTicks = 60;
        public const int FortifyLeadTicksPerSite = 40; // 20t/site cadence * 2x headroom for retries/services
        public const int FortifyLeadSiteBufferTicks = 2400;
        public const int Ring1BaseStoneBudget = 85;
        public const int Ring1PriorityStoneBudget = 95;
        public const int PeaceBoomStoneReserve = 95;
        public const int PeaceReadinessMinPeasants = 12;
        public const int PeaceReadinessGoldFloor = 600;

        public static int EffectivePeaceMinutes(int peaceMinutes, bool peaceActive, int peaceEndClock)
        {
            if (peaceMinutes > 0) return peaceMinutes;
            if (peaceActive && peaceEndClock > 1)
                return (peaceEndClock - 1 + TicksPerPeaceMinute - 1) / TicksPerPeaceMinute;
            return 0;
        }

        public static int ComputeFortifyLeadTicks(int peaceMinutes, int peaceEndClock = 0, int plannedSiteCount = 0)
        {
            int effectiveMinutes = EffectivePeaceMinutes(peaceMinutes, peaceEndClock > 1, peaceEndClock);
            if (effectiveMinutes <= 0) return 0;
            int lead = effectiveMinutes * FortifyLeadPerPeaceMinute;
            if (plannedSiteCount > 0)
            {
                int siteLead = plannedSiteCount * FortifyLeadTicksPerSite + FortifyLeadSiteBufferTicks;
                int totalPeaceTicks = peaceEndClock > 1 ? (peaceEndClock - 1) : (effectiveMinutes * TicksPerPeaceMinute);
                int maxHalfPeace = totalPeaceTicks / 2;
                if (siteLead > maxHalfPeace) siteLead = maxHalfPeace;
                if (siteLead > lead) lead = siteLead;
            }
            return lead > MaxFortifyLeadTicks ? MaxFortifyLeadTicks : lead;
        }

        public static int FallbackPeaceEndClock(int peaceMinutes)
        {
            return peaceMinutes <= 0 ? 0 : peaceMinutes * TicksPerPeaceMinute + 1;
        }

        public static int ComputePeaceRemainingTicks(bool peaceActive, int peaceMinutes, int peaceEndClock, int clock)
        {
            if (!peaceActive) return 0;
            int endClock = peaceEndClock > 0 ? peaceEndClock : FallbackPeaceEndClock(peaceMinutes);
            if (endClock <= 0) return 0;
            int rem = endClock - clock;
            return rem > 0 ? rem : 0;
        }

        public static PeaceMacroPhase Evaluate(bool peaceActive, int peaceMinutes, int peaceEndClock, int clock, int plannedSiteCount = 0)
        {
            int effectiveMinutes = EffectivePeaceMinutes(peaceMinutes, peaceActive, peaceEndClock);
            if (effectiveMinutes <= 0) return PeaceMacroPhase.ZeroPeaceWar;
            if (!peaceActive) return PeaceMacroPhase.P2_WarUnlock;
            int rem = ComputePeaceRemainingTicks(true, effectiveMinutes, peaceEndClock, clock);
            int lead = ComputeFortifyLeadTicks(effectiveMinutes, peaceEndClock, plannedSiteCount);
            return rem > lead ? PeaceMacroPhase.P0_EcoBoom : PeaceMacroPhase.P1_PreBellFortify;
        }

        public static int CurtainBuildCadenceTicks(bool observedRepair, bool isFrontier, bool enclosed, PeaceMacroPhase phase)
        {
            if (observedRepair) return UrgentCurtainBuildCadenceTicks;
            if (isFrontier && (!enclosed || phase == PeaceMacroPhase.P1_PreBellFortify))
                return UrgentCurtainBuildCadenceTicks;
            return NormalCurtainBuildCadenceTicks;
        }

        public static bool IsMasonryFrozen(PeaceMacroPhase phase) { return phase == PeaceMacroPhase.P0_EcoBoom; }
        public static bool IsMoatFrozen(PeaceMacroPhase phase) { return phase == PeaceMacroPhase.P0_EcoBoom; }
        public static bool IsOutpostFrozen(PeaceMacroPhase phase) { return phase == PeaceMacroPhase.P0_EcoBoom; }
        public static bool IsStoneBuyFrozen(PeaceMacroPhase phase) { return phase == PeaceMacroPhase.P0_EcoBoom; }
        public static bool IsRecruitUnlocked(PeaceMacroPhase phase)
        {
            return phase == PeaceMacroPhase.ZeroPeaceWar || phase == PeaceMacroPhase.P2_WarUnlock;
        }

        // During P0 Eco Boom, keep ~95 stone ready for pre-bell Ring 1 + priority towers
        // (plus 15 stone if Stone Barracks is unbuilt) and export excess quarry stone for gold (+35g / 5).
        public static int ComputeP0StoneExportReserve(int ring1TargetStone, bool hasBarracks, int marketRequest)
        {
            int target = ring1TargetStone > PeaceBoomStoneReserve ? ring1TargetStone : PeaceBoomStoneReserve;
            if (target > 110) target = 110;
            int barracksReserve = hasBarracks ? 0 : CastleServicePolicy.StoneReserve(false);
            return target + barracksReserve + (marketRequest > 0 ? marketRequest : 0);
        }
    }

    public enum ClearanceState
    {
        Clear = 0,
        Contested = 1,
        Clearing = 2,
        VerifyClear = 3
    }

    public struct ClearanceSector
    {
        public int SectorX;
        public int SectorY;
        public int FocusX;
        public int FocusY;
        public int Mapper;
        public int StructureType;
        public bool IsMoatAction;
        public int TriggerRadius;
        public int ClearRadius;
        public int DynamicExtra;
        public ClearanceState State;
        public int StateEnteredTick;
        public int VerifyUntilTick;
        public int LastOrderTick;
        public bool Active;
    }

    // Calibrated DE 2.8.2 (b1cba4cf) 16x16 Contested-Zone Enemy-Clearance FSM & exact per-footprint Euclidean evaluator.
    // Pure C# 5 / .NET 4.x with zero heap allocations.
    public static class ClearancePolicy
    {
        public const int NativeBlockTileRadius = 15;
        public const int NativeBlockTileRadiusSq = 225;
        public const int SafeCenterRadiusWall = 15;
        public const int SafeCenterRadius3x3 = 17;
        public const int SafeCenterRadius5x5 = 18;
        public const int SafeCenterRadius7x7 = 20;
        public const int SafeCenterRadiusStoneBarracks = 25;
        public const int WoodcutterBlockRadius = 2;
        public const int MoatActionTriggerRadius = 36;
        public const int MoatActionSiegeTriggerRadius = 52;
        public const int ClearanceHysteresisExtra = 8;
        public const int VerifyClearTicks = 300;
        public const int SectorSize = 16;
        public const int MaxDynamicExtra = 16;
        public const int DynamicWidenStep = 4;
        public const int MinHomeReserve = 16;
        public const double MaxSurplusFraction = 0.40;
        public const double MinForceRatio = 1.35;

        public const int MapperWall = 25;
        public const int MapperCrenel = 26;
        public const int MapperStair = 27;
        public const int MapperWoodcutter = 51;
        public const int MapperStoneBarracks = 87;
        public const int MapperMoat = 106;
        public const int MapperLookoutTower = 110;
        public const int MapperSquareTower = 113;
        public const int MapperRoundTower = 114;
        public const int MapperSmallGateNS = 144;
        public const int MapperSmallGateEW = 145;
        public const int MapperLargeGateNS = 146;
        public const int MapperLargeGateEW = 147;

        public const int StructWoodcutter = 3;
        public const int StructStoneBarracks = 9;

        public static int SectorCoord(int tile) { return tile < 0 ? 0 : tile / SectorSize; }

        public static int SectorKey(int x, int y)
        {
            int stride = GameWorld.NativeWidth / SectorSize + 1;
            return SectorCoord(x) * stride + SectorCoord(y);
        }

        public static void GetFootprintBounds(int mapper, int structureType,
            out int minDx, out int maxDx, out int minDy, out int maxDy)
        {
            if (mapper == MapperWall || mapper == MapperCrenel || mapper == MapperStair)
            {
                minDx = 0; maxDx = 0; minDy = 0; maxDy = 0;
                return;
            }
            if (mapper == MapperMoat || mapper == MapperLookoutTower ||
                mapper == MapperWoodcutter || structureType == StructWoodcutter)
            {
                minDx = -1; maxDx = 1; minDy = -1; maxDy = 1;
                return;
            }
            if (mapper == MapperSquareTower || mapper == MapperRoundTower ||
                mapper == MapperStoneBarracks || structureType == StructStoneBarracks)
            {
                minDx = -3; maxDx = 2; minDy = -3; maxDy = 2;
                return;
            }
            if (mapper == MapperLargeGateNS || mapper == MapperLargeGateEW)
            {
                minDx = -3; maxDx = 3; minDy = -3; maxDy = 3;
                return;
            }
            // Small gates (144/145) and standard 5x5 service buildings.
            minDx = -2; maxDx = 2; minDy = -2; maxDy = 2;
        }

        public static int BaseTriggerRadius(int mapper, int structureType = 0,
            bool isMoatAction = false, bool siegeThreat = false)
        {
            if (isMoatAction)
                return siegeThreat ? MoatActionSiegeTriggerRadius : MoatActionTriggerRadius;
            if (mapper == MapperWoodcutter || structureType == StructWoodcutter)
                return WoodcutterBlockRadius;
            if (mapper == MapperStoneBarracks || structureType == StructStoneBarracks)
                return SafeCenterRadiusStoneBarracks;
            if (mapper == MapperWall || mapper == MapperCrenel || mapper == MapperStair)
                return SafeCenterRadiusWall;
            if (mapper == MapperMoat || mapper == MapperLookoutTower)
                return SafeCenterRadius3x3;
            if (mapper == MapperLargeGateNS || mapper == MapperLargeGateEW)
                return SafeCenterRadius7x7;
            return SafeCenterRadius5x5;
        }

        // Exact O(1) mathematical equivalent of `any_footprint_tile(dx*dx + dy*dy < R*R)`:
        // Euclidean distance from (enemyX, enemyY) to the nearest tile of the footprint rectangle.
        public static int NearestFootprintDistSq(int centerX, int centerY,
            int minDx, int maxDx, int minDy, int maxDy, int enemyX, int enemyY)
        {
            int loX = centerX + minDx, hiX = centerX + maxDx;
            int loY = centerY + minDy, hiY = centerY + maxDy;
            int nearestX = enemyX < loX ? loX : (enemyX > hiX ? hiX : enemyX);
            int nearestY = enemyY < loY ? loY : (enemyY > hiY ? hiY : enemyY);
            int dx = enemyX - nearestX;
            int dy = enemyY - nearestY;
            return dx * dx + dy * dy;
        }

        public static bool IsFootprintEnemyBlocked(int centerX, int centerY, int mapper, int structureType,
            int enemyX, int enemyY, int extraRadius = 0, bool isMoatAction = false, bool siegeThreat = false)
        {
            int extra = extraRadius > 0 ? extraRadius : 0;
            if (isMoatAction)
            {
                int r = (siegeThreat ? MoatActionSiegeTriggerRadius : MoatActionTriggerRadius) + extra;
                int dx = enemyX - centerX, dy = enemyY - centerY;
                return dx * dx + dy * dy < r * r;
            }
            if (mapper == MapperStoneBarracks || structureType == StructStoneBarracks)
            {
                int r = SafeCenterRadiusStoneBarracks + extra;
                int dx = enemyX - centerX, dy = enemyY - centerY;
                return dx * dx + dy * dy < r * r;
            }
            if (mapper == MapperWoodcutter || structureType == StructWoodcutter)
            {
                int minDx, maxDx, minDy, maxDy;
                GetFootprintBounds(mapper, structureType, out minDx, out maxDx, out minDy, out maxDy);
                int r = WoodcutterBlockRadius + extra;
                return NearestFootprintDistSq(centerX, centerY, minDx, maxDx, minDy, maxDy, enemyX, enemyY) < r * r;
            }
            int loDx, hiDx, loDy, hiDy;
            GetFootprintBounds(mapper, structureType, out loDx, out hiDx, out loDy, out hiDy);
            int tileR = NativeBlockTileRadius + extra;
            return NearestFootprintDistSq(centerX, centerY, loDx, hiDx, loDy, hiDy, enemyX, enemyY) < tileR * tileR;
        }

        public static bool IsEnemyWithinClearRadius(int centerX, int centerY, int mapper, int structureType,
            int enemyX, int enemyY, int extraRadius = 0, bool isMoatAction = false, bool siegeThreat = false)
        {
            return IsFootprintEnemyBlocked(centerX, centerY, mapper, structureType,
                enemyX, enemyY, (extraRadius > 0 ? extraRadius : 0) + ClearanceHysteresisExtra,
                isMoatAction, siegeThreat);
        }

        public static ClearanceSector CreateSector(int x, int y, int mapper, int structureType,
            bool isMoatAction, bool siegeThreat, int tick)
        {
            int trigger = BaseTriggerRadius(mapper, structureType, isMoatAction, siegeThreat);
            return new ClearanceSector
            {
                SectorX = SectorCoord(x),
                SectorY = SectorCoord(y),
                FocusX = x,
                FocusY = y,
                Mapper = mapper,
                StructureType = structureType,
                IsMoatAction = isMoatAction,
                TriggerRadius = trigger,
                ClearRadius = trigger + ClearanceHysteresisExtra,
                DynamicExtra = 0,
                State = ClearanceState.Clear,
                StateEnteredTick = tick,
                VerifyUntilTick = 0,
                LastOrderTick = 0,
                Active = true
            };
        }

        public static void AdvanceSector(ref ClearanceSector sector, int tick,
            bool enemyInTrigger, bool enemyInClear, bool dispatchStarted, bool sortieAborted)
        {
            switch (sector.State)
            {
                case ClearanceState.Clear:
                    if (enemyInTrigger)
                    {
                        sector.State = ClearanceState.Contested;
                        sector.StateEnteredTick = tick;
                        sector.VerifyUntilTick = 0;
                    }
                    break;

                case ClearanceState.Contested:
                    if (!enemyInClear)
                    {
                        sector.State = ClearanceState.VerifyClear;
                        sector.StateEnteredTick = tick;
                        sector.VerifyUntilTick = tick + VerifyClearTicks;
                    }
                    else if (dispatchStarted)
                    {
                        sector.State = ClearanceState.Clearing;
                        sector.StateEnteredTick = tick;
                        sector.LastOrderTick = tick;
                    }
                    break;

                case ClearanceState.Clearing:
                    if (!enemyInClear)
                    {
                        sector.State = ClearanceState.VerifyClear;
                        sector.StateEnteredTick = tick;
                        sector.VerifyUntilTick = tick + VerifyClearTicks;
                    }
                    else if (sortieAborted)
                    {
                        sector.State = ClearanceState.Contested;
                        sector.StateEnteredTick = tick;
                    }
                    break;

                case ClearanceState.VerifyClear:
                    if (enemyInClear)
                    {
                        sector.State = ClearanceState.Contested;
                        sector.StateEnteredTick = tick;
                        sector.VerifyUntilTick = 0;
                    }
                    else if (tick >= sector.VerifyUntilTick)
                    {
                        sector.State = ClearanceState.Clear;
                        sector.StateEnteredTick = tick;
                        sector.VerifyUntilTick = 0;
                        if (sector.DynamicExtra > 0)
                        {
                            sector.TriggerRadius = Math.Max(0, sector.TriggerRadius - sector.DynamicExtra);
                            sector.ClearRadius = sector.TriggerRadius + ClearanceHysteresisExtra;
                            sector.DynamicExtra = 0;
                        }
                    }
                    break;
            }
        }

        public static void ReportProblemBuild(ref ClearanceSector sector, int tick, int baseTrigger)
        {
            int nextExtra = sector.DynamicExtra + DynamicWidenStep;
            if (nextExtra > MaxDynamicExtra) nextExtra = MaxDynamicExtra;
            sector.DynamicExtra = nextExtra;
            sector.TriggerRadius = baseTrigger + sector.DynamicExtra;
            sector.ClearRadius = sector.TriggerRadius + ClearanceHysteresisExtra;
            sector.State = ClearanceState.Contested;
            sector.StateEnteredTick = tick;
            sector.VerifyUntilTick = 0;
            sector.Active = true;
        }

        public static int ComputeClearanceDispatchBudget(int homeGuardCount, int eligibleSurplusCount)
        {
            int guard = homeGuardCount > 0 ? homeGuardCount : 0;
            int eligible = eligibleSurplusCount > 0 ? eligibleSurplusCount : 0;
            int neededExtraReserve = guard < MinHomeReserve ? (MinHomeReserve - guard) : 0;
            int surplus = eligible - neededExtraReserve;
            if (surplus <= 0) return 0;
            return (int)Math.Floor(surplus * MaxSurplusFraction);
        }
    }
}
