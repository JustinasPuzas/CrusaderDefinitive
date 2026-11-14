using System.Collections.Generic;
using System;
using System.Linq;
using System.IO;
using E=EngineInterface;

internal static class CastlePlans
{
    internal static void Evaluate(bool survey,List<DefenceSeat> seats,Dictionary<int,short[]> replacements,Battlefield board,
        Func<int,int,E.LogicDebugInfo> read,int width)
    {
        var buildings=board.Buildings();
        var keeps=buildings.Where(b=>b.Type>=40&&b.Type<=44).ToList();
        if(keeps.Count!=seats.Count)throw new InvalidDataException("Spawned keeps differ from the lobby.");
        if(!survey){
            using(var output=new BinaryWriter(File.Create("accepted"))) {
                foreach(var courtyard in Courtyard.Load("courtyards",keeps)){
                    if(!courtyard.Complete(buildings,read))continue;
                    foreach(var f in new[]{courtyard.A,courtyard.B}){
                        output.Write(f.Keep.Owner);MatchPlan.WriteLayout(output,replacements[f.Keep.Owner]);
                        Console.WriteLine("Verified shared castle for seat "+f.Keep.Owner+" at "+f.Keep.X+","+f.Keep.Y+".");
                    }
                }
            }
            return;
        }
        var facings=new Dictionary<int,CastleFacing>();
        foreach(var s in seats.Where(s=>s.Frontier)) {
            var f=CastleFacing.Measure(keeps.Single(k=>k.Owner==s.Id),read);
            if(f!=null)facings.Add(s.Id,f);
        }
        var pairs=from a in seats from b in seats
            where a.Id<b.Id && a.Team>0 && b.Team==a.Team && facings.ContainsKey(a.Id)&&facings.ContainsKey(b.Id)
            let d=Courtyard.Distance(facings[a.Id].Keep,facings[b.Id].Keep)
            where d<=64 orderby d,a.Id,b.Id select new {A=a,B=b};
        var chosen=new List<Courtyard>();
        using(var output=new BinaryWriter(File.Create("wings"))) {
            foreach(var pair in pairs) {
                if(chosen.Any(existing=>existing.Wings.ContainsKey(pair.A.Id)||existing.Wings.ContainsKey(pair.B.Id)))continue;
                var c=Courtyard.Plan(facings[pair.A.Id],facings[pair.B.Id],keeps,read,width);
                if(c==null || chosen.Any(other=>!(c.Right+12<other.Left||c.Left>other.Right+12||c.Bottom+12<other.Top||c.Top>other.Bottom+12)))continue;
                foreach(var s in new[]{pair.A,pair.B}){
                    output.Write(s.Id);MatchPlan.WriteLayout(output,Blueprint.Read(s.Layout).Wing(c.Wings[s.Id]));
                }
                chosen.Add(c);
            }
        }
        Courtyard.Save("courtyards",chosen);
    }
}
