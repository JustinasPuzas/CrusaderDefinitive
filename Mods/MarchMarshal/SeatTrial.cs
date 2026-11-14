using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Online;
using E=EngineInterface;

namespace MarchMarshal
{
    internal static class SeatTrial
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern bool SetDllDirectory(string path);

        public static int Main(string[] args)
        {
            try {
                AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender,ResolveEventArgs e) {
                    string path=Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll");
                    return File.Exists(path)?Assembly.LoadFrom(path):null;
                };
                if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"))) throw new IOException("Native engine directory missing.");
                return Run(args);
            } catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }

        private static byte[] Receive(BinaryReader r)
        {
            int n=r.ReadInt32();
            if(n<0 || n>OrderBatch.MaxBytes) throw new InvalidDataException("Invalid order size.");
            byte[] b=r.ReadBytes(n);
            if(b.Length!=n) throw new EndOfStreamException();
            return b;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe int Run(string[] a)
        {
            int seat=int.Parse(a[1]), seed=int.Parse(a[2]),limit=int.Parse(a[3]),peace=int.Parse(a[4]);
            bool marshal=seat==1, armourDrill=a.Length>7 && a[7]=="armour";
            TcpClient socket;
            if(marshal) {
                var listener=new TcpListener(IPAddress.Loopback,0);listener.Start(1);
                try {
                    Console.WriteLine("PORT "+((IPEndPoint)listener.LocalEndpoint).Port);
                    socket=listener.AcceptTcpClient();
                } finally {listener.Stop();}
            } else {
                socket=new TcpClient();socket.Connect(IPAddress.Loopback,int.Parse(a[5]));
            }
            using(socket) {
                socket.NoDelay=true;socket.ReceiveTimeout=30000;socket.SendTimeout=30000;
                var input=new BinaryReader(socket.GetStream());var output=new BinaryWriter(socket.GetStream());
                string assets=Path.Combine(a[0],"StreamingAssets");
                E.sendPath(assets,Path.Combine(Environment.CurrentDirectory,"auto.sav"),Environment.CurrentDirectory);
                var setup=E.initMultiplayerGame(false,new byte[0]);
                setup.peacetime=peace;setup.advanced_skirmish_options=1;setup.advopt_pre_build=0;
                setup.starting_goods_level=1;setup.fairness=3;setup.starting_gamespeed=40;setup.autosave=0;
                for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<2?i:-10;
                E.setMultiplayerStartingData(setup);
                E.GameAction(Enums.GameActionCommand.MPConfig,40,0);
                E.InitAIVLoading();
                E.RegisterMPPlayer(1,"The March Marshal",0,marshal,-1);
                E.RegisterMPPlayer(2,"The Captain",0,!marshal,-1);
                E.DLL_SetMPRandSeed(seed);
                var map=GameWorld.LoadSkirmishMap(Path.Combine(assets,"Maps","Border Patrol.map"));
                if(map.playerID!=seat || map.computer_register0!=0 || map.computer_register1!=0) throw new InvalidDataException("Expected two player seats.");
                E.SetUTF8MapName("Border Patrol");
                if(marshal) E.StartMultiplayerGame(false);
                E.DLL_SetMPRandSeed(seed);E.DLL_StartMultiplayerGameSynced();
                var bot=marshal?new Marshal(seat):null;
                var captain=marshal || armourDrill?null:new Captain(seat,"Marshal",false,new[]{1});
#if CAPTAIN_PEACE
                if(captain!=null) {captain.SetPeaceMinutes(peace);captain.ConfigureArena("Border Patrol",false);}
#endif
                var timer=new PeaceClock(peace>0);var board=new Battlefield();
                var records=new List<object>();var changes=new List<object>();
                var tiles=new short[14700000];var radar=new byte[4*802*802];var raw=new byte[2000000];
                var nativeOrders=new byte[1000000];var selection=new int[20000];
                var stock=new int[25];var teams=new short[9];
                var drillOrders=armourDrill && !marshal ? new PlayerOrders(seat) : null;
                var drillLayout=new Random(218);
                string lastDoctrine="";int lastClock=-1,firstTimer=-1,endTimer=-1,audits=0;
                int observedLost=0, observedNew=0;
                var previous=new HashSet<uint>();var seen=new HashSet<uint>();
                fixed(short* t=tiles) fixed(byte* r=radar,state=raw,c=nativeOrders) fixed(int* selected=selection)
                for(int tick=1;tick<=limit;tick++) {
                    int mx=marshal?bot.MouseX:captain==null?-1:captain.MouseX,my=marshal?bot.MouseY:captain==null?-1:captain.MouseY;
                    int n=E.DLL_RunTick(t,r,false,mx,my,false,false,false,state,false,false,false,false,false,false,false,false,
                        0,0,32,32,128,128,1,1,false,false,400,400,c,selected,false,24000,-32767,
                        Math.Max(0,mx-10),Math.Max(32,mx+10),Math.Max(0,my-10),Math.Max(32,my+10));
                    var h=(E.PlayStateReturnData*)state;int clock=h->game_time;
                    timer.Read(tiles,n);
                    bool phase=false;
                    if(timer.Observed && firstTimer<0){firstTimer=clock;phase=true;}
                    if(timer.Ended && endTimer<0){endTimer=clock;phase=true;}
                    var packet=OrderBatch.Pack(nativeOrders);
                    bool audit=tick==1 || tick%500==0 || tick==limit;
                    uint hash=audit?Link.Fingerprint(board):0;
                    output.Write(packet.Length);output.Write(packet);
                    if(audit){output.Write(clock);output.Write(hash);}
                    output.Flush();
                    byte[] incoming=Receive(input);
                    if(audit){int remoteClock=input.ReadInt32();uint remoteHash=input.ReadUInt32();
                        if(clock!=remoteClock || hash!=remoteHash)throw new InvalidDataException("Replica divergence at "+tick+" clocks "+clock+"/"+remoteClock+" hash "+hash+"/"+remoteHash);
                        audits++;
                    }
                    OrderBatch.Apply(incoming,3-seat,seat);
                    var score=GameWorld.ReadScore();
                    bool finished=score.time_lord_killed[1]>0 || score.time_lord_killed[2]>0;
                    if(clock!=lastClock) {
                        if(marshal) {
                            for(int i=0;i<25;i++) stock[i]=h->resources[i];
                            for(int i=1;i<=8;i++) teams[i]=h->teams[i-1];
                            bot.Step(clock,h->gold,h->total_food,h->population,h->housing_cap,h->peasants_available_for_troops,
                                h->popularity,h->tax_rate,stock,teams,timer.Active,board);
                            if(bot.Doctrine!=lastDoctrine) {
                                changes.Add(new {clock,bot.Doctrine,bot.EnemyTotal,bot.Ranged,bot.Heavy,bot.Siege});
                                lastDoctrine=bot.Doctrine;
                            }
                        } else if(armourDrill) {
                            if(tick%16==0) {
                                var own=board.Buildings().Where(b=>b.Owner==seat).ToList();
                                var home=own.FirstOrDefault(b=>b.Type>=40 && b.Type<=44);
                                string needed=!own.Any(b=>b.Type==19)?"granary":!own.Any(b=>b.Type==8)?"post":
                                    !own.Any(b=>b.Type==26)?"market":own.Count(b=>b.Type==1)<3?"hovel":null;
                                if(needed!=null && home!=null)
                                    drillOrders.Build(BuildOption.Find(needed),home.X+drillLayout.Next(-20,21),home.Y+drillLayout.Next(-20,21));
                                if(!timer.Active && h->gold>=80 && h->peasants_available_for_troops>0 && own.Any(b=>b.Type==8))
                                    drillOrders.Recruit(Enums.eChimps.CHIMP_TYPE_ARAB_SWORDSMAN,1);
                                if(tick%160==0 && h->total_food<15 && h->gold>60 && own.Any(b=>b.Type==26))
                                    drillOrders.Buy(Enums.Goods.STORED_FOOD_BREAD);
                            }
                        } else {
#if CAPTAIN_OBSERVE_TIMER
                            int remaining;
                            if (peace > 0 && !captain.SawPeaceTimer && GameWorld.TryReadPeaceTimer(tiles, n, out remaining))
                                captain.ObservePeaceTimer(clock, remaining);
#elif CAPTAIN_PEACE
                            if(peace>0 && !captain.SawPeaceTimer) captain.ReadPeaceTimer(t,n,tiles.Length,clock);
#endif
                            captain.Step(tick,h,board,selected);
                        }
                        lastClock=clock;
                    }
                    if(marshal && (audit || phase || finished)) {
                        var army=board.Army().Where(u=>u.Owner==1 && Marshal.Fighter(u.Type)).ToList();
                        var ids=new HashSet<uint>(army.Select(u=>u.Serial));
                        observedLost+=previous.Count(id=>!ids.Contains(id));
                        observedNew+=ids.Count(id=>!seen.Contains(id));seen.UnionWith(ids);previous=ids;
                        var bs=board.Buildings();var own=bs.Where(b=>b.Owner==1).ToList();
                        var enemyKeep=bs.FirstOrDefault(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
                        records.Add(new {clock,tick,peaceRemaining=timer.Remaining,gold=h->gold,population=h->population,foodStock=h->total_food,tax=h->tax_rate,popularity=h->popularity,ironStock=stock[6],stoneStock=stock[4],
                            goldAcquired=score.gold_acquired[1],foodProduced=score.food_produced[1],woodProduced=score.wood_produced[1],
                            ironProduced=score.iron_produced[1],stoneProduced=score.stone_produced[1],recruited=score.troops_produced[1],
                            killPoints=score.troop_points_killed[1],army=army.Count,observedLost,observedNew,
                            troopTypes=army.GroupBy(u=>u.Type).ToDictionary(g=>g.Key.ToString(),g=>g.Count()),
                            buildings=own.Where(b=>b.Type<45 || b.Type==45 || b.Type==46 || b.Type>=74&&b.Type<=78)
                                .GroupBy(b=>b.Type).ToDictionary(g=>g.Key.ToString(),g=>g.Count()),
                            walls=bot.WallCount,bot.Doctrine,bot.LastDispatch,bot.OrdersSent,
                            nearEnemyKeep=enemyKeep==null?0:army.Count(u=>u.Distance(enemyKeep.X,enemyKeep.Y)<=40),
                            captainRecruited=score.troops_produced[2],captainDead=score.time_lord_killed[2],
                            marshalDead=score.time_lord_killed[1],replicaHash=audit?hash.ToString("X8"):null});
                        if(phase || tick%5000==0) Console.WriteLine("clock {0}, peace {1}, gold {2}, recruits {3}, army {4}, walls {5}, casualties {6}",
                            clock,timer.Remaining,h->gold,score.troops_produced[1],army.Count,bot.WallCount,observedLost);
                    }
                    if(finished) break;
                }
                if(marshal) File.WriteAllText(a[6], new JavaScriptSerializer {MaxJsonLength=int.MaxValue}.Serialize(new {
                    map="Border Patrol",opponent=armourDrill?"Armour drill":"The Captain",seed,peace,nativeSHA256=GameBuild.NativeSha256,startingGoods=1,fairness=3,prebuilt=false,firstTimer,endTimer,audits,changes,records}));
            }
            return 0;
        }
    }
}
