using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Keep the real order codec and TCP implementation. No game module or native save is loaded.
internal static class WideRuntime { internal const int Width = 1600; }
internal sealed class CoopCheckpoint
{
    internal int EndFrame = 0;
    internal string Id = "";
    internal static CoopCheckpoint Read(string path, string map) { throw new NotSupportedException(); }
}
internal sealed class Battlefield
{
    internal sealed class Item { public int Id, Owner, Type, X, Y, Health, Serial; }
    internal Item[] Buildings() { throw new NotSupportedException(); }
    internal Item[] Army(bool all) { throw new NotSupportedException(); }
}

internal static class WideCoopChecks
{
    private sealed class HostLog : StringWriter
    {
        internal readonly ManualResetEvent Listening = new ManualResetEvent(false);
        public override void WriteLine(string line)
        {
            if (line == "Waiting for your ally.") Listening.Set();
        }
    }

    private static void Configure(string folder, int seat, int port, string code)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "coop.txt"), new[] {
            seat.ToString(), "127.0.0.1", port.ToString(), code, "new", "127.0.0.1"
        });
        File.WriteAllText(Path.Combine(folder, "seed.txt"), "42");
        File.WriteAllText(Path.Combine(folder, "wide-runtime.bin"), "test plan");
        File.WriteAllText(Path.Combine(folder, "lords.txt"), "");
        File.WriteAllText(Path.Combine(folder, "save-path.txt"), "unused.sav");
    }

    // A loopback stand-in for the Steam bridge with the published wire layout.
    private static void CheckSteamBridge(string folder)
    {
        const int protocol = 0x534B4301;
        string token = PrivateLobby.GenerateInviteCode(), ticket = PrivateLobby.GenerateInviteCode();
        var bridge = new TcpListener(IPAddress.Loopback, 0);
        bridge.Start();
        try {
            int port = ((IPEndPoint)bridge.LocalEndpoint).Port;
            Configure(folder, 2, port, token);
            File.WriteAllLines(Path.Combine(folder, "coop.txt"), new[] {
                "2", "127.0.0.1", port.ToString(), token, "new", ticket, "steam"
            });
            byte[] map = { 10, 20, 30 };
            File.WriteAllBytes(Path.Combine(folder, "coop.map"), map);
            var guest = Task.Factory.StartNew(() => WideCoop.Connect(folder));
            using (var socket = bridge.AcceptTcpClient())
            using (var sha = SHA256.Create()) {
                socket.ReceiveTimeout = 5000;
                var r = new BinaryReader(socket.GetStream());
                var w = new BinaryWriter(socket.GetStream());
                byte[] planHash = sha.ComputeHash(Encoding.ASCII.GetBytes("test plan"));
                if (Encoding.ASCII.GetString(r.ReadBytes(32)) != ticket || r.ReadInt32() != protocol ||
                    Encoding.ASCII.GetString(r.ReadBytes(32)) != token || r.ReadInt32() != protocol ||
                    r.ReadInt32() != 1600 || r.ReadInt32() != 42 || !r.ReadBytes(32).SequenceEqual(planHash))
                    throw new Exception("Steam ticket or match header changed");
                w.Write(protocol); w.Write(1600); w.Write(42); w.Write(planHash); w.Write(false);
                byte[] mapHash = sha.ComputeHash(map);
                if (!r.ReadBytes(32).SequenceEqual(mapHash)) throw new Exception("Steam map hash differs");
                w.Write(mapHash); w.Write(new byte[16]);
                using (var link = guest.Result) {
                    if (!File.ReadAllBytes(Path.Combine(folder, "six-keeps.map")).SequenceEqual(map))
                        throw new Exception("Local Steam map missing");
                }
            }
        } finally { bridge.Stop(); }
    }

    public static void Main(string[] args)
    {
        var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        string host = Path.Combine(args[0], "host"), guest = Path.Combine(args[0], "guest");
        string code = PrivateLobby.GenerateInviteCode();
        Configure(host, 1, port, code);
        Configure(guest, 2, port, PrivateLobby.GenerateInviteCode());
        var map = new byte[2 * DuelWire.MaxFramePayload + 17];
        new Random(42).NextBytes(map);
        File.WriteAllBytes(Path.Combine(host, "coop.map"), map);

        var log = new HostLog();
        var output = Console.Out;
        Console.SetOut(log);
        var waiting = Task.Factory.StartNew(() => WideCoop.Connect(host));
        if (!log.Listening.WaitOne(5000)) throw new Exception("Host did not bind");
        Console.SetOut(output);
        try {
            using (WideCoop.Connect(guest)) throw new Exception("Accepted mismatched invite");
        } catch (IOException) { }
        if (File.Exists(Path.Combine(guest, "six-keeps.map")) || waiting.IsCompleted)
            throw new Exception("Bad invite received the map or ended the host lobby");

        Configure(guest, 2, port, code);
        // Wait for the host's per-IP cooldown to expire, with a bounded retry window.
        WideCoop ally = null;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (ally == null) {
            try { ally = WideCoop.Connect(guest); }
            catch (IOException) {
                if (waiting.IsCompleted || timer.ElapsedMilliseconds > 4000) throw;
                Thread.Sleep(50);
            }
        }
        using (ally)
        using (var owner = waiting.Result) {
            if (!map.SequenceEqual(File.ReadAllBytes(Path.Combine(guest, "six-keeps.map"))))
                throw new Exception("Multi-frame map differs");
            if (owner.CheckpointId(1) != ally.CheckpointId(1)) throw new Exception("Different session IDs");
            var orders = new byte[DuelWire.MaxFramePayload + 32];
            BitConverter.GetBytes(orders.Length - 9).CopyTo(orders, 0);
            BitConverter.GetBytes(-1).CopyTo(orders, orders.Length - 4);
            var exchange = Task.Factory.StartNew(() => owner.Exchange(orders, 1));
            ally.Exchange(orders, 1);
            exchange.Wait();
            if (owner.Frame != 1 || ally.Frame != 1) throw new Exception("Order exchange failed");
        }
        CheckSteamBridge(Path.Combine(args[0], "steam"));
        Console.WriteLine("PASS: WideCoop bad invite recovery, multi-frame map and order exchange, Steam bridge layout.");
    }
}
