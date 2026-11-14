using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Goods = Enums.Goods;

namespace MarchMarshal
{
    // This controller owns the ordinary player inputs of exactly one local seat.
    internal sealed class Marshal
    {
        private readonly int seat;
        private readonly PlayerOrders orders;
        private readonly Random placement = new Random(74039);
        private readonly Dictionary<string,int> lastTry = new Dictionary<string,int>();
        private readonly Dictionary<string,int> tries = new Dictionary<string,int>();
        private readonly Dictionary<string,int> counts = new Dictionary<string,int>();
        private readonly List<Site> defenses = new List<Site>();
        private readonly HashSet<int> cpuSeats;
        private TeamEnclosure enclosure;
        private int nextSurvey,nextBypass;
        private Building home;
        private TroopOrder gesture;
        private readonly Dictionary<string,List<int>> deposits=new Dictionary<string,List<int>>();
        private int taxAt, closeKeep, desiredTax;
        private Site drawing;
        private int drawPhase, lastClock=-1, nextBuild, nextTrade, nextRecruit, nextMarch, nextCensus;
        private readonly List<Soldier> troops = new List<Soldier>(), enemy = new List<Soldier>();
        private Building targetKeep;
        private List<Building> structures = new List<Building>();
        internal string Doctrine = "reserve";
        internal int Ranged, Heavy, Siege, EnemyTotal, LastDispatch, OrdersSent;
        internal int WallCount { get { return defenses.Count(s=>s.Mapper==25 && s.Standing); } }
        internal int MouseX { get { return drawing!=null ? (drawing.Mapper==27 && drawPhase>=2?drawing.EndX:drawing.X) : gesture==null ? -1 : gesture.MouseX; } }
        internal int MouseY { get { return drawing!=null ? (drawing.Mapper==27 && drawPhase>=2?drawing.EndY:drawing.Y) : gesture==null ? -1 : gesture.MouseY; } }
        private static readonly string[] buildings={"granary","market","woodcutter","hovel","post","orchard","iron","quarry","ox","hunter","armoury","barracks","bakery","stockpile"};
        private sealed class Site { internal int X,Y,EndX,EndY,Mapper,Retry,Failures; internal bool Standing,TowerAccess; }

        private void UseEnclosure()
        {
            var old=defenses.ToDictionary(s=>Tuple.Create(s.Mapper,s.X,s.Y));
            defenses.Clear();
            foreach(var p in enclosure.WorkFor(seat,new[]{seat})) {
                Site s;
                if(!old.TryGetValue(Tuple.Create(p.Mapper,p.X,p.Y),out s))
                    s=new Site{X=p.X,Y=p.Y,EndX=p.EndX,EndY=p.EndY,Mapper=p.Mapper,TowerAccess=p.TowerAccess};
                defenses.Add(s);
            }
        }

        internal Marshal(int seat, IEnumerable<int> cpuSeats=null)
        {
            this.seat=seat;
            this.cpuSeats=new HashSet<int>(cpuSeats ?? new int[0]);
            orders=new PlayerOrders(seat);
        }

