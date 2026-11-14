using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

namespace MarchMarshal
{
    internal static class LordTrial
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);

        public static int Main(string[] args) {
            try {
                AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
                    string path=Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll");
                    return File.Exists(path)?Assembly.LoadFrom(path):null;
                };
                if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Cannot resolve engine DLL.");
                Run(args[0],args[1],args[2],args[3]=="siege");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void Run(string data,string lord,string output,bool siegeDrill) {
            var assets=Path.Combine(data,"StreamingAssets");
            var setup=OfflineSimulation.BeginSetup(assets,Environment.CurrentDirectory);
            setup.peacetime=10;setup.starting_goods_level=1;setup.fairness=3;setup.autosave=0;
            setup.advanced_skirmish_options=1;setup.advopt_pre_build=siegeDrill?1:0;setup.advopt_enemy_hps=1;setup.starting_gamespeed=40;
            for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
            E.setMultiplayerStartingData(setup);E.InitAIVLoading();
            E.RegisterMPPlayer(1,siegeDrill?"The March Marshal":"Observer",0,true,-1);
            CustomLord.Register(2,30,0,Directory.GetFiles(lord,"*.lordjson").Single(),Directory.GetFiles(lord,"*.aivjson").Single());
            var loaded=OfflineSimulation.LoadMap(Path.Combine(assets,"Maps","Border Patrol.map"),1234);
            if(loaded.computer_register1!=31 || loaded.playerID!=1)throw new InvalidDataException("Custom lord did not register.");
            var sim=OfflineSimulation.Start(1234);var board=new Battlefield();int last=-1;
            if(siegeDrill) {SiegeDrill(sim,board,output);return;}
            object peaceEnd=null,final=null;
            for(int i=1;i<=90000;i++) {
                sim.Step(-1,-1,(h,selected)=>{
                    int remaining;
                    bool has=sim.TryReadPeaceTimer(out remaining);
                    bool end=has && remaining==0 && last>0;
                    if(has)last=remaining;
                    if(!end && i!=90000)return;
                    var s=GameWorld.ReadScore();
                    var buildings=board.Buildings().Where(b=>b.Owner==2).ToList();
                    var sample=new {clock=h->game_time,goldAcquired=s.gold_acquired[2],foodProduced=s.food_produced[2],woodProduced=s.wood_produced[2],
                        recruited=s.troops_produced[2],peakPopulation=s.max_population[2],
                        towers=buildings.Count(b=>b.Type>=74&&b.Type<=78),gates=buildings.Count(b=>b.Type==45||b.Type==46),
                        army=board.Army().Count(u=>u.Owner==2 && Marshal.Fighter(u.Type))};
                    if(end)peaceEnd=sample;
                    if(i==90000)final=sample;
                });
            }
            if(peaceEnd==null)throw new InvalidDataException("No engine peace transition.");
            File.WriteAllText(output,new JavaScriptSerializer().Serialize(new {map="Border Patrol",seed=1234,peacetime=10,
                startingGoods=1,prebuilt=false,opponent="Idle ordinary player seat",peaceEnd,final}));
        }

        private static unsafe void SiegeDrill(OfflineSimulation sim,Battlefield board,string output) {
            var bot=new Marshal(1);
            var stocks=new int[25];
            var teams=new short[9];
            var samples=new System.Collections.Generic.List<object>();
            string doctrine="";
            bool peace=true;
            int endClock=-1;
            bool hiredHunters=false;
            for(int tick=1;tick<=42000;tick++) {
                sim.Step(bot.MouseX,bot.MouseY,(h,selected)=>{
                    int remaining;
                    if(peace && sim.TryReadPeaceTimer(out remaining) && remaining==0) {
                        endClock=h->game_time;
                        peace=false;
                    }
                    for(int i=0;i<stocks.Length;i++)stocks[i]=h->resources[i];
                    for(int i=1;i<teams.Length;i++)teams[i]=h->teams[i-1];
                    bot.Step(h->game_time,h->gold,h->total_food,h->population,h->housing_cap,h->peasants_available_for_troops,
                        h->popularity,h->tax_rate,stocks,teams,peace,board);
                    if(tick%1000!=0 && h->game_time!=endClock && doctrine==bot.Doctrine)return;
                    doctrine=bot.Doctrine;
                    var army=board.Army();
                    var counts=army.Where(u=>u.Owner==1).GroupBy(u=>u.Type).ToDictionary(g=>g.Key.ToString(),g=>g.Count());
                    var enemy=army.Where(u=>u.Owner==2).GroupBy(u=>u.Type).ToDictionary(g=>g.Key.ToString(),g=>g.Count());
                    var score=GameWorld.ReadScore();
                    samples.Add(new {clock=h->game_time,peace,doctrine,bot.Siege,recruited=score.troops_produced[1],troopTypes=counts,enemyTypes=enemy});
                    if(!peace && doctrine=="siege hunters" && bot.Siege>=2 && score.troops_produced[1]>0 &&
                        counts.ContainsKey("73") && counts.ContainsKey("74"))hiredHunters=true;
                });
            }
            if(endClock<0 || !hiredHunters)throw new InvalidDataException("No post-peace siege response with recruited assassins and horse archers.");
            File.WriteAllText(output,new JavaScriptSerializer().Serialize(new {map="Border Patrol",seed=1234,peacetime=10,
                startingGoods=1,prebuilt=true,opponent="The Iron Warden",endClock,samples}));
        }
    }
}
