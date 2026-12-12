using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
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

// Wraps a TCP stream so local helper connections remain direct pass-through while
// LAN/VPN private lobby connections switch seamlessly to per-frame HMAC-SHA256
// authentication with directional keys and monotonic sequence numbers.
internal sealed class DuelFrameStream : Stream
{
    internal const int MacSize = 32;
    internal const int MaxFramePayload = 256 * 1024;
    private readonly Stream inner;
    private bool authEnabled;
    private HMACSHA256 sendMac, recvMac;
    private ulong sendSeq, recvSeq;
    private byte[] sendFrameBuf, readBuf;
    private readonly byte[] lenHeader = new byte[4];
    private readonly byte[] recvTag = new byte[MacSize];
    private readonly byte[] macHeader = new byte[12];
    private readonly byte[] recvMacHeader = new byte[12];
    private int writeLen, readPos, readLen;

    internal bool IsAuthenticated { get { return authEnabled; } }
    internal Action BeforeInnerRead { get; set; }
    internal Action BeforeInnerWrite { get; set; }
    public override bool CanRead { get { return inner.CanRead; } }
    public override bool CanSeek { get { return false; } }
    public override bool CanWrite { get { return inner.CanWrite; } }
    public override long Length { get { throw new NotSupportedException(); } }
    public override long Position
    {
        get { throw new NotSupportedException(); }
        set { throw new NotSupportedException(); }
    }

    internal DuelFrameStream(Stream inner)
    {
        if (inner == null) throw new ArgumentNullException("inner");
        this.inner = inner;
    }

    internal void EnableAuthentication(byte[] sendKey, byte[] receiveKey)
    {
        if (authEnabled) throw new InvalidOperationException("Wire authentication is already enabled.");
        if (sendKey == null || sendKey.Length != MacSize)
            throw new ArgumentException("Send HMAC key must be 32 bytes.", "sendKey");
        if (receiveKey == null || receiveKey.Length != MacSize)
            throw new ArgumentException("Receive HMAC key must be 32 bytes.", "receiveKey");
        sendMac = new HMACSHA256((byte[])sendKey.Clone());
        recvMac = new HMACSHA256((byte[])receiveKey.Clone());
        sendFrameBuf = new byte[4 + MaxFramePayload + MacSize];
        readBuf = new byte[MaxFramePayload];
        writeLen = 0;
        readPos = 0;
        readLen = 0;
        sendSeq = 0;
        recvSeq = 0;
        authEnabled = true;
    }

    private static void WriteInt32LE(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value & 0xff);
        buffer[offset + 1] = (byte)((value >> 8) & 0xff);
        buffer[offset + 2] = (byte)((value >> 16) & 0xff);
        buffer[offset + 3] = (byte)((value >> 24) & 0xff);
    }

    private static int ReadInt32LE(byte[] buffer, int offset)
    {
        return buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24);
    }

    private static void WriteUInt64LE(byte[] buffer, int offset, ulong value)
    {
        for (int i = 0; i < 8; i++) buffer[offset + i] = (byte)((value >> (8 * i)) & 0xff);
    }

    private static byte[] ComputeFrameTag(HMACSHA256 mac, byte[] headerBuf, ulong sequence, byte[] payload, int payloadOffset, int payloadLength)
    {
        WriteUInt64LE(headerBuf, 0, sequence);
        WriteInt32LE(headerBuf, 8, payloadLength);
        mac.Initialize();
        mac.TransformBlock(headerBuf, 0, headerBuf.Length, null, 0);
        mac.TransformFinalBlock(payload, payloadOffset, payloadLength);
        return mac.Hash;
    }

    private void EmitFrame()
    {
        if (writeLen <= 0) return;
        if (sendSeq == ulong.MaxValue) throw new IOException("Authenticated wire frame sequence exhausted.");
        WriteInt32LE(sendFrameBuf, 0, writeLen);
        byte[] tag = ComputeFrameTag(sendMac, macHeader, sendSeq, sendFrameBuf, 4, writeLen);
        Buffer.BlockCopy(tag, 0, sendFrameBuf, 4 + writeLen, MacSize);
        Action beforeWrite = BeforeInnerWrite;
        if (beforeWrite != null) beforeWrite();
        inner.Write(sendFrameBuf, 0, 4 + writeLen + MacSize);
        sendSeq++;
        writeLen = 0;
    }

    private bool ReadExactOrEof(Stream stream, byte[] buffer, int offset, int count)
    {
        int read = 0;
        while (read < count)
        {
            Action beforeRead = BeforeInnerRead;
            if (beforeRead != null) beforeRead();
            int n = stream.Read(buffer, offset + read, count - read);
            if (n <= 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException("Truncated authenticated wire frame.");
            }
            read += n;
        }
        return true;
    }

    private void ReadExact(Stream stream, byte[] buffer, int offset, int count)
    {
        int read = 0;
        while (read < count)
        {
            Action beforeRead = BeforeInnerRead;
            if (beforeRead != null) beforeRead();
            int n = stream.Read(buffer, offset + read, count - read);
            if (n <= 0) throw new EndOfStreamException("Truncated authenticated wire frame.");
            read += n;
        }
    }

    private bool ReadNextFrame()
    {
        if (!ReadExactOrEof(inner, lenHeader, 0, 4)) return false;
        int frameLen = ReadInt32LE(lenHeader, 0);
        if (frameLen <= 0 || frameLen > MaxFramePayload)
            throw new InvalidDataException("Invalid authenticated wire frame size.");
        if (recvSeq == ulong.MaxValue) throw new IOException("Authenticated wire frame sequence exhausted.");
        ReadExact(inner, readBuf, 0, frameLen);
        ReadExact(inner, recvTag, 0, MacSize);
        byte[] expected = ComputeFrameTag(recvMac, recvMacHeader, recvSeq, readBuf, 0, frameLen);
        if (!DuelWire.ConstantTimeEquals(expected, recvTag))
            throw new InvalidDataException("Authenticated wire frame failed HMAC verification.");
        recvSeq++;
        readPos = 0;
        readLen = frameLen;
        return true;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (buffer == null) throw new ArgumentNullException("buffer");
        if (offset < 0 || count < 0 || offset > buffer.Length - count)
            throw new ArgumentOutOfRangeException("count");
        if (!authEnabled)
        {
            inner.Write(buffer, offset, count);
            return;
        }
        while (count > 0)
        {
            int space = MaxFramePayload - writeLen;
            int take = count < space ? count : space;
            Buffer.BlockCopy(buffer, offset, sendFrameBuf, 4 + writeLen, take);
            writeLen += take;
            offset += take;
            count -= take;
            if (writeLen == MaxFramePayload) EmitFrame();
        }
    }

    public override void WriteByte(byte value)
    {
        if (!authEnabled)
        {
            inner.WriteByte(value);
            return;
        }
        sendFrameBuf[4 + writeLen] = value;
        writeLen++;
        if (writeLen == MaxFramePayload) EmitFrame();
    }

    public override void Flush()
    {
        if (authEnabled && writeLen > 0) EmitFrame();
        inner.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (buffer == null) throw new ArgumentNullException("buffer");
        if (offset < 0 || count < 0 || offset > buffer.Length - count)
            throw new ArgumentOutOfRangeException("count");
        if (count == 0) return 0;
        if (!authEnabled) return inner.Read(buffer, offset, count);
        if (readPos == readLen && !ReadNextFrame()) return 0;
        int avail = readLen - readPos;
        int take = count < avail ? count : avail;
        Buffer.BlockCopy(readBuf, readPos, buffer, offset, take);
        readPos += take;
        return take;
    }

    public override int ReadByte()
    {
        if (!authEnabled) return inner.ReadByte();
        if (readPos == readLen && !ReadNextFrame()) return -1;
        return readBuf[readPos++];
    }

    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (sendMac != null) { sendMac.Dispose(); sendMac = null; }
            if (recvMac != null) { recvMac.Dispose(); recvMac = null; }
            if (sendFrameBuf != null) { Array.Clear(sendFrameBuf, 0, sendFrameBuf.Length); sendFrameBuf = null; }
            if (readBuf != null) { Array.Clear(readBuf, 0, readBuf.Length); readBuf = null; }
        }
        base.Dispose(disposing);
    }
}

