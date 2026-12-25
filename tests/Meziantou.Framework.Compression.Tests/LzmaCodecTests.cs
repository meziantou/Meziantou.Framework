using System.Text;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Tests;

public sealed class LzmaCodecTests
{
    public static TheoryData<int, int> PresetsAndSizes
    {
        get
        {
            var data = new TheoryData<int, int>();
            foreach (var preset in new[] { 0, 1, 3, 4, 6, 9 })
            {
                foreach (var size in new[] { 0, 1, 2, 100, 70_000 })
                {
                    data.Add(preset, size);
                }
            }

            return data;
        }
    }

    internal static string GetTestDataPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Lzma", name);

    internal static byte[] ReadTestData(string name) => File.ReadAllBytes(GetTestDataPath(name));

    internal static byte[] CreateText(int length, int seed = 0)
    {
        string[] words = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "kappa", "lambda", "mu"];
        var state = (uint)seed * 2654435761u + 1;
        var builder = new StringBuilder(length + 16);
        while (builder.Length < length)
        {
            builder.Append(words[NextRandom(ref state) % words.Length]).Append(NextRandom(ref state) % 4 == 0 ? '\n' : ' ');
        }

        return Encoding.ASCII.GetBytes(builder.ToString(0, length));
    }

    internal static byte[] CreateRandom(int length, int seed = 0)
    {
        var data = new byte[length];
        var state = (uint)seed * 2654435761u + 1;
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(NextRandom(ref state) >> 13);
        }

        return data;
    }

    /// <summary>A deterministic pseudo-random generator (xorshift32) for the test data.</summary>
    private static uint NextRandom(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    /// <summary>Creates data with a few values, and runs: many positions have long common prefixes.</summary>
    internal static byte[] CreateLowEntropyData(int length, int seed)
    {
        var data = new byte[length];
        var state = (uint)seed * 2654435761u + 1;
        var alphabetSize = 2 + (NextRandom(ref state) % 4);
        for (var i = 0; i < data.Length;)
        {
            // A new value, or a copy of previous data
            var count = Math.Min((int)(NextRandom(ref state) % 40), data.Length - i);
            var distance = 1 + (int)(NextRandom(ref state) % 5000);
            for (var end = i + count; i < end; i++)
            {
                data[i] = distance <= i ? data[i - distance] : (byte)'a';
            }

            if (i < data.Length)
            {
                data[i++] = (byte)('a' + (NextRandom(ref state) % alphabetSize));
            }
        }

        return data;
    }

    /// <summary>Writes data to a stream, and calls <paramref name="flush"/> after writes whose lengths are at most <paramref name="maxInterval"/>.</summary>
    internal static void WriteWithFlushes(Stream stream, byte[] data, int maxInterval, int seed, Action flush)
    {
        var state = (uint)seed * 2654435761u + 1;
        for (var i = 0; i < data.Length;)
        {
            var count = Math.Min(1 + (int)(NextRandom(ref state) % maxInterval), data.Length - i);
            stream.Write(data, i, count);
            i += count;
            flush();
        }
    }

    /// <summary>Creates a write-only stream that refuses the synchronous calls, like the body of an ASP.NET Core response.</summary>
    internal static RestrictedStream CreateAsyncOnlyWriteStream(Stream output)
    {
        return new RestrictedStream(output, new RestrictedStreamOptions
        {
            AllowWriting = true,
            AllowAsynchronousCalls = true,
        });
    }

    /// <summary>Reads a stream with reads of <paramref name="readSize"/> bytes.</summary>
    internal static byte[] ReadAll(Stream stream, int readSize = 81920)
    {
        using var output = new MemoryStream();
        var buffer = new byte[readSize];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static (byte[] Compressed, byte[] Properties) EncodeLzma(byte[] data, LzmaEncoderSettings settings, bool writeEndMarker)
    {
        using var output = new MemoryStream();
        byte[] properties;
        using (var encoder = new LzmaEncoderStream(output, settings, writeEndMarker, leaveOpen: true))
        {
            properties = encoder.Properties;
            encoder.Write(data);
        }

        return (output.ToArray(), properties);
    }

    private static (byte[] Compressed, byte DictionaryProperty) EncodeLzma2(byte[] data, LzmaEncoderSettings settings, int writeSize = int.MaxValue)
    {
        using var output = new MemoryStream();
        byte property;
        using (var encoder = new Lzma2EncoderStream(output, settings, leaveOpen: true))
        {
            property = encoder.DictionaryProperty;
            for (var i = 0; i < data.Length; i += writeSize)
            {
                encoder.Write(data.AsSpan(i, Math.Min(writeSize, data.Length - i)));
            }
        }

        return (output.ToArray(), property);
    }

    private static byte[] DecodeLzma2(byte[] compressed, byte property, int readSize = 81920)
    {
        using var decoder = new Lzma2DecoderStream(new MemoryStream(compressed), property, leaveOpen: false);
        return ReadAll(decoder, readSize);
    }

    [Fact]
    public void Crc64Xz_CheckValue()
    {
        Assert.Equal(0x995DC9BBDF1939FAUL, Crc64Xz.Compute("123456789"u8));

        var crc = Crc64Xz.Create();
        crc.Append("1234"u8);
        crc.Append("56789"u8);
        Assert.Equal(0x995DC9BBDF1939FAUL, crc.GetCurrentHashAsUInt64());
    }

    [Theory]
    [MemberData(nameof(PresetsAndSizes))]
    public void Lzma_RoundTrip(int preset, int size)
    {
        var data = CreateText(size, seed: size);
        var (compressed, properties) = EncodeLzma(data, LzmaEncoderSettings.FromPreset(preset), writeEndMarker: true);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, outputLength: -1, leaveOpen: false);
        Assert.Equal(data, ReadAll(decoder));
    }

    [Theory]
    [MemberData(nameof(PresetsAndSizes))]
    public void Lzma2_RoundTrip(int preset, int size)
    {
        var data = CreateText(size, seed: size);
        var (compressed, property) = EncodeLzma2(data, LzmaEncoderSettings.FromPreset(preset));
        Assert.Equal(data, DecodeLzma2(compressed, property));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Lzma_RoundTrip_ModeAndMatchFinder(bool normalMode, bool binaryTree)
    {
        var mode = normalMode ? LzmaEncoderMode.Normal : LzmaEncoderMode.Fast;
        var matchFinder = binaryTree ? LzmaMatchFinderKind.BinaryTree4 : LzmaMatchFinderKind.HashChain4;
        var data = CreateText(50_000);
        var settings = LzmaEncoderSettings.FromPreset(6);
        settings.Mode = mode;
        settings.MatchFinder = matchFinder;
        settings.NiceLength = 273;
        var (compressed, properties) = EncodeLzma(data, settings, writeEndMarker: true);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, outputLength: -1, leaveOpen: false);
        Assert.Equal(data, ReadAll(decoder));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(false, 273)]
    [InlineData(true, 2)]
    [InlineData(true, 273)]
    public void Lzma_RoundTrip_DataLargerThanTheDictionary(bool normalMode, int repeat)
    {
        // Texts, runs and random data, longer than the dictionary and than the buffer of the match finder
        var parts = new List<byte[]>();
        for (var i = 0; i < 60; i++)
        {
            parts.Add(CreateText(9_000, seed: i % 7));
            parts.Add(Enumerable.Repeat((byte)i, repeat * 10).ToArray());
            parts.Add(CreateRandom(3_000, seed: i % 5));
        }

        var data = parts.SelectMany(part => part).ToArray();
        foreach (var matchFinder in Enum.GetValues<LzmaMatchFinderKind>())
        {
            foreach (var niceLength in new[] { 5, 32, 273 })
            {
                var settings = new LzmaEncoderSettings
                {
                    DictionarySize = LzmaConstants.MinDictionarySize,
                    Mode = normalMode ? LzmaEncoderMode.Normal : LzmaEncoderMode.Fast,
                    MatchFinder = matchFinder,
                    NiceLength = niceLength,
                };
                var (compressed, properties) = EncodeLzma(data, settings, writeEndMarker: false);
                using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, data.Length, leaveOpen: false);
                Assert.Equal(data, ReadAll(decoder));

                // The output does not depend on the sizes of the writes
                var (compressed2, property) = EncodeLzma2(data, settings);
                Assert.Equal(data, DecodeLzma2(compressed2, property));
                Assert.Equal(compressed2, EncodeLzma2(data, settings, writeSize: 777).Compressed);
            }
        }
    }

    [Theory]
    [InlineData(5, 1 << 16, "7z-lzma.7z", 1382)]
    [InlineData(1, 1 << 16, "7z-lzma-fast.7z", 1491)]
    public void Lzma_SevenZipLevel_SameOutputAs7Zip(int level, int dictionarySize, string archive, int packSize)
    {
        var settings = LzmaEncoderSettings.FromSevenZipLevel(level);
        settings.DictionarySize = dictionarySize;
        var (compressed, _) = EncodeLzma(ReadTestData("sample.txt"), settings, writeEndMarker: false);
        Assert.Equal(ReadTestData(archive).AsSpan(32, packSize).ToArray(), compressed);
    }

    [Theory]
    [InlineData(1, 18)]
    [InlineData(4, 24)]
    [InlineData(5, 25)]
    [InlineData(8, 28)]
    [InlineData(9, 28)]
    public void EncoderSettings_SevenZipLevel_DictionarySize(int level, int dictionaryLog)
    {
        Assert.Equal(1 << dictionaryLog, LzmaEncoderSettings.FromSevenZipLevel(level).DictionarySize);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(8, 4, 4)]
    [InlineData(0, 4, 0)]
    [InlineData(4, 0, 4)]
    public void Lzma_RoundTrip_LiteralAndPositionBits(int lc, int lp, int pb)
    {
        var data = CreateText(30_000);
        var settings = LzmaEncoderSettings.FromPreset(5);
        settings.LiteralContextBits = lc;
        settings.LiteralPositionBits = lp;
        settings.PositionBits = pb;
        var (compressed, properties) = EncodeLzma(data, settings, writeEndMarker: true);
        Assert.Equal(LzmaConstants.EncodeProperties(lc, lp, pb), properties[0]);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, outputLength: -1, leaveOpen: false);
        Assert.Equal(data, ReadAll(decoder));
    }

    [Fact]
    public void Lzma_KnownLength_WithoutEndMarker()
    {
        var data = CreateText(10_000);
        var (compressed, properties) = EncodeLzma(data, LzmaEncoderSettings.FromPreset(6), writeEndMarker: false);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, data.Length, leaveOpen: false);
        Assert.Equal(data, ReadAll(decoder, readSize: 1));
    }

    [Fact]
    public void Lzma_KnownLength_AcceptsEndMarker()
    {
        var data = CreateText(10_000);
        var (compressed, properties) = EncodeLzma(data, LzmaEncoderSettings.FromPreset(6), writeEndMarker: true);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, data.Length, leaveOpen: false);
        Assert.Equal(data, ReadAll(decoder));
    }

    [Fact]
    public void Lzma_KnownLength_EndMarkerTooEarly()
    {
        var data = CreateText(10_000);
        var (compressed, properties) = EncodeLzma(data, LzmaEncoderSettings.FromPreset(6), writeEndMarker: true);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed), properties, data.Length + 1, leaveOpen: false);
        Assert.Throws<InvalidDataException>(() => ReadAll(decoder));
    }

    [Fact]
    public void Lzma_Truncated()
    {
        var data = CreateText(10_000);
        var (compressed, properties) = EncodeLzma(data, LzmaEncoderSettings.FromPreset(6), writeEndMarker: true);
        using var decoder = new LzmaDecoderStream(new MemoryStream(compressed[..^10]), properties, outputLength: -1, leaveOpen: false);
        Assert.Throws<InvalidDataException>(() => ReadAll(decoder));
    }

    [Fact]
    public void Lzma_InvalidProperties()
    {
        Assert.Throws<InvalidDataException>(() => new LzmaDecoderStream(new MemoryStream(), [225, 0, 0, 1, 0], -1, leaveOpen: false));
        Assert.Throws<InvalidDataException>(() => new LzmaDecoderStream(new MemoryStream(), [93, 0, 0], -1, leaveOpen: false));
    }

    [Fact]
    public void Lzma_LargeLiteralCoders_ReusesTheProbabilities()
    {
        // lc = 8 and lp = 4: the literal coders take 6 MB, and the data is corrupt after a few bytes (a fuzz input)
        byte[] properties = [0x59, 0x5A, 0xC3, 0xA0, 0x5D];
        byte[] data = [0x00, 0x80, .. Enumerable.Repeat((byte)0xFF, 59), 0x00, 0x3D, 0x23];
        Decode();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Decode();
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1024 * 1024);

        void Decode()
        {
            using var decoder = new LzmaDecoderStream(new MemoryStream(data), properties, 64898, leaveOpen: false);
            Assert.Throws<InvalidDataException>(() => ReadAll(decoder));
        }
    }

    [Fact]
    public void Lzma_PropertiesAvailableAfterConstruction()
    {
        var settings = LzmaEncoderSettings.FromPreset(6);
        using var encoder = new LzmaEncoderStream(new MemoryStream(), settings, writeEndMarker: true, leaveOpen: false);
        Assert.Equal([0x5D, 0x00, 0x00, 0x80, 0x00], encoder.Properties);
    }

    [Fact]
    public void Lzma2_Incompressible()
    {
        var data = CreateRandom(300_000);
        var (compressed, property) = EncodeLzma2(data, LzmaEncoderSettings.FromPreset(6));

        // The chunks are stored: the overhead is 3 bytes per 64 KiB, and the end marker
        Assert.InRange(compressed.Length, data.Length, data.Length + 32);
        Assert.Equal(data, DecodeLzma2(compressed, property));
    }

    [Fact]
    public void Lzma2_HighlyRepetitive()
    {
        var data = new byte[5_000_000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i % 7 == 0 ? 'a' : 'b');
        }

        var (compressed, property) = EncodeLzma2(data, LzmaEncoderSettings.FromPreset(1));
        Assert.InRange(compressed.Length, 1, 2000);
        Assert.Equal(data, DecodeLzma2(compressed, property));
    }

    [Fact]
    public void Lzma2_DataLargerThanDictionary()
    {
        // A block of random data repeated after more than the dictionary size, and mixed text
        var block = CreateRandom(100_000, seed: 1);
        var text = CreateText(400_000, seed: 2);
        byte[] data = [.. block, .. text, .. block, .. CreateText(300_000, seed: 3), .. block];
        var settings = LzmaEncoderSettings.FromPreset(6);
        settings.DictionarySize = 1 << 16;
        var (compressed, property) = EncodeLzma2(data, settings, writeSize: 4099);
        Assert.Equal(data, DecodeLzma2(compressed, property, readSize: 1000));
    }

    [Fact]
    public void Lzma2_OneByteReadsAndWrites()
    {
        var data = CreateText(20_000);
        var (compressed, property) = EncodeLzma2(data, LzmaEncoderSettings.FromPreset(6), writeSize: 1);
        Assert.Equal(data, DecodeLzma2(compressed, property, readSize: 1));
    }

    [Fact]
    public void Lzma2_FlushChunk()
    {
        var data = CreateText(20_000);
        using var output = new MemoryStream();
        var encoder = new Lzma2EncoderStream(output, LzmaEncoderSettings.FromPreset(6), leaveOpen: true);
        encoder.Write(data.AsSpan(0, 10_000));
        encoder.FlushChunk();
        var flushed = output.ToArray();
        encoder.Write(data.AsSpan(10_000));
        encoder.Dispose();

        using (var partial = new Lzma2DecoderStream(new MemoryStream(flushed), encoder.DictionaryProperty, leaveOpen: false))
        {
            var buffer = new byte[10_000];
            partial.ReadExactly(buffer);
            Assert.Equal(data.AsSpan(0, 10_000), buffer);
        }

        Assert.Equal(data, DecodeLzma2(output.ToArray(), encoder.DictionaryProperty));
    }

    public static TheoryData<string, string, int, int> FlushCases
    {
        get
        {
            var data = new TheoryData<string, string, int, int>();
            foreach (var matchFinder in Enum.GetNames<LzmaMatchFinderKind>())
            {
                foreach (var mode in Enum.GetNames<LzmaEncoderMode>())
                {
                    data.Add(matchFinder, mode, 5, 1 << 12);
                    data.Add(matchFinder, mode, 64, 1 << 23);
                    data.Add(matchFinder, mode, 273, 100_000);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FlushCases))]
    public void Lzma2_FlushChunk_LowEntropyData(string matchFinder, string mode, int niceLength, int dictionarySize)
    {
        var settings = new LzmaEncoderSettings { MatchFinder = Enum.Parse<LzmaMatchFinderKind>(matchFinder), Mode = Enum.Parse<LzmaEncoderMode>(mode), NiceLength = niceLength, DictionarySize = dictionarySize };
        for (var seed = 0; seed < 20; seed++)
        {
            var data = CreateLowEntropyData(10_000, seed);
            foreach (var maxInterval in new[] { 10, 300, 3000 })
            {
                using var output = new MemoryStream();
                byte property;
                using (var encoder = new Lzma2EncoderStream(output, settings, leaveOpen: true))
                {
                    property = encoder.DictionaryProperty;
                    WriteWithFlushes(encoder, data, maxInterval, seed, encoder.FlushChunk);
                }

                Assert.Equal(data, DecodeLzma2(output.ToArray(), property));
            }
        }
    }

    [Theory]
    [InlineData(nameof(LzmaMatchFinderKind.HashChain4))]
    [InlineData(nameof(LzmaMatchFinderKind.HashChain5))]
    [InlineData(nameof(LzmaMatchFinderKind.BinaryTree4))]
    public void Lzma2_FlushChunk_KeepsTheMatches(string matchFinder)
    {
        // The dictionary of the match finder grows several times, and the messages are shorter than the nice length
        var settings = new LzmaEncoderSettings { MatchFinder = Enum.Parse<LzmaMatchFinderKind>(matchFinder), NiceLength = 64, DictionarySize = 1 << 25 };
        var block = CreateRandom(200_000, seed: 1);
        byte[] data = [.. block, .. CreateText(500_000), .. block];
        using var output = new MemoryStream();
        byte property;
        using (var encoder = new Lzma2EncoderStream(output, settings, leaveOpen: true))
        {
            property = encoder.DictionaryProperty;
            for (var i = 0; i < data.Length; i += 40_000)
            {
                encoder.Write(data.AsSpan(i, Math.Min(40_000, data.Length - i)));
                encoder.FlushChunk();
            }
        }

        Assert.Equal(data, DecodeLzma2(output.ToArray(), property));
        Assert.InRange(output.Length, 200_000, EncodeLzma2(data, settings).Compressed.Length + 2000);

        // The same message is found in the dictionary, although no position of the last one can be inserted in the binary tree
        var message = CreateRandom(50, seed: 2);
        using var messages = new MemoryStream();
        using (var encoder = new Lzma2EncoderStream(messages, settings, leaveOpen: true))
        {
            for (var i = 0; i < 100; i++)
            {
                encoder.Write(message);
                encoder.Write(CreateRandom(5, seed: i + 3));
                encoder.FlushChunk();
            }
        }

        Assert.InRange(messages.Length, 1, 3000);
    }

    [Fact]
    public void Lzma2_FlushChunk_SmallData_DoesNotAllocateTheWholeDictionary()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var output = new MemoryStream();
        using (var encoder = new Lzma2EncoderStream(output, LzmaEncoderSettings.FromPreset(9), leaveOpen: true))
        {
            encoder.FlushChunk();
            Assert.Equal(0, output.Length);
            encoder.Write("hello"u8);
            encoder.FlushChunk();
            encoder.Write("hello"u8);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8 << 20);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Lzma2_Reset_EncodesAsANewEncoder(int level)
    {
        // Larger and smaller than the dictionary, compressible or not, flushed or not
        var settings = LzmaEncoderSettings.FromSevenZipLevel(level);
        settings.DictionarySize = 1 << 17;
        byte[][] inputs = [CreateText(50_000), CreateText(400_000, seed: 1), CreateRandom(200_000), [], CreateText(100, seed: 2), CreateLowEntropyData(300_000, seed: 3), CreateText(50_000)];
        using var output = new MemoryStream();
        using var encoder = new Lzma2ChunkEncoder(output, settings);
        foreach (var flush in new[] { false, true })
        {
            foreach (var input in inputs)
            {
                output.SetLength(0);
                encoder.Reset();
                WriteAll(encoder, input, flush);

                using var expected = new MemoryStream();
                using var newEncoder = new Lzma2ChunkEncoder(expected, settings);
                WriteAll(newEncoder, input, flush);
                Assert.Equal(expected.ToArray(), output.ToArray());
                Assert.Equal(output.Length, encoder.CompressedLength);
            }
        }

        static void WriteAll(Lzma2ChunkEncoder encoder, byte[] input, bool flush)
        {
            if (flush)
            {
                WriteWithFlushes(encoder, input, maxInterval: 40_000, seed: 1, encoder.FlushChunk);
            }
            else
            {
                encoder.Write(input);
            }

            encoder.Finish();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    public void Lzma2_MemoryUsage(int level)
    {
        // The estimate limits the number of blocks compressed at the same time
        var settings = LzmaEncoderSettings.FromSevenZipLevel(level);
        const int BlockSize = 6_000_000;
        using var block = new SegmentedBuffer();
        block.Write(new byte[BlockSize]);
        var before = GC.GetAllocatedBytesForCurrentThread();
        using (var encoder = new Lzma2ChunkEncoder(Stream.Null, settings))
        {
            encoder.EncodeBlock(block, matchFinderThreadCount: 0, () => false);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var estimate = Lzma2ChunkEncoder.GetMemoryUsage(settings, BlockSize, useMatchFinderThread: false);
        Assert.InRange(allocated, estimate - (5 << 20), estimate);
    }

    [Fact]
    public void Lzma_LargeOutput_IsWrittenByParts()
    {
        // The whole input is encoded when the encoder is disposed, as it is smaller than the dictionary
        var data = CreateRandom(5_000_000);
        var settings = LzmaEncoderSettings.FromPreset(6);
        using var output = new MaxWriteLengthStream();
        using (var encoder = new LzmaEncoderStream(output, settings, writeEndMarker: false, leaveOpen: true))
        {
            encoder.Write(data);
        }

        Assert.InRange(output.MaxWriteLength, 1, (1 << 20) + (1 << 16));
        using var decoder = new LzmaDecoderStream(new MemoryStream(output.ToArray()), [0x5D, 0, 0, 0x80, 0], data.Length, leaveOpen: false);
        Assert.Equal(data, ReadAll(decoder));
    }

    /// <summary>A <see cref="MemoryStream"/> that records the length of the largest write.</summary>
    internal sealed class MaxWriteLengthStream : MemoryStream
    {
        public int MaxWriteLength { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            MaxWriteLength = Math.Max(MaxWriteLength, count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            MaxWriteLength = Math.Max(MaxWriteLength, buffer.Length);
            base.Write(buffer);
        }
    }

    private static byte[] EncodeLzma2Parallel(byte[] data, LzmaEncoderSettings settings, long blockSize, int maxDegreeOfParallelism, int writeSize = int.MaxValue, int minMatchFinderThreadLength = 1)
    {
        using var output = new MemoryStream();
        using (var encoder = new Lzma2ParallelEncoderStream(output, settings, blockSize, maxDegreeOfParallelism, leaveOpen: true, minMatchFinderThreadLength))
        {
            for (var i = 0; i < data.Length; i += writeSize)
            {
                encoder.Write(data.AsSpan(i, Math.Min(writeSize, data.Length - i)));
            }
        }

        return output.ToArray();
    }

    [Theory]
    [InlineData(1, 1 << 16, 300_000)]
    [InlineData(1, 1 << 20, 300_000)]
    [InlineData(5, 1 << 16, 300_000)]
    [InlineData(5, 1 << 20, 300_000)]
    [InlineData(9, 100_000, 300_000)]
    [InlineData(5, 300_000, 4096)]
    [InlineData(5, 4096, 1 << 16)]
    public void Lzma2Parallel_BlocksAreTheSameWhateverTheNumberOfThreads(int level, int blockSize, int dictionarySize)
    {
        // Text, incompressible data (uncompressed chunks), and a last block that is not full
        byte[] data = [.. CreateText(400_000, seed: level), .. CreateRandom(150_000), .. new byte[100_000], .. CreateText(123_456, seed: 3)];
        var settings = LzmaEncoderSettings.FromSevenZipLevel(level);
        settings.DictionarySize = dictionarySize;

        // Each block is encoded as by a new encoder, without the end of its stream
        var expected = new List<byte>();
        byte property = 0;
        for (var i = 0; i < data.Length; i += blockSize)
        {
            (var block, property) = EncodeLzma2(data.AsSpan(i, Math.Min(blockSize, data.Length - i)).ToArray(), settings);
            expected.AddRange(block[..^1]);
        }

        expected.Add(0);
        foreach (var threads in new[] { 1, 2, 3, 8, -1 })
        {
            Assert.Equal(expected.ToArray(), EncodeLzma2Parallel(data, settings, blockSize, threads));
        }

        Assert.Equal(expected.ToArray(), EncodeLzma2Parallel(data, settings, blockSize, maxDegreeOfParallelism: 4, writeSize: 1013));
        Assert.Equal(data, DecodeLzma2([.. expected], property));
    }

    [Theory]
    [InlineData(5, 1 << 12, 0)]
    [InlineData(32, 1 << 16, 0)]
    [InlineData(64, 1 << 25, 0)]
    [InlineData(273, 1 << 16, 512)]
    [InlineData(273, 1 << 20, 1)]
    public void Lzma2Parallel_MatchFinderThreadFindsTheSameMatches(int niceLength, int dictionarySize, int depth)
    {
        // Larger than the window of the small dictionaries, so that their data moves in the buffers
        var settings = new LzmaEncoderSettings { NiceLength = niceLength, DictionarySize = dictionarySize, Depth = depth };
        byte[] data = [.. CreateText(1_500_000), .. CreateRandom(5000), .. new byte[1_000_000], .. ReadTestData("filter-input.bin")];
        var (expected, _) = EncodeLzma2(data, settings);
        foreach (var threads in new[] { 2, 3, 4, 8 })
        {
            Assert.Equal(expected, EncodeLzma2Parallel(data, settings, blockSize: 1 << 28, threads));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LzmaMatchFinderThread_FindsTheSameMatches(int threadCount)
    {
        // The window moves, the tree is smaller than the input, and the positions are normalized several times
        const int DictionarySize = 1 << 16;
        const uint NormalizeLimit = 1_000_000;
        var settings = new LzmaEncoderSettings { NiceLength = 32, DictionarySize = DictionarySize };
        byte[] data = [.. CreateText(2_000_000), .. CreateRandom(300_000), .. new byte[500_000], .. ReadTestData("filter-input.bin"), 1, 2, 3];
        var expected = FindMatches(data, settings, DictionarySize);
        using var input = new SegmentedBuffer();
        input.Write(data);
        using var smallInput = new SegmentedBuffer();
        smallInput.Write(data.AsSpan(0, 10));
        using var matchFinder = new LzmaMatchFinderThread(settings, NormalizeLimit);

        // Stopping before the end of an input does not change the matches of the next one
        matchFinder.Start(input, DictionarySize, LzmaMatchFinderThread.MaxThreadCount);
        matchFinder.Skip(100_000);
        matchFinder.Stop();
        matchFinder.Start(input, DictionarySize, threadCount);
        matchFinder.Stop();
        Assert.False(matchFinder.IsRunning);

        matchFinder.Start(input, DictionarySize, threadCount);
        Assert.Equal(expected, ReadMatches(matchFinder.GetMatches, data.Length));
        matchFinder.Stop();

        matchFinder.Start(input, DictionarySize, threadCount);
        matchFinder.Skip((uint)data.Length - 10_000);
        Assert.Equal(expected.AsSpan(data.Length - 10_000).ToArray(), ReadMatches(matchFinder.GetMatches, 10_000));
        matchFinder.Stop();

        matchFinder.Start(smallInput, LzmaConstants.MinDictionarySize, threadCount);
        Assert.Equal(FindMatches(data[..10], settings, LzmaConstants.MinDictionarySize), ReadMatches(matchFinder.GetMatches, 10));
        matchFinder.Stop();

        static string[] FindMatches(byte[] data, LzmaEncoderSettings settings, int dictionarySize)
        {
            using var matchFinder = LzmaMatchFinder.Create(settings, dictionarySize, keepBefore: data.Length, maxInputLength: data.Length);
            Assert.Equal(data.Length, matchFinder.Append(data));
            matchFinder.EndInput();
            return ReadMatches(matchFinder.GetMatches, data.Length);
        }

        static string[] ReadMatches(Func<uint[], int> getMatches, int count)
        {
            var distances = new uint[(LzmaConstants.MatchLenMax * 2) + 2];
            var result = new string[count];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = string.Join(',', distances.Take(getMatches(distances)));
            }

            return result;
        }
    }

    [Theory]
    [InlineData(1L << 20, 1 << 20, 3, 3, false)]
    [InlineData((1L << 20) + 1, 1 << 20, 3, 3, true)]
    [InlineData((1L << 20) + 1, 1 << 20, 1, 1, false)]
    [InlineData(1L << 31, 1 << 29, 3, 3, true)]
    [InlineData(1000L << 20, LzmaEncoderSettings.MaxDictionarySize, 3, 3, false)]
    [InlineData(1L << 30, 1 << 30, 3, 1, false)] // The largest dictionary of a tree is a bit smaller than 1 GiB
    [InlineData(1200L << 20, 1200 << 20, 3, 1, false)]
    [InlineData(1536L << 20, LzmaEncoderSettings.MaxDictionarySize, 2, 1, false)]
    [InlineData(1L << 32, LzmaEncoderSettings.MaxDictionarySize, 3, 1, false)]
    public void LzmaMatchFinderThread_TreeSlack(long inputLength, int dictionarySize, int threadCount, int expectedThreadCount, bool expectedSlack)
    {
        var (actualThreadCount, treeSlack) = LzmaMatchFinderThread.GetTreeSlack(inputLength, dictionarySize, threadCount);
        Assert.Equal(expectedThreadCount, actualThreadCount);
        Assert.Equal(expectedSlack, treeSlack > 0);
    }

    [Fact]
    public void Lzma2Parallel_SmallData()
    {
        var settings = LzmaEncoderSettings.FromSevenZipLevel(5);
        for (var length = 0; length < 20; length++)
        {
            var data = CreateText(length);
            var (expected, _) = EncodeLzma2(data, settings);
            Assert.Equal(expected, EncodeLzma2Parallel(data, settings, blockSize: 1 << 20, maxDegreeOfParallelism: 4));
        }
    }

    [Fact]
    public void Lzma2Parallel_OutputError()
    {
        var settings = LzmaEncoderSettings.FromSevenZipLevel(5);
        using var output = new MemoryStream(new byte[10], writable: true);
        var encoder = new Lzma2ParallelEncoderStream(output, settings, blockSize: 4096, maxDegreeOfParallelism: 4, leaveOpen: true, minMatchFinderThreadLength: 1);

        // There are more blocks than the encoder keeps in memory, so the first one is written before the end of the data
        Assert.Throws<NotSupportedException>(() => encoder.Write(CreateText(500_000)));

        // The output misses blocks: it must not be completed as if it was valid
        Assert.Throws<NotSupportedException>(() => encoder.Write(new byte[1]));
        Assert.Throws<NotSupportedException>(() => encoder.Dispose());
        encoder.Dispose();
    }

    [Fact]
    public void Lzma2Parallel_DefaultBlockSizeAndWorkers()
    {
        // The blocks of 7-Zip
        Assert.Equal(1L << 20, Lzma2ParallelEncoderStream.GetDefaultBlockSize(1 << 12));
        Assert.Equal(1L << 20, Lzma2ParallelEncoderStream.GetDefaultBlockSize(1 << 18));
        Assert.Equal(128L << 20, Lzma2ParallelEncoderStream.GetDefaultBlockSize(32 << 20));
        Assert.Equal(256L << 20, Lzma2ParallelEncoderStream.GetDefaultBlockSize(256 << 20));
        Assert.Equal(1536L << 20, Lzma2ParallelEncoderStream.GetDefaultBlockSize(1536 << 20));

        var settings = LzmaEncoderSettings.FromSevenZipLevel(9);
        Assert.Equal((1, 0L), Lzma2BlockCompressor.GetLimits(settings, 1 << 28, 8, useMatchFinderThread: true, memoryLimit: 1 << 20));
        Assert.Equal(2, Lzma2BlockCompressor.GetLimits(settings, 1 << 28, 8, useMatchFinderThread: true, memoryLimit: 8L << 30).MaxWorkers);
        Assert.Equal(8, Lzma2BlockCompressor.GetLimits(settings, 1 << 28, 8, useMatchFinderThread: true, memoryLimit: 1L << 40).MaxWorkers);
        Assert.Equal(8, Lzma2BlockCompressor.GetLimits(settings, 1 << 20, 8, useMatchFinderThread: true, memoryLimit: 1L << 30).MaxWorkers);

        // The workers, with the input and the output of their blocks, the block being filled, and the waiting output fit in the limit
        foreach (var memoryLimit in new[] { 8L << 30, 24L << 30, 100L << 30 })
        {
            const long BlockSize = 1 << 28;
            var (workers, maxOutput) = Lzma2BlockCompressor.GetLimits(settings, BlockSize, 8, useMatchFinderThread: true, memoryLimit);
            Assert.True(BlockSize + (workers * ((2 * BlockSize) + Lzma2ChunkEncoder.GetMemoryUsage(settings, BlockSize, useMatchFinderThread: true))) + maxOutput <= memoryLimit);
        }
    }

    [Theory]
    [InlineData(1, 8, 8)]
    [InlineData(5, 2, 1)]
    [InlineData(5, 3, 2)]
    [InlineData(5, 4, 2)]
    [InlineData(5, 7, 4)]
    public void Lzma2Parallel_WorkersUseAllTheThreads(int level, int threads, int expectedWorkers)
    {
        // The binary trees of the levels 5 to 9 use 2 threads per block, except for one block when the number of threads is odd
        using var compressor = new Lzma2BlockCompressor(LzmaEncoderSettings.FromSevenZipLevel(level), 1 << 20, threads, checkType: 0, _ => { }, memoryLimit: 1L << 40);
        Assert.Equal(expectedWorkers, compressor.MaxWorkers);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(1 << 20, 1)]
    [InlineData((1 << 20) + 1, 2)]
    [InlineData(1L << 40, 8)]
    public void Lzma2Parallel_WorkersOfKnownInputLength(long maxInputLength, int expectedWorkers)
    {
        // The threads that the blocks do not need find the matches of the other ones
        var settings = LzmaEncoderSettings.FromSevenZipLevel(5);
        using var compressor = new Lzma2BlockCompressor(settings, 1 << 20, maxDegreeOfParallelism: 16, checkType: 0, _ => { }, memoryLimit: 1L << 40, maxInputLength: maxInputLength);
        Assert.Equal(expectedWorkers, compressor.MaxWorkers);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1_000_000)]
    public void Lzma2Parallel_MaxInputLengthDoesNotChangeTheOutput(long maxInputLength)
    {
        // Even when the input is longer
        var data = CreateText(1_000_000);
        var settings = LzmaEncoderSettings.FromSevenZipLevel(5);
        using var output = new MemoryStream();
        using (var encoder = new Lzma2ParallelEncoderStream(output, settings, blockSize: 300_000, maxDegreeOfParallelism: 8, leaveOpen: true, minMatchFinderThreadLength: 1, maxInputLength))
        {
            encoder.Write(data);
        }

        Assert.Equal(EncodeLzma2Parallel(data, settings, blockSize: 300_000, maxDegreeOfParallelism: 1), output.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1 << 23)]
    [InlineData(1 << 30)]
    public void Lzma2Parallel_MemoryLimitDoesNotChangeTheOutput(long memoryLimit)
    {
        // Blocks that do not compress wait in memory for a block that is slower to compress
        byte[] data = [.. CreateText(1 << 18), .. CreateRandom(3 << 18), .. CreateText(1 << 18), .. CreateRandom(3 << 18)];
        var settings = LzmaEncoderSettings.FromSevenZipLevel(1);
        using var output = new MemoryStream();
        using (var compressor = new Lzma2BlockCompressor(settings, 1 << 18, maxDegreeOfParallelism: 8, checkType: 0, block => block.Output.WriteTo(output), memoryLimit: memoryLimit))
        {
            compressor.Write(data);
            compressor.Flush();
        }

        output.WriteByte(0);
        Assert.Equal(EncodeLzma2Parallel(data, settings, 1 << 18, maxDegreeOfParallelism: 8), output.ToArray());
    }

    [Fact]
    public void Lzma2_LargeDictionaryPropertyOnSmallData()
    {
        var data = CreateText(1000);
        var (compressed, _) = EncodeLzma2(data, LzmaEncoderSettings.FromPreset(0));

        // The window grows with the data: a dictionary of 4 GiB does not allocate 4 GiB
        Assert.Equal(data, DecodeLzma2(compressed, 40));
    }

    [Fact]
    public void Lzma2_Corrupt()
    {
        var data = CreateText(20_000);
        var (compressed, property) = EncodeLzma2(data, LzmaEncoderSettings.FromPreset(6));
        Assert.Throws<InvalidDataException>(() => DecodeLzma2(compressed[..^20], property));
        Assert.Throws<InvalidDataException>(() => DecodeLzma2([0x02, 0x00, 0x00, 0x41, 0x00], property));
        Assert.Throws<InvalidDataException>(() => DecodeLzma2([0x80, 0x00, 0x00, 0x00, 0x05, 0, 0, 0, 0, 0, 0], property));
        Assert.Throws<InvalidDataException>(() => DecodeLzma2([0x03], property));
        Assert.Throws<InvalidDataException>(() => DecodeLzma2([0x01, 0x00, 0x00, 0x41, 0x00], 41));

        var corrupt = compressed.ToArray();
        corrupt[10] ^= 0x40;
        Assert.Throws<InvalidDataException>(() => DecodeLzma2(corrupt, property));
    }

    [Fact]
    public void EncoderSettings_Validation()
    {
        var settings = LzmaEncoderSettings.FromPreset(6);
        settings.DictionarySize = 100;
        Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaEncoderStream(new MemoryStream(), settings, writeEndMarker: true, leaveOpen: false));

        settings = LzmaEncoderSettings.FromPreset(6);
        settings.LiteralContextBits = 4;
        settings.LiteralPositionBits = 1;
        Assert.Throws<ArgumentOutOfRangeException>(() => new Lzma2EncoderStream(new MemoryStream(), settings, leaveOpen: false));

        Assert.Throws<ArgumentOutOfRangeException>(() => LzmaEncoderSettings.FromPreset(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => LzmaEncoderSettings.FromSevenZipLevel(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LzmaEncoderSettings.FromSevenZipLevel(10));
    }

    [Fact]
    public void Decode_7zLzma()
    {
        var archive = ReadTestData("7z-lzma.7z");
        using var decoder = new LzmaDecoderStream(new MemoryStream(archive, 32, 1382), [0x5D, 0x00, 0x20, 0x00, 0x00], 6191, leaveOpen: false);
        Assert.Equal(ReadTestData("sample.txt"), ReadAll(decoder));
    }

    [Fact]
    public void Decode_7zLzma2()
    {
        var archive = ReadTestData("7z-lzma2.7z");
        using var decoder = new Lzma2DecoderStream(new MemoryStream(archive, 32, 1389), 0x02, leaveOpen: false);
        Assert.Equal(ReadTestData("sample.txt"), ReadAll(decoder, readSize: 1));
    }

    [Fact]
    public void Decode_7zBcj2()
    {
        // The packed streams of the folder: main (LZMA), range coder (raw), call (LZMA), jump (LZMA)
        var archive = ReadTestData("7z-bcj2.7z");
        byte[] properties = [0x5D, 0x00, 0x10, 0x00, 0x00];
        var main = new LzmaDecoderStream(new MemoryStream(archive, 32, 2004), properties, 2396, leaveOpen: false);
        var rangeCoder = new MemoryStream(archive, 2036, 11);
        var call = new LzmaDecoderStream(new MemoryStream(archive, 2047, 15), properties, 12, leaveOpen: false);
        var jump = new LzmaDecoderStream(new MemoryStream(archive, 2062, 25), properties, 24, leaveOpen: false);
        using var decoder = new Bcj2DecoderStream(main, call, jump, rangeCoder, 2432, leaveOpen: false);
        Assert.Equal(ReadTestData("filter-input.bin"), ReadAll(decoder, readSize: 3));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Bcj2_RoundTrip(int seed)
    {
        // Mostly instructions, whose addresses are close to the limits of the conversion, and at the end of the data
        var random = new BZip2StreamTests.PseudoRandom(seed);
        byte[] values = [0xE8, 0xE9, 0x0F, 0x80, 0x8F, 0x00, 0xFF, 0x03, 0x04, 0xFB, 0xFC, 0x90];
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 100, 65535, 65536, 65537, 200_000 })
        {
            var data = new byte[length];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = values[random.Next(values.Length)];
            }

            var expected = Encode(data, int.MaxValue);
            Assert.Equal(data.Length, expected.Main.Length + expected.Call.Length + expected.Jump.Length);
            foreach (var writeSize in new[] { 1, 1000 })
            {
                var actual = Encode(data, writeSize);
                Assert.True(expected.Main.AsSpan().SequenceEqual(actual.Main));
                Assert.True(expected.Call.AsSpan().SequenceEqual(actual.Call));
                Assert.True(expected.Jump.AsSpan().SequenceEqual(actual.Jump));
                Assert.True(expected.RangeCoded.AsSpan().SequenceEqual(actual.RangeCoded));
            }

            using var decoder = new Bcj2DecoderStream(new MemoryStream(expected.Main), new MemoryStream(expected.Call), new MemoryStream(expected.Jump), new MemoryStream(expected.RangeCoded), data.Length, leaveOpen: false);
            using var decoded = new MemoryStream();
            decoder.CopyTo(decoded);
            Assert.True(data.AsSpan().SequenceEqual(decoded.ToArray()));
        }

        static (byte[] Main, byte[] Call, byte[] Jump, byte[] RangeCoded) Encode(byte[] data, int writeSize)
        {
            using var main = new MemoryStream();
            using var call = new MemoryStream();
            using var jump = new MemoryStream();
            using var rangeCoded = new MemoryStream();
            using (var encoder = new Bcj2EncoderStream(main, call, jump, rangeCoded))
            {
                foreach (var chunk in data.Chunk(writeSize))
                {
                    encoder.Write(chunk);
                }
            }

            return (main.ToArray(), call.ToArray(), jump.ToArray(), rangeCoded.ToArray());
        }
    }

    [Fact]
    public void Bcj2_EncodesAbsoluteAddresses()
    {
        using var main = new MemoryStream();
        using var call = new MemoryStream();
        using var jump = new MemoryStream();
        using var rangeCoded = new MemoryStream();
        using (var encoder = new Bcj2EncoderStream(main, call, jump, rangeCoded))
        {
            // A call to 0x105, a jump to itself, a conditional jump to 0x2010, and a call that is too far
            encoder.Write([0xE8, 0x00, 0x01, 0x00, 0x00, 0xE9, 0xFB, 0xFF, 0xFF, 0xFF, 0x0F, 0x84, 0x00, 0x20, 0x00, 0x00, 0xE8, 0x00, 0x00, 0x00, 0x04]);
        }

        Assert.Equal<byte>([0xE8, 0xE9, 0x0F, 0x84, 0xE8, 0x00, 0x00, 0x00, 0x04], main.ToArray());
        Assert.Equal<byte>([0x00, 0x00, 0x01, 0x05], call.ToArray());
        Assert.Equal<byte>([0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x20, 0x10], jump.ToArray());
    }

    [Fact]
    public void Bcj2_TruncatedMainStream()
    {
        using var decoder = new Bcj2DecoderStream(new MemoryStream([1, 2, 3]), new MemoryStream(), new MemoryStream(), new MemoryStream([0, 0, 0, 0, 0]), 10, leaveOpen: false);
        Assert.Throws<InvalidDataException>(() => ReadAll(decoder));
    }

    [Theory]
    [InlineData(0xE8, false, -1)]
    [InlineData(0xE8, false, 5)]
    [InlineData(0xE8, true, -1)]
    [InlineData(0xE8, true, 5)]
    [InlineData(0xE9, true, -1)]
    [InlineData(0xE9, true, 5)]
    [InlineData(0x85, false, 5)]
    [InlineData(0x85, true, -1)]
    public void Bcj2_InstructionAtEndOfReadFailsInNextRead(int instruction, bool converted, long outputLength)
    {
        // The range coder is empty, or decodes a converted instruction whose address is missing from the call or jump stream
        byte[] main = [0x90, 0x0F, (byte)instruction, 0x90, 0x90];
        byte[] rangeCoder = converted ? [0x00, 0xFF, 0xFF, 0xFF, 0xFF] : [];
        using var decoder = new Bcj2DecoderStream(new MemoryStream(main), new MemoryStream(), new MemoryStream(), new MemoryStream(rangeCoder), outputLength, leaveOpen: false);
        var buffer = new byte[3];
        Assert.Equal(3, decoder.Read(buffer));
        Assert.Equal(main[..3], buffer);
        Assert.Throws<InvalidDataException>(() => decoder.Read(buffer));
    }

#pragma warning disable CA5394 // Reproducible test data, not a secret
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Bcj2_MatchesByteByByteDecoder(int seed)
    {
        var random = new Random(seed);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var large = iteration % 10 == 0;
            var main = CreateX86Like(random, random.Next(0, large ? 5000 : 300));
            var call = new byte[random.Next(0, large ? 5000 : 200)];
            var jump = new byte[random.Next(0, large ? 5000 : 200)];
            var rangeCoder = new byte[random.Next(0, large ? 2000 : 100)];
            random.NextBytes(call);
            random.NextBytes(jump);
            random.NextBytes(rangeCoder);
            long outputLength = random.Next(4) switch
            {
                0 => -1,
                1 => random.Next(0, main.Length + 1),
                _ => main.Length + random.Next(0, 40),
            };

            var (expected, expectedError) = DecodeBcj2ByteByByte(main, call, jump, rangeCoder, outputLength);
            var maxReadSize = random.Next(4) == 0 ? 1 : random.Next(1, 600);
            var maxChunkSize = random.Next(4) == 0 ? 1 : random.Next(1, 300);
            using var decoder = new Bcj2DecoderStream(
                new ChunkedReadStream(main, random, maxChunkSize),
                new ChunkedReadStream(call, random, maxChunkSize),
                new ChunkedReadStream(jump, random, maxChunkSize),
                new ChunkedReadStream(rangeCoder, random, maxChunkSize),
                outputLength,
                leaveOpen: false);

            using var output = new MemoryStream();
            string? error = null;
            var buffer = new byte[maxReadSize];
            try
            {
                int read;
                while ((read = decoder.Read(buffer, 0, random.Next(1, maxReadSize + 1))) > 0)
                {
                    output.Write(buffer, 0, read);
                }
            }
            catch (InvalidDataException ex)
            {
                error = ex.Message;
            }

            Assert.Equal(expectedError, error);
            if (error is null)
            {
                Assert.Equal(expected, output.ToArray());
            }
            else
            {
                // The bytes of the read that throws are lost
                Assert.Equal(expected.AsSpan(0, (int)output.Length).ToArray(), output.ToArray());
            }
        }

        // Dense instructions, or a few instructions far apart so the vectorized search scans long runs
        static byte[] CreateX86Like(Random random, int length)
        {
            var data = new byte[length];
            var density = random.Next(3) switch
            {
                0 => 10,
                1 => 100,
                _ => 1000,
            };
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = random.Next(density) switch
                {
                    0 or 1 => 0x0F,
                    2 => 0xE8,
                    3 => 0xE9,
                    4 or 5 => (byte)(0x80 + random.Next(16)),
                    6 => (byte)(random.Next(2) == 0 ? 0x00 : 0xFF),
                    _ => (byte)random.Next(0x10, 0x80),
                };
            }

            return data;
        }
    }

    /// <summary>Decodes BCJ2 one byte at a time, as the BCJ2 decoder of 7-Zip does, and returns the error message when the data is invalid.</summary>
    private static (byte[] Output, string? Error) DecodeBcj2ByteByByte(byte[] main, byte[] call, byte[] jump, byte[] rangeCoder, long outputLength)
    {
        var output = new List<byte>();
        var probs = new ushort[258];
        probs.AsSpan().Fill(1024);
        int mainPosition = 0, callPosition = 0, jumpPosition = 0, rangeCoderPosition = 0;
        uint range = 0, code = 0;
        var initialized = false;
        byte previous = 0;
        try
        {
            while (outputLength < 0 || output.Count < outputLength)
            {
                if (mainPosition == main.Length)
                {
                    if (outputLength >= 0)
                        throw new InvalidDataException("The BCJ2 data is corrupt: the main stream is too short.");

                    break;
                }

                var b = main[mainPosition++];
                output.Add(b);
                if ((b & 0xFE) != 0xE8 && (previous != 0x0F || (b & 0xF0) != 0x80))
                {
                    previous = b;
                    continue;
                }

                if (output.Count == outputLength)
                    break;

                if (DecodeBit(b == 0xE8 ? previous : b == 0xE9 ? 256 : 257) == 0)
                {
                    previous = b;
                    continue;
                }

                uint address = 0;
                for (var i = 0; i < 4; i++)
                {
                    address = (address << 8) | (b == 0xE8 ? ReadByte(call, ref callPosition) : ReadByte(jump, ref jumpPosition));
                }

                var dest = address - (uint)(output.Count + 4);
                for (var i = 0; i < 4 && (outputLength < 0 || output.Count < outputLength); i++)
                {
                    output.Add((byte)(dest >> (8 * i)));
                }

                previous = (byte)(dest >> 24);
            }
        }
        catch (InvalidDataException ex)
        {
            return (output.ToArray(), ex.Message);
        }

        return (output.ToArray(), null);

        uint DecodeBit(int index)
        {
            if (!initialized)
            {
                initialized = true;
                for (var i = 0; i < 5; i++)
                {
                    code = (code << 8) | ReadByte(rangeCoder, ref rangeCoderPosition);
                }

                range = uint.MaxValue;
            }

            uint prob = probs[index];
            var bound = (range >> 11) * prob;
            uint bit;
            if (code < bound)
            {
                range = bound;
                probs[index] = (ushort)(prob + ((2048 - prob) >> 5));
                bit = 0;
            }
            else
            {
                range -= bound;
                code -= bound;
                probs[index] = (ushort)(prob - (prob >> 5));
                bit = 1;
            }

            if (range < (1u << 24))
            {
                range <<= 8;
                code = (code << 8) | ReadByte(rangeCoder, ref rangeCoderPosition);
            }

            return bit;
        }

        static byte ReadByte(byte[] data, ref int position)
        {
            if (position == data.Length)
                throw new InvalidDataException("Unexpected end of data.");

            return data[position++];
        }
    }

    /// <summary>A stream that returns at most a random number of bytes per read, so the decoders see data split at any position.</summary>
    private sealed class ChunkedReadStream(byte[] data, Random random, int maxChunkSize) : MemoryStream(data, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, random.Next(1, maxChunkSize + 1)));

        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, random.Next(1, maxChunkSize + 1))]);
    }
#pragma warning restore CA5394

    [Fact]
    public void Lzma2DictionaryProperty()
    {
        Assert.Equal(4096u, LzmaConstants.GetLzma2DictionarySize(0));
        Assert.Equal(6144u, LzmaConstants.GetLzma2DictionarySize(1));
        Assert.Equal(uint.MaxValue, LzmaConstants.GetLzma2DictionarySize(40));
        Assert.Equal((byte)22, LzmaConstants.GetLzma2DictionaryProperty(1 << 23));
        Assert.Throws<InvalidDataException>(() => LzmaConstants.GetLzma2DictionarySize(41));
    }
}
