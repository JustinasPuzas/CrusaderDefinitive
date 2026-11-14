using System;
using System.IO;
using System.Text;
using E = EngineInterface;

internal sealed unsafe class EditorRoundTrip
{
    private readonly short[] tiles = new short[14700000];
    private readonly byte[] radar = new byte[4 * 802 * 802];
    private readonly byte[] state = new byte[3000000];
    private readonly byte[] chores = new byte[1000000];
    private readonly int[] selected = new int[20000];

    private void Tick()
    {
        fixed (short* t = tiles) fixed (byte* r = radar, s = state, c = chores) fixed (int* units = selected)
            E.DLL_RunTick(t,r,false,400,400,false,false,false,s,false,false,false,false,false,false,false,false,
                0,0,32,32,128,128,1,1,false,false,400,400,c,units,false,-1,-1,0,32,0,32);
    }

    private void Blank()
    {
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(800, 0, false, false, (byte*)&data);
        if (data.errorCode != 1 || data.mapSize != 800) throw new InvalidDataException("Native editor initialization failed.");
        Tick();
    }

    private static void CheckTile(int x, int y, int originX, int originY, int expected)
    {
        E.LogicDebugInfo tile = new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x-originX, y-originY, (byte*)&tile);
        if (tile.logic2_layer != expected)
            throw new InvalidDataException("Unexpected native terrain at (" + x + "," + y + "): " + tile.logic2_layer);
    }

    private void Paint(TerrainDocument world, int x, int y, int originX, int originY, int action)
    {
        if (!world.IsEditable(x,y) || !TerrainDocument.IsViewEditable(x-originX,y-originY))
            throw new InvalidDataException("Paint sample outside viewport.");
        E.DLL_StartMapAction(action);
        E.DLL_MapAction(action,x-originX,y-originY,1,1,false,false,1);
        world.Add(action,x,y,1);
    }

    internal static int Run(string work, string mode)
    {
        var session = new EditorRoundTrip();
        session.Blank();
        string docPath = Path.Combine(work, "terrain.clterrain");
        byte[] mapPath = Encoding.Unicode.GetBytes(Path.Combine(work, "viewport.map"));
        TerrainDocument world;
        if (mode == "terrain-write")
        {
            world = new TerrainDocument();
            session.Paint(world,799,800,400,400,TerrainDocument.Grass);
            session.Paint(world,800,800,400,400,TerrainDocument.Dirt);
            session.Tick();
            CheckTile(799,800,400,400,16);
            CheckTile(800,800,400,400,2);
            // Force more than one replay batch and check the last cell was consumed.
            for (int i=0; i<150; i++)
                session.Paint(world,700+i,825,400,400,TerrainDocument.Grass);
            session.Tick();
            session.Blank();
            session.Paint(world,1500,800,800,400,TerrainDocument.Grass);
            session.Tick();
            CheckTile(1500,800,800,400,16);
            world.Save(docPath);
            Console.WriteLine("Painted native tiles at world x=799, 800 and 1500. Saved " + world.Count + " tiles.");
        }
        else if (mode == "terrain-project")
        {
            world = TerrainDocument.Load(docPath);
            if (world.Count != 153) throw new InvalidDataException("Unexpected number of saved tiles.");
            session.Replay(world, 800,400);
            CheckTile(1500,800,800,400,16);
            session.Blank();
            session.Replay(world, 500,400);
            CheckTile(799,800,500,400,16);
            CheckTile(800,800,500,400,2);
            CheckTile(801,800,500,400,0);
            CheckTile(849,825,500,400,16);
            fixed (byte* path = mapPath)
                if (E.DLL_SaveSaveGame(path,mapPath.Length,400,400,400,400,false,false,true) <= 0)
                    throw new IOException("Native map save failed.");
            Console.WriteLine("Reopened the world in a new process, checked two views and saved the shifted native viewport.");
        }
        else if (mode == "terrain-native-load")
        {
            E.LoadMapReturnData data = new E.LoadMapReturnData();
            E.DLL_PreInitMap_Editor(160,0,false,false,(byte*)&data);
            fixed (byte* path = mapPath)
                if (E.DLL_LoadSaveGame(path,mapPath.Length,(byte*)&data,true) <= 0 || data.mapSize != 800)
                    throw new InvalidDataException("Native editor reload failed.");
            CheckTile(799,800,500,400,16);
            CheckTile(800,800,500,400,2);
            CheckTile(801,800,500,400,0);
            CheckTile(849,825,500,400,16);
            Console.WriteLine("Reopened the 800-wide .map in a third process: grass, dirt and untouched ground match.");
        }
        else throw new ArgumentException("Unknown round-trip mode.");
        return 0;
    }

    private void Replay(TerrainDocument world, int originX, int originY)
    {
        world.BeginReplay(originX,originY);
        bool done;
        do { done = world.ReplayBatch(); Tick(); } while (!done);
    }
}
