using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Steamworks;

// The child uses a local stream. All traffic between PCs uses the Steam connection
// selected by the authenticated lobby owner. Steam preserves reliable message order.
public sealed class SteamWideBridge : IDisposable
{
    const int Chunk = 32 * 1024;
    readonly TcpListener listener;
    readonly string ticket;
    readonly HSteamNetConnection connection;
    Thread thread;
    TcpClient local;
    volatile bool closing;
    public volatile string Failure;
    public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
    public string Ticket { get { return ticket; } }

    public SteamWideBridge(HSteamNetConnection connection)
    {
        this.connection = connection;
        ticket = Guid.NewGuid().ToString("N");
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        thread = new Thread(Run) { IsBackground = true, Name = "Six Keeps Steam" };
        thread.Start();
    }

    void Run()
    {
        try {
            using (var client = listener.AcceptTcpClient()) {
                local = client;
                if (closing) return;
                client.NoDelay = true;
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                var stream = client.GetStream();
                using (var reader = new BinaryReader(stream, Encoding.ASCII, true))
                    if (!reader.ReadBytes(32).SequenceEqual(Encoding.ASCII.GetBytes(ticket)))
                        throw new IOException("The local match did not supply its ticket.");
                listener.Stop();
                var pointers = new IntPtr[16];
                byte[] buffer = new byte[Chunk];
                int pending = 0;
                while (!closing) {
                    bool progress = false;
                    if (pending == 0 && client.Client.Poll(0, SelectMode.SelectRead)) {
                        pending = stream.Read(buffer, 0, buffer.Length);
                        if (pending == 0) break;
                    }
                    if (pending > 0) {
                        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                        EResult result;
                        long number;
                        try { result = SteamNetworkingSockets.SendMessageToConnection(connection, pin.AddrOfPinnedObject(),
                                    (uint)pending, Constants.k_nSteamNetworkingSend_ReliableNoNagle, out number); }
                        finally { pin.Free(); }
                        if (result == EResult.k_EResultOK) { pending = 0; progress = true; }
                        else if (result != EResult.k_EResultLimitExceeded) throw new IOException("Steam send failed: " + result);
                    }
                    int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(connection, pointers, pointers.Length);
                    if (count < 0) throw new IOException("The Steam connection closed.");
                    try {
                        for (int i = 0; i < count; i++) {
                            var m = (SteamNetworkingMessage_t)Marshal.PtrToStructure(pointers[i], typeof(SteamNetworkingMessage_t));
                            if (m.m_cbSize <= 0 || m.m_cbSize > Chunk) throw new IOException("Unexpected Steam message size.");
                            byte[] received = new byte[m.m_cbSize];
                            Marshal.Copy(m.m_pData, received, 0, received.Length);
                            stream.Write(received, 0, received.Length);
                        }
                    } finally {
                        for (int i = 0; i < count; i++) SteamNetworkingMessage_t.Release(pointers[i]);
                    }
                    if (!progress && count == 0) Thread.Sleep(1);
                }
            }
        } catch (Exception ex) { if (!closing) Failure = ex.Message; }
        finally { listener.Stop(); }
    }

    public void Dispose()
    {
        closing = true;
        listener.Stop();
        var socket = local;
        if (socket != null) socket.Close();
        if (thread != null) { thread.Join(2000); thread = null; }
    }
}
