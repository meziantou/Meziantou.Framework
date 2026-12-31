using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Meziantou.Framework.Tests;

public sealed class PooledMemoryStreamTests
{
    // Deterministic pseudo-random sequence (xorshift32) so tests don't depend on System.Random.
    private static uint NextRandom(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    private static int NextRandom(ref uint state, int maxExclusive) => (int)(NextRandom(ref state) % (uint)maxExclusive);

    private static byte[] CreateData(int length, int seed = 0)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
            data[i] = (byte)((i * 31) + (seed * 7) + 13);
        return data;
    }

    // Small tier sizes so tests exercise multiple segments without allocating much.
    private static PooledMemoryStreamOptions SmallTiers() => new()
    {
        BufferSizes = [16, 64, 256],
    };

    [Fact]
    public void ReadmeExample_BasicUsage()
    {
        #region PooledMemoryStream_BasicUsage
        using var stream = new PooledMemoryStream();
        stream.Write("Hello, "u8);
        stream.Write("World!"u8);

        stream.Position = 0;
        using var reader = new StreamReader(stream);
        Assert.Equal("Hello, World!", reader.ReadToEnd());

        // The pooled buffers are returned to the shared pool when the stream is disposed.
        #endregion
    }

    [Fact]
    public async Task ReadmeExample_BufferWriter()
    {
        #region PooledMemoryStream_BufferWriter
        using var stream = new PooledMemoryStream();

        // PooledMemoryStream implements IBufferWriter<byte> (explicit), so it can be passed where one is expected.
        IBufferWriter<byte> writer = stream;
        await using (var json = new Utf8JsonWriter(writer))
        {
            json.WriteStartObject();
            json.WriteString("message", "hello");
            json.WriteEndObject();
        }

        var bytes = stream.ToArray();
        Assert.Equal("""{"message":"hello"}"""u8.ToArray(), bytes);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Options()
    {
        #region PooledMemoryStream_Options
        var options = new PooledMemoryStreamOptions
        {
            // Any number of strictly ascending tiers (bytes). Small streams use the smallest size and
            // grow through the larger ones; buffers bigger than the largest tier round up to a multiple of it.
            BufferSizes = [4 * 1024, 128 * 1024, 1024 * 1024, 10 * 1024 * 1024], // 4 KiB / 128 KiB / 1 MiB / 10 MiB
            MaxRetainedBytesPerBucket = 64L * 1024 * 1024,
            ClearOnReturn = false,
        };

        using var stream = new PooledMemoryStream(options);
        #endregion

        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void Documentation_CopyContents()
    {
        #region PooledMemoryStream_CopyContents
        using var stream = new PooledMemoryStream(initialCapacity: 64 * 1024); // reserves the capacity up front
        stream.Write("Hello, World!"u8);

        // WriteTo copies the whole stream, whatever the position
        using var file = new MemoryStream();
        stream.WriteTo(file);
        Assert.Equal("Hello, World!"u8.ToArray(), file.ToArray());

        // CopyTo copies from the current position, like with any stream
        stream.Position = 7;
        using var rest = new MemoryStream();
        stream.CopyTo(rest);
        Assert.Equal("World!"u8.ToArray(), rest.ToArray());

        // ToArray returns a new array of Length bytes, which you can keep after the stream is disposed
        byte[] copy = stream.ToArray();
        Assert.HasCount(13, copy);
        #endregion
    }

    [Fact]
    public void Documentation_BufferWriterAppends()
    {
        #region PooledMemoryStream_BufferWriterAppends
        using var stream = new PooledMemoryStream();
        stream.Write("Hello"u8);
        stream.Position = 0;

        // The IBufferWriter<byte> members always write at the end of the stream, whatever the position
        IBufferWriter<byte> writer = stream;
        var span = writer.GetSpan(sizeHint: 7);
        ", World"u8.CopyTo(span);
        writer.Advance(7);

        Assert.Equal("Hello, World"u8.ToArray(), stream.ToArray());
        Assert.Equal(12, stream.Position); // Advance moves the position to the new end
        #endregion
    }

    [Fact]
    public void Documentation_SharedOptions()
    {
        #region PooledMemoryStream_SharedOptions
        // Create the options once, and share them between the streams
        var options = new PooledMemoryStreamOptions
        {
            BufferSizes = [16 * 1024, 256 * 1024],
            ClearOnReturn = true, // zero the buffers before another stream can rent them
        };

        using (var first = new PooledMemoryStream(options))
        {
            first.Write("secret"u8);
        }

        using var second = new PooledMemoryStream(options);

        // Creating a stream froze the options: they cannot change any more
        Assert.True(options.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => options.ClearOnReturn = false);
        #endregion
    }

    [Fact]
    public void Documentation_GetBuffer()
    {
        #region PooledMemoryStream_GetBuffer
        using var stream = new PooledMemoryStream();
        stream.Write("Hello"u8);

        // The contents as one array, without a copy when they fit in one pooled block
        Assert.True(stream.TryGetBuffer(out var buffer));
        Assert.Equal("Hello"u8.ToArray(), buffer.ToArray()); // the segment is limited to Length

        // GetBuffer returns the whole array: only the first Length bytes are the contents
        byte[] array = stream.GetBuffer();
        Assert.Equal("Hello"u8.ToArray(), array.AsSpan(0, (int)stream.Length).ToArray());
        #endregion
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(63)]
    [InlineData(256)]
    [InlineData(1000)]
    [InlineData(5000)]
    public void WriteThenRead_RoundTrip(int length)
    {
        var data = CreateData(length, seed: length);
        using var stream = new PooledMemoryStream(SmallTiers());

        stream.Write(data, 0, data.Length);
        Assert.Equal(length, stream.Length);
        Assert.Equal(length, stream.Position);

        stream.Position = 0;
        var read = new byte[length];
        var total = 0;
        int n;
        while ((n = stream.Read(read, total, read.Length - total)) > 0)
            total += n;

        Assert.Equal(length, total);
        Assert.Equal(data, read);
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void Write_InMultipleCalls_AcrossSegments()
    {
        var data = CreateData(1000, seed: 1);
        using var stream = new PooledMemoryStream(SmallTiers());

        var offset = 0;
        foreach (var chunk in new[] { 1, 2, 7, 16, 31, 100, 200, 343 })
        {
            stream.Write(data, offset, chunk);
            offset += chunk;
        }

        stream.Write(data.AsSpan(offset)); // remaining
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void ReadByte_And_WriteByte()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        for (var i = 0; i < 100; i++)
            stream.WriteByte((byte)i);

        stream.Position = 0;
        for (var i = 0; i < 100; i++)
            Assert.Equal(i, stream.ReadByte());

        Assert.Equal(-1, stream.ReadByte());
    }

    [Fact]
    public void SequentialByteAccess_AcrossManySegments_IsCorrect()
    {
        // Tiny single-tier blocks => thousands of segments; exercises the Locate cursor on sequential access.
        var data = CreateData(10_000, seed: 42);
        using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [4] });
        foreach (var b in data)
            stream.WriteByte(b);

        stream.Position = 0;
        for (var i = 0; i < data.Length; i++)
            Assert.Equal(data[i], stream.ReadByte());

        // Backward seek then forward read still works (cursor falls back to walking from the start).
        stream.Position = 5000;
        Assert.Equal(data[5000], stream.ReadByte());
        stream.Position = 100;
        Assert.Equal(data[100], stream.ReadByte());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(20)]
    public void SmallReads_AcrossSegments(int readSize)
    {
        var data = CreateData(400);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);
        stream.Position = 0;

        var buffer = new byte[readSize];
        var position = 0;
        while (position < data.Length)
        {
            // Alternate, so that each method starts from the cursor the other one leaves
            Assert.Equal(data[position], stream.ReadByte());
            position++;

            var read = stream.Read(buffer);
            Assert.Equal(Math.Min(readSize, data.Length - position), read);
            Assert.Equal(data.AsSpan(position, read).ToArray(), buffer.AsSpan(0, read).ToArray());
            position += read;
            Assert.Equal(position, stream.Position);
        }

        Assert.Equal(-1, stream.ReadByte());
        Assert.Equal(0, stream.Read(buffer));
    }

    [Fact]
    public void SmallReads_AfterSeekBackwards()
    {
        var data = CreateData(400);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);

