using System.Buffers;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.PooledMemoryStreamFuzz;

/// <summary>
/// <c>pooledmemorystream-operations</c>: runs a sequence of operations on a <see cref="PooledMemoryStream"/> and on a
/// <see cref="MemoryStream"/>, which must have the same contents, length and position after each of them.
/// </summary>
/// <remarks>
/// The input starts with a byte that selects the block sizes. Each operation is one byte, followed by its arguments (one
/// byte each).
/// </remarks>
public static class PooledMemoryStreamFuzzTargets
{
    private const int MaxOperations = 128;
    private const int MaxLength = 2048;

    private static readonly int[][] BlockSizes = [[1], [4], [4, 8], [16, 64, 256], [4096]];

    [FuzzTarget("pooledmemorystream-operations")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void Operations(ReadOnlySpan<byte> data)
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [.. FuzzReader.Pick(BlockSizes, FuzzReader.ReadByte(ref data))] };
        using var pooled = new PooledMemoryStream(options);
        using var reference = new MemoryStream();

        for (var i = 0; i < MaxOperations && !data.IsEmpty; i++)
        {
            // Copying the stream to itself doubles its length
            if (reference.Length > MaxLength)
            {
                pooled.SetLength(1);
                reference.SetLength(1);
            }

            var operation = FuzzReader.ReadByte(ref data);
            switch ((Operation)(operation % (int)Operation.Count))
            {
                case Operation.Seek:
                    var position = FuzzReader.ReadByte(ref data);
                    pooled.Position = position;
                    reference.Position = position;
                    break;

                case Operation.SetLength:
                    var length = FuzzReader.ReadByte(ref data);
                    pooled.SetLength(length);
                    reference.SetLength(length);
                    break;

                case Operation.SetCapacity:
                    pooled.Capacity = (int)pooled.Length + FuzzReader.ReadByte(ref data);
                    break;

                case Operation.WriteByte:
                    pooled.WriteByte(operation);
                    reference.WriteByte(operation);
                    break;

                case Operation.Write:
                    var bytes = new byte[FuzzReader.ReadByte(ref data)];
                    for (var j = 0; j < bytes.Length; j++)
                        bytes[j] = (byte)(i + j);

                    Write(pooled, bytes, 0, bytes.Length, FuzzReader.ReadByte(ref data));
                    Write(reference, bytes, 0, bytes.Length, kind: 0);
                    break;

                case Operation.WriteExposedBuffer:
                    var buffer = pooled.GetBuffer();
                    var start = Math.Min(FuzzReader.ReadByte(ref data), buffer.Length);
                    var count = Math.Min(FuzzReader.ReadByte(ref data), buffer.Length - start);
                    var source = buffer.AsSpan(start, count).ToArray();
                    Write(pooled, buffer, start, count, FuzzReader.ReadByte(ref data));
                    Write(reference, source, 0, source.Length, kind: 0);
                    break;

                case Operation.Read:
                    var actual = new byte[FuzzReader.ReadByte(ref data)];
                    var expected = new byte[actual.Length];
                    FuzzAssert.Equal(reference.Read(expected, 0, expected.Length), pooled.Read(actual, 0, actual.Length), "The streams read a different number of bytes");
                    FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "The streams read different bytes");
                    break;

                case Operation.ReadByte:
                    FuzzAssert.Equal(reference.ReadByte(), pooled.ReadByte(), "The streams read a different byte");
                    break;

                case Operation.AppendBufferWriter:
                    IBufferWriter<byte> writer = pooled;
                    var span = writer.GetSpan(FuzzReader.ReadByte(ref data));
                    var written = Math.Min(FuzzReader.ReadByte(ref data), span.Length);
                    span[..written].Fill(operation);
                    writer.Advance(written);
                    if (written > 0)
                    {
                        reference.Position = reference.Length;
                        reference.Write(Enumerable.Repeat(operation, written).ToArray());
                    }

                    break;

                case Operation.CopyToSelf:
                    pooled.CopyTo(pooled);
                    reference.CopyTo(reference);
                    break;

                case Operation.CopyToAsyncSelf:
#pragma warning disable CA2025 // Wait only returns when the copy is completed
                    Wait(pooled.CopyToAsync(pooled));
                    Wait(reference.CopyToAsync(reference));
#pragma warning restore CA2025
                    break;

                case Operation.WriteToSelf:
                    pooled.WriteTo(pooled);
                    reference.WriteTo(reference);
                    break;

                case Operation.WriteToOther:
                    using (var pooledCopy = new PooledMemoryStream(options))
                    {
                        pooled.WriteTo(pooledCopy);
                        FuzzAssert.True(reference.ToArray().AsSpan().SequenceEqual(pooledCopy.ToArray()), "WriteTo does not copy the contents");
                    }

                    break;
            }

