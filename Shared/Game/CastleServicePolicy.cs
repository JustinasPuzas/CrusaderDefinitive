using System;
using E=EngineInterface;
namespace Crusader.Game {
// Economic service priority is independent of speculative masonry completion.
public static class CastleServicePolicy {
    public static int StoneReserve(bool hasBarracks) {return hasBarracks?0:15;}
    public static bool OptionalDefenseFunded(bool barracks,bool armoury,int gold,int food) {return barracks && armoury && gold>=650 && food>=50;}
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
    // Build commands use cursors, not positive-corner origins. A centered envelope
    // protects six-tile service footprints and a walking aisle on every side.
    public static bool ClearCursor(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved,out string reason) {
        for(int dx=-4;dx<=4;dx++)for(int dy=-4;dy<=4;dy++) {
            int px=x+dx,py=y+dy;
            if(!GameWorld.ContainsCoordinate(px,py)) {reason="outside map";return false;}
            var t=read(px,py);
            if(t.structure_layer!=0) {reason="occupied at "+px+","+py+" by structure "+t.structure_layer;return false;}
            if(t.path_connection_layer<=0 || TeamEnclosure.Wall(t) || (t.logic_layer&(0x4000|0x40000000|0x1000))!=0 || t.town_iron>0 || t.town_stone_value>0 || reserved(px,py)) {reason="terrain, mineral, road or construction reservation at "+px+","+py;return false;}
        }
        reason="centered cursor envelope clear";return true;
    }
}}
