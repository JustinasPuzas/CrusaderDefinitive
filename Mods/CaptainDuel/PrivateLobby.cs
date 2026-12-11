using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// The lobby owns sockets until the main thread takes one for a match.
internal sealed class PrivateLobby : IDisposable
{
    internal const int DefaultInviteCodeBytes = 16; // 32 lowercase hex chars (128-bit CSPRNG)
    internal const int MinInviteCodeLength = 12;
    internal const int MaxInviteCodeLength = 64;
    internal const int DefaultMaxFailedHandshakes = 5;
    internal const int DefaultBaseBackoffMs = 250;
    internal const int MaxBackoffMs = 4000;
    internal const byte HandshakeVersion = 1;
    internal const int NonceSize = 32;

    private static readonly byte[] ClientAuthLabel = Encoding.ASCII.GetBytes("CaptainDuel-Auth-Client-v1");
    private static readonly byte[] ServerAuthLabel = Encoding.ASCII.GetBytes("CaptainDuel-Auth-Server-v1");
    private static readonly byte[] HostToGuestKeyLabel = Encoding.ASCII.GetBytes("CaptainDuel-Frame-HostToGuest-v1");
    private static readonly byte[] GuestToHostKeyLabel = Encoding.ASCII.GetBytes("CaptainDuel-Frame-GuestToHost-v1");

    internal volatile bool Ready, Closed;
    internal volatile string Status="";
    internal readonly bool IsHost;
    internal readonly string Code;
    private readonly object gate=new object();
    private TcpListener listener;
    private TcpClient connecting;
    private DuelWire connected;
    private IPEndPoint boundEndPoint;
    private readonly byte[] mapHash;
    private readonly string endpoint;
    private readonly int port;
    private readonly int maxFailedHandshakes;
    private readonly int baseBackoffMs;
    private int failedHandshakes;

    internal IPEndPoint BoundEndPoint { get { lock(gate) { return boundEndPoint; } } }
    internal int BoundPort { get { lock(gate) { return boundEndPoint == null ? 0 : boundEndPoint.Port; } } }
    internal int FailedHandshakes { get { return Thread.VolatileRead(ref failedHandshakes); } }

    internal PrivateLobby(bool host,string address,string code,byte[] map)
        : this(host,address,code,map,TeamMatch.Port,DefaultMaxFailedHandshakes,DefaultBaseBackoffMs)
    {
    }

    internal PrivateLobby(bool host,string address,string code,byte[] map,int port,int maxFailedHandshakes,int baseBackoffMs)
    {
        if(map==null || map.Length!=32) throw new ArgumentException("Map SHA-256 hash must be 32 bytes.","map");
        if(port<0 || port>65535) throw new ArgumentOutOfRangeException("port");
        if(maxFailedHandshakes<1) throw new ArgumentOutOfRangeException("maxFailedHandshakes");
        if(baseBackoffMs<0) throw new ArgumentOutOfRangeException("baseBackoffMs");
        IsHost=host;
        endpoint=(address ?? "").Trim();
        Code=host ? GenerateInviteCode() : (code ?? "").Trim().ToLowerInvariant();
        mapHash=(byte[])map.Clone();
        this.port=port;
        this.maxFailedHandshakes=maxFailedHandshakes;
        this.baseBackoffMs=baseBackoffMs;
    }

    internal static string GenerateInviteCode()
    {
        byte[] random=RandomBytes(DefaultInviteCodeBytes);
        return BitConverter.ToString(random).Replace("-","").ToLowerInvariant();
    }

    internal static bool IsValidInviteCode(string code)
    {
        if(string.IsNullOrEmpty(code) || code.Length<MinInviteCodeLength || code.Length>MaxInviteCodeLength)
            return false;
        for(int i=0;i<code.Length;i++) {
            char c=code[i];
            bool hex=(c>='0' && c<='9') || (c>='a' && c<='f');
            if(!hex) return false;
        }
        return true;
    }

    internal static IPAddress ResolveBindAddress(string address)
    {
        if(string.IsNullOrEmpty(address)) return IPAddress.Any;
        IPAddress parsed;
        if(!IPAddress.TryParse(address,out parsed) || parsed.AddressFamily!=AddressFamily.InterNetwork)
            throw new IOException("Enter a valid host IPv4 bind address or leave blank for all interfaces.");
        return parsed;
    }

