using System;
using System.Collections.Generic;
using System.Linq;
using E=EngineInterface;
namespace Crusader.Game {
// Economic service priority is independent of speculative masonry completion.
public static class CastleServicePolicy {
    public const int StockpileType = 10;
    public const int StockpileRadius = 2;
    public const int StockpileReserveRadius = 3;
    public const int StockpileRelaxedMaxHeightDelta = 12;
    public const int StockpileRelaxedMaxPadSpread = 8;
    // Verified DE 2.8.2 (CrusaderDE.dll 0x6a190 / 0x9179e..0x917cc / 0x77e60 / 0x78aff->0x790df / 0x2d2e90[0] / 0x7b060 / 0x6d9f6->0x6dc6f->0x72e10):
    //   - MAPPER_BEDOUIN_STOCKADE (79, STRUCT_BEDOUIN_STOCKADE=108, Bedouin Stockade, sub-quads 108/57/58/56),
    //     MAPPER_BARRACKS_WOOD (86, STRUCT_BARRACKS_WOOD=8, Mercenary Post), and
    //     MAPPER_BARRACKS_STONE (87, STRUCT_BARRACKS_STONE=9) share the identical four-quadrant 10x10 footprint
    //     [cx-2..cx+7, cy-2..cy+7] (base 5x5 origin [cx-2..cx+2, cy-2..cy+2] + 3 parade-ground quadrants offset by
    //     (+5,0), (0,+5), (+5,+5) at default rot=0; struct tables 0x2e7af0..0x2e5c20 bit-for-bit identical:
    //     max tile elevation <= 200, max footprint spread <= 12, organism_layer == 0, and strict rejection of slope (0x08),
    //     cliff/edge (0x01|0x04|0x10|0x20|0x80|0x0f000000|0x10000000|0x40000000), rock (0x0400),
    //     trees/shrubs (0x1000|0x2000), and moat/water/ford/marsh (0x4000|0x100000|0x200000|0x20000000)).
    public const int MaxNativeServiceElevation = 200;
    public const int StoneBarracksMinOffset = -2;
    public const int StoneBarracksMaxOffset = 7;
    public const int MercenaryPostMinOffset = -2;
    public const int MercenaryPostMaxOffset = 7;
    public const int BedouinStockadeMinOffset = -2;
    public const int BedouinStockadeMaxOffset = 7;
    private const int StockpileSlopeFlag = 0x0008;
    private const int UnbuildableStockpileLogic =
        0x0001 | 0x0004 | 0x0008 | 0x0080 | 0x4000 | 0x100000 | 0x200000 | 0x20000000 | 0x40000000;
    public const int UnbuildableServiceLogic =
        UnbuildableStockpileLogic | 0x0010 | 0x0020 | 0x0400 | 0x1000 | 0x2000 | 0x0f000000 | 0x10000000;
    private const int RelaxedUnbuildableStockpileLogic = UnbuildableStockpileLogic & ~StockpileSlopeFlag;

    public sealed class StockpilePad {
        public int X, Y, Contact, Face, Offset, HeightDelta, HeightTier;
    }

