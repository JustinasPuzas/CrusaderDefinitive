using System;

namespace Crusader.Game
{
    internal static class SettlementBuildPolicy
    {
        public static bool NeedsHousing(int population, int capacity)
        {
            return population > 0 && capacity > 0 && capacity - population < 5;
        }

        public static bool MayAddHousing(int population, int capacity)
        {
            return capacity > 0 && capacity - population < 12;
        }

        public static int HuntingGoal(int planned, int localDeer, bool mapperAvailable)
        {
            if (planned <= 0 || localDeer <= 0 || !mapperAvailable) return 0;
            // A small herd supports a first hut. Do not plan a full hunting industry for it.
            return Math.Min(planned, Math.Max(1, localDeer / 3));
        }
    }
}