    internal static int ComputeBackoffMs(int failureCount,int baseMs,int maxMs)
    {
        if(baseMs<=0 || failureCount<=0) return 0;
        int shift=Math.Min(failureCount-1,16);
        long delay=(long)baseMs << shift;
        return delay>maxMs ? maxMs : (int)delay;
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes=new byte[length];
        using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return bytes;
    }

    internal static byte[] ComputeTranscriptMac(byte[] secret,byte[] label,int protocol,byte version,byte[] map,byte[] hostNonce,byte[] guestNonce)
    {
        using(var mac=new HMACSHA256(secret))
        using(var transcript=new MemoryStream(label.Length+5+map.Length+hostNonce.Length+guestNonce.Length)) {
            transcript.Write(label,0,label.Length);
            transcript.WriteByte((byte)(protocol & 0xff));
            transcript.WriteByte((byte)((protocol >> 8) & 0xff));
            transcript.WriteByte((byte)((protocol >> 16) & 0xff));
            transcript.WriteByte((byte)((protocol >> 24) & 0xff));
            transcript.WriteByte(version);
            transcript.Write(map,0,map.Length);
            transcript.Write(hostNonce,0,hostNonce.Length);
            transcript.Write(guestNonce,0,guestNonce.Length);
            return mac.ComputeHash(transcript.ToArray());
        }
    }

    internal bool WaitUntilListening(int timeoutMs)
    {
        var watch=Stopwatch.StartNew();
        lock(gate) {
            while(boundEndPoint==null && !Closed) {
                int remaining=timeoutMs-(int)watch.ElapsedMilliseconds;
                if(remaining<=0) return false;
                Monitor.Wait(gate,remaining);
            }
            return boundEndPoint!=null && !Closed;
        }
    }

    internal void Begin()
    {
        var thread=new Thread(Run) {IsBackground=true,Name="Captain private lobby"};
        thread.Start();
    }

    private void Run()
    {
        try {
            if(IsHost) {
                IPAddress bindAddress=ResolveBindAddress(endpoint);
                var service=new TcpListener(bindAddress,port);
                lock(gate) {
                    if(Closed)return;
                    listener=service;
                    service.Start(4);
                    boundEndPoint=(IPEndPoint)service.LocalEndpoint;
                    Monitor.PulseAll(gate);
                }
                Status="Waiting for your friend on "+boundEndPoint.Address+":"+boundEndPoint.Port;
                while(!Closed) {
                    TcpClient client;
                    try { client=service.AcceptTcpClient(); }
                    catch(SocketException) { if(Closed)return; throw; }
                    catch(ObjectDisposedException) { if(Closed)return; throw; }
                    if(!Track(client)) return;
                    bool accepted=false;
                    try {
                        accepted=Handshake(client);
                        if(accepted) return;
                    }
                    catch(IOException) { if(Closed)return; }
                    catch(SocketException) { if(Closed)return; }
                    finally { if(!accepted) ClosePendingClient(client); }

                    int failures=Interlocked.Increment(ref failedHandshakes);
                    if(failures>=maxFailedHandshakes)
                        throw new IOException("Too many failed lobby handshake attempts ("+failures+"). Lobby closed.");
                    WaitBackoff(ComputeBackoffMs(failures,baseBackoffMs,MaxBackoffMs));
                }
            } else {
                IPAddress address;
                if(!IPAddress.TryParse(endpoint,out address) || address.AddressFamily!=AddressFamily.InterNetwork)
                    throw new IOException("Enter the host's LAN or VPN IPv4 address.");
                if(port<1 || port>65535)
                    throw new IOException("Enter a valid host TCP port.");
                if(!IsValidInviteCode(Code))
                    throw new IOException("Enter a valid invite code (12 to 64 hex characters).");
                var client=new TcpClient(AddressFamily.InterNetwork);
                if(!Track(client))return;
                Status="Connecting to "+address+"…";
                var request=client.BeginConnect(address,port,null,null);
                using(var wait=request.AsyncWaitHandle) {
                    if(!wait.WaitOne(8000)) throw new IOException("Host unreachable. Check the address and private network.");
                }
                client.EndConnect(request);
                if(!Handshake(client))throw new IOException("Invite code, map or mod version differs.");
            }
        } catch(Exception e) {
            if(!Closed) {Status=e.Message; Dispose();}
        }
    }

    private void WaitBackoff(int delayMs)
    {
        if(delayMs<=0) return;
        var watch=Stopwatch.StartNew();
        lock(gate) {
            while(!Closed) {
                int remaining=delayMs-(int)watch.ElapsedMilliseconds;
                if(remaining<=0) break;
                Monitor.Wait(gate,remaining);
            }
        }
    }

