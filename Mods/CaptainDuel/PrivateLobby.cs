using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// The lobby owns sockets until the main thread takes one for a match.
internal sealed class PrivateLobby : IDisposable
{
    internal volatile bool Ready, Closed;
    internal volatile string Status="";
    internal readonly bool IsHost;
    internal readonly string Code;
    private readonly object gate=new object();
    private TcpListener listener;
    private TcpClient connecting;
    private DuelWire connected;
    private readonly byte[] mapHash;
    private readonly string endpoint;

    internal PrivateLobby(bool host,string address,string code,byte[] map)
    {
        IsHost=host;
        endpoint=address.Trim();
        Code=host ? Guid.NewGuid().ToString("N").Substring(0,12) : code.Trim().ToLowerInvariant();
        mapHash=map;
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
                var service=new TcpListener(IPAddress.Any,TeamMatch.Port);
                lock(gate) {
                    if(Closed)return;
                    listener=service;
                    service.Start(4);
                }
                Status="Waiting for your friend on port "+TeamMatch.Port;
                while(!Closed) {
                    var client=service.AcceptTcpClient();
                    if(!Track(client)) return;
                    try { if(Handshake(client)) return; }
                    catch(IOException) { }
                    finally {if(!Ready)client.Close();}
                }
            } else {
                IPAddress address;
                if(!IPAddress.TryParse(endpoint,out address) || address.AddressFamily!=AddressFamily.InterNetwork)
                    throw new IOException("Enter the host's LAN or VPN IPv4 address.");
                if(Code.Length!=12) throw new IOException("Enter the 12-character invite code.");
                var client=new TcpClient(AddressFamily.InterNetwork);
                if(!Track(client))return;
                Status="Connecting to "+address+"…";
                var request=client.BeginConnect(address,TeamMatch.Port,null,null);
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
    private bool Track(TcpClient client)
    {
        lock(gate) {
            if(Closed){client.Close();return false;}
            connecting=client;
            return true;
        }
    }
    private bool Handshake(TcpClient client)
    {
        var wire=new DuelWire(client);
        wire.Timeout(6000);
        byte[] code=System.Text.Encoding.ASCII.GetBytes(Code);
        if(IsHost) {
            bool ok=wire.Input.ReadInt32()==TeamMatch.Protocol &&
                wire.Input.ReadBytes(12).SequenceEqual(code) && wire.Input.ReadBytes(32).SequenceEqual(mapHash);
            wire.Output.Write(ok); wire.Output.Flush();
            if(!ok)return false;
        } else {
            wire.Output.Write(TeamMatch.Protocol);
            wire.Output.Write(code);
            wire.Output.Write(mapHash);
            wire.Output.Flush();
            if(!wire.Input.ReadBoolean()) return false;
        }
        lock(gate) {
            if(Closed){wire.Dispose();return false;}
            if(listener!=null){listener.Stop();listener=null;}
            wire.Timeout(30000);
            connected=wire;
            Status="Friend connected. Loading Border Patrol…";
            Ready=true;
            return true;
        }
    }
    internal DuelWire Take()
    {
        lock(gate) {
            var wire=connected;
            connected=null;
            connecting=null;
            Closed=true;
            return wire;
        }
    }
    public void Dispose()
    {
        lock(gate) {
            Closed=true;
            if(listener!=null)listener.Stop();
            if(connecting!=null)connecting.Close();
            connected=null;
        }
    }
}