internal sealed class DuelWire : IDisposable
{
    internal const int MacSize = DuelFrameStream.MacSize;
    internal const int MaxFramePayload = DuelFrameStream.MaxFramePayload;
    private readonly TcpClient client;
    private readonly Socket socket;
    private readonly DuelFrameStream frameStream;
    internal readonly BinaryReader Input;
    internal readonly BinaryWriter Output;
    internal int LastSent=-1, LastReceived=-1;
    private const int MaxPacket = 1024 * 1024;
    internal bool IsAuthenticated { get { return frameStream.IsAuthenticated; } }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    internal static bool ConstantTimeEquals(byte[] left, byte[] right)
    {
        if (left == null || right == null) return false;
        int diff = left.Length ^ right.Length;
        int max = left.Length >= right.Length ? left.Length : right.Length;
        for (int i = 0; i < max; i++)
        {
            byte a = i < left.Length ? left[i] : (byte)0;
            byte b = i < right.Length ? right[i] : (byte)0;
            diff |= a ^ b;
        }
        return diff == 0;
    }

    internal static byte[] ReadExact(BinaryReader reader, int count)
    {
        if (reader == null) throw new ArgumentNullException("reader");
        if (count < 0) throw new ArgumentOutOfRangeException("count");
        byte[] data = reader.ReadBytes(count);
        if (data.Length != count) throw new EndOfStreamException("Unexpected end of stream.");
        return data;
    }

    internal DuelWire(TcpClient client)
    {
        if (client == null) throw new ArgumentNullException("client");
        Socket raw = client.Client;
        if (raw == null) throw new ObjectDisposedException("TcpClient");
        this.client = client;
        this.socket = raw;
        raw.NoDelay = true;
        raw.SendTimeout = 8000;
        frameStream = new DuelFrameStream(client.GetStream());
        Input = new BinaryReader(frameStream);
        Output = new BinaryWriter(frameStream);
    }
    internal void EnableAuthentication(byte[] sendKey, byte[] receiveKey)
    {
        frameStream.EnableAuthentication(sendKey, receiveKey);
    }
    internal void SetReadGuard(Action beforeRead)
    {
        frameStream.BeforeInnerRead = beforeRead;
    }
    internal void SetWriteGuard(Action beforeWrite)
    {
        frameStream.BeforeInnerWrite = beforeWrite;
    }
    internal void Timeout(int milliseconds) { socket.ReceiveTimeout = milliseconds; }
    internal void SetSendTimeout(int milliseconds) { socket.SendTimeout = milliseconds; }
    internal void ShutdownSend() { socket.Shutdown(SocketShutdown.Send); }
    internal void WriteBlock(byte[] bytes)
    {
        if (bytes == null) throw new ArgumentNullException("bytes");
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
    public void Dispose()
    {
        frameStream.Dispose();
        client.Close();
    }
}
