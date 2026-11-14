using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Steamworks;

// Steam reliable messages retain ordering per sender. The lobby is left by the
// normal game-start handshake, so retain its verified IDs for this match only.
internal sealed class SteamOrders
{
    private const int Channel=13828, Header=29, Chunk=48*1024;
    private readonly byte[] match;
    private readonly Dictionary<int,CSteamID> peers;
    private readonly Dictionary<ulong,int> seats;
    private readonly Dictionary<int,Queue<byte[]>> inbox=new Dictionary<int,Queue<byte[]>>();
    private readonly int local,host;
    private readonly IntPtr[] messages=new IntPtr[16];
    internal int Frame;
    internal volatile bool Closed;
    internal SteamOrders(Guid id,Dictionary<int,CSteamID> peers,int local,int host)
    {
        match=id.ToByteArray();this.peers=peers;this.local=local;this.host=host;
        seats=peers.ToDictionary(p=>p.Value.m_SteamID,p=>p.Key);
        foreach(int s in peers.Keys) inbox[s]=new Queue<byte[]>();
    }
    internal unsafe void Send(int seat,byte type,byte[] data)
    {
        if(data.Length<1 || data.Length>LobbyFrames.MaxMessage) throw new InvalidDataException("Invalid outgoing Captain packet.");
        var id=new SteamNetworkingIdentity();id.SetSteamID(peers[seat]);
        for(int pos=0;pos<data.Length;pos+=Chunk) {
            int n=Math.Min(Chunk,data.Length-pos);
            byte[] part=new byte[Header+n];
            Buffer.BlockCopy(match,0,part,0,16);
            Buffer.BlockCopy(BitConverter.GetBytes(Frame),0,part,16,4);part[20]=type;
            Buffer.BlockCopy(BitConverter.GetBytes(data.Length),0,part,21,4);
            Buffer.BlockCopy(BitConverter.GetBytes(pos),0,part,25,4);
            Buffer.BlockCopy(data,pos,part,Header,n);
            fixed(byte* p=part) {
                var result=SteamNetworkingMessages.SendMessageToUser(ref id,(IntPtr)p,(uint)part.Length,40,Channel);
                if(result!=EResult.k_EResultOK) throw new IOException("Steam could not send Captain orders ("+result+").");
            }
        }
    }
    private void Pump()
    {
        int count=SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel,messages,messages.Length);
        if(count<=0) {Thread.Sleep(1);return;}
        try {
            for(int i=0;i<count;i++) {
                var message=(SteamNetworkingMessage_t)Marshal.PtrToStructure(messages[i],typeof(SteamNetworkingMessage_t));
                int seat;
                if(!seats.TryGetValue(message.m_identityPeer.GetSteamID().m_SteamID,out seat) || seat==local ||
                    (local!=host && seat!=host) || message.m_cbSize<=Header || message.m_cbSize>Header+Chunk) continue;
                var bytes=new byte[message.m_cbSize];Marshal.Copy(message.m_pData,bytes,0,bytes.Length);
                bool current=true;
                for(int k=0;k<match.Length;k++) if(bytes[k]!=match[k]) {current=false;break;}
                if(!current) continue;
                if(inbox[seat].Count>=256) throw new IOException("Steam Captain command queue overflow.");
                inbox[seat].Enqueue(bytes);
            }
        } finally { for(int i=0;i<count;i++) SteamNetworkingMessage_t.Release(messages[i]); }
    }
    internal byte[] Receive(int seat,byte type)
    {
        var timer=Stopwatch.StartNew();
        byte[] result=null; int offset=0;
        do {
            while(inbox[seat].Count==0) {
                if(Closed || timer.ElapsedMilliseconds>20000) throw new IOException("Lost contact with Steam seat "+seat+".");
                Pump();
            }
            byte[] part=inbox[seat].Dequeue();
            int total=BitConverter.ToInt32(part,21),size=part.Length-Header;
            if(BitConverter.ToInt32(part,16)!=Frame || part[20]!=type || total<=0 || total>LobbyFrames.MaxMessage ||
                (result!=null && result.Length!=total) || BitConverter.ToInt32(part,25)!=offset ||
                size!=Math.Min(Chunk,total-offset))
                throw new InvalidDataException("Unexpected Steam Captain command sequence.");
            if(result==null) result=new byte[total];
            Buffer.BlockCopy(part,Header,result,offset,size);offset+=size;
        } while(offset<result.Length);
        return result;
    }
}
