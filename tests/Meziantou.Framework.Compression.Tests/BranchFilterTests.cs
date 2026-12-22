using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression.Tests;

public sealed class BranchFilterTests
{
    public static TheoryData<string> Kinds => [.. Enum.GetNames<BranchFilterKind>()];

    /// <summary>Decodes the LZMA2 data of the first block of an XZ file made by xz: the data before the decoding of the other filters.</summary>
    private static byte[] GetFilteredData(byte[] xz)
    {
        var headerSize = (xz[12] + 1) * 4;
        var filterCount = (xz[13] & 3) + 1;
        var position = 14;
        byte dictionaryProperty = 0;
        for (var i = 0; i < filterCount; i++)
        {
            var id = xz[position++];
            var propertiesSize = xz[position++];
            if (id == 0x21)
            {
                dictionaryProperty = xz[position];
            }

            position += propertiesSize;
        }

        using var decoder = new Lzma2DecoderStream(new MemoryStream(xz, 12 + headerSize, xz.Length - 12 - headerSize), dictionaryProperty, leaveOpen: false);
        return LzmaCodecTests.ReadAll(decoder);
    }

    private static byte[] Encode(byte[] data, BranchFilterKind kind, uint startOffset, int writeSize)
    {
        using var output = new MemoryStream();
        using (var encoder = new BranchFilterEncoderStream(output, kind, startOffset, leaveOpen: true))
        {
            for (var i = 0; i < data.Length; i += writeSize)
            {
                encoder.Write(data.AsSpan(i, Math.Min(writeSize, data.Length - i)));
            }
        }

        return output.ToArray();
    }

