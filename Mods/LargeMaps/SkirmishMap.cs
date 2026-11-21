using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using E = EngineInterface;

internal static class MapProgram
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        try
        {
            string data = args[0];
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs req) {
                string file = Path.Combine(data, "Managed", new AssemblyName(req.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            if (!SetDllDirectory(Path.Combine(data, "Plugins", "x86_64")))
                throw new IOException("Cannot load the native editor.");
            Run(args);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string[] args)
    {
        string work = Environment.CurrentDirectory;
        E.sendPath(Path.Combine(args[0], "StreamingAssets"), Path.Combine(work, "auto.sav"), work);
        var map = new SkirmishMap(args[1], int.Parse(args[2]), args[3]);
        if (args[4] == "write") map.Write();
        else map.Verify();
    }
}

internal sealed unsafe class SkirmishMap : NativeMapSession
{
    private const int Width = 800;
    private readonly string title, path;
    private readonly int seed, defenders;
    private readonly bool terrainAudit;
    private readonly int[][] plan, keeps;

    internal SkirmishMap(string title, int seed, string preset)
    {
        this.title = title;
        this.seed = seed;
        path = Path.GetFullPath(title + ".map");
        terrainAudit = preset == "candidate-3v5" || preset == "candidate-2v4";
        defenders = preset == "candidate-3v5" ? 3 : preset == "1v1" ? 1 : 2;
        plan = File.ReadAllLines("plan.txt").Select(line => line.Split(' ').Select(int.Parse).ToArray()).ToArray();
        keeps = plan.Where(p => p[0] == 60).ToArray();
    }

    internal void Write()
    {
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(Width, 0, false, true, (byte*)&data);
        if (data.errorCode != 1 || data.mapSize != Width || data.multiplayerMap != 1)
            throw new InvalidDataException("The engine could not create a multiplayer editor map.");
        E.DLL_SetMPRandSeed(seed);
        Tick();
        int pending = 0;
        foreach (int[] action in plan)
        {
            int tool = action[0], owner = action[4];
            if (tool == 60)
            {
                Tick();
                E.DLL_SetEditorPlayer(owner);
            }
            E.DLL_StartMapAction(tool);
            E.DLL_MapAction(tool, action[1], action[2], action[3], owner, false, false, 1);
            if (tool == 60)
            {
                E.DLL_MapAction(tool, action[1], action[2], 0, owner, false, false, 3);
                Tick();
            }
            if (++pending == 96) { Tick(); pending = 0; }
        }
        Tick();
        byte[] mapName = Encoding.ASCII.GetBytes(title);
        fixed (byte* n = mapName) E.DLL_SetUTF8MapName(n, mapName.Length, n, mapName.Length);
        byte[] filename = Encoding.Unicode.GetBytes(path);
        fixed (byte* p = filename)
            if (E.DLL_SaveSaveGame(p, filename.Length, 400, 400, 400, 400, false, false, true) <= 0)
                throw new IOException("The engine could not save the map.");
    }

    internal void Verify()
    {
        // The full catalog parser also translates UI strings via Unity/Noesis.
        // Read its two filtering fields from the same length-prefixed DE header.
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            if (reader.ReadInt32() >= 0) throw new InvalidDataException("Missing DE header.");
            for (int section = 0; section < 2; section++)
            {
                int length = reader.ReadInt32();
                if (length <= 0) throw new InvalidDataException("Missing radar or description.");
                reader.BaseStream.Seek(length, SeekOrigin.Current);
            }
            reader.BaseStream.Seek(16, SeekOrigin.Current); // play time/checksum block and map header size
            int mapType = reader.ReadInt32();
            reader.BaseStream.Seek(5 * sizeof(int), SeekOrigin.Current); // counts by keep type
            if (mapType != 1 || reader.ReadInt32() != keeps.Length)
                throw new InvalidDataException("Incorrect multiplayer type or player count in the map catalog.");
        }
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        byte[] filename = Encoding.Unicode.GetBytes(path);
        E.DLL_PreInitMap_Editor(160, 0, false, true, (byte*)&data);
        fixed (byte* p = filename)
            if (E.DLL_LoadSaveGame(p, filename.Length, (byte*)&data, true) <= 0 || data.mapSize != Width)
                throw new InvalidDataException("The editor could not reopen the generated map.");
        var terrain = ReadTerrain();
        if (terrainAudit)
            File.WriteAllBytes("terrain.bin", terrain.Select(tile => (byte)tile).ToArray());
        else
            CheckTerrain(terrain);
        foreach(int[] plateau in plan.Where(p=>p[0]==24)) {
            E.LogicDebugInfo summit=new E.LogicDebugInfo(), plain=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(plateau[1],plateau[2],(byte*)&summit);
            E.DLL_GetLayerDebug(plateau[1]+64,plateau[2],(byte*)&plain);
            if(summit.default_height_layer<=plain.default_height_layer)
                throw new InvalidDataException("The saved castle platform is level with the outer road.");
            Console.WriteLine("Saved castle platform height {0}, outer road {1}.",summit.default_height_layer,plain.default_height_layer);
        }
        var setup = E.initMultiplayerGame(true, new byte[0]);
        setup.advanced_skirmish_options = 1;
        setup.starting_goods_level = 1;
        setup.autosave = 0;
        setup.fairness = 3;
        for (int i = 0; i < 8; i++) setup.start_keep_location_order[i] = i < keeps.Length ? i : -10;
        E.setMultiplayerStartingData(setup);
        E.InitAIVLoading();
        E.RegisterMPPlayer(1, "Map check", 1, true, -1);
        for (int seat = 2; seat <= keeps.Length; seat++)
        {
            if (terrainAudit && seat <= defenders)
                E.RegisterMPPlayer(seat, "Allied peer " + seat, 1, false, -1);
            else
                E.RegisterSkirmishUser(seat, 0, 0, seat <= defenders ? 1 : 2);
        }
        byte[] name = Encoding.Unicode.GetBytes(Path.GetFileName(path));
        fixed (byte* p = filename, n = name)
            E.DLL_LoadMapToPlay(-1, p, filename.Length, (byte*)&data, false, n, name.Length, false, -1, 0, false);
        if (data.errorCode != 1 || data.mapSize != Width || data.multiplayerMap != 1)
            throw new InvalidDataException("The game could not start a skirmish on the saved map.");
        E.StartMultiplayerGame(false);
        E.DLL_SetMPRandSeed(seed);
        for (int tick = 0; tick < 110; tick++) Tick();
        var live = new Battlefield().Buildings().Where(b => b.Type >= 40 && b.Type <= 44).ToList();
        foreach (int[] keep in keeps)
            if (!live.Any(b => b.Owner == keep[4] && Math.Abs(b.X - keep[1]) <= 5 && Math.Abs(b.Y - keep[2]) <= 5))
                throw new InvalidDataException("Missing starting keep for seat " + keep[4]);
        Console.WriteLine("Verified in skirmish: " + keeps.Length + " occupied starting keeps.");
        if (terrainAudit)
        {
            if (live.Count != keeps.Length)
                throw new InvalidDataException("Unexpected extra starting keep.");
            Console.WriteLine("Registered " + defenders + " human seats and " + (keeps.Length - defenders)
                + " AI seats. Only seat 1 is locally controlled by this fixture.");
            foreach (int[] keep in keeps)
            {
                var building = live.Single(b => b.Owner == keep[4]);
                Console.WriteLine("Seat " + building.Owner + " keep " + building.X + " " + building.Y);
            }
        }
    }

    [Flags] private enum Tile : byte
    {
        Open = 1, Farm = 2, Wood = 4, Stone = 8, Iron = 16, River = 32, Ford = 64, Inside = 128
    }
    private static readonly Tile[] Resources = { Tile.Farm, Tile.Wood, Tile.Stone, Tile.Iron };
    private static readonly int[] Steps = { -Width, Width, -1, 1 };

    private Tile[] ReadTerrain()
    {
        Tile[] tiles = new Tile[Width * Width];
        for (int y = 2; y < Width - 2; y++)
        {
            int left = Width / 2 - Math.Min(y + 1, Width - y) + 2;
            for (int x = left; x < Width - left; x++)
            {
                E.LogicDebugInfo info = new E.LogicDebugInfo();
                E.DLL_GetLayerDebug(x, y, (byte*)&info);
                int f = info.logic_layer;
                Tile t = Tile.Inside;
                bool elevated = info.default_height_layer>8 && info.path_connection_layer>0 && info.path_linkage_layer!=0;
                int blocked = 0x10 | 0x20 | 0x80 | 0x1000 | 0x20000 | 0x80000 | 0x100000;
                if (((f & 0x8000) != 0 && (f & 0x400)==0 || elevated) && (f & blocked)==0)
                    t |= Tile.Open;
                if ((info.logic2_layer & 16) != 0 && (t & Tile.Open) != 0) t |= Tile.Farm;
                if ((f & 0x1000) != 0) t |= Tile.Wood;
                if ((f & 0x20000) != 0) t |= Tile.Stone;
                if ((f & 0x80000) != 0) t |= Tile.Iron;
                if ((f & 0x100000) != 0) t |= Tile.River;
                if ((f & 0x200000) != 0) t |= Tile.Ford;
                tiles[y * Width + x] = t;
            }
        }
        return tiles;
    }

    // The walk graph is conservative: even an ore tile counts as an obstacle.
    // Resource distances end at a walkable neighbour.
    private void CheckTerrain(Tile[] tiles)
    {
        int[] homes = keeps.Select(k => (k[2] + 12) * Width + k[1]).ToArray();
        int[][] distances = new int[keeps.Length][];
        int[][] amounts = new int[keeps.Length][];
        for (int seat = 0; seat < keeps.Length; seat++)
        {
            int[] distance = new int[tiles.Length];
            var queue = new Queue<int>();
            int home = homes[seat];
            if ((tiles[home] & Tile.Open) == 0) throw new InvalidDataException("Blocked castle entrance.");
            distance[home] = 1;
            queue.Enqueue(home);
            while (queue.Count > 0)
            {
                int index = queue.Dequeue();
                foreach (int step in Steps)
                {
                    int next = index + step;
                    if ((tiles[next] & Tile.Open) == 0 || distance[next] != 0) continue;
                    distance[next] = distance[index] + 1;
                    queue.Enqueue(next);
                }
            }
            if (homes.Any(i => distance[i] == 0)) throw new InvalidDataException("A starting castle is cut off.");
            distances[seat] = new int[Resources.Length];
            amounts[seat] = new int[Resources.Length];
            for (int r = 0; r < Resources.Length; r++)
            {
                int best = int.MaxValue, amount = 0;
                for (int y = keeps[seat][2] - 85; y <= keeps[seat][2] + 85; y++)
                    for (int x = keeps[seat][1] - 85; x <= keeps[seat][1] + 85; x++)
                    {
                        int i = y * Width + x;
                        if ((tiles[i] & Resources[r]) == 0) continue;
                        // Count a shared patch once, for its nearest castle. The
                        // square sampling areas overlap on six-player maps.
                        int dx = x - keeps[seat][1], dy = y - keeps[seat][2];
                        int own = dx * dx + dy * dy;
                        bool closer = false;
                        for (int k = 0; k < keeps.Length; k++)
                        {
                            if (k == seat) continue;
                            dx = x - keeps[k][1]; dy = y - keeps[k][2];
                            int other = dx * dx + dy * dy;
                            if (other < own || (other == own && k < seat)) { closer = true; break; }
                        }
                        if (closer) continue;
                        amount++;
                        foreach (int step in Steps)
                        {
                            int d = distance[i + step];
                            if (d > 0 && d < best) best = d;
                        }
                    }
                int minimum = r == 0 ? 400 : r == 1 ? 35 : 75;
                if (keeps.Length == 6 && seat < defenders) minimum *= 2;
                if (amount < minimum || best > 145)
                    throw new InvalidDataException("Seat " + (seat + 1) + " lacks reachable " + Resources[r] +
                        " (tiles " + amount + ", distance " + best + ").");
                distances[seat][r] = best;
                amounts[seat][r] = amount;
            }
        }
        if (keeps.Length == 6)
        {
            for (int r = 0; r < Resources.Length; r++)
            {
                int attackers = amounts.Skip(defenders).Sum(a => a[r]);
                int perDefender = attackers / (keeps.Length - defenders) * 2;
                for (int seat = 0; seat < defenders; seat++)
                    if (Math.Abs(amounts[seat][r] - perDefender) > Math.Max(4, perDefender / 10))
                        throw new InvalidDataException("The defenders' home supply of " + Resources[r] +
                            " is uneven (" + string.Join(", ", amounts.Select(a => a[r])) + ").");
            }
        }
        else
        {
            // Compare east/west opponents from the same row. The two approaches
            // use identical entrance offsets, so walking distances should match.
            for (int seat = 0; seat < defenders; seat++)
                for (int r = 0; r < Resources.Length; r++)
                    if (Math.Abs(distances[seat][r] - distances[seat + defenders][r]) > 5 ||
                        Math.Abs(amounts[seat][r] - amounts[seat + defenders][r]) >
                            Math.Max(2, amounts[seat][r] / 20))
                        throw new InvalidDataException("Unequal " + Resources[r] + " access between opposing starts.");
        }
    }
}
