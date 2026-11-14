using System;
using System.Collections.Generic;
using System.IO;
using Crusader.Game;
using E = EngineInterface;

// Compare the same brush gestures and footprints in stock and wide worlds.
internal sealed unsafe class ResourceBrushProbe : NativeMapSession
{
    private const int Tree = 41, Quarry = 12, Iron = 16;
    private const int WoodFlag = 0x1000, StoneFlag = 0x20000, IronFlag = 0x80000;
    private readonly List<int[]> sites = new List<int[]>();
    private readonly int width;

    internal ResourceBrushProbe(int width, int[,] keeps)
    {
        this.width = width;
        for (int seat = 0; seat < keeps.GetLength(0); seat++)
            AddDistrict(keeps[seat,0] - 22, keeps[seat,1] + 26);
        // Independent controls at high x and high y, off the two center rows.
        AddDistrict(width - 92, width/2 + 8);
        AddDistrict(width/2 - 16, width - 92);
    }

    private void AddDistrict(int x, int y)
    {
        sites.Add(new int[] {Tree, x, y});
        sites.Add(new int[] {Quarry, x + 14, y});
        sites.Add(new int[] {Iron, x + 28, y});
    }

    private static E.LogicDebugInfo Tile(int x, int y)
    {
        E.LogicDebugInfo cell = new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x, y, (byte*)&cell);
        return cell;
    }

    internal void Paint()
    {
        foreach (int[] site in sites)
        {
            int action = site[0], x = site[1], y = site[2];
            int size = action == Tree ? 1 : 5;
            E.DLL_StartMapAction(action);
            E.DLL_MapAction(action, x, y, size, 1, false, false, 1);
            Tick();
            E.DLL_MapAction(action, x, y, size, 1, false, false, 3);
            Tick();
        }
    }

    internal void Verify(string phase)
    {
        var trunks = new HashSet<int>();
        byte* organisms = (byte*)GameBuild.RequireSupportedModule() + 0x32de440;
        int stone = 0, iron = 0;
        foreach (int[] site in sites)
        {
            int action = site[0], x = site[1], y = site[2];
            int bit = action == Tree ? WoodFlag : action == Quarry ? StoneFlag : IronFlag;
            // A stock size-five ore brush paints a 41-tile diamond. Inspect
            // its entire bounding square and an untouched one-tile surround.
            int border = action == Tree ? 2 : 5;
            for (int dy = -border; dy <= border; dy++)
                for (int dx = -border; dx <= border; dx++)
                {
                    var cell = Tile(x+dx, y+dy);
                    bool painted = action == Tree ? dx == 0 && dy == 0 : Math.Abs(dx)+Math.Abs(dy) <= 4;
                    int actual = cell.logic_layer & (WoodFlag | StoneFlag | IronFlag);
                    if (actual != (painted ? bit : 0) || cell.organism_layer != 0 && !(painted && action == Tree))
                        throw new InvalidDataException(string.Format("{0}: brush {1}, tile ({2},{3}) has flags {4:X}, organism {5}.",
                            phase, action, x+dx, y+dy, actual, cell.organism_layer));
                    if (!painted) continue;
                    if (action == Tree)
                    {
                        int id = cell.organism_layer;
                        if (id <= 0 || id >= 4000 || !trunks.Add(id))
                            throw new InvalidDataException("Missing or shared tree ID at ("+x+","+y+").");
                        byte* organism = organisms + id*0x9c;
                        if (*(short*)(organism+0x68) != 2 || *(short*)(organism+0x6a) != 2 ||
                            *(short*)(organism+0x86) != x || *(short*)(organism+0x88) != y)
                            throw new InvalidDataException("Stored tree ID has no live tree at ("+x+","+y+").");
                    }
                    if (action == Quarry) stone++;
                    if (action == Iron) iron++;
                }
        }
        Console.WriteLine("{0}: {1} distinct trees, {2} quarry tiles and {3} iron tiles at six keeps and two distant sites.",
            phase, trunks.Count, stone, iron);
    }

    internal void VerifyResourceScan()
    {
        byte* image = (byte*)GameBuild.RequireSupportedModule();
        // The native tile inspector reads this same coarse-record base. It
        // exposes the stone and iron counts, but omits the wood byte at +7.
        byte* records = image + *(int*)(image + 0x83be7);
        var checkedCells = new HashSet<int>();
        int wood = 0, stone = 0, iron = 0;
        var failures = new List<string>();
        foreach (int[] site in sites)
        {
            int radius = site[0] == Tree ? 0 : 4;
            for (int y = (site[2]-radius)/5; y <= (site[2]+radius)/5; y++)
                for (int x = (site[1]-radius)/5; x <= (site[1]+radius)/5; x++)
                {
                    int index = x*(width/5)+y;
                    if (!checkedCells.Add(index)) continue;
                    int trunks = 0, quarry = 0, ore = 0;
                    for (int dy = 0; dy < 5; dy++)
                        for (int dx = 0; dx < 5; dx++)
                        {
                            var cell = Tile(x*5+dx, y*5+dy);
                            if ((cell.logic_layer & WoodFlag) != 0) trunks++;
                            if ((cell.logic_layer & StoneFlag) != 0) quarry++;
                            if ((cell.logic_layer & IronFlag) != 0) ore++;
                        }
                    var coarse = Tile(x*5, y*5);
                    int timber = records[index*48+7];
                    if (timber != 3*trunks || coarse.town_stone_value != quarry || coarse.town_iron != ore)
                        failures.Add(string.Format(
                            "Resource scan at ({0},{1}) expected wood/stone/iron {2}/{3}/{4}, found {5}/{6}/{7}.",
                            x*5,y*5,3*trunks,quarry,ore,timber,coarse.town_stone_value,coarse.town_iron));
                    wood += timber; stone += coarse.town_stone_value; iron += coarse.town_iron;
                }
        }
        Console.WriteLine("Native resource scan: wood {0}, stone {1}, iron {2}.",wood,stone,iron);
        if (failures.Count != 0) throw new InvalidDataException(string.Join(Environment.NewLine, failures));
    }
}
