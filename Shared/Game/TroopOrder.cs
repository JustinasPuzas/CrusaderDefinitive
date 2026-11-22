using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    // One selection and right-click gesture. Advance once after each simulation tick.
    public sealed unsafe class TroopOrder
    {
        private readonly int[] units, targets;
        private readonly int destinationX, destinationY;
        public int NextPhase { get; private set; }
        public int MouseX { get; private set; }
        public int MouseY { get; private set; }
        public bool Complete { get { return NextPhase == 0; } }

        public TroopOrder(int localSeat, IEnumerable<Soldier> force, int x, int y, params int[] targetIds)
        {
            GameWorld.CheckSeat(localSeat);
            if (!GameWorld.ContainsCoordinate(x, y)) throw new ArgumentOutOfRangeException("coordinates");
            if (force == null || targetIds == null) throw new ArgumentNullException(force == null ? "force" : "targetIds");
            var group = force.ToArray();
            if (group.Length == 0 || group.Any(u => u == null || u.Owner != localSeat || u.Id < 1 || u.Id >= 10000))
                throw new ArgumentException("Select current soldiers owned by the local seat.", "force");
            if (targetIds.Any(id => id < 1 || id >= 10000)) throw new ArgumentOutOfRangeException("targetIds");
            units = group.Select(u => u.Id).Distinct().OrderBy(id => id).ToArray();
            targets = targetIds.Distinct().ToArray();
            destinationX = x;
            destinationY = y;
            MouseX = MouseY = -1;
            NextPhase = 1;
        }

        public void Advance() { Advance(false, false); }

        public void Advance(bool releaseBetweenClicks, bool changeStance, Enums.eMappers stance=Enums.eMappers.MAPPER_STANCE_AGGRESSIVE)
        {
            if (Complete) return;
            GameBuild.EnsureSupported();
            int phase = NextPhase++;
            fixed (int* group = units, underCursor = targets)
            {
                switch (phase)
                {
                    case 1:
                        if (releaseBetweenClicks) E.DLL_GameAction((int)Enums.GameActionCommand.CloseTroopsPanel, 0, 0, 0);
                        E.DLL_TroopSelection(1, false, false, 0, null, false, false, 0, null, 10, 10, false, units.Length, group);
                        break;
                    case 2: case 3:
                        E.DLL_TroopSelection(phase, false, false, units.Length, group, true, phase == 2, 0, null, 200, 200, false, 0, null);
                        MouseX = destinationX;
                        MouseY = destinationY;
                        break;
                    case 4: case 7:
                        if (releaseBetweenClicks)
                            E.DLL_TroopSelection(0, false, false, 0, null, false, false, targets.Length, underCursor, 220, 220, false, 0, null);
                        break;
                    case 5: case 6:
                        if (phase == 5 && changeStance)
                            E.DLL_GameAction((int)Enums.GameActionCommand.Troops_ChangeStance, -1, (int)stance, 0);
                        E.DLL_TroopSelection(0, phase == 5, phase == 6, 0, null, false, false, targets.Length, underCursor, 220, 220, false, 0, null);
                        break;
                    case 8:
                        MouseX = MouseY = -1;
                        NextPhase = 0;
                        break;
                }
            }
        }
    }
}