        internal void Step(int clock, int gold, int food, int population, int housing, int peasants, int popularity,
                           int tax, int[] stocks, short[] teams, bool peace, Battlefield board)
        {
            if(clock<=lastClock) return;
            lastClock=clock;
            if(closeKeep>0) {
                if(clock>=closeKeep-4 && desiredTax>=0) {orders.SetTax(home,desiredTax);desiredTax=-1;}
                if(clock>=closeKeep) {orders.CloseKeep();closeKeep=0;}
                return;
            }
            if(gesture!=null) {gesture.Advance(); if(gesture.Complete) gesture=null;}
            if(drawing!=null) {
                E.DLL_MapAction(drawing.Mapper,MouseX,MouseY,0,seat,true,true,drawPhase++);
                if(drawPhase==4) drawing=null;
            }
            if(clock>=nextCensus) {
                structures=board.Buildings();
                home=structures.FirstOrDefault(b=>b.Owner==seat && b.Type>=40 && b.Type<=44);
                if(home==null) return;
                var own=structures.Where(b=>b.Owner==seat).ToList();
                foreach(string name in buildings) counts[name]=own.Count(b=>b.Type==(int)BuildOption.Find(name).Structure);
                Func<int,bool> hostile=id=>id>=1 && id<=8 && id!=seat && (teams[seat]==0 || teams[seat]!=teams[id]);
                targetKeep=structures.Where(b=>hostile(b.Owner)&&b.Type>=40&&b.Type<=44)
                    .OrderBy(b=>Distance(home.X,home.Y,b.X,b.Y)).FirstOrDefault();
                var figures=board.Army(true);
                troops.Clear(); troops.AddRange(figures.Where(u=>u.Owner==seat && Fighter(u.Type)));
                enemy.Clear(); enemy.AddRange(figures.Where(u=>hostile(u.Owner)));
                EnemyTotal=enemy.Count(u=>Fighter(u.Type));
                Ranged=enemy.Count(u=>u.Type==22 || u.Type==23 || u.Type==70 || u.Type==72 || u.Type==74 || u.Type==82);
                Heavy=enemy.Count(u=>u.Type==25 || u.Type==27 || u.Type==28 || u.Type==75 || u.Type==78 || u.Type==83);
                Siege=enemy.Count(u=>u.Type==39 || u.Type==40 || u.Type==58 || u.Type==59 || u.Type==61 || u.Type==77);
                Doctrine=Siege>=2 ? "siege hunters" : EnemyTotal>=5 && Ranged*2>=EnemyTotal ? "missile screen" :
                    EnemyTotal>=5 && Heavy*3>=EnemyTotal ? "crossbow line" : "field reserve";
                if(targetKeep!=null && enclosure==null && cpuSeats.Count>0 && teams[seat]!=0 &&
                    clock>=nextSurvey && clock<12000) {
                    nextSurvey=clock+2400;
                    var allies=structures.Where(b=>cpuSeats.Contains(b.Owner) && !hostile(b.Owner) && b.Type>=40 && b.Type<=44);
                    enclosure=TeamEnclosure.Plan(home,allies,targetKeep,structures,ReadTile);
                    if(enclosure!=null) UseEnclosure();
                }
                if(defenses.Count==0 && targetKeep!=null) PlanFront();
                nextCensus=clock+32;
            }
            if(home==null || targetKeep==null) return;
            if(clock>=nextTrade && counts["market"]>0) {
                if(stocks[6]>=5) orders.Sell(Goods.STORED_IRON_INGOTS);
                if(stocks[4]>=38) orders.Sell(Goods.STORED_STONE_BLOCKS);
                if(stocks[13]>42) orders.Sell(Goods.STORED_FOOD_FRUIT);
                if(stocks[10]>44) orders.Sell(Goods.STORED_FOOD_BREAD);
                if(counts["bakery"]>0 && stocks[16]<3 && gold>80) orders.Buy(Goods.STORED_FLOUR);
                if(stocks[2]>=45) orders.Sell(Goods.STORED_WOOD_PLANKS);
                else if(stocks[2]<18 && gold>320) orders.Buy(Goods.STORED_WOOD_PLANKS);
                if(food<22 && gold>30) orders.Buy(Goods.STORED_FOOD_BREAD);
                if(stocks[11]<3 && gold>120) orders.Buy(Goods.STORED_FOOD_CHEESE);
                if(stocks[4]<12 && gold>240 && defenses.Any(s=>!s.Standing)) orders.Buy(Goods.STORED_STONE_BLOCKS);
                int rate=popularity>83 ? 10 : popularity<65 ? 3 : 6;
                if(rate!=tax && clock>=taxAt && gesture==null && drawing==null) {
                    orders.OpenKeep(home); desiredTax=rate; closeKeep=clock+5; taxAt=clock+280;
                    return;
                }
                nextTrade=clock+45;
            }
            if(clock>=nextBuild && drawing==null && gesture==null) {
                if(clock<350 || clock%3!=0 || !Fortify(clock,stocks[4])) Build(clock,population,housing,stocks[2]);
                nextBuild=clock+7;
            }
            if(peace) return;
            if(clock>=nextRecruit && peasants>0 && counts["post"]>0) {
                Recruit(gold,food,stocks);
                nextRecruit=clock+12;
            }
            if(clock>=nextMarch && drawing==null && gesture==null) March(clock);
        }

        private void Recruit(int gold,int food,int[] stock)
        {
            int reserve=food<12 ? 70 : 30;
            if(gold<reserve+12) return;
            // Crossbows use an actual barracks, leather armour and a crossbow.
            if(Doctrine=="crossbow line" && counts["armoury"]>0 && counts["barracks"]>0 && gold>reserve+65) {
                if(stock[18]<1) orders.Buy(Goods.STORED_CROSSBOWS);
                if(stock[23]<1) orders.Buy(Goods.STORED_LEATHER_ARMOUR);
                if(stock[18]>0 && stock[23]>0) {
                    orders.Recruit(Enums.eChimps.CHIMP_TYPE_XBOWMAN,1);
                    return;
                }
            }
            // Weight against the living roster. Every loss opens a replacement slot.
            int[] types={72,70,74,73,75};
            int[] costs={12,75,80,60,80};
            int[] weight=Doctrine=="missile screen" ? new[]{3,2,4,8,5} :
                Doctrine=="siege hunters" ? new[]{2,2,6,12,3} :
                Doctrine=="crossbow line" ? new[]{3,3,7,2,3} : new[]{5,5,5,3,4};
            int best=Enumerable.Range(0,types.Length).OrderByDescending(i=>
                (double)weight[i]/(troops.Count(u=>u.Type==types[i])+1)).First();
            if(gold<reserve+costs[best]) {
                if(troops.Count>=12) return;
                best=0;
            }
            orders.Recruit((Enums.eChimps)types[best],1);
        }