    private static byte[] Decode(byte[] data, BranchFilterKind kind, uint startOffset, int readSize)
    {
        using var decoder = new BranchFilterDecoderStream(new MemoryStream(data), kind, startOffset, leaveOpen: false);
        return LzmaCodecTests.ReadAll(decoder, readSize);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void DecodeXzFile(string kindName)
    {
        var name = kindName.ToLowerInvariant();
        using var stream = new XzStream(File.OpenRead(LzmaCodecTests.GetTestDataPath($"xz-filter-{name}.xz")), CompressionMode.Decompress);
        Assert.Equal(LzmaCodecTests.ReadTestData("filter-input.bin"), LzmaCodecTests.ReadAll(stream, readSize: 1));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EncoderMatchesXz(string kindName)
    {
        var kind = Enum.Parse<BranchFilterKind>(kindName);
        var name = kindName.ToLowerInvariant();
        var input = LzmaCodecTests.ReadTestData("filter-input.bin");
        var expected = GetFilteredData(LzmaCodecTests.ReadTestData($"xz-filter-{name}.xz"));

        // The filter converts instructions: the test data contains some for each architecture
        Assert.NotEqual(input, expected);
        Assert.Equal(expected, Encode(input, kind, startOffset: 0, writeSize: 7));
        Assert.Equal(input, Decode(expected, kind, startOffset: 0, readSize: 5));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void RoundTrip(string kindName)
    {
        var kind = Enum.Parse<BranchFilterKind>(kindName);
        byte[] data = [.. LzmaCodecTests.ReadTestData("filter-input.bin"), .. LzmaCodecTests.CreateRandom(200_000, seed: (int)kind)];
        foreach (var startOffset in new uint[] { 0, 16, 0xFFFF_FFF0 })
        {
            var encoded = Encode(data, kind, startOffset, writeSize: 100_003);
            Assert.Equal(encoded, Encode(data, kind, startOffset, writeSize: 1));
            Assert.Equal(data, Decode(encoded, kind, startOffset, readSize: 81920));
            Assert.Equal(data, Decode(encoded, kind, startOffset, readSize: 1));
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void RoundTrip_ShortData(string kindName)
    {
        var kind = Enum.Parse<BranchFilterKind>(kindName);
        for (var length = 0; length < 20; length++)
        {
            var data = Enumerable.Repeat((byte)0xE8, length).ToArray();
            Assert.Equal(data, Decode(Encode(data, kind, 0, writeSize: 3), kind, 0, readSize: 2));
        }
    }

    [Fact]
    public void Delta_DecodeXzFile()
    {
        using var stream = new XzStream(File.OpenRead(LzmaCodecTests.GetTestDataPath("xz-filter-delta.xz")), CompressionMode.Decompress);
        Assert.Equal(LzmaCodecTests.ReadTestData("filter-input.bin"), LzmaCodecTests.ReadAll(stream));
    }

    public static TheoryData<string> XzFilters => ["x86", "arm", "armthumb", "arm64", "powerpc", "ia64", "sparc", "riscv", "delta"];

    private static XzFilter GetXzFilter(string name, byte[] xzFile) => name switch
    {
        "x86" => XzFilter.X86,
        "arm" => XzFilter.Arm,
        "armthumb" => XzFilter.ArmThumb,
        "arm64" => XzFilter.Arm64,
        "powerpc" => XzFilter.PowerPC,
        "ia64" => XzFilter.IA64,
        "sparc" => XzFilter.Sparc,
        "riscv" => XzFilter.RiscV,
        _ => XzFilter.Delta(xzFile[16] + 1),
    };

    [Theory]
    [MemberData(nameof(XzFilters))]
    public void XzStream_FilterMatchesXz(string name)
    {
        var input = LzmaCodecTests.ReadTestData("filter-input.bin");
        var file = LzmaCodecTests.ReadTestData($"xz-filter-{name}.xz");
        using var output = new MemoryStream();
        using (var stream = new XzStream(output, new XzCompressionOptions { Filters = [GetXzFilter(name, file)] }, leaveOpen: true))
        {
            stream.Write(input);
        }

        // The flags of the block, the ID and the properties of the filter, then the filtered data
        var compressed = output.ToArray();
        var flagsLength = 3 + file[15];
        Assert.Equal(file.AsSpan(13, flagsLength).ToArray(), compressed.AsSpan(13, flagsLength).ToArray());
        Assert.Equal(GetFilteredData(file), GetFilteredData(compressed));

        output.Position = 0;
        using var decompress = new XzStream(output, CompressionMode.Decompress);
        Assert.Equal(input, LzmaCodecTests.ReadAll(decompress));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(100)]
    [InlineData(256)]
    public void Delta_RoundTrip(int distance)
    {
        var data = LzmaCodecTests.CreateRandom(20_000, seed: distance);
        var expected = data.Select((value, index) => (byte)(value - (index >= distance ? data[index - distance] : 0))).ToArray();
        foreach (var writeSize in new[] { 1, 7, 255, 4099, data.Length })
        {
            using var output = new MemoryStream();
            using (var encoder = new DeltaEncoderStream(output, distance, leaveOpen: true))
            {
                for (var i = 0; i < data.Length; i += writeSize)
                {
                    encoder.Write(data.AsSpan(i, Math.Min(writeSize, data.Length - i)));
                }
            }

            Assert.Equal(expected, output.ToArray());
        }

        using var decoder = new DeltaDecoderStream(new MemoryStream(expected), distance, leaveOpen: false);
        Assert.Equal(data, LzmaCodecTests.ReadAll(decoder, readSize: 1000));
    }

    [Fact]
    public async Task Delta_EveryDistance()
    {
        // The reads end in the middle of the vectors and of the distances
        var data = GetDifferentialData("random");
        data = data[..Math.Min(data.Length, 3000)];
        foreach (var distance in Enumerable.Range(1, 40).Concat([63, 64, 65, 255, 256]))
        {
            var expected = data.ToArray();
            for (var i = distance; i < expected.Length; i++)
            {
                expected[i] += expected[i - distance];
            }

            foreach (var readSize in (int[])[1, 15, 16, 17, 33, 100, 5000])
            {
                using (var decoder = new DeltaDecoderStream(new MemoryStream(data), distance, leaveOpen: false))
                {
                    Assert.Equal(expected, LzmaCodecTests.ReadAll(decoder, readSize));
                }

                await using var asyncDecoder = new DeltaDecoderStream(BZip2StreamTests.CreateAsyncOnlyReadStream(data, 77), distance, leaveOpen: false);
                Assert.Equal(expected, await BZip2StreamTests.ReadAllAsync(asyncDecoder, readSize));
            }
        }
    }

    [Fact]
    public void Delta_InvalidDistance()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeltaEncoderStream(new MemoryStream(), 0, leaveOpen: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeltaEncoderStream(new MemoryStream(), 257, leaveOpen: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => XzFilter.Delta(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => XzFilter.Delta(257));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeltaDecoderStream(new MemoryStream(), 0, leaveOpen: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeltaDecoderStream(new MemoryStream(), 257, leaveOpen: false));
    }

    public static TheoryData<string> DifferentialData => ["random", "opcodes", "filter-input", "executable"];

    [Theory]
    [MemberData(nameof(DifferentialData))]
    public void X86_MatchesReferenceImplementation(string dataName)
    {
        var data = GetDifferentialData(dataName);
        foreach (var isEncoder in new[] { true, false })
        {
            foreach (var startOffset in new uint[] { 0, 3, 0xFFFF_FFF0 })
            {
                foreach (var chunkSize in new[] { int.MaxValue, 16, 1000, 4099 })
                {
                    var expected = data.ToArray();
                    var expectedProcessed = ConvertInChunks(expected, chunkSize, new ReferenceX86Filter(startOffset, isEncoder).Convert);
                    var actual = data.ToArray();
                    var actualProcessed = ConvertInChunks(actual, chunkSize, new BranchFilter(BranchFilterKind.X86, startOffset, isEncoder).Convert);
                    Assert.Equal(expectedProcessed, actualProcessed);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(DifferentialData))]
    public void RarE8_MatchesReferenceImplementation(string dataName)
    {
        var data = GetDifferentialData(dataName);
        foreach (var type in new[] { RarFilterType.E8, RarFilterType.E8E9 })
        {
            foreach (var rar5 in new[] { true, false })
            {
                foreach (var fileOffset in new uint[] { 0, 3, 0xFFFF_F000 })
                {
                    foreach (var length in new[] { 0, 1, 4, 5, 6, 9, 100, data.Length })
                    {
                        var expected = data.AsSpan(0, Math.Min(length, data.Length)).ToArray();
                        ReferenceRarE8(expected, fileOffset, type is RarFilterType.E8E9, rar5);
                        var buffer = new byte[expected.Length * 2];
                        data.AsSpan(0, expected.Length).CopyTo(buffer);
                        var filter = new RarFilter { Type = type, Length = expected.Length };
                        Assert.Equal(0, filter.Apply(buffer, fileOffset, rar5));
                        Assert.Equal(expected, buffer.AsSpan(0, expected.Length).ToArray());
                    }
                }
            }
        }
    }

    private static byte[] GetDifferentialData(string name)
    {
        switch (name)
        {
            case "random":
                return LzmaCodecTests.CreateRandom(100_000, seed: 1);

            case "opcodes":
                // Many opcodes, and many 0x00 and 0xFF bytes, so that most of the paths of the x86 filter run
                var data = LzmaCodecTests.CreateRandom(100_000, seed: 2);
                for (var i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)((data[i] & 7) switch
                    {
                        0 => 0xE8,
                        1 => 0xE9,
                        2 => 0x00,
                        3 => 0xFF,
                        _ => data[i],
                    });
                }

                return data;

            case "filter-input":
                return LzmaCodecTests.ReadTestData("filter-input.bin");

            default:
                // The machine code of the native runtime library, or the code of the managed one
                var directory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
                var path = new[] { "coreclr.dll", "libcoreclr.so", "libcoreclr.dylib" }.Select(fileName => Path.Combine(directory, fileName)).FirstOrDefault(File.Exists) ?? typeof(object).Assembly.Location;
                using (var stream = File.OpenRead(path))
                {
                    var result = new byte[Math.Min(stream.Length, 1024 * 1024)];
                    stream.ReadExactly(result);
                    return result;
                }
        }
    }

    /// <summary>Converts <paramref name="data"/> as the filter streams do: the bytes a call does not process are given again to the next call, with the next data.</summary>
    private static int ConvertInChunks(byte[] data, int chunkSize, ConvertDelegate convert)
    {
        var position = 0;
        while (true)
        {
            var end = (int)Math.Min((long)position + chunkSize, data.Length);
            var processed = convert(data.AsSpan(position, end - position));
            if (end == data.Length)
                return position + processed;

            position += processed;
        }
    }

    private delegate int ConvertDelegate(Span<byte> buffer);

    /// <summary>The x86 filter as it was before it skipped the bytes that are not opcodes in bulk.</summary>
    private sealed class ReferenceX86Filter(uint startOffset, bool isEncoder)
    {
        private static readonly bool[] MaskToAllowedStatus = [true, true, true, false, true, false, false, false];
        private static readonly uint[] MaskToBitNumber = [0, 1, 2, 2, 3, 3, 3, 3];

        private uint _position = startOffset;
        private uint _prevMask;
        private uint _prevPosition = unchecked(startOffset - 5);

        private static bool Test86MSByte(byte b) => b is 0 or 0xFF;

        public int Convert(Span<byte> buffer)
        {
            if (buffer.Length < 5)
                return 0;

            var nowPos = _position;
            var prevMask = _prevMask;
            var prevPos = _prevPosition;
            if (nowPos - prevPos > 5)
            {
                prevPos = nowPos - 5;
            }

            var limit = buffer.Length - 5;
            var bufferPos = 0;
            while (bufferPos <= limit)
            {
                var b = buffer[bufferPos];
                if (b is not 0xE8 and not 0xE9)
                {
                    bufferPos++;
                    continue;
                }

                var offset = nowPos + (uint)bufferPos - prevPos;
                prevPos = nowPos + (uint)bufferPos;
                if (offset > 5)
                {
                    prevMask = 0;
                }
                else
                {
                    for (uint i = 0; i < offset; i++)
                    {
                        prevMask &= 0x77;
                        prevMask <<= 1;
                    }
                }

                b = buffer[bufferPos + 4];
                if (Test86MSByte(b) && MaskToAllowedStatus[(prevMask >> 1) & 0x7] && (prevMask >> 1) < 0x10)
                {
                    var src = ((uint)b << 24) | ((uint)buffer[bufferPos + 3] << 16) | ((uint)buffer[bufferPos + 2] << 8) | buffer[bufferPos + 1];
                    uint dest;
                    while (true)
                    {
                        dest = isEncoder ? src + (nowPos + (uint)bufferPos + 5) : src - (nowPos + (uint)bufferPos + 5);
                        if (prevMask == 0)
                            break;

                        var index = MaskToBitNumber[prevMask >> 1];
                        b = (byte)(dest >> (int)(24 - (index * 8)));
                        if (!Test86MSByte(b))
                            break;

                        src = dest ^ ((1u << (int)(32 - (index * 8))) - 1);
                    }

                    buffer[bufferPos + 4] = (byte)~(((dest >> 24) & 1) - 1);
                    buffer[bufferPos + 3] = (byte)(dest >> 16);
                    buffer[bufferPos + 2] = (byte)(dest >> 8);
                    buffer[bufferPos + 1] = (byte)dest;
                    bufferPos += 5;
                    prevMask = 0;
                }
                else
                {
                    bufferPos++;
                    prevMask |= 1;
                    if (Test86MSByte(b))
                    {
                        prevMask |= 0x10;
                    }
                }
            }

            _prevMask = prevMask;
            _prevPosition = prevPos;
            _position += (uint)bufferPos;
            return bufferPos;
        }
    }

    /// <summary>The E8 and E8E9 filters of RAR as they were before they skipped the bytes that are not opcodes in bulk.</summary>
    private static void ReferenceRarE8(Span<byte> data, uint fileOffset, bool e9, bool rar5)
    {
        const uint FileSize = 0x1000000;
        for (var position = 0; position + 4 < data.Length;)
        {
            var value = data[position++];
            if (value is not 0xE8 && !(e9 && value is 0xE9))
                continue;

            var offset = (uint)position + fileOffset;
            if (rar5)
            {
                offset %= FileSize;
            }

            var address = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
            if ((address & 0x80000000) != 0)
            {
                if (((address + offset) & 0x80000000) == 0)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(data[position..], address + FileSize);
                }
            }
            else if (((address - FileSize) & 0x80000000) != 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data[position..], address - offset);
            }

            position += 4;
        }
    }
}
