using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

internal sealed unsafe partial class WideMatchProbe
{
    private struct PlacementTile
    {
        internal int Structure, Construction, Alpha, Graphic, Offset;
    }

    private void CheckPlacementFootprints()
    {
        checkApproaches=true;
        Start();
        var board=new Battlefield();
        using(var report=File.CreateText(Path.Combine(dir,"placement-tiles.tsv")))
        {
            report.WriteLine("case\tmapper\tstage\tcursorX\tcursorY\tviewX\tviewY\tresult\tdx\tdy\tpacked\tstructure\tconstruction\talpha\tgraphic");
            var existing=board.Buildings().Where(b=>b.Owner==1 && b.Type==10).ToList();
            Console.WriteLine("Initial stockpiles: "+String.Join(" ",existing.Select(b=>b.Id+"@"+b.X+","+b.Y)));
            if(existing.Count==0) throw new InvalidDataException("The stockpile adjacency control is missing.");
            var directions=new[]{new[]{1,0},new[]{0,1},new[]{-1,0},new[]{0,-1}};
            var candidateSites=from radius in Enumerable.Range(1,9)
                               from anchor in existing
                               from axis in directions
                               select new[]{anchor.X+axis[0]*radius,anchor.Y+axis[1]*radius};
            if(!FindPlacement(report,"stockpile-near-home",BuildOption.Find("stockpile"),candidateSites))
                throw new IOException("No paid stockpile placement succeeded at the stocked keep.");

            var before=new[]{new[]{mid-12,mid+10},new[]{mid-12,mid+15}};
            if(!FindPlacement(report,"hovel-west-of-seam",BuildOption.Find("hovel"),before))
                throw new IOException("The west-side hovel control failed.");
            var after=new[]{new[]{mid+12,mid+10},new[]{mid+12,mid+15}};
            if(!FindPlacement(report,"hovel-east-of-seam",BuildOption.Find("hovel"),after))
                throw new IOException("The east-side hovel control failed.");
            var granary=new[]{new[]{mid+21,mid+22},new[]{mid+27,mid+22}};
            if(!FindPlacement(report,"granary-east-of-seam",BuildOption.Find("granary"),granary))
                throw new IOException("The east-side granary control failed.");
        }
    }

