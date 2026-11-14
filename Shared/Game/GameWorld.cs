using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using E = EngineInterface;

namespace Crusader.Game
{
    // Pin the actual loaded module before using a native table offset. The game may
    // have updated since a plugin was built or installed.
    public static class GameBuild
    {
        public const string NativeSha256 = "fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2";
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetModuleFileName(IntPtr module, StringBuilder path, int capacity);
        private static readonly object gate = new object();
        private static IntPtr verified;
        private static volatile bool supported;

        // Window/game and helper processes keep the engine loaded for their lifetime.
        // Avoid filesystem work and P/Invoke on hot paths after the first verification.
        public static void EnsureSupported()
        {
            if (!supported) RequireSupportedModule();
        }

        public static IntPtr RequireSupportedModule()
        {
            var module = GetModuleHandle("CrusaderDE.dll");
            if (module == IntPtr.Zero) throw new InvalidOperationException("Load the game simulation first.");
            lock (gate)
            {
                if (module == verified) return module;
                var path = new StringBuilder(32768);
                int length = GetModuleFileName(module, path, path.Capacity);
                if (length == 0 || length >= path.Capacity) throw new IOException("Cannot locate the loaded simulation.");
                using (var file = File.OpenRead(path.ToString()))
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                    if (!String.Equals(hash, NativeSha256, StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("Unsupported CrusaderDE.dll. This API supports Windows x64 DE 2.8.2.");
                }
                verified = module;
                supported = true;
                return module;
            }
        }
    }

    public static unsafe class GameWorld
    {
        public const int NativeWidth = 800;
        public const int MaxSeats = 8;

        public static bool ContainsCoordinate(int x, int y)
        {
            return x >= 0 && x < NativeWidth && y >= 0 && y < NativeWidth;
        }

        internal static void CheckSeat(int seat)
        {
            if (seat < 1 || seat > MaxSeats) throw new ArgumentOutOfRangeException("seat");
        }

        // A coordinate inside the native array can still be outside the playable diamond.
        public static bool TryReadTile(int x, int y, out E.LogicDebugInfo tile)
        {
            tile = new E.LogicDebugInfo();
            if (!ContainsCoordinate(x, y)) return false;
            GameBuild.EnsureSupported();
            E.LogicDebugInfo result = new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(x, y, (byte*)&result);
            tile = result;
            return true;
        }

        public static bool TryReadPeaceTimer(short[] tiles, int renderCount, out int remainingClockTicks)
        {
            const int stride = 21;
            int capacity = tiles.Length / stride;
            int count = renderCount <= 0 ? capacity : Math.Min(renderCount, capacity);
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

        public static E.multiplayer_stats_export ReadScore()
        {
            GameBuild.EnsureSupported();
            E.multiplayer_stats_export result = new E.multiplayer_stats_export();
            E.DLL_GetMPScoreData((byte*)&result);
            return result;
        }

        // Used after registering the roster and applying any pre-load RNG seed.
        public static E.LoadMapReturnData LoadSkirmishMap(string mapPath)
        {
            string fullPath = Path.GetFullPath(mapPath);
            if (!File.Exists(fullPath)) throw new FileNotFoundException("Skirmish map missing.", fullPath);
            GameBuild.EnsureSupported();
            byte[] path = Encoding.Unicode.GetBytes(fullPath);
            byte[] name = Encoding.Unicode.GetBytes(Path.GetFileName(fullPath));
            var result = new E.LoadMapReturnData();
            fixed (byte* p = path, n = name)
                E.DLL_LoadMapToPlay(-1, p, path.Length, (byte*)&result, false, n, name.Length, false, -1, 0, false);
            if (result.mapSize <= 0) throw new InvalidDataException("The engine could not load " + fullPath);
            return result;
        }
    }

    // A managed copy of the local player's HUD, safe to retain after the tick ends.
    public sealed class PlayerEconomy
    {
        public readonly int Clock, Gold, Food, Population, Housing, FreePeasants, Popularity, TaxRate;
        private readonly int[] resources = new int[(int)Enums.Goods.Count];

        public unsafe PlayerEconomy(E.PlayStateReturnData* hud)
        {
            if (hud == null) throw new ArgumentNullException("hud");
            Clock = hud->game_time;
            Gold = hud->gold;
            Food = hud->total_food;
            Population = hud->population;
            Housing = hud->housing_cap;
            FreePeasants = hud->peasants_available_for_troops;
            Popularity = hud->popularity;
            TaxRate = hud->tax_rate;
            for (int i = 0; i < resources.Length; i++) resources[i] = hud->resources[i];
        }

        public int Stock(Enums.Goods goods)
        {
            int index = (int)goods;
            if (index < 0 || index >= resources.Length) throw new ArgumentOutOfRangeException("goods");
            return resources[index];
        }
    }
}
