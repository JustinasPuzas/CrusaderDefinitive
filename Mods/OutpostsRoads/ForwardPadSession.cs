using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Crusader.Game;
using Crusader.Online;
using E = EngineInterface;

// Private test transport for two real local native seats. One active builder
// per fresh pair. The other replica receives native chores and observes.
internal sealed unsafe class ForwardPadSession : IDisposable
{
    private readonly TcpClient socket;
    private readonly BinaryReader reader;
    private readonly BinaryWriter writer;
    private readonly int seat;
    private readonly short[] tiles = new short[14700000];
    private readonly byte[] radar = new byte[4 * 802 * 802];
    private readonly byte[] state = new byte[3000000];
    private readonly byte[] chores = new byte[1000000];
    private readonly int[] selected = new int[20000];

    internal ForwardPadSession(int seat, int actingSeat, string work, int port)
    {
        this.seat = seat;
        socket = seat == 1 ? Accept(work) : new TcpClient(AddressFamily.InterNetwork);
        try {
            if (seat == 2) socket.Connect(IPAddress.Loopback, port);
            socket.NoDelay = true;
            socket.ReceiveTimeout = 20000;
            socket.SendTimeout = 20000;
            reader = new BinaryReader(socket.GetStream());
            writer = new BinaryWriter(socket.GetStream());
            writer.Write(seat);
            writer.Write(actingSeat);
            writer.Flush();
            if (reader.ReadInt32() != 3 - seat || reader.ReadInt32() != actingSeat)
                throw new InvalidDataException("Mismatched forward-pad peers.");
        }
        catch {
            socket.Close();
            throw;
        }
    }

    private static TcpClient Accept(string work)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        try {
            File.WriteAllText(Path.Combine(work, "loopback-port.txt"), ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
            return listener.AcceptTcpClient();
        }
        finally { listener.Stop(); }
    }

    internal int Frame { get; private set; }
    internal int Clock { get; private set; }
    internal bool Done { get; private set; }

    internal void Step(bool finish = false)
    {
        if (Done) throw new InvalidOperationException("The forward-pad pair has finished.");
        Frame++;
        fixed (short* t = tiles)
        fixed (byte* r = radar, s = state, c = chores)
        fixed (int* units = selected) {
            E.DLL_RunTick(t, r, false, -1, -1, false, false, false, s, false,
                false, false, false, false, false, false, false, 0, 0, 32, 32,
                128, 128, 1, 1, false, false, 400, 400, c, units,
                false, -1, -1, 0, 32, 0, 32);
            Clock = ((E.PlayStateReturnData*)s)->game_time;
        }
        byte[] outgoing = OrderBatch.Pack(chores);
        if (seat == 1) Send(finish, outgoing);
        int peerFrame = reader.ReadInt32(), peerClock = reader.ReadInt32();
        bool peerFinish = reader.ReadBoolean();
        int count = reader.ReadInt32();
        if (peerFrame != Frame || Math.Abs((long)peerClock - Clock) > 64 ||
            count < 0 || count > OrderBatch.MaxBytes)
            throw new InvalidDataException("Invalid peer frame at " + Frame + ", clocks " + Clock + "/" + peerClock);
        byte[] incoming = reader.ReadBytes(count);
        if (incoming.Length != count) throw new EndOfStreamException("Incomplete native order batch.");
        if (seat == 2) Send(finish, outgoing);
        OrderBatch.Apply(incoming, 3 - seat, seat);
        Done = finish || peerFinish;
    }

    private void Send(bool finish, byte[] orders)
    {
        writer.Write(Frame);
        writer.Write(Clock);
        writer.Write(finish);
        writer.Write(orders.Length);
        writer.Write(orders);
        writer.Flush();
    }

    internal PlayerEconomy Economy()
    {
        fixed (byte* s = state) return new PlayerEconomy((E.PlayStateReturnData*)s);
    }

    internal void ReadTradeInfo(out bool gotMarket, out int stoneBuyCost, out int stoneBuyAmount, out int startingGoodsLevel)
    {
        fixed (byte* s = state) {
            var hud = (E.PlayStateReturnData*)s;
            gotMarket = hud->gotMarket != 0;
            stoneBuyCost = hud->trade_buy_costs[(int)Enums.Goods.STORED_STONE_BLOCKS];
            stoneBuyAmount = hud->trade_buy_amounts[(int)Enums.Goods.STORED_STONE_BLOCKS];
            startingGoodsLevel = hud->starting_goods_level;
        }
    }

    public void Dispose()
    {
        socket.Close();
    }
}
