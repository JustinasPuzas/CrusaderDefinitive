using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using E = EngineInterface;

// Keep native mapper commands in order: forests, water, mineral deposits and
// ordinary ground update different layers. A last-colour-per-cell raster loses
// both their interactions and the native brush footprint.
public sealed class TerrainDocument
{
    public const int ViewWidth = 800;
    public const int Dirt = 18, Grass = 19;
    private const int BatchSize = 96;
    private const int MaxStamps = 8 * 1024 * 1024;
    private const int LegacyCells = 1281600;
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("CLTERR02");
    private static readonly int[] Radii = { 0,0,1,2,3,4,6,8,12,16 };
    private static readonly object EngineLock =
        typeof(E).GetField("threadLock", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

    private struct Stamp
    {
        public short X,Y,Action;
        public byte Size;
        public Stamp(int x,int y,int action,int size)
        { X=(short)x; Y=(short)y; Action=(short)action; Size=(byte)size; }
    }

    private readonly List<Stamp> stamps = new List<Stamp>();
    private readonly Stack<int> undo = new Stack<int>();
    private int gestureStart = -1;
    private int originX, originY, cursor;
    private readonly Queue<Stamp> edgeTiles = new Queue<Stamp>();
    public int WorldWidth { get; private set; }
    public int Count { get { return stamps.Count; } }
    public bool CanUndo { get { return undo.Count != 0; } }

    public TerrainDocument() : this(1600) {}
    public TerrainDocument(int width)
    {
        if (width != 1600 && width != 3200) throw new ArgumentOutOfRangeException("width");
        WorldWidth = width;
    }

    public static bool SupportsAction(int action)
    {
        return action == 5 || action == 11 || action == 12 || (action >= 14 && action <= 16) ||
               action == Dirt || action == Grass || action == 341 || IsTree(action);
    }

    private static bool IsTree(int action)
    {
        return (action >= 40 && action <= 43) || (action >= 130 && action <= 135) ||
               (action >= 153 && action <= 156);
    }

    private static int Radius(int action,int size)
    {
        if (IsTree(action)) return 2;
        return Radii[size] + (action == 15 ? 2 : 0);
    }

    private static int Left(int width,int y) { return width/2-Math.Min(y+1,width-y); }
    private static bool Interior(int width,int x,int y,int margin)
    {
        if (y<0 || y>=width) return false;
        int left=Left(width,y)+2+margin;
        return x>=left && x<width-left;
    }
    public bool IsEditable(int x,int y) { return Interior(WorldWidth,x,y,0); }
    public static bool IsViewEditable(int x,int y) { return Interior(ViewWidth,x,y,0); }
    public bool CanStamp(int action,int x,int y,int size)
    {
        return SupportsAction(action) && size>=1 && size<=9 && Interior(WorldWidth,x,y,Radius(action,size));
    }
    public static bool CanStampInView(int action,int x,int y,int size)
    {
        return SupportsAction(action) && size>=1 && size<=9 && Interior(ViewWidth,x,y,Radius(action,size));
    }

    public void BeginStroke() { gestureStart=stamps.Count; }
    public void EndStroke() { gestureStart=-1; }
    public void Add(int action,int x,int y,int brushSize)
    {
        if (!CanStamp(action,x,y,brushSize)) throw new ArgumentException("Brush falls outside editable terrain.");
        if (stamps.Count >= MaxStamps) throw new InvalidOperationException("Terrain project stamp limit reached.");
        if (gestureStart<0 || gestureStart==stamps.Count) undo.Push(stamps.Count);
        stamps.Add(new Stamp(x,y,action,brushSize));
    }
    public bool Undo()
    {
        EndStroke();
        if (!CanUndo) return false;
        int start=undo.Pop();
        stamps.RemoveRange(start,stamps.Count-start);
        return true;
    }

    public void BeginReplay(int x,int y)
    {
        if (x<0 || y<0 || x>WorldWidth-ViewWidth || y>WorldWidth-ViewWidth)
            throw new ArgumentOutOfRangeException("x","Editor view is outside the world.");
        originX=x; originY=y; cursor=0; edgeTiles.Clear();
    }

    private void QueueVisible(Stamp s)
    {
        int x=s.X-originX, y=s.Y-originY;
        int radius=Radius(s.Action,s.Size);
        if (x < -radius || x>=ViewWidth+radius || y < -radius || y>=ViewWidth+radius) return;
        if (CanStampInView(s.Action,x,y,s.Size))
        {
            edgeTiles.Enqueue(new Stamp(x,y,s.Action,s.Size));
            return;
        }
        // Trees are indivisible engine objects. Show them when the trunk is in
        // the native diamond. Terrain stamps can straddle windows; replay the
        // visible part of their original diamond using size-one native actions.
        if (IsTree(s.Action))
        {
            if (IsViewEditable(x,y)) edgeTiles.Enqueue(new Stamp(x,y,s.Action,1));
            return;
        }
        int brush=Radii[s.Size];
        for (int dy=-brush;dy<=brush;dy++)
        {
            int spread=brush-Math.Abs(dy);
            for (int dx=-spread;dx<=spread;dx++)
                if (IsViewEditable(x+dx,y+dy)) edgeTiles.Enqueue(new Stamp(x+dx,y+dy,s.Action,1));
        }
    }

    public bool ReplayBatch()
    {
        int issued=0, inspected=0;
        lock (EngineLock)
        {
            while (issued<BatchSize)
            {
                if (edgeTiles.Count==0)
                {
                    if (cursor>=stamps.Count) return true;
                    if (++inspected>8192) return false;
                    QueueVisible(stamps[cursor++]);
                    continue;
                }
                Stamp s=edgeTiles.Dequeue();
                E.DLL_StartMapAction(s.Action);
                E.DLL_MapAction(s.Action,s.X,s.Y,s.Size,1,false,false,1);
                issued++;
            }
        }
        return cursor==stamps.Count && edgeTiles.Count==0;
    }

    public void Save(string path)
    {
        string target=Path.GetFullPath(path);
        string temp=Path.Combine(Path.GetDirectoryName(target),Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            using (var writer=new BinaryWriter(file))
            using (var sha=SHA256.Create())
            {
                writer.Write(Header); writer.Write(new byte[32]); writer.Write(WorldWidth); writer.Write(stamps.Count);
                foreach (Stamp s in stamps)
                { writer.Write(s.X); writer.Write(s.Y); writer.Write(s.Action); writer.Write(s.Size); }
                writer.Flush();
                file.Position=40;
                byte[] digest=sha.ComputeHash(file);
                file.Position=8; writer.Write(digest); writer.Flush(); file.Flush(true);
            }
            if (File.Exists(target))
            {
                string backup = null;
                using(var existing=File.OpenRead(target))
                using(var reader=new BinaryReader(existing))
                    if(Encoding.ASCII.GetString(reader.ReadBytes(8))=="CLTERR01")
                        backup = target+"."+Guid.NewGuid().ToString("N")+".v1.bak";
                // Replace and retain the original bytes together on the first
                // save over a v1 file. Opening alone never migrates a file.
                File.Replace(temp,target,backup);
            }
            else File.Move(temp,target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static TerrainDocument Load(string path)
    {
        using (var file=File.OpenRead(path))
        using (var reader=new BinaryReader(file))
        using (var sha=SHA256.Create())
        {
            string version=Encoding.ASCII.GetString(reader.ReadBytes(8));
            bool legacy=version=="CLTERR01";
            if ((!legacy && version!="CLTERR02") || file.Length<40 || file.Length>48L+7L*MaxStamps ||
                (legacy && file.Length!=40+LegacyCells))
                throw new InvalidDataException("Invalid terrain project header or length.");
            byte[] saved=reader.ReadBytes(32), actual=sha.ComputeHash(file);
            for(int i=0;i<32;i++) if(saved[i]!=actual[i]) throw new InvalidDataException("Terrain checksum mismatch.");
            file.Position=40;
            if (legacy)
            {
                var result=new TerrainDocument();
                for(int y=0;y<1600;y++)
                    for(int x=Left(1600,y);x<1600-Left(1600,y);x++)
                    {
                        byte action=reader.ReadByte();
                        if(action==0) continue;
                        if((action!=Dirt && action!=Grass) || !result.IsEditable(x,y))
                            throw new InvalidDataException("Invalid legacy terrain cell.");
                        result.stamps.Add(new Stamp(x,y,action,1));
                    }
                return result;
            }
            int width=reader.ReadInt32(), count=reader.ReadInt32();
            if ((width!=1600 && width!=3200) || count<0 || count>MaxStamps || file.Length!=48L+7L*count)
                throw new InvalidDataException("Invalid terrain dimensions or stamp count.");
            var doc=new TerrainDocument(width);
            doc.stamps.Capacity=count;
            for (int i=0;i<count;i++)
            {
                var s=new Stamp(reader.ReadInt16(),reader.ReadInt16(),reader.ReadInt16(),reader.ReadByte());
                if (!doc.CanStamp(s.Action,s.X,s.Y,s.Size)) throw new InvalidDataException("Invalid terrain stamp.");
                doc.stamps.Add(s);
            }
            return doc;
        }
    }
}
