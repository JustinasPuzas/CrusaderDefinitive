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
            return GameWorld.TryReadPeaceTimer(tiles, renderCount, out remainingClockTicks);
        }

        // The caller sets game options, starting positions, and registers human/AI seats
        // before LoadSkirmishMap. Keep each simulation's autosave in its own directory.
        public static E.MultiplayerSetupData BeginSetup(string assets, string work)
        {
            return BeginSetup(assets, work, false, false);
        }

        internal static E.MultiplayerSetupData BeginSetup(string assets, string work, bool restoring = false, bool lockstep = false)
        {
            if (!Directory.Exists(assets)) throw new DirectoryNotFoundException(assets);
            Directory.CreateDirectory(work);
            E.sendPath(assets, Path.Combine(work, "auto.sav"), work);
            GameBuild.RequireSupportedModule();
            if (restoring)
            {
                var info = new E.LoadMapReturnData();
                E.DLL_PreInitMap_Editor(160, 0, false, true, (byte*)&info);
            }
            return E.initMultiplayerGame(!lockstep, new byte[0]);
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
            return Start(seed, false);
        }

        public static OfflineSimulation Start(int seed, bool lockstep)
        {
            GameBuild.EnsureSupported();
            // Take the same seeded start path as a synchronized replica.
            if (!lockstep) E.StartMultiplayerGame(false);
            E.DLL_SetMPRandSeed(seed);
            if (lockstep) E.DLL_StartMultiplayerGameSynced();
            return new OfflineSimulation();
        }

        // After registering the saved seats, restore the native clock and RNG in place.
        internal static OfflineSimulation Restore(string save, int size)
        {
            GameBuild.EnsureSupported();
            byte[] path = System.Text.Encoding.Unicode.GetBytes(Path.GetFullPath(save));
            var info = new E.LoadMapReturnData();
            fixed (byte* p = path)
                if (E.DLL_LoadSaveGame(p, path.Length, (byte*)&info, false) <= 0 || info.mapSize != size)
                    throw new InvalidDataException("Native snapshot load failed or map size changed.");
            return new OfflineSimulation();
        }

        private OfflineSimulation() {}

        // Call on the simulation thread. Pointers belong to this callback only.
        public void Step(int mouseX, int mouseY, AfterTick afterTick)
        {
            Step(mouseX, mouseY, afterTick, -1, -1, 0, 32, 0, 32);
        }

        public void Step(int mouseX, int mouseY, AfterTick afterTick, bool prebuilt)
        {
            Step(mouseX, mouseY, afterTick, prebuilt ? 24000 : -32767, prebuilt ? -32767 : 32000,
                 Math.Max(0, mouseX-10), Math.Max(32, mouseX+10), Math.Max(0, mouseY-10), Math.Max(32, mouseY+10));
        }

        private void Step(int mouseX, int mouseY, AfterTick afterTick, int probeX, int probeY,
                          int minX, int maxX, int minY, int maxY)
        {
            if (afterTick == null) throw new ArgumentNullException("afterTick");
            fixed (short* t = tiles)
            fixed (byte* r = radar, d = state, c = chores)
            fixed (int* selected = selection)
            {
                renderCount = E.DLL_RunTick(t, r, false, mouseX, mouseY, false, false, false, d,
                    false, false, false, false, false, false, false, false,
                    0, 0, 32, 32, 128, 128, 1, 1, false, false, 400, 400, c, selected,
                    false, probeX, probeY, minX, maxX, minY, maxY);
                afterTick((E.PlayStateReturnData*)d, selected);
            }
        }
    }
}
