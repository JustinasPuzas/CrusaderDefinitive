using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private readonly Dictionary<int,int> nextWidthTrial=new Dictionary<int,int>();
    private readonly HashSet<int> observedWallCourses=new HashSet<int>();
    private int nextWidthSurvey;
    private Site pendingWallCourse;
    private int pendingWallDepth;
    private bool pendingTowerScreen;

    private int[] TowerFootprint(Building tower)
    {
        int minX=tower.X+12,minY=tower.Y+12,maxX=tower.X-2,maxY=tower.Y-2;
        for(int x=tower.X-2;x<=tower.X+12;x++)for(int y=tower.Y-2;y<=tower.Y+12;y++)
            if(castleTerrain(x,y).structure_layer==tower.Id) {
                minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
            }
        return maxX<minX || maxY<minY ? null : new[]{minX,minY,maxX,maxY};
    }

    private bool FriendlyCourse(int x,int y)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        var tile=castleTerrain(x,y);
        return StandingWall(tile) && (tile.wall_owner_layer+1==seat || alliedLords.Contains(tile.wall_owner_layer+1));
    }

    // A real curtain continues beyond the tower. Two-tile protective returns
    // cannot masquerade as that curtain when the next survey runs.
    private List<int[]> TowerCurtains(int[] bounds)
    {
        var result=new List<int[]>();
        var surveyed=new HashSet<int>(MoatMasonry().Where(p=>p.Mapper==WallMapper && !p.TowerAccess &&
            p.X>=bounds[0]-4 && p.X<=bounds[2]+4 && p.Y>=bounds[1]-4 && p.Y<=bounds[3]+4 &&
            FriendlyCourse(p.X,p.Y)).Select(p=>p.X*800+p.Y));
        for(int axis=0;axis<2;axis++) {
            int min=bounds[axis],max=bounds[axis+2],low=bounds[1-axis],high=bounds[3-axis];
            for(int line=min;line<=max;line++) {
                bool joined=false;
                foreach(int end in new[]{-1,1}) {
                    bool run=true;
                    for(int step=1;step<=4;step++) {
                        int along=(end<0?low:high)+end*step;
                        int x=axis==0?line:along,y=axis==0?along:line;
                        if(!FriendlyCourse(x,y) || surveyed.Count>0 && !surveyed.Contains(x*800+y)) {run=false;break;}
                    }
                    if(run)joined=true;
                }
                if(!joined)continue;
                int center=(min+max)/2,inside=home==null ? center : axis==0?home.X+3:home.Y+3;
                int outward=Math.Sign(center-inside);
                if(outward!=0)result.Add(new[]{axis,line,outward});
            }
        }
        return result;
    }

    private IEnumerable<int[]> TowerScreenCells(Building tower,int depth)
    {
        int[] bounds=TowerFootprint(tower);
        if(bounds==null || depth<1 || depth>2)yield break;
        var curtains=TowerCurtains(bounds);
        int centerX=(bounds[0]+bounds[2])/2,centerY=(bounds[1]+bounds[3])/2;
        int inwardX=0,inwardY=0;
        if(curtains.Count==0) {
            // A detached firing post leaves its physical stair side open. A
            // planned staircase alone is not evidence of a usable rear door.
            var stair=MoatMasonry().Where(p=>p.Mapper==StairMapper &&
                SupportDistance(p.X,p.Y,centerX,centerY)<=12 && TeamEnclosure.Stair(castleTerrain(p.X,p.Y)))
                .OrderBy(p=>SupportDistance(p.X,p.Y,centerX,centerY)).FirstOrDefault();
            int dx=stair==null ? (home==null?centerX:home.X+3)-centerX : stair.EndX-centerX;
            int dy=stair==null ? (home==null?centerY:home.Y+3)-centerY : stair.EndY-centerY;
            if(dx==0 && dy==0 && enemy!=null) {dx=centerX-enemy.X;dy=centerY-enemy.Y;}
            inwardX=Math.Abs(dx)>=Math.Abs(dy)?Math.Sign(dx):0;
            inwardY=inwardX==0?Math.Sign(dy):0;
            if(inwardX==0 && inwardY==0)yield break;
        }
        var emitted=new HashSet<int>();
        foreach(var face in new[]{new[]{-1,0},new[]{1,0},new[]{0,-1},new[]{0,1}}) {
            if(curtains.Count==0 && face[0]==inwardX && face[1]==inwardY)continue;
            bool vertical=face[0]!=0;
            int edge=vertical ? (face[0]<0?bounds[0]-depth:bounds[2]+depth) : (face[1]<0?bounds[1]-depth:bounds[3]+depth);
            int low=vertical?bounds[1]:bounds[0],high=vertical?bounds[3]:bounds[2];
            for(int along=low-depth;along<=high+depth;along++) {
                int x=vertical?edge:along,y=vertical?along:edge;
                if(curtains.Count>0) {
                    if(!curtains.Any(p=>((p[0]==0?x:y)-p[1])*p[2]>0))continue;
                } else if(inwardX<0 && x<bounds[0] || inwardX>0 && x>bounds[2] ||
                    inwardY<0 && y<bounds[1] || inwardY>0 && y>bounds[3])continue;
                if(GameWorld.ContainsCoordinate(x,y) && !TeamEnclosure.NaturalBarrier(castleTerrain(x,y)) && emitted.Add(x*800+y))
                    yield return new[]{x,y};
            }
        }
    }

    private bool TowerScreenClear(int x,int y,Building tower,List<Building> sites)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || FrontierMoatGroundReserved(x,y) || FrontierResourceReserved(x,y) ||
            reservedOuter!=null && reservedOuter.Reserved(x,y) || previousPerimeters.Any(p=>p.Reserved(x,y)) ||
            (shared!=null && shared.IsFlushMoatBelt(x,y)) || previousPerimeters.Any(p=>p.IsFlushMoatBelt(x,y)))return false;
        var tile=castleTerrain(x,y);
        if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || StandingWall(tile) ||
            (tile.logic_layer&(MoatFlag|PlannedMoatFlag|0x100000|0x200000|0x80|1))!=0 ||
            tile.town_oasis>0 || tile.town_iron>0 || tile.town_stone_value>0)return false;
        foreach(var post in MoatMasonry()) {
            if(IsStoneGateMapper(post.Mapper) && NearGateRoad(x,y,post.X,post.Y,post.Mapper==GateEastWestMapper))return false;
            if(post.Mapper==StairMapper && MoatLane(x,y,post.X,post.Y,post.EndX,post.EndY,2))return false;
        }
        foreach(var site in sites.Where(b=>b.Owner==seat || alliedLords.Contains(b.Owner))) {
            if(site.Id==tower.Id)continue;
            if(TeamEnclosure.Gate(site.Type) && SupportDistance(x,y,site.X+2,site.Y+2)<=10)return false;
            if(!TeamEnclosure.Tower(site.Type) && !TeamEnclosure.Gate(site.Type) &&
                (SupportDistance(x,y,site.X+2,site.Y+2)<=5 || MoatLane(x,y,home.X+3,home.Y+3,site.X+2,site.Y+2,2)))return false;
        }
        return WallCoursePassage(x,y);
    }

    private bool ShieldFrontierTower(int tick,E.PlayStateReturnData* hud,List<Building> sites)
    {
        // Reserve enough for access and repairs; complete protective courses in
        // small paid purchases instead of waiting for a large stone surplus.
        if(hud->resources[GoodStone]<18 || hud->total_food<25 || hud->gold<350 || frontierThreat>=5)return false;
        var access=(curtain ?? Enumerable.Empty<Site>()).Concat(frontierEarlyPost ?? Enumerable.Empty<Site>())
            .Concat(firstCurtain ?? Enumerable.Empty<Site>()).Concat(resourceCurtain ?? Enumerable.Empty<Site>());
        if(access.Any(p=>(p.TowerAccess || p.Mapper==StairMapper) && p.Tries<3 &&
            (p.Mapper==StairMapper ? !TeamEnclosure.Stair(castleTerrain(p.X,p.Y)) : !FriendlyCourse(p.X,p.Y)) &&
            sites.Any(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) && SupportDistance(p.X,p.Y,b.X,b.Y)<=10)))return false;
        var towers=sites.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) && CastleHasStairs(b) &&
            !MoatMasonry().Any(p=>p.KeepPost && CastleTowerMapper(p.Mapper) && SupportDistance(p.X,p.Y,b.X,b.Y)<=4))
            .OrderBy(b=>SupportDistance(b.X,b.Y,enemy.X,enemy.Y)).ThenBy(b=>b.Id);
        foreach(var tower in towers) {
            int[] bounds=TowerFootprint(tower);
            if(bounds==null)continue;
            if(TowerCurtains(bounds).Count==0 &&
                SupportDistance(tower.X,tower.Y,enemy.X,enemy.Y)+6>=SupportDistance(home.X,home.Y,enemy.X,enemy.Y))continue;
            for(int depth=1;depth<=2;depth++)foreach(var cell in TowerScreenCells(tower,depth)) {
                int x=cell[0],y=cell[1],key=x*800+y,until;
                if(nextWidthTrial.TryGetValue(key,out until) && tick<until || !TowerScreenClear(x,y,tower,sites))continue;
                int innerX=Math.Max(bounds[0]-depth+1,Math.Min(bounds[2]+depth-1,x));
                int innerY=Math.Max(bounds[1]-depth+1,Math.Min(bounds[3]+depth-1,y));
                // The outer course follows actual paid masonry, including the
                // corners. A rejected first course remains eligible for retry.
                if(depth==2 && !FriendlyCourse(innerX,innerY))continue;
                pendingWallCourse=new Site{Mapper=WallMapper,X=x,Y=y};pendingWallDepth=depth;pendingTowerScreen=true;
                drawing=pendingWallCourse;drawPhase=0;MouseX=x;MouseY=y;
                LogEstateOrder(tick,hud,"wall widening",drawing.Mapper,x,y,"inner support course");
                playerOrders.BeginMapTool((Enums.eMappers)drawing.Mapper);nextWidthTrial[key]=tick+1200;
                nextWidthSurvey=tick+60;
                return true;
            }
        }
        return false;
    }

    private static bool OwnWall(E.LogicDebugInfo tile,int owner)
    {return TeamEnclosure.Wall(tile) && tile.wall_owner_layer+1==owner;}

    private static bool NearGateRoad(int x,int y,int gx,int gy,bool eastWest)
    {
        int along=eastWest ? Math.Abs(x-gx) : Math.Abs(y-gy);
        int across=eastWest ? Math.Abs(y-gy) : Math.Abs(x-gx);
        return across<=5 && along<=14;
    }

    // A new wall tile cannot sever the only walkable route past a mine,
    // riverbank, cliff or gate. Check that its walkable neighbors stay connected.
    private bool WallCoursePassage(int x,int y)
    {
        var walk=new HashSet<int>();
        for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++) {
            if(dx==0 && dy==0 || !GameWorld.ContainsCoordinate(x+dx,y+dy))continue;
            var tile=castleTerrain(x+dx,y+dy);
            if(tile.path_connection_layer>0 && tile.structure_layer==0 && !StandingWall(tile) &&
                (tile.logic_layer&(PlannedMoatFlag|MoatFlag))==0)walk.Add((dx+3)*7+dy+3);
        }
        var adjacent=new[]{17,31,23,25}.Where(walk.Contains).ToArray();
        if(adjacent.Length<2)return true;
        var visited=new HashSet<int>{adjacent[0]};
        var queue=new Queue<int>();queue.Enqueue(adjacent[0]);
        while(queue.Count>0) {
            int current=queue.Dequeue();
            foreach(int step in new[]{-7,7,-1,1}) {
                int next=current+step;
                if(next<0 || next>=49 || Math.Abs(next%7-current%7)>1 || !walk.Contains(next) || !visited.Add(next))continue;
                queue.Enqueue(next);
            }
        }
        return adjacent.All(visited.Contains);
    }

    private bool WallCourseClear(int x,int y,List<Building> sites)
    {
        if(!GameWorld.ContainsCoordinate(x,y) || FrontierMoatGroundReserved(x,y) ||
            FrontierResourceReserved(x,y) || reservedOuter!=null && reservedOuter.Reserved(x,y))return false;
        if(InnerLayer!=null && InnerLayer.Ring1Info!=null &&
            (InnerLayer.Ring1Info.CorePadTiles.Contains(x*GameWorld.NativeWidth+y) ||
             InnerLayer.Ring1Info.Stockpile2Tiles.Contains(x*GameWorld.NativeWidth+y)))return false;
        var tile=castleTerrain(x,y);
        if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || StandingWall(tile) ||
            (tile.logic_layer&(MoatFlag|PlannedMoatFlag|0x100000|0x200000|0x80|1))!=0 ||
            tile.town_oasis>0 || tile.town_iron>0 || tile.town_stone_value>0)return false;
        // A second course goes outside the existing solid run. Preserve gate
        // approaches and stair landings, including work assigned to a teammate.
        IEnumerable<Site> plan=(shared==null ? (IEnumerable<Site>)curtain : shared.Sites.Select(LocalSite)).Concat(previousPerimeters.SelectMany(p=>p.Sites).Select(LocalSite));
        foreach(var post in plan.Concat(frontierEarlyPost ?? Enumerable.Empty<Site>())) {
            if(IsStoneGateMapper(post.Mapper) && NearGateRoad(x,y,post.X,post.Y,post.Mapper==GateEastWestMapper))return false;
            if(post.Mapper==StairMapper && x>=Math.Min(post.X,post.EndX)-2 && x<=Math.Max(post.X,post.EndX)+2 &&
                y>=Math.Min(post.Y,post.EndY)-2 && y<=Math.Max(post.Y,post.EndY)+2)return false;
            if(CastleTowerMapper(post.Mapper) && SupportDistance(x,y,post.X,post.Y)<=4)return false;
        }
        return !sites.Any(b=>TeamEnclosure.Gate(b.Type) && SupportDistance(x,y,b.X+2,b.Y+2)<=9 ||
            !TeamEnclosure.Gate(b.Type) && SupportDistance(x,y,b.X+2,b.Y+2)<=5) && WallCoursePassage(x,y);
    }

    private bool WidenFrontierWall(int tick,E.PlayStateReturnData* hud,List<Building> sites)
    {
        if(frontierName==null || curtain==null || drawing!=null || tick<nextWidthSurvey || IsPeaceEcoBoom(hud))return false;
        nextWidthSurvey=tick+240;
        if(pendingWallCourse!=null) {
            var tile=castleTerrain(pendingWallCourse.X,pendingWallCourse.Y);
            if(OwnWall(tile,seat) && observedWallCourses.Add(pendingWallCourse.X*800+pendingWallCourse.Y))
                Log(tick,(pendingTowerScreen?"Tower protective wall course ":"Wall widened to ")+pendingWallDepth+
                    (pendingTowerScreen?" at ":" tiles at ")+pendingWallCourse.X+","+pendingWallCourse.Y+".");
            pendingWallCourse=null;
            pendingTowerScreen=false;
        }
        if(curtain.Any(s=>s.Mapper==WallMapper && !s.TowerAccess && !OwnWall(castleTerrain(s.X,s.Y),seat) && castleTerrain(s.X,s.Y).structure_layer==0))return false;
        if(ShieldFrontierTower(tick,hud,sites))return true;
        int stone=hud->resources[GoodStone];
        if(stone<35 || hud->total_food<35 || hud->gold<650 || frontierThreat>=5 ||
            !sites.Any(b=>b.Owner==seat && TeamEnclosure.Gate(b.Type)) ||
            !sites.Any(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) && CastleHasStairs(b)))return false;
        var line=previousPerimeters.SelectMany(p=>p.Sites).Select(LocalSite).Concat(curtain).Where(p=>p.Mapper==WallMapper && !p.TowerAccess).GroupBy(p=>p.X*800+p.Y).Select(g=>g.First()).ToList();
        foreach(var p in line)p.Confirmed=OwnWall(castleTerrain(p.X,p.Y),seat);
        if(line.Count==0 || line.Count(p=>p.Confirmed)*4<line.Count*3)return false;
        var keys=new HashSet<int>(line.Select(p=>p.X*800+p.Y));
        int centerX=shared==null ? home.X : (int)shared.Keeps.Average(k=>k.X);
        int centerY=shared==null ? home.Y : (int)shared.Keeps.Average(k=>k.Y);
        var exposed=line.Where(s=>s.Confirmed)
            .OrderBy(s=>SupportDistance(s.X,s.Y,enemy.X,enemy.Y)).ThenBy(s=>s.X).ThenBy(s=>s.Y).ToList();
        bool surplus=stone>=65 || stone>=48 && hud->gold>=1800 && Count(counts,Quarry)>=3 &&
            hud->total_food>=65 && (peaceActive || frontierThreat==0);
        // Inward wall thickening (2-3 courses): keep the outermost wall face fixed so
        // thickening walls NEVER separates the flush 0-gap moat from the outer masonry face.
        foreach(var site in exposed)for(int depth=2;depth<=(surplus?3:2);depth++) {
            int key=site.X*800+site.Y;
            bool vertical=keys.Contains(key-1) && keys.Contains(key+1);
            bool horizontal=keys.Contains(key-800) && keys.Contains(key+800);
            if(vertical==horizontal)continue;
            int dx=vertical ? -Math.Sign(site.X-centerX) : 0,dy=horizontal ? -Math.Sign(site.Y-centerY) : 0;
            if(dx==0 && dy==0)continue;
            int x=site.X+(depth-1)*dx,y=site.Y+(depth-1)*dy;
            if(!OwnWall(castleTerrain(x-dx,y-dy),seat) || !OwnWall(castleTerrain(site.X,site.Y),seat) ||
                !OwnWall(castleTerrain(site.X+dy,site.Y+dx),seat) || !OwnWall(castleTerrain(site.X-dy,site.Y-dx),seat))continue;
            int id=x*800+y,until;
            if(nextWidthTrial.TryGetValue(id,out until) && tick<until || !WallCourseClear(x,y,sites))continue;
            pendingWallDepth=depth;pendingWallCourse=new Site{X=x,Y=y,Mapper=WallMapper};
            drawing=pendingWallCourse;drawPhase=0;MouseX=x;MouseY=y;
            LogEstateOrder(tick,hud,"wall widening",drawing.Mapper,drawing.X,drawing.Y,"inward wall course");
            playerOrders.BeginMapTool((Enums.eMappers)drawing.Mapper);
            nextWidthTrial[id]=tick+7200;
            return true;
        }
        return false;
    }
}
