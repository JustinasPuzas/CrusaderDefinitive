using System;
using System.IO;
using Crusader.Game;
using E = EngineInterface;

namespace Crusader.Online
{
    // Native outbound records: int32 LE payload size, destination byte, payload.
    // A negative size terminates the native buffer. Wire batches omit that sentinel.
    public static class OrderBatch
    {
        public const int MaxBytes = 1000000;

        private static int RecordSize(byte[] data, int offset, int payloadSize)
        {
            if (payloadSize <= 0 || payloadSize > data.Length - offset - 5 || data[offset + 4] > GameWorld.MaxSeats)
                throw new InvalidDataException("Invalid order header.");
            return 5 + payloadSize;
        }

        public static byte[] Pack(byte[] native)
        {
            if (native == null) throw new ArgumentNullException("native");
            int end = 0;
            while (end <= native.Length - 4)
            {
                int size = BitConverter.ToInt32(native, end);
                if (size < 0)
                {
                    var result = new byte[end];
                    Buffer.BlockCopy(native, 0, result, 0, end);
                    return result;
                }
                end += RecordSize(native, end, size);
                if (end > MaxBytes) throw new InvalidDataException("Order batch too large.");
            }
            throw new InvalidDataException("Missing end of engine orders.");
        }

        public static void Validate(byte[] data)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (data.Length > MaxBytes) throw new InvalidDataException("Order batch too large.");
            for (int offset = 0; offset < data.Length;)
            {
                if (data.Length - offset < 5) throw new InvalidDataException("Incomplete order header.");
                offset += RecordSize(data, offset, BitConverter.ToInt32(data, offset));
            }
        }

        public static void Dispatch(byte[] data, int sender, int recipient, Action<int, byte[]> receive)
        {
            GameWorld.CheckSeat(sender);
            GameWorld.CheckSeat(recipient);
            if (receive == null) throw new ArgumentNullException("receive");
            Validate(data); // A malformed trailing record must not partially advance a replica.
            for (int offset = 0; offset < data.Length;)
            {
                int size = BitConverter.ToInt32(data, offset);
                int destination = data[offset + 4];
                if (destination == 0 || destination == recipient)
                {
                    var payload = new byte[size];
                    Buffer.BlockCopy(data, offset + 5, payload, 0, size);
                    receive(sender, payload);
                }
                offset += 5 + size;
            }
        }

        public static void Apply(byte[] data, int sender, int recipient)
        {
            GameBuild.EnsureSupported();
            Dispatch(data, sender, recipient, (seat, payload) => E.ReceiveChore(seat, payload, payload.Length));
        }
    }
}
