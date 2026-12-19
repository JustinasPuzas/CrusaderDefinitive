using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> gateTerrain=Terrain;
    private readonly HashSet<uint> gateCompany=new HashSet<uint>();
    private List<int[]> gateRoute;
    private int gateTargetId,gateOwner,gateStage,gateWaypoint,gateStarted,gateLastProgress,gateDistance,gateNextOrder,gateRetryAfter;
    private int gateInitialSize;

    private bool GateApproachReserved(Soldier soldier) {return gateCompany.Contains(soldier.Serial);}

    private int BatteryApproachRisk(int x,int y,List<Building> forts,List<Soldier> foes)
    {
        // The native range of a roof-mounted ballista exceeds an infantry bow.
        // Give occupied roofs and several overlapping towers independent costs.
        int risk=0;
        foreach(var fort in forts.Where(b=>TeamEnclosure.Tower(b.Type))) {
            int distance=SupportDistance(x,y,fort.X+3,fort.Y+3);
            if(distance<48)risk+=(48-distance)*2;
            if(distance<65 && foes.Any(u=>u.Type==MountedBallista && u.Distance(fort.X+3,fort.Y+3)<=5))risk+=(65-distance)*5;
        }
        foreach(var unit in foes) {
            int reach=unit.Type==MountedBallista ? 65 : Siege(unit.Type) ? 50 : Ranged(unit.Type) || unit.Type==BedouinSkirmisher ? 32 : 0;
            if(reach>0)risk+=Math.Max(0,reach-unit.Distance(x,y))*2;
        }
        return risk;
    }

    private bool RunGateApproach(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites)
    {
        if(frontierName==null || peaceActive || home==null || enemy==null)return false;
        var men=ours.Where(u=>gateCompany.Contains(u.Serial)).ToList();
        bool emergency=foes.Count(u=>FieldSoldier(u) && u.Distance(home.X,home.Y)<=40)>=7;
        var gate=sites.FirstOrDefault(b=>b.Id==gateTargetId && TeamEnclosure.Gate(b.Type));
        if(gateCompany.Count>0) {
            bool damaged=men.Count*3<gateInitialSize*2 || men.Count>0 &&
                men.Average(u=>u.MaxHealth==0 ? 1 : (double)u.Health/u.MaxHealth)<0.6;
            if((emergency || damaged || !assassinOpening || tick-gateStarted>42000 && tick-gateLastProgress>4200) && gateStage!=4) {
                gateStage=4;gateNextOrder=0;
                Log(tick,"Gate approach: recalling the detachment to preserve the home army.");
            }
            if(men.Count==0) {FinishGateApproach(tick);return false;}
            if(gateStage==4)return RecallGateCompany(tick,men);
            if(tick<gateNextOrder)return false;
            if(gateStage==1)return AdvanceGateRoute(tick,men,foes,sites);
            if(gate!=null && (gate.Owner==seat || frontierBuilders.Contains(gate.Owner))) {
                gateStage=3;
                if(enemyLord!=null) {
                    Order(tick,"Gate assault enemy lord",men,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                    gateNextOrder=tick+1600;
                    return true;
                }
            }
            if(gateStage==3) {
                if(enemyLord==null || enemyLord.Owner!=gateOwner) {FinishGateApproach(tick);return false;}
                Order(tick,"Gate assault enemy lord",men,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                gateNextOrder=tick+1600;return true;
            }
            if(gate==null) {gateStage=4;return RecallGateCompany(tick,men);}
            if(!GateBridgeWalkable(gate,sites)) {
                if(tick-gateLastProgress>4200) {gateStage=4;return RecallGateCompany(tick,men);}
                return false;
            }
            if(tick-gateLastProgress>6000) {gateStage=4;return RecallGateCompany(tick,men);}
            Order(tick,"Gate capture",men,gate.X+3,gate.Y+3,new int[0]);
            gateStage=2;gateNextOrder=tick+1300;
            return true;
        }
        if(!assassinOpening || emergency || tick<gateRetryAfter || ours.Count(FieldSoldier)<30)return false;
        int allowance=Math.Min(36,ours.Count(FieldSoldier)/3);
        var available=ours.Where(u=>u.Type==Assassin && !frontierHomeGuard.Contains(u.Serial) && !towerWatch.Contains(u.Serial) &&
                !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) &&
                !batteryScreen.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial) &&
                (u.MaxHealth==0 || (double)u.Health/u.MaxHealth>=0.75))
            .OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).Take(allowance).ToList();
        if(available.Count<12)return false;
        var forts=sites.Where(b=>b.Owner==enemy.Owner && (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))).ToList();
        var choices=forts.Where(b=>TeamEnclosure.Gate(b.Type))
            .Select(b=>new {gate=b,score=GateExposure(b,forts,foes)})
            .OrderBy(g=>g.score).ThenBy(g=>g.gate.Id);
        foreach(var choice in choices) {
            int outwardX,outwardY,outsideX,outsideY;
            GateOutside(choice.gate,out outwardX,out outwardY,out outsideX,out outsideY);
            var route=FindGateRoute(available[0].X,available[0].Y,outsideX,outsideY,forts,foes,sites);
            if(route==null)continue;
            gateTargetId=choice.gate.Id;gateOwner=choice.gate.Owner;gateStage=1;
            gateStarted=gateLastProgress=tick;gateInitialSize=available.Count;gateWaypoint=0;gateRoute=route;
            gateCompany.UnionWith(available.Select(u=>u.Serial));
            gateDistance=available.Sum(u=>u.Distance(route[0][0],route[0][1]));
            Order(tick,"Gate approach",available,route[0][0],route[0][1],new int[0]);
            gateNextOrder=tick+150;
            Log(tick,"Gate approach: "+available.Count+" assassins taking a surveyed route to enemy gate "+gateTargetId+".");
            return true;
        }
        gateRetryAfter=tick+2400;
        return false;
    }

    private int GateExposure(Building gate,List<Building> forts,List<Soldier> foes)
    {
        int dx,dy,x,y;GateOutside(gate,out dx,out dy,out x,out y);
        return BatteryApproachRisk(x,y,forts,foes)+SupportDistance(x,y,home.X,home.Y)/8;
    }

    private void GateOutside(Building gate,out int dx,out int dy,out int x,out int y)
    {
        dx=gate.X-enemy.X;dy=gate.Y-enemy.Y;
        if(Math.Abs(dx)>Math.Abs(dy)) {dx=Math.Sign(dx);dy=0;}
        else {dy=Math.Sign(dy);dx=0;}
        if(dx==0 && dy==0)dy=-1;
        x=gate.X+3+dx*14;y=gate.Y+3+dy*14;
    }

    private bool GateBridgeWalkable(Building gate,List<Building> sites)
    {
        int dx,dy,x,y;GateOutside(gate,out dx,out dy,out x,out y);
        var bridges=new HashSet<int>(sites.Where(b=>b.Type==Drawbridge && b.Owner==gate.Owner &&
            SupportDistance(b.X,b.Y,gate.X,gate.Y)<=18).Select(b=>b.Id));
        for(int step=4;step<=14;step++) {
            var tile=gateTerrain(gate.X+3+dx*step,gate.Y+3+dy*step);
            bool bridge=bridges.Contains(tile.structure_layer);
            if(tile.path_connection_layer<=0 || TeamEnclosure.Wall(tile) ||
                !bridge && ((tile.logic_layer&MoatFlag)!=0 || tile.structure_layer!=0 && tile.structure_layer!=gate.Id))return false;
        }
        return true;
    }

    private bool AdvanceGateRoute(int tick,List<Soldier> men,List<Soldier> foes,List<Building> sites)
    {
        var point=gateRoute[gateWaypoint];
        int distance=men.Sum(u=>u.Distance(point[0],point[1]));
        if(distance<gateDistance-3*men.Count) {gateDistance=distance;gateLastProgress=tick;}
        if(tick-gateLastProgress>4000) {gateStage=4;return RecallGateCompany(tick,men);}
        if(men.Count(u=>u.Distance(point[0],point[1])<=9)<Math.Max(6,men.Count*2/3))return false;
        gateLastProgress=tick;
        gateWaypoint++;
        if(gateWaypoint>=gateRoute.Count) {
            gateStage=2;
            Log(tick,"Gate approach: detachment reached the verified outer staging point.");
            return false;
        }
        point=gateRoute[gateWaypoint];
        double screen=CastleStrength(foes.Where(u=>FieldSoldier(u) && u.Distance(point[0],point[1])<=18));
        if(screen>CastleStrength(men)*0.8) {gateStage=4;return RecallGateCompany(tick,men);}
        gateDistance=men.Sum(u=>u.Distance(point[0],point[1]));
        Order(tick,"Gate approach",men,point[0],point[1],new int[0]);gateNextOrder=tick+150;return true;
    }

    private bool RecallGateCompany(int tick,List<Soldier> men)
    {
        if(men.All(u=>u.Distance(home.X+3,home.Y+3)<=14) || tick-gateStarted>24000) {FinishGateApproach(tick);return false;}
        if(tick<gateNextOrder)return false;
        Order(tick,"Gate retreat",men,home.X+3,home.Y+3,new int[0]);gateNextOrder=tick+1800;return true;
    }

    private void FinishGateApproach(int tick)
    {
        gateCompany.Clear();gateRoute=null;gateStage=0;gateRetryAfter=tick+5000;
    }

    private struct GateRouteSeed
    {
        public int X, Y, Cost;
        public List<int[]> Waypoints;
    }

    private sealed class GateRouteRiskEvaluator
    {
        private readonly int[] towerX, towerY;
        private readonly bool[] towerBallista;
        private readonly int[] foeX, foeY, foeReach;

        internal GateRouteRiskEvaluator(List<Building> forts, List<Soldier> foes)
        {
            var towers = forts == null ? new List<Building>() : forts.Where(b => TeamEnclosure.Tower(b.Type)).ToList();
            towerX = new int[towers.Count];
            towerY = new int[towers.Count];
            towerBallista = new bool[towers.Count];
            for (int i = 0; i < towers.Count; i++) {
                int tx = towers[i].X + 3, ty = towers[i].Y + 3;
                towerX[i] = tx; towerY[i] = ty;
                towerBallista[i] = foes != null && foes.Any(u => u.Type == MountedBallista && u.Distance(tx, ty) <= 5);
            }
            var shooters = new List<int[]>();
            if (foes != null) {
                for (int i = 0; i < foes.Count; i++) {
                    var unit = foes[i];
                    int reach = unit.Type == MountedBallista ? 65 : Siege(unit.Type) ? 50 : Ranged(unit.Type) || unit.Type == BedouinSkirmisher ? 32 : 0;
                    if (reach > 0) shooters.Add(new[] { unit.X, unit.Y, reach });
                }
            }
            foeX = new int[shooters.Count];
            foeY = new int[shooters.Count];
            foeReach = new int[shooters.Count];
            for (int i = 0; i < shooters.Count; i++) {
                foeX[i] = shooters[i][0]; foeY[i] = shooters[i][1]; foeReach[i] = shooters[i][2];
            }
        }

        internal int Evaluate(int x, int y)
        {
            int risk = 0;
            for (int i = 0; i < towerX.Length; i++) {
                int distance = SupportDistance(x, y, towerX[i], towerY[i]);
                if (distance < 48) risk += (48 - distance) * 2;
                if (distance < 65 && towerBallista[i]) risk += (65 - distance) * 5;
            }
            for (int i = 0; i < foeX.Length; i++) {
                int distance = SupportDistance(x, y, foeX[i], foeY[i]);
                if (distance < foeReach[i]) risk += (foeReach[i] - distance) * 2;
            }
            return risk;
        }
    }

    private sealed class GateRouteHeap
    {
        private int[] heapF = new int[256];
        private int[] heapId = new int[256];
        public int Count;

        public void Push(int f, int id)
        {
            if (Count == heapF.Length) {
                Array.Resize(ref heapF, heapF.Length * 2);
                Array.Resize(ref heapId, heapId.Length * 2);
            }
            int i = Count++;
            while (i > 0) {
                int p = (i - 1) >> 1;
                if (heapF[p] < f || (heapF[p] == f && heapId[p] <= id)) break;
                heapF[i] = heapF[p]; heapId[i] = heapId[p];
                i = p;
            }
            heapF[i] = f; heapId[i] = id;
        }

        public int Pop()
        {
            int result = heapId[0];
            int last = --Count;
            if (last > 0) {
                int f = heapF[last], id = heapId[last];
                int i = 0;
                while (true) {
                    int l = (i << 1) + 1;
                    if (l >= last) break;
                    int r = l + 1;
                    int smallest = (r < last && (heapF[r] < heapF[l] || (heapF[r] == heapF[l] && heapId[r] < heapId[l]))) ? r : l;
                    if (f < heapF[smallest] || (f == heapF[smallest] && id <= heapId[smallest])) break;
                    heapF[i] = heapF[smallest]; heapId[i] = heapId[smallest];
                    i = smallest;
                }
                heapF[i] = f; heapId[i] = id;
            }
            return result;
        }
    }

    private bool GateRouteFriendlyOwner(int owner)
    {
        return owner == seat ||
            frontierBuilders != null && frontierBuilders.Contains(owner) ||
            alliedLords != null && alliedLords.Contains(owner);
    }

    private bool GateRouteFriendlyOpenGate(int structureId, Dictionary<int, Building> byId)
    {
        Building site;
        return structureId != 0 && byId.TryGetValue(structureId, out site) &&
            GateRouteFriendlyOwner(site.Owner) && TeamEnclosure.Gate(site.Type) &&
            (closedWorkerGates == null || !closedWorkerGates.ContainsKey(site.Id));
    }

    private bool GateRouteTilePassable(int px, int py, Dictionary<int, Building> byId, Func<int, int, E.LogicDebugInfo> read)
    {
        if (!GameWorld.ContainsCoordinate(px, py)) return false;
        var tile = read(px, py);
        if (tile.path_connection_layer <= 0) return false;
        // Native open stone gatehouse tiles set height_layer > default_height_layer and wall_gfx_layer != 0,
        // so TeamEnclosure.Wall(tile) is true on them; exempt verified open friendly gates (matching SurveyGroundRoutes).
        if (GateRouteFriendlyOpenGate(tile.structure_layer, byId))
            return (tile.logic_layer & MoatFlag) == 0;
        Building site;
        if (tile.structure_layer != 0) {
            if (!byId.TryGetValue(tile.structure_layer, out site) || !GateRouteFriendlyOwner(site.Owner))
                return false;
            if (site.Type == Drawbridge) return true;
            if ((tile.logic_layer & MoatFlag) != 0 || TeamEnclosure.Wall(tile)) return false;
            return IsKeep(site.Type) || IsKeepDoor(site.Type) ||
                (site.Type == Campground && tile.height_layer == tile.default_height_layer);
        }
        return (tile.logic_layer & MoatFlag) == 0 && !TeamEnclosure.Wall(tile);
    }

    private static bool GateRouteStepLinked(int x, int y, int nx, int ny, E.LogicDebugInfo from, E.LogicDebugInfo to)
    {
        int dx = Math.Sign(nx - x), dy = Math.Sign(ny - y);
        if (dx == 0 && dy == 0) return true;
        int outward = dx > 0 ? 4 : dx < 0 ? 64 : dy > 0 ? 16 : 1;
        int inward = dx > 0 ? 64 : dx < 0 ? 4 : dy > 0 ? 1 : 16;
        if (from.path_linkage_layer != 0 && (from.path_linkage_layer & outward) == 0) return false;
        if (to.path_linkage_layer != 0 && (to.path_linkage_layer & inward) == 0) return false;
        if (from.path_linkage_layer != 0 && to.structure_layer != 0 && to.path_linkage_layer == 0) return false;
        if (to.path_linkage_layer != 0 && from.structure_layer != 0 && from.path_linkage_layer == 0) return false;
        return true;
    }

    private bool GateRouteOneStep(int x, int y, int nx, int ny, Dictionary<int, Building> byId, Func<int, int, E.LogicDebugInfo> read)
    {
        int dx = nx - x, dy = ny - y;
        if (dx == 0 && dy == 0) return GateRouteTilePassable(nx, ny, byId, read);
        if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1) return false;
        if (!GateRouteTilePassable(nx, ny, byId, read)) return false;
        var from = read(x, y);
        var to = read(nx, ny);
        if (dx == 0 || dy == 0)
            return GateRouteStepLinked(x, y, nx, ny, from, to);
        // Strict no-corner-cutting on diagonal steps.
        if (!GateRouteTilePassable(x + dx, y, byId, read) || !GateRouteTilePassable(x, y + dy, byId, read))
            return false;
        var sideA = read(x + dx, y);
        var sideB = read(x, y + dy);
        bool cornerA = GateRouteStepLinked(x, y, x + dx, y, from, sideA) && GateRouteStepLinked(x + dx, y, nx, ny, sideA, to);
        bool cornerB = GateRouteStepLinked(x, y, x, y + dy, from, sideB) && GateRouteStepLinked(x, y + dy, nx, ny, sideB, to);
        if (!cornerA && !cornerB) return false;
        int diagOut = dx > 0 ? (dy < 0 ? 2 : 8) : (dy < 0 ? 128 : 32);
        int diagIn = ((diagOut << 4) | (diagOut >> 4)) & 255;
        if (from.path_linkage_layer != 0 && (from.path_linkage_layer & diagOut) == 0) return false;
        if (to.path_linkage_layer != 0 && (to.path_linkage_layer & diagIn) == 0) return false;
        return true;
    }

    private bool GateRouteLineClear(int x, int y, int endX, int endY, Dictionary<int, Building> byId, Func<int, int, E.LogicDebugInfo> read)
    {
        int steps = Math.Max(Math.Abs(endX - x), Math.Abs(endY - y));
        if (steps == 0) return GateRouteTilePassable(endX, endY, byId, read);
        if (!GateRouteTilePassable(x, y, byId, read)) return false;
        int px = x, py = y;
        for (int step = 1; step <= steps; step++) {
            int nx = x + (endX - x) * step / steps;
            int ny = y + (endY - y) * step / steps;
            if (!GateRouteOneStep(px, py, nx, ny, byId, read)) return false;
            px = nx; py = ny;
        }
        return true;
    }

    private static List<int[]> SimplifyGateWaypoints(List<int[]> raw, int endX, int endY)
    {
        var turns = new List<int[]>();
        for (int i = 0; i < raw.Count; i++) {
            if (turns.Count > 0 && turns[turns.Count - 1][0] == raw[i][0] && turns[turns.Count - 1][1] == raw[i][1]) continue;
            if (i == 0 || i == raw.Count - 1) {
                turns.Add(raw[i]);
            } else {
                int dx1 = raw[i][0] - raw[i - 1][0], dy1 = raw[i][1] - raw[i - 1][1];
                int dx2 = raw[i + 1][0] - raw[i][0], dy2 = raw[i + 1][1] - raw[i][1];
                if (dx1 * dy2 != dy1 * dx2 || dx1 * dx2 + dy1 * dy2 <= 0) turns.Add(raw[i]);
            }
        }
        if (turns.Count == 0 || turns[turns.Count - 1][0] != endX || turns[turns.Count - 1][1] != endY)
            turns.Add(new[] { endX, endY });
        return turns;
    }

    private List<TeamEnclosure> CollectOwnEnclosures(int x, int y)
    {
        var list = new List<TeamEnclosure>();
        Action<TeamEnclosure> add = plan => {
            if (plan != null && plan.Sites != null && plan.Keeps != null && plan.Keeps.Count > 0 &&
                plan.ContainsInterior(x, y, 0) && !list.Contains(plan))
                list.Add(plan);
        };
        add(shared);
        if (previousPerimeters != null) foreach (var p in previousPerimeters) add(p);
        add(resourcePerimeter);
        return list;
    }

    private bool OwnPerimeterBlockedByClosedGates(int startX, int startY, List<Building> sites)
    {
        if (closedWorkerGates == null || closedWorkerGates.Count == 0) return false;
        var enclosures = CollectOwnEnclosures(startX, startY);
        if (enclosures.Count == 0) return false;
        var readRaw = gateTerrain ?? Terrain;
        var cache = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            if (!GameWorld.ContainsCoordinate(px, py)) return new E.LogicDebugInfo();
            int k = px * GameWorld.NativeWidth + py;
            E.LogicDebugInfo t;
            if (!cache.TryGetValue(k, out t)) cache[k] = t = readRaw(px, py);
            return t;
        };
        var byId = new Dictionary<int, Building>();
        if (sites != null) foreach (var b in sites) byId[b.Id] = b;
        List<int[]> directRoute;
        var seeds = CollectOwnGateExitSeeds(startX, startY, startX, startY, sites, byId, read, out directRoute);
        return seeds.Count <= 1;
    }

    private List<GateRouteSeed> CollectOwnGateExitSeeds(int startX, int startY, int endX, int endY,
        List<Building> sites, Dictionary<int, Building> byId, Func<int, int, E.LogicDebugInfo> read, out List<int[]> directRoute)
    {
        directRoute = null;
        var seeds = new List<GateRouteSeed>();
        int sx = startX, sy = startY;
        if (!GateRouteTilePassable(sx, sy, byId, read)) {
            bool found = false;
            for (int r = 1; r <= 4 && !found; r++)
                for (int dx = -r; dx <= r && !found; dx++)
                    for (int dy = -r; dy <= r && !found; dy++) {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                        if (GateRouteTilePassable(startX + dx, startY + dy, byId, read)) {
                            sx = startX + dx; sy = startY + dy; found = true;
                        }
                    }
            if (!found) return seeds;
        }
        seeds.Add(new GateRouteSeed { X = sx, Y = sy, Cost = 0, Waypoints = null });

        var enclosures = CollectOwnEnclosures(sx, sy);
        var openGates = sites == null ? new List<Building>() :
            sites.Where(b => GateRouteFriendlyOpenGate(b.Id, byId) && SupportDistance(sx, sy, b.X, b.Y) <= 85).ToList();
        if (enclosures.Count == 0 && openGates.Count == 0) return seeds;

        // Collect verified exterior exit tiles outside open own gates using ActingKeepRoutes (when available)
        // plus standing open friendly gates so even prebuilt or offset 5-tile gates exit cleanly.
        var candidateExits = new Dictionary<int, int[]>();
        Action<int, int> addExit = (ex, ey) => {
            if (!GameWorld.ContainsCoordinate(ex, ey)) return;
            if (!GateRouteTilePassable(ex, ey, byId, read)) return;
            if (read(ex, ey).structure_layer != 0) return;
            int k = ex * GameWorld.NativeWidth + ey;
            if (!candidateExits.ContainsKey(k)) candidateExits[k] = new[] { ex, ey };
        };

        var outerEnclosure = enclosures.FirstOrDefault();
        HashSet<int> keepRoutes = null;
        if (outerEnclosure != null && home != null && outerEnclosure.Keeps.Any(k => k.Id == home.Id))
            keepRoutes = ActingKeepRoutes(outerEnclosure, sites, read, 12);

        int[] exitSteps = { 7, 6, 8, 5, 4 };
        foreach (var plan in enclosures) {
            foreach (var g in plan.Sites.Where(p => IsStoneGateMapper(p.Mapper))) {
                var gate = openGates.FirstOrDefault(b => SupportDistance(b.X + 2, b.Y + 2, g.X, g.Y) <= 3 || SupportDistance(b.X, b.Y, g.X, g.Y) <= 3);
                if (gate == null) continue;
                int dx, dy;
                plan.GateDirection(g, out dx, out dy);
                if (dx == 0 && dy == 0) continue;
                foreach (int step in exitSteps) {
                    int ex = g.X + dx * step, ey = g.Y + dy * step;
                    if (!GameWorld.ContainsCoordinate(ex, ey)) continue;
                    if (!GateRouteTilePassable(ex, ey, byId, read) || read(ex, ey).structure_layer != 0) continue;
                    if (keepRoutes != null && plan == outerEnclosure && !keepRoutes.Contains(ex * GameWorld.NativeWidth + ey))
                        continue;
                    addExit(ex, ey);
                    break;
                }
            }
        }
        foreach (var gate in openGates) {
            int minGx = int.MaxValue, maxGx = int.MinValue, minGy = int.MaxValue, maxGy = int.MinValue;
            for (int px = gate.X; px <= gate.X + 6; px++)
                for (int py = gate.Y; py <= gate.Y + 6; py++)
                    if (GameWorld.ContainsCoordinate(px, py) && read(px, py).structure_layer == gate.Id) {
                        if (px < minGx) minGx = px; if (px > maxGx) maxGx = px;
                        if (py < minGy) minGy = py; if (py > maxGy) maxGy = py;
                    }
            int half = gate.Type == InnerGate ? 2 : 3;
            int cx = minGx <= maxGx ? (minGx + maxGx) / 2 : gate.X + half;
            int cy = minGy <= maxGy ? (minGy + maxGy) / 2 : gate.Y + half;
            foreach (var dir in new[] { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } }) {
                int dx = dir[0], dy = dir[1];
                foreach (int step in exitSteps) {
                    int ex = cx + dx * step, ey = cy + dy * step;
                    if (!GameWorld.ContainsCoordinate(ex, ey)) continue;
                    if (!GateRouteTilePassable(ex, ey, byId, read) || read(ex, ey).structure_layer != 0) continue;
                    if (enclosures.Any(p => p.ContainsInterior(ex, ey, 0))) continue;
                    if (GateRouteLineClear(cx, cy, ex, ey, byId, read)) {
                        addExit(ex, ey);
                        break;
                    }
                }
            }
        }
        if (candidateExits.Count == 0) return seeds;

        // Run a bounded 1-tile BFS from (sx, sy) through courtyard alleys and open gate doorways
        // to verify physical reachability of each exterior gate exit (handling misaligned 5-tile gates & Tier 1->2 rings).
        int minX = sx - 16, maxX = sx + 16, minY = sy - 16, maxY = sy + 16;
        foreach (var exit in candidateExits.Values) {
            minX = Math.Min(minX, exit[0] - 12); maxX = Math.Max(maxX, exit[0] + 12);
            minY = Math.Min(minY, exit[1] - 12); maxY = Math.Max(maxY, exit[1] + 12);
        }
        minX = Math.Max(0, minX); maxX = Math.Min(GameWorld.NativeWidth - 1, maxX);
        minY = Math.Max(0, minY); maxY = Math.Min(GameWorld.NativeWidth - 1, maxY);

        int width = GameWorld.NativeWidth;
        int startKey = sx * width + sy;
        int endKey = endX * width + endY;
        var dist = new Dictionary<int, int> { { startKey, 0 } };
        var prev = new Dictionary<int, int> { { startKey, -1 } };
        var queue = new Queue<int>();
        queue.Enqueue(startKey);
        int[] orthDx = { -1, 1, 0, 0 }, orthDy = { 0, 0, -1, 1 };
        int remaining = candidateExits.Count;
        bool reachedEnd = false;
        while (queue.Count > 0 && dist.Count < 14000) {
            int cur = queue.Dequeue();
            if (cur == endKey && (endX != startX || endY != startY)) { reachedEnd = true; break; }
            if (candidateExits.ContainsKey(cur)) remaining--;
            if (remaining <= 0 && (endX < minX || endX > maxX || endY < minY || endY > maxY)) break;
            int cx = cur / width, cy = cur % width;
            int nextD = dist[cur] + 1;
            for (int d = 0; d < 4; d++) {
                int nx = cx + orthDx[d], ny = cy + orthDy[d];
                if (nx < minX || nx > maxX || ny < minY || ny > maxY) continue;
                int nk = nx * width + ny;
                if (dist.ContainsKey(nk)) continue;
                if (!GateRouteOneStep(cx, cy, nx, ny, byId, read)) continue;
                dist[nk] = nextD; prev[nk] = cur;
                queue.Enqueue(nk);
            }
        }
        if (reachedEnd) {
            var localPath = new List<int[]>();
            for (int cursor = endKey; cursor != -1 && cursor != startKey; cursor = prev[cursor])
                localPath.Add(new[] { cursor / width, cursor % width });
            localPath.Reverse();
            directRoute = SimplifyGateWaypoints(localPath, endX, endY);
            return seeds;
        }
        foreach (var pair in candidateExits) {
            int steps;
            if (!dist.TryGetValue(pair.Key, out steps)) continue;
            var exit = pair.Value;
            seeds.Add(new GateRouteSeed {
                X = exit[0], Y = exit[1], Cost = steps,
                Waypoints = new List<int[]> { new[] { exit[0], exit[1] } }
            });
        }
        return seeds;
    }

    private List<int[]> SearchGateRouteGrid(int stride, bool allowDiagonal, int maxExpanded,
        List<GateRouteSeed> seeds, int endX, int endY, int margin,
        Dictionary<int, Building> byId, Func<int, int, E.LogicDebugInfo> read, GateRouteRiskEvaluator riskEval)
    {
        int gridW = (GameWorld.NativeWidth + stride - 1) / stride;
        int half = stride / 2;
        Func<int, int, int> key = (x, y) => (x / stride) * gridW + (y / stride);
        Func<int, int> cellX = id => (id / gridW) * stride + half;
        Func<int, int> cellY = id => (id % gridW) * stride + half;

        int left = Math.Min(seeds[0].X, endX), right = Math.Max(seeds[0].X, endX);
        int top = Math.Min(seeds[0].Y, endY), bottom = Math.Max(seeds[0].Y, endY);
        for (int i = 1; i < seeds.Count; i++) {
            left = Math.Min(left, seeds[i].X); right = Math.Max(right, seeds[i].X);
            top = Math.Min(top, seeds[i].Y); bottom = Math.Max(bottom, seeds[i].Y);
        }
        left = Math.Max(0, left - margin); right = Math.Min(GameWorld.NativeWidth - 1, right + margin);
        top = Math.Max(0, top - margin); bottom = Math.Min(GameWorld.NativeWidth - 1, bottom + margin);

        // Identify all grid cells adjacent to (endX, endY) with a clear tile-by-tile finish to (endX, endY).
        var goalCells = new HashSet<int>();
        int egx = endX / stride, egy = endY / stride;
        int goalSnapRadius = stride >= 8 ? 2 : 1;
        for (int dx = -goalSnapRadius; dx <= goalSnapRadius; dx++) {
            for (int dy = -goalSnapRadius; dy <= goalSnapRadius; dy++) {
                int gx = egx + dx, gy = egy + dy;
                if (gx < 0 || gy < 0 || gx >= gridW || gy >= gridW) continue;
                int cx = gx * stride + half, cy = gy * stride + half;
                if (cx < left || cx > right || cy < top || cy > bottom || !GameWorld.ContainsCoordinate(cx, cy)) continue;
                if (GateRouteLineClear(cx, cy, endX, endY, byId, read))
                    goalCells.Add(gx * gridW + gy);
            }
        }
        if (goalCells.Count == 0 && GateRouteTilePassable(endX, endY, byId, read)) {
            // Destination is tucked near an obstacle; run a tiny local 1-tile BFS from (endX, endY)
            // to find the nearest grid center reachable from (endX, endY).
            int w = GameWorld.NativeWidth;
            int eKey = endX * w + endY;
            var seen = new HashSet<int> { eKey };
            var q = new Queue<int>(); q.Enqueue(eKey);
            int[] odx = { -1, 1, 0, 0 }, ody = { 0, 0, -1, 1 };
            while (q.Count > 0 && seen.Count < 300) {
                int cur = q.Dequeue(), cx = cur / w, cy = cur % w;
                if ((cx - half) % stride == 0 && (cy - half) % stride == 0 && cx >= left && cx <= right && cy >= top && cy <= bottom) {
                    goalCells.Add(key(cx, cy));
                    if (goalCells.Count >= 4) break;
                }
                for (int d = 0; d < 4; d++) {
                    int nx = cx + odx[d], ny = cy + ody[d];
                    if (Math.Abs(nx - endX) > 10 || Math.Abs(ny - endY) > 10 || !GameWorld.ContainsCoordinate(nx, ny)) continue;
                    int nk = nx * w + ny;
                    if (seen.Contains(nk) || !GateRouteOneStep(nx, ny, cx, cy, byId, read)) continue;
                    seen.Add(nk); q.Enqueue(nk);
                }
            }
        }
        if (goalCells.Count == 0) return null;

        Func<int, int, int> heuristic10 = (px, py) => {
            int adx = Math.Abs(px - endX), ady = Math.Abs(py - endY);
            return allowDiagonal ? (Math.Max(adx, ady) * 10 + Math.Min(adx, ady) * 4) : (adx + ady) * 10;
        };

        var costs = new Dictionary<int, int>();
        var previous = new Dictionary<int, int>();
        var seedOrigins = new Dictionary<int, GateRouteSeed>();
        var riskCache = new Dictionary<int, int>();
        var heap = new GateRouteHeap();
        var closed = new HashSet<int>();

        int snapRadius = stride >= 8 ? 2 : 1;
        for (int sIdx = 0; sIdx < seeds.Count; sIdx++) {
            var seed = seeds[sIdx];
            if (SupportDistance(seed.X, seed.Y, endX, endY) <= stride * 2 &&
                GateRouteLineClear(seed.X, seed.Y, endX, endY, byId, read)) {
                var direct = new List<int[]>();
                if (seed.Waypoints != null) direct.AddRange(seed.Waypoints);
                return SimplifyGateWaypoints(direct, endX, endY);
            }
            int sgx = seed.X / stride, sgy = seed.Y / stride;
            for (int dx = -snapRadius; dx <= snapRadius; dx++) {
                for (int dy = -snapRadius; dy <= snapRadius; dy++) {
                    int gx = sgx + dx, gy = sgy + dy;
                    if (gx < 0 || gy < 0 || gx >= gridW || gy >= gridW) continue;
                    int cx = gx * stride + half, cy = gy * stride + half;
                    if (cx < left || cx > right || cy < top || cy > bottom || !GameWorld.ContainsCoordinate(cx, cy)) continue;
                    if (!GateRouteLineClear(seed.X, seed.Y, cx, cy, byId, read)) continue;
                    int id = gx * gridW + gy;
                    int snapDist10 = (Math.Abs(cx - seed.X) + Math.Abs(cy - seed.Y)) * 10;
                    int g = seed.Cost * 10 + snapDist10;
                    int old;
                    if (costs.TryGetValue(id, out old) && old <= g) continue;
                    costs[id] = g;
                    previous[id] = -1;
                    seedOrigins[id] = seed;
                    heap.Push(g + heuristic10(cx, cy), id);
                }
            }
        }
        if (heap.Count == 0) return null;

        int[][] offsets = allowDiagonal
            ? new[] {
                new[] { -stride, 0, stride * 10 }, new[] { stride, 0, stride * 10 },
                new[] { 0, -stride, stride * 10 }, new[] { 0, stride, stride * 10 },
                new[] { -stride, -stride, stride * 14 }, new[] { stride, -stride, stride * 14 },
                new[] { -stride, stride, stride * 14 }, new[] { stride, stride, stride * 14 }
            }
            : new[] {
                new[] { -stride, 0, stride * 10 }, new[] { stride, 0, stride * 10 },
                new[] { 0, -stride, stride * 10 }, new[] { 0, stride, stride * 10 }
            };

        int expanded = 0;
        while (heap.Count > 0 && expanded++ < maxExpanded) {
            int current = heap.Pop();
            if (!closed.Add(current)) continue;
            if (goalCells.Contains(current)) {
                var chain = new List<int[]>();
                int cursor = current;
                while (previous[cursor] != -1) {
                    chain.Add(new[] { cellX(cursor), cellY(cursor) });
                    cursor = previous[cursor];
                }
                chain.Add(new[] { cellX(cursor), cellY(cursor) });
                chain.Reverse();
                var full = new List<int[]>();
                GateRouteSeed origin;
                if (seedOrigins.TryGetValue(cursor, out origin) && origin.Waypoints != null)
                    full.AddRange(origin.Waypoints);
                full.AddRange(chain);
                return SimplifyGateWaypoints(full, endX, endY);
            }
            int x = cellX(current), y = cellY(current);
            int curCost = costs[current];
            for (int i = 0; i < offsets.Length; i++) {
                int nx = x + offsets[i][0], ny = y + offsets[i][1];
                if (nx < left || nx > right || ny < top || ny > bottom || !GameWorld.ContainsCoordinate(nx, ny)) continue;
                int id = key(nx, ny);
                if (closed.Contains(id)) continue;
                if (!GateRouteLineClear(x, y, nx, ny, byId, read)) continue;
                int exposure;
                if (!riskCache.TryGetValue(id, out exposure)) {
                    exposure = riskEval.Evaluate(nx, ny);
                    riskCache[id] = exposure;
                }
                int stepDist10 = offsets[i][2];
                // Preserve exact distance-vs-BatteryApproachRisk ratio across strides (stride=8 -> exposure*80/16 = exposure*5 == exposure/2 in 1x units).
                int cost = curCost + stepDist10 + (exposure * stepDist10) / 16;
                int old;
                if (costs.TryGetValue(id, out old) && old <= cost) continue;
                costs[id] = cost;
                previous[id] = current;
                heap.Push(cost + heuristic10(nx, ny), id);
            }
        }
        return null;
    }

    private List<int[]> FindGateRoute(int startX,int startY,int endX,int endY,List<Building> forts,List<Soldier> foes,List<Building> sites)
    {
        if (!GameWorld.ContainsCoordinate(startX, startY) || !GameWorld.ContainsCoordinate(endX, endY)) return null;
        var readRaw = gateTerrain ?? Terrain;
        var tileCache = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            if (!GameWorld.ContainsCoordinate(px, py)) return new E.LogicDebugInfo();
            int k = px * GameWorld.NativeWidth + py;
            E.LogicDebugInfo t;
            if (!tileCache.TryGetValue(k, out t)) tileCache[k] = t = readRaw(px, py);
            return t;
        };
        var byId = new Dictionary<int, Building>();
        if (sites != null) foreach (var b in sites) byId[b.Id] = b;

        List<int[]> directRoute;
        var seeds = CollectOwnGateExitSeeds(startX, startY, endX, endY, sites, byId, read, out directRoute);
        if (directRoute != null) return directRoute;
        if (seeds.Count == 0) return null;

        var riskEval = new GateRouteRiskEvaluator(forts, foes);
        // Pass 1: Fast coarse stride-8 grid seeded from start + open own exterior gate exits.
        var route = SearchGateRouteGrid(8, false, 6500, seeds, endX, endY, 80, byId, read, riskEval);
        if (route != null) return route;
        // Pass 2: Medium stride-4 fallback for 4-6 tile river fords and narrow ridge passes.
        route = SearchGateRouteGrid(4, false, 18000, seeds, endX, endY, 110, byId, read, riskEval);
        if (route != null) return route;
        // Pass 3: Fine stride-2 (8-way, no corner cutting) fallback for narrow/curved fords and chokepoints.
        return SearchGateRouteGrid(2, true, 40000, seeds, endX, endY, 110, byId, read, riskEval);
    }

    private bool GateRouteSegment(int x,int y,int endX,int endY,Dictionary<int,Building> sites)
    {
        var read = gateTerrain ?? Terrain;
        return GateRouteLineClear(x, y, endX, endY, sites, read);
    }
}
