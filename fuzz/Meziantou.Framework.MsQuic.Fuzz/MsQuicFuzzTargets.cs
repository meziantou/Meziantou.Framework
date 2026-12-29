using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.MsQuic.Fuzz;

/// <summary>
/// The receive buffer of a stream holds the data the peer sent and the application did not read yet, in receives whose
/// sizes the peer chooses (the STREAM frames). Whatever the sizes of the receives and of the reads, the reads return the
/// received bytes in order, and the buffer allocates less than the bytes it holds plus two segments, and nothing once it
/// is empty.
/// </summary>
public static class MsQuicFuzzTargets
{
    // The default limit of a stream (MsQuicConnectionOptions.MaxStreamReceiveBufferSize)
    private const int MaxBufferedBytes = 256 * 1024;

    private const byte Receive = 0;
    private const byte Read = 1;
    private const byte Clear = 2;

    private static readonly byte[][] Tokens = FuzzDictionary.Binary([
        FuzzDictionary.Bytes(Receive, 0x01, 0x00),
        FuzzDictionary.Bytes(Receive, 0x00, 0x10),
        FuzzDictionary.Bytes(Receive | 0x80, 0xFF, 0xFF),
        FuzzDictionary.Bytes(Read, 0x01, 0x00),
        FuzzDictionary.Bytes(Read | 0x80, 0xFF, 0xFF),
        FuzzDictionary.Bytes(Clear, 0x00, 0x00),
    ]);

    /// <summary>
    /// A sequence of 3-byte operations: the kind (bits 0-1: receive, read or clear), then a 16-bit little-endian size,
    /// multiplied by 4 when bit 7 of the kind is set. A receive appends that many bytes, at most up to the limit of a
    /// stream, and a read reads at most that many.
    /// </summary>
    [FuzzTarget("msquic-receive-buffer", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetReceiveBufferSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ReceiveBufferTarget(ReadOnlySpan<byte> data)
    {
        var buffer = new MsQuicReceiveBuffer();
        var chunk = new byte[MaxBufferedBytes];
        long written = 0;
        long read = 0;
        while (data.Length >= 3)
        {
            var kind = data[0];
            var size = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]) * ((kind & 0x80) != 0 ? 4 : 1);
            data = data[3..];
            switch ((kind & 0x03) % 3)
            {
                case Receive:
                    {
                        var count = Math.Min(size, MaxBufferedBytes - buffer.Count);
                        for (var i = 0; i < count; i++)
                        {
                            chunk[i] = GetByte(written + i);
                        }

                        buffer.Append(chunk.AsSpan(0, count));
                        written += count;
                        break;
                    }

                case Read:
                    {
                        var expectedCount = Math.Min(size, buffer.Count);
                        var destination = chunk.AsSpan(0, Math.Min(size, chunk.Length));
                        var count = buffer.Read(destination);
                        FuzzAssert.Equal(expectedCount, count, "The read did not return the expected number of bytes");
                        for (var i = 0; i < count; i++)
                        {
                            FuzzAssert.True(destination[i] == GetByte(read + i), $"The byte at offset {read + i} differs from the received byte");
                        }

                        read += count;
                        break;
                    }

                default:
                    buffer.Clear();
                    read = written;
                    break;
            }

            FuzzAssert.Equal(written - read, (long)buffer.Count, "The count differs from the bytes received and not read");
            if (buffer.Count == 0)
            {
                FuzzAssert.Equal(0L, buffer.AllocatedBytes, "An empty buffer keeps memory");
            }
            else
            {
                FuzzAssert.True(buffer.AllocatedBytes < buffer.Count + 2L * MsQuicReceiveBuffer.MaxSegmentSize, $"The buffer allocates {buffer.AllocatedBytes} bytes for {buffer.Count} bytes");
            }
        }
    }

    // Does not repeat with a period that is a power of two, so a byte read at the wrong offset differs
    private static byte GetByte(long position) => (byte)((position * 7) ^ (position >> 8) ^ (position >> 16));

    private static IEnumerable<(string Name, byte[] Data)> GetReceiveBufferSeeds()
    {
        // The cases of MsQuicConnectionTests: one-byte receives then two reads, and large receives read in chunks
        yield return ("small-receives", [.. Repeat(Operation(Receive, 1), 300), .. Operation(Read, 200), .. Operation(Read, 100), .. Operation(Read, 1)]);
        yield return ("large-receives", [.. Operation(Receive, 3), .. Operation(Receive | 0x80, 49_999), .. Repeat(Operation(Read, 10_000), 20), .. Operation(Receive, 10), .. Operation(Clear, 0)]);
        yield return ("interleaved", [.. Operation(Receive, 5_000), .. Operation(Read, 4_096), .. Operation(Receive, 70_000 / 4), .. Operation(Read | 0x80, 20_000), .. Operation(Receive, 1)]);
        yield return ("over-the-limit", [.. Operation(Receive | 0x80, 0xFFFF), .. Operation(Receive | 0x80, 0xFFFF), .. Operation(Read | 0x80, 0xFFFF)]);
    }

    private static byte[] Operation(int kind, int size) => [(byte)kind, (byte)size, (byte)(size >> 8)];

    private static IEnumerable<byte> Repeat(byte[] operation, int count) => Enumerable.Repeat(operation, count).SelectMany(bytes => bytes);
}
