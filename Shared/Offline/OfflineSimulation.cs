using System;
using System.IO;
using System.Runtime.InteropServices;
using Crusader.Game;
using E = EngineInterface;

namespace Crusader.Offline
{
    // For a process that owns its own native simulation. One match per process.
    public sealed unsafe class OfflineSimulation
    {
        public delegate void AfterTick(E.PlayStateReturnData* hud, int* selection);
        private readonly short[] tiles = new short[14700000];
        private readonly byte[] radar = new byte[4 * 802 * 802];
        private readonly byte[] state = new byte[Math.Max(2000000, Marshal.SizeOf(typeof(E.PlayStateReturnData)))];
        private readonly byte[] chores = new byte[1000000];
        private readonly int[] selection = new int[20000];
        private int renderCount;

        // GameMap.processTestMap consumes 21 shorts per render record. Some
        // frames report a negative count and terminate the list with a sentinel.
        public bool TryReadPeaceTimer(out int remainingClockTicks)
        {
            const int stride = 21;
            int capacity = tiles.Length / stride;
            int count = renderCount < 0 ? capacity : Math.Min(renderCount, capacity);
            for (int i = 0; i < count; i++)
            {
                int start = i * stride;
                if (tiles[start] < 0) break;
                if (tiles[start] == 14 && tiles[start + 3] == (int)Enums.eOnScreenText.OST_PEACETIMER)
                {
                    remainingClockTicks = tiles[start + 11] + 10000 * tiles[start + 12];
                    return true;
                }
            }
            remainingClockTicks = 0;
            return false;
        }

        // The caller sets game options, starting positions, and registers human/AI seats
        // before LoadSkirmishMap. Keep each simulation's autosave in its own directory.
        public static E.MultiplayerSetupData BeginSetup(string assets, string work)
        {
            if (!Directory.Exists(assets)) throw new DirectoryNotFoundException(assets);
            Directory.CreateDirectory(work);
            E.sendPath(assets, Path.Combine(work, "auto.sav"), work);
            GameBuild.RequireSupportedModule();
            return E.initMultiplayerGame(true, new byte[0]);
        }

        public static E.LoadMapReturnData LoadMap(string path, int seed)
        {
            GameBuild.EnsureSupported();
            E.DLL_SetMPRandSeed(seed);
            return GameWorld.LoadSkirmishMap(path);
        }

        // Validate the returned map and seats before starting it.
        public static OfflineSimulation Start(int seed)
        {
            GameBuild.EnsureSupported();
            E.StartMultiplayerGame(false);
            E.DLL_SetMPRandSeed(seed);
            return new OfflineSimulation();
        }

        private OfflineSimulation() {}

        // Call on the simulation thread. Pointers belong to this callback only.
        public void Step(int mouseX, int mouseY, AfterTick afterTick)
        {
            if (afterTick == null) throw new ArgumentNullException("afterTick");
            fixed (short* t = tiles)
            fixed (byte* r = radar, d = state, c = chores)
            fixed (int* selected = selection)
            {
                renderCount = E.DLL_RunTick(t, r, false, mouseX, mouseY, false, false, false, d,
                    false, false, false, false, false, false, false, false,
                    0, 0, 32, 32, 128, 128, 1, 1, false, false, 400, 400, c, selected,
                    false, -1, -1, 0, 32, 0, 32);
                afterTick((E.PlayStateReturnData*)d, selected);
            }
        }
    }
}
