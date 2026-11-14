using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Crusader.Game;
using Crusader.Online;
using E=EngineInterface;

namespace MarchMarshal
{
    internal static class PrivateRules
    {
        internal const int Port=37283, Version=0x4D415201, Peace=10;
        internal const string Map="Border Patrol";
        internal static readonly string[] Names={"","Host","The March Marshal","Ally"};
        internal static void Prepare(string data,string saves,int seat)
        {
            string assets=Path.Combine(data,"StreamingAssets");
            E.sendPath(assets,Path.Combine(saves,"marshal-auto.sav"),saves);
            GameBuild.EnsureSupported();
            var setup=E.initMultiplayerGame(false,new byte[0]);
            setup.starting_gamespeed=40;setup.starting_goods_level=1;setup.fairness=3;
            setup.peacetime=Peace;setup.advanced_skirmish_options=1;setup.advopt_pre_build=0;setup.advopt_enemy_hps=1;setup.autosave=0;
            for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<3?i:-10;
            E.setMultiplayerStartingData(setup); E.GameAction(Enums.GameActionCommand.MPConfig,40,0);
            E.InitAIVLoading();
            for(int i=1;i<=3;i++) E.RegisterMPPlayer(i,Names[i],i==2?2:1,i==seat,-1);
            E.DLL_SetMPRandSeed(1234);
        }
        internal static string PathToMap(string data){return Path.Combine(data,"StreamingAssets","Maps",Map+".map");}
        internal static void Check(E.LoadMapReturnData m,int seat) {
            if(m.mapSize!=400 || m.playerID!=seat || m.computer_register0!=0 || m.computer_register1!=0 || m.computer_register2!=0)
                throw new InvalidDataException("Unexpected private match roster.");
        }
        internal static void Start(int seed){E.SetMPRandSeed(seed);E.DLL_StartMultiplayerGameSynced();}
    }

    internal sealed class Link : IDisposable
    {
        private readonly TcpClient client;
        internal readonly BinaryWriter W;
        internal readonly BinaryReader R;
        internal Link(TcpClient client) {
            this.client=client;client.NoDelay=true;client.ReceiveTimeout=20000;client.SendTimeout=10000;
            W=new BinaryWriter(client.GetStream());R=new BinaryReader(client.GetStream());
        }
        internal static Link Connect(string host,int port) {
            var client=new TcpClient(AddressFamily.InterNetwork);
            try {
                var request=client.BeginConnect(host,port,null,null);
                using(var wait=request.AsyncWaitHandle)
                    if(!wait.WaitOne(8000))throw new IOException("Host unreachable.");
                client.EndConnect(request);return new Link(client);
            } catch {client.Close(); throw;}
        }
        internal byte[] Bytes(int size) {
            byte[] payload=R.ReadBytes(size);
            if(payload.Length!=size)throw new EndOfStreamException();
            return payload;
        }
        private byte[] ReadBatch() {
            int count=R.ReadInt32();
            if(count<0 || count>OrderBatch.MaxBytes) throw new InvalidDataException("Invalid order length.");
            byte[] b=Bytes(count); OrderBatch.Validate(b);return b;
        }
        private void WriteBatch(byte[] b){W.Write(b.Length);W.Write(b);}
        internal byte ReadFlags(){byte f=R.ReadByte();if(f>7)throw new InvalidDataException("Invalid frame flags.");return f;}
        internal void SendFlags(byte f){W.Write(f);W.Flush();}
        internal static uint Fingerprint(Battlefield board) {
            uint h=2166136261;
            foreach(var b in board.Buildings())
                foreach(int x in new[]{b.Id,b.Owner,b.Type,b.X,b.Y,b.Health})h=unchecked((h^(uint)x)*16777619);
            foreach(var u in board.Army(true))
                foreach(int x in new[]{u.Id,(int)u.Serial,u.Owner,u.Type,u.X,u.Y})h=unchecked((h^(uint)x)*16777619);
            return h;
        }
        private byte[] ReadFrame(int clock,uint hash,bool audit) {
            int other=R.ReadInt32();
            if(audit && (R.ReadUInt32()!=hash || clock!=other))throw new InvalidDataException("Battlefields diverged at clock "+clock+".");
            return ReadBatch();
        }
        internal void ClientFrame(int seat,int clock,Battlefield board,byte[] orders,byte flags) {
            W.Write(clock);if((flags&4)!=0)W.Write(Fingerprint(board));WriteBatch(OrderBatch.Pack(orders));W.Flush();
            byte[] host=ReadBatch(), other=ReadBatch();
            OrderBatch.Apply(host,1,seat);OrderBatch.Apply(other,5-seat,seat);
        }
        internal static void HostFrame(Link bot,Link ally,int clock,Battlefield board,byte[] orders,byte flags) {
            bot.SendFlags(flags);ally.SendFlags(flags);
            bool audit=(flags&4)!=0;uint hash=audit?Fingerprint(board):0;
            byte[] ours=OrderBatch.Pack(orders), b=bot.ReadFrame(clock,hash,audit), g=ally.ReadFrame(clock,hash,audit);
            bot.WriteBatch(ours);bot.WriteBatch(g);bot.W.Flush();
            ally.WriteBatch(ours);ally.WriteBatch(b);ally.W.Flush();
            OrderBatch.Apply(b,2,1);OrderBatch.Apply(g,3,1);
        }
        public void Dispose(){client.Close();}
    }
}
