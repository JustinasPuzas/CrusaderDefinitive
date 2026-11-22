using System;

namespace Crusader.Game
{
    internal sealed class EstateRetry
    {
        private int failures;
        internal int Next { get; private set; }

        internal bool Ready(int clock) { return clock >= Next; }

        internal void Fail(int clock)
        {
            failures = Math.Min(5, failures + 1);
            Next = clock + 75 * (1 << (failures - 1));
        }
    }
}
