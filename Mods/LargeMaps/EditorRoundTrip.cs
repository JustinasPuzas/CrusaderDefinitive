using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using E = EngineInterface;

internal sealed unsafe class EditorRoundTrip : NativeMapSession
{
    private void Blank()
    {
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(800,0,false,false,(byte*)&data);
        if(data.errorCode!=1 || data.mapSize!=800) throw new InvalidDataException("Native editor initialization failed.");
        Tick();
    }

    private void Replay(TerrainDocument world,int ox,int oy)
    {
        world.BeginReplay(ox,oy);
        bool done;
        do { done=world.ReplayBatch(); Tick(); } while(!done);
    }

    private static void Paint(TerrainDocument world,int x,int y,int ox,int oy,int tool,int size,int state=1)
    {
        if (!world.CanStamp(tool,x,y,size) || !TerrainDocument.CanStampInView(tool,x-ox,y-oy,size))
            throw new InvalidOperationException("Sample brush crosses the editor boundary.");
        E.StartMapperItem(tool);
        E.PlaceMapperItem(tool,x-ox,y-oy,size,1,false,false,state);
        world.Add(tool,x,y,size);
    }

    private static void Check(int x,int y,int ox,int oy,int logic,int ground)
    {
        E.LogicDebugInfo cell=new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x-ox,y-oy,(byte*)&cell);
        if((cell.logic_layer&logic)!=logic || cell.logic2_layer!=ground)
            throw new InvalidDataException(String.Format("World ({0},{1}) in view ({2},{3}): expected flags {4:X}/{5:X}, got {6:X}/{7:X}.",
                x,y,ox,oy,logic,ground,cell.logic_layer,cell.logic2_layer));
    }

    private static void VerifyDistrict(int c,int ox,int oy)
    {
        Check(c-1,c,ox,oy,0x8000,16);
        Check(c,c,ox,oy,0x8000,2);
        Check(c+5,c+20,ox,oy,0x1000,0);   // tree
        Check(c+28,c+30,ox,oy,0x20000,0); // inside a size-five quarry brush
        Check(c+35,c+30,ox,oy,0x8000,0);  // outside that brush
        Check(c+50,c+30,ox,oy,0x80000,0);
        Check(c+70,c+30,ox,oy,0x100000,0);
        Check(c+90,c+30,ox,oy,0x200000,0);
    }

    internal static int Run(string work,string mode)
    {
        int split=mode.LastIndexOf('-');
        int width=int.Parse(mode.Substring(split+1));
        string phase=mode.Substring(8,split-8);
        int c=width/2, ox=c-400, oy=c-400;
        var session=new EditorRoundTrip();
        session.Blank();
        string file=Path.Combine(work,"terrain-"+width+".clterrain");
        byte[] mapPath=Encoding.Unicode.GetBytes(Path.Combine(work,"viewport-"+width+".map"));
        if(phase=="write")
        {
            if(width==1600) session.CheckLegacyMigration(work);
            var world=new TerrainDocument(width);
            Paint(world,c-1,c,ox,oy,19,1);
            Paint(world,c,c,ox,oy,18,1);
            Paint(world,c+5,c+20,ox,oy,41,1);
            Paint(world,c+30,c+30,ox,oy,12,5);
            Paint(world,c+50,c+30,ox,oy,16,5);
            Paint(world,c+70,c+30,ox,oy,14,5);
            Paint(world,c+90,c+30,ox,oy,15,5);
            // An ordinary click/drag must be removed as one undo unit.
            world.BeginStroke();
            Paint(world,c+125,c,ox,oy,19,4);
            Paint(world,c+130,c,ox,oy,19,4,2);
            world.EndStroke();
            session.Tick();
            VerifyDistrict(c,ox,oy);
            Check(c+130,c,ox,oy,0x8000,16);
            if(!world.Undo() || world.Count!=7) throw new InvalidDataException("Grouped undo failed.");
            session.Blank(); session.Replay(world,ox,oy);
            Check(c+130,c,ox,oy,0x8000,0);
            // More than one batch, and a wide brush crossing a later viewport's edge.
            for(int i=0;i<150;i++) Paint(world,c-100+i,c+70,ox,oy,19,1);
            Paint(world,c-204,c,ox,oy,19,9);
            session.Tick();
            session.Blank();
            Paint(world,width-100,c,width-800,oy,41,1);
            session.Tick();
            Check(width-100,c,width-800,oy,0x1000,0);
            world.Save(file);
            Console.WriteLine("Width {0}: native brushes, drag, grouped undo and distant tree passed. Saved {1} brush applications.",width,world.Count);
        }
        else if(phase=="project")
        {
            var world=TerrainDocument.Load(file);
            if(world.WorldWidth!=width || world.Count!=159 || world.CanUndo) throw new InvalidDataException("Incorrect reloaded project.");
            session.Replay(world,width-800,oy);
            Check(width-100,c,width-800,oy,0x1000,0);
            session.Blank(); ox+=200; session.Replay(world,ox,oy);
            // Original large grass stamp now has its centre outside the view.
            Check(c-195,c,ox,oy,0x8000,16);
            VerifyDistrict(c,ox,oy);
            Check(c+49,c+70,ox,oy,0x8000,16);
            foreach(int rotation in new[]{2,4,6,0})
            {
                E.DLL_SetMapRotation(rotation,400,400); session.Tick();
                VerifyDistrict(c,ox,oy);
            }
            fixed(byte* p=mapPath)
                if(E.DLL_SaveSaveGame(p,mapPath.Length,400,400,400,400,false,false,true)<=0)
                    throw new IOException("Native viewport save failed.");
            Console.WriteLine("Width {0}: reopened in new process; overlap, clipped terrain brush, resource flags and four rotations passed.",width);
        }
        else if(phase=="native-load")
        {
            E.LoadMapReturnData data=new E.LoadMapReturnData();
            E.DLL_PreInitMap_Editor(160,0,false,false,(byte*)&data);
            fixed(byte* p=mapPath)
                if(E.DLL_LoadSaveGame(p,mapPath.Length,(byte*)&data,true)<=0 || data.mapSize!=800)
                    throw new IOException("Native reload failed.");
            VerifyDistrict(c,ox+200,oy);
            Console.WriteLine("Native 800 viewport reopened with grass, dirt, tree, stone, iron, river and ford.");
        }
        else throw new ArgumentException("Unknown terrain probe mode.");
        return 0;
    }

    private void CheckLegacyMigration(string work)
    {
        // One real v1 cell in row 800, written with the exact 0.1.2 file layout.
        string path=Path.Combine(work,"old-project.clterrain");
        byte[] cells=new byte[1281600];
        cells[800*801+800]=19;
        using(var writer=new BinaryWriter(File.Create(path)))
        using(var sha=SHA256.Create())
        {
            writer.Write(Encoding.ASCII.GetBytes("CLTERR01"));
            writer.Write(sha.ComputeHash(cells));
            writer.Write(cells);
        }
        byte[] old=File.ReadAllBytes(path);
        var migrated=TerrainDocument.Load(path);
        Replay(migrated,400,400);
        Check(800,800,400,400,0x8000,16);
        migrated.Save(path);
        string backup=Directory.GetFiles(work,"old-project.clterrain.*.v1.bak").Single();
        if(!File.ReadAllBytes(backup).SequenceEqual(old) || TerrainDocument.Load(path).Count!=1)
            throw new InvalidDataException("Legacy map backup or migration failed.");
        Blank();
        Console.WriteLine("Reopened 0.1.2 terrain and verified its original bytes survive the first 0.2.0 save.");
    }
}
