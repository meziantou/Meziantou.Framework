using System.Buffers;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.PooledMemoryStreamFuzz;

/// <summary>
/// <c>pooledmemorystream-operations</c>: runs a sequence of operations on a <see cref="PooledMemoryStream"/> and on a
/// <see cref="MemoryStream"/>, which must have the same contents, length and position after each of them. It also checks the
/// arrays <see cref="PooledMemoryStream.GetBuffer"/> returns: they are zeroed after the contents, and nothing writes to them
/// once the stream has replaced them. Truncating the stream while a copy is pending changes neither the copied bytes nor the
/// array the stream uses.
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
        byte[]? exposedBuffer = null;
        var replacedBuffers = new List<(byte[] Array, byte[] Contents)>();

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
                    var buffer = GetBuffer(pooled, reference, ref exposedBuffer, replacedBuffers);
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

                    // The caller can write to the whole region, whatever the number of bytes it advances by
                    span.Fill(operation);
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
                    Wait(pooled.CopyToAsync(pooled));
                    Wait(reference.CopyToAsync(reference));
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

                case Operation.GetBuffer:
                    GetBuffer(pooled, reference, ref exposedBuffer, replacedBuffers);
                    break;

                case Operation.TruncateDuringCopy:
                    var getBufferBeforeCopy = FuzzReader.ReadByte(ref data) % 2 == 0;
                    var newLength = FuzzReader.ReadByte(ref data);
                    var newBytes = new byte[FuzzReader.ReadByte(ref data)];
                    newBytes.AsSpan().Fill((byte)~operation);
                    if (reference.Length == 0)
                        break;

                    TruncateDuringCopy(pooled, reference, getBufferBeforeCopy, (int)Math.Min(newLength, reference.Length), newBytes, ref exposedBuffer, replacedBuffers);
                    break;
            }

            FuzzAssert.Equal(reference.Length, pooled.Length, "The lengths are different");
            FuzzAssert.Equal(reference.Position, pooled.Position, "The positions are different");
            FuzzAssert.True(pooled.Capacity >= pooled.Length, "The capacity is lower than the length");
            FuzzAssert.True(reference.ToArray().AsSpan().SequenceEqual(pooled.ToArray()), $"The contents are different after operation {i}");
        }

        // The other streams of the operations would have written to these arrays if they had rented them
        foreach (var (array, contents) in replacedBuffers)
            FuzzAssert.True(contents.AsSpan().SequenceEqual(array), "An array returned by GetBuffer changed after the stream replaced it");
    }

    /// <summary>
    /// <c>pooledmemorystream-pool</c>: several streams that share the arrays of the pool are open at the same time. None of
    /// them must see the data of another one, whatever their limits and the order they are disposed in.
    /// </summary>
    /// <remarks>Each operation is one byte, followed by the index of the stream and the argument of the operation (one byte each).</remarks>
    [FuzzTarget("pooledmemorystream-pool")]
    [FuzzSeedSource(nameof(GetPoolSeeds))]
    internal static void Pool(ReadOnlySpan<byte> data)
    {
        PooledMemoryStreamOptions[] allOptions =
        [
            new() { BufferSizes = [8, 32] },
            new() { BufferSizes = [8, 32], MaxRetainedBytesPerBucket = 40 },
            new() { BufferSizes = [8, 64], ClearOnReturn = true },
            new() { BufferSizes = [8], MaxRetainedBytesPerBucket = 0 },
        ];

        var streams = new PooledMemoryStream?[20];
        var references = new MemoryStream?[streams.Length];
        for (var i = 0; i < MaxOperations && !data.IsEmpty; i++)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var index = FuzzReader.ReadByte(ref data) % streams.Length;
            var argument = FuzzReader.ReadByte(ref data);
            var stream = streams[index] ??= new PooledMemoryStream(FuzzReader.Pick(allOptions, argument));
            var reference = references[index] ??= new MemoryStream();
            switch (operation % 5)
            {
                case 0:
                    var bytes = new byte[argument];
                    bytes.AsSpan().Fill((byte)(i + 1));
                    stream.Write(bytes);
                    reference.Write(bytes);
                    break;

                case 1:
                    stream.WriteByte((byte)(i + 1));
                    reference.WriteByte((byte)(i + 1));
                    break;

                case 2:
                    stream.SetLength(argument);
                    reference.SetLength(argument);
                    break;

                case 3:
                    var buffer = stream.GetBuffer();
                    FuzzAssert.True(!buffer.AsSpan((int)reference.Length).ContainsAnyExcept((byte)0), "GetBuffer does not zero the bytes after the contents");
                    break;

                default:
                    stream.Dispose();
                    streams[index] = null;
                    references[index] = null;
                    break;
            }

            for (var j = 0; j < streams.Length; j++)
            {
                if (streams[j] is { } other)
                    FuzzAssert.True(references[j]!.ToArray().AsSpan().SequenceEqual(other.ToArray()), $"The contents of stream {j} are different after operation {i}");
            }
        }

        foreach (var stream in streams)
            stream?.Dispose();
    }

    private static byte[] GetBuffer(PooledMemoryStream pooled, MemoryStream reference, ref byte[]? exposedBuffer, List<(byte[] Array, byte[] Contents)> replacedBuffers)
    {
        // An array that is replaced keeps the contents it had just before
        var previousContents = exposedBuffer?.ToArray();
        var length = (int)reference.Length;
        var buffer = pooled.GetBuffer();
        FuzzAssert.True(reference.ToArray().AsSpan().SequenceEqual(buffer.AsSpan(0, length)), "GetBuffer does not return the contents");
        FuzzAssert.True(!buffer.AsSpan(length).ContainsAnyExcept((byte)0), "GetBuffer does not zero the bytes after the contents");

        // An empty stream returns an empty array, and keeps the array of the previous call
        if (length > 0 && !ReferenceEquals(buffer, exposedBuffer))
        {
            if (exposedBuffer is not null)
                replacedBuffers.Add((exposedBuffer, previousContents!));

            exposedBuffer = buffer;
        }

        return buffer;
    }

    private static void TruncateDuringCopy(PooledMemoryStream pooled, MemoryStream reference, bool getBufferBeforeCopy, int newLength, byte[] newBytes, ref byte[]? exposedBuffer, List<(byte[] Array, byte[] Contents)> replacedBuffers)
    {
        var contents = reference.ToArray();
        if (getBufferBeforeCopy)
            GetBuffer(pooled, reference, ref exposedBuffer, replacedBuffers);

        using var destination = new PausedStream();
        pooled.Position = 0;
        var copy = pooled.CopyToAsync(destination);
        var firstWriteLength = destination.PendingLength;
        var buffer = GetBuffer(pooled, reference, ref exposedBuffer, replacedBuffers);

        pooled.SetLength(newLength);
        reference.SetLength(newLength);
        pooled.Write(newBytes);
        reference.Position = newLength;
        reference.Write(newBytes);

        // When the length does not change, the next write can go to a block IBufferWriter added after the array
        if (newLength < contents.Length)
        {
            var written = Math.Min(newBytes.Length, buffer.Length - newLength);
            FuzzAssert.True(newBytes.AsSpan(0, written).SequenceEqual(buffer.AsSpan(newLength, written)), "The array returned by GetBuffer is not the storage of the truncated stream");
        }

        // The rest of the copy may continue on another thread, depending on the synchronization context
        destination.Resume();
        copy.GetAwaiter().GetResult();

        // The write that was pending is not shortened
        var expected = contents.AsSpan(0, Math.Max(firstWriteLength, newLength));
        FuzzAssert.True(expected.SequenceEqual(destination.ToArray()), "Truncating the stream changes the bytes of the pending copy");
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

            yield return Seed($"get-buffer-while-growing-{blocks}", [blocks, .. Enumerable.Repeat<byte[]>([(byte)Operation.Write, 50, 0, (byte)Operation.GetBuffer, (byte)Operation.WriteToOther], 20).SelectMany(operations => operations)]);
            yield return Seed($"get-buffer-after-truncation-{blocks}", [blocks, (byte)Operation.Write, 100, 0, (byte)Operation.GetBuffer, (byte)Operation.Write, 50, 0, (byte)Operation.GetBuffer, (byte)Operation.SetLength, 20, (byte)Operation.GetBuffer, (byte)Operation.SetLength, 0, (byte)Operation.WriteByte, (byte)Operation.GetBuffer]);
            yield return Seed($"get-buffer-after-buffer-writer-{blocks}", [blocks, (byte)Operation.WriteByte, (byte)Operation.GetBuffer, (byte)Operation.AppendBufferWriter, 60, 5, (byte)Operation.GetBuffer, (byte)Operation.AppendBufferWriter, 60, 0, (byte)Operation.GetBuffer, (byte)Operation.SetLength, 0, (byte)Operation.AppendBufferWriter, 200, 1, (byte)Operation.GetBuffer, (byte)Operation.SetCapacity, 0, (byte)Operation.WriteToOther]);

            foreach (byte length in new byte[] { 0, 3, 100 })
            {
                yield return Seed($"truncate-during-copy-{blocks}-{length}", [blocks, (byte)Operation.Write, 100, 0, (byte)Operation.TruncateDuringCopy, 0, length, 50, (byte)Operation.GetBuffer]);
                yield return Seed($"truncate-during-copy-then-get-buffer-{blocks}-{length}", [blocks, (byte)Operation.Write, 3, 0, (byte)Operation.TruncateDuringCopy, 1, length, 50, (byte)Operation.GetBuffer]);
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

    private static IEnumerable<(string Name, byte[] Data)> GetPoolSeeds()
    {
        // Opens 20 streams, disposes them, and opens them again: more arrays than what the pool keeps for a thread
        byte[] open = [.. Enumerable.Range(0, 20).SelectMany(i => new byte[] { 0, (byte)i, 40 })];
        byte[] dispose = [.. Enumerable.Range(0, 20).SelectMany(i => new byte[] { 4, (byte)i, 0 })];
        yield return Seed("reopen", [.. open, .. dispose, .. open, .. dispose]);
        yield return Seed("reuse-one", [.. Enumerable.Range(0, 30).SelectMany(i => new byte[] { 1, 0, (byte)i, 3, 0, 0, 4, 0, 0 })]);

        var state = 6789u;
        for (var i = 0; i < 100; i++)
        {
            var data = new byte[3 * MaxOperations];
            for (var j = 0; j < data.Length; j++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                data[j] = (byte)(state % 128);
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
        GetBuffer,
        TruncateDuringCopy,
        Count,
    }

    /// <summary>A stream whose first write reads its source only when <see cref="Resume"/> is called.</summary>
    private sealed class PausedStream : MemoryStream
    {
        private readonly TaskCompletionSource _resumed = new();

        public int PendingLength { get; private set; }

        public void Resume() => _resumed.SetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_resumed.Task.IsCompleted)
            {
                PendingLength = buffer.Length;
                await _resumed.Task.ConfigureAwait(false);
            }

            Write(buffer.Span);
        }
    }
}
