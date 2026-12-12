using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Online;

// One simulation tick collects each native player's outgoing commands. Every
// replica then receives the same batch, in seat order, before advancing again.
internal static class LobbyFrames
{
    internal const byte Begin=1, Report=2, Orders=3, HostClock=8;
    internal const int MaxMessage=9*1024*1024;
    internal delegate void Send(int seat,byte type,byte[] bytes);
    internal delegate byte[] Receive(int seat,byte type);

    private static byte[] EncodeReport(TeamFrames.Report report)
    {
        using(var m=new MemoryStream()) using(var w=new BinaryWriter(m)) {
            w.Write(report.Clock); w.Write(report.Hash); w.Write(report.Orders); return m.ToArray();
        }
    }
    private static TeamFrames.Report ReadReport(byte[] bytes)
    {
        if(bytes.Length<8 || bytes.Length>1000008) throw new InvalidDataException("Invalid seat report.");
        var orders=new byte[bytes.Length-8]; Buffer.BlockCopy(bytes,8,orders,0,orders.Length);
        OrderBatch.Validate(orders);
        return new TeamFrames.Report {Clock=BitConverter.ToInt32(bytes,0),Hash=BitConverter.ToUInt32(bytes,4),Orders=orders};
    }
    private static void ApplyBatch(byte[] bytes,int local,int[] seats)
    {
        using(var m=new MemoryStream(bytes)) using(var r=new BinaryReader(m)) {
            var orders=new List<byte[]>();
            foreach(int seat in seats) {
                if(r.ReadByte()!=seat) throw new InvalidDataException("Unexpected command seat.");
                int n=r.ReadInt32();
                if(n<0 || n>1000000 || n>m.Length-m.Position) throw new InvalidDataException("Invalid command batch.");
                var block=r.ReadBytes(n);
                OrderBatch.Validate(block); orders.Add(block);
            }
            if(m.Position!=m.Length) throw new InvalidDataException("Extra commands after batch.");
            for(int i=0;i<seats.Length;i++) if(seats[i]!=local) OrderBatch.Apply(orders[i],seats[i],local);
        }
    }
    internal static void Host(int host,int[] seats,IDictionary<int,DuelWire> controllers,TeamFrames.Report own,byte flags,
                              Send send,Receive receive,bool clocked=false,Action validated=null)
    {
        int[] guests=seats.Where(s=>s!=host && !controllers.ContainsKey(s)).ToArray();
        if(clocked && guests.Length!=0) throw new InvalidDataException("Host-clock frames require local controllers only.");
        foreach(var bot in controllers.Values) {
            bot.Output.Write((byte)(flags | (clocked ? HostClock : 0)));
            if(clocked) bot.Output.Write(own.Clock);
            bot.Output.Flush();
        }
        foreach(int s in guests) send(s,Begin,new[]{flags});
        using(var m=new MemoryStream()) using(var w=new BinaryWriter(m)) {
            foreach(int s in seats) {
                var report=s==host ? own : ReadReport(controllers.ContainsKey(s) ? controllers[s].ReadBlock() : receive(s,Report));
                if((clocked && report.Clock!=own.Clock) || (flags&TeamFrames.Audit)!=0 && (report.Clock!=own.Clock || report.Hash!=own.Hash))
                    throw new InvalidDataException("Steam battlefields diverged at tick "+own.Clock+" on seat "+s+". Host clock="+own.Clock+", hash="+own.Hash.ToString("X8")+"; report clock="+report.Clock+", hash="+report.Hash.ToString("X8")+"; clockMismatch="+(report.Clock!=own.Clock)+", hashMismatch="+(report.Hash!=own.Hash)+", flags="+flags+".");
                w.Write((byte)s); w.Write(report.Orders.Length); w.Write(report.Orders);
            }
            var batch=m.ToArray();
            if(validated!=null) validated();
            foreach(var bot in controllers.Values) { bot.WriteBlock(batch); bot.Output.Flush(); }
            foreach(int s in guests) send(s,Orders,batch);
            ApplyBatch(batch,host,seats);
        }
    }
    internal static void Guest(int seat,int[] seats,TeamFrames.Report report,int host,Send send,Receive receive)
    {
        send(host,Report,EncodeReport(report)); ApplyBatch(receive(host,Orders),seat,seats);
    }
    internal static void Helper(DuelWire wire,int seat,int[] seats,TeamFrames.Report report)
    {
        wire.WriteBlock(EncodeReport(report)); wire.Output.Flush();
        ApplyBatch(wire.ReadBlock(MaxMessage),seat,seats);
    }
}

// Local helpers follow authoritative simulation time, not the number of delivered
// Unity buffers. All emitted native records remain pending until the host validates
// this exact-clock report; no AI step or order application happens during collection.
internal static class HostClockFrame
{
    internal const int MaxCatchup=64;
    internal static bool ShouldStep(bool nativeAdvanced,int current,int last,byte flags)
    {
        return nativeAdvanced && current!=last && (flags&1)==0;
    }
    internal static TeamFrames.Report Collect(int target,int previous,byte flags,Func<bool,bool,TeamFrames.Report> tick)
    {
        if(target<0 || previous<0 || target<previous || (long)target-previous>1)
            throw new InvalidDataException("Non-unit or invalid authoritative host clock "+target+" after "+previous+".");
        using(var pending=new MemoryStream()) {
            TeamFrames.Report report=null;
            int calls=0, clock=previous;
            // The helper reads the initial clock through DLL_GetMPScoreData;
            // no extra initialization tick or guessed native clock is required.
            bool hold=previous==target;
            do {
                if(++calls>MaxCatchup) throw new InvalidDataException("Native controller could not reach host clock "+target+" from "+clock+".");
                report=tick(hold || (flags&1)!=0,(flags&2)!=0);
                if(report==null || report.Clock<0 || clock>=0 && report.Clock<clock || report.Clock>target)
                    throw new InvalidDataException("Native controller advanced outside host clock "+target+" (previous "+clock+", actual "+(report==null ? -1 : report.Clock)+").");
                OrderBatch.Validate(report.Orders);
                if(pending.Length+report.Orders.Length>OrderBatch.MaxBytes)
                    throw new InvalidDataException("Host-clock pending commands exceeded the native batch limit.");
                pending.Write(report.Orders,0,report.Orders.Length);
                clock=report.Clock;
                hold=false;
            } while(clock<target);
            return new TeamFrames.Report {Clock=clock,Hash=report.Hash,Orders=pending.ToArray()};
        }
    }
}