    public static int StoneReserve(bool hasBarracks) {return hasBarracks?0:15;}
    public static bool OptionalDefenseFunded(bool barracks,bool armoury,int gold,int food) {return barracks && armoury && gold>=650 && food>=50;}
    public static bool OptionalDefenseFunded(bool barracks,bool armoury,int gold,int food,bool basicLookout) {
        return basicLookout ? gold>=200 && food>=20 : OptionalDefenseFunded(barracks,armoury,gold,food);
    }
    public static bool CanBuild(string name,int wood,int stone,int gold,int food) {
        if(name=="barracks")return stone>=15 && gold>=200 && food>=15;
        if(name=="granary" || name=="market")return wood>=5;
        if(name=="post")return wood>=10 && gold>=100;
        if(name=="armoury")return wood>=5 && gold>=150 && food>=15;
        if(name=="mill")return wood>=20 && gold>=100;
        if(name=="bakery")return wood>=10 && gold>=75;
        if(name=="fletcher")return wood>=20 && gold>=250 && food>=20;
        return false;
    }
    public static bool FlatServiceFootprint(int x,int y,Func<int,int,E.LogicDebugInfo> read) {
        return FlatServiceFootprint(x,y,read,-2,2);
    }
    public static bool FlatServiceFootprint(int x,int y,Func<int,int,E.LogicDebugInfo> read,int minOffset,int maxOffset) {
        int baseHeight=-1;
        for(int dx=minOffset;dx<=maxOffset;dx++)for(int dy=minOffset;dy<=maxOffset;dy++) {
            int px=x+dx,py=y+dy;
            if(!GameWorld.ContainsCoordinate(px,py))return false;
            var t=read(px,py);
            if(t.structure_layer!=0 || t.path_connection_layer<=0 || TeamEnclosure.Wall(t) ||
                t.occupancy_layer!=0 || t.organism_layer!=0 || t.height_layer!=t.default_height_layer ||
                t.default_height_layer>MaxNativeServiceElevation ||
                (t.logic_layer&UnbuildableServiceLogic)!=0)return false;
            if(baseHeight<0)baseHeight=t.default_height_layer;
            else if(t.default_height_layer!=baseHeight)return false;
        }
        return true;
    }
    public static bool StoneBarracksFootprintValid(int x,int y,Func<int,int,E.LogicDebugInfo> read,
        int minOffset=StoneBarracksMinOffset,int maxOffset=StoneBarracksMaxOffset) {
        if(!FlatServiceFootprint(x,y,read,minOffset,maxOffset))return false;
        for(int dx=minOffset;dx<=maxOffset;dx++)for(int dy=minOffset;dy<=maxOffset;dy++) {
            var t=read(x+dx,y+dy);
            if(t.town_iron>0 || t.town_stone_value>0)return false;
        }
        return true;
    }
    public static bool MercenaryPostFootprintValid(int x,int y,Func<int,int,E.LogicDebugInfo> read,
        int minOffset=MercenaryPostMinOffset,int maxOffset=MercenaryPostMaxOffset) {
        return StoneBarracksFootprintValid(x,y,read,minOffset,maxOffset);
    }
    public static bool BedouinStockadeFootprintValid(int x,int y,Func<int,int,E.LogicDebugInfo> read,
        int minOffset=BedouinStockadeMinOffset,int maxOffset=BedouinStockadeMaxOffset) {
        return StoneBarracksFootprintValid(x,y,read,minOffset,maxOffset);
    }
    // Build commands use cursors, not positive-corner origins. A centered envelope
    // protects six-tile service footprints and a walking aisle on every side.
    public static bool ClearCursor(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,out string reason) {
        return ClearCursor(x,y,read,reserved,4,4,out reason);
    }
    public static bool ClearCursor(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,int reserveRadius,out string reason) {
        return ClearCursor(x,y,read,reserved,4,reserveRadius,out reason);
    }
    public static bool ClearCursor(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,int envelopeRadius,int reserveRadius,out string reason) {
        for(int dx=-envelopeRadius;dx<=envelopeRadius;dx++)for(int dy=-envelopeRadius;dy<=envelopeRadius;dy++) {
            int px=x+dx,py=y+dy;
            if(!GameWorld.ContainsCoordinate(px,py)) {reason="outside map";return false;}
            var t=read(px,py);
            if(t.structure_layer!=0) {reason="occupied at "+px+","+py+" by structure "+t.structure_layer;return false;}
            bool checkReserved=Math.Abs(dx)<=reserveRadius && Math.Abs(dy)<=reserveRadius;
            if(t.path_connection_layer<=0 || TeamEnclosure.Wall(t) || (t.logic_layer&(0x4000|0x40000000|0x1000))!=0 || t.town_iron>0 || t.town_stone_value>0 || (checkReserved && reserved(px,py))) {reason="terrain, mineral, road or construction reservation at "+px+","+py;return false;}
        }
        reason="centered cursor envelope clear";return true;
    }

    private static int CellKey(int x,int y) { return x * GameWorld.NativeWidth + y; }

