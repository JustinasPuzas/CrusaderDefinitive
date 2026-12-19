using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    // Remember the defenses seen before an attack. A native CPU can rebuild a
    // gate or tower on another tile; a hole in a standing curtain still needs closing.
    private sealed class AllyDefenses
    {
        internal const int Radius=46;
        internal bool Helping;
        internal int LastThreat, Gates, Towers, KeepHealth, AidTurn;
        internal readonly HashSet<int> WallTiles=new HashSet<int>();
        private bool surveyed;

        internal void Survey(int tick,Building keep,List<Building> buildings,bool attacked,bool enemyNearby,
            Func<int,int,E.LogicDebugInfo> read,HashSet<int> owners)
        {
            var forts=buildings.Where(b=>owners.Contains(b.Owner) &&
                Math.Max(Math.Abs(b.X-keep.X),Math.Abs(b.Y-keep.Y))<=Radius &&
                (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))).ToList();
            int gates=forts.Count(b=>TeamEnclosure.Gate(b.Type)), towers=forts.Count-gates;
            var fortIds=new HashSet<int>(forts.Select(b=>b.Id));
            bool missing=gates<Gates || towers<Towers;
            if(!missing && (Helping || enemyNearby)) {
                foreach(int cell in WallTiles) {
                    var tile=read(cell/GameWorld.NativeWidth,cell%GameWorld.NativeWidth);
                    if(fortIds.Contains(tile.structure_layer) ||
                        TeamEnclosure.Wall(tile) && owners.Contains(tile.wall_owner_layer+1)) continue;
                    missing=true;
                    break;
                }
            }
            if(enemyNearby && (missing || keep.Health<KeepHealth)) attacked=true;
            if(!surveyed && attacked) {
                Remember(keep,gates,towers,read,owners);
            }
            if(attacked || Helping && enemyNearby) LastThreat=tick;
            if(!Helping && attacked) { Helping=true; AidTurn=0; }
            if(Helping) {
                if(attacked || tick-LastThreat<1200 || missing) return;
                Helping=false;
            }
            Remember(keep,gates,towers,read,owners);
        }

        private void Remember(Building keep,int gates,int towers,Func<int,int,E.LogicDebugInfo> read,HashSet<int> owners)
        {
            surveyed=true;
            Gates=gates; Towers=towers; KeepHealth=keep.Health;
            WallTiles.Clear();
            for(int x=Math.Max(0,keep.X-Radius);x<=Math.Min(GameWorld.NativeWidth-1,keep.X+Radius);x++)
                for(int y=Math.Max(0,keep.Y-Radius);y<=Math.Min(GameWorld.NativeWidth-1,keep.Y+Radius);y++) {
                    var tile=read(x,y);
                    if(TeamEnclosure.Wall(tile) && owners.Contains(tile.wall_owner_layer+1))
                        WallTiles.Add(x*GameWorld.NativeWidth+y);
                }
        }
    }

    private readonly Dictionary<int,AllyDefenses> allyDefenses=new Dictionary<int,AllyDefenses>();
    private int nextSurvey, reliefSeat;

    private bool NeedsRelief(int owner)
    {
        AllyDefenses defense;
        return allyDefenses.TryGetValue(owner,out defense) && defense.Helping;
    }

    private static bool AttackOnKeep(List<Soldier> attackers)
    {
        return attackers.Count>=6 || attackers.Count>=3 && attackers.Any(u=>Siege(u.Type));
    }

    private void SurveyAllies(int tick,List<Building> buildings,List<Soldier> foes,E.PlayStateReturnData* hud)
    {
        if(alliedLords.Count==0 || tick<nextSurvey) return;
        nextSurvey=tick+600;
        var keeps=AlliedKeeps(buildings,hud);
        foreach(int lost in allyDefenses.Keys.Where(id=>!keeps.Any(k=>k.Owner==id)).ToList())
            allyDefenses.Remove(lost);
        foreach(var keep in keeps) {
            AllyDefenses defense;
            if(!allyDefenses.TryGetValue(keep.Owner,out defense))
                allyDefenses.Add(keep.Owner,defense=new AllyDefenses());
            var owners=new HashSet<int>{keep.Owner};
            if(shared!=null && shared.Keeps.Any(k=>k.Owner==keep.Owner)) owners.UnionWith(shared.Keeps.Select(k=>k.Owner));
            var nearby=foes.Where(u=>u.Distance(keep.X,keep.Y)<=50 && (FieldFighter(u)||Siege(u.Type))).ToList();
            bool attacked=!peaceActive && (hud->skirmish_needs_help[keep.Owner-1]!=0 || AttackOnKeep(nearby));
            bool previous=defense.Helping;
            defense.Survey(tick,keep,buildings,attacked,!peaceActive && nearby.Count>0,Terrain,owners);
            if(previous!=defense.Helping)
                Log(tick,defense.Helping ? "Providing relief to allied seat "+keep.Owner :
                    "Allied seat "+keep.Owner+" has restored its defenses; ending relief.");
        }
    }

    private bool GuardKeep(int tick,Building keep,List<Soldier> troops,string order,bool recall=false)
    {
        // The keep's origin is inside its footprint. Rally outside on walkable ground.
        for(int radius=6;radius<=18;radius+=3)
            foreach(int dx in new[]{0,-radius,radius}) foreach(int dy in new[]{0,-radius,radius}) {
                if(dx==0 && dy==0) continue;
                int x=keep.X+dx,y=keep.Y+dy;
                var tile=SiegeTerrainRead()(x,y);
                if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile)) continue;
                // A recalled soldier can still be at home with an outstanding order to leave.
                var moving=recall ? troops : troops.Where(u=>u.Distance(x,y)>9).ToList();
                if(moving.Count==0) return false;
                Order(tick,order,moving,x,y,new int[0]);
                return true;
            }
        return false;
    }
}