        var buffer = new byte[4];
        foreach (var position in new[] { 390, 100, 79, 78, 17, 15, 0 })
        {
            stream.Seek(position, SeekOrigin.Begin);
            Assert.Equal(data[position], stream.ReadByte());

            stream.Seek(position, SeekOrigin.Begin);
            Assert.Equal(4, stream.Read(buffer));
            Assert.Equal(data.AsSpan(position, 4).ToArray(), buffer);
        }
    }

    [Theory]
    [InlineData(300)]
    [InlineData(80)]
    [InlineData(50)]
    [InlineData(16)]
    [InlineData(1)]
    public void SmallReads_AfterTruncation(int length)
    {
        var data = CreateData(400);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);

        // Move the cursor to the last segment
        stream.Position = 399;
        Assert.Equal(data[399], stream.ReadByte());

        stream.SetLength(length);
        Assert.Equal(-1, stream.ReadByte());

        stream.Position = length - 1;
        Assert.Equal(data[length - 1], stream.ReadByte());
        Assert.Equal(-1, stream.ReadByte());

        var newData = CreateData(100, seed: 1);
        stream.Write(newData);
        stream.Position = length - 1;
        Assert.Equal(data[length - 1], stream.ReadByte());

        var buffer = new byte[4];
        Assert.Equal(4, stream.Read(buffer));
        Assert.Equal(newData.AsSpan(0, 4).ToArray(), buffer);
        Assert.Equal([.. data.AsSpan(0, length), .. newData], stream.ToArray());
    }

    [Fact]
    public void SmallReads_AfterCapacityShrink()
    {
        var data = CreateData(100);
        using var stream = new PooledMemoryStream(SmallTiers(), initialCapacity: 600);
        stream.Write(data);
        stream.Position = 99;
        Assert.Equal(data[99], stream.ReadByte());

        stream.Capacity = 100;
        Assert.Equal(-1, stream.ReadByte());

        stream.Position = 98;
        var buffer = new byte[4];
        Assert.Equal(2, stream.Read(buffer));
        Assert.Equal(data.AsSpan(98, 2).ToArray(), buffer.AsSpan(0, 2).ToArray());

        stream.Position = 0;
        Assert.Equal(data[0], stream.ReadByte());

        stream.Position = 100;
        stream.Write(data);
        Assert.Equal([.. data, .. data], stream.ToArray());
    }

    [Fact]
    public void Write_ExactlyTheRemainingRoomOfABlock()
    {
        var data = CreateData(17);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data.AsSpan(0, 10));
        var capacity = stream.Capacity;

        stream.Write(data.AsSpan(10, capacity - 10));
        Assert.Equal(capacity, stream.Length);
        Assert.Equal(capacity, stream.Position);
        Assert.Equal(capacity, stream.Capacity);

        stream.Write(data.AsSpan(0, 1));
        Assert.Equal(capacity + 1, stream.Length);
        Assert.True(stream.Capacity > capacity);
        Assert.Equal([.. data.AsSpan(0, 10), .. data.AsSpan(10, capacity - 10), data[0]], stream.ToArray());
    }

    [Fact]
    public void Write_FromExposedBuffer_AtTheEnd_OverlappingTheDestination()
    {
        var data = CreateData(6);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);

        // The source starts in the contents and ends in the free space the write fills
        var buffer = stream.GetBuffer();
        Assert.Equal(6, stream.Position);
        stream.Write(buffer.AsSpan(2, 8));

        Assert.Equal([.. data, .. data.AsSpan(2), 0, 0, 0, 0], stream.ToArray());
        Assert.Equal(14, stream.Position);
        Assert.Same(buffer, stream.GetBuffer());
    }

    [Fact]
    public void Seek_FromAllOrigins()
    {
        using var stream = new PooledMemoryStream();
        stream.Write(CreateData(100));

        Assert.Equal(10, stream.Seek(10, SeekOrigin.Begin));
        Assert.Equal(15, stream.Seek(5, SeekOrigin.Current));
        Assert.Equal(90, stream.Seek(-10, SeekOrigin.End));
        Assert.Throws<IOException>(() => { stream.Seek(-1, SeekOrigin.Begin); });
    }

    [Fact]
    public void Position_AboveArrayMaxLength_IsAllowed()
    {
        // The storage is a chain of blocks, so the stream is not bounded by the length of a single array.
        using var stream = new PooledMemoryStream();

        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);

        stream.Position = (long)Array.MaxLength + 1;
        Assert.Equal((long)Array.MaxLength + 1, stream.Position);

        stream.Position = long.MaxValue;
        Assert.Equal(long.MaxValue, stream.Position);
    }

    [Fact]
    public void Seek_AboveArrayMaxLength_IsAllowed()
    {
        using var stream = new PooledMemoryStream();
        stream.Write(CreateData(100));

        Assert.Equal(long.MaxValue, stream.Seek(long.MaxValue, SeekOrigin.Begin));
        Assert.Equal((long)Array.MaxLength + 1, stream.Seek((long)Array.MaxLength + 1, SeekOrigin.Begin));
        Assert.Equal(Array.MaxLength + 100L, stream.Seek(Array.MaxLength, SeekOrigin.End));
    }

    [Fact]
    public void Seek_PastInt64MaxValue_Throws()
    {
        using var stream = new PooledMemoryStream();
        stream.Write(CreateData(100));

        stream.Position = long.MaxValue - 10;
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Seek(11, SeekOrigin.Current));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Seek(long.MaxValue, SeekOrigin.End));
        Assert.Equal(long.MaxValue - 10, stream.Position);
    }

    [Fact]
    public void SetLength_AboveArrayMaxLength_IsNotRejected()
    {
        // The length is only validated against the range of Int64; the actual allocation is what bounds the stream.
        using var stream = new PooledMemoryStream();

        Assert.Throws<ArgumentOutOfRangeException>(() => stream.SetLength(-1));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void WriteAtFarPosition_Throws_InsteadOfAllocatingForever()
    {
        // Regression: WriteCore guarded with "_position + count > limit", which overflows to a negative value near
        // long.MaxValue. The guard passed and the write fell into an unbounded zero-fill loop that never returned.
        using var stream = new PooledMemoryStream();

        stream.Position = long.MaxValue;
        Assert.Throws<IOException>(() => stream.WriteByte(1));
        Assert.Throws<IOException>(() => stream.Write(CreateData(10)));

        stream.Position = long.MaxValue - 5;
        Assert.Throws<IOException>(() => stream.Write(CreateData(10)));
    }

    [Fact]
    public void Overwrite_InTheMiddle()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(CreateData(100, seed: 2));

        stream.Position = 20;
        var overwrite = CreateData(50, seed: 99);
        stream.Write(overwrite);

        var result = stream.ToArray();
        Assert.HasCount(100, result);
        Assert.Equal(overwrite, result.AsSpan(20, overwrite.Length));
    }

    [Fact]
    public void SeekPastEnd_ThenWrite_ZeroFillsGap()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write("abc"u8);

        stream.Position = 20;
        stream.Write("xyz"u8);

        var result = stream.ToArray();
        Assert.HasCount(23, result);
        Assert.Equal("abc"u8, result.AsSpan()[0..3]);
        Assert.All(result.AsSpan()[3..20], b => Assert.Equal(0, b));
        Assert.Equal("xyz"u8, result.AsSpan()[20..23]);
    }

    [Fact]
    public void SetLength_Grow_ZeroFills()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(CreateData(10, seed: 3));

        stream.SetLength(100);
        Assert.Equal(100, stream.Length);

        var result = stream.ToArray();
        Assert.HasCount(100, result);
        Assert.All(result.AsSpan()[10..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void SetLength_Shrink_Truncates()
    {
        var data = CreateData(1000, seed: 4);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);

        stream.SetLength(37);
        Assert.Equal(37, stream.Length);
        Assert.Equal(37, stream.Position);
        Assert.Equal(data.AsSpan(0, 37), stream.ToArray());
    }

    [Fact]
    public void Capacity_GrowsAndStaysAtLeastLength()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Capacity = 500;
        Assert.True(stream.Capacity >= 500);

        stream.Write(CreateData(500, seed: 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Capacity = 10);
    }

    [Fact]
    public void Capacity_ReservedBlocksAreFilledBeforeRentingMore()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4, 16] };
        using var stream = new PooledMemoryStream(options, initialCapacity: 20);
        Assert.Equal(20, stream.Capacity);

        // The reservation is a 16-byte block followed by a 4-byte one. Appends used to target the last block only,
        // so these 20 bytes filled the 4-byte block and then rented another 16 instead of using the reserved one.
        var data = CreateData(20, seed: 20);
        stream.Write(data);

        Assert.Equal(20, stream.Capacity);
        Assert.Equal(20, stream.Length);
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void Capacity_ReservedOnAnExistingStream_IsUsedByLaterWrites()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [16, 64] };
        using var stream = new PooledMemoryStream(options);
        var first = CreateData(10, seed: 21);
        stream.Write(first);

        stream.Capacity = 200;
        var capacity = stream.Capacity;

        var second = CreateData(capacity - first.Length, seed: 22);
        stream.Write(second);

        Assert.Equal(capacity, stream.Capacity);
        Assert.Equal(capacity, stream.Length);
        Assert.Equal([.. first, .. second], stream.ToArray());
    }

    [Fact]
    public void IBufferWriter_FillsReservedBlocksBeforeRentingMore()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [16, 64] };
        using var stream = new PooledMemoryStream(options, initialCapacity: 128);
        var capacity = stream.Capacity;
        IBufferWriter<byte> writer = stream;

        for (var i = 0; i < capacity / 16; i++)
        {
            writer.GetSpan(16)[..16].Fill((byte)i);
            writer.Advance(16);
        }

        Assert.Equal(capacity, stream.Capacity);
        Assert.Equal(capacity, stream.Length);

        var result = stream.ToArray();
        for (var i = 0; i < result.Length; i++)
            Assert.Equal((byte)(i / 16), result[i]);
    }

    [Fact]
    public void IBufferWriter_LargeRequest_DoesNotStrandReservedBlocks()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [16, 64] };
        using var stream = new PooledMemoryStream(options, initialCapacity: 128);
        IBufferWriter<byte> writer = stream;

        // Larger than any reserved block, so a new one is rented; the reserved blocks must stay usable behind it.
        writer.GetSpan(200)[..200].Fill(1);
        writer.Advance(200);
        var capacity = stream.Capacity;

        stream.Write(CreateData(128, seed: 23));

        Assert.Equal(capacity, stream.Capacity);
        Assert.Equal(328, stream.Length);
    }

    [Fact]
    public void Constructor_WithInitialCapacity()
    {
        using var stream = new PooledMemoryStream(1234);
        Assert.True(stream.Capacity >= 1234);
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(4097)]
    [InlineData(5000)]
    [InlineData(70_000)]
    [InlineData(1024 * 1024)]
    public void Constructor_WithInitialCapacity_ComposesTiersInsteadOfRoundingUp(int initialCapacity)
    {
        using var stream = new PooledMemoryStream(initialCapacity);

        // The reservation is built from configured tiers, so the excess stays below the smallest tier (4 KiB by
        // default). It used to round the whole request up to the next tier: 70_000 reserved 1 MiB.
        Assert.True(stream.Capacity >= initialCapacity);
        Assert.True(stream.Capacity - initialCapacity < 4096);
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(1000)]
    [InlineData(100_000)]
    public void ToArray_GetBuffer_TryGetBuffer_WriteTo(int length)
    {
        var data = CreateData(length, seed: length);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);

        Assert.Equal(data, stream.ToArray());

        var buffer = stream.GetBuffer();
        Assert.HasCountGreaterThanOrEqual(length, buffer);
        Assert.Equal(data, buffer.AsSpan(0, length).ToArray());

        Assert.True(stream.TryGetBuffer(out var segment));
        Assert.HasCount(length, segment);
        Assert.Equal(data, segment.AsSpan().ToArray());

        using var target = new MemoryStream();
        stream.WriteTo(target);
        Assert.Equal(data, target.ToArray());
    }

    [Fact]
    public void GetBuffer_DoesNotExposeBytesLeftByAnotherStream()
    {
        // Unique tier size so this test owns its pool bucket and deterministically rents the same array back.
        var options = new PooledMemoryStreamOptions { BufferSizes = [4111] };

        using (var first = new PooledMemoryStream(options))
        {
            first.Write(CreateData(4111, seed: 77));
        }

        using var second = new PooledMemoryStream(options);
        var data = CreateData(10, seed: 1);
        second.Write(data);

        var buffer = second.GetBuffer();
        Assert.Equal(data, buffer.AsSpan(0, data.Length).ToArray());
        Assert.Equal(new byte[buffer.Length - data.Length], buffer.AsSpan(data.Length).ToArray());
    }

    [Fact]
    public void GetBuffer_AfterConsolidatingSegments_DoesNotExposeBytesLeftByAnotherStream()
    {
        // Both streams consolidate into the same 4139-byte bucket, so the second one rents the first one's array.
        var options = new PooledMemoryStreamOptions { BufferSizes = [16, 4139] };

        using (var first = new PooledMemoryStream(options))
        {
            first.Write(CreateData(300, seed: 55));
            first.GetBuffer();
        }

        using var second = new PooledMemoryStream(options);
        var data = CreateData(20, seed: 2);
        second.Write(data);

        var buffer = second.GetBuffer();
        Assert.Equal(data, buffer.AsSpan(0, data.Length).ToArray());
        Assert.Equal(new byte[buffer.Length - data.Length], buffer.AsSpan(data.Length).ToArray());
    }

    [Fact]
    public void GetBuffer_ThenShrink_HeldBufferIsNotRentedByAnotherStream()
    {
        // Unique tier size so this test owns its pool bucket: before the fix, the other stream rented the held array.
        var options = new PooledMemoryStreamOptions { BufferSizes = [4127] };
        var data = CreateData(100, seed: 3);

        var stream = new PooledMemoryStream(options);
        stream.Write(data);
        var held = stream.GetBuffer();

        stream.SetLength(0);
        stream.Capacity = 0;

        using var other = new PooledMemoryStream(options);
        other.Write(CreateData(100, seed: 4));
        Assert.NotSame(held, other.GetBuffer());
        Assert.Equal(data, held.AsSpan(0, data.Length).ToArray());

        // The shrunk stream keeps working, and disposing it returns the held array to the pool.
        var newData = CreateData(50, seed: 5);
        stream.Write(newData);
        Assert.Equal(newData, stream.ToArray());
        stream.Dispose();

        using var third = new PooledMemoryStream(options);
        third.Write(CreateData(10));
        Assert.Same(held, third.GetBuffer());
    }

    [Fact]
    public void GetBuffer_ThenGrowAndConsolidate_HeldBufferIsNotRentedByAnotherStream()
    {
        // The first GetBuffer exposes a 23-byte block; growing past it and calling TryGetBuffer consolidates into a
        // 4153-byte array. Unique tier sizes so this test owns its pool buckets.
        var options = new PooledMemoryStreamOptions { BufferSizes = [23, 4153] };
        var first = CreateData(10, seed: 6);
        var second = CreateData(20, seed: 7);

        using var stream = new PooledMemoryStream(options);
        stream.Write(first);
        var held = stream.GetBuffer();
        Assert.HasCount(23, held);

        stream.Write(second);
        Assert.True(stream.TryGetBuffer(out var consolidated));
        Assert.NotSame(held, consolidated.Array);
        Assert.Equal([.. first, .. second], consolidated.ToArray());

        for (var i = 0; i < 2; i++)
        {
            using var other = new PooledMemoryStream(options);
            other.Write(CreateData(10, seed: 8 + i));
            Assert.NotSame(held, other.GetBuffer());
        }

        Assert.Equal(first, held.AsSpan(0, first.Length).ToArray());
    }

    [Fact]
    public void GetBuffer_OnGrowingStream_DoesNotKeepThePreviousArraysAlive()
    {
        using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [4241] });
        var references = GetBufferWhileGrowing(stream);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // The stream only uses the last array
        Assert.HasCountGreaterThan(2, references);
        Assert.All(references.SkipLast(1), reference => Assert.False(reference.TryGetTarget(out _)));

        // Not inlined, so that no local of the test references an array
        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<WeakReference<byte[]>> GetBufferWhileGrowing(PooledMemoryStream stream)
        {
            var result = new List<WeakReference<byte[]>>();
            byte[]? previous = null;
            for (var i = 0; i < 20; i++)
            {
                stream.Write(CreateData(4241, seed: i));
                var buffer = stream.GetBuffer();
                if (!ReferenceEquals(buffer, previous))
                    result.Add(new WeakReference<byte[]>(buffer));

                previous = buffer;
            }

            return result;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetBuffer_OnGrowingStream_GrowsGeometrically(bool useBufferWriter)
    {
        const int ChunkSize = 1000;
        const int ChunkCount = 1000;

        using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [64, 4243] });
        IBufferWriter<byte> writer = stream;
        using var expected = new MemoryStream();
        var sizes = new List<int>();
        for (var i = 0; i < ChunkCount; i++)
        {
            var chunk = CreateData(ChunkSize, seed: i);
            expected.Write(chunk);
            if (useBufferWriter)
            {
                chunk.CopyTo(writer.GetSpan(chunk.Length));
                writer.Advance(chunk.Length);
            }
            else
            {
                stream.Write(chunk);
            }

            var buffer = stream.GetBuffer();
            if (sizes.Count == 0 || sizes[^1] != buffer.Length)
                sizes.Add(buffer.Length);
        }

        Assert.Equal(expected.ToArray(), stream.ToArray());
        for (var i = 1; i < sizes.Count; i++)
            Assert.True(sizes[i] >= sizes[i - 1] * 2L);

        // The arrays were all allocated for a contents of at most twice the length, and each one doubles the previous one
        Assert.True(sizes.Sum(size => (long)size) <= 5L * ChunkSize * ChunkCount);
    }

    [Fact]
    public void GetBuffer_WithReservedCapacity_DoesNotCopy()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(CreateData(10));
        var buffer = stream.GetBuffer();

        for (var i = 0; i < 10; i++)
        {
            stream.Capacity += 1;
            Assert.Same(buffer, stream.GetBuffer());
        }

        stream.Write(CreateData(100, seed: 1));
        Assert.Equal([.. CreateData(10), .. CreateData(100, seed: 1)], stream.ToArray());
    }

    [Fact]
    public void GetBuffer_ThenLargerBlockInsertedBeforeIt_HeldBufferIsNotRentedByAnotherStream()
    {
        // The region does not fit in the held array, so its block is inserted before it, and has all the contents
        var options = new PooledMemoryStreamOptions { BufferSizes = [4253, 8513] };
        var stream = new PooledMemoryStream(options);
        stream.Write(CreateData(10, seed: 1));
        var held = stream.GetBuffer();

        stream.SetLength(0);
        IBufferWriter<byte> writer = stream;
        writer.GetSpan(5000)[0] = 1;
        writer.Advance(1);
        Assert.NotSame(held, stream.GetBuffer());
        stream.Capacity = 1;

        using var other = new PooledMemoryStream(options);
        other.Write(CreateData(10, seed: 2));
        Assert.NotSame(held, other.GetBuffer());
        Assert.Equal([1], stream.ToArray());
        stream.Dispose();
    }

    [Theory]
    [InlineData(new[] { 4096 }, 4096)]
    [InlineData(new[] { 16 }, 128)]
    public void GetBuffer_CalledAgain_ZeroesTheBytesPastTheLength(int[] bufferSizes, int minimumBufferLength)
    {
        using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [.. bufferSizes] });
        stream.Write(CreateData(60));
        stream.GetBuffer();
        stream.Write(CreateData(5));
        var buffer = stream.GetBuffer();
        Assert.HasCountGreaterThanOrEqual(minimumBufferLength, buffer);
        AssertZeroedPastTheLength();

        // The end of the block is dirty after a truncation...
        stream.Write(CreateData(20));
        stream.SetLength(30);
        AssertZeroedPastTheLength();

        stream.Write(CreateData(20));
        stream.SetLength(0);
        stream.WriteByte(1);
        AssertZeroedPastTheLength();

        // ...and after a write to a region that is not entirely added to the stream
        IBufferWriter<byte> writer = stream;
        writer.GetSpan(50).Fill(0xAB);
        writer.Advance(3);
        AssertZeroedPastTheLength();

        // The caller can still write to the region after the call
        var span = writer.GetSpan(50);
        AssertZeroedPastTheLength();
        span.Fill(0xCD);
        writer.Advance(2);
        AssertZeroedPastTheLength();

        void AssertZeroedPastTheLength()
        {
            Assert.Same(buffer, stream.GetBuffer());
            Assert.False(buffer.AsSpan((int)stream.Length).ContainsAnyExcept((byte)0));
        }
    }

    [Fact]
    public void GetBuffer_CalledAgain_KeepsTheBytesTheCallerWrotePastTheLength()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.WriteByte(1);
        var buffer = stream.GetBuffer();
        stream.Position = 0;
        Assert.Equal(1, stream.Read(buffer, 1, 1));

        Assert.Same(buffer, stream.GetBuffer());
        Assert.Equal([1, 1, 0], buffer.AsSpan(0, 3).ToArray());

        // These bytes never become a part of the contents
        stream.SetLength(3);
        Assert.Equal([1, 0, 0], stream.ToArray());
    }

    [Fact]
    public void IBufferWriter_ReservedRegion_ThenShrinkCapacity_IsNotRentedByAnotherStream()
    {
        // Unique tier size so this test owns its pool bucket: before the fix, the empty block holding the region went
        // back to the pool and the other stream rented it.
        var options = new PooledMemoryStreamOptions { BufferSizes = [4159] };
        var data = CreateData(100, seed: 11);

        using var stream = new PooledMemoryStream(options);
        IBufferWriter<byte> writer = stream;
        var memory = writer.GetMemory(data.Length);
        stream.Capacity = 0;

        using var other = new PooledMemoryStream(options);
        IBufferWriter<byte> otherWriter = other;
        Assert.False(memory.Span.Overlaps(otherWriter.GetSpan(1)));

        data.CopyTo(memory);
        writer.Advance(data.Length);
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void IBufferWriter_ReservedRegion_ThenSetLength_IsNotRentedByAnotherStream()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4177] };

        using var stream = new PooledMemoryStream(options);
        stream.Write(CreateData(4177, seed: 12));
        IBufferWriter<byte> writer = stream;
        var memory = writer.GetMemory(10);
        stream.SetLength(10);

        using var other = new PooledMemoryStream(options);
        IBufferWriter<byte> otherWriter = other;
        Assert.False(memory.Span.Overlaps(otherWriter.GetSpan(1)));
    }

    [Fact]
    public void IBufferWriter_ReservedRegion_ThenGetBuffer_IsNotRentedByAnotherStream()
    {
        // The data fills two 29-byte blocks and the region needs more, so it is a third 4201-byte block, which GetBuffer
        // consolidates away.
        var options = new PooledMemoryStreamOptions { BufferSizes = [29, 4201] };
        var data = CreateData(29 * 2, seed: 13);

        using var stream = new PooledMemoryStream(options);
        stream.Write(data);
        IBufferWriter<byte> writer = stream;
        var memory = writer.GetMemory(100);
        Assert.HasCount(4201, (ReadOnlySpan<byte>)memory.Span);
        Assert.Equal(data, stream.GetBuffer().AsSpan(0, data.Length).ToArray());

        using var other = new PooledMemoryStream(options);
        IBufferWriter<byte> otherWriter = other;
        var otherSpan = otherWriter.GetSpan(30);
        Assert.HasCount(4201, (ReadOnlySpan<byte>)otherSpan);
        Assert.False(memory.Span.Overlaps(otherSpan));
    }

    [Fact]
    public void CopyTo_FromCurrentPosition()
    {
        var data = CreateData(1000, seed: 6);
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(data);
        stream.Position = 100;

        using var target = new MemoryStream();
        stream.CopyTo(target);

        Assert.Equal(data.AsSpan(100), target.ToArray());
        Assert.Equal(stream.Length, stream.Position);
    }

    [Fact]
    public async Task CopyToAsync_FromCurrentPosition()
    {
        var data = CreateData(1000, seed: 7);
        await using var stream = new PooledMemoryStream(SmallTiers());
        await stream.WriteAsync(data);
        stream.Position = 250;

        using var target = new MemoryStream();
        await stream.CopyToAsync(target);

        Assert.Equal(data.AsSpan(250), target.ToArray());
    }

    [Fact]
    public async Task CopyToAsync_DisposedDuringWrite_ArrayIsNotRentedByAnotherStream()
    {
        // Unique tier size so this test owns its pool bucket: before the fix, the other stream rented the array the
        // destination was still reading.
        var options = new PooledMemoryStreamOptions { BufferSizes = [4211] };
        var data = CreateData(4211 * 2, seed: 20);
        var stream = new PooledMemoryStream(options);
        stream.Write(data);
        stream.Position = 0;

        using var destination = new BlockingWriteStream();
        var copy = stream.CopyToAsync(destination);
        var pending = await destination.WriteStarted;
        stream.Dispose();

        using (var other = new PooledMemoryStream(options))
        {
            other.Write(CreateData(4211 * 2, seed: 21));
        }

        Assert.Equal(data.AsSpan(0, 4211).ToArray(), pending.ToArray());

        destination.CompleteWrite();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => copy);
    }

    [Fact]
    public async Task CopyToAsync_OverlappingCopies_ArrayIsNotReturnedWhileTheStreamOwnsIt()
    {
        // Both copies start with a pending write of the same array. Before the fix, the second write to complete
        // returned that array to the pool although the stream still owned it.
        var options = new PooledMemoryStreamOptions { BufferSizes = [4229] };
        var data = CreateData(4229 * 2, seed: 25);
        await using var stream = new PooledMemoryStream(options);
        stream.Write(data);
        stream.Position = 0;

        using var firstDestination = new BlockingWriteStream();
        using var secondDestination = new BlockingWriteStream();
        var firstCopy = stream.CopyToAsync(firstDestination);
        stream.Position = 0; // CopyToAsync moves the position to the end before its first write
        var secondCopy = stream.CopyToAsync(secondDestination);
        await firstDestination.WriteStarted;
        await secondDestination.WriteStarted;

        firstDestination.CompleteWrite();
        await firstCopy;
        secondDestination.CompleteWrite();
        await secondCopy;

        using (var other = new PooledMemoryStream(options))
        {
            other.Write(CreateData(4229 * 2, seed: 26));
        }

        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public async Task CopyToAsync_TruncatedDuringWrite_ArrayIsNotRentedByAnotherStream()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4219] };
        var data = CreateData(4219 * 2, seed: 22);
        await using var stream = new PooledMemoryStream(options);
        stream.Write(data);
        stream.Position = 0;

        using var destination = new BlockingWriteStream();
        var copy = stream.CopyToAsync(destination);
        var pending = await destination.WriteStarted;
        stream.SetLength(0);
        stream.Write(CreateData(4219 * 2, seed: 23));

        using (var other = new PooledMemoryStream(options))
        {
            other.Write(CreateData(4219 * 2, seed: 24));
        }

        Assert.Equal(data.AsSpan(0, 4219).ToArray(), pending.ToArray());

        destination.CompleteWrite();
        await copy;
        Assert.Equal(data.AsSpan(0, 4219).ToArray(), destination.Written.ToArray());
    }

    [Fact]
    public async Task CopyToAsync_GetBufferDuringWrite_ArrayGoesBackToThePoolAfterTheWrite()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4259] };
        var data = CreateData(4259 * 2, seed: 27);
        await using var stream = new PooledMemoryStream(options);
        stream.Write(data);
        stream.Position = 0;

        using var destination = new BlockingWriteStream();
        var copy = stream.CopyToAsync(destination);
        var pending = await destination.WriteStarted;
        Assert.Equal(data, stream.GetBuffer().AsSpan(0, data.Length).ToArray());

        // Only the second block is in the pool while the write is pending
        using (var other = new PooledMemoryStream(options))
        {
            other.Write(CreateData(4259 * 2, seed: 28));
        }

        Assert.Equal(data.AsSpan(0, 4259).ToArray(), pending.ToArray());

        destination.CompleteWrite();
        await copy;
        Assert.Equal(data, destination.Written.ToArray());
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 10)]
    [InlineData(false, 0)]
    [InlineData(false, 10)]
    public async Task CopyToAsync_TruncatedDuringWrite_ExposedBufferStaysTheStorage(bool getBufferBeforeCopy, int newLength)
    {
        var data = CreateData(100, seed: 29);
        var newData = CreateData(50, seed: 30);
        await using var stream = new PooledMemoryStream();
        stream.Write(data);
        stream.Position = 0;

        var buffer = getBufferBeforeCopy ? stream.GetBuffer() : null;
        using var destination = new BlockingWriteStream();
        var copy = stream.CopyToAsync(destination);
        var pending = await destination.WriteStarted;
        buffer ??= stream.GetBuffer();
        stream.SetLength(newLength);
        stream.Write(newData);

        Assert.Equal(newData, buffer.AsSpan(newLength, newData.Length).ToArray());
        Assert.Same(buffer, stream.GetBuffer());
        Assert.Equal(data, pending.ToArray());

        destination.CompleteWrite();
        await copy;
        Assert.Equal(data, destination.Written.ToArray());
    }

    [Fact]
    public async Task CopyToAsync_ExposedBufferLargerThanTheBlocks_CopiesEverything()
    {
        var data = CreateData(1000, seed: 31);
        await using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [8, 64] });
        stream.Write(data);
        stream.GetBuffer();
        stream.Position = 5;

        using var target = new MemoryStream();
        await stream.CopyToAsync(target);

        Assert.Equal(data.AsSpan(5), target.ToArray());
    }

    [Fact]
    public async Task AsyncReadWrite_RoundTrip()
    {
        var data = CreateData(5000, seed: 8);
        await using var stream = new PooledMemoryStream(SmallTiers());
        await stream.WriteAsync(data.AsMemory());

        stream.Position = 0;
        var read = new byte[data.Length];
        var total = 0;
        int n;
        while ((n = await stream.ReadAsync(read.AsMemory(total))) > 0)
            total += n;

        Assert.Equal(data, read);
    }

    [Fact]
    public async Task ReadAsync_ReusesTheTaskWhenTheCountRepeats()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(CreateData(200, seed: 6));
        stream.Position = 0;

        var buffer = new byte[10];
        var first = stream.ReadAsync(buffer, 0, buffer.Length);
        var second = stream.ReadAsync(buffer, 0, buffer.Length);

        Assert.Equal(10, await first);
        Assert.Equal(10, await second);
        Assert.Same(first, second);
    }

    [Fact]
    public void CopyToAsync_ValidatesArgumentsSynchronously()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        stream.Write(CreateData(50, seed: 7));

        // Block-bodied lambdas so these bind to Assert.Throws(Action): the point is that the exception is raised
        // before any task exists, which a faulted-task assertion could not tell apart.
        Task? task = null;
        Assert.Throws<ArgumentNullException>(() => { task = stream.CopyToAsync(destination: null!); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { task = stream.CopyToAsync(new MemoryStream(), bufferSize: 0); });
        Assert.Null(task);
    }

    [Fact]
    public void IBufferWriter_GetSpan_ReturnsAtLeastSizeHint_AndWritesAcrossBoundary()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        IBufferWriter<byte> writer = stream;

        var span = writer.GetSpan(20);
        Assert.HasCountGreaterThanOrEqual(20, span);
        for (var i = 0; i < 20; i++)
            span[i] = (byte)i;
        writer.Advance(20);

        Assert.Equal(20, stream.Length);
        Assert.Equal(20, stream.Position);

        var span2 = writer.GetSpan(10);
        Assert.HasCountGreaterThanOrEqual(10, span2);
        for (var i = 0; i < 10; i++)
            span2[i] = (byte)(100 + i);
        writer.Advance(10);

        var result = stream.ToArray();
        Assert.HasCount(30, result);
        for (var i = 0; i < 20; i++)
            Assert.Equal((byte)i, result[i]);
        for (var i = 0; i < 10; i++)
            Assert.Equal((byte)(100 + i), result[20 + i]);
    }

    [Fact]
    public void IBufferWriter_WorksWithUtf8JsonWriter()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        using (var json = new Utf8JsonWriter((IBufferWriter<byte>)stream))
        {
            json.WriteStartObject();
            json.WriteString("message", "hello");
            json.WriteNumber("value", 42);
            json.WriteEndObject();
        }

        Assert.Equal("""{"message":"hello","value":42}""", System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void IBufferWriter_Advance_PastReservedBuffer_Throws()
    {
        using var stream = new PooledMemoryStream(SmallTiers());
        IBufferWriter<byte> writer = stream;
        var spanLength = writer.GetSpan(8).Length;
        Assert.Throws<InvalidOperationException>(() => writer.Advance(spanLength + 1));
    }

    [Theory]
    [InlineData(new[] { 4096 })]
    [InlineData(new[] { 8, 16 })]
    public void SmallWrites_InterleavedWithTheOtherMembers(int[] bufferSizes)
    {
        using var pooled = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [.. bufferSizes] });
        using var reference = new MemoryStream();
        IBufferWriter<byte> writer = pooled;
        for (var i = 0; i < 200; i++)
        {
            pooled.WriteByte((byte)i);
            reference.WriteByte((byte)i);
            pooled.Write([(byte)i, 1, 2]);
            reference.Write([(byte)i, 1, 2]);
            switch (i % 9)
            {
                case 0:
                    Assert.Equal(reference.ToArray(), pooled.GetBuffer().AsSpan(0, (int)pooled.Length).ToArray());
                    break;
                case 1:
                    Assert.Equal(reference.ToArray(), pooled.ToArray());
                    break;
                case 2:
                    pooled.SetLength(pooled.Length - 2);
                    reference.SetLength(reference.Length - 2);
                    break;
                case 3:
                    pooled.SetLength(pooled.Length + 5);
                    reference.SetLength(reference.Length + 5);
                    pooled.Position = pooled.Length;
                    reference.Position = reference.Length;
                    break;
                case 4:
                    writer.GetSpan(3)[0] = 42;
                    writer.Advance(1);
                    reference.WriteByte(42);
                    break;
                case 5:
                    pooled.Capacity = (int)pooled.Length;
                    break;
                case 6:
                    // The write follows bytes the stream has already read
                    pooled.Position -= 3;
                    reference.Position -= 3;
                    Assert.Equal(reference.ReadByte(), pooled.ReadByte());
                    Assert.Equal(reference.ReadByte(), pooled.ReadByte());
                    Assert.Equal(reference.ReadByte(), pooled.ReadByte());
                    Assert.Equal(-1, pooled.ReadByte());
                    break;
                case 7:
                    using (var copy = new MemoryStream())
                    {
                        pooled.WriteTo(copy);
                        Assert.Equal(reference.ToArray(), copy.ToArray());
                    }

                    break;
                case 8:
                    pooled.Position -= 2;
                    reference.Position -= 2;
                    pooled.WriteByte(9);
                    reference.WriteByte(9);
                    pooled.Position = pooled.Length;
                    reference.Position = reference.Length;
                    break;
            }

            Assert.Equal(reference.Length, pooled.Length);
            Assert.Equal(reference.Position, pooled.Position);
        }

        Assert.Equal(reference.ToArray(), pooled.ToArray());
    }

    [Fact]
    public async Task Dispose_AfterSmallReadsAndWrites_ThenUse_Throws()
    {
        var stream = new PooledMemoryStream();
        stream.Write(CreateData(100));
        stream.WriteByte(1);
        stream.Position = 0;
        stream.ReadByte();
        stream.Dispose();

        var buffer = new byte[1];
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        Assert.Throws<ObjectDisposedException>(() => stream.Read(buffer, 0, 1));
        Assert.Throws<ObjectDisposedException>(() => stream.Read(buffer, 0, 0));
        Assert.Throws<ObjectDisposedException>(() => stream.WriteByte(1));
        Assert.Throws<ObjectDisposedException>(() => stream.Write(buffer, 0, 1));
        Assert.Throws<ObjectDisposedException>(() => stream.Write(buffer, 0, 0));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await stream.WriteAsync(buffer));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await stream.ReadAsync(buffer));
    }

    [Fact]
    public void Dispose_ThenUse_Throws()
    {
        var stream = new PooledMemoryStream();
        stream.Write(CreateData(10));
        stream.Dispose();

        Assert.Throws<ObjectDisposedException>(() => stream.WriteByte(1));
        Assert.Throws<ObjectDisposedException>(() => { stream.ReadByte(); });
        Assert.Throws<ObjectDisposedException>(() => { _ = stream.Position; });
        Assert.Throws<ObjectDisposedException>(() => { _ = stream.Length; });
    }

    [Fact]
    public void Pool_IsShared_AndReusesBuffers()
    {
        // Use a unique buffer size so this test owns its pool bucket.
        var options = new PooledMemoryStreamOptions { BufferSizes = [3989, 8192, 65536] };

        byte[] firstBuffer;
        using (var stream = new PooledMemoryStream(options))
        {
            stream.Write(CreateData(10));
            firstBuffer = stream.GetBuffer();
        }

        // After disposing, the buffer is returned to the shared pool and should be reused by the next stream.
        using var stream2 = new PooledMemoryStream(options);
        stream2.Write(CreateData(10));
        Assert.Same(firstBuffer, stream2.GetBuffer());
    }

    private static PooledBufferPool CreatePool() => new(idleTime: TimeSpan.FromHours(1), idleTimeUnderMemoryPressure: TimeSpan.FromHours(1));

    // Rents until the pool has to allocate: a new array is zeroed, and the returned ones start with a 1
    private static long GetRetainedBytes(PooledBufferPool pool, int size, bool isOversized)
    {
        var result = 0L;
        while (pool.Rent(size, isOversized)[0] == 1)
            result += size;

        return result;
    }

    private static void ReturnArrays(PooledBufferPool pool, int size, int count, bool isOversized, long maxRetainedBytes)
    {
        for (var i = 0; i < count; i++)
        {
            var array = new byte[size];
            array[0] = 1;
            pool.Return(array, isOversized, maxRetainedBytes, clear: false);
        }
    }

    [Fact]
    public void Pool_EachBlockSizeHasItsOwnLimit()
    {
        var pool = CreatePool();
        ReturnArrays(pool, size: 10, count: 20, isOversized: false, maxRetainedBytes: 100);
        ReturnArrays(pool, size: 30, count: 20, isOversized: false, maxRetainedBytes: 100);

        Assert.Equal(100, GetRetainedBytes(pool, size: 10, isOversized: false));
        Assert.Equal(90, GetRetainedBytes(pool, size: 30, isOversized: false));
    }

    [Fact]
    public void Pool_OversizedArraysShareOneLimit()
    {
        var pool = CreatePool();
        ReturnArrays(pool, size: 10, count: 20, isOversized: false, maxRetainedBytes: 100);
        for (var size = 20; size <= 200; size += 10)
            ReturnArrays(pool, size, count: 2, isOversized: true, maxRetainedBytes: 100);

        // The limit has room for two arrays of 20 bytes and two arrays of 30 bytes
        var retained = 0L;
        for (var size = 20; size <= 200; size += 10)
            retained += GetRetainedBytes(pool, size, isOversized: true);

        Assert.Equal(100, retained);
        Assert.Equal(100, GetRetainedBytes(pool, size: 10, isOversized: false));

        // Renting the arrays made room for others
        ReturnArrays(pool, size: 50, count: 3, isOversized: true, maxRetainedBytes: 100);
        Assert.Equal(100, GetRetainedBytes(pool, size: 50, isOversized: true));
    }

    [Fact]
    public void Pool_Trim_ReleasesTheUnusedArrays()
    {
        var pool = CreatePool();
        ReturnArrays(pool, size: 10, count: 5, isOversized: false, maxRetainedBytes: 100);
        ReturnArrays(pool, size: 50, count: 2, isOversized: true, maxRetainedBytes: 100);

        pool.Trim(TimeSpan.FromHours(1));
        Assert.Equal(50, GetRetainedBytes(pool, size: 10, isOversized: false));
        Assert.Equal(100, GetRetainedBytes(pool, size: 50, isOversized: true));

        ReturnArrays(pool, size: 10, count: 5, isOversized: false, maxRetainedBytes: 100);
        ReturnArrays(pool, size: 50, count: 2, isOversized: true, maxRetainedBytes: 100);
        pool.Trim(TimeSpan.Zero);
        Assert.Equal(0, GetRetainedBytes(pool, size: 10, isOversized: false));
        Assert.Equal(0, GetRetainedBytes(pool, size: 50, isOversized: true));

        // The released arrays no longer count toward the limits
        ReturnArrays(pool, size: 10, count: 20, isOversized: false, maxRetainedBytes: 100);
        ReturnArrays(pool, size: 50, count: 20, isOversized: true, maxRetainedBytes: 100);
        Assert.Equal(100, GetRetainedBytes(pool, size: 10, isOversized: false));
        Assert.Equal(100, GetRetainedBytes(pool, size: 50, isOversized: true));
    }

    [Fact]
    public void Pool_GarbageCollection_ReleasesTheUnusedArrays()
    {
        var pool = new PooledBufferPool(idleTime: TimeSpan.Zero, idleTimeUnderMemoryPressure: TimeSpan.Zero);

        // Twice: the callback must register itself again
        for (var i = 0; i < 2; i++)
        {
            ReturnArrays(pool, size: 10, count: 5, isOversized: false, maxRetainedBytes: 100);
            ReturnArrays(pool, size: 50, count: 2, isOversized: true, maxRetainedBytes: 100);

            GC.Collect();
            GC.WaitForPendingFinalizers();

            Assert.Equal(0, GetRetainedBytes(pool, size: 10, isOversized: false));
            Assert.Equal(0, GetRetainedBytes(pool, size: 50, isOversized: true));
        }
    }

    [Fact]
    public void Pool_ConcurrentReturns_DoNotExceedTheLimit()
    {
        var pool = CreatePool();
        Parallel.For(0, 1000, i =>
        {
            ReturnArrays(pool, size: 10 + (10 * (i % 3)), count: 1, isOversized: true, maxRetainedBytes: 100);
            if (i % 5 == 0)
                pool.Rent(10, isOversized: true);
        });

        var retained = GetRetainedBytes(pool, 10, isOversized: true) + GetRetainedBytes(pool, 20, isOversized: true) + GetRetainedBytes(pool, 30, isOversized: true);
        Assert.InRange(retained, 0, 100);
    }

    [Fact]
    public void Pool_RentedArrays_DoNotReduceTheLimit()
    {
        // The pool still counts the bytes of some rented arrays, and must release them before it rejects an array
        var pool = CreatePool();
        for (var i = 0; i < 3; i++)
        {
            ReturnArrays(pool, size: 10, count: 50, isOversized: false, maxRetainedBytes: 300);
            for (var j = 0; j < 25; j++)
                Assert.Equal((byte)1, pool.Rent(10, isOversized: false)[0]);

            ReturnArrays(pool, size: 10, count: 50, isOversized: false, maxRetainedBytes: 300);
            Assert.Equal(300, GetRetainedBytes(pool, size: 10, isOversized: false));
        }
    }

    [Fact]
    public void Pool_LowerLimit_IsCheckedWhenAnArrayComesBack()
    {
        var pool = CreatePool();
        ReturnArrays(pool, size: 10, count: 20, isOversized: false, maxRetainedBytes: 200);
        for (var i = 0; i < 5; i++)
            pool.Rent(10, isOversized: false);

        // 15 arrays remain, which is already more than this limit
        ReturnArrays(pool, size: 10, count: 5, isOversized: false, maxRetainedBytes: 100);
        Assert.Equal(150, GetRetainedBytes(pool, size: 10, isOversized: false));
    }

    [Fact]
    public void Pool_Trim_ReleasesTheBytesOfTheRentedArrays()
    {
        var pool = CreatePool();
        ReturnArrays(pool, size: 10, count: 10, isOversized: false, maxRetainedBytes: 100);
        Assert.Equal(100, GetRetainedBytes(pool, size: 10, isOversized: false));

        pool.Trim(TimeSpan.Zero);
        Assert.Equal(0, GetRetainedBytes(pool, size: 10, isOversized: false));

        ReturnArrays(pool, size: 10, count: 20, isOversized: false, maxRetainedBytes: 100);
        Assert.Equal(100, GetRetainedBytes(pool, size: 10, isOversized: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pool_ArraysReturnedOnOtherThreads_AreRented(bool isOversized)
    {
        var pool = CreatePool();
        for (var i = 0; i < 4; i++)
        {
            var thread = new Thread(() => ReturnArrays(pool, size: 10, count: 5, isOversized, maxRetainedBytes: 1000));
            thread.Start();
            thread.Join();
        }

        Assert.Equal(200, GetRetainedBytes(pool, size: 10, isOversized));
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(200)] // Most of the returned arrays are over the limit
    public void Pool_ConcurrentUse_NeverSharesAnArray(int maxRetainedBytes)
    {
        const int Size = 10;
        var pool = CreatePool();
        var exchanged = new ConcurrentQueue<byte[]>();
        var errors = 0;

        // The pool has about one set of slots per processor, so with more threads, several of them use the same slots
        var threads = new Thread[Math.Clamp(Environment.ProcessorCount * 3, 8, 200)];
        for (var i = 0; i < threads.Length; i++)
        {
            var id = (byte)(i + 1);
            threads[i] = new Thread(() =>
            {
                var state = (uint)id * 7919;
                var rented = new Stack<byte[]>();
                for (var j = 0; j < 20_000; j++)
                {
                    if (rented.Count < 20 && NextRandom(ref state, 2) == 0)
                    {
                        // The first byte is the thread that owns the array, or 0 when it is in the pool
                        var array = pool.Rent(Size, isOversized: false);
                        if (Interlocked.Exchange(ref array[0], id) != 0)
                            Interlocked.Increment(ref errors);

                        rented.Push(array);
                    }
                    else if (rented.TryPop(out var array))
                    {
                        if (Interlocked.Exchange(ref array[0], 0) != id)
                            Interlocked.Increment(ref errors);

                        // Some arrays go back to the pool from another thread
                        if (NextRandom(ref state, 4) == 0)
                        {
                            exchanged.Enqueue(array);
                            if (!exchanged.TryDequeue(out array))
                                continue;
                        }

                        pool.Return(array, isOversized: false, maxRetainedBytes, clear: false);
                    }

                    if (j % 1000 == 0)
                        pool.Trim(TimeSpan.Zero);
                }
            });
        }

        foreach (var thread in threads)
            thread.Start();

        foreach (var thread in threads)
            thread.Join();

        Assert.Equal(0, errors);

        // The count of the retained bytes is still exact: the pool is full with the expected number of arrays
        pool.Trim(TimeSpan.Zero);
        ReturnArrays(pool, Size, count: (maxRetainedBytes / Size) + 10, isOversized: false, maxRetainedBytes);
        Assert.Equal(maxRetainedBytes, GetRetainedBytes(pool, Size, isOversized: false));
    }

    [Fact]
    public void Streams_DisposedOnAnotherThread_KeepTheirContents()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [61, 509], ClearOnReturn = true, MaxRetainedBytesPerBucket = 4096 };
        using var streams = new BlockingCollection<(PooledMemoryStream Stream, byte[] Data)>(boundedCapacity: 32);
        var errors = 0;
        var producers = new Thread[4];
        var consumers = new Thread[4];
        for (var i = 0; i < producers.Length; i++)
        {
            var seed = i;
            producers[i] = new Thread(() =>
            {
                for (var j = 0; j < 2000; j++)
                {
                    var data = CreateData((j * 7) % 1500, seed + j);
                    var stream = new PooledMemoryStream(options);
                    stream.Write(data);
                    streams.Add((stream, data));
                }
            });
            consumers[i] = new Thread(() =>
            {
                foreach (var (stream, data) in streams.GetConsumingEnumerable())
                {
                    var buffer = stream.GetBuffer();
                    if (!buffer.AsSpan(0, data.Length).SequenceEqual(data) || buffer.AsSpan(data.Length).ContainsAnyExcept((byte)0))
                        Interlocked.Increment(ref errors);

                    stream.Dispose();
                }
            });
        }

        foreach (var thread in producers.Concat(consumers))
            thread.Start();

        foreach (var thread in producers)
            thread.Join();

        streams.CompleteAdding();
        foreach (var thread in consumers)
            thread.Join();

        Assert.Equal(0, errors);
    }

    [Fact]
    public void ClearOnReturn_ZeroesBufferWhenReturned()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4093, 8192, 65536], ClearOnReturn = true };

        byte[] buffer;
        using (var stream = new PooledMemoryStream(options))
        {
            var data = new byte[100];
            Array.Fill(data, (byte)0xAB);
            stream.Write(data);
            buffer = stream.GetBuffer();
            Assert.Equal((byte)0xAB, buffer[0]);
        }

        // Disposing returns the buffer to the pool and, because ClearOnReturn is set, zeroes it.
        Assert.All(buffer.AsSpan(0, 100), b => Assert.Equal(0, b));
    }

    [Fact]
    public void ClearOnReturn_ZeroesEveryReturnedBuffer()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4091], ClearOnReturn = true };
        for (var i = 0; i < 3; i++)
        {
            byte[] buffer;
            using (var stream = new PooledMemoryStream(options))
            {
                stream.Write(CreateData(100));
                buffer = stream.GetBuffer();
            }

            Assert.False(buffer.AsSpan().ContainsAnyExcept((byte)0));
        }
    }

    [Fact]
    public void MaxRetainedBytesPerBucket_Zero_NeverReusesABuffer()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4087], MaxRetainedBytesPerBucket = 0 };
        var buffers = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < 3; i++)
        {
            using var stream = new PooledMemoryStream(options);
            stream.WriteByte(1);
            Assert.True(buffers.Add(stream.GetBuffer()));
        }
    }

    [Fact]
    public void Options_AllowsArbitraryNumberOfTiers()
    {
        var data = CreateData(50_000, seed: 11);
        using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [4096, 131072, 1048576, 10485760] });
        stream.Write(data);
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void Options_SingleTier_UsesUniformBlocks()
    {
        var data = CreateData(1000, seed: 12);
        using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [64] });
        stream.Write(data);
        Assert.Equal(data, stream.ToArray());
    }

    [Theory]
    [InlineData(new[] { 20, 10, 30 })]
    [InlineData(new[] { 10, 9 })]
    [InlineData(new[] { 10, 10 })]
    public void Options_NonAscendingSizes_Throw(int[] sizes)
    {
        var options = new PooledMemoryStreamOptions();
        Assert.Throws<ArgumentException>(() => options.BufferSizes = [.. sizes]);
    }

    [Theory]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { -1, 10 })]
    public void Options_NonPositiveSizes_Throw(int[] sizes)
    {
        var options = new PooledMemoryStreamOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.BufferSizes = [.. sizes]);
    }

    [Theory]
    // Just past the point where "minimumSize + largest - 1" wraps int: used to return int.MinValue.
    [InlineData(2_146_435_073)]
    // Array.MaxLength itself: used to return -2146435072.
    [InlineData(2_147_483_591)]
    public void GetContiguousBlockSize_NearArrayMaxLength_StaysPositiveAndAtLeastTheRequest(int minimumSize)
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4096, 65536, 1024 * 1024] };

        var size = options.GetContiguousBlockSize(minimumSize);

        Assert.True(size >= minimumSize);
        Assert.True(size <= Array.MaxLength);
    }

    [Fact]
    public void GetContiguousBlockSize_AboveArrayMaxLength_Throws()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [4096, 65536, 1024 * 1024] };

        Assert.Throws<ArgumentOutOfRangeException>(() => options.GetContiguousBlockSize(int.MaxValue));
    }

    [Theory]
    [InlineData(1_000_000_000)]
    [InlineData(2_000_000_000)]
    public void GetContiguousBlockSize_WithAHugeSingleTier_DoesNotReturnZero(int tier)
    {
        // The overflow path only runs when minimumSize exceeds the largest tier, so reaching it needs a tier above
        // ~1 GiB. Exercised through the options object so the test costs no allocation.
        var options = new PooledMemoryStreamOptions { BufferSizes = [tier] };

        var size = options.GetContiguousBlockSize(tier + 1);

        Assert.True(size >= tier + 1);
        Assert.True(size <= Array.MaxLength);
    }

    [Fact]
    public void Options_Default_IsFrozen()
    {
        Assert.True(PooledMemoryStreamOptions.Default.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => PooledMemoryStreamOptions.Default.BufferSizes = [8]);
        Assert.Throws<InvalidOperationException>(() => PooledMemoryStreamOptions.Default.ClearOnReturn = true);
    }

    [Fact]
    public void Options_AreMutableBeforeUse_AndFrozenAfter()
    {
        var options = new PooledMemoryStreamOptions { BufferSizes = [32] };
        Assert.False(options.IsFrozen);

        // Mutation is allowed before the options are used.
        options.BufferSizes = [32, 128];

        using (var stream = new PooledMemoryStream(options))
        {
            Assert.True(options.IsFrozen);
        }

        // Even after the stream is disposed, the options remain frozen.
        Assert.Throws<InvalidOperationException>(() => options.BufferSizes = [64]);
        Assert.Throws<InvalidOperationException>(() => options.MaxRetainedBytesPerBucket = 0);
        Assert.Throws<InvalidOperationException>(() => options.ClearOnReturn = true);
    }

    [Fact]
    public void Options_SharedAcrossStreams_StayFrozen()
    {
        var options = new PooledMemoryStreamOptions();
        using var stream1 = new PooledMemoryStream(options);
        using var stream2 = new PooledMemoryStream(options); // already frozen, must not throw
        Assert.True(options.IsFrozen);
    }

    public static TheoryData<int[], int> WriteFromExposedBufferData
    {
        get
        {
            var data = new TheoryData<int[], int>();
            foreach (var writeKind in Enumerable.Range(0, 4))
            {
                data.Add([4096], writeKind);
                data.Add([4], writeKind);
                data.Add([4, 8], writeKind);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(WriteFromExposedBufferData))]
    public async Task Write_FromExposedBuffer_PreservesTheSource(int[] bufferSizes, int writeKind)
    {
        for (var length = 1; length <= 9; length++)
        {
            for (var position = 0; position <= length + 6; position++)
            {
                await using var initial = CreateStream(bufferSizes, length);
                var bufferLength = Math.Min(initial.GetBuffer().Length, 16);
                for (var start = 0; start <= bufferLength; start++)
                {
                    for (var count = 0; count <= bufferLength - start; count++)
                    {
                        await using var stream = CreateStream(bufferSizes, length);
                        var buffer = stream.GetBuffer();
                        var source = buffer.AsSpan(start, count).ToArray();
                        var expected = new byte[count is 0 && position <= length ? length : Math.Max(length, position + count)];
                        stream.ToArray().CopyTo(expected, 0);
                        source.CopyTo(expected, position);

                        stream.Position = position;
                        await WriteAsync(stream, buffer, start, count, writeKind);

                        Assert.Equal(expected, stream.ToArray());
                        Assert.Equal(position + count, stream.Position);
                    }
                }
            }
        }

        static PooledMemoryStream CreateStream(int[] bufferSizes, int length)
        {
            var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [.. bufferSizes] });
            stream.Write(CreateData(length, seed: 1));
            return stream;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Write_Empty_ExtendsTheStreamToThePosition(int writeKind)
    {
        await using var stream = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [4] });
        await WriteAsync(stream, [], 0, 0, writeKind);
        Assert.Equal(0, stream.Length);

        stream.Position = 6;
        await WriteAsync(stream, [], 0, 0, writeKind);
        Assert.Equal(new byte[6], stream.ToArray());
        Assert.Equal(6, stream.Position);

        stream.Position = 2;
        await WriteAsync(stream, [], 0, 0, writeKind);
        Assert.Equal(6, stream.Length);
        Assert.Equal(2, stream.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelfCopy_MatchesMemoryStream(bool wrapDestination)
    {
        for (var length = 0; length <= 10; length++)
        {
            for (var position = 0; position <= length + 5; position++)
            {
                for (var kind = 0; kind < 3; kind++)
                {
                    // Through a wrapper, WriteTo cannot know that it overwrites the stream it reads
                    if (wrapDestination && kind is 2 && position < length)
                        continue;

                    foreach (var extraCapacity in new[] { 0, 3, 20 })
                    {
                        var data = CreateData(length, seed: 2);
                        await using var pooled = new PooledMemoryStream(new PooledMemoryStreamOptions { BufferSizes = [4] });
                        pooled.Write(data);
                        pooled.Capacity = length + extraCapacity;
                        await CopyToSelfAsync(pooled, position, kind, wrapDestination);

                        await using var reference = new MemoryStream();
                        reference.Write(data);
                        await CopyToSelfAsync(reference, position, kind, wrapDestination);

                        Assert.Equal(reference.ToArray(), pooled.ToArray());
                        Assert.Equal(reference.Position, pooled.Position);
                    }
                }
            }
        }

        static async Task CopyToSelfAsync(MemoryStream stream, int position, int kind, bool wrapDestination)
        {
            stream.Position = position;
            await using var wrapper = new ForwardingStream(stream);
            Stream destination = wrapDestination ? wrapper : stream;
            switch (kind)
            {
                case 0:
                    stream.CopyTo(destination);
                    break;
                case 1:
                    await stream.CopyToAsync(destination);
                    break;
                default:
                    stream.WriteTo(destination);
                    break;
            }
        }
    }

    private static async Task WriteAsync(PooledMemoryStream stream, byte[] buffer, int offset, int count, int writeKind)
    {
        switch (writeKind)
        {
            case 0:
                stream.Write(buffer, offset, count);
                break;
            case 1:
                stream.Write(buffer.AsSpan(offset, count));
                break;
            case 2:
#pragma warning disable CA1835 // The overload is the subject of the test
                await stream.WriteAsync(buffer, offset, count, CancellationToken.None);
#pragma warning restore CA1835
                break;
            default:
                await stream.WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None);
                break;
        }
    }

    [Fact]
    public void ParityWithMemoryStream_RandomOperations()
    {
        var state = 12345u;
        using var pooled = new PooledMemoryStream(SmallTiers());
        using var reference = new MemoryStream();

        for (var i = 0; i < 2000; i++)
        {
            switch (NextRandom(ref state, 5))
            {
                case 0: // write
                    var data = CreateData(NextRandom(ref state, 100), seed: (int)NextRandom(ref state));
                    pooled.Write(data);
                    reference.Write(data);
                    break;
                case 1: // seek
                    var pos = NextRandom(ref state, (int)reference.Length + 50);
                    pooled.Position = pos;
                    reference.Position = pos;
                    break;
                case 2: // write byte
                    var b = (byte)NextRandom(ref state, 256);
                    pooled.WriteByte(b);
                    reference.WriteByte(b);
                    break;
                case 3: // set length
                    var len = NextRandom(ref state, (int)reference.Length + 100);
                    pooled.SetLength(len);
                    reference.SetLength(len);
                    break;
                case 4: // read
                    var count = NextRandom(ref state, 50);
                    var bufA = new byte[count];
                    var bufB = new byte[count];
                    var readA = pooled.Read(bufA, 0, count);
                    var readB = reference.Read(bufB, 0, count);
                    Assert.Equal(readB, readA);
                    Assert.Equal(bufB, bufA);
                    break;
            }

            Assert.Equal(reference.Length, pooled.Length);
            Assert.Equal(reference.Position, pooled.Position);
        }

        Assert.Equal(reference.ToArray(), pooled.ToArray());
    }

    [Fact]
    public void ParityWithMemoryStream_RandomCapacityAndBufferWriterOperations()
    {
        var state = 987u;
        using var pooled = new PooledMemoryStream(SmallTiers());
        IBufferWriter<byte> writer = pooled;
        using var reference = new MemoryStream();

        for (var i = 0; i < 2000; i++)
        {
            switch (NextRandom(ref state, 7))
            {
                case 0: // write
                    var data = CreateData(NextRandom(ref state, 100), seed: (int)NextRandom(ref state));
                    pooled.Write(data);
                    reference.Write(data);
                    break;
                case 1: // seek
                    var pos = NextRandom(ref state, (int)reference.Length + 50);
                    pooled.Position = pos;
                    reference.Position = pos;
                    break;
                case 2: // set length
                    var len = NextRandom(ref state, (int)reference.Length + 100);
                    pooled.SetLength(len);
                    reference.SetLength(len);
                    break;
                case 3: // read
                    var count = NextRandom(ref state, 50);
                    var bufA = new byte[count];
                    var bufB = new byte[count];
                    Assert.Equal(reference.Read(bufB, 0, count), pooled.Read(bufA, 0, count));
                    Assert.Equal(bufB, bufA);
                    break;
                case 4: // reserve capacity ahead of the writes
                    pooled.Capacity = (int)pooled.Length + NextRandom(ref state, 500);
                    break;
                case 5: // release the unused capacity
                    pooled.Capacity = (int)pooled.Length;
                    break;
                case 6: // append through IBufferWriter
                    var hint = NextRandom(ref state, 200);
                    var span = writer.GetSpan(hint);
                    Assert.HasCountGreaterThanOrEqual(Math.Max(hint, 1), span);

                    var advance = NextRandom(ref state, span.Length) + 1;
                    reference.Position = reference.Length;
                    for (var j = 0; j < advance; j++)
                    {
                        span[j] = (byte)(j + i);
                        reference.WriteByte((byte)(j + i));
                    }

                    writer.Advance(advance);
                    break;
            }

            Assert.Equal(reference.Length, pooled.Length);
            Assert.Equal(reference.Position, pooled.Position);
            Assert.True(pooled.Capacity >= pooled.Length);
        }

        Assert.Equal(reference.ToArray(), pooled.ToArray());
    }

    private sealed class BlockingWriteStream : Stream
    {
        private readonly TaskCompletionSource<ReadOnlyMemory<byte>> _writeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _writeCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ReadOnlyMemory<byte>> WriteStarted => _writeStarted.Task;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public MemoryStream Written { get; } = new();

        public void CompleteWrite() => _writeCompleted.TrySetResult();

        // Only the first write is pending until CompleteWrite: until then, the source memory may still be read
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _writeStarted.TrySetResult(buffer);
            await _writeCompleted.Task.ConfigureAwait(false);
            Written.Write(buffer.Span);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Written.Dispose();
            }

            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ForwardingStream(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => inner.WriteAsync(buffer, cancellationToken);
    }
}
