using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class FrontierAdviceProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=> {
            string path=Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try {
            if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"))) throw new IOException("Missing engine directory.");
            Check(args[0]); return 0;
        }
        catch(Exception e) {Console.Error.WriteLine(e); return 1;}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Check(string data)
    {
        EngineInterface.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(Environment.CurrentDirectory,"auto.sav"),Environment.CurrentDirectory);
        Captain.CheckFrontierAdvice();
    }
}

public sealed unsafe partial class Captain
{
    internal static void CheckFrontierAdvice()
    {
        var first=new Captain(3,"test",false,new[]{1},new[]{4});
        first.frontierName="The Salt Widow"; first.frontierTeam=1;
        first.frontierLeader=true; first.frontierAdviser="both"; first.lastSnapshot=100;
        var other=new Captain(5,"test",false,new[]{1},new[]{6});
        other.frontierName="The Bellfounder"; other.frontierTeam=2;
        other.frontierLeader=true; other.frontierAdviser="both"; other.lastSnapshot=100;
        var plan=new Advice {match=first.matchId,team=1,seat=3,tick=100,source="luna",
            posture="fortify",focus="ranged",milestone="outer_wall",reason="Stone is available"};
        if(!first.ApplyAdvice(plan,100) || other.ApplyAdvice(plan,100))
            throw new Exception("A valid plan was lost or crossed team sessions.");
        if(first.frontierMilestone!="outer_wall" || first.posture!="fortify" || first.focus!="ranged" || other.adviceTick!=-1)
            throw new Exception("Advice did not update exactly its own controller.");
        if(first.ApplyAdvice(plan,100)) throw new Exception("Duplicate advice was reapplied.");
        first.lastSnapshot=200;
        plan.tick=200; plan.team=2;
        if(first.ApplyAdvice(plan,200)) throw new Exception("Advice crossed a team boundary.");
        plan.team=1; plan.seat=4;
        if(first.ApplyAdvice(plan,200)) throw new Exception("Advice crossed a seat boundary.");
        plan.seat=3; plan.source="both";
        if(first.ApplyAdvice(plan,200)) throw new Exception("An unknown adviser source was accepted.");
        plan.source="terra"; first.frontierAdviser="luna";
        if(first.ApplyAdvice(plan,200)) throw new Exception("An unselected adviser was accepted.");
        first.frontierAdviser="both"; first.frontierLeader=false;
        if(first.ApplyAdvice(plan,200)) throw new Exception("A follower read a leader's inference file.");
        first.frontierLeader=true;
        if(first.ApplyAdvice(plan,24201)) throw new Exception("Expired inference was accepted.");
        if(!first.ApplyAdvice(plan,200)) throw new Exception("The Terra escalation was lost.");
        if(first.ApplyFrontierAdvice("assault","mobile","invented") || first.posture!="fortify")
            throw new Exception("An invalid milestone partially changed team orders.");
        if(!other.ApplyFrontierAdvice("assault","mobile","relief") || other.frontierMilestone!="relief")
            throw new Exception("A valid team directive could not be replayed.");
        CheckFrontierStartup(first,other);
        Console.WriteLine("Frontier adviser application, identity, age, source and replay checks passed.");
    }

    private static void CheckFrontierStartup(Captain first,Captain second)
    {
        var follower=new Captain(4,"test");
        follower.frontierName="The Copper Rider"; follower.frontierTeam=1; follower.frontierAdviser="both";
        var local=new Captain(6,"test");
        local.frontierName="The Orchard Keeper"; local.frontierTeam=3; local.frontierLeader=true; local.frontierAdviser="local";
        follower.StartConfiguredAdviser(); local.StartConfiguredAdviser();
        if(follower.adviserStarted || local.adviserStarted || Directory.Exists(follower.AdviceFolder) || Directory.Exists(local.AdviceFolder))
            throw new Exception("A follower or local-only team launched inference.");
        first.StartConfiguredAdviser(); first.StartConfiguredAdviser(); second.StartConfiguredAdviser();
        string marker1=Path.Combine(first.AdviceFolder,"started.txt"), marker2=Path.Combine(second.AdviceFolder,"started.txt");
        var deadline=DateTime.UtcNow.AddSeconds(8);
        while((!File.Exists(marker1) || !File.Exists(marker2)) && DateTime.UtcNow<deadline) System.Threading.Thread.Sleep(25);
        if(first.AdviceFolder==second.AdviceFolder || !File.Exists(marker1) || !File.Exists(marker2) ||
            File.ReadAllLines(marker1).Length!=1 || File.ReadAllLines(marker2).Length!=1)
            throw new Exception("Independent team wrappers did not start exactly once.");
        Console.WriteLine("Two team advisers auto-started without a saved chat. Followers and local teams stayed local.");
    }
}
