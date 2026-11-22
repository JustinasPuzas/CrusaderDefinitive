using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using E=EngineInterface;

// Host, helper and installer all consume this package version.
internal static class CaptainRelease
{
    internal const string PackageVersion = "2.4.4";
    internal const string FileVersion = PackageVersion + ".0";

    internal static void RequireMatchingHelper(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Frontier Lords could not find CaptainPeer.exe. Reinstall the complete " +
                PackageVersion + " pack.", path);
        var file = FileVersionInfo.GetVersionInfo(path);
        var version = new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart, file.FilePrivatePart);
        if (version != new Version(FileVersion))
            throw new InvalidDataException("Frontier Lords " + FileVersion + " requires the matching CaptainPeer.exe. " +
                "Found " + version + ". Reinstall the complete pack.");
    }
}

internal sealed class DuelWire : IDisposable
{
    private readonly TcpClient client;
    internal readonly BinaryReader Input;
    internal readonly BinaryWriter Output;
    internal int LastSent=-1, LastReceived=-1;
    private const int MaxPacket = 1024 * 1024;

    internal DuelWire(TcpClient client)
    {
        this.client = client;
        client.NoDelay = true;
        client.SendTimeout = 8000;
        Input = new BinaryReader(client.GetStream());
        Output = new BinaryWriter(client.GetStream());
    }
    internal void Timeout(int milliseconds) { client.ReceiveTimeout = milliseconds; }
    internal void WriteBlock(byte[] bytes)
    {
        Output.Write(bytes.Length);
        Output.Write(bytes);
    }
    internal byte[] ReadBlock(int maxSize=MaxPacket)
    {
        int length = Input.ReadInt32();
        if (length < 0 || length > maxSize) throw new InvalidDataException("Invalid local packet size.");
        byte[] block = Input.ReadBytes(length);
        if (block.Length != length) throw new EndOfStreamException();
        return block;
    }
    internal void SendOrders(byte[] native, int recipient)
    {
        for (int pos = 0; pos <= native.Length-4;)
        {
            int size = BitConverter.ToInt32(native,pos);
            if (size < 0) { Output.Write(0); return; }
            if (size == 0 || size > native.Length-pos-5) throw new InvalidDataException("Invalid native order.");
            if (native[pos+4] == 0 || native[pos+4] == recipient)
            {
                Output.Write(size);
                Output.Write(native,pos+5,size);
                LastSent=native[pos+5];
            }
            pos += size+5;
        }
        throw new InvalidDataException("Missing end of engine orders.");
    }
    internal void ReceiveOrders(int sender)
    {
        for (int total = 0; total <= MaxPacket;)
        {
            byte[] packet = ReadBlock();
            if (packet.Length == 0) return;
            E.ReceiveChore(sender,packet,packet.Length);
            LastReceived=packet[0];
            total += packet.Length;
        }
        throw new InvalidDataException("Too many local orders.");
    }
    public void Dispose() { client.Close(); }
}
