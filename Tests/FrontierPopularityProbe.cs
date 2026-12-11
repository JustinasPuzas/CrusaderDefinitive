using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

internal static unsafe class FrontierPopularityProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Require(bool ok,string message) {if(!ok)throw new InvalidDataException(message);}
    private static HashSet<uint> PeasantSerials()
    {
        byte* units=(byte*)GameBuild.RequireSupportedModule().ToPointer()+0x67e8400+0x65c;
        var result=new HashSet<uint>();
        for(int id=1;id<10000;id++) {
            byte* unit=units+id*0x490;
            if(*(short*)(unit+0x88)==2 && *(ushort*)(unit+0x29c)!=1 && unit[0x92]==1 && *(ushort*)(unit+0x8a)==1)
                result.Add(*(uint*)(unit+0x94));
        }
        return result;
    }
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll"));
        Require(SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")),"Native library unavailable.");
        Run(args[0],args[1],Int32.Parse(args[2]),Int32.Parse(args[3]),args.Length>4?Int32.Parse(args[4]):1234);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Run(string data,string work,int target,int duration,int seed)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Popularity probe",1,true,-1);E.RegisterMPPlayer(2,"Static observer",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"),seed);
        var simulation=OfflineSimulation.Start(seed);var board=new Battlefield();var player=new PlayerOrders(1);
        int tick=0,popularity=0,peasants=0,population=0,housing=0,gold=0,food=0,tax=0,raw=0,taxRaw=0,rationRaw=0,rations=0,foodRaw=0,foodTotalRaw=0;
        Action<int> wait=count=>{
            for(int i=0;i<count;i++) {
                tick++;
                simulation.Step(-1,-1,(hud,selection)=>{
                    popularity=hud->popularity;peasants=hud->peasants_available_for_troops;
                    population=hud->population;housing=hud->housing_cap;gold=hud->gold;food=hud->total_food;
                    tax=hud->tax_rate;raw=hud->upcoming_total_popularity;taxRaw=hud->tax_popularity;
                    rationRaw=hud->rationing_popularity;rations=hud->rationing;foodRaw=hud->foodsEaten_popularity;
                    foodTotalRaw=hud->food_popularity;
                });
            }
        };
        wait(120);
        var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        Func<string,Building> build=name=>{
            var option=BuildOption.Find(name);var before=new HashSet<int>(board.Buildings().Select(b=>b.Id));
            for(int radius=9;radius<=46;radius+=4)for(int dx=-radius;dx<=radius;dx+=4)for(int dy=-radius;dy<=radius;dy+=4) {
                if(Math.Abs(dx)<radius-3 && Math.Abs(dy)<radius-3)continue;
                player.Build(option,keep.X+dx,keep.Y+dy);wait(3);
                var placed=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==(int)option.Structure && !before.Contains(b.Id));
                if(placed!=null)return placed;
            }
            throw new InvalidDataException("Could not construct "+name);
        };
        build("market");var granary=build("granary");build("post");
        for(int i=0;i<16;i++){player.Buy(Enums.Goods.STORED_WOOD_PLANKS);wait(2);}
        for(int i=0;i<8;i++)build("hovel");
        for(int i=0;i<24;i++){player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(2);}
        E.DLL_GameAction((int)Enums.GameActionCommand.SetRationing,granary.Id,2,0);wait(4);
        Action<int> setTax=rate=>{player.OpenKeep(keep);wait(2);player.SetTax(keep,rate);wait(2);player.CloseKeep();wait(2);};
        setTax(3);wait(5);
        var penalties=new List<object>();
        for(int rate=0;rate<=11;rate++) {
            setTax(rate);wait(20);
            penalties.Add(new{rate,popularity,tax,taxRaw,rationRaw,foodRaw,foodTotalRaw,raw,rations,gold,food,tick});
        }
        setTax(3);wait(10);
        setTax(0);
        var idleSnapshots=new List<object>();
        int idleLastChange=tick,idleLastPeasants=peasants,idlePeak=peasants;
        for(int elapsed=0;elapsed<25000;elapsed++) {
            if(tick%250==0 && food<75 && gold>50)player.Buy(Enums.Goods.STORED_FOOD_BREAD);
            wait(1);
            if(popularity==100 && tax!=3)setTax(3);
            idlePeak=Math.Max(idlePeak,peasants);
            if(peasants!=idleLastPeasants) {idleLastChange=tick;idleLastPeasants=peasants;}
            if(elapsed%1000==0)idleSnapshots.Add(new{tick,popularity,peasants,population,housing,gold,food});
            if(popularity==100 && tick-idleLastChange>=5000)break;
        }
        int idleTick=tick,idleCount=peasants,idlePopulation=population,idleHousing=housing;
        int idleGold=gold;
        Console.WriteLine("IDLE tick="+tick+" peasants="+peasants+" population="+population+" housing="+housing+" popularity="+popularity+" gold="+gold+" food="+food);
        player.Recruit((Enums.eChimps)71,1);
        int afterHirePeasants=peasants,afterHirePopulation=population,afterHireTick=tick;
        int resumedAt=0;
        for(int elapsed=0;elapsed<5000;elapsed++) {
            if(tick%250==0 && food<75 && gold>50)player.Buy(Enums.Goods.STORED_FOOD_BREAD);
            wait(1);
            if(peasants<afterHirePeasants) {afterHirePeasants=peasants;afterHirePopulation=population;afterHireTick=tick;}
            if(peasants>afterHirePeasants && resumedAt==0)resumedAt=tick;
            if(resumedAt>0 && peasants>=idleCount)break;
        }
        Console.WriteLine("HIRE after="+afterHirePeasants+" resumed="+resumedAt+" now="+peasants+" gold="+gold);
        int confirmedHiresAfterReopen=board.Army().Count(unit=>unit.Owner==1 && unit.Type==71);
        Require(idleCount==24 && idleHousing-idlePopulation>=40,"The idle fixture failed to expose the24-peasant cap with spare housing.");
        Require(confirmedHiresAfterReopen==1,"The campfire reopening did not confirm one paid soldier.");
        Require(afterHirePeasants==idleCount-1,"Paid hire did not consume one campfire peasant.");
        Require(resumedAt>0,"No new arrival after a paid hire reopened campfire slots.");
        setTax(3);wait(5);
        int recruitmentRequests=0;var seenPeasants=PeasantSerials();
        var arrivals=new List<object>();var snapshots=new List<object>();
        int measurementStart=0,arrivalCount=0,maxPeasants=0,minHousing=1000,minFood=1000,minGold=100000,popularityMin=100,popularityMax=0;
        for(int elapsed=0;elapsed<duration+60000;elapsed++) {
            if(tick%20==0) {
                int desired=popularity>target?(measurementStart==0?11:4):3;
                if(tax!=desired)setTax(desired);
            }
            if(tick%10==0 && peasants>2 && gold>=5) {
                player.Recruit((Enums.eChimps)71,1);recruitmentRequests++;
            }
            if(tick%250==0 && food<75 && gold>50)player.Buy(Enums.Goods.STORED_FOOD_BREAD);
            wait(1);
            var observed=PeasantSerials();
            var newSerials=observed.Where(serial=>!seenPeasants.Contains(serial)).ToArray();
            int gained=newSerials.Length;seenPeasants.UnionWith(observed);
            if(measurementStart==0 && popularity==target && elapsed>1500)measurementStart=tick;
            if(measurementStart>0) {
                if(gained>0) {
                    arrivalCount+=gained;
                    arrivals.Add(new{serials=newSerials,tick,elapsed=tick-measurementStart,gained,popularity,peasants,population,housing,gold,food,raw,tax});
                }
                maxPeasants=Math.Max(maxPeasants,peasants);minHousing=Math.Min(minHousing,housing-population);
                minFood=Math.Min(minFood,food);minGold=Math.Min(minGold,gold);popularityMin=Math.Min(popularityMin,popularity);popularityMax=Math.Max(popularityMax,popularity);
                if((tick-measurementStart)%1000==0)snapshots.Add(new{tick,popularity,peasants,population,housing,gold,food,raw,tax,taxRaw,rationRaw,foodRaw});
                if(tick-measurementStart>=duration)break;
            }

        }
        int recruits=board.Army().Count(u=>u.Owner==1 && u.Type==(int)(Enums.eChimps)71);
        var result=new{target,seed,duration,measurementStart,endTick=tick,arrivalCount,maxPeasants,minHousing,minFood,minGold,popularityMin,popularityMax,recruitmentRequests,recruits,confirmedHiresAfterReopen,idleGold,idleTick,idleCount,idlePopulation,idleHousing,idlePeak,afterHireTick,afterHirePeasants,afterHirePopulation,resumedAt,idleSnapshots,penalties,arrivals,snapshots};
        string json=new JavaScriptSerializer{MaxJsonLength=10000000}.Serialize(result);
        File.WriteAllText(Path.Combine(work,"popularity-"+target+".json"),json);Console.WriteLine(json);
        Require(measurementStart>0,"The requested popularity band was never reached.");
        Require(minHousing>=8 && maxPeasants<10 && minFood>0 && minGold>0,"A housing, campfire, food or treasury confounder occurred.");
        Require(recruits>0,"No ordinary paid recruitment was confirmed.");
    }
}