        private static int Distance(int x,int y,int x2,int y2) {return Math.Max(Math.Abs(x-x2),Math.Abs(y-y2));}

        private void Build(int clock,int population,int housing,int wood)
        {
            int[] goals={1,1,10,housing-population<9 ? 19 : 0,1,10,10,3,7,3,1,1,5,9};
            var candidates=Enumerable.Range(0,buildings.Length).Where(i=>counts[buildings[i]]<goals[i])
                .Where(i=>buildings[i]!="ox" || counts["quarry"]>0)
                .OrderBy(i=>(i<2 && counts[buildings[i]]==0 ? -100000 : 0)+
                    (lastTry.ContainsKey(buildings[i]) ? lastTry[buildings[i]] : 0)+counts[buildings[i]]*45);
            foreach(int i in candidates) {
                string name=buildings[i];
                if(wood<5 && name!="granary") continue;
                int attempt=tries.ContainsKey(name)?tries[name]:0;
                tries[name]=attempt+1; lastTry[name]=clock;
                int radius=name=="iron" || name=="quarry" || name=="orchard" ? 80 : name=="woodcutter" ? 48 : 34;
                radius=Math.Min(radius,13+attempt/3);
                for(int scan=0;scan<8;scan++) {
                    int x=home.X+placement.Next(-radius,radius+1), y=home.Y+placement.Next(-radius,radius+1);
                    E.LogicDebugInfo tile;
                    if(name=="iron" || name=="orchard" || name=="quarry") {
                        List<int> sites;
                        if(!deposits.TryGetValue(name,out sites)) {
                            sites=new List<int>();
                            for(int dx=-85;dx<=85;dx+=2) for(int dy=-85;dy<=85;dy+=2) {
                                int tx=home.X+dx,ty=home.Y+dy;
                                if(!GameWorld.TryReadTile(tx,ty,out tile)) continue;
                                if(name=="iron" ? tile.town_iron>0 : name=="quarry" ? tile.town_stone_value>0 : tile.town_oasis>0)
                                    sites.Add(tx*800+ty);
                            }
                            deposits[name]=sites=sites.OrderBy(cell=>Distance(cell/800,cell%800,home.X,home.Y)).ToList();
                        }
                        if(sites.Count==0) break;
                        int site=sites[placement.Next(Math.Min(sites.Count,20+attempt*2))];
                        x=site/800+placement.Next(-1,2); y=site%800+placement.Next(-1,2);
                    } else if(name=="stockpile" || name=="ox") {
                        var bases=structures.Where(b=>b.Owner==seat && b.Type==(name=="ox"?20:10)).ToList();
                        if(bases.Count==0) break;
                        var adjacent=bases[placement.Next(bases.Count)];
                        int move=placement.Next(2)==0?-4:4;
                        x=adjacent.X+(scan%2==0?move:0);y=adjacent.Y+(scan%2!=0?move:0);
                        if(name=="ox") {x+=placement.Next(-7,8);y+=placement.Next(-7,8);}
                    }
                    if(!GameWorld.TryReadTile(x,y,out tile) || tile.structure_layer!=0 ||
                       (enclosure!=null && enclosure.Reserved(x,y)) ||
                       defenses.Any(s=>Distance(x,y,s.X,s.Y)<4) ||
                       (name=="orchard" && tile.town_oasis==0)) continue;
                    orders.Build(BuildOption.Find(name),x,y);
                    return;
                }
            }
        }

        private void PlanFront()
        {
            int dx=targetKeep.X-home.X, dy=targetKeep.Y-home.Y;
            int fx=Math.Abs(dx)>=Math.Abs(dy)?Math.Sign(dx):0, fy=fx==0?Math.Sign(dy):0;
            int best=int.MinValue;
            foreach(int depth in new[]{14,18,22}) foreach(int offset in new[]{0,-7,7}) {
                var sites=new List<Site>();
                Action<int,int,int> add=(d,w,m)=>sites.Add(new Site {
                    X=home.X+fx*d-fy*(w+offset), Y=home.Y+fy*d+fx*(w+offset), Mapper=m });
                add(depth,0,fx==0?144:145);
                add(depth,-10,110); add(depth,10,110);
                for(int side=-1;side<=1;side+=2) {
                    for(int w=3;w<=8;w++) add(depth,w*side,25);
                    for(int d=depth-2;d>=depth-7;d--) add(d,10*side,25);
                }
                int score=0;
                foreach(var s in sites) {
                    E.LogicDebugInfo tile;
                    bool open=GameWorld.TryReadTile(s.X,s.Y,out tile) && tile.structure_layer==0 && tile.path_connection_layer>0;
                    score+=(s.Mapper==25?1:9)*(open?1:-4);
                }
                if(score>best){best=score; defenses.Clear(); defenses.AddRange(sites);}
            }
        }

