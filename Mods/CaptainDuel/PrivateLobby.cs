using System;
using System.Collections.Generic;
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
    internal const int DefaultPeerBlockMs = 30000;
    internal const int DefaultHandshakeDeadlineMs = 6000;
    internal const int DefaultMaxConcurrentHandshakes = 4;
    internal const int DefaultGlobalBurstLimit = 20;
    internal const int DefaultGlobalBurstWindowMs = 10000;
    private const int MaxTrackedPeers = 256;
    internal const byte HandshakeVersion = 1;
    internal const int NonceSize = 32;

    private static readonly byte[] ClientAuthLabel = Encoding.ASCII.GetBytes("CaptainDuel-Auth-Client-v1");
    private static readonly byte[] ServerAuthLabel = Encoding.ASCII.GetBytes("CaptainDuel-Auth-Server-v1");
    private static readonly byte[] HostToGuestKeyLabel = Encoding.ASCII.GetBytes("CaptainDuel-Frame-HostToGuest-v1");
    private static readonly byte[] GuestToHostKeyLabel = Encoding.ASCII.GetBytes("CaptainDuel-Frame-GuestToHost-v1");
    private static readonly byte[] HostCommitToken = Encoding.ASCII.GetBytes("CD-COMMIT-v1");
    private static readonly byte[] GuestCommitToken = Encoding.ASCII.GetBytes("CD-GUEST-COMMIT-v1");
    private static readonly byte[] RejectPacket = new byte[] { 0 };

    private sealed class PeerThrottle
    {
        internal int Failures;
        internal bool Active;
        internal long NextAllowedMs;
        internal long BlockedUntilMs;
        internal long LastSeenMs;
    }

    internal volatile bool Ready, Closed;
    internal volatile string Status="";
    internal readonly bool IsHost;
    internal readonly string Code;
    private readonly object gate=new object();
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly HashSet<TcpClient> pendingClients=new HashSet<TcpClient>();
    private readonly Dictionary<IPAddress,PeerThrottle> peerThrottles=new Dictionary<IPAddress,PeerThrottle>();
    private readonly Queue<long> recentGlobalFailures=new Queue<long>();
    private TcpListener listener;
    private TcpClient reservedClient;
    private DuelWire connected;
    private IPEndPoint boundEndPoint;
    private readonly byte[] mapHash;
    private readonly string endpoint;
    private readonly int port;
    private readonly int maxFailedHandshakes;
    private readonly int baseBackoffMs;
    private readonly int peerBlockMs;
    private readonly int handshakeDeadlineMs;
    private readonly int globalBurstLimit;
    private readonly int globalBurstWindowMs;
    private int activeHandshakes;
    private long globalCooldownUntilMs;
    private int globalCooldownTriggers;
    private int admissionsDuringGlobalCooldown;
    private int waitingInAdmissionCooldown;
    private int globalCooldownWaitChecks;
    private int acceptShutdownInterruptions;
    private int failedHandshakes;
    private int rejectedByRateLimit;
    private bool runExited;
    internal Func<long> ClockProvider { get; set; }
    internal Action BeforeAcceptTcpClient { get; set; }
    internal Action BeforeHostWorkerHandshake { get; set; }
    internal Action BeforeSendClientAuth { get; set; }
    internal Action BeforeSendServerAck { get; set; }
    internal Action BeforeFinalHandoff { get; set; }
    internal Action<DuelWire> BeforeSendHostCommit { get; set; }
    internal Action AfterSendHostCommit { get; set; }
    internal Action<DuelWire> BeforeSendGuestCommit { get; set; }
    internal Action AfterSendGuestCommit { get; set; }
    internal Action<int> OnHandshakeSendTimeout { get; set; }

    internal IPEndPoint BoundEndPoint { get { lock(gate) { return boundEndPoint; } } }
    internal int BoundPort { get { lock(gate) { return boundEndPoint == null ? 0 : boundEndPoint.Port; } } }
    internal int ActiveHandshakes { get { lock(gate) { return activeHandshakes; } } }
    internal bool HasReservedClient { get { lock(gate) { return reservedClient != null; } } }
    internal bool HasConnectedWire { get { lock(gate) { return connected != null; } } }
    internal int FailedHandshakes { get { return Thread.VolatileRead(ref failedHandshakes); } }
    internal int RejectedByRateLimit { get { return Thread.VolatileRead(ref rejectedByRateLimit); } }
    internal int GlobalCooldownTriggers { get { return Thread.VolatileRead(ref globalCooldownTriggers); } }
    internal int AdmissionsDuringGlobalCooldown { get { return Thread.VolatileRead(ref admissionsDuringGlobalCooldown); } }
    internal bool IsWaitingInAdmissionCooldown { get { return Thread.VolatileRead(ref waitingInAdmissionCooldown) > 0; } }
    internal int GlobalCooldownWaitChecks { get { return Thread.VolatileRead(ref globalCooldownWaitChecks); } }
    internal int AcceptShutdownInterruptions { get { return Thread.VolatileRead(ref acceptShutdownInterruptions); } }
    internal int GlobalCooldownDurationMs { get { return ComputeGlobalCooldownMs(baseBackoffMs,peerBlockMs,handshakeDeadlineMs); } }
    internal bool IsGlobalCooldownActive { get { lock(gate) { return GetElapsedMs() < globalCooldownUntilMs; } } }
    internal long GlobalCooldownRemainingMs
    {
        get
        {
            lock(gate) {
                long remaining=globalCooldownUntilMs-GetElapsedMs();
                return remaining>0 ? remaining : 0;
            }
        }
    }

    internal void NotifyClockAdvanced()
    {
        lock(gate) {
            Monitor.PulseAll(gate);
        }
    }

    private long GetElapsedMs()
    {
        Func<long> provider=ClockProvider;
        return provider!=null ? provider() : clock.ElapsedMilliseconds;
    }

    internal PrivateLobby(bool host,string address,string code,byte[] map)
        : this(host,address,code,map,TeamMatch.Port,DefaultMaxFailedHandshakes,
               DefaultBaseBackoffMs,DefaultPeerBlockMs,DefaultHandshakeDeadlineMs,
               DefaultGlobalBurstLimit,DefaultGlobalBurstWindowMs)
    {
    }

    internal PrivateLobby(bool host,string address,string code,byte[] map,
        int port,int maxFailedHandshakes,int baseBackoffMs,
        int peerBlockMs=DefaultPeerBlockMs,int handshakeDeadlineMs=DefaultHandshakeDeadlineMs,
        int globalBurstLimit=DefaultGlobalBurstLimit,int globalBurstWindowMs=DefaultGlobalBurstWindowMs)
    {
        if(map==null || map.Length!=32) throw new ArgumentException("Map SHA-256 hash must be 32 bytes.","map");
        if(port<0 || port>65535) throw new ArgumentOutOfRangeException("port");
        if(maxFailedHandshakes<1) throw new ArgumentOutOfRangeException("maxFailedHandshakes");
        if(baseBackoffMs<0) throw new ArgumentOutOfRangeException("baseBackoffMs");
        if(peerBlockMs<0) throw new ArgumentOutOfRangeException("peerBlockMs");
        if(handshakeDeadlineMs<1) throw new ArgumentOutOfRangeException("handshakeDeadlineMs");
        if(globalBurstLimit<1) throw new ArgumentOutOfRangeException("globalBurstLimit");
        if(globalBurstWindowMs<1) throw new ArgumentOutOfRangeException("globalBurstWindowMs");
        IsHost=host;
        endpoint=(address ?? "").Trim();
        Code=host ? GenerateInviteCode() : (code ?? "").Trim().ToLowerInvariant();
        mapHash=(byte[])map.Clone();
        this.port=port;
        this.maxFailedHandshakes=maxFailedHandshakes;
        this.baseBackoffMs=baseBackoffMs;
        this.peerBlockMs=peerBlockMs;
        this.handshakeDeadlineMs=handshakeDeadlineMs;
        this.globalBurstLimit=globalBurstLimit;
        this.globalBurstWindowMs=globalBurstWindowMs;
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

    // Global burst cooldown must remain both <= MaxBackoffMs and strictly below
    // handshakeDeadlineMs / 2.0 (largest integer is (handshakeDeadlineMs - 1) / 2).
    // Deadlines <= 2 ms cannot admit a positive cooldown strictly below half, so 0
    // skips arming a global cooldown while keeping per-IP backoff and quarantine active.
    internal static int ComputeGlobalCooldownMs(int baseBackoffMs,int peerBlockMs,int handshakeDeadlineMs)
    {
        if(handshakeDeadlineMs<=2) return 0;
        int strictlyBelowHalf=(handshakeDeadlineMs-1)/2;
        int ceiling=Math.Min(MaxBackoffMs,strictlyBelowHalf);
        int desired=Math.Max(Math.Max(0,baseBackoffMs),Math.Max(0,peerBlockMs));
        return Math.Min(desired,ceiling);
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes=new byte[length];
        using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return bytes;
    }

    private int RemainingDeadlineMs(long startMs)
    {
        long elapsed=GetElapsedMs()-startMs;
        long remaining=(long)handshakeDeadlineMs-elapsed;
        if(remaining<=0) throw new IOException("Lobby handshake deadline exceeded.");
        return remaining>int.MaxValue ? int.MaxValue : (int)remaining;
    }

    private static void WriteInt32LE(byte[] buffer,int offset,int value)
    {
        buffer[offset]=(byte)(value & 0xff);
        buffer[offset+1]=(byte)((value >> 8) & 0xff);
        buffer[offset+2]=(byte)((value >> 16) & 0xff);
        buffer[offset+3]=(byte)((value >> 24) & 0xff);
    }

    private static byte[] PackChallenge(int protocol,byte version,byte[] hostNonce)
    {
        var packet=new byte[5+hostNonce.Length];
        WriteInt32LE(packet,0,protocol);
        packet[4]=version;
        Buffer.BlockCopy(hostNonce,0,packet,5,hostNonce.Length);
        return packet;
    }

    private static byte[] PackClientAuth(int protocol,byte version,byte[] guestNonce,byte[] clientProof)
    {
        var packet=new byte[5+guestNonce.Length+clientProof.Length];
        WriteInt32LE(packet,0,protocol);
        packet[4]=version;
        Buffer.BlockCopy(guestNonce,0,packet,5,guestNonce.Length);
        Buffer.BlockCopy(clientProof,0,packet,5+guestNonce.Length,clientProof.Length);
        return packet;
    }

    private static byte[] PackServerAck(byte[] serverProof)
    {
        var packet=new byte[1+serverProof.Length];
        packet[0]=1;
        Buffer.BlockCopy(serverProof,0,packet,1,serverProof.Length);
        return packet;
    }

    private byte[] ReadExactWithDeadline(DuelWire wire,int count,long startMs)
    {
        if(count<0) throw new ArgumentOutOfRangeException("count");
        var buffer=new byte[count];
        Stream stream=wire.Input.BaseStream;
        int offset=0;
        wire.SetReadGuard(delegate { wire.Timeout(RemainingDeadlineMs(startMs)); });
        try {
            while(offset<count) {
                wire.Timeout(RemainingDeadlineMs(startMs));
                int n=stream.Read(buffer,offset,count-offset);
                if(n<=0) throw new EndOfStreamException("Unexpected end of stream during handshake.");
                offset+=n;
            }
        } finally {
            wire.SetReadGuard(null);
        }
        RemainingDeadlineMs(startMs);
        return buffer;
    }

    private int ReadInt32WithDeadline(DuelWire wire,long startMs)
    {
        byte[] b=ReadExactWithDeadline(wire,4,startMs);
        return b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);
    }

    private byte ReadByteWithDeadline(DuelWire wire,long startMs)
    {
        return ReadExactWithDeadline(wire,1,startMs)[0];
    }

    private bool ReadBooleanWithDeadline(DuelWire wire,long startMs)
    {
        return ReadByteWithDeadline(wire,startMs)!=0;
    }

    private void WriteBytesWithDeadline(DuelWire wire,long startMs,byte[] payload)
    {
        int remaining=RemainingDeadlineMs(startMs);
        wire.SetSendTimeout(remaining);
        Stream stream=wire.Output.BaseStream;
        try {
            stream.Write(payload,0,payload.Length);
            stream.Flush();
        } finally {
            Action<int> onTimeout=OnHandshakeSendTimeout;
            if(onTimeout!=null) onTimeout(remaining);
        }
        RemainingDeadlineMs(startMs);
    }

    private void TryWriteRejectWithDeadline(DuelWire wire,long startMs)
    {
        long remaining=(long)handshakeDeadlineMs-(GetElapsedMs()-startMs);
        if(remaining<=0) return;
        int timeout=remaining>int.MaxValue ? int.MaxValue : (int)remaining;
        wire.SetSendTimeout(timeout);
        Stream stream=wire.Output.BaseStream;
        try {
            stream.Write(RejectPacket,0,RejectPacket.Length);
            stream.Flush();
        } finally {
            Action<int> onTimeout=OnHandshakeSendTimeout;
            if(onTimeout!=null) onTimeout(timeout);
        }
    }

    private void SendAuthenticatedCommit(DuelWire wire,TcpClient client,long startMs,byte[] token,Action<DuelWire> beforeSendHook)
    {
        int appliedTimeout=0;
        wire.SetWriteGuard(delegate {
            lock(gate) {
                if(Closed || Ready || (IsHost && !ReferenceEquals(reservedClient,client)))
                    throw new ObjectDisposedException("PrivateLobby");
            }
            if(beforeSendHook!=null) beforeSendHook(wire);
            int remaining=RemainingDeadlineMs(startMs);
            wire.SetSendTimeout(remaining);
            appliedTimeout=remaining;
        });
        try {
            wire.Output.Write(token);
            wire.Output.Flush();
        } finally {
            wire.SetWriteGuard(null);
            if(appliedTimeout>0) {
                Action<int> onTimeout=OnHandshakeSendTimeout;
                if(onTimeout!=null) onTimeout(appliedTimeout);
            }
        }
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
            while(boundEndPoint==null && !Closed && !Ready) {
                int remaining=timeoutMs-(int)watch.ElapsedMilliseconds;
                if(remaining<=0) return false;
                Monitor.Wait(gate,remaining);
            }
            return boundEndPoint!=null && !Closed;
        }
    }

    internal bool WaitUntilRunExited(int timeoutMs)
    {
        var watch=Stopwatch.StartNew();
        lock(gate) {
            while(!runExited) {
                int remaining=timeoutMs-(int)watch.ElapsedMilliseconds;
                if(remaining<=0) return false;
                Monitor.Wait(gate,remaining);
            }
            return true;
        }
    }

    private bool IsTerminal()
    {
        lock(gate) { return Closed || Ready; }
    }

    internal void Begin()
    {
        var thread=new Thread(Run) {IsBackground=true,Name="Captain private lobby"};
        thread.Start();
    }

    private static void SafeClose(TcpClient client)
    {
        if(client==null) return;
        try { client.Close(); } catch { }
    }

    private static IPAddress GetRemoteAddress(TcpClient client)
    {
        try {
            var ep=client.Client!=null ? client.Client.RemoteEndPoint as IPEndPoint : null;
            return ep!=null ? ep.Address : IPAddress.None;
        } catch {
            return IPAddress.None;
        }
    }

    private void PrunePeersLocked(long now)
    {
        if(peerThrottles.Count<MaxTrackedPeers) return;
        var stale=new List<IPAddress>();
        IPAddress oldestKey=null;
        long oldestSeen=long.MaxValue;
        foreach(var pair in peerThrottles) {
            var state=pair.Value;
            if(state.Active) continue;
            bool expired=now>=state.BlockedUntilMs && now>=state.NextAllowedMs;
            if(expired) stale.Add(pair.Key);
            else if(state.LastSeenMs<oldestSeen) { oldestSeen=state.LastSeenMs; oldestKey=pair.Key; }
        }
        for(int i=0;i<stale.Count;i++) peerThrottles.Remove(stale[i]);
        if(peerThrottles.Count>=MaxTrackedPeers && oldestKey!=null) peerThrottles.Remove(oldestKey);
    }

    private bool IsPeerThrottledLocked(IPAddress remoteIp,long now)
    {
        PeerThrottle state;
        if(!peerThrottles.TryGetValue(remoteIp,out state)) return false;
        if(state.BlockedUntilMs>0 && now>=state.BlockedUntilMs) {
            state.Failures=0;
            state.BlockedUntilMs=0;
            state.NextAllowedMs=0;
        }
        return state.Active || now<state.BlockedUntilMs || now<state.NextAllowedMs;
    }

    // If a global burst cooldown started while AcceptTcpClient was blocked,
    // immediately reject already-throttled peers, but let a clean peer wait out
    // the bounded cooldown atomically before admission so an invited guest
    // retains a recoverable path.
    private bool WaitAndAdmitHostClient(TcpClient client,IPAddress remoteIp)
    {
        lock(gate) {
            if(Closed || Ready) return false;
            long now=GetElapsedMs();
            if(IsPeerThrottledLocked(remoteIp,now)) {
                Interlocked.Increment(ref rejectedByRateLimit);
                return false;
            }

            if(now<globalCooldownUntilMs) {
                Interlocked.Increment(ref admissionsDuringGlobalCooldown);
                Interlocked.Increment(ref waitingInAdmissionCooldown);
                pendingClients.Add(client);
                try {
                    WaitForGlobalCooldownLocked();
                } finally {
                    Interlocked.Decrement(ref waitingInAdmissionCooldown);
                    pendingClients.Remove(client);
                }
                if(Closed || Ready) return false;
                now=GetElapsedMs();
                if(IsPeerThrottledLocked(remoteIp,now)) {
                    Interlocked.Increment(ref rejectedByRateLimit);
                    return false;
                }
            }

            if(activeHandshakes>=DefaultMaxConcurrentHandshakes) {
                Interlocked.Increment(ref rejectedByRateLimit);
                return false;
            }

            PeerThrottle state;
            if(!peerThrottles.TryGetValue(remoteIp,out state)) {
                PrunePeersLocked(now);
                state=new PeerThrottle();
                peerThrottles[remoteIp]=state;
            }
            state.Active=true;
            state.LastSeenMs=now;
            activeHandshakes++;
            pendingClients.Add(client);
            return true;
        }
    }

    private void ReleaseHostClient(TcpClient client,IPAddress remoteIp,bool accepted,bool recordFailure)
    {
        lock(gate) {
            pendingClients.Remove(client);
            if(activeHandshakes>0) activeHandshakes--;
            long now=GetElapsedMs();
            PeerThrottle state;
            if(peerThrottles.TryGetValue(remoteIp,out state)) {
                state.Active=false;
                state.LastSeenMs=now;
            }
            if(!accepted && recordFailure && !Closed && !Ready) {
                Interlocked.Increment(ref failedHandshakes);
                if(state!=null) {
                    state.Failures++;
                    if(state.Failures>=maxFailedHandshakes) {
                        long until=now+peerBlockMs;
                        state.BlockedUntilMs=until;
                        state.NextAllowedMs=until;
                    } else {
                        int delay=ComputeBackoffMs(state.Failures,baseBackoffMs,MaxBackoffMs);
                        state.NextAllowedMs=now+delay;
                    }
                }
                if(now>=globalCooldownUntilMs) {
                    while(recentGlobalFailures.Count>0 && now-recentGlobalFailures.Peek()>=globalBurstWindowMs)
                        recentGlobalFailures.Dequeue();
                    recentGlobalFailures.Enqueue(now);
                    if(recentGlobalFailures.Count>=globalBurstLimit) {
                        recentGlobalFailures.Clear();
                        int cooldown=ComputeGlobalCooldownMs(baseBackoffMs,peerBlockMs,handshakeDeadlineMs);
                        if(cooldown>0) {
                            globalCooldownUntilMs=now+cooldown;
                            Interlocked.Increment(ref globalCooldownTriggers);
                        }
                    }
                }
            }
            Monitor.PulseAll(gate);
        }
    }

    private void WaitForGlobalCooldownLocked()
    {
        while(!Closed && !Ready) {
            long remaining=globalCooldownUntilMs-GetElapsedMs();
            if(remaining<=0) break;
            Interlocked.Increment(ref globalCooldownWaitChecks);
            if(ClockProvider!=null) Monitor.Wait(gate);
            else Monitor.Wait(gate,(int)Math.Min(remaining,int.MaxValue));
        }
    }

    private void WaitForGlobalCooldown()
    {
        lock(gate) {
            WaitForGlobalCooldownLocked();
        }
    }

    private void RunHostHandshake(TcpClient client,IPAddress remoteIp)
    {
        bool accepted=false, recordFailure=true;
        try {
            Action beforeWorker=BeforeHostWorkerHandshake;
            if(beforeWorker!=null) beforeWorker();
            accepted=Handshake(client,out recordFailure);
        }
        catch(IOException) { }
        catch(SocketException) { }
        catch(ObjectDisposedException) { }
        catch(InvalidOperationException) { }
        finally {
            ReleaseHostClient(client,remoteIp,accepted,recordFailure);
            if(!accepted) SafeClose(client);
        }
    }

    private void Run()
    {
        try {
            if(IsHost) {
                IPAddress bindAddress=ResolveBindAddress(endpoint);
                var service=new TcpListener(bindAddress,port);
                lock(gate) {
                    if(Closed) return;
                    listener=service;
                    service.Start(4);
                    boundEndPoint=(IPEndPoint)service.LocalEndpoint;
                    Status="Waiting for your friend on "+boundEndPoint.Address+":"+boundEndPoint.Port;
                    Monitor.PulseAll(gate);
                }
                int acceptErrors=0;
                while(!IsTerminal()) {
                    WaitForGlobalCooldown();
                    if(IsTerminal()) return;
                    TcpClient client;
                    try {
                        Action beforeAccept=BeforeAcceptTcpClient;
                        if(beforeAccept!=null) beforeAccept();
                        if(IsTerminal()) return;
                        client=service.AcceptTcpClient();
                        acceptErrors=0;
                    }
                    catch(SocketException) {
                        if(IsTerminal()) { Interlocked.Increment(ref acceptShutdownInterruptions); return; }
                        acceptErrors++;
                        WaitBackoff(ComputeBackoffMs(acceptErrors,baseBackoffMs,MaxBackoffMs));
                        continue;
                    }
                    catch(ObjectDisposedException) {
                        if(IsTerminal()) { Interlocked.Increment(ref acceptShutdownInterruptions); return; }
                        throw;
                    }
                    catch(InvalidOperationException) {
                        if(IsTerminal()) { Interlocked.Increment(ref acceptShutdownInterruptions); return; }
                        throw;
                    }

                    IPAddress remoteIp=GetRemoteAddress(client);
                    if(!WaitAndAdmitHostClient(client,remoteIp)) {
                        SafeClose(client);
                        continue;
                    }
                    var worker=new Thread((ThreadStart)delegate { RunHostHandshake(client,remoteIp); }) {
                        IsBackground=true,
                        Name="Captain lobby handshake"
                    };
                    try { worker.Start(); }
                    catch {
                        ReleaseHostClient(client,remoteIp,false,false);
                        SafeClose(client);
                    }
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
                if(!TrackGuest(client)) return;
                Status="Connecting to "+address+"…";
                var request=client.BeginConnect(address,port,null,null);
                using(var wait=request.AsyncWaitHandle) {
                    if(!wait.WaitOne(8000)) throw new IOException("Host unreachable. Check the address and private network.");
                }
                client.EndConnect(request);
                bool unused;
                if(!Handshake(client,out unused)) throw new IOException("Invite code, map or mod version differs.");
            }
        } catch(Exception e) {
            FailAndDispose(e.Message);
        } finally {
            lock(gate) {
                runExited=true;
                Monitor.PulseAll(gate);
            }
        }
    }

    private void WaitBackoff(int delayMs)
    {
        if(delayMs<=0) return;
        var watch=Stopwatch.StartNew();
        lock(gate) {
            while(!Closed && !Ready) {
                int remaining=delayMs-(int)watch.ElapsedMilliseconds;
                if(remaining<=0) break;
                Monitor.Wait(gate,remaining);
            }
        }
    }

    private bool TrackGuest(TcpClient client)
    {
        lock(gate) {
            if(Closed || Ready){SafeClose(client);return false;}
            pendingClients.Add(client);
            return true;
        }
    }

    private DuelWire TryCreateWire(TcpClient client)
    {
        lock(gate) {
            if(Closed || Ready || !pendingClients.Contains(client)) return null;
            return new DuelWire(client);
        }
    }

    private bool Handshake(TcpClient client,out bool recordFailure)
    {
        recordFailure=true;
        DuelWire wire=TryCreateWire(client);
        if(wire==null) {
            recordFailure=false;
            return false;
        }
        long handshakeStartMs=GetElapsedMs();
        byte[] secret=Encoding.ASCII.GetBytes(Code);
        byte[] hostNonce=null, guestNonce=null, hostToGuestKey=null, guestToHostKey=null;
        bool handedOff=false, reserved=false;
        try {
            int initialBudget=RemainingDeadlineMs(handshakeStartMs);
            wire.Timeout(initialBudget);
            wire.SetSendTimeout(initialBudget);
            if(IsHost) {
                hostNonce=RandomBytes(NonceSize);
                WriteBytesWithDeadline(wire,handshakeStartMs,
                    PackChallenge(TeamMatch.Protocol,HandshakeVersion,hostNonce));

                int clientProtocol=ReadInt32WithDeadline(wire,handshakeStartMs);
                byte clientVersion=ReadByteWithDeadline(wire,handshakeStartMs);
                guestNonce=ReadExactWithDeadline(wire,NonceSize,handshakeStartMs);
                byte[] clientProof=ReadExactWithDeadline(wire,DuelWire.MacSize,handshakeStartMs);

                byte[] expectedClientProof=ComputeTranscriptMac(
                    secret,ClientAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                bool proofOk=DuelWire.ConstantTimeEquals(clientProof,expectedClientProof);
                bool ok=(clientProtocol==TeamMatch.Protocol) & (clientVersion==HandshakeVersion) & proofOk;
                if(!ok) {
                    TryWriteRejectWithDeadline(wire,handshakeStartMs);
                    return false;
                }
                // Reserve the single match connection BEFORE acknowledging success so two
                // concurrent valid guests can never both receive true + serverProof.
                RemainingDeadlineMs(handshakeStartMs);
                bool expiredBeforeReserve=false;
                lock(gate) {
                    if(GetElapsedMs()-handshakeStartMs>=handshakeDeadlineMs) {
                        expiredBeforeReserve=true;
                    } else if(!Closed && !Ready && reservedClient==null) {
                        reservedClient=client;
                        reserved=true;
                    }
                }
                if(expiredBeforeReserve) throw new IOException("Lobby handshake deadline exceeded.");
                if(!reserved) {
                    recordFailure=false;
                    TryWriteRejectWithDeadline(wire,handshakeStartMs);
                    return false;
                }
                var ackHook=BeforeSendServerAck;
                if(ackHook!=null) ackHook();

                byte[] serverProof=ComputeTranscriptMac(
                    secret,ServerAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                hostToGuestKey=ComputeTranscriptMac(
                    secret,HostToGuestKeyLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                guestToHostKey=ComputeTranscriptMac(
                    secret,GuestToHostKeyLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                WriteBytesWithDeadline(wire,handshakeStartMs,PackServerAck(serverProof));
                wire.EnableAuthentication(hostToGuestKey,guestToHostKey);

                var handoffHook=BeforeFinalHandoff;
                if(handoffHook!=null) handoffHook();

                // Keep reservedClient and keep the listener active through HostCommit send AND
                // while awaiting the guest's authenticated GuestCommitToken (seq 0 under
                // guestToHostKey). If the guest expires or drops before confirming, the host
                // never retires the listener, releases reservedClient, reports the incomplete
                // handshake in Status, and remains open for retry.
                SendAuthenticatedCommit(wire,client,handshakeStartMs,HostCommitToken,BeforeSendHostCommit);
                var afterCommitHook=AfterSendHostCommit;
                if(afterCommitHook!=null) afterCommitHook();

                byte[] guestCommit=ReadExactWithDeadline(wire,GuestCommitToken.Length,handshakeStartMs);
                if(!DuelWire.ConstantTimeEquals(guestCommit,GuestCommitToken)) return false;
            } else {
                int hostProtocol=ReadInt32WithDeadline(wire,handshakeStartMs);
                byte hostVersion=ReadByteWithDeadline(wire,handshakeStartMs);
                hostNonce=ReadExactWithDeadline(wire,NonceSize,handshakeStartMs);
                if(hostProtocol!=TeamMatch.Protocol || hostVersion!=HandshakeVersion) return false;

                guestNonce=RandomBytes(NonceSize);
                byte[] clientProof=ComputeTranscriptMac(
                    secret,ClientAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                var clientAuthHook=BeforeSendClientAuth;
                if(clientAuthHook!=null) clientAuthHook();
                WriteBytesWithDeadline(wire,handshakeStartMs,
                    PackClientAuth(TeamMatch.Protocol,HandshakeVersion,guestNonce,clientProof));

                if(!ReadBooleanWithDeadline(wire,handshakeStartMs)) return false;
                byte[] serverProof=ReadExactWithDeadline(wire,DuelWire.MacSize,handshakeStartMs);
                byte[] expectedServerProof=ComputeTranscriptMac(
                    secret,ServerAuthLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                if(!DuelWire.ConstantTimeEquals(serverProof,expectedServerProof)) return false;

                hostToGuestKey=ComputeTranscriptMac(
                    secret,HostToGuestKeyLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                guestToHostKey=ComputeTranscriptMac(
                    secret,GuestToHostKeyLabel,TeamMatch.Protocol,HandshakeVersion,mapHash,hostNonce,guestNonce);
                wire.EnableAuthentication(guestToHostKey,hostToGuestKey);

                // Guest must authenticate the host's commitment frame (seq 0 under hostToGuestKey),
                // verify its remaining deadline after ownership checks right before inner.Write,
                // and emit GuestCommitToken (seq 0 under guestToHostKey) before publishing Ready.
                byte[] commit=ReadExactWithDeadline(wire,HostCommitToken.Length,handshakeStartMs);
                if(!DuelWire.ConstantTimeEquals(commit,HostCommitToken)) return false;

                var handoffHook=BeforeFinalHandoff;
                if(handoffHook!=null) handoffHook();

                SendAuthenticatedCommit(wire,client,handshakeStartMs,GuestCommitToken,BeforeSendGuestCommit);
                var afterGuestCommitHook=AfterSendGuestCommit;
                if(afterGuestCommitHook!=null) afterGuestCommitHook();
            }

            lock(gate) {
                if(Closed || Ready || (IsHost && !ReferenceEquals(reservedClient,client))) {
                    return false;
                }
                // On the host, enforce the elapsed deadline right up to publication: if the host
                // clock expired before committing, fail closed without retiring the listener so
                // the guest sees EOF immediately and the host stays open for retry.
                // On the guest, inner.Write(GuestCommitToken) has already succeeded under the
                // remaining-budget SendTimeout enforced right before inner.Write (after gate check),
                // so completing handoff (unless externally Closed) stays mutually consistent with
                // an accepting host rather than stranding the host after GuestCommitToken is sent.
                if(IsHost && GetElapsedMs()-handshakeStartMs>=handshakeDeadlineMs) {
                    throw new IOException("Lobby handshake deadline exceeded.");
                }
                if(IsHost) reservedClient=null;
                wire.Timeout(30000);
                wire.SetSendTimeout(8000);
                connected=wire;
                handedOff=true;
                recordFailure=false;
                Status="Friend connected. Loading Border Patrol…";
                Ready=true;
                TcpListener toStop=listener;
                listener=null;
                pendingClients.Remove(client);
                var toClose=new List<TcpClient>(pendingClients);
                pendingClients.Clear();
                if(toStop!=null){try { toStop.Stop(); } catch { }}
                for(int i=0;i<toClose.Count;i++) SafeClose(toClose[i]);
                Monitor.PulseAll(gate);
                return true;
            }
        } finally {
            if(reserved && !handedOff) {
                lock(gate) {
                    if(ReferenceEquals(reservedClient,client)) {
                        reservedClient=null;
                        if(!Closed && !Ready && boundEndPoint!=null) {
                            Status="Guest handshake did not complete. Waiting for your friend on "+
                                boundEndPoint.Address+":"+boundEndPoint.Port;
                        }
                        Monitor.PulseAll(gate);
                    }
                }
            }
            Array.Clear(secret,0,secret.Length);
            if(hostToGuestKey!=null) Array.Clear(hostToGuestKey,0,hostToGuestKey.Length);
            if(guestToHostKey!=null) Array.Clear(guestToHostKey,0,guestToHostKey.Length);
            if(!handedOff) wire.Dispose();
        }
    }

    private void FailAndDispose(string message)
    {
        lock(gate) {
            if(Closed || Ready) return;
            Status=message;
            DisposeLocked();
        }
    }

    private void DisposeLocked()
    {
        Closed=true;
        reservedClient=null;
        if(listener!=null){try { listener.Stop(); } catch { } listener=null;}
        foreach(var pending in pendingClients) SafeClose(pending);
        pendingClients.Clear();
        if(connected!=null){connected.Dispose();connected=null;}
        Monitor.PulseAll(gate);
    }

    internal DuelWire Take()
    {
        lock(gate) {
            var wire=connected;
            connected=null;
            reservedClient=null;
            foreach(var pending in pendingClients) SafeClose(pending);
            pendingClients.Clear();
            Closed=true;
            Monitor.PulseAll(gate);
            return wire;
        }
    }

    public void Dispose()
    {
        lock(gate) {
            DisposeLocked();
        }
    }
}
