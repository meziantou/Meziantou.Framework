using System.IO.Hashing;
using Meziantou.Framework.WebPlatform.Compression;

namespace Meziantou.Framework.WebPlatform.Tests.Compression;

// The compression contexts of CompressionStream and DecompressionStream (https://compression.spec.whatwg.org/)
public sealed class CompressionTests
{
    private static readonly byte[] Text = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 5000).Select(i => $"{i % 97},")));

    // "expected output", from WPT compression/resources/decompression-input.js
    private static readonly byte[] Deflate = [120, 156, 75, 173, 40, 72, 77, 46, 73, 77, 81, 200, 47, 45, 41, 40, 45, 1, 0, 48, 173, 6, 36];
    private static readonly byte[] Gzip = [31, 139, 8, 0, 0, 0, 0, 0, 0, 3, 75, 173, 40, 72, 77, 46, 73, 77, 81, 200, 47, 45, 41, 40, 45, 1, 0, 176, 1, 57, 179, 15, 0, 0, 0];

    public static TheoryData<string> Formats => ["brotli", "deflate", "deflate-raw", "gzip"];

    [Theory]
    [MemberData(nameof(Formats))]
    public void RoundTrip_ByteByByte(string formatName)
    {
        var format = CompressionFormats.Parse(formatName)!.Value;
        var compressed = Compress(format, Text);
        using var decompressor = Decompressor.Create(format);
        var output = new List<byte>();
        foreach (var value in compressed)
        {
            output.AddRange(Concat(decompressor.Decompress([value])));
            Assert.False(decompressor.HasTrailingInput);
        }

        output.AddRange(Concat(decompressor.Finish()));
        Assert.Equal(Text, output);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Decompress_LargeOutput_IsReturnedInChunks(string formatName)
    {
        // The output is not accumulated in a single array, whose length is limited
        var format = CompressionFormats.Parse(formatName)!.Value;
        var input = new byte[(5 * Decompressor.OutputChunkSize) + 123];
        input.AsSpan().Fill((byte)'a');
        using var decompressor = Decompressor.Create(format);
        var chunks = decompressor.Decompress(Compress(format, input));
        Assert.All(chunks, chunk => Assert.InRange(chunk.Length, 1, Decompressor.OutputChunkSize));
        Assert.Equal(input, Concat(chunks));
        Assert.Empty(decompressor.Finish());
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void RoundTrip_EmptyInput(string formatName)
    {
        var format = CompressionFormats.Parse(formatName)!.Value;
        using var decompressor = Decompressor.Create(format);
        Assert.Empty(decompressor.Decompress(Compress(format, [])));
        Assert.Empty(decompressor.Finish());
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Decompress_Truncated_Throws(string formatName)
    {
        var format = CompressionFormats.Parse(formatName)!.Value;
        var compressed = Compress(format, Text);
        using var decompressor = Decompressor.Create(format);
        decompressor.Decompress(compressed.AsSpan(0, compressed.Length - 1));
        Assert.Throws<InvalidDataException>(() => decompressor.Finish());
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Decompress_TrailingInput(string formatName)
    {
        var format = CompressionFormats.Parse(formatName)!.Value;
        using var decompressor = Decompressor.Create(format);
        Assert.Equal(Text, Concat(decompressor.Decompress([.. Compress(format, Text), 0])));
        Assert.True(decompressor.HasTrailingInput);

        using var decompressor2 = Decompressor.Create(format);
        decompressor2.Decompress(Compress(format, Text));
        Assert.False(decompressor2.HasTrailingInput);
        decompressor2.Decompress([1]);
        Assert.True(decompressor2.HasTrailingInput);
    }

    [Fact]
    public void Inflate_StoredAndBackReferences()
    {
        // A stored block "abc", then a fixed block with a back-reference that overlaps its output (length 6, distance 3)
        byte[] data = [0x00, 0x03, 0x00, 0xFC, 0xFF, (byte)'a', (byte)'b', (byte)'c', 0x83, 0x20, 0x00];
        using var decompressor = Decompressor.Create(CompressionFormat.DeflateRaw);
        Assert.Equal("abcabcabc"u8.ToArray(), Concat(decompressor.Decompress(data)));
        Assert.True(decompressor.IsEnded);
    }

    [Fact]
    public void Inflate_DistanceTooFarBack_Throws()
    {
        // A fixed block whose first symbol is a back-reference (length 3, distance 1)
        using var decompressor = Decompressor.Create(CompressionFormat.DeflateRaw);
        Assert.Throws<InvalidDataException>(() => decompressor.Decompress([0x03, 0x02, 0x00]));
    }

    [Fact]
    public void ZLib_PresetDictionary_Throws()
    {
        using var decompressor = Decompressor.Create(CompressionFormat.Deflate);
        Assert.Throws<InvalidDataException>(() => decompressor.Decompress([0x78, 0xBB, 0x74, 0xEE, 0x09, 0x59]));
    }

    [Fact]
    public void ZLib_IncorrectChecksum_Throws()
    {
        var data = Deflate.ToArray();
        data[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => Decompressor.Create(CompressionFormat.Deflate).Decompress(data));
    }

    [Fact]
    public void Gzip_HeaderFields()
    {
        // FEXTRA, FNAME, FCOMMENT and a correct FHCRC
        byte[] header = [31, 139, 8, 0x1E, 0, 0, 0, 0, 0, 3, 2, 0, (byte)'x', (byte)'y', (byte)'a', 0, (byte)'c', 0];
        var crc = Crc32.HashToUInt32(header);
        byte[] data = [.. header, (byte)crc, (byte)(crc >> 8), .. Gzip.AsSpan(10)];

        using var decompressor = Decompressor.Create(CompressionFormat.Gzip);
        Assert.Equal("expected output"u8.ToArray(), Concat(decompressor.Decompress(data)));
        Assert.True(decompressor.IsEnded);

        data[header.Length] ^= 1;
        Assert.Throws<InvalidDataException>(() => Decompressor.Create(CompressionFormat.Gzip).Decompress(data));
    }

    [Fact]
    public void Gzip_LongHeaderFieldsInManyChunks_AreNotRetained()
    {
        // The fields of the header that are decoded are discarded: a long FNAME or FCOMMENT received in many chunks is not
        // accumulated (and scanned again) until its end
        byte[] fixedHeader = [31, 139, 8, 0x1A, 0, 0, 0, 0, 0, 3];
        var chunk = new byte[1024];
        chunk.AsSpan().Fill((byte)'n');
        var crc = new Crc32();
        crc.Append(fixedHeader);

        using var decompressor = Decompressor.Create(CompressionFormat.Gzip);
        Assert.Empty(decompressor.Decompress(fixedHeader));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 4096; i++)
        {
            Assert.Empty(decompressor.Decompress(chunk));
            crc.Append(chunk);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 2 * 1024 * 1024);

        byte[] end = [0, (byte)'c', 0];
        crc.Append(end);
        var headerCrc = crc.GetCurrentHashAsUInt32();
        Assert.Equal("expected output"u8.ToArray(), Concat(decompressor.Decompress([.. end, (byte)headerCrc, (byte)(headerCrc >> 8), .. Gzip.AsSpan(10)])));
        Assert.True(decompressor.IsEnded);
    }

    [Fact]
    public void Gzip_HeaderFieldsByteByByte()
    {
        byte[] header = [31, 139, 8, 0x1E, 0, 0, 0, 0, 0, 3, 2, 0, (byte)'x', (byte)'y', (byte)'a', 0, (byte)'c', 0];
        var crc = Crc32.HashToUInt32(header);
        byte[] data = [.. header, (byte)crc, (byte)(crc >> 8), .. Gzip.AsSpan(10)];
        foreach (var corrupt in new[] { false, true })
        {
            if (corrupt)
            {
                data[header.Length] ^= 1;
            }

            using var decompressor = Decompressor.Create(CompressionFormat.Gzip);
            var output = new List<byte>();
            var exception = Record.Exception(() =>
            {
                foreach (var value in data)
                {
                    output.AddRange(Concat(decompressor.Decompress([value])));
                }
            });

            if (corrupt)
            {
                Assert.IsType<InvalidDataException>(exception);
            }
            else
            {
                Assert.Null(exception);
                Assert.Equal("expected output"u8.ToArray(), output);
            }
        }
    }

    [Theory]
    [InlineData("deflate")]
    [InlineData("deflate-raw")]
    [InlineData("gzip")]
    public void Decompress_MatchesTheBaseClassLibrary(string formatName)
    {
        // The matches of every distance and length, the codes longer than the lookup tables, and the ends of the chunks of the
        // input and of the output at any position of a symbol
        var format = CompressionFormats.Parse(formatName)!.Value;
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        var random = new Random(42);
        var literals = new byte[100_000];
        random.NextBytes(literals);
        var skewed = new byte[200_000];
        for (var i = 0; i < skewed.Length; i++)
        {
            skewed[i] = (byte)Math.Min(255, -Math.Log(random.NextDouble()) * 12);
        }

        var matches = new byte[300_000];
        random.NextBytes(matches.AsSpan(0, 40_000));
        for (var i = 40_000; i < matches.Length;)
        {
            var distance = random.Next(4) switch { 0 => random.Next(1, 9), 1 => random.Next(32_700, 32_769), _ => random.Next(1, 32_769) };
            for (var length = random.Next(3, 400); length > 0 && i < matches.Length; length--, i++)
            {
                matches[i] = matches[i - distance];
            }

            if (i < matches.Length)
            {
                matches[i++] = (byte)random.Next(256);
            }
        }
#pragma warning restore CA5394

        foreach (var data in new[] { literals, skewed, matches, new byte[200_000] })
        {
            var compressed = Compress(format, data);
            foreach (var chunkSize in new[] { compressed.Length, 65536, 1000, 17, 7 })
            {
                using var decompressor = Decompressor.Create(format);
                var output = new List<byte>();
                for (var i = 0; i < compressed.Length; i += chunkSize)
                {
                    output.AddRange(Concat(decompressor.Decompress(compressed.AsSpan(i, Math.Min(chunkSize, compressed.Length - i)))));
                }

                Assert.True(decompressor.IsEnded);
                Assert.False(decompressor.HasTrailingInput);
                Assert.True(output.ToArray().AsSpan().SequenceEqual(data));
            }
        }
    }

    [Fact]
    public void Gzip_SecondMember_IsTrailingInput()
    {
        using var decompressor = Decompressor.Create(CompressionFormat.Gzip);
        Assert.Equal("expected output"u8.ToArray(), Concat(decompressor.Decompress([.. Gzip, .. Gzip])));
        Assert.True(decompressor.HasTrailingInput);
    }

    [Fact]
    public void Brotli_Invalid_Throws()
    {
        Assert.Throws<InvalidDataException>(() => Decompressor.Create(CompressionFormat.Brotli).Decompress([0xFF, 0xFF, 0xFF, 0xFF]));
    }

    // The dictionary and the data of fetch/compression-dictionary/resources/compressed-data.py (WPT): "brotli -D" and "zstd -D"
    private static readonly byte[] TestDictionary = "This is a test dictionary.\n"u8.ToArray();

    private static readonly byte[] DcbData = Convert.FromHexString("ff44434253969bcf5e960e0edbf0a4bdde6b0b3e9381e156de7f5b91ce8391624270f416a198018062a44c1ddf12848caec2ca6022076e810514c9b7c3448ebc16e0150eecc1ee34333e0d");

    private static readonly byte[] DczData = Convert.FromHexString("5e2a4d182000000053969bcf5e960e0edbf0a4bdde6b0b3e9381e156de7f5b91ce8391624270f41628b52ffd2434f5000098636f6d70726573736564617461207573696e67030059f97354462726109e99f2bc");

    [Theory]
    [InlineData("dcb")]
    [InlineData("dcz")]
    public void DictionaryDecompressor_DecodesWithDictionary(string coding)
    {
        var data = coding == "dcb" ? DcbData : DczData;
        var decoded = DictionaryDecompressor.Decompress(coding, data, TestDictionary, System.Security.Cryptography.SHA256.HashData(TestDictionary), maxLength: 1024);
        Assert.Equal("This is compressed test data using a test dictionary"u8.ToArray(), decoded);
    }

    [Theory]
    [InlineData("dcb")]
    [InlineData("dcz")]
    public void DictionaryDecompressor_OtherDictionary_Throws(string coding)
    {
        var data = coding == "dcb" ? DcbData : DczData;
        byte[] otherDictionary = [.. TestDictionary, (byte)'!'];
        Assert.Throws<InvalidDataException>(() => DictionaryDecompressor.Decompress(coding, data, otherDictionary, System.Security.Cryptography.SHA256.HashData(otherDictionary), maxLength: 1024));
    }

    [Fact]
    public void DictionaryDecompressor_Brotli_WithoutDictionary()
    {
        var compressed = Compress(CompressionFormat.Brotli, Text);
        Assert.Equal(Text, DictionaryDecompressor.DecompressBrotli(compressed, [], maxLength: Text.Length));
    }

    [Fact]
    public void DictionaryDecompressor_Brotli_TooLong_Throws()
    {
        var compressed = Compress(CompressionFormat.Brotli, Text);
        Assert.Throws<InvalidDataException>(() => DictionaryDecompressor.DecompressBrotli(compressed, TestDictionary, maxLength: 100));
    }

    [Fact]
    public void DictionaryDecompressor_TruncatedHeader_Throws()
    {
        Assert.Throws<InvalidDataException>(() => DictionaryDecompressor.Decompress("dcb", DcbData.AsSpan(0, 20), TestDictionary, System.Security.Cryptography.SHA256.HashData(TestDictionary), maxLength: 1024));
    }

    private static byte[] Compress(CompressionFormat format, ReadOnlySpan<byte> input)
    {
        using var compressor = new Compressor(format);
        return [.. compressor.Compress(input), .. compressor.Finish()];
    }

    private static byte[] Concat(List<byte[]> chunks) => [.. chunks.SelectMany(chunk => chunk)];
}