        private static E.LogicDebugInfo ReadTile(int x,int y)
        {
            E.LogicDebugInfo tile;
            GameWorld.TryReadTile(x,y,out tile);
            return tile;
        }

        private bool Fortify(int clock,int stone)
        {
            foreach(var s in defenses.Where(s=>s.Retry<=clock)) {
                E.LogicDebugInfo tile;
                if(!GameWorld.TryReadTile(s.X,s.Y,out tile)) continue;
                s.Standing=s.Mapper==27 ? TeamEnclosure.Stair(tile) : s.Mapper==25 ? TeamEnclosure.Wall(tile) &&
                    (enclosure==null || enclosure.Keeps.Any(k=>k.Owner==tile.wall_owner_layer+1)) ||
                    enclosure!=null && tile.structure_layer!=0 && structures.Any(b=>b.Id==tile.structure_layer &&
                        (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type)) && enclosure.Keeps.Any(k=>k.Owner==b.Owner)) :
                    structures.Any(b=>b.Owner==seat && (s.Mapper==110 ? b.Type==74 : TeamEnclosure.Gate(b.Type)) && Distance(b.X,b.Y,s.X,s.Y)<=3);
                if(s.Standing) {s.Retry=clock+400; s.Failures=0; continue;}
                if(enclosure!=null && s.Mapper==25 && !s.TowerAccess && clock>=nextBypass &&
                    (tile.structure_layer!=0 || tile.path_connection_layer<=0 || s.Failures>=4)) {
                    if(enclosure.TryBypass(s.X,s.Y,structures,ReadTile)) {
                        UseEnclosure(); nextBypass=clock+180;return false;
                    }
                    s.Retry=clock+600;
                }
                if(tile.structure_layer!=0 || tile.path_connection_layer<=0 || stone<(s.Mapper==25?1:10)) continue;
                s.Retry=clock+180+Math.Min(1800,s.Failures++*100);
                E.DLL_StartMapAction(s.Mapper);
                if(s.Mapper==25 || s.Mapper==27){drawing=s;drawPhase=0;}
                else E.DLL_MapAction(s.Mapper,s.X,s.Y,0,seat,true,false,1);
                return true;
            }
            return false;
        }

        internal static bool Fighter(int type) {return type!=55 && type!=30 && type!=31 && type!=32 && type!=60;}

        private void March(int clock)
        {
            nextMarch=clock+120;
            var near=enemy.Where(u=>u.Type!=55 && u.Distance(home.X,home.Y)<65).ToList();
            var guards=troops.OrderBy(u=>u.Distance(home.X,home.Y)).Take(Math.Max(6,troops.Count/4)).ToList();
            if(near.Count>=3 && guards.Count>=4) {
                var danger=near.OrderBy(u=>u.Distance(home.X,home.Y)).First();
                gesture=new TroopOrder(seat,guards,danger.X,danger.Y,danger.Id);
                nextMarch=clock+400;
                return;
            }
            if(troops.Count<28) return;
            var column=troops.Except(guards).Take(350).ToList();
            var lord=enemy.FirstOrDefault(u=>u.Owner==targetKeep.Owner && u.Type==55);
            var escort=enemy.Where(u=>u.Owner==targetKeep.Owner && u.Type!=55 &&
                column.Any(s=>s.Distance(u.X,u.Y)<22)).OrderBy(u=>u.Distance(targetKeep.X,targetKeep.Y)).FirstOrDefault();
            Soldier target=lord!=null && column.Any(u=>u.Distance(lord.X,lord.Y)<38) ? lord : escort;
            if(target!=null) gesture=new TroopOrder(seat,column,target.X,target.Y,target.Id);
            else {
                int x=targetKeep.X, y=targetKeep.Y, best=int.MaxValue;
                for(int dx=-9;dx<=9;dx+=2) for(int dy=-9;dy<=9;dy+=2) {
                    E.LogicDebugInfo tile;
                    if(!GameWorld.TryReadTile(targetKeep.X+dx,targetKeep.Y+dy,out tile) || tile.path_connection_layer<=0 ||
                        tile.structure_layer!=0 || tile.wall_owner_layer!=0) continue;
                    int cost=Distance(home.X,home.Y,targetKeep.X+dx,targetKeep.Y+dy);
                    if(cost<best) {best=cost;x=targetKeep.X+dx;y=targetKeep.Y+dy;}
                }
                gesture=new TroopOrder(seat,column,x,y);
            }
            LastDispatch=column.Count; OrdersSent++;
            nextMarch=clock+750;
        }
    }
}
