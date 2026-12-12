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
    private readonly IDisposable connection;
    private readonly BinaryReader reader;
    private readonly BinaryWriter writer;
    private const int SteamProtocol=0x534B4301, DirectProtocol=0x534B4302, MapLimit=128*1024*1024;

    private WideCoop(int seat, IDisposable connection, BinaryReader reader, BinaryWriter writer)
    {
        Seat=seat;
        this.connection=connection;
        this.reader=reader;
        this.writer=writer;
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
    // The host may send an edited map, so authenticate the shared simulation
    // inputs first and transfer the map itself inside the authenticated stream.
    private static byte[] MatchInputs(string work,int width)
    {
        using(var bytes=new MemoryStream())
        using(var w=new BinaryWriter(bytes)) {
            w.Write(width);
            w.Write(int.Parse(File.ReadAllText(Path.Combine(work,"seed.txt"))));
            w.Write(Hash(Path.Combine(work,"wide-runtime.bin")));
            foreach(string line in File.ReadAllLines(Path.Combine(work,"lords.txt")))
                foreach(string asset in line.Split('\t')) w.Write(Hash(asset));
            return bytes.ToArray();
        }
    }

    private static WideCoop ConnectDirect(string[] config,int seat,int port,byte[] inputs)
    {
        string code=config[3];
        if(code.Length!=32 || !AuthenticatedLobby.IsValidInviteCode(code))
            throw new InvalidDataException("Invalid co-op invite key.");
        bool host=seat==1;
        string address=host ? config[5] : config[1];
        if(String.IsNullOrWhiteSpace(address)) throw new InvalidDataException("Specify an IPv4 address.");
        byte[] digest;
        using(var sha=SHA256.Create()) digest=sha.ComputeHash(inputs);
        using(var lobby=new AuthenticatedLobby(host,address,code,digest,DirectProtocol,port)) {
            lobby.Begin();
            if(host && lobby.WaitUntilListening(8000)) Console.WriteLine("Waiting for your ally.");
            DuelWire wire=lobby.WaitForPeer();
            try {
                if(!wire.IsAuthenticated) throw new InvalidDataException("Unauthenticated co-op link.");
                wire.Timeout(120000);
                wire.SetSendTimeout(30000);
                return new WideCoop(seat,wire,wire.Input,wire.Output);
            } catch { wire.Dispose(); throw; }
        }
    }

    // Retain the Steam bridge's local ticket and original byte layout. Only
    // connect to loopback here, never a remote address supplied by an invite.
    private static WideCoop ConnectSteam(string[] config,int seat,int port,byte[] inputs)
    {
        var socket=new TcpClient();
        try {
            socket.Connect(IPAddress.Loopback,port);
            socket.NoDelay=true; socket.ReceiveTimeout=120000; socket.SendTimeout=30000;
            var stream=socket.GetStream();
            stream.Write(Encoding.ASCII.GetBytes(config[5]),0,32);
            var r=new BinaryReader(stream);
            var w=new BinaryWriter(new BufferedStream(stream,32768));
            var link=new WideCoop(seat,socket,r,w);
            byte[] token=Encoding.ASCII.GetBytes(config[3]);
            if(seat==2) { w.Write(SteamProtocol); w.Write(token); w.Flush(); }
            else if(r.ReadInt32()!=SteamProtocol || !DuelWire.ConstantTimeEquals(link.ReadBytes(token.Length),token))
                throw new InvalidDataException("The Steam co-op invite did not match.");
            w.Write(SteamProtocol); w.Write(inputs); w.Flush();
            if(r.ReadInt32()!=SteamProtocol || !link.ReadBytes(inputs.Length).SequenceEqual(inputs))
                throw new IOException("Players must use the same map size, seed, engine and lord files.");
            return link;
        } catch { socket.Close(); throw; }
    }

    internal static WideCoop Connect(string work,int width=WideRuntime.Width)
    {
        var config=File.ReadAllLines(Path.Combine(work,"coop.txt"));
        bool steam=config.Length==7 && config[6]=="steam";
        if(!steam && config.Length!=6) throw new InvalidDataException("Invalid co-op configuration.");
        int seat=int.Parse(config[0]), port=int.Parse(config[2]);
        if((seat!=1 && seat!=2) || port<1 || port>65535)
            throw new InvalidDataException("Invalid co-op seat or port.");
        byte[] inputs=MatchInputs(work,width);
        var link=steam ? ConnectSteam(config,seat,port,inputs) : ConnectDirect(config,seat,port,inputs);
        try
        {
            var w=link.writer; var r=link.reader;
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
            byte[] sessionId=seat==1 ? new byte[16] : link.ReadBytes(16);
            if(seat==1) {
                using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(sessionId);
                w.Write(sessionId); w.Flush();
            }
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
    public void Dispose() { connection.Dispose(); }
}