    private static HashSet<int> CollectStockpileTiles(IList<Building> stockpiles,Func<int,int,E.LogicDebugInfo> read,out int stockHeight) {
        var occupied=new HashSet<int>();
        stockHeight=0;
        bool hasHeight=false;
        if(stockpiles==null || stockpiles.Count==0)return occupied;
        foreach(var b in stockpiles) {
            if(b==null || b.Type!=StockpileType)continue;
            bool observed=false;
            for(int px=b.X-1;px<=b.X+5;px++) {
                for(int py=b.Y-1;py<=b.Y+5;py++) {
                    if(!GameWorld.ContainsCoordinate(px,py))continue;
                    var t=read(px,py);
                    if(t.structure_layer!=b.Id)continue;
                    occupied.Add(CellKey(px,py));
                    if(!hasHeight) { stockHeight=t.default_height_layer; hasHeight=true; }
                    observed=true;
                }
            }
            if(!observed) {
                for(int dx=0;dx<2;dx++)for(int dy=0;dy<2;dy++) {
                    int px=b.X+dx,py=b.Y+dy;
                    if(!GameWorld.ContainsCoordinate(px,py))continue;
                    occupied.Add(CellKey(px,py));
                    if(!hasHeight) { stockHeight=read(px,py).default_height_layer; hasHeight=true; }
                }
            }
        }
        return occupied;
    }

    private static List<int[]> StockpileClusters(HashSet<int> occupied) {
        var clusters=new List<int[]>();
        var visited=new HashSet<int>();
        foreach(int seed in occupied) {
            if(!visited.Add(seed))continue;
            var queue=new Queue<int>();
            queue.Enqueue(seed);
            int minX=seed/GameWorld.NativeWidth,maxX=minX,minY=seed%GameWorld.NativeWidth,maxY=minY;
            while(queue.Count>0) {
                int cell=queue.Dequeue();
                int cx=cell/GameWorld.NativeWidth,cy=cell%GameWorld.NativeWidth;
                if(cx<minX)minX=cx;if(cx>maxX)maxX=cx;if(cy<minY)minY=cy;if(cy>maxY)maxY=cy;
                // Native 5x5 stockpiles place four 2x2 quadrants separated by a 1-tile cross walkway,
                // so tiles within Chebyshev distance 2 belong to the same contiguous stockpile cluster.
                for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++) {
                    if(dx==0 && dy==0)continue;
                    int nx=cx+dx,ny=cy+dy;
                    if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                    int nk=CellKey(nx,ny);
                    if(occupied.Contains(nk) && visited.Add(nk))queue.Enqueue(nk);
                }
            }
            clusters.Add(new[]{minX,maxX,minY,maxY});
        }
        return clusters;
    }

    public static bool HasStockpilePerimeterAccess(int cx,int cy,Func<int,int,E.LogicDebugInfo> read) {
        int edge=StockpileRadius+1;
        for(int off=-StockpileRadius;off<=StockpileRadius;off++) {
            int[][] rim={ new[]{cx+off,cy-edge}, new[]{cx+off,cy+edge}, new[]{cx-edge,cy+off}, new[]{cx+edge,cy+off} };
            for(int i=0;i<rim.Length;i++) {
                int px=rim[i][0],py=rim[i][1];
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                var t=read(px,py);
                if(t.structure_layer==0 && t.path_connection_layer>0 && !TeamEnclosure.Wall(t) &&
                    t.height_layer==t.default_height_layer && (t.logic_layer&(0x0001|0x0080|0x4000|0x100000|0x40000000))==0)
                    return true;
            }
        }
        return false;
    }

    public static bool NeedsStockpileExpansionReservation(IList<Building> stockpiles,Func<int,int,E.LogicDebugInfo> read) {
        if(stockpiles==null)return false;
        int count=0;
        for(int i=0;i<stockpiles.Count;i++) if(stockpiles[i]!=null && stockpiles[i].Type==StockpileType) count++;
        if(count==0 || count>=8)return false;
        int height;
        var occupied=CollectStockpileTiles(stockpiles,read,out height);
        return occupied.Count>0 && occupied.Count<28;
    }

