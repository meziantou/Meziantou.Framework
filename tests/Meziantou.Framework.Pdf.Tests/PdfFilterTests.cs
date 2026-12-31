using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfFilterTests
{
    private const long Limit = 1 << 24;

    public static TheoryData<byte[]> Samples => new()
    {
        Array.Empty<byte>(),
        "a"u8.ToArray(),
        "Hello, world"u8.ToArray(),
        Enumerable.Repeat((byte)'A', 1000).ToArray(),
        Enumerable.Range(0, 5000).Select(i => (byte)(i * 7 % 251)).ToArray(),
        Enumerable.Range(0, 70000).Select(i => (byte)((i / 13) ^ (i % 5))).ToArray(),
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void FlateRoundTrip(byte[] data) => Assert.Equal(data, FlateFilter.Decode(FlateFilter.Encode(data), Limit));

    [Theory]
    [MemberData(nameof(Samples))]
    public void LzwRoundTrip(byte[] data) => Assert.Equal(data, LzwFilter.Decode(LzwFilter.Encode(data), earlyChange: 1, Limit));

    [Theory]
    [MemberData(nameof(Samples))]
    public void AsciiHexRoundTrip(byte[] data) => Assert.Equal(data, AsciiHexFilter.Decode(AsciiHexFilter.Encode(data), Limit));

    [Theory]
    [MemberData(nameof(Samples))]
    public void Ascii85RoundTrip(byte[] data) => Assert.Equal(data, Ascii85Filter.Decode(Ascii85Filter.Encode(data), Limit));

    [Theory]
    [MemberData(nameof(Samples))]
    public void RunLengthRoundTrip(byte[] data) => Assert.Equal(data, RunLengthFilter.Decode(RunLengthFilter.Encode(data), Limit));

    [Fact]
    public void LzwExampleOfTheSpecification()
    {
        // ISO 32000-2, 7.4.4.2: the example of the LZWDecode filter
        byte[] encoded = [0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01];

        Assert.Equal(new byte[] { 45, 45, 45, 45, 45, 65, 45, 45, 45, 66 }, LzwFilter.Decode(encoded, earlyChange: 1, Limit));
        Assert.Equal(encoded, LzwFilter.Encode([45, 45, 45, 45, 45, 65, 45, 45, 45, 66]));
    }

    [Theory]
    [InlineData("9jqo^~>", "Man ")]
    [InlineData("9jqo^BlbD-BleB1DJ+*+F(f,q~>", "Man is distinguished")]
    [InlineData("z~>", "\0\0\0\0")]
    [InlineData("<~9jqo^~>", "Man ")]
    [InlineData("9jq\n o^~>", "Man ")]
    [InlineData("9jqo~>", "Man")]
    [InlineData("~>", "")]
    public void Ascii85Vectors(string encoded, string expected) => Assert.Equal(expected, Encoding.Latin1.GetString(Ascii85Filter.Decode(Encoding.ASCII.GetBytes(encoded), Limit)));

    [Fact]
    public void Ascii85LargestGroup() => Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, Ascii85Filter.Decode("s8W-!~>"u8, Limit));

    [Fact]
    public void Ascii85GroupAboveTheLargestValueThrows() => Assert.Throws<InvalidPdfContentException>(() => Ascii85Filter.Decode("s8W-\"~>"u8, Limit));

    [Fact]
    public void Ascii85InvalidCharacterThrows() => Assert.Throws<InvalidPdfContentException>(() => Ascii85Filter.Decode("9jqo{~>"u8, Limit));

    [Fact]
    public void AsciiHexIgnoresWhitespaceAndPadsOddDigits()
    {
        Assert.Equal(new byte[] { 0x12, 0x34, 0x50 }, AsciiHexFilter.Decode("12 3\n45>trailing"u8, Limit));
        Assert.Throws<InvalidPdfContentException>(() => AsciiHexFilter.Decode("1G>"u8, Limit));
    }

    [Fact]
    public void RunLengthExample()
    {
        // A run of 3 'a' (257 - 254), a literal "bc" (1 + 1), end of data
        Assert.Equal("aaabc"u8.ToArray(), RunLengthFilter.Decode([254, (byte)'a', 1, (byte)'b', (byte)'c', 128, 0xFF], Limit));
    }

    [Fact]
    public void FlateWithoutZlibHeaderIsRawDeflate()
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write("raw deflate data"u8);
        }

        Assert.Equal("raw deflate data", Encoding.ASCII.GetString(FlateFilter.Decode(output.ToArray(), Limit)));
    }

    [Fact]
    public void FlateKeepsTheDataBeforeDamage()
    {
        var data = Enumerable.Range(0, 100_000).Select(i => (byte)(i % 97)).ToArray();
        var encoded = FlateFilter.Encode(data, CompressionLevel.NoCompression);

        // Cut the stream in the middle: the first stored blocks are still decoded
        var decoded = FlateFilter.Decode(encoded.AsMemory(0, encoded.Length / 2), Limit);

        Assert.NotEmpty(decoded);
        Assert.Equal(data.AsSpan(0, decoded.Length).ToArray(), decoded);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(5_000, false)]
    [InlineData(60_000, false)]
    [InlineData(500_000, false)]
    [InlineData(5_000, true)]
    [InlineData(500_000, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void FlateKeepsAllTheDataBeforeAnInvalidBlock(int length, bool isRepeated)
    {
        // The data, then a block of the type 3, which does not exist; the last bytes are 0 and 1, the values the decoder
        // looks for
        var data = new byte[length];
        if (!isRepeated)
        {
            new Random(length).NextBytes(data);
            data[^1] = (byte)(length & 1);
        }

        using var stream = new MemoryStream();
        using (var zlib = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
            zlib.Flush();
            stream.Write([0x07, 0, 0, 0, 0, 0, 0, 0]);
            Assert.Equal(data, FlateFilter.Decode(stream.ToArray(), Limit, out var isDamaged));
            Assert.True(isDamaged);
            Assert.Equal(data, FlateFilter.Decode(stream.ToArray(), length));
        }
    }

    [Fact]
    public void FlateKeepsTheBytesOfTheBlockThatIsDamaged()
    {
        // A block of fixed codes: the literals 'a' (0x91) and 'b' (0x92), the length 3, then a distance before the start
        // of the data
        var bits = "1" + "10" + "10010001" + "10010010" + "0000001" + "00100" + "0000000000000";
        var data = new byte[bits.Length / 8];
        for (var i = 0; i < data.Length * 8; i++)
        {
            data[i / 8] |= (byte)((bits[i] - '0') << (i % 8));
        }

        Assert.Equal("ab"u8.ToArray(), FlateFilter.Decode(data, Limit, out var isDamaged));
        Assert.True(isDamaged);
    }

    [Fact]
    public void FlateThatIsNotDeflateThrows()
    {
        Assert.Throws<InvalidPdfContentException>(() => FlateFilter.Decode(new byte[] { 0x78, 0x9C, 0xFF, 0xFF, 0xFF, 0xFF }, Limit));
    }

    [Fact]
    public void DecodedLengthIsLimited()
    {
        var bomb = FlateFilter.Encode(new byte[1_000_000]);

        Assert.Throws<PdfResourceLimitException>(() => FlateFilter.Decode(bomb, 1000));
        Assert.Throws<PdfResourceLimitException>(() => RunLengthFilter.Decode([129, 0, 129, 0, 129, 0, 129, 0, 129, 0, 129, 0, 129, 0, 129, 0, 129, 0], 1000));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void TheCountOfFiltersOfAStreamIsLimited(int count, bool isValid)
    {
        var data = "abc"u8.ToArray();
        for (var i = 0; i < count; i++)
        {
            data = RunLengthFilter.Encode(data);
        }

        var file = HandWrittenPdf.CreateSimple().Add(6, HandWrittenPdf.Stream(Encoding.Latin1.GetString(data), " /Filter [" + string.Concat(Enumerable.Repeat("/RunLengthDecode ", count)) + "]"));
        Assert.True(PdfDocument.Open(file.ToArray()).Objects.TryGetReference(6, out var reference));
        var stream = (PdfStream)reference.Resolve();
        if (isValid)
        {
            Assert.Equal("abc"u8.ToArray(), stream.GetDecodedData());
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => stream.GetDecodedData());
        }
    }

    [Theory]
    [InlineData(10_000, true)]
    [InlineData(9_999, false)]
    public void TheOutputsOfTheFiltersOfAStreamShareTheLimitOfTheDecodedData(int limit, bool isValid)
    {
        // Each fax filter gives 5,000 bytes from any data: the outputs of the first two are the data of the next ones
        const string Parameters = "<< /K -1 /Columns 400 /Rows 100 >>";
        var file = HandWrittenPdf.CreateSimple()
            .Add(6, HandWrittenPdf.Stream("0", " /Filter [/CCITTFaxDecode /CCITTFaxDecode /CCITTFaxDecode] /DecodeParms [" + Parameters + Parameters + Parameters + "]"));
        var document = PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxDecodedStreamLength = limit });
        Assert.True(document.Objects.TryGetReference(6, out var reference));
        var stream = (PdfStream)reference.Resolve();

        if (isValid)
        {
            Assert.HasCount(5000, stream.GetDecodedData());
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => stream.GetDecodedData());
        }
    }

    [Fact]
    public void PngPredictors()
    {
        // Four rows of three samples of one component of 8 bits, each row after its filter type
        byte[] filtered =
        [
            1, 10, 5, 5, // Sub: 10, 15, 20
            2, 1, 1, 1, // Up: 11, 16, 21
            3, 2, 2, 2, // Average
            4, 1, 1, 1, // Paeth
        ];
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Columns] = PdfInteger.Get(3) };

        var decoded = Predictor.Decode(filtered, parameters, Limit);

        Assert.Equal(new byte[] { 10, 15, 20, 11, 16, 21, 7, 13, 19, 8, 14, 20 }, decoded);
    }

    [Fact]
    public void PngUpEncoderIsTheInverseOfTheDecoder()
    {
        var data = Enumerable.Range(0, 60).Select(i => (byte)(i * 13)).ToArray();
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Columns] = PdfInteger.Get(6) };

        Assert.Equal(data, Predictor.Decode(Predictor.EncodePngUp(data, 6), parameters, Limit));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100_000)]
    public void BrotliRoundTrip(int length)
    {
        byte[] data = [.. Enumerable.Range(0, length).Select(i => (byte)(i * i % 251))];
        var stream = new PdfStream(new PdfDictionary { [PdfNames.Filter] = PdfNames.BrotliDecode });
        stream.SetEncodedData(EncodeBrotli(data));

        Assert.Equal(data, stream.GetDecodedData());
        Assert.Equal(data, BrotliFilter.Decode(EncodeBrotli(data), parameters: null, length));
        if (length > 1)
        {
            Assert.Throws<PdfResourceLimitException>(() => BrotliFilter.Decode(EncodeBrotli(data), parameters: null, length - 1));
        }
    }

    [Fact]
    public void BrotliWithAPredictor()
    {
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(2), [PdfNames.Columns] = PdfInteger.Get(3) };
        var stream = new PdfStream(new PdfDictionary { [PdfNames.Filter] = PdfNames.BrotliDecode, [PdfNames.DecodeParms] = parameters });
        stream.SetEncodedData(EncodeBrotli([10, 5, 5]));

        Assert.Equal(new byte[] { 10, 15, 20 }, stream.GetDecodedData());
    }

    [Fact]
    public void BrotliKeepsTheDataBeforeDamage()
    {
        // Data that does not compress
        byte[] data = [.. Enumerable.Range(0, 6250).SelectMany(i => System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(i)))];
        var encoded = EncodeBrotli(data);

        var decoded = BrotliFilter.Decode(encoded.AsMemory(0, encoded.Length / 2), parameters: null, Limit);

        Assert.True(decoded.Length is > 0 and < 200_000);
        Assert.True(data.AsSpan().StartsWith(decoded));
        Assert.Throws<InvalidPdfContentException>(() => BrotliFilter.Decode(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, parameters: null, Limit));
    }

    // The Brotli data of the tests with a dictionary is written by the reference encoder ("brotli -q 11 -D dictionary")
    private static readonly byte[] BrotliDictionary = "q\nBT\n/F1 12 Tf\n72 720 Td\n(Hello) Tj\nET\nQ\n"u8.ToArray();
    private static readonly byte[] BrotliDictionaryContent = "q\nBT\n/F1 12 Tf\n72 700 Td\n(World) Tj\nET\nQ\n"u8.ToArray();
    private static readonly byte[] BrotliDictionaryEncodedContent = Convert.FromHexString("A14001C02F01D30C0031C8300A07870EED23");

    [Theory]
    [InlineData(null)]
    [InlineData("FlateDecode")]
    [InlineData("BrotliDecode")]
    public void BrotliWithADictionary(string? dictionaryFilter)
    {
        var dictionary = new PdfStream();
        switch (dictionaryFilter)
        {
            case null:
                dictionary.SetData(BrotliDictionary);
                break;
            case "FlateDecode":
                dictionary.SetEncodedData(FlateFilter.Encode(BrotliDictionary), PdfNames.FlateDecode);
                break;
            default:
                dictionary.SetEncodedData(EncodeBrotli(BrotliDictionary), PdfNames.BrotliDecode);
                break;
        }

        var stream = new PdfStream();
        stream.SetEncodedData(BrotliDictionaryEncodedContent, PdfNames.BrotliDecode, CreateBrotliParameters(dictionary));

        Assert.Equal(BrotliDictionaryContent, stream.GetDecodedData());
    }

    [Fact]
    public void BrotliWithADictionaryAndAPredictor()
    {
        var parameters = CreateBrotliParameters(BrotliDictionary);
        parameters[PdfNames.Predictor] = PdfInteger.Get(2);
        parameters[PdfNames.Columns] = PdfInteger.Get(BrotliDictionaryContent.Length);
        var stream = new PdfStream();
        stream.SetEncodedData(BrotliDictionaryEncodedContent, PdfNames.BrotliDecode, parameters);

        var sum = 0;
        byte[] expected = [.. BrotliDictionaryContent.Select(value => (byte)(sum += value))];
        Assert.Equal(expected, stream.GetDecodedData());
    }

    [Fact]
    public void BrotliWithALongDictionary()
    {
        // The dictionary is longer than an uncompressed meta-block of the rewritten stream, and than the buffer that skips it
        var dictionary = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 9000).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i * 7919 % 10007} 0 l\n"))));
        byte[] expected = [.. dictionary.AsSpan(100, 3000), .. dictionary.AsSpan(dictionary.Length - 50000, 20000), .. dictionary.AsSpan(40000, 1000)];
        var encoded = Convert.FromHexString("F1F8EDC22F0D021363331FABECB37CE8A69D7E1B0090F34D761180AA13E8CF35");

        Assert.HasCount(80008, dictionary);
        Assert.Equal(expected, BrotliFilter.Decode(encoded, CreateBrotliParameters(dictionary), Limit));

        // The bytes decoded before the damage are kept, without the dictionary
        var truncated = BrotliFilter.Decode(encoded.AsMemory(0, encoded.Length - 3), CreateBrotliParameters(dictionary), Limit);
        Assert.True(truncated.Length > 0 && truncated.Length < expected.Length);
        Assert.True(expected.AsSpan().StartsWith(truncated));
    }

    [Fact]
    public void BrotliWithADictionaryChecksTheLimit()
    {
        var parameters = CreateBrotliParameters(BrotliDictionary);

        // The length of the dictionary is not part of the length of the data
        Assert.Equal(BrotliDictionaryContent, BrotliFilter.Decode(BrotliDictionaryEncodedContent, parameters, BrotliDictionaryContent.Length));
        Assert.Throws<PdfResourceLimitException>(() => BrotliFilter.Decode(BrotliDictionaryEncodedContent, parameters, BrotliDictionaryContent.Length - 1));
    }

    [Fact]
    public void BrotliWithAnEmptyDictionary()
    {
        Assert.Equal(new byte[] { 1, 2, 3 }, BrotliFilter.Decode(EncodeBrotli([1, 2, 3]), CreateBrotliParameters([]), Limit));
    }

    [Fact]
    public void BrotliWithADictionaryAndInvalidData()
    {
        Assert.Throws<InvalidPdfContentException>(() => BrotliFilter.Decode(ReadOnlyMemory<byte>.Empty, CreateBrotliParameters(BrotliDictionary), Limit));
        Assert.Throws<InvalidPdfContentException>(() => BrotliFilter.Decode(BrotliDictionaryEncodedContent.AsMemory(0, 4), CreateBrotliParameters(BrotliDictionary), Limit));
    }

    [Fact]
    public void BrotliWithADictionaryCompressedWithItselfIsInvalid()
    {
        var dictionary = new PdfStream();
        dictionary.SetEncodedData(BrotliDictionaryEncodedContent, PdfNames.BrotliDecode, CreateBrotliParameters(dictionary));

        Assert.Throws<InvalidPdfContentException>(() => dictionary.GetDecodedData());
    }

    [Fact]
    public void BrotliWithAnUnsupportedDictionary()
    {
        // The literal tree of the first literal depends on the bytes before it
        var encoded = Convert.FromHexString(
            "A13806C0FF3CB06332D8AA899183471A60B7084C0CDB465FCE7E60550CCC33D7893AC4C173E0BE51BCBAE8A15C00600030CA31837219CF7F56F5EB6632DD7C9F58D022A75CDEDF0FD37A5E4F464AAE1635CBE907A88A1BA48BCDE90555CEF5DAEC7A84E1" +
            "74F3F67F9C54EDB83D4ED71F697941D18DA7A727927C33ADE7F734FC202F960F118A6767FD367F495E37DB6EB4BEFD01251949374FF717C679BBEE37E0825F34DD767940BA1547F96877F9D048B093BC783EC5F28676790948EB6EDA9F2F6F84768CA81A00");
        Assert.Throws<UnsupportedPdfFeatureException>(() => BrotliFilter.Decode(encoded, CreateBrotliParameters("dictionary Q"u8), Limit));

        // A serialized dictionary (RFC 9841)
        Assert.Throws<UnsupportedPdfFeatureException>(() => BrotliFilter.Decode(BrotliDictionaryEncodedContent, CreateBrotliParameters([0x91, 0x00, 0x00, 0x00]), Limit));
    }

    private static PdfDictionary CreateBrotliParameters(ReadOnlySpan<byte> dictionary)
    {
        var stream = new PdfStream();
        stream.SetData(dictionary);
        return CreateBrotliParameters(stream);
    }

    private static PdfDictionary CreateBrotliParameters(PdfStream dictionary) => new() { [PdfName.Create("D")] = dictionary };

    private static byte[] EncodeBrotli(byte[] data)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(data);
        }

        return output.ToArray();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4294967304)]
    public void PredictorBitsPerComponentMustBeValid(long bitsPerComponent)
    {
        // A value that is 8 modulo 2^32 is not 8
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(2),
            [PdfNames.Columns] = PdfInteger.Get(3),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(bitsPerComponent),
        };

        Assert.Throws<InvalidPdfContentException>(() => Predictor.Decode([10, 5, 5], parameters, Limit));
    }

    [Fact]
    public void TiffPredictor()
    {
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(2),
            [PdfNames.Columns] = PdfInteger.Get(3),
            [PdfNames.Colors] = PdfInteger.Get(1),
        };

        Assert.Equal(new byte[] { 10, 15, 20, 1, 2, 3 }, Predictor.Decode([10, 5, 5, 1, 1, 1], parameters, Limit));
    }

    [Fact]
    public void TiffPredictorOf16Bits()
    {
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(2),
            [PdfNames.Columns] = PdfInteger.Get(2),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(16),
        };

        Assert.Equal(new byte[] { 0x01, 0x00, 0x02, 0x01 }, Predictor.Decode([0x01, 0x00, 0x01, 0x01], parameters, Limit));
    }

    [Fact]
    public void TiffPredictorOf4Bits()
    {
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(2),
            [PdfNames.Columns] = PdfInteger.Get(4),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(4),
        };

        // Samples 1, 1, 1, 1 as differences: 1, 2, 3, 4
        Assert.Equal(new byte[] { 0x12, 0x34 }, Predictor.Decode([0x11, 0x11], parameters, Limit));
    }

    [Fact]
    public void StreamWithSeveralFilters()
    {
        var data = "Several filters"u8.ToArray();
        var stream = new PdfStream(new PdfDictionary
        {
            [PdfNames.Filter] = new PdfArray(PdfNames.ASCIIHexDecode, PdfNames.FlateDecode),
        });
        stream.SetEncodedData(AsciiHexFilter.Encode(FlateFilter.Encode(data)));

        Assert.Equal(data, stream.GetDecodedData());
        Assert.Equal(["ASCIIHexDecode", "FlateDecode"], stream.Filters.Select(f => f.Value));
    }

    [Fact]
    public void AbbreviatedFilterNames()
    {
        var stream = new PdfStream(new PdfDictionary { [PdfNames.Filter] = PdfName.Create("AHx") });
        stream.SetEncodedData("414243>"u8);

        Assert.Equal("ABC"u8.ToArray(), stream.GetDecodedData());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    public void SmallDecodedLengthLimits(long limit)
    {
        // The limit is the exact length of the data: one more byte exceeds it
        var data = Enumerable.Range(0, (int)limit).Select(i => (byte)(i + 1)).ToArray();
        byte[] tooLong = [.. data, 0xFF];

        Assert.Equal(data, FlateFilter.Decode(FlateFilter.Encode(data), limit));
        Assert.Equal(data, AsciiHexFilter.Decode(AsciiHexFilter.Encode(data), limit));
        Assert.Equal(data, RunLengthFilter.Decode(RunLengthFilter.Encode(data), limit));
        Assert.Throws<PdfResourceLimitException>(() => FlateFilter.Decode(FlateFilter.Encode(tooLong), limit));
        Assert.Throws<PdfResourceLimitException>(() => AsciiHexFilter.Decode(AsciiHexFilter.Encode(tooLong), limit));
        Assert.Throws<PdfResourceLimitException>(() => RunLengthFilter.Decode(RunLengthFilter.Encode(tooLong), limit));
    }

    [Fact]
    public void SmallDecodedLengthLimitOfTheReadOptions()
    {
        var pdf = HandWrittenPdf.CreateSimple("A")
            .Add(6, HandWrittenPdf.Stream("414243>", " /Filter /ASCIIHexDecode"))
            .Add(7, HandWrittenPdf.Stream("414243444546474849>", " /Filter /ASCIIHexDecode"))
            .ToArray();
        var document = PdfDocument.Open(pdf, new PdfReadOptions { MaxDecodedStreamLength = 8 });
        Assert.True(document.Objects.TryGetReference(6, out var shortStream));
        Assert.True(document.Objects.TryGetReference(7, out var tooLong));

        Assert.Equal("ABC"u8.ToArray(), Assert.IsType<PdfStream>(document.Objects.Resolve(shortStream)).GetDecodedData());
        Assert.Throws<PdfResourceLimitException>(Assert.IsType<PdfStream>(document.Objects.Resolve(tooLong)).GetDecodedData);
    }

    [Fact]
    public void LargeOutputIsDecodedAcrossChunks()
    {
        // Longer than a chunk of the output, with writes that cross the chunks
        var data = Enumerable.Range(0, 3_000_000).Select(i => (byte)((i * 31) ^ (i >> 9))).ToArray();

        Assert.Equal(data, FlateFilter.Decode(FlateFilter.Encode(data), Limit));
        Assert.Equal(data, LzwFilter.Decode(LzwFilter.Encode(data), earlyChange: 1, Limit));
        Assert.Equal(data, RunLengthFilter.Decode(RunLengthFilter.Encode(data), Limit));
        Assert.Throws<PdfResourceLimitException>(() => FlateFilter.Decode(FlateFilter.Encode(data), data.Length - 1));
        Assert.Equal(data, FlateFilter.Decode(FlateFilter.Encode(data), data.Length));
    }

    [Fact]
    public void FlateDecodesAPartOfAnArray()
    {
        // The data of a stream is a slice of the file: the bytes around it are not read
        var encoded = FlateFilter.Encode("slice"u8);
        byte[] file = [1, 2, 3, .. encoded, 4, 5];

        Assert.Equal("slice"u8.ToArray(), FlateFilter.Decode(file.AsMemory(3, encoded.Length), Limit));
    }

    [Theory]
    [InlineData("9jqo^BlbD-9jz~>", "Man is d")] // 'z' inside a group
    [InlineData("9jqo^BlbD-B~>", "Man is d")] // A final group of one character
    [InlineData("9jqo^BlbD-{Ble~>", "Man is d")] // An invalid character
    [InlineData("9jqo^s8W-\"~>", "Man ")] // A group above 2^32 - 1
    [InlineData("9jqo^Bl{", "Man ")] // Damage in a group: the group is dropped
    public void Ascii85KeepsTheDataBeforeDamage(string encoded, string expected) => Assert.Equal(expected, Encoding.Latin1.GetString(Ascii85Filter.Decode(Encoding.ASCII.GetBytes(encoded), Limit)));

    [Theory]
    [InlineData("4142G43>", "AB")]
    [InlineData("41424G3>", "AB")] // A digit alone before the damage is dropped
    [InlineData("41 42\n43 ÿ 44>", "ABC")]
    public void AsciiHexKeepsTheDataBeforeDamage(string encoded, string expected) => Assert.Equal(expected, Encoding.Latin1.GetString(AsciiHexFilter.Decode(Encoding.Latin1.GetBytes(encoded), Limit)));

    [Fact]
    public void Ascii85OfOneCharacterThrows() => Assert.Throws<InvalidPdfContentException>(() => Ascii85Filter.Decode("9~>"u8, Limit));

    [Fact]
    public void Ascii85EncodedLength()
    {
        // Five characters per group, 'z' for four zeros, the characters of the last bytes plus one, "~>"
        Assert.Equal("z!!~>", Encoding.ASCII.GetString(Ascii85Filter.Encode([0, 0, 0, 0, 0])));
        Assert.Equal("9jqo^~>", Encoding.ASCII.GetString(Ascii85Filter.Encode("Man "u8)));
        Assert.Equal("9jqo~>", Encoding.ASCII.GetString(Ascii85Filter.Encode("Man"u8)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(268_435_449L)] // Rows longer than the largest array with 8 components of 8 bits
    [InlineData(long.MaxValue)]
    public void PredictorColumnsOutOfRangeThrow(long columns)
    {
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Colors] = PdfInteger.Get(8), [PdfNames.Columns] = PdfInteger.Get(columns) };

        var exception = Assert.Throws<InvalidPdfContentException>(() => Predictor.Decode([2, 1, 2, 3], parameters, Limit));
        Assert.Contains("must be from 1 to 268435448 for 8 colors of 8 bits", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PredictorOfLargeRowsDecodesTheAvailableData()
    {
        // The largest row of 32 colors of 16 bits: the empty data and a short row allocate only the data
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(12),
            [PdfNames.Colors] = PdfInteger.Get(32),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(16),
            [PdfNames.Columns] = PdfInteger.Get(33_554_431),
        };
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.Empty(Predictor.Decode([], parameters, Limit));
        Assert.Equal(new byte[] { 1, 2, 3 }, Predictor.Decode([0, 1, 2, 3], parameters, Limit));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1_000_000);
        Assert.Empty(FlateFilter.Decode(FlateFilter.Encode([]), Limit));
    }

    [Theory]
    [InlineData(new byte[] { 0, 10, 20 }, new byte[] { 10, 20 })]
    [InlineData(new byte[] { 1, 10, 5 }, new byte[] { 10, 15 })]
    [InlineData(new byte[] { 2, 1, 1 }, new byte[] { 11, 16 })]
    [InlineData(new byte[] { 3, 2, 2 }, new byte[] { 7, 13 })]
    [InlineData(new byte[] { 4, 1, 1 }, new byte[] { 11, 16 })]
    [InlineData(new byte[] { 4 }, new byte[0])]
    public void PngPredictorTruncatedLastRowKeepsItsData(byte[] lastRow, byte[] expected)
    {
        // A first row 10, 15, 20 (Sub), then a last row cut after two of its three bytes: the decoded data is the bytes it has
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Columns] = PdfInteger.Get(3) };

        var decoded = Predictor.Decode([1, 10, 5, 5, .. lastRow], parameters, Limit);

        Assert.Equal([10, 15, 20, .. expected], decoded);
    }

    [Fact]
    public void PngPredictorOfACrossReferenceStreamWithATruncatedRow()
    {
        // Entries of 4 bytes with the Up filter: the last entry is cut, it is not completed with zeros
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Columns] = PdfInteger.Get(4) };

        Assert.Equal(new byte[] { 1, 0, 0x10, 0, 1, 0, 0x20 }, Predictor.Decode([2, 1, 0, 0x10, 0, 2, 0, 0, 0x10], parameters, Limit));
    }

    [Fact]
    public void PngPredictorsOfSeveralBytesPerPixel()
    {
        // Two pixels of 3 components per row: the left byte is the byte of the same component of the previous pixel
        byte[] filtered =
        [
            1, 10, 20, 30, 1, 1, 1, // Sub: 10 20 30 11 21 31
            4, 1, 1, 1, 1, 1, 1, // Paeth: the left of the first pixel is 0, the upper-left too
            3, 4, 4, 4, 10, 10, 10, // Average
        ];
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(15), [PdfNames.Columns] = PdfInteger.Get(2), [PdfNames.Colors] = PdfInteger.Get(3) };

        // Paeth row: 11 21 31, then left 11 / up 11 / upleft 10 -> estimate 12, nearest is 11 (left): 12 22 32
        // Average row: (0 + 11) / 2 + 4 = 9, 14, 19; then (9 + 12) / 2 + 10 = 20, (14 + 22) / 2 + 10 = 28, (19 + 32) / 2 + 10 = 35
        Assert.Equal(new byte[] { 10, 20, 30, 11, 21, 31, 11, 21, 31, 12, 22, 32, 9, 14, 19, 20, 28, 35 }, Predictor.Decode(filtered, parameters, Limit));
    }

    [Fact]
    public void PngEncoderOfRepeatedRows()
    {
        // A row equal to the one above is all 0 with the filter Up, a row of 0 with the filter None; the last row is cut short
        byte[] data = [7, 1, 9, 7, 1, 9, 0, 0, 0, 0, 0, 0, 0, 0];
        var encoded = Predictor.EncodePng(data, rowLength: 3, bytesPerPixel: 1);

        Assert.Equal([2, 0, 0, 0], encoded[4..8]);
        Assert.Equal([0, 0, 0, 0], encoded[8..12]);
        Assert.Equal([0, 0, 0, 0], encoded[12..16]);
        Assert.Equal([0, 0, 0], encoded[16..]);
        Assert.Equal(data, Predictor.Decode(encoded, new PdfPngPredictor(1, 8, 3).CreateParameters(), Limit));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void PngEncoderIsTheInverseOfTheDecoder(int colors)
    {
        var data = Enumerable.Range(0, 7 * 5 * colors).Select(i => (byte)((i * 37) ^ (i / 5))).ToArray();
        var predictor = new PdfPngPredictor(colors, 8, 7);

        var encoded = Predictor.EncodePng(data, predictor.RowLength, predictor.BytesPerPixel);

        Assert.HasCount(data.Length + 5, encoded);
        Assert.Equal(data, Predictor.Decode(encoded, predictor.CreateParameters(), Limit));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 1)]
    [InlineData(37, 3)]
    [InlineData(100, 1)]
    [InlineData(100, 3)]
    [InlineData(250, 4)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void PngEncoderPicksEachFilterAndIsTheInverseOfTheDecoder(int columns, int bytesPerPixel)
    {
        // Rows of random bytes, and rows that one of the filters predicts exactly, longer and shorter than the vectors
        var rowLength = columns * bytesPerPixel;
        var random = new Random(columns + bytesPerPixel);
        var data = new byte[rowLength * 40];
        for (var row = 0; row < 40; row++)
        {
            for (var i = 0; i < rowLength; i++)
            {
                var index = (row * rowLength) + i;
                var left = i >= bytesPerPixel ? data[index - bytesPerPixel] : 0;
                var up = row > 0 ? data[index - rowLength] : 0;
                var upLeft = row > 0 && i >= bytesPerPixel ? data[index - rowLength - bytesPerPixel] : 0;
                data[index] = (row % 5) switch
                {
                    1 => (byte)(i < bytesPerPixel ? random.Next(256) : left + 3),
                    2 => (byte)up,
                    3 => (byte)(i < bytesPerPixel ? random.Next(256) : (left + up) >> 1),
                    4 => (byte)(i < bytesPerPixel ? random.Next(256) : Paeth(left, up, upLeft)),
                    _ => (byte)random.Next(256),
                };
            }
        }

        var encoded = Predictor.EncodePng(data, rowLength, bytesPerPixel);
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(15), [PdfNames.Colors] = PdfInteger.Get(bytesPerPixel), [PdfNames.Columns] = PdfInteger.Get(columns) };

        Assert.Equal(data, Predictor.Decode(encoded, parameters, Limit));

        // The rows written to a stream are the same, the last one cut short too
        using var stream = new MemoryStream();
        Predictor.EncodePng(data, rowLength, bytesPerPixel, stream);
        Assert.Equal(encoded, stream.ToArray());
        using var truncated = new MemoryStream();
        Predictor.EncodePng(data.AsSpan(0, data.Length - 1), rowLength, bytesPerPixel, truncated);
        Assert.Equal(Predictor.EncodePng(data.AsSpan(0, data.Length - 1), rowLength, bytesPerPixel), truncated.ToArray());
        if (columns > 1)
        {
            var filters = Enumerable.Range(0, 40).Select(row => encoded[row * (rowLength + 1)]).ToHashSet();
            Assert.Superset(new HashSet<byte> { 1, 2, 3, 4 }, filters);
        }

        static int Paeth(int left, int up, int upLeft)
        {
            var estimate = left + up - upLeft;
            var distanceLeft = Math.Abs(estimate - left);
            var distanceUp = Math.Abs(estimate - up);
            var distanceUpLeft = Math.Abs(estimate - upLeft);
            if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
                return left;

            return distanceUp <= distanceUpLeft ? up : upLeft;
        }
    }

    // PdfVectorizedFallbackTests runs this class again with instruction sets turned off: each setting must turn off what it
    // is meant to, otherwise that run silently tests the default paths a second time
    [Fact]
    public void InstructionSetsTurnedOffByTheEnvironmentAreOff()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic") is "0")
        {
            Assert.False(System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated);
            Assert.False(System.Numerics.Vector.IsHardwareAccelerated);
        }

        if (Environment.GetEnvironmentVariable("DOTNET_EnableAVX2") is "0")
        {
            Assert.False(System.Runtime.Intrinsics.X86.Avx2.IsSupported);
            Assert.False(System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated);
        }

        if (Environment.GetEnvironmentVariable("DOTNET_EnableAVX512") is "0")
        {
            Assert.False(System.Runtime.Intrinsics.Vector512.IsHardwareAccelerated);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(16)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void PngUnfilterMatchesTheScalarReference(int bytesPerPixel)
    {
        // The rows of a truncated last row are shorter than a row: every length around the vectors and the pixels
        var random = new Random(bytesPerPixel);
        int[] lengths = [0, 1, bytesPerPixel - 1, bytesPerPixel, bytesPerPixel + 1, 15, 16, 17, 31, 32, 33, 47, 48, 49, 63, 64, 65, 100, 239, 240, 241, 255, 256, 257, 271, 480, 481, 495, 496, 1000, 4099];
        byte[] filters = [0, 1, 2, 3, 4, 5, 255];
        foreach (var length in lengths.Distinct())
        {
            for (var round = 0; round < 5; round++)
            {
                var source = new byte[length];
                var previous = new byte[length];
                random.NextBytes(source);
                random.NextBytes(previous);
                if (round == 1)
                {
                    // A smooth gradient: small differences, many ties of the Paeth predictor
                    for (var i = 0; i < length; i++)
                    {
                        source[i] = (byte)(i % 3);
                        previous[i] = (byte)((i / 7) + (i % 3));
                    }
                }
                else if (round == 2)
                {
                    Array.Fill(source, (byte)255);
                    Array.Fill(previous, (byte)255);
                }
                else if (round == 3)
                {
                    Array.Clear(previous);
                }

                foreach (var filter in filters)
                {
                    // The first row has no row above (an empty span)
                    foreach (var above in (byte[][])[previous, []])
                    {
                        var expected = new byte[length];
                        var actual = new byte[length];
                        Predictor.UnfilterScalar(filter, source, expected, above, bytesPerPixel);
                        Predictor.Unfilter(filter, source, actual, above, bytesPerPixel);
                        Assert.True(expected.AsSpan().SequenceEqual(actual), $"Filter {filter}, {bytesPerPixel} bytes per pixel, {length} bytes, round {round}, first row: {above.Length == 0}");
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(9)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void PngPredictorDecodesLikeTheScalarReference(int colors)
    {
        // Rows of every filter type, an odd number of columns, and a truncated last row of each length
        const int Columns = 41;
        var rowLength = Columns * colors;
        var random = new Random(colors);
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(15),
            [PdfNames.Colors] = PdfInteger.Get(colors),
            [PdfNames.Columns] = PdfInteger.Get(Columns),
        };
        var filtered = new byte[(rowLength + 1) * 7];
        random.NextBytes(filtered);
        for (var row = 0; row < 7; row++)
        {
            filtered[row * (rowLength + 1)] = (byte)((row + 1) % 5);
        }

        for (var length = filtered.Length - rowLength - 1; length <= filtered.Length; length++)
        {
            var data = filtered.AsSpan(0, length);
            var expected = new byte[((length / (rowLength + 1)) * rowLength) + Math.Max(0, (length % (rowLength + 1)) - 1)];
            for (var offset = 0; offset + 1 < length; offset += rowLength + 1)
            {
                var row = offset / (rowLength + 1);
                var available = Math.Min(rowLength, length - offset - 1);
                var previous = row > 0 ? expected.AsSpan((row - 1) * rowLength, available) : [];
                Predictor.UnfilterScalar(data[offset], data.Slice(offset + 1, available), expected.AsSpan(row * rowLength, available), previous, colors);
            }

            Assert.Equal(expected, Predictor.Decode(data.ToArray(), parameters, Limit));
        }
    }

    [Fact]
    public void TiffPredictorTruncatedLastRowDecodesItsCompleteSamples()
    {
        var parameters = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(2), [PdfNames.Columns] = PdfInteger.Get(3) };
        var packed = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(2), [PdfNames.Columns] = PdfInteger.Get(3), [PdfNames.BitsPerComponent] = PdfInteger.Get(4) };
        var wide = new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(2), [PdfNames.Columns] = PdfInteger.Get(3), [PdfNames.BitsPerComponent] = PdfInteger.Get(16) };

        Assert.Equal(new byte[] { 10, 15, 20, 1, 2 }, Predictor.Decode([10, 5, 5, 1, 1], parameters, Limit));

        // A row of 3 samples of 4 bits and its padding, then the first 2 samples of the next row
        Assert.Equal(new byte[] { 0x12, 0x30, 0x12 }, Predictor.Decode([0x11, 0x10, 0x11], packed, Limit));

        // A row of 3 samples of 16 bits, then one sample and a half: the incomplete sample is left as it is
        Assert.Equal(new byte[] { 0, 1, 0, 2, 0, 3, 0, 5, 0, 7, 9 }, Predictor.Decode([0, 1, 0, 1, 0, 1, 0, 5, 0, 2, 9], wide, Limit));
    }

    [Fact]
    public void FilterArrayWithAnEntryThatIsNotANameThrows()
    {
        // The parameters are paired with the filters by position: skipping the entry would give the predictor of the
        // second filter to the third
        var stream = new PdfStream(new PdfDictionary
        {
            [PdfNames.Filter] = new PdfArray(PdfNames.ASCIIHexDecode, PdfInteger.Get(1), PdfNames.FlateDecode),
            [PdfNames.DecodeParms] = new PdfArray(PdfNull.Instance, PdfNull.Instance, new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Columns] = PdfInteger.Get(1) }),
        });
        stream.SetEncodedData(AsciiHexFilter.Encode(FlateFilter.Encode([2, 1, 2, 1])));

        Assert.Throws<InvalidPdfContentException>(stream.GetDecodedData);
        Assert.Equal(["ASCIIHexDecode", "FlateDecode"], stream.Filters.Select(f => f.Value));
    }

    [Fact]
    public void FilterParametersArePairedByPosition()
    {
        var stream = new PdfStream(new PdfDictionary
        {
            [PdfNames.Filter] = new PdfArray(PdfNames.ASCIIHexDecode, PdfNames.FlateDecode),
            [PdfNames.DecodeParms] = new PdfArray(PdfNull.Instance, new PdfDictionary { [PdfNames.Predictor] = PdfInteger.Get(12), [PdfNames.Columns] = PdfInteger.Get(1) }),
        });
        stream.SetEncodedData(AsciiHexFilter.Encode(FlateFilter.Encode([2, 1, 2, 1])));

        Assert.Equal(new byte[] { 1, 2 }, stream.GetDecodedData());
    }

    [Theory]
    [InlineData(4, -1, false, false)]
    [InlineData(4, -1, true, false)]
    [InlineData(3, 0, false, true)]
    [InlineData(2, 0, false, false)]
    public void CcittFax(int tiffCompression, int k, bool blackIs1, bool declareRows)
    {
        const int Width = 77;
        const int Height = 41;
        var bitmap = CreateBitmap(Width, Height);
        var encoded = EncodeCcitt(bitmap, Width, Height, tiffCompression);
        var parameters = new PdfDictionary
        {
            [PdfNames.K] = PdfInteger.Get(k),
            [PdfNames.Columns] = PdfInteger.Get(Width),
            [PdfNames.BlackIs1] = PdfBoolean.Get(blackIs1),

            // Modified Huffman starts each row on a byte
            [PdfName.Create("EncodedByteAlign")] = PdfBoolean.Get(tiffCompression == 2),
        };
        if (declareRows || tiffCompression == 2)
        {
            parameters[PdfName.Create("Rows")] = PdfInteger.Get(Height);
        }

        var decoded = CcittFaxFilter.Decode(encoded, parameters, Limit);

        Assert.Equal(blackIs1 ? bitmap : [.. bitmap.Select(value => (byte)~value)], decoded);
    }

    [Fact]
    public void CcittFaxDamagedDataKeepsTheRowsBeforeIt()
    {
        const int Width = 64;
        const int Height = 20;
        var bitmap = CreateBitmap(Width, Height);
        var encoded = EncodeCcitt(bitmap, Width, Height, 4);
        var parameters = new PdfDictionary
        {
            [PdfNames.K] = PdfInteger.Get(-1),
            [PdfNames.Columns] = PdfInteger.Get(Width),
            [PdfName.Create("Rows")] = PdfInteger.Get(Height),
            [PdfNames.BlackIs1] = PdfBoolean.True,
        };

        var decoded = CcittFaxFilter.Decode(encoded.AsSpan(0, encoded.Length / 2), parameters, Limit);

        // The rows decoded before the end of the data are those of the bitmap, the others are white
        Assert.HasCount(Width / 8 * Height, decoded);
        var decodedRows = Enumerable.Range(0, Height).TakeWhile(row => decoded.AsSpan(row * 8, 8).SequenceEqual(bitmap.AsSpan(row * 8, 8))).Count();
        Assert.True(decodedRows > 0);
        Assert.True(decoded.AsSpan(decodedRows * 8 + 8).IndexOfAnyExcept((byte)0) < 0);
        Assert.Throws<PdfResourceLimitException>(() => CcittFaxFilter.Decode(encoded, new PdfDictionary { [PdfNames.Columns] = PdfInteger.Get(1000), [PdfName.Create("Rows")] = PdfInteger.Get(1_000_000) }, Limit));
    }

    /// <summary>A bitmap of rows of bits, 1 for black: diagonal stripes and a block, so that the runs are of all lengths.</summary>
    private static byte[] CreateBitmap(int width, int height)
    {
        var rowLength = (width + 7) / 8;
        var bitmap = new byte[rowLength * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if ((x + y) % 11 < 4 || (x > 30 && x < 60 && y > 10 && y < 30))
                {
                    bitmap[(y * rowLength) + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        return bitmap;
    }

    private static byte[] EncodeCcitt(byte[] bitmap, int width, int height, int tiffCompression)
    {
        var scope = Imaging.Internals.AllocationScope.Create(configuration: null, "test");
        using var output = new Imaging.Internals.ImageOutputBuffer(scope);
        var length = (int)Imaging.Internals.TiffCcittEncoder.GetChangeListLength(width);
        Imaging.Internals.TiffCcittEncoder.Encode(bitmap, width, height, tiffCompression, new int[length], new int[length], output);
        return output.WrittenMemory.ToArray();
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(0, true, false)]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(2, false, false)]
    [InlineData(3, true, false)]
    public void Jbig2ArithmeticGenericRegion(int template, bool typicalPrediction, bool customAdaptivePixels)
    {
        const int Width = 70;
        const int Height = 33;
        var bitmap = CreateBitmap(Width, Height);

        // Repeated rows exercise typical prediction
        Array.Copy(bitmap, 9 * 9, bitmap, 10 * 9, 9);
        (int X, int Y)[] adaptivePixels = template == 0
            ? (customAdaptivePixels ? [(4, -2), (-5, -1), (1, -2), (-4, -2)] : [(3, -1), (-3, -1), (2, -2), (-2, -2)])
            : [(customAdaptivePixels ? -4 : template == 1 ? 3 : 2, -1)];
        var coded = EncodeGenericRegion(bitmap, Width, Height, template, typicalPrediction, adaptivePixels);
        var region = new List<byte>();
        region.AddRange(RegionInfo(Width, Height, 0, 0, 0));
        region.Add((byte)((template << 1) | (typicalPrediction ? 8 : 0)));
        foreach (var (x, y) in adaptivePixels)
        {
            region.Add((byte)(sbyte)x);
            region.Add((byte)(sbyte)y);
        }

        region.AddRange(coded);
        var stream = new List<byte>();
        stream.AddRange(Segment(0, 48, [], PageInformation(Width, Height, flags: 0)));
        stream.AddRange(Segment(1, 38, [], [.. region]));
        stream.AddRange(Segment(2, 49, [], []));

        var decoded = Jbig2Filter.Decode((byte[])[.. stream], parameters: null, Limit);

        Assert.Equal(bitmap.Select(value => (byte)~value), decoded);
    }

    [Fact]
    public void Jbig2MmrRegionsAreCombinedWithThePage()
    {
        const int Width = 40;
        const int Height = 16;
        var bitmap = CreateBitmap(Width, Height);
        var mmr = EncodeCcitt(bitmap, Width, Height, 4);
        static byte[] Region(int x, int y, int combinationOperator, byte[] data) => [.. RegionInfo(40, 16, x, y, combinationOperator), 1, .. data];

        // The page overrides the combination operator: the second region is XORed at an offset, then the page grows to the end of the stripe
        var stream = new List<byte>();
        stream.AddRange(Segment(0, 48, [], PageInformation(Width, uint.MaxValue, flags: 0x40)));
        stream.AddRange(Segment(1, 38, [], Region(0, 0, 0, mmr)));
        stream.AddRange(Segment(2, 38, [], Region(8, 2, 2, mmr)));
        stream.AddRange(Segment(3, 50, [], [0, 0, 0, 19]));
        stream.AddRange(Segment(4, 49, [], []));

        var decoded = Jbig2Filter.Decode((byte[])[.. stream], parameters: null, Limit);

        Assert.HasCount(5 * 20, decoded);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var first = y < Height && GetBit(bitmap, 5, x, y);
                var second = y >= 2 && y - 2 < Height && x >= 8 && GetBit(bitmap, 5, x - 8, y - 2);
                Assert.Equal(first ^ second, !GetBit(decoded, 5, x, y));
            }
        }
    }

    [Fact]
    public void Jbig2GlobalSegmentsAreInTheParameters()
    {
        var bitmap = CreateBitmap(16, 8);
        var mmr = EncodeCcitt(bitmap, 16, 8, 4);
        var globals = new PdfStream();
        globals.SetData([.. Segment(0, 48, [], PageInformation(16, 8, flags: 0))]);
        var parameters = new PdfDictionary { [PdfName.Create("JBIG2Globals")] = globals };

        var decoded = Jbig2Filter.Decode((byte[])[.. Segment(1, 38, [], [.. RegionInfo(16, 8, 0, 0, 0), 1, .. mmr])], parameters, Limit);

        Assert.Equal(bitmap.Select(value => (byte)~value), decoded);
        Assert.Throws<InvalidPdfContentException>(() => Jbig2Filter.Decode((byte[])[.. Segment(1, 38, [], [.. RegionInfo(16, 8, 0, 0, 0), 1, .. mmr])], parameters: null, Limit));
        Assert.Throws<PdfResourceLimitException>(() => Jbig2Filter.Decode((byte[])[.. Segment(0, 48, [], PageInformation(1_000_000, 1_000_000, flags: 0))], parameters: null, Limit));
    }

    [Fact]
    public void Jbig2HostileHeadersAreRejected()
    {
        // Global segments that are themselves a JBIG2 image with these globals: decoding them would never end
        var globals = new PdfStream(new PdfDictionary { [PdfNames.Filter] = PdfNames.JBIG2Decode });
        globals.Dictionary[PdfNames.DecodeParms] = new PdfDictionary { [PdfName.Create("JBIG2Globals")] = globals };
        globals.SetEncodedData([.. Segment(0, 48, [], PageInformation(8, 8, flags: 0))]);

        // The long form of the referred-to segments: 2^29 - 1 segments in a header of a few bytes
        byte[] referredCount = [0, 0, 0, 1, 38, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0];

        Assert.Throws<InvalidPdfContentException>(() => Jbig2Filter.Decode((byte[])[], new PdfDictionary { [PdfName.Create("JBIG2Globals")] = globals }, Limit));
        Assert.Throws<InvalidPdfContentException>(() => Jbig2Filter.Decode(referredCount, parameters: null, Limit));
    }

    [Theory]
    [InlineData("00101", 1, 5)]
    [InlineData("1000000100", 1, 20)]
    [InlineData("110" + "0000000000000001", 1, 273)]
    [InlineData("111" + "00000000000000000000000000000010", 1, 65810)]
    [InlineData("0", 2, 0)]
    [InlineData("111111", 2, null)]
    [InlineData("11111110" + "11111111", 3, -1)]
    [InlineData("11111111" + "00000000000000000000000000000011", 3, -260)]
    [InlineData("101", 14, -1)]
    [InlineData("0", 14, 0)]
    public void Jbig2StandardHuffmanTables(string bits, int table, int? expected)
    {
        var data = new byte[(bits.Length + 7) / 8];
        for (var i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        var value = Filters.Jbig2.Jbig2HuffmanTable.StandardTables[table].Decode(new Filters.Jbig2.Jbig2BitReader(data, 0, data.Length));

        Assert.Equal(expected, value);
    }

    private static bool GetBit(byte[] data, int stride, int x, int y) => (data[(y * stride) + (x / 8)] & (0x80 >> (x % 8))) != 0;

    private static byte[] Segment(uint number, int type, uint[] referred, byte[] data)
    {
        var header = new List<byte> { (byte)(number >> 24), (byte)(number >> 16), (byte)(number >> 8), (byte)number, (byte)type, (byte)(referred.Length << 5) };
        foreach (var segment in referred)
        {
            header.Add((byte)segment);
        }

        header.Add(1);
        header.AddRange(BigEndian((uint)data.Length));
        return [.. header, .. data];
    }

    private static byte[] PageInformation(int width, uint height, int flags) => [.. BigEndian((uint)width), .. BigEndian(height), 0, 0, 0, 0, 0, 0, 0, 0, (byte)flags, 0, 0];

    private static byte[] RegionInfo(int width, int height, int x, int y, int combinationOperator) => [.. BigEndian((uint)width), .. BigEndian((uint)height), .. BigEndian((uint)x), .. BigEndian((uint)y), (byte)combinationOperator];

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>Codes a bitmap as a generic region with the MQ encoder of Meziantou.Framework.Imaging and the contexts of T.88, 6.2.5.3.</summary>
    private static byte[] EncodeGenericRegion(byte[] bitmap, int width, int height, int template, bool typicalPrediction, (int X, int Y)[] at)
    {
        var scope = Imaging.Internals.AllocationScope.Create(configuration: null, "test");
        using var output = new Imaging.Internals.PooledPayloadWriter(scope);
        var encoder = default(Imaging.Internals.Jpeg2000MqEncoder);
        encoder.Initialize(output);
        EncodeGenericPixels(ref encoder, new byte[1 << 16], bitmap, width, height, template, typicalPrediction, at);
        encoder.Flush();
        return output.WrittenMemory.ToArray();
    }

    private static void EncodeGenericPixels(ref Imaging.Internals.Jpeg2000MqEncoder encoder, byte[] contexts, byte[] bitmap, int width, int height, int template, bool typicalPrediction, (int X, int Y)[] at)
    {
        var stride = (width + 7) / 8;
        int Pixel(int x, int y) => x < 0 || x >= width || y < 0 ? 0 : (bitmap[(y * stride) + (x / 8)] >> (7 - (x % 8))) & 1;
        int Context(int x, int y)
        {
            var bits = template switch
            {
                0 => new[] { Pixel(x - 1, y), Pixel(x - 2, y), Pixel(x - 3, y), Pixel(x - 4, y), Pixel(x + at[0].X, y + at[0].Y), Pixel(x + 2, y - 1), Pixel(x + 1, y - 1), Pixel(x, y - 1), Pixel(x - 1, y - 1), Pixel(x - 2, y - 1), Pixel(x + at[1].X, y + at[1].Y), Pixel(x + at[2].X, y + at[2].Y), Pixel(x + 1, y - 2), Pixel(x, y - 2), Pixel(x - 1, y - 2), Pixel(x + at[3].X, y + at[3].Y) },
                1 => [Pixel(x - 1, y), Pixel(x - 2, y), Pixel(x - 3, y), Pixel(x + at[0].X, y + at[0].Y), Pixel(x + 2, y - 1), Pixel(x + 1, y - 1), Pixel(x, y - 1), Pixel(x - 1, y - 1), Pixel(x - 2, y - 1), Pixel(x + 2, y - 2), Pixel(x + 1, y - 2), Pixel(x, y - 2), Pixel(x - 1, y - 2)],
                2 => [Pixel(x - 1, y), Pixel(x - 2, y), Pixel(x + at[0].X, y + at[0].Y), Pixel(x + 1, y - 1), Pixel(x, y - 1), Pixel(x - 1, y - 1), Pixel(x - 2, y - 1), Pixel(x + 1, y - 2), Pixel(x, y - 2), Pixel(x - 1, y - 2)],
                _ => [Pixel(x - 1, y), Pixel(x - 2, y), Pixel(x - 3, y), Pixel(x - 4, y), Pixel(x + at[0].X, y + at[0].Y), Pixel(x + 1, y - 1), Pixel(x, y - 1), Pixel(x - 1, y - 1), Pixel(x - 2, y - 1), Pixel(x - 3, y - 1)],
            };
            var context = 0;
            for (var i = 0; i < bits.Length; i++)
            {
                context |= bits[i] << i;
            }

            return context;
        }

        int[] typicalContexts = [0x9B25, 0x0795, 0x00E5, 0x0195];
        var typical = 0;
        for (var y = 0; y < height; y++)
        {
            if (typicalPrediction)
            {
                var same = y > 0 ? bitmap.AsSpan(y * stride, stride).SequenceEqual(bitmap.AsSpan((y - 1) * stride, stride)) : bitmap.AsSpan(0, stride).IndexOfAnyExcept((byte)0) < 0;
                var value = same ? 1 : 0;
                encoder.Encode(value ^ typical, ref contexts[typicalContexts[template]]);
                typical = value;
                if (same)
                    continue;
            }

            for (var x = 0; x < width; x++)
            {
                encoder.Encode(Pixel(x, y), ref contexts[Context(x, y)]);
            }
        }
    }

    [Fact]
    public void CcittFaxRowCountIsCheckedWithoutOverflow()
    {
        // 2^61 rows of 8 bytes: the product wraps to 0 in 64 bits
        Assert.Throws<PdfResourceLimitException>(() => CcittFaxFilter.Decode([0], CcittParameters(k: -1, columns: 64, rows: 1L << 61), Limit));
        Assert.Throws<PdfResourceLimitException>(() => CcittFaxFilter.Decode([0], CcittParameters(k: -1, columns: 64, rows: long.MaxValue), Limit));

        // The rows of the limit exactly, then one more
        Assert.HasCount(1 << 16, CcittFaxFilter.Decode([0], CcittParameters(k: -1, columns: 64, rows: 8192), 1 << 16));
        Assert.Throws<PdfResourceLimitException>(() => CcittFaxFilter.Decode([0], CcittParameters(k: -1, columns: 64, rows: 8193), 1 << 16));
    }

    [Fact]
    public void CcittFaxTruncatedDataIsPaddedWithoutCopies()
    {
        // One byte of data and 10000 declared rows of 2000 bytes: the white rows are the output, allocated once
        var before = GC.GetAllocatedBytesForCurrentThread();
        var decoded = CcittFaxFilter.Decode([0], CcittParameters(k: -1, columns: 16000, rows: 10000), 1 << 26);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.HasCount(20_000_000, decoded);
        Assert.False(decoded.AsSpan().ContainsAnyExcept((byte)0xFF));
        Assert.True(allocated < decoded.Length + 1_000_000, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CcittFaxWideRowsAreNotAllocatedPerRow(bool blackIs1)
    {
        // Rows of 2000 bytes, inverted (BlackIs1 false) into the output itself
        const int Width = 16000;
        const int Height = 64;
        var bitmap = CreateBitmap(Width, Height);
        var encoded = EncodeCcitt(bitmap, Width, Height, 4);
        var parameters = CcittParameters(k: -1, columns: Width, rows: Height);
        parameters[PdfNames.BlackIs1] = PdfBoolean.Get(blackIs1);

        // The first decoding allocates what the runtime initializes once
        _ = CcittFaxFilter.Decode(encoded, parameters, Limit);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var decoded = CcittFaxFilter.Decode(encoded, parameters, Limit);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(blackIs1 ? bitmap : [.. bitmap.Select(value => (byte)~value)], decoded);

        // The output, the two change lists, and no row: an array per row would be 64 x 2000 bytes more
        Assert.True(allocated < decoded.Length + (2 * 4 * (Width + 8)) + 16384, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData(false, 0, new byte[] { 0x0F, 0x00, 0x00, 0x00 })]
    [InlineData(true, 0, new byte[] { 0x0F, 0x00, 0x00, 0x00 })]
    [InlineData(true, 1, new byte[] { 0x0F, 0x0F, 0x00, 0xFF })]
    public void CcittFaxDamagedRowsBeforeError(bool endOfLine, int damagedRowsBeforeError, byte[] expected)
    {
        // Group 3, one-dimensional coding of rows of 8 pixels, each after an end-of-line code (T.4, tables 2 and 3):
        // 4 white 4 black, then a damaged row whose black run passes the end of the row, then 8 white, then 8 black
        var encoded = BitString(Eol, "1011" + "011", Eol, "1011" + "000101", Eol, "10011", Eol, "00110101" + "000101", Eol, Eol, Eol, Eol, Eol, Eol);
        var parameters = CcittParameters(k: 0, columns: 8, rows: 4);
        parameters[PdfNames.BlackIs1] = PdfBoolean.True;
        parameters[PdfName.Create("EndOfLine")] = PdfBoolean.Get(endOfLine);
        parameters[PdfName.Create("DamagedRowsBeforeError")] = PdfInteger.Get(damagedRowsBeforeError);

        Assert.Equal(expected, CcittFaxFilter.Decode(encoded, parameters, Limit));
    }

    [Fact]
    public void CcittFaxConsecutiveDamagedRowsAreWhite()
    {
        // The second of two damaged rows has no undamaged row above it: it is white (Table 11)
        var encoded = BitString(Eol, "1011" + "011", Eol, "1011" + "000101", Eol, "1011" + "000101", Eol, "00110101" + "000101", Eol, Eol);
        var parameters = CcittParameters(k: 0, columns: 8, rows: 4);
        parameters[PdfNames.BlackIs1] = PdfBoolean.True;
        parameters[PdfName.Create("EndOfLine")] = PdfBoolean.True;
        parameters[PdfName.Create("DamagedRowsBeforeError")] = PdfInteger.Get(2);

        Assert.Equal([0x0F, 0x0F, 0x00, 0xFF], CcittFaxFilter.Decode(encoded, parameters, Limit));

        // Without /BlackIs1 the bits are inverted, the repeated row too
        parameters.Remove(PdfNames.BlackIs1);
        Assert.Equal([0xF0, 0xF0, 0xFF, 0x00], CcittFaxFilter.Decode(encoded, parameters, Limit));
    }

    [Theory]
    [InlineData(false, 0, new byte[] { 0x0F, 0x00, 0xFF })]
    [InlineData(true, 0, new byte[] { 0x0F, 0x00, 0x00 })]
    [InlineData(true, 1, new byte[] { 0x0F, 0x0F, 0xFF })]
    public void CcittFaxEndOfLine(bool endOfLine, int damagedRowsBeforeError, byte[] expected)
    {
        // The second row has no end-of-line code: it is a row with /EndOfLine false, a damaged row with /EndOfLine true
        var encoded = BitString(Eol, "1011" + "011", "10011", Eol, "00110101" + "000101", Eol, Eol);
        var parameters = CcittParameters(k: 0, columns: 8, rows: 3);
        parameters[PdfNames.BlackIs1] = PdfBoolean.True;
        parameters[PdfName.Create("EndOfLine")] = PdfBoolean.Get(endOfLine);
        parameters[PdfName.Create("DamagedRowsBeforeError")] = PdfInteger.Get(damagedRowsBeforeError);

        Assert.Equal(expected, CcittFaxFilter.Decode(encoded, parameters, Limit));
    }

    [Fact]
    public void CcittFaxWithoutEndOfLine()
    {
        // Group 3 without any end-of-line code, and mixed one- and two-dimensional coding (K 2): tag bit 1, then one dimension
        var parameters = CcittParameters(k: 0, columns: 8, rows: 3);
        parameters[PdfNames.BlackIs1] = PdfBoolean.True;
        Assert.Equal([0x0F, 0x00, 0xFF], CcittFaxFilter.Decode(BitString("1011" + "011", "10011", "00110101" + "000101"), parameters, Limit));

        // The second row repeats the first one in two dimensions: tag bit 0 and two vertical codes V0 (T.4, table 4)
        parameters[PdfNames.K] = PdfInteger.Get(2);
        parameters[PdfName.Create("EndOfLine")] = PdfBoolean.True;
        Assert.Equal([0x0F, 0x0F, 0xFF], CcittFaxFilter.Decode(BitString(Eol, "1" + "1011" + "011", Eol, "0" + "1" + "1", Eol, "1" + "00110101" + "000101", Eol, Eol), parameters, Limit));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 3)]
    [InlineData(77, 41)]
    [InlineData(3000, 17)]
    public void CcittGroup4EncoderRoundTrip(int width, int height)
    {
        var bitmap = CreateBitmap(width, height);
        var encoded = CcittFaxFilter.EncodeGroup4(bitmap, width, height);
        var parameters = CcittParameters(k: -1, columns: width, rows: height);
        parameters[PdfNames.BlackIs1] = PdfBoolean.True;

        Assert.Equal(bitmap, CcittFaxFilter.Decode(encoded, parameters, Limit));

        // Without /Rows, the end-of-facsimile-block code ends the data
        parameters.Remove(PdfName.Create("Rows"));
        Assert.Equal(bitmap, CcittFaxFilter.Decode(encoded, parameters, Limit));

        // The Group 4 encoder of the TIFF codec of Imaging codes the same changes with the same codes
        Assert.Equal(EncodeCcitt(bitmap, width, height, 4), encoded);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 3)]
    [InlineData(77, 41)]
    [InlineData(1000, 64)]
    public void Jbig2EncoderRoundTrip(int width, int height)
    {
        var bitmap = CreateBitmap(width, height);

        // Repeated rows and white rows exercise typical prediction
        var stride = (width + 7) / 8;
        if (height > 3)
        {
            bitmap.AsSpan(stride, stride).CopyTo(bitmap.AsSpan(2 * stride, stride));
            bitmap.AsSpan(0, stride).Clear();
        }

        var encoded = Filters.Jbig2.Jbig2Encoder.Encode(bitmap, width, height);
        var decoded = Jbig2Filter.Decode(encoded, parameters: null, Limit);

        Assert.HasCount(bitmap.Length, decoded);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                Assert.Equal(GetBit(bitmap, stride, x, y), !GetBit(decoded, stride, x, y));
            }
        }
    }

    [Fact]
    public void Jbig2EncoderIgnoresThePaddingBits()
    {
        // The bits after the last pixel of a row are not pixels: a row of 4 pixels with garbage after them repeats the row above
        var withPadding = Filters.Jbig2.Jbig2Encoder.Encode([0xA5, 0xAF, 0xA3], 4, 3);
        var withoutPadding = Filters.Jbig2.Jbig2Encoder.Encode([0xA0, 0xA0, 0xA0], 4, 3);

        Assert.Equal(withoutPadding, withPadding);
        Assert.Equal([0x5F, 0x5F, 0x5F], Jbig2Filter.Decode(withPadding, parameters: null, Limit));
    }

    [Fact]
    public void Jbig2BitmapSizesAreCheckedWithoutOverflow()
    {
        // A budget that allows any size: each bitmap is charged to its own
        static Filters.Jbig2.Jbig2Budget Unlimited() => new(long.MaxValue / 64);

        // (int.MaxValue + 7) / 8 overflows in 32 bits; the size of 16 rows of it is more than an array holds
        Assert.Throws<PdfResourceLimitException>(() => new Filters.Jbig2.Jbig2Bitmap(int.MaxValue, 16, Unlimited()));
        Assert.Throws<PdfResourceLimitException>(() => new Filters.Jbig2.Jbig2Bitmap(int.MaxValue, int.MaxValue, Unlimited()));

        // A bitmap of no row has a size of 0 bytes, whatever its width
        var empty = new Filters.Jbig2.Jbig2Bitmap(int.MaxValue, 0, Unlimited());
        Assert.Equal(268_435_456, empty.Stride);
        Assert.Empty(empty.Data);
        Assert.Throws<PdfResourceLimitException>(() => empty.GrowHeight(16, 0, Unlimited()));

        // The memory limit is checked before the allocation
        Assert.Throws<PdfResourceLimitException>(() => new Filters.Jbig2.Jbig2Bitmap(int.MaxValue, 1, new Filters.Jbig2.Jbig2Budget(1 << 20)));
        Assert.Throws<PdfResourceLimitException>(() => Jbig2Filter.Decode((byte[])[.. Segment(0, 48, [], PageInformation(int.MaxValue, int.MaxValue, flags: 0))], parameters: null, Limit));
        Assert.Empty(Jbig2Filter.Decode((byte[])[.. Segment(0, 48, [], PageInformation(int.MaxValue, 0, flags: 0))], parameters: null, Limit));
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    [Fact]
    public void Jbig2BitmapCombineAndExtractMatchThePixels()
    {
        var random = new Random(42);
        var budget = new Filters.Jbig2.Jbig2Budget(long.MaxValue / 64);
        for (var i = 0; i < 400; i++)
        {
            // The padding bits of the source are random: they are not pixels
            var target = new Filters.Jbig2.Jbig2Bitmap(random.Next(1, 70), random.Next(1, 20), budget);
            var source = new Filters.Jbig2.Jbig2Bitmap(random.Next(0, 50), random.Next(0, 20), budget);
            random.NextBytes(target.Data);
            random.NextBytes(source.Data);
            var x = random.Next(-60, 80);
            var y = random.Next(-25, 25);
            var combinationOperator = random.Next(0, 5);

            var expected = new Filters.Jbig2.Jbig2Bitmap(target.Width, target.Height, budget);
            target.Data.CopyTo(expected.Data, 0);
            for (var row = 0; row < source.Height; row++)
            {
                for (var column = 0; column < source.Width; column++)
                {
                    var tx = x + column;
                    var ty = y + row;
                    if (tx < 0 || tx >= target.Width || ty < 0 || ty >= target.Height)
                        continue;

                    var value = source.GetPixel(column, row);
                    var existing = expected.GetPixel(tx, ty);
                    expected.SetPixel(tx, ty, combinationOperator switch
                    {
                        0 => existing | value,
                        1 => existing & value,
                        2 => existing ^ value,
                        3 => 1 - (existing ^ value),
                        _ => value,
                    });
                }
            }

            target.Combine(source, x, y, combinationOperator);
            Assert.Equal(expected.Data, target.Data);

            var width = random.Next(0, 60);
            var height = random.Next(0, 20);
            var extracted = target.Extract(x, y, width, height, budget);
            var expectedPart = new Filters.Jbig2.Jbig2Bitmap(width, height, budget);
            for (var row = 0; row < height; row++)
            {
                for (var column = 0; column < width; column++)
                {
                    expectedPart.SetPixel(column, row, target.GetPixel(x + column, y + row));
                }
            }

            Assert.Equal(expectedPart.Data, extracted.Data);
        }
    }

    [Fact]
    public void Jbig2PageIsInvertedInPlace()
    {
        // A white page of 4960 x 7016 pixels: the bits of the page are inverted, not copied
        var decoder = new Filters.Jbig2.Jbig2Decoder(Limit);
        decoder.DecodeSegments((byte[])[.. Segment(0, 48, [], PageInformation(4960, 7016, flags: 0))]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var page = decoder.GetPage();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.HasCount(620 * 7016, page);
        Assert.False(page.AsSpan().ContainsAnyExcept((byte)0xFF));

        // The measurement sometimes also counts the unused part of the thread's allocation context (up to about 8 KB).
        // A copy of the page is more than 4 MB
        Assert.True(allocated < 64 * 1024, $"{allocated} bytes allocated");
        Assert.Throws<InvalidPdfContentException>(() => decoder.GetPage());
    }

    [Fact]
    public void Jbig2DecodesTheInputWithoutCopyingIt()
    {
        // A page and an extension segment of 16 MiB, in the middle of a larger buffer (as the data of a stream is in its file)
        byte[] segments = [.. Segment(0, 48, [], PageInformation(64, 64, flags: 0)), .. Segment(1, 62, [], new byte[16 << 20])];
        byte[] buffer = [0x97, 0x4A, 0x42, .. segments, 0xFF, 0xAC];
        var data = buffer.AsMemory(3, segments.Length);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var page = Jbig2Filter.Decode(data, parameters: null, Limit);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.HasCount(8 * 64, page);
        Assert.True(allocated < 64 * 1024, $"{allocated} bytes allocated");

        // The decoder reads within the bounds of the data, not to the end of the buffer
        Assert.Throws<InvalidPdfContentException>(() => Jbig2Filter.Decode(buffer.AsMemory(3, 20), parameters: null, Limit));
    }

    [Fact]
    public void Jbig2TinyStreamsDoNotDecodeHugeRegions()
    {
        // A page of 2048 x 2048 pixels and immediate generic regions of the page with 40 bytes of data each: the
        // arithmetic decoder decodes any number of pixels past the end of the data, so the work is bounded by the page
        static byte[] Region(uint number) => Segment(number, 38, [], [.. RegionInfo(2048, 2048, 0, 0, 0), 0, 3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE, .. new byte[40]]);

        var page = Segment(0, 48, [], PageInformation(2048, 2048, flags: 0));
        var stream = new List<byte>(page);
        for (var i = 1u; i <= 7; i++)
        {
            stream.AddRange(Region(i));
        }

        // Seven regions are seven times the pixels of the page (and 36 MiB, below the limit): more than 3 times the page and 16 million
        var decoder = new Filters.Jbig2.Jbig2Decoder(PdfReadOptions.DefaultMaxDecodedStreamLength);
        Assert.Throws<PdfResourceLimitException>(() => decoder.DecodeSegments((byte[])[.. stream]));
        Assert.True(decoder.Budget.Work <= (1 << 24) + (3L * 2048 * 2048) + 2049, $"{decoder.Budget.Work} units of work");

        // Two regions are decoded and placed
        Assert.HasCount(256 * 2048, Jbig2Filter.Decode((byte[])[.. page, .. Region(1), .. Region(2)], parameters: null, PdfReadOptions.DefaultMaxDecodedStreamLength));
    }

    [Fact]
    public void Jbig2EmptyHeightClassesAreBounded()
    {
        // A symbol dictionary of 47 symbols (arithmetic coding, template 3) whose data codes height classes without
        // symbols: the delta width of the first symbol of each class is out of band, forever past the end of the data. The
        // dictionary is rejected long before the work reaches its budget
        byte[] dictionary = [0x6F, 0x74, 0x01, 0x00, .. BigEndian(0), .. BigEndian(47), .. Convert.FromHexString("4A6176615363722F4F75746C696E65736970740130007A7A7A7A7A000845D87A00000010BDF7CAA666A2E46D0A0A51C8C8C8D0773364617400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000069727374203636203E3E0A73747265616D0A2F5265736F757263657300000000000000000000000000000000000000000000002F416E6E6F740100000000000000002F4A6176615363722F4F75746C696E65736970740130007A7A7A7A7A000845D87A00000010BDF7CAA666A2E46D0A0A51C8C8C8D0773364617461210A32")];
        var decoder = new Filters.Jbig2.Jbig2Decoder(PdfReadOptions.DefaultMaxDecodedStreamLength);

        Assert.Throws<InvalidPdfContentException>(() => decoder.DecodeSegments(Segment(0, 0, [], dictionary)));
        Assert.True(decoder.Budget.Work < 1 << 20, $"{decoder.Budget.Work} units of work");
    }

    [Fact]
    public void Jbig2HuffmanSymbolDictionaryAndTextRegion()
    {
        // A text region that places the symbol of the dictionary at 0 and at 8: the page is the symbol twice
        byte[] stream =
        [
            .. Segment(0, 0, [], Jbig2HuffmanDictionary(Jbig2Glyph)),
            .. Segment(1, 48, [], PageInformation(16, 8, flags: 0)),
            .. Segment(2, 6, [0], Jbig2HuffmanTextRegion(16, 8)),
        ];

        Assert.Equal(Jbig2Glyph.SelectMany(row => new[] { (byte)~row, (byte)~row }), Jbig2Filter.Decode(stream, parameters: null, Limit));
    }

    [Fact]
    public void Jbig2HuffmanAggregateSymbols()
    {
        // The second dictionary aggregates the symbol of the first one twice in a symbol of 16 x 8 pixels, as a text region
        // does; its identifiers are on one bit, for the two symbols of the dictionary. It exports its symbol only
        byte[] aggregate =
        [
            0x10, 0x03, .. BigEndian(1), .. BigEndian(1),
            .. BitString("1110100", "11110000101", "00010", "0", "0", "000000000", "0", "0", "001", "0", "0", "01", "111111", "00001", "00001"),
        ];
        byte[] stream =
        [
            .. Segment(0, 0, [], Jbig2HuffmanDictionary(Jbig2Glyph)),
            .. Segment(1, 0, [0], aggregate),
            .. Segment(2, 48, [], PageInformation(32, 8, flags: 0)),
            .. Segment(3, 6, [1], Jbig2HuffmanTextRegion(32, 8)),
        ];

        Assert.Equal(Jbig2Glyph.SelectMany(row => Enumerable.Repeat((byte)~row, 4)), Jbig2Filter.Decode(stream, parameters: null, Limit));

        // An identifier of the second symbol, which does not exist yet, is not a code
        aggregate[13] |= 1;
        Assert.Throws<InvalidPdfContentException>(() => Jbig2Filter.Decode((byte[])[.. Segment(0, 0, [], Jbig2HuffmanDictionary(Jbig2Glyph)), .. Segment(1, 0, [0], aggregate)], parameters: null, Limit));
    }

    [Fact]
    public void Jbig2ArithmeticSymbolDictionariesAndTextRegion()
    {
        // The same symbols coded with the arithmetic coder: a dictionary of the symbol, one that aggregates it twice, and a
        // text region that places the aggregate twice
        using var symbol = new Jbig2ArithmeticWriter();
        symbol.WriteInteger("height", 8);
        symbol.WriteInteger("width", 8);
        symbol.WriteBitmap(Jbig2Glyph, 8, 8);
        symbol.WriteInteger("width", null);
        symbol.WriteInteger("export", 0);
        symbol.WriteInteger("export", 1);

        using var aggregate = new Jbig2ArithmeticWriter();
        aggregate.WriteInteger("height", 8);
        aggregate.WriteInteger("width", 16);
        aggregate.WriteInteger("instances", 2);
        aggregate.WriteText(codeLength: 1, refine: true, 0, 1);
        aggregate.WriteInteger("width", null);
        aggregate.WriteInteger("export", 1);
        aggregate.WriteInteger("export", 1);

        using var text = new Jbig2ArithmeticWriter();
        text.WriteText(codeLength: 0, refine: false, 0, 1);

        byte[] adaptivePixels = [3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE];
        byte[] stream =
        [
            .. Segment(0, 0, [], [0, 0, .. adaptivePixels, .. BigEndian(1), .. BigEndian(1), .. symbol.ToArray()]),
            .. Segment(1, 0, [0], [0x10, 0x02, .. adaptivePixels, .. BigEndian(1), .. BigEndian(1), .. aggregate.ToArray()]),
            .. Segment(2, 48, [], PageInformation(32, 8, flags: 0)),
            .. Segment(3, 6, [1], [.. RegionInfo(32, 8, 0, 0, 0), 0, 0x10, .. BigEndian(2), .. text.ToArray()]),
        ];

        Assert.Equal(Jbig2Glyph.SelectMany(row => Enumerable.Repeat((byte)~row, 4)), Jbig2Filter.Decode(stream, parameters: null, Limit));
    }

    [Theory]
    [InlineData("0" + "0" + "111111" + "00000")] // The data ends before the export flags
    [InlineData("0" + "0" + "111111" + "00000" + "000" + "00000" + "00000" + "00001")] // Two runs of 0
    [InlineData("0" + "0" + "111111" + "00000" + "000" + "00000" + "00010")] // More symbols than the dictionary has
    [InlineData("0")] // The data ends before the symbol
    public void Jbig2SymbolDictionariesWithInvalidRunsAreRejected(string bits)
    {
        byte[] dictionary = [0, 1, .. BigEndian(1), .. BigEndian(1), .. BitString(bits)];
        var decoder = new Filters.Jbig2.Jbig2Decoder(Limit);

        Assert.Throws<InvalidPdfContentException>(() => decoder.DecodeSegments(Segment(0, 0, [], dictionary)));
        Assert.True(decoder.Budget.Work < 100, $"{decoder.Budget.Work} units of work");

        // The page before the dictionary is kept, as for the other damaged segments
        Assert.Equal(Enumerable.Repeat((byte)0xFF, 8), Jbig2Filter.Decode((byte[])[.. Segment(0, 48, [], PageInformation(8, 8, flags: 0)), .. Segment(1, 0, [], dictionary)], parameters: null, Limit));
    }

    [Fact]
    public void Jbig2EmptySymbolsAreCharged()
    {
        // A dictionary of 2^20 symbols of 0 x 1 pixels in a few bytes once compressed. The objects of the symbols are memory
        const int Count = 1 << 20;
        byte[] dictionary = [0, 1, .. BigEndian(Count), .. BigEndian(Count), .. BitString("0", new string('0', Count), "111111", "00000", new string('0', 4)), .. BitString("00000", "111" + Convert.ToString(Count - 65808, 2).PadLeft(32, '0'))];
        var decoder = new Filters.Jbig2.Jbig2Decoder(2_000_000);
        Assert.Throws<PdfResourceLimitException>(() => decoder.DecodeSegments(Segment(0, 0, [], dictionary)));

        // 200 symbols that aggregate two of them: the table of the identifiers is not built for each symbol, which would
        // allocate 100 MB each time
        const int AggregateCount = 200;
        var id = new string('0', 21);
        var symbol = "0" + "00010" + "0" + "0" + "000000000" + id + "0" + "000" + id + "0" + "01";
        byte[] aggregates = [0x10, 0x03, .. BigEndian(AggregateCount), .. BigEndian(AggregateCount), .. BitString("0", string.Concat(Enumerable.Repeat(symbol, AggregateCount)), "111111", "111" + Convert.ToString(Count - 65808, 2).PadLeft(32, '0'), "10" + Convert.ToString(AggregateCount - 16, 2).PadLeft(8, '0'))];
        decoder = new Filters.Jbig2.Jbig2Decoder(PdfReadOptions.DefaultMaxDecodedStreamLength);
        decoder.DecodeSegments(Segment(0, 0, [], dictionary));
        var before = GC.GetAllocatedBytesForCurrentThread();
        decoder.DecodeSegments(Segment(1, 0, [0], aggregates));

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 50_000_000, "The table of the identifiers is built for each symbol");
        Assert.HasCount(AggregateCount, decoder.GetGlobals()!.Results[1].Symbols!);
    }

    [Fact]
    public void Jbig2HuffmanTablesAreCharged()
    {
        // Tables segments of 65,000 lines, whose codes have 17 bits: a few bytes once compressed
        const int Count = 65_000;
        var table = Jbig2TablesSegmentData(prefixLength: 17, Count);
        var decoder = new Filters.Jbig2.Jbig2Decoder(PdfReadOptions.DefaultMaxDecodedStreamLength);
        decoder.DecodeSegments(Segment(0, 53, [], table));
        Assert.InRange(decoder.Budget.Memory, 16L * Count, 20L * Count);
        Assert.InRange(decoder.Budget.Work, 17L * Count, 32L * Count);

        // The tables are kept until the end of the image: 200 of them are more memory and work than the limits allow
        byte[] stream = [.. Segment(0, 48, [], PageInformation(8, 8, flags: 0)), .. Enumerable.Range(1, 200).SelectMany(i => Segment((uint)i, 53, [], table))];
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<PdfResourceLimitException>(() => Jbig2Filter.Decode(stream, parameters: null, PdfReadOptions.DefaultMaxDecodedStreamLength));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 200_000_000);
        decoder = new Filters.Jbig2.Jbig2Decoder(2_500_000);
        Assert.Throws<PdfResourceLimitException>(() => decoder.DecodeSegments(stream));
        Assert.InRange(decoder.Budget.Memory, 2_500_000, 4_000_000);

        // The lines without code are work, not memory
        decoder = new Filters.Jbig2.Jbig2Decoder(PdfReadOptions.DefaultMaxDecodedStreamLength);
        decoder.DecodeSegments(Segment(0, 53, [], Jbig2TablesSegmentData(prefixLength: 0, Count)));
        Assert.InRange(decoder.Budget.Memory, 0, 1000);
        Assert.InRange(decoder.Budget.Work, Count, 32L * Count);

        static byte[] Jbig2TablesSegmentData(int prefixLength, int count)
        {
            // Prefix lengths on 5 bits and range lengths on 1 bit, for the values 0 to count - 1; the lines of the lower and upper ranges have no code
            var line = Convert.ToString(prefixLength, 2).PadLeft(5, '0') + "0";
            return [4 << 1, .. BigEndian(0), .. BigEndian((uint)count), .. BitString(string.Concat(Enumerable.Repeat(line, count)), "00000", "00000")];
        }
    }

    [Fact]
    public void Jbig2SymbolIdentifierTablesAreCharged()
    {
        // The code 0 is the length 10, for each of the 1,000 symbols
        const int Count = 1000;
        var data = BitString(string.Concat(Enumerable.Range(0, 35).Select(i => i == 10 ? "0001" : "0000")), new string('0', Count));
        var budget = new Filters.Jbig2.Jbig2Budget(PdfReadOptions.DefaultMaxDecodedStreamLength);
        var table = Filters.Jbig2.Jbig2HuffmanTable.ReadSymbolIdTable(new Filters.Jbig2.Jbig2BitReader(data, 0, data.Length), Count, budget);

        Assert.InRange(budget.Memory, 16 * Count, 20 * Count);
        Assert.InRange(budget.Work, 10 * Count, 12 * Count);
        foreach (var id in new[] { 0, 1, 500, 999 })
        {
            var code = BitString(Convert.ToString(id, 2).PadLeft(10, '0'));
            Assert.Equal(id, table.Decode(new Filters.Jbig2.Jbig2BitReader(code, 0, code.Length)));
        }

        Assert.Throws<PdfResourceLimitException>(() => Filters.Jbig2.Jbig2HuffmanTable.ReadSymbolIdTable(new Filters.Jbig2.Jbig2BitReader(data, 0, data.Length), Count, new Filters.Jbig2.Jbig2Budget(10_000)));
    }

    /// <summary>A symbol of 8 x 8 pixels, 1 for black.</summary>
    private static readonly byte[] Jbig2Glyph = [0x3C, 0x42, 0x99, 0xA1, 0xA1, 0x99, 0x42, 0x3C];

    /// <summary>A symbol dictionary coded with the standard Huffman tables: a symbol of 8 x 8 pixels that is not compressed, exported.</summary>
    private static byte[] Jbig2HuffmanDictionary(byte[] glyph) => [0, 1, .. BigEndian(1), .. BigEndian(1), .. BitString("1110100", "1110101", "111111", "00000"), .. glyph, .. BitString("00000", "00001")];

    /// <summary>A text region that places its only symbol twice, one after the other.</summary>
    private static byte[] Jbig2HuffmanTextRegion(int width, int height)
        => [.. RegionInfo(width, height, 0, 0, 0), 0, 0x11, 0, 0, .. BigEndian(2), .. BitString("0000", "0001", new string('0', 4 * 33), "0"), .. BitString("0", "0", "000000000", "0", "001", "0", "01")];

    /// <summary>Writes the values of JBIG2 data with the MQ encoder of Meziantou.Framework.Imaging: the integers of T.88, A.2, the identifiers of A.3 and the generic regions.</summary>
    private sealed class Jbig2ArithmeticWriter : IDisposable
    {
        private readonly Imaging.Internals.PooledPayloadWriter _output = new(Imaging.Internals.AllocationScope.Create(configuration: null, "test"));
        private readonly Dictionary<string, byte[]> _contexts = [];
        private Imaging.Internals.Jpeg2000MqEncoder _encoder;

        public Jbig2ArithmeticWriter() => _encoder.Initialize(_output);

        public void WriteInteger(string procedure, int? value)
        {
            var contexts = GetContexts(procedure);
            var previous = 1;
            var magnitude = (uint)Math.Abs(value ?? 0);

            // The out-of-band value is -0
            Write(value is null or < 0 ? 1u : 0, 1);
            (uint prefix, int prefixLength, uint low, int extraLength) = magnitude switch
            {
                < 4 => (0b0u, 1, 0u, 2),
                < 20 => (0b10u, 2, 4u, 4),
                < 84 => (0b110u, 3, 20u, 6),
                _ => throw new ArgumentOutOfRangeException(nameof(value)),
            };
            Write(prefix, prefixLength);
            Write(magnitude - low, extraLength);

            void Write(uint bits, int length)
            {
                for (var i = length - 1; i >= 0; i--)
                {
                    var bit = (int)(bits >> i) & 1;
                    _encoder.Encode(bit, ref contexts[previous]);
                    previous = previous < 256 ? (previous << 1) | bit : (((previous << 1) | bit) & 511) | 256;
                }
            }
        }

        public void WriteBitmap(byte[] bitmap, int width, int height) => EncodeGenericPixels(ref _encoder, GetContexts("bitmap"), bitmap, width, height, template: 0, typicalPrediction: false, [(3, -1), (-3, -1), (2, -2), (-2, -2)]);

        /// <summary>Writes a strip of two instances of the first symbol, whose identifier is 0.</summary>
        public void WriteText(int codeLength, bool refine, int firstS, int deltaS)
        {
            WriteInteger("strip", 0);
            WriteInteger("strip", 0);
            WriteInteger("firstS", firstS);
            WriteInstance();
            WriteInteger("deltaS", deltaS);
            WriteInstance();
            WriteInteger("deltaS", null);

            void WriteInstance()
            {
                for (var i = 0; i < codeLength; i++)
                {
                    _encoder.Encode(0, ref GetContexts("id")[1 << i]);
                }

                if (refine)
                {
                    WriteInteger("refine", 0);
                }
            }
        }

        public byte[] ToArray()
        {
            _encoder.Flush();
            return _output.WrittenMemory.ToArray();
        }

        public void Dispose() => _output.Dispose();

        private byte[] GetContexts(string procedure)
        {
            if (!_contexts.TryGetValue(procedure, out var contexts))
            {
                contexts = new byte[1 << 16];
                _contexts[procedure] = contexts;
            }

            return contexts;
        }
    }

    [Fact]
    public void Jbig2GlobalSegmentsAreDecodedOncePerStream()
    {
        // The globals: a pattern dictionary of two 4 x 4 patterns (white, black), whose collective bitmap is coded with MMR
        static PdfStream CreateGlobals(byte[] collective)
        {
            var globals = new PdfStream();
            globals.SetData([.. Segment(0, 16, [], [1, 4, 4, 0, 0, 0, 1, .. EncodeCcitt(collective, 8, 4, 4)])]);
            return globals;
        }

        // The image: a halftone region of 4 x 4 cells of 4 x 4 pixels, its gray-scale values (one bit plane, MMR) a checkerboard
        var plane = EncodeCcitt([0xA0, 0x50, 0xA0, 0x50], 4, 4, 4);
        byte[] halftone = [.. RegionInfo(16, 16, 0, 0, 0), 1, .. BigEndian(4), .. BigEndian(4), .. BigEndian(0), .. BigEndian(0), 4, 0, 0, 0, .. plane];
        byte[] image = [.. Segment(1, 48, [], PageInformation(16, 16, flags: 0)), .. Segment(2, 22, [0], halftone)];
        var globals = CreateGlobals([0x0F, 0x0F, 0x0F, 0x0F]);
        var parameters = new PdfDictionary { [PdfName.Create("JBIG2Globals")] = globals };

        // 0 is black: the cells of value 1 are the black pattern
        byte[] expected = [.. Enumerable.Range(0, 16).SelectMany(row => (row / 4 % 2 == 0) ? new byte[] { 0x0F, 0x0F } : [0xF0, 0xF0])];
        Assert.Equal(expected, Jbig2Filter.Decode(image, parameters, Limit));
        Assert.True(Jbig2Filter.IsCached(globals, Limit));
        Assert.False(Jbig2Filter.IsCached(globals, Limit / 2));
        Assert.Equal(expected, Jbig2Filter.Decode(image, parameters, Limit));

        // The data of the globals changes: the patterns are swapped
        globals.SetData([.. Segment(0, 16, [], [1, 4, 4, 0, 0, 0, 1, .. EncodeCcitt([0xF0, 0xF0, 0xF0, 0xF0], 8, 4, 4)])]);
        Assert.False(Jbig2Filter.IsCached(globals, Limit));
        Assert.Equal(expected.Select(value => (byte)~value), Jbig2Filter.Decode(image, parameters, Limit));

        // Globals that paint a page are not shared: each image paints its own page
        var withPage = new PdfStream();
        withPage.SetData([.. Segment(0, 48, [], PageInformation(16, 8, flags: 0))]);
        _ = Jbig2Filter.Decode((byte[])[.. Segment(1, 38, [], [.. RegionInfo(16, 8, 0, 0, 0), 1, .. EncodeCcitt(CreateBitmap(16, 8), 16, 8, 4)])], new PdfDictionary { [PdfName.Create("JBIG2Globals")] = withPage }, Limit);
        Assert.False(Jbig2Filter.IsCached(withPage, Limit));
    }

    private const string Eol = "000000000001";

    private static PdfDictionary CcittParameters(int k, int columns, long rows) => new()
    {
        [PdfNames.K] = PdfInteger.Get(k),
        [PdfNames.Columns] = PdfInteger.Get(columns),
        [PdfName.Create("Rows")] = PdfInteger.Get(rows),
    };

    /// <summary>Packs codes written as strings of 0 and 1, most significant bit first, the last byte padded with zeros.</summary>
    private static byte[] BitString(params string[] codes)
    {
        var bits = string.Concat(codes);
        var data = new byte[(bits.Length + 7) / 8];
        for (var i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return data;
    }

    [Theory]
    [InlineData(null, 255, 0, 0)]
    [InlineData(1, 255, 0, 0)]
    [InlineData(0, 76, 85, 255)] // The YCbCr samples of red (JFIF): Y = 0.299 R, Cb = 128 - 0.1687 R, Cr = 128 + 0.5 R
    public void DctColorTransformParameter(int? colorTransform, int r, int g, int b)
    {
        // A JFIF file without Adobe segment: the parameter says whether the samples are YCbCr
        var parameters = colorTransform is { } value ? new PdfDictionary { [PdfName.Create("ColorTransform")] = PdfInteger.Get(value) } : null;
        var stream = new PdfStream(new PdfDictionary());
        stream.SetEncodedData(CreateJpeg(255, 0, 0), PdfNames.DCTDecode, parameters);

        var samples = stream.GetDecodedData();

        Assert.HasCount(8 * 8 * 3, samples);
        Assert.InRange(samples[0], r - 4, r + 4);
        Assert.InRange(samples[1], g - 4, g + 4);
        Assert.InRange(samples[2], b - 4, b + 4);
    }

    [Fact]
    public void DctAdobeSegmentWinsOverTheColorTransformParameter()
    {
        // The data says its samples are YCbCr (Adobe transform 1): the parameter 0 is ignored (7.4.8)
        var withSegment = ImageFilters.ApplyColorTransform(CreateJpeg(255, 0, 0), new PdfDictionary { [PdfName.Create("ColorTransform")] = PdfInteger.Get(1) });
        Assert.NotNull(withSegment);
        var parameters = new PdfDictionary { [PdfName.Create("ColorTransform")] = PdfInteger.Get(0) };

        Assert.Null(ImageFilters.ApplyColorTransform(withSegment, parameters));
        Assert.InRange(ImageFilters.DecodeDct(withSegment, parameters, Limit)[0], 251, 255);
    }

    [Fact]
    public void ImageFilterDataOfAnotherFormatIsInvalid()
    {
        using var image = Image.ImportPixelData<Rgb24>([.. Enumerable.Repeat(new Rgb24(1, 2, 3), 4)], 2, 2);
        using var png = new MemoryStream();
        image.Save(png, new Imaging.Formats.PngEncoder());
        var jpeg = CreateJpeg(1, 2, 3);

        Assert.Throws<InvalidPdfContentException>(() => ImageFilters.DecodeDct(png.ToArray(), null, Limit));
        Assert.Throws<InvalidPdfContentException>(() => ImageFilters.DecodeJpx(png.ToArray(), Limit));
        Assert.Throws<InvalidPdfContentException>(() => ImageFilters.DecodeJpx(jpeg, Limit));
        Assert.HasCount(8 * 8 * 3, ImageFilters.DecodeDct(jpeg, null, Limit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JpxDecodesEverySampleWithinTheLimit(bool gray)
    {
        // Lossless JPEG 2000: every decoded sample is known, one byte per component
        const int Width = 13;
        const int Height = 7;
        var components = gray ? 1 : 3;
        var expected = new byte[Width * Height * components];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i * 37);
        }

        using var image = gray ? (Image)Image.ImportPixelBytes<Gray8>(expected, Width, Height) : Image.ImportPixelBytes<Rgb24>(expected, Width, Height);
        using var jpx = new MemoryStream();
        image.Save(jpx, new Imaging.Formats.Jpeg2000Encoder { Compression = Imaging.Formats.Jpeg2000Compression.Lossless });

        Assert.Equal(expected, ImageFilters.DecodeJpx(jpx.ToArray(), expected.Length));
        Assert.Throws<PdfResourceLimitException>(() => ImageFilters.DecodeJpx(jpx.ToArray(), expected.Length - 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImageSamplesKeepTheirPrecision(bool gray)
    {
        var components = gray ? 1 : 3;
        var values = Enumerable.Range(0, 8 * 8 * components).Select(i => (ushort)(4096 + (i / components % 8))).ToArray();
        using Image image = gray
            ? Image.ImportPixelData<Gray16>([.. values.Select(value => new Gray16(value))], 8, 8)
            : Image.ImportPixelData<Rgb48>([.. values.Chunk(3).Select(rgb => new Rgb48(rgb[0], rgb[1], rgb[2]))], 8, 8);
        using var jpx = new MemoryStream();
        image.Save(jpx, new Imaging.Formats.Jpeg2000Encoder { Compression = Imaging.Formats.Jpeg2000Compression.Lossless });
        var stream = new PdfStream();
        stream.SetEncodedData(jpx.ToArray(), PdfNames.JPXDecode);

        var samples = stream.DecodeImageSamples();

        Assert.Equal(8, samples.Width);
        Assert.Equal(8, samples.Height);
        Assert.Equal(components, samples.ComponentCount);
        Assert.Equal(16, samples.BitsPerComponent);
        Assert.Equal(16, samples.SourceBitsPerComponent);
        Assert.Equal(values.SelectMany(value => new[] { (byte)(value >> 8), (byte)value }), samples.Data.ToArray());
        Assert.HasCount(8 * 8 * components, stream.GetDecodedData());

        // The limit applies to the samples returned
        Assert.HasCount(8 * 8 * components * 2, ImageFilters.DecodeSamples(jpx.ToArray(), PdfNames.JPXDecode, 8 * 8 * components * 2).Data.ToArray());
        Assert.Throws<PdfResourceLimitException>(() => ImageFilters.DecodeSamples(jpx.ToArray(), PdfNames.JPXDecode, (8 * 8 * components * 2) - 1));
    }

    [Fact]
    public void ImageSamplesOf8BitsAreTheDecodedData()
    {
        var stream = new PdfStream();
        stream.SetEncodedData(CreateJpeg(10, 20, 30), PdfNames.DCTDecode);
        var samples = stream.DecodeImageSamples();
        Assert.Equal(8, samples.BitsPerComponent);
        Assert.Equal(3, samples.ComponentCount);
        Assert.Equal(stream.GetDecodedData(), samples.Data.ToArray());

        stream.SetData([1, 2, 3]);
        Assert.Throws<InvalidOperationException>(() => stream.DecodeImageSamples());
        stream.Dictionary[PdfNames.Filter] = new PdfArray(PdfNames.DCTDecode, PdfNames.JPXDecode);
        Assert.Throws<InvalidPdfContentException>(() => stream.DecodeImageSamples());
    }

    private static byte[] CreateJpeg(byte r, byte g, byte b)
    {
        using var image = Image.ImportPixelData<Rgb24>([.. Enumerable.Repeat(new Rgb24(r, g, b), 64)], 8, 8);
        using var jpeg = new MemoryStream();
        image.Save(jpeg, new Imaging.Formats.JpegEncoder { Quality = 100, ChromaSubsampling = Imaging.Formats.JpegChromaSubsampling.Ratio444 });
        return jpeg.ToArray();
    }

    [Fact]
    public void UnknownFilterIsNotSupported()
    {
        // A filter the library does not know is a feature it does not support, not damaged data
        var stream = new PdfStream(new PdfDictionary { [PdfNames.Filter] = PdfName.Create("Unknown") });
        stream.SetEncodedData("data"u8);

        Assert.Throws<UnsupportedPdfFeatureException>(stream.GetDecodedData);
    }
}
