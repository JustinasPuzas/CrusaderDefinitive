using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using E = EngineInterface;

// A world-space raster. Each 800-tile editor view is regenerated from this
// document, including edits in the overlap with the previous view.
public sealed class TerrainDocument
{
    public const int Width = 1600;
    public const int ViewWidth = 800;
    public const int Dirt = 18, Grass = 19;
    private const int BatchSize = 128;
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("CLTERR01");
    private static readonly object EngineLock =
        typeof(E).GetField("threadLock", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
    private readonly byte[] cells = new byte[Width * (Width / 2 + 1)];
    private int count, originX, originY, row, column;

    public int Count { get { return count; } }

    private static int Left(int width, int y)
    {
        return width / 2 - Math.Min(y + 1, width - y);
    }

    private static int RowStart(int y)
    {
        if (y <= Width / 2) return y * (y + 1);
        int remaining = Width - y;
        return Width * (Width / 2 + 1) - remaining * (remaining + 1);
    }

    private static bool Interior(int width, int x, int y)
    {
        if (y < 0 || y >= width) return false;
        // Leave the native terrain border out of the editable area.
        int left = Left(width, y);
        return x >= left + 2 && x < width - left - 2;
    }

    public bool IsEditable(int x, int y) { return Interior(Width, x, y); }
    public static bool IsViewEditable(int x, int y) { return Interior(ViewWidth, x, y); }

    public void Add(int action, int worldX, int worldY, int brushSize)
    {
        if ((action != Dirt && action != Grass) || brushSize != 1)
            throw new ArgumentException("Select the single-tile dirt or grass brush.");
        if (!IsEditable(worldX, worldY)) throw new ArgumentOutOfRangeException("worldX", "Outside the editable diamond.");
        int index = RowStart(worldY) + worldX - Left(Width, worldY);
        if (cells[index] == 0) count++;
        cells[index] = (byte)action;
    }

    public void BeginReplay(int x, int y)
    {
        if (x < 0 || y < 0 || x > Width - ViewWidth || y > Width - ViewWidth)
            throw new ArgumentOutOfRangeException("x", "Editor origin is outside the world.");
        originX = x;
        originY = y;
        row = column = 0;
    }

    // Call once per native tick on a pristine editor map. The native queue
    // discards actions after 500; a batch leaves room for editor housekeeping.
    public bool ReplayBatch()
    {
        int enqueued = 0;
        lock (EngineLock)
        {
            while (row < ViewWidth)
            {
                int localLeft = Left(ViewWidth, row) + 2;
                int worldY = row + originY;
                int globalLeft = Left(Width, worldY);
                int start = Math.Max(localLeft, globalLeft + 2 - originX);
                int end = Math.Min(ViewWidth - localLeft, Width - globalLeft - 2 - originX);
                int rowBase = RowStart(worldY) + originX - globalLeft;
                column = Math.Max(column, start);
                while (column < end)
                {
                    int x = column++;
                    byte action = cells[rowBase + x];
                    if (action == 0) continue;
                    E.DLL_StartMapAction(action);
                    E.DLL_MapAction(action, x, row, 1, 1, false, false, 1);
                    if (++enqueued == BatchSize) return false;
                }
                column = 0;
                row++;
            }
        }
        return true;
    }

    public void Save(string path)
    {
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(cells);
                output.Write(Header, 0, Header.Length);
                output.Write(digest, 0, digest.Length);
                output.Write(cells, 0, cells.Length);
                output.Flush(true);
            }
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static TerrainDocument Load(string path)
    {
        var document = new TerrainDocument();
        using (var input = File.OpenRead(path))
        using (var sha = SHA256.Create())
        {
            if (input.Length != Header.Length + 32 + document.cells.Length)
                throw new InvalidDataException("Unexpected terrain file size.");
            foreach (byte expected in Header)
                if (input.ReadByte() != expected) throw new InvalidDataException("Unrecognized terrain file.");
            using (var reader = new BinaryReader(input))
            {
                byte[] digest = reader.ReadBytes(32);
                int offset = 0;
                while (offset < document.cells.Length)
                {
                    int read = input.Read(document.cells, offset, document.cells.Length - offset);
                    if (read == 0) throw new EndOfStreamException();
                    offset += read;
                }
                byte[] actual = sha.ComputeHash(document.cells);
                for (int i = 0; i < actual.Length; i++)
                    if (actual[i] != digest[i]) throw new InvalidDataException("Terrain checksum mismatch.");
            }
        }
        foreach (byte action in document.cells)
        {
            if (action == Dirt || action == Grass) document.count++;
            else if (action != 0) throw new InvalidDataException("Unknown terrain type.");
        }
        return document;
    }
}
