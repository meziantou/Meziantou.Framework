using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.BloomFilters.Fuzz;

/// <summary>
/// A snapshot that loads saves back to the same bytes, and any other input is rejected with an
/// <see cref="InvalidDataException"/>. On blocked filters, <c>AddRange</c> sets the same bits as <c>Add</c>, the union of
/// two filters has the bits of a filter built from both sets of values, and a snapshot gives back the same filter. A
/// counting filter uses the same positions as a Bloom filter of the same size.
/// </summary>
public static partial class BloomFiltersFuzzTargets
{
    private const int MaxValues = 4096;
    private const int SnapshotHeaderSize = 32;

    private static readonly byte[][] Tokens =
    FuzzDictionary.Binary([
        "MZBF",
        Token(0x01, 0x00), // format version, hash derivation version of the blocked filters
        Token(0x02, 0x00), // hash derivation version of the other filters
        Token(0x01), Token(0x02), Token(0x03), // filter kinds
        Token(0x04), Token(0x05), Token(0x06), Token(0x07), // hash algorithms
        Token(0x00, 0x02, 0x00, 0x00), // 512 hash functions
        Token(0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F), // long.MaxValue
        Token(0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x3F, 0x00), // the largest block count
    ]);

    /// <summary>
    /// <c>kind, snapshot</c>: <c>kind</c> picks the filter that loads the snapshot (Bloom, counting or blocked). A
    /// snapshot that loads saves back to the bytes it was read from; any other input throws an
    /// <see cref="InvalidDataException"/>.
    /// </summary>
    [FuzzTarget("bloomfilter-snapshot")]
    [FuzzSeedSource(nameof(GetSnapshotSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Snapshot(byte kindByte, ReadOnlySpan<byte> data)
    {
        var kind = kindByte % 3;
        var bytes = data.ToArray();

        // A seekable stream: the length is checked before the filter is allocated, so a corrupted size cannot allocate
        // more than the input
        using var stream = new MemoryStream(bytes, writable: false);
        byte[] saved;
        try
        {
            switch (kind)
            {
                case 0:
                    saved = Save(BloomFilter.Load(stream).Save);
                    break;
                case 1:
                    saved = Save(CountingBloomFilter.Load(stream).Save);
                    break;
                default:
                    var blockedFilter = BlockedBloomFilter.Load(stream);
                    saved = Save(blockedFilter.Save);

                    // At most 512 hash functions, so a lookup is cheap
                    _ = ((IBloomFilter)blockedFilter).MayContain(bytes.AsSpan());
                    _ = blockedFilter.GetEstimateCount();
                    break;
            }
        }
        catch (InvalidDataException)
        {
            return;
        }

        FuzzAssert.Equal(stream.Position, saved.LongLength, "The snapshot does not end where the loader stopped reading");
        FuzzAssert.True(saved.AsSpan().SequenceEqual(bytes.AsSpan(0, saved.Length)), "Saving a loaded snapshot does not give back its bytes");
    }

    /// <summary>
    /// <c>algorithm, blocks, hashes (2 bytes), split, values</c>: the values are 64-bit little-endian integers, the first
    /// <c>split</c> go to a filter, the others to a second one.
    /// </summary>
    [FuzzTarget("bloomfilter-blocked-operations")]
    [FuzzSeedSource(nameof(GetOperationSeeds))]
    internal static void BlockedOperations(byte algorithmByte, byte blockCountByte, byte hashCountByte1, byte hashCountByte2, byte split, ReadOnlySpan<byte> data)
    {
        var algorithm = algorithmByte % 3;
        var blockCount = 1 + (blockCountByte % 16);
        var hashCount = 1 + ((hashCountByte1 | (hashCountByte2 << 8)) % 512);

        var values = new ulong[Math.Min(MaxValues, data.Length / sizeof(ulong))];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt64LittleEndian(data[(i * sizeof(ulong))..]);
        }

        var first = values.AsSpan(0, Math.Min(split, values.Length)).ToArray();
        var second = values.AsSpan(first.Length).ToArray();
        var size = BlockedBloomFilterSize.CreateExact(blockCount, hashCount);
        var classicSize = BloomFilterSize.CreateExact(size.BitCount, hashCount);

        // AddRange sets the same bits as Add, on blocked and on classic filters
        var filter = Create(algorithm, size);
        var expected = Create(algorithm, size);
        AddRange(algorithm, filter, first, signed: (split & 1) is 0);
        Add(algorithm, expected, first);
        FuzzAssert.True(Save(filter.Save).AsSpan().SequenceEqual(Save(expected.Save)), "AddRange does not set the same bits as Add");

        var classicFilter = CreateClassic(algorithm, classicSize);
        var classicExpected = CreateClassic(algorithm, classicSize);
        AddRange(algorithm, classicFilter, values);
        Add(algorithm, classicExpected, values);
        FuzzAssert.True(Save(classicFilter.Save).AsSpan().SequenceEqual(Save(classicExpected.Save)), "AddRange of a Bloom filter does not set the same bits as Add");

        // The union has the bits of a filter built from both sets
        var other = Create(algorithm, size);
        AddRange(algorithm, other, second, signed: (split & 2) is 0);
        var otherSnapshot = Save(other.Save);
        Add(algorithm, expected, second);
        filter.UnionWith(other);
        var snapshot = Save(filter.Save);
        FuzzAssert.True(snapshot.AsSpan().SequenceEqual(Save(expected.Save)), "The union does not have the bits of a filter built from both sets");
        FuzzAssert.True(otherSnapshot.AsSpan().SequenceEqual(Save(other.Save)), "The union modified its source");
        foreach (var value in values)
        {
            FuzzAssert.True(MayContain(algorithm, filter, value), $"The union does not contain {value}");
        }

        // A snapshot gives back the same filter
        var restored = BlockedBloomFilter.Load(new MemoryStream(snapshot, writable: false));
        FuzzAssert.Equal(filter.GetType(), restored.GetType(), "The snapshot restored another type of filter");
        FuzzAssert.True(snapshot.AsSpan().SequenceEqual(Save(restored.Save)), "The restored filter does not save the same snapshot");
        foreach (var value in values)
        {
            FuzzAssert.True(MayContain(algorithm, restored, value), $"The restored filter does not contain {value}");
        }
    }

    /// <summary>
    /// <c>algorithm, positions (2 bytes), hashes, values</c>: the values are 64-bit little-endian integers. A Bloom filter
    /// and a counting filter of the same size derive the same positions from a value: a bit is set when its counter is not
    /// zero, and both filters give the same answers.
    /// </summary>
    [FuzzTarget("bloomfilter-positions")]
    [FuzzSeedSource(nameof(GetPositionSeeds))]
    internal static void Positions(byte algorithmByte, byte positionCountByte1, byte positionCountByte2, byte hashCountByte, ReadOnlySpan<byte> data)
    {
        var algorithm = algorithmByte % 3;
        var positionCount = 1 + (positionCountByte1 | (positionCountByte2 << 8));
        var hashCount = 1 + (hashCountByte % 64);
        var filter = CreateClassic(algorithm, BloomFilterSize.CreateExact(positionCount, hashCount));
        var countingFilter = CreateCounting(algorithm, CountingBloomFilterSize.CreateExact(positionCount, hashCount));

        // The second half of the values is not added
        var valueCount = data.Length / sizeof(ulong);
        for (var i = 0; i < valueCount / 2; i++)
        {
            var value = BinaryPrimitives.ReadUInt64LittleEndian(data[(i * sizeof(ulong))..]);
            ((IBloomFilter)filter).Add(value);
            ((ICountingBloomFilter)countingFilter).Add(value);
        }

        var bits = Save(filter.Save).AsSpan(SnapshotHeaderSize);
        var counters = Save(countingFilter.Save).AsSpan(SnapshotHeaderSize);
        for (var position = 0; position < positionCount; position++)
        {
            FuzzAssert.True(((bits[position >> 3] >> (position & 7)) & 1) == (counters[position] is 0 ? 0 : 1), $"The filters do not agree on the position {position} of {positionCount}");
        }

        for (var i = 0; i < valueCount; i++)
        {
            var value = BinaryPrimitives.ReadUInt64LittleEndian(data[(i * sizeof(ulong))..]);
            var mayContain = ((IBloomFilter)filter).MayContain(value);
            FuzzAssert.True(mayContain || i >= valueCount / 2, $"The filter does not contain {value}");
            FuzzAssert.True(mayContain == ((ICountingBloomFilter)countingFilter).MayContain(value), $"MayContain({value}) is not the same on both filters");
            FuzzAssert.True(mayContain == ((ICountingBloomFilter)countingFilter).GetEstimatedCount(value) > 0, $"MayContain({value}) and GetEstimatedCount({value}) do not agree");
        }
    }

    private static CountingBloomFilter CreateCounting(int algorithm, CountingBloomFilterSize size) => algorithm switch
    {
        0 => CountingBloomFilter.CreateXXHash32(size),
        1 => CountingBloomFilter.CreateXXHash64(size),
        _ => CountingBloomFilter.CreateXXHash128(size),
    };

    private static BlockedBloomFilter Create(int algorithm, BlockedBloomFilterSize size) => algorithm switch
    {
        0 => BlockedBloomFilter.CreateXXHash32(size),
        1 => BlockedBloomFilter.CreateXXHash64(size),
        _ => BlockedBloomFilter.CreateXXHash128(size),
    };

    private static BloomFilter CreateClassic(int algorithm, BloomFilterSize size) => algorithm switch
    {
        0 => BloomFilter.CreateXXHash32(size),
        1 => BloomFilter.CreateXXHash64(size),
        _ => BloomFilter.CreateXXHash128(size),
    };

    private static void AddRange(int algorithm, BlockedBloomFilter filter, ulong[] values, bool signed)
    {
        switch (filter)
        {
            case BlockedBloomFilterXXHash32 f when signed:
                f.AddRange(Array.ConvertAll(values, value => unchecked((int)value)));
                break;
            case BlockedBloomFilterXXHash32 f:
                f.AddRange(Array.ConvertAll(values, value => unchecked((uint)value)));
                break;
            case BlockedBloomFilterXXHash64 f when signed:
                f.AddRange(Array.ConvertAll(values, value => unchecked((long)value)));
                break;
            case BlockedBloomFilterXXHash64 f:
                f.AddRange(values);
                break;
            case BlockedBloomFilterXXHash128 f when signed:
                f.AddRange(Array.ConvertAll(values, value => unchecked((long)value)));
                break;
            case BlockedBloomFilterXXHash128 f:
                f.AddRange(values);
                break;
            default:
                FuzzAssert.Fail($"Unexpected algorithm {algorithm}");
                break;
        }
    }

    private static void AddRange(int algorithm, BloomFilter filter, ulong[] values)
    {
        switch (filter)
        {
            case BloomFilterXXHash32 f:
                f.AddRange(Array.ConvertAll(values, value => unchecked((uint)value)));
                break;
            case BloomFilterXXHash64 f:
                f.AddRange(values);
                break;
            case BloomFilterXXHash128 f:
                f.AddRange(values);
                break;
            default:
                FuzzAssert.Fail($"Unexpected algorithm {algorithm}");
                break;
        }
    }

    // A 32-bit algorithm adds 32-bit values: the signed and unsigned overloads hash the same bytes
    private static void Add(int algorithm, BlockedBloomFilter filter, ulong[] values)
    {
        var target = (IBloomFilter)filter;
        foreach (var value in values)
        {
            if (algorithm is 0)
            {
                target.Add(unchecked((uint)value));
            }
            else
            {
                target.Add(value);
            }
        }
    }

    private static void Add(int algorithm, BloomFilter filter, ulong[] values)
    {
        var target = (IBloomFilter)filter;
        foreach (var value in values)
        {
            if (algorithm is 0)
            {
                target.Add(unchecked((uint)value));
            }
            else
            {
                target.Add(value);
            }
        }
    }

    private static bool MayContain(int algorithm, BlockedBloomFilter filter, ulong value)
    {
        var target = (IBloomFilter)filter;
        return algorithm is 0 ? target.MayContain(unchecked((uint)value)) : target.MayContain(value);
    }

    private static byte[] Save(Action<Stream> save)
    {
        using var stream = new MemoryStream();
        save(stream);
        return stream.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSnapshotSeeds()
    {
        // The sizes of the snapshot unit tests: one bit, a partial word, whole words, several blocks
        foreach (var bitCount in (long[])[1, 63, 64, 65, 1000])
        {
            var filter = BloomFilter.CreateXXHash128(BloomFilterSize.CreateExact(bitCount, 3));
            yield return Seed($"bloom-empty-{bitCount}", 0, Save(filter.Save));
            Fill((IBloomFilter)filter);
            yield return Seed($"bloom-{bitCount}", 0, Save(filter.Save));

            var countingFilter = CountingBloomFilter.CreateXXHash64(CountingBloomFilterSize.CreateExact(bitCount, 3));
            for (var i = 0; i < 300; i++)
            {
                countingFilter.Add(i % 10);
            }

            yield return Seed($"counting-{bitCount}", 1, Save(countingFilter.Save));
        }

        foreach (var (blockCount, hashCount) in ((long, int)[])[(1, 1), (3, 6), (2, 512)])
        {
            var filter = BlockedBloomFilter.CreateCrc32(BlockedBloomFilterSize.CreateExact(blockCount, hashCount));
            yield return Seed($"blocked-empty-{blockCount}-{hashCount}", 2, Save(filter.Save));
            Fill(filter);
            yield return Seed($"blocked-{blockCount}-{hashCount}", 2, Save(filter.Save));
        }

        // A snapshot of another kind, rejected
        yield return Seed("blocked-as-bloom", 0, Save(BlockedBloomFilter.CreateXXHash3(BlockedBloomFilterSize.CreateExact(1, 4)).Save));

        static void Fill(IBloomFilter filter)
        {
            for (var i = 0; i < 100; i++)
            {
                filter.Add(i);
                filter.Add("value-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOperationSeeds()
    {
        // Lengths around the vector widths, so the scalar tails run
        foreach (var count in (int[])[0, 1, 3, 7, 33, 200])
        {
            for (var algorithm = 0; algorithm < 3; algorithm++)
            {
                var data = new byte[5 + (count * sizeof(ulong))];
                data[0] = (byte)algorithm;
                data[1] = (byte)(count % 16);
                data[2] = (byte)(1 + (count % 12));
                data[3] = 0;
                data[4] = (byte)(count / 2);
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(5 + (i * sizeof(ulong))), unchecked((ulong)i * 0x9E3779B97F4A7C15UL));
                }

                yield return ($"values-{count}-algorithm-{algorithm}", data);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPositionSeeds()
    {
        // The sizes of the unit tests: one position, whole words, a partial word, the size for 100 values at 0.0001
        foreach (var (positionCount, hashCount) in ((int, int)[])[(1, 5), (64, 3), (1000, 20), (1918, 13), (65536, 64)])
        {
            for (var algorithm = 0; algorithm < 3; algorithm++)
            {
                const int Count = 200;
                var data = new byte[4 + (Count * sizeof(ulong))];
                data[0] = (byte)algorithm;
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), (ushort)(positionCount - 1));
                data[3] = (byte)(hashCount - 1);
                for (var i = 0; i < Count; i++)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(4 + (i * sizeof(ulong))), (ulong)i);
                }

                yield return ($"positions-{positionCount}-{hashCount}-algorithm-{algorithm}", data);
            }
        }
    }

    private static (string Name, byte[] Data) Seed(string name, byte kind, byte[] snapshot) => (name, (byte[])[kind, .. snapshot]);

    private static string Token(params ReadOnlySpan<byte> bytes) => FuzzDictionary.Bytes(bytes);
}