    private bool Track(TcpClient client)
    {
        lock(gate) {
            if(Closed){client.Close();return false;}
            connecting=client;
            return true;
        }
    }

    private void ClosePendingClient(TcpClient client)
    {
        lock(gate) {
            if(ReferenceEquals(connecting,client)) connecting=null;
        }
        try { client.Close(); } catch { }
    }

    private bool Handshake(TcpClient client)
    {
        var wire=new DuelWire(client);
        wire.Timeout(6000);
        byte[] secret=Encoding.ASCII.GetBytes(Code);
        byte[] hostNonce=null, guestNonce=null, hostToGuestKey=null, guestToHostKey=null;
        bool handedOff=false;
        try {
            if(IsHost) {
                hostNonce=RandomBytes(NonceSize);
                wire.Output.Write(TeamMatch.Protocol);
                wire.Output.Write(HandshakeVersion);
                wire.Output.Write(hostNonce);
                wire.Output.Flush();

                int clientProtocol=wire.Input.ReadInt32();
                byte clientVersion=wire.Input.ReadByte();
                guestNonce=DuelWire.ReadExact(wire.Input,NonceSize);
                byte[] clientProof=DuelWire.ReadExact(wire.Input,DuelWire.MacSize);

                byte[] expectedClientProof=ComputeTranscriptMac(
                    secret,ClientAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                bool proofOk=DuelWire.ConstantTimeEquals(clientProof,expectedClientProof);
                bool ok=(clientProtocol==TeamMatch.Protocol) & (clientVersion==HandshakeVersion) & proofOk;
                if(!ok) {
                    wire.Output.Write(false);
                    wire.Output.Flush();
                    return false;
                }
                byte[] serverProof=ComputeTranscriptMac(
                    secret,ServerAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                wire.Output.Write(true);
                wire.Output.Write(serverProof);
                wire.Output.Flush();
            } else {
                int hostProtocol=wire.Input.ReadInt32();
                byte hostVersion=wire.Input.ReadByte();
                hostNonce=DuelWire.ReadExact(wire.Input,NonceSize);
                if(hostProtocol!=TeamMatch.Protocol || hostVersion!=HandshakeVersion) return false;

                guestNonce=RandomBytes(NonceSize);
                byte[] clientProof=ComputeTranscriptMac(
                    secret,ClientAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                wire.Output.Write(TeamMatch.Protocol);
                wire.Output.Write(HandshakeVersion);
                wire.Output.Write(guestNonce);
                wire.Output.Write(clientProof);
                wire.Output.Flush();

                if(!wire.Input.ReadBoolean()) return false;
                byte[] serverProof=DuelWire.ReadExact(wire.Input,DuelWire.MacSize);
                byte[] expectedServerProof=ComputeTranscriptMac(
                    secret,ServerAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                if(!DuelWire.ConstantTimeEquals(serverProof,expectedServerProof)) return false;
            }

            hostToGuestKey=ComputeTranscriptMac(
                secret,HostToGuestKeyLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
            guestToHostKey=ComputeTranscriptMac(
                secret,GuestToHostKeyLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
            if(IsHost) wire.EnableAuthentication(hostToGuestKey,guestToHostKey);
            else wire.EnableAuthentication(guestToHostKey,hostToGuestKey);

            lock(gate) {
                if(Closed){wire.Dispose();return false;}
                if(listener!=null){listener.Stop();listener=null;}
                wire.Timeout(30000);
                connected=wire;
                handedOff=true;
                Status="Friend connected. Loading Border Patrol…";
                Ready=true;
                Monitor.PulseAll(gate);
                return true;
            }
        } finally {
            Array.Clear(secret,0,secret.Length);
            if(hostToGuestKey!=null) Array.Clear(hostToGuestKey,0,hostToGuestKey.Length);
            if(guestToHostKey!=null) Array.Clear(guestToHostKey,0,guestToHostKey.Length);
            if(!handedOff) wire.Dispose();
        }
    }

    internal DuelWire Take()
    {
        lock(gate) {
            var wire=connected;
            connected=null;
            connecting=null;
            Closed=true;
            Monitor.PulseAll(gate);
            return wire;
        }
    }

    public void Dispose()
    {
        lock(gate) {
            Closed=true;
            if(listener!=null){listener.Stop();listener=null;}
            if(connecting!=null){connecting.Close();connecting=null;}
            if(connected!=null){connected.Dispose();connected=null;}
            Monitor.PulseAll(gate);
        }
    }
}