            FuzzAssert.Equal(reference.Length, pooled.Length, "The lengths are different");
            FuzzAssert.Equal(reference.Position, pooled.Position, "The positions are different");
            FuzzAssert.True(pooled.Capacity >= pooled.Length, "The capacity is lower than the length");
            FuzzAssert.True(reference.ToArray().AsSpan().SequenceEqual(pooled.ToArray()), $"The contents are different after operation {i}");
        }
    }

    private static void Write(MemoryStream stream, byte[] buffer, int offset, int count, int kind)
    {
        switch (kind % 4)
        {
            case 0:
                stream.Write(buffer, offset, count);
                break;
            case 1:
                stream.Write(buffer.AsSpan(offset, count));
                break;
            case 2:
                Wait(stream.WriteAsync(buffer, offset, count, CancellationToken.None));
                break;
            default:
                Wait(stream.WriteAsync(buffer.AsMemory(offset, count)).AsTask());
                break;
        }
    }

    private static void Wait(Task task)
    {
        FuzzAssert.True(task.IsCompleted, "An operation in memory must complete synchronously");
        task.GetAwaiter().GetResult();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (byte blocks = 0; blocks < BlockSizes.Length; blocks++)
        {
            yield return Seed($"write-exposed-buffer-{blocks}", [blocks, (byte)Operation.Write, 5, 0, (byte)Operation.Seek, 1, (byte)Operation.WriteExposedBuffer, 0, 5, 1]);
            yield return Seed($"write-exposed-buffer-after-gap-{blocks}", [blocks, (byte)Operation.Write, 5, 0, (byte)Operation.Seek, 7, (byte)Operation.WriteExposedBuffer, 0, 8, 2]);
            yield return Seed($"empty-write-after-seek-{blocks}", [blocks, (byte)Operation.Seek, 4, (byte)Operation.Write, 0, 3]);
            yield return Seed($"reserved-capacity-{blocks}", [blocks, (byte)Operation.SetCapacity, 100, (byte)Operation.AppendBufferWriter, 30, 20, (byte)Operation.SetLength, 7, (byte)Operation.WriteByte, (byte)Operation.Seek, 0, (byte)Operation.Read, 40, (byte)Operation.WriteToOther]);

            // The blocks end at 1, 4, 12, 16 and 80 bytes, depending on the sizes
            foreach (byte position in new byte[] { 0, 3, 11, 15, 79, 98 })
                yield return Seed($"read-byte-across-blocks-{blocks}-{position}", [blocks, (byte)Operation.Write, 100, 0, (byte)Operation.Seek, position, (byte)Operation.ReadByte, (byte)Operation.ReadByte, (byte)Operation.ReadByte]);

            yield return Seed($"read-byte-after-seek-backwards-{blocks}", [blocks, (byte)Operation.Write, 100, 0, (byte)Operation.Seek, 99, (byte)Operation.ReadByte, (byte)Operation.Seek, 15, (byte)Operation.ReadByte, (byte)Operation.ReadByte, (byte)Operation.Seek, 0, (byte)Operation.ReadByte]);
            yield return Seed($"read-byte-after-truncation-{blocks}", [blocks, (byte)Operation.Write, 100, 0, (byte)Operation.Seek, 99, (byte)Operation.ReadByte, (byte)Operation.SetLength, 5, (byte)Operation.ReadByte, (byte)Operation.Seek, 4, (byte)Operation.ReadByte, (byte)Operation.ReadByte]);

            foreach (var copy in new[] { Operation.CopyToSelf, Operation.CopyToAsyncSelf, Operation.WriteToSelf })
            {
                foreach (byte position in new byte[] { 0, 2, 5, 9 })
                    yield return Seed($"{copy}-{blocks}-{position}", [blocks, (byte)Operation.Write, 5, 0, (byte)Operation.Seek, position, (byte)copy]);
            }

            yield return Seed($"empty-write-to-self-{blocks}", [blocks, (byte)Operation.Seek, 4, (byte)Operation.WriteToSelf]);
        }

        // Pseudo-random sequences of operations
        var state = 12345u;
        for (var i = 0; i < 500; i++)
        {
            var data = new byte[1 + (2 * MaxOperations)];
            for (var j = 0; j < data.Length; j++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                data[j] = (byte)(state % 64);
            }

            yield return Seed($"random-{i}", data);
        }
    }

    private static (string Name, byte[] Data) Seed(string name, byte[] data) => (name, data);

    private enum Operation
    {
        Seek,
        SetLength,
        SetCapacity,
        WriteByte,
        Write,
        WriteExposedBuffer,
        Read,
        AppendBufferWriter,
        CopyToSelf,
        CopyToAsyncSelf,
        WriteToSelf,
        WriteToOther,
        ReadByte,
        Count,
    }
}