    public static List<StockpilePad> StockpileExpansionCandidates(IList<Building> stockpiles,
        Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,Func<int,int,bool> regionAllowed=null) {
        var result=new List<StockpilePad>();
        if(stockpiles==null || stockpiles.Count==0)return result;
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> tile=(x,y)=>{
            int k=CellKey(x,y);E.LogicDebugInfo v;
            if(!cache.TryGetValue(k,out v)) { v=read(x,y); cache.Add(k,v); }
            return v;
        };
        int stockHeight;
        var occupied=CollectStockpileTiles(stockpiles,tile,out stockHeight);
        if(occupied.Count==0)return result;
        var boxes=StockpileClusters(occupied);
        foreach(var b in stockpiles) {
            if(b==null || b.Type!=StockpileType)continue;
            int minX=b.X,maxX=b.X+1,minY=b.Y,maxY=b.Y+1;
            for(int px=b.X;px<=b.X+4;px++)for(int py=b.Y;py<=b.Y+4;py++) {
                if(GameWorld.ContainsCoordinate(px,py) && occupied.Contains(CellKey(px,py)) && tile(px,py).structure_layer==b.Id) {
                    if(px<minX)minX=px;if(px>maxX)maxX=px;if(py<minY)minY=py;if(py>maxY)maxY=py;
                }
            }
            boxes.Add(new[]{minX,maxX,minY,maxY});
        }

        int[] shifts={0,1,-1,2,-2,3,-3};
        var seen=new HashSet<int>();
        Action<int,int,int,int> consider=(cx,cy,face,offset)=>{
            if(!GameWorld.ContainsCoordinate(cx,cy) || !seen.Add(CellKey(cx,cy)))return;
            if(regionAllowed!=null && !regionAllowed(cx,cy))return;
            int minH=int.MaxValue,maxH=int.MinValue;
            bool exactFlat=true;
            for(int dx=-StockpileRadius;dx<=StockpileRadius;dx++) {
                for(int dy=-StockpileRadius;dy<=StockpileRadius;dy++) {
                    int px=cx+dx,py=cy+dy;
                    if(!GameWorld.ContainsCoordinate(px,py) || reserved!=null && reserved(px,py))return;
                    var t=tile(px,py);
                    if(t.structure_layer!=0 || t.path_connection_layer<=0 || TeamEnclosure.Wall(t) ||
                        t.occupancy_layer!=0 || t.town_iron>0 || t.town_stone_value>0 ||
                        t.height_layer!=t.default_height_layer ||
                        (t.logic_layer&RelaxedUnbuildableStockpileLogic)!=0 ||
                        ((t.logic_layer&0x1000)!=0 && t.organism_layer>0))return;
                    int h=t.default_height_layer;
                    if(h<minH)minH=h;
                    if(h>maxH)maxH=h;
                    if(h!=stockHeight || (t.logic_layer&StockpileSlopeFlag)!=0)exactFlat=false;
                }
            }
            int padSpread=maxH-minH;
            int diffStock=Math.Max(Math.Abs(maxH-stockHeight),Math.Abs(minH-stockHeight));
            int heightTier,heightDelta;
            if(exactFlat) {
                heightTier=0;
                heightDelta=0;
            } else if(padSpread<=StockpileRelaxedMaxPadSpread && diffStock<=StockpileRelaxedMaxHeightDelta) {
                heightTier=1;
                heightDelta=diffStock+padSpread;
            } else {
                return;
            }
            int contact=0;
            int edge=StockpileRadius+1;
            for(int k=-StockpileRadius;k<=StockpileRadius;k++) {
                if(GameWorld.ContainsCoordinate(cx-edge,cy+k) && occupied.Contains(CellKey(cx-edge,cy+k))) contact++;
                if(GameWorld.ContainsCoordinate(cx+edge,cy+k) && occupied.Contains(CellKey(cx+edge,cy+k))) contact++;
                if(GameWorld.ContainsCoordinate(cx+k,cy-edge) && occupied.Contains(CellKey(cx+k,cy-edge))) contact++;
                if(GameWorld.ContainsCoordinate(cx+k,cy+edge) && occupied.Contains(CellKey(cx+k,cy+edge))) contact++;
            }
            if(contact<1 || !HasStockpilePerimeterAccess(cx,cy,tile))return;
            result.Add(new StockpilePad{X=cx,Y=cy,Contact=contact,Face=face,Offset=offset,HeightDelta=heightDelta,HeightTier=heightTier});
        };
        foreach(var box in boxes) {
            int minX=box[0],maxX=box[1],minY=box[2],maxY=box[3];
            int midX=(minX+maxX)/2,midY=(minY+maxY)/2;
            for(int face=0;face<4;face++) {
                foreach(int off in shifts) {
                    int cx=face==0 ? maxX+3 : face==3 ? minX-3 : midX+off;
                    int cy=face==1 ? maxY+3 : face==2 ? minY-3 : midY+off;
                    consider(cx,cy,face,Math.Abs(off));
                }
            }
        }
        // Broaden search across every tile touching any existing Stockpile footprint tile
        // so irregular clusters, L-shapes, and off-center corridors always expose valid adjacent sides.
        int[] edgeOffsets={0,1,-1,2,-2};
        foreach(int cell in occupied) {
            int ox=cell/GameWorld.NativeWidth,oy=cell%GameWorld.NativeWidth;
            for(int face=0;face<4;face++) {
                int adjX=face==0 ? ox+1 : face==3 ? ox-1 : ox;
                int adjY=face==1 ? oy+1 : face==2 ? oy-1 : oy;
                if(!GameWorld.ContainsCoordinate(adjX,adjY) || occupied.Contains(CellKey(adjX,adjY)))continue;
                foreach(int off in edgeOffsets) {
                    int cx=face==0 ? ox+3 : face==3 ? ox-3 : ox+off;
                    int cy=face==1 ? oy+3 : face==2 ? oy-3 : oy+off;
                    consider(cx,cy,face,4+Math.Abs(off));
                }
            }
        }
        result.Sort((a,b)=>{
            int cmp=a.HeightTier.CompareTo(b.HeightTier);
            if(cmp!=0)return cmp;
            int aFlush=a.Contact>=2 ? 0 : 1,bFlush=b.Contact>=2 ? 0 : 1;
            cmp=aFlush.CompareTo(bFlush);
            if(cmp!=0)return cmp;
            cmp=b.Contact.CompareTo(a.Contact);
            if(cmp!=0)return cmp;
            cmp=a.HeightDelta.CompareTo(b.HeightDelta);
            if(cmp!=0)return cmp;
            cmp=a.Offset.CompareTo(b.Offset);
            if(cmp!=0)return cmp;
            cmp=a.Face.CompareTo(b.Face);
            if(cmp!=0)return cmp;
            cmp=a.X.CompareTo(b.X);
            return cmp!=0 ? cmp : a.Y.CompareTo(b.Y);
        });
        return result;
    }

    public static List<StockpilePad> ReservedStockpileExpansionPads(IList<Building> stockpiles,
        Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,Func<int,int,bool> regionAllowed=null) {
        var pads=new List<StockpilePad>();
        if(!NeedsStockpileExpansionReservation(stockpiles,read))return pads;
        var candidates=StockpileExpansionCandidates(stockpiles,read,reserved,regionAllowed);
        if(candidates.Count>0)pads.Add(candidates[0]);
        return pads;
    }

    public static HashSet<int> ReservedStockpileExpansionTiles(IList<Building> stockpiles,
        Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,Func<int,int,bool> regionAllowed=null) {
        var tiles=new HashSet<int>();
        var pads=ReservedStockpileExpansionPads(stockpiles,read,reserved,regionAllowed);
        foreach(var pad in pads) {
            for(int dx=-StockpileReserveRadius;dx<=StockpileReserveRadius;dx++)
                for(int dy=-StockpileReserveRadius;dy<=StockpileReserveRadius;dy++) {
                    int px=pad.X+dx,py=pad.Y+dy;
                    if(GameWorld.ContainsCoordinate(px,py))tiles.Add(CellKey(px,py));
                }
        }
        return tiles;
    }
}}