    private bool FindPlacement(StreamWriter report,string name,BuildOption build,IEnumerable<int[]> candidates)
    {
        var board=new Battlefield();
        int mapper=(int)build.Mapper;
        int type=(int)build.Structure;
        int attempted=0;
        foreach(int[] cursor in candidates)
        {
            int x=cursor[0],y=cursor[1];
            if(!Inside(x,y)) continue;
            E.DLL_StartMapAction(mapper);
            TickAt(x,y,x,y);
            var before=PlacementTiles(x,y);
            int hover=E.DLL_MapAction(mapper,x,y,0,1,true,true,0);
            var immediate=PlacementTiles(x,y);
            TickAt(x,y,x,y);
            var drawn=PlacementTiles(x,y);
            int panned=E.DLL_MapAction(mapper,x,y,0,1,true,true,0);
            TickAt(x,y,x+8,y-6);
            var pannedTiles=PlacementTiles(x,y);
            int alternate=(int)(build.Name=="granary" ? Enums.eMappers.MAPPER_HOVEL : Enums.eMappers.MAPPER_GRANARY);
            E.DLL_StartMapAction(alternate);
            int afterOther=E.DLL_MapAction(mapper,x,y,0,1,true,true,0);
            TickAt(x,y,x,y);
            var otherSelection=PlacementTiles(x,y);
            E.DLL_StartMapAction(mapper);
            int restored=E.DLL_MapAction(mapper,x,y,0,1,true,true,0);
            TickAt(x,y,x,y);
            var restoredTiles=PlacementTiles(x,y);
            if(new[]{immediate,drawn,pannedTiles,otherSelection,restoredTiles}.Any(
                sample=>Enumerable.Range(0,before.Length).Any(i=>before[i].Structure!=sample[i].Structure)))
                throw new InvalidDataException("A preview call changed native structure occupancy.");
            int placed=E.DLL_MapAction(mapper,x,y,0,1,true,false,1);
            for(int tick=0;tick<4;tick++) TickAt(x,y,x,y);
            var end=PlacementTiles(x,y);
            var current=board.Buildings().ToDictionary(b=>b.Id,b=>b);
            var newTiles=Enumerable.Range(0,end.Length).Where(i=>{
                Building b;
                return end[i].Structure!=before[i].Structure && current.TryGetValue(end[i].Structure,out b) &&
                       b.Owner==1 && b.Type==type;
            }).ToArray();
            attempted++;
            if(newTiles.Length==0) continue;
            var ids=String.Join(",",newTiles.Select(i=>end[i].Structure).Distinct());
            Console.WriteLine("{0}: width {1}, mapper {2}, native size {3}, cursor ({4},{5}), built IDs {6}, new tiles {7}, " +
                "preview sprites immediately/tick/pan/alternate/restored {8}/{9}/{10}/{11}/{12}, attempts {13}.", name,width,mapper,
                E.DLL_GetMapperSize(mapper),x,y,ids,newTiles.Length,PreviewCount(before,immediate),
                PreviewCount(before,drawn),PreviewCount(before,pannedTiles),PreviewCount(before,otherSelection),
                PreviewCount(before,restoredTiles),attempted);
            WritePlacement(report,name,mapper,"before",x,y,x,y,0,before);
            WritePlacement(report,name,mapper,"hover-immediate",x,y,x,y,hover,immediate);
            WritePlacement(report,name,mapper,"hover-after-tick",x,y,x,y,hover,drawn);
            WritePlacement(report,name,mapper,"hover-after-pan",x,y,x+8,y-6,panned,pannedTiles);
            WritePlacement(report,name,mapper,"hover-after-alternate-mapper",x,y,x,y,afterOther,otherSelection);
            WritePlacement(report,name,mapper,"hover-after-restoring-mapper",x,y,x,y,restored,restoredTiles);
            WritePlacement(report,name,mapper,"placed",x,y,x,y,placed,end);
            return true;
        }
        Console.WriteLine("{0}: {1} unsuccessful placement candidates; play clock {2}.",name,attempted,Economy().Clock);
        return false;
    }

    private const int PlacementRadius=12, PlacementSide=PlacementRadius*2+1;

    private PlacementTile[] PlacementTiles(int x,int y)
    {
        var result=new PlacementTile[PlacementSide*PlacementSide];
        for(int dy=-PlacementRadius;dy<=PlacementRadius;dy++)
            for(int dx=-PlacementRadius;dx<=PlacementRadius;dx++)
            {
                var hit=new E.LogicDebugInfo();
                E.DLL_GetLayerDebug(x+dx,y+dy,(byte*)&hit);
                result[(dy+PlacementRadius)*PlacementSide+dx+PlacementRadius]=new PlacementTile {
                    Structure=hit.structure_layer, Construction=hit.construction_gfx_layer,
                    Alpha=hit.alpha_gfx_layer, Graphic=hit.gfx_layer, Offset=hit.mapOfset
                };
            }
        return result;
    }

    private static int PreviewCount(PlacementTile[] before,PlacementTile[] after)
    {
        return Enumerable.Range(0,before.Length).Count(i=>before[i].Construction!=after[i].Construction ||
                                                             before[i].Alpha!=after[i].Alpha);
    }

    private static void WritePlacement(StreamWriter output,string name,int mapper,string stage,int x,int y,
                                       int viewX,int viewY,int status,PlacementTile[] tiles)
    {
        for(int i=0;i<tiles.Length;i++)
        {
            var tile=tiles[i];
            output.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}\t{9}\t{10}\t{11}\t{12}\t{13}\t{14}",
                name,mapper,stage,x,y,viewX,viewY,status,i%PlacementSide-PlacementRadius,i/PlacementSide-PlacementRadius,
                tile.Offset,tile.Structure,tile.Construction,tile.Alpha,tile.Graphic);
        }
        output.Flush();
    }
}
