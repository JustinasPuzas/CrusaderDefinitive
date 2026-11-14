using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Crusader.Online;

// Each machine owns its local human seat and runs the same native simulation.
// Exchange complete native order batches before either side advances another tick.
internal sealed class WideCoop : IDisposable
{
    internal readonly int Seat;
    internal bool WantSave;
    internal CoopCheckpoint Checkpoint=new CoopCheckpoint();
    internal bool Resumed { get { return Checkpoint.EndFrame>0; } }
    internal int Frame { get { return frame; } }
    private int frame;
    internal bool InCommand;
    private bool pendingSave;
    private int savedFrame=-1, otherSavedFrame=-1;
    internal bool SavedTogether { get { return savedFrame>=0 && savedFrame==otherSavedFrame; } }
    internal Action<int> SaveAt;
    private int lastAudit=-1;
    private int mismatchClock=-1;
    private readonly Dictionary<int,uint> localAudits=new Dictionary<int,uint>();
    private readonly Dictionary<int,uint> remoteAudits=new Dictionary<int,uint>();
    private readonly TcpClient socket;
    private readonly BinaryReader reader;
    private readonly BinaryWriter writer;
    private const int Protocol=0x534B4301, MapLimit=128*1024*1024;

    private WideCoop(TcpClient socket,int seat,bool steam)
    {
        Seat=seat; this.socket=socket;
        socket.NoDelay=true; socket.ReceiveTimeout=120000; socket.SendTimeout=30000;
        var stream=socket.GetStream();
        reader=new BinaryReader(stream);
        writer=new BinaryWriter(steam ? (Stream)new BufferedStream(stream,32768) : stream);
    }
    private static byte[] Hash(string file)
    {
        using(var sha=SHA256.Create()) using(var input=File.OpenRead(file)) return sha.ComputeHash(input);
    }
    private byte[] ReadBytes(int size)
    {
        byte[] b=reader.ReadBytes(size);
        if(b.Length!=size) throw new EndOfStreamException("The other player left.");
        return b;
    }
    private void TransferFile(string source,string dest)
    {
        if(Seat==1) {
            var bytes=File.ReadAllBytes(source);
            if(bytes.Length>MapLimit) throw new InvalidDataException("Game file too large.");
            writer.Write(bytes.Length); writer.Write(bytes); writer.Flush();
            File.WriteAllBytes(dest,bytes);
        } else {
            int count=reader.ReadInt32();
            if(count<1 || count>MapLimit) throw new InvalidDataException("Unexpected game file size.");
            File.WriteAllBytes(dest,ReadBytes(count));
        }
    }
    internal static WideCoop Connect(string work,int width=WideRuntime.Width)
    {
        var config=File.ReadAllLines(Path.Combine(work,"coop.txt"));
        int seat=int.Parse(config[0]), port=int.Parse(config[2]);
        byte[] key=Encoding.ASCII.GetBytes(config[3]);
        TcpClient socket;
        bool steam=config.Length==7 && config[6]=="steam";
        if(steam)
        {
            // Both children connect only to their own game's Steam bridge.
            socket=new TcpClient();
            try {
                socket.Connect(IPAddress.Loopback,port);
                socket.GetStream().Write(Encoding.ASCII.GetBytes(config[5]),0,32);
            } catch { socket.Close(); throw; }
        }
        else if(seat==1)
        {
            var listener=new TcpListener(IPAddress.Parse(config[5]),port);
            listener.Start(1);
            try { Console.WriteLine("Waiting for your ally."); socket=listener.AcceptTcpClient(); }
            finally { listener.Stop(); }
        }
        else { socket=new TcpClient(); try { socket.Connect(config[1],port); } catch { socket.Close(); throw; } }
        var link=new WideCoop(socket,seat,steam);
        try
        {
            var w=link.writer; var r=link.reader;
            if(seat==2) { w.Write(Protocol); w.Write(key); w.Flush(); }
            else if(r.ReadInt32()!=Protocol || !link.ReadBytes(key.Length).SequenceEqual(key))
                throw new InvalidDataException("The co-op invite did not match.");
            w.Write(Protocol); w.Write(width);
            w.Write(int.Parse(File.ReadAllText(Path.Combine(work,"seed.txt"))));
            w.Write(Hash(Path.Combine(work,"wide-runtime.bin")));
            foreach(string line in File.ReadAllLines(Path.Combine(work,"lords.txt")))
                foreach(string asset in line.Split('\t')) w.Write(Hash(asset));
            w.Flush();
            if(r.ReadInt32()!=Protocol || r.ReadInt32()!=width ||
               r.ReadInt32()!=int.Parse(File.ReadAllText(Path.Combine(work,"seed.txt"))) ||
               !link.ReadBytes(32).SequenceEqual(Hash(Path.Combine(work,"wide-runtime.bin"))))
                throw new IOException("The two players must use the same map size, seed and engine version.");
            foreach(string line in File.ReadAllLines(Path.Combine(work,"lords.txt")))
                foreach(string asset in line.Split('\t'))
                    if(!link.ReadBytes(32).SequenceEqual(Hash(asset))) throw new IOException("Custom lord files differ.");
            if(File.Exists(Path.Combine(work,"frontier-roster"))) {
                foreach(string name in new[]{"frontier-wings","courtyards"}){
                    byte[] digest=Hash(Path.Combine(work,name));
                    w.Write(digest);w.Flush();
                    if(!link.ReadBytes(32).SequenceEqual(digest))throw new IOException("Frontier castle plans differ.");
                }
            }
            string save=File.ReadAllText(Path.Combine(work,"save-path.txt")).Trim();
            if(seat==1) { w.Write(config[4]=="resume"); w.Flush(); }
            bool resume=seat==1?config[4]=="resume":r.ReadBoolean();
            if(resume) {
                link.Checkpoint=CoopCheckpoint.Read(save+".checkpoint",Path.Combine(work,"coop.map"));
                byte[] id=Encoding.ASCII.GetBytes(link.Checkpoint.Id);
                w.Write(id); w.Flush();
                if(!link.ReadBytes(64).SequenceEqual(id)) throw new IOException("Players have different saved checkpoints.");
            }
            if(steam) {
                string map=Path.Combine(work,"coop.map");
                w.Write(Hash(map)); w.Flush();
                if(!link.ReadBytes(32).SequenceEqual(Hash(map))) throw new IOException("The two Steam maps differ.");
                File.Copy(map,Path.Combine(work,"six-keeps.map"),true);
            } else link.TransferFile(Path.Combine(work,"coop.map"),Path.Combine(work,"six-keeps.map"));
            // Distinguishes fresh sessions on the same seed which reach the same tick.
            byte[] sessionId=seat==1?Guid.NewGuid().ToByteArray():link.ReadBytes(16);
            if(seat==1) { w.Write(sessionId); w.Flush(); }
            link.CheckpointPrefix=BitConverter.ToString(sessionId).Replace("-","");
            return link;
        } catch { link.Dispose(); throw; }
    }
    private string CheckpointPrefix;
    internal string CheckpointId(int tick) { return CheckpointPrefix+tick.ToString("X32"); }
    internal Func<uint,uint> CastleState;
    internal uint Fingerprint(bool comparingPeers=false)
    {
        var board=new Battlefield(); uint h=2166136261;
        foreach(var b in board.Buildings())
            foreach(int n in new[]{b.Id,b.Owner,b.Type,b.X,b.Y,b.Health}) h=unchecked((h^(uint)n)*16777619);
        foreach(var u in board.Army(true)) {
            // Opponent recruits can have a different transient allocation serial on the
            // two native seats. Their slot, lord, type, position and HP are synchronized.
            int serial=comparingPeers && CastleState!=null && u.Owner>=3 ? 0 : (int)u.Serial;
            foreach(int n in new[]{u.Id,serial,u.Owner,u.Type,u.X,u.Y,(int)u.Health}) h=unchecked((h^(uint)n)*16777619);
        }
        return CastleState==null ? h : CastleState(h);
    }
    internal void Exchange(byte[] raw,int clock)
    {
        int tick=++frame;
        // Native multiplayer flow control can hold the guest for one tick.
        // Compare snapshots at identical game times even if delivered on adjacent wire frames.
        // A new CPU recruit can appear on one seat while the other processes the
        // same native order. Confirm a mismatch 32 ticks later, then clear that
        // specific mismatch on agreement. Independent recruitment events can
        // straddle two scheduled audits on an otherwise synchronized battlefield.
        bool twinwall=CastleState!=null;
        bool audit=(clock%100==0 || twinwall && clock%100==32 && mismatchClock>=0) && clock!=lastAudit;
        uint hash=audit?Fingerprint(true):0;
        if(audit) { localAudits.Add(clock,hash); lastAudit=clock; }
        byte[] orders=OrderBatch.Pack(raw);
        // Alternate write/read order so large simultaneous batches cannot fill both sockets.
        Action send=delegate {
            writer.Write(tick); writer.Write(clock); writer.Write(audit); writer.Write(hash); writer.Write(WantSave); writer.Write(InCommand);
            writer.Write(savedFrame);
            writer.Write(orders.Length); writer.Write(orders); writer.Flush();
        };
        if(Seat==1) send();
        int otherFrame=reader.ReadInt32(), otherClock=reader.ReadInt32();
        bool otherAudit=reader.ReadBoolean(); uint otherHash=reader.ReadUInt32();
        bool save=reader.ReadBoolean();
        bool otherBusy=reader.ReadBoolean();
        otherSavedFrame=reader.ReadInt32();
        int count=reader.ReadInt32();
        if(count<0 || count>OrderBatch.MaxBytes) throw new InvalidDataException("Invalid order batch.");
        byte[] remote=ReadBytes(count);
        if(Seat==2) send();
        if(otherFrame!=tick || Math.Abs((long)otherClock-clock)>64) throw new InvalidDataException("The co-op clocks lost sync.");
        if(otherAudit) remoteAudits.Add(otherClock,otherHash);
        foreach(int stamp in localAudits.Keys.Intersect(remoteAudits.Keys).OrderBy(value=>value).ToArray()) {
            if(localAudits[stamp]!=remoteAudits[stamp]) {
                if(!twinwall || mismatchClock>=0)
                    throw new InvalidDataException("Co-op battlefields differ at game time "+stamp);
                mismatchClock=stamp;
            } else mismatchClock=-1;
            localAudits.Remove(stamp); remoteAudits.Remove(stamp);
        }
        if(localAudits.Count>2 || remoteAudits.Count>2) throw new InvalidDataException("Missing co-op state check.");
        OrderBatch.Apply(remote,3-Seat,Seat);
        pendingSave|=WantSave || save;
        if(pendingSave && !InCommand && !otherBusy && SaveAt!=null) { SaveAt(tick); savedFrame=tick; pendingSave=false; }
        WantSave=false;
    }
    public void Dispose() { socket.Close(); }
}
