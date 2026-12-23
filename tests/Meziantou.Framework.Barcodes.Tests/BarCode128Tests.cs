using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Xml.Linq;
using Meziantou.Framework.SnapshotTesting;

namespace Meziantou.Framework.Barcodes.Tests;

public class BarCode128Tests
{
    private const string NumericData = "123456";
    private const string AlphanumericData = "SKU-123456";
    private const string MixedData = "AB123456CD78";

    [Fact]
    public void Create_NumericPayload_UsesCompactEncoding()
    {
        var barcode = Barcode.CreateCode128(NumericData);

        Assert.Equal(BarcodeType.Code128, barcode.Type);
        Assert.Equal(1, barcode.Height);
        Assert.Equal(68, barcode.Width);
        Assert.True(barcode[0, 0]);
        Assert.True(barcode[0, barcode.Width - 1]);
    }

    [Fact]
    public void Create_Deterministic_SameInputProducesSameOutput()
    {
        var barcode1 = Barcode.CreateCode128("AB12CD34");
        var barcode2 = Barcode.CreateCode128("AB12CD34");

        Assert.Equal(barcode1.Width, barcode2.Width);
        for (var col = 0; col < barcode1.Width; col++)
        {
            Assert.Equal(barcode1[0, col], barcode2[0, col]);
        }
    }

    [Fact]
    public void Create_UnsupportedCharacter_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => Barcode.CreateCode128("Café"));
    }

    [Fact]
    public void Create_NullData_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => Barcode.CreateCode128(data: null!));
    }

    [Fact]
    public void Create_EmptyData_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => Barcode.CreateCode128(""));
    }

    [Fact]
    public void ToSvg_Code128_DefaultOptions_Snapshot()
    {
        var barcode = Barcode.CreateCode128(NumericData);
        var svg = barcode.ToSvg();

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void ToSvg_Code128_CustomColors_Snapshot()
    {
        var barcode = Barcode.CreateCode128(NumericData);
        var svg = barcode.ToSvg(new BarcodeRenderOptions
        {
            DarkPaint = new SceneColor(0xff, 0x00, 0x00),
            LightPaint = new SceneColor(0x00, 0xff, 0x00),
            ModuleWidth = 1,
            ModuleHeight = 3,
            QuietZoneModules = 1,
        });

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void ToSvg_Code128_TransparentColors_Snapshot()
    {
        var barcode = Barcode.CreateCode128(NumericData);
        var svg = barcode.ToSvg(new BarcodeRenderOptions
        {
            DarkPaint = SceneColor.Transparent,
            LightPaint = new SceneColor(0x00, 0xff, 0x00, 0x80),
            ModuleWidth = 1,
            ModuleHeight = 3,
            QuietZoneModules = 1,
        });

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void ToSvg_Code128_AlphanumericPayload_Snapshot()
    {
        var barcode = Barcode.CreateCode128(AlphanumericData);
        var svg = barcode.ToSvg();

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void ToSvg_Code128_MixedPayload_Snapshot()
    {
        var barcode = Barcode.CreateCode128(MixedData);
        var svg = barcode.ToSvg();

        Snapshot.Validate(svg, SnapshotType.Svg);
    }

    [Fact]
    public void ToSvg_DefaultOptions_UsesHorizontalQuietZoneOnly()
    {
        var barcode = Barcode.CreateCode128(AlphanumericData);
        var svg = barcode.ToSvg();

        var document = XDocument.Parse(svg);
        var viewBox = document.Root!.Attribute("viewBox")!.Value.Split(' ');
        var width = int.Parse(viewBox[2], CultureInfo.InvariantCulture);
        var height = int.Parse(viewBox[3], CultureInfo.InvariantCulture);

        Assert.Equal((barcode.Width + (2 * 10)) * 2, width);
        Assert.Equal(barcode.Height * 80, height);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ToSvg_InvalidModuleWidth_ThrowsArgumentOutOfRangeException(int moduleWidth)
    {
        var barcode = Barcode.CreateCode128(NumericData);

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToSvg(new BarcodeRenderOptions { ModuleWidth = moduleWidth }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ToSvg_InvalidModuleHeight_ThrowsArgumentOutOfRangeException(int moduleHeight)
    {
        var barcode = Barcode.CreateCode128(NumericData);

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToSvg(new BarcodeRenderOptions { ModuleHeight = moduleHeight }));
    }

    [Fact]
    public void ToPng_Code128_DefaultOptions_Snapshot()
    {
        var barcode = Barcode.CreateCode128(NumericData);
        var png = barcode.ToPng();

        Snapshot.Validate(png, SnapshotType.Png);
    }

    [Fact]
    public void ToPng_Code128_AlphanumericPayload_Snapshot()
    {
        var barcode = Barcode.CreateCode128(AlphanumericData);
        var png = barcode.ToPng();

        Snapshot.Validate(png, SnapshotType.Png);
    }

    [Fact]
    public void ToPng_Code128_MixedPayload_Snapshot()
    {
        var barcode = Barcode.CreateCode128(MixedData);
        var png = barcode.ToPng();

        Snapshot.Validate(png, SnapshotType.Png);
    }

    [Fact]
    public void ToPng_DefaultOptions_UsesHorizontalQuietZoneOnly()
    {
        var barcode = Barcode.CreateCode128(AlphanumericData);
        var png = barcode.ToPng();

        var (width, height) = GetPngSize(png);
        Assert.Equal((barcode.Width + (2 * 10)) * 2, width);
        Assert.Equal(barcode.Height * 80, height);
    }

    [Fact]
    public void ToPng_Code128_CustomColors_Snapshot()
    {
        var barcode = Barcode.CreateCode128(NumericData);
        var png = barcode.ToPng(new BarcodeRenderOptions
        {
            ModuleWidth = 1,
            ModuleHeight = 1,
            QuietZoneModules = 0,
            DarkPaint = new SceneColor(0xff, 0x00, 0x00),
            LightPaint = new SceneColor(0x00, 0xff, 0x00),
        });

        Snapshot.Validate(png, SnapshotType.Png);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ToPng_InvalidModuleWidth_ThrowsArgumentOutOfRangeException(int moduleWidth)
    {
        var barcode = Barcode.CreateCode128(NumericData);

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToPng(new BarcodeRenderOptions { ModuleWidth = moduleWidth }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ToPng_InvalidModuleHeight_ThrowsArgumentOutOfRangeException(int moduleHeight)
    {
        var barcode = Barcode.CreateCode128(NumericData);

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToPng(new BarcodeRenderOptions { ModuleHeight = moduleHeight }));
    }

    private static (int Width, int Height) GetPngSize(byte[] data)
    {
        var width = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20, 4));

        return (width, height);
    }

    // ───── Module patterns ─────
    //
    // Produced from this encoder's output and confirmed to decode back to the payload with an
    // external reader (ZXing) while the tests were written.

    [Theory]
    [InlineData("SKU-123456", "110100100001101110100010110001110110111011101001101110010111011110101100111001000101100011100010110111011010001100011101011")]
    [InlineData("12345678", "1101001110010110011100100010110001110001011011000010100100011101101100011101011")]
    public void CreateCode128_ProducesTheExpectedModules(string data, string expected)
    {
        Assert.Equal(expected, BarcodeModulePattern.Render(Barcode.CreateCode128(data)));
    }

    [Theory]
    [InlineData('\u007f', 7000)]
    [InlineData('a', 10000)]
    [InlineData('z', 50000)]
    public void CreateCode128_LongInput_ComputesTheChecksumWithoutOverflow(char character, int length)
    {
        var barcode = Barcode.CreateCode128(new string(character, length));

        var codewords = Code128Symbols.Decode(barcode);
        Assert.HasCount(length + 3, codewords);
        Assert.Equal(104, codewords[0]);
        Assert.All(codewords[1..^2], codeword => Assert.Equal(character - ' ', codeword));
        Code128Symbols.AssertValidChecksum(codewords);
    }

    // The next character that only code set A or B has is far away, or does not exist
    [Theory]
    [InlineData("1234/", 20_000)]
    [InlineData("ABC", 20_000)]
    [InlineData("12a", 20_000)]
    [InlineData("1234/", 400_000)]
    public void CreateCode128_LongInput_RoundTrips(string pattern, int length)
    {
        var data = string.Concat(Enumerable.Repeat(pattern, length / pattern.Length)) + "\t" + pattern + "z";
        var barcode = Barcode.CreateCode128(data);

        var codewords = Code128Symbols.Decode(barcode);
        Code128Symbols.AssertValidChecksum(codewords);
        Assert.Equal(data, Code128Symbols.Interpret(codewords));
    }

    // The weighted sum of the check character does not fit in 32 bits
    [Theory]
    [InlineData(7_000)]
    [InlineData(20_000)]
    [InlineData(100_000)]
    public void Decode_LongCode128(int length)
    {
        var data = new string('~', length);
        var result = BarcodeDecoder.Decode(Barcode.CreateCode128(data));

        Assert.Equal((BarcodeType.Code128, data), (result.Type, result.Text));
    }

    [Theory]
    [InlineData("SKU-123456")]
    [InlineData("12345678")]
    [InlineData("AB123456CD78")]
    public void CreateCode128_ChecksumMatchesIndependentCalculation(string data)
    {
        Code128Symbols.AssertValidChecksum(Code128Symbols.Decode(Barcode.CreateCode128(data)));
    }

    [Fact]
    public void CreateCode128_ControlCharacters()
    {
        #region Barcode_Code128ControlCharacters
        // A Tab between the fields and an Enter at the end, for a scanner that types the data into a form
        var barcode = Barcode.CreateCode128("SKU-123456\tQTY-5\r");
        Assert.Equal("SKU-123456\tQTY-5\r", barcode.Text);
        #endregion
    }

    [Fact]
    public void CreateCode128_FullAsciiRange_RoundTrips()
    {
        var data = string.Concat(Enumerable.Range(0, 128).Select(value => (char)value));
        var barcode = Barcode.CreateCode128(data);

        var codewords = Code128Symbols.Decode(barcode);
        Code128Symbols.AssertValidChecksum(codewords);
        Assert.Equal(data, Code128Symbols.Interpret(codewords));
        Assert.Equal(data, barcode.Text);
    }

    [Theory]
    [InlineData("A\nB", new[] { 103, 33, 74, 34 })] // control character before any lowercase letter: start A
    [InlineData("\u0000", new[] { 103, 64 })]
    [InlineData("abc\tdef", new[] { 104, 65, 66, 67, 98, 73, 68, 69, 70 })] // a lone control character between lowercase letters: SHIFT
    [InlineData("ab\t\ncd", new[] { 104, 65, 66, 101, 73, 74, 100, 67, 68 })] // two control characters: switch to A and back
    [InlineData("\tA\na\rB", new[] { 103, 73, 33, 74, 98, 65, 77, 34 })] // a lone lowercase letter between control characters: SHIFT
    [InlineData("\t123456", new[] { 103, 73, 99, 12, 34, 56 })]
    [InlineData("\t12345a", new[] { 103, 73, 17, 99, 23, 45, 100, 65 })]
    [InlineData("1234\t", new[] { 105, 12, 34, 101, 73 })]
    [InlineData("1234a\t", new[] { 105, 12, 34, 100, 65, 101, 73 })]
    [InlineData("a\t1234\tb", new[] { 104, 65, 101, 73, 99, 12, 34, 101, 73, 100, 66 })]
    public void CreateCode128_ControlCharacters_UseCodeSetA(string data, int[] expected)
    {
        var codewords = Code128Symbols.Decode(Barcode.CreateCode128(data));

        Assert.Equal(expected, codewords[..^2]);
        Code128Symbols.AssertValidChecksum(codewords);
        Assert.Equal(data, Code128Symbols.Interpret(codewords));
    }

    [Theory]
    [InlineData("Caf\u00e9")]
    [InlineData("\u0080")]
    public void CreateCode128_NonAsciiCharacter_ThrowsArgumentException(string data)
    {
        Assert.Throws<ArgumentException>(nameof(data), () => Barcode.CreateCode128(data));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void CreateCode128_RandomAscii_RoundTrips()
    {
        var random = new Random(4204);
        for (var i = 0; i < 2000; i++)
        {
            // Runs from a few classes, so that the encoder switches between the code sets
            string[] classes = ["0123456789", "\u0000\u0001\t\n\r\u001b\u001f", "ABCXYZ !@_^", "abcxyz`{|}~\u007f"];
            var data = new StringBuilder();
            var length = random.Next(1, 40);
            while (data.Length < length)
            {
                var characters = classes[random.Next(classes.Length)];
                var runLength = random.Next(1, 7);
                for (var j = 0; j < runLength; j++)
                {
                    data.Append(characters[random.Next(characters.Length)]);
                }
            }

            var codewords = Code128Symbols.Decode(Barcode.CreateCode128(data.ToString()));
            Code128Symbols.AssertValidChecksum(codewords);
            Assert.Equal(data.ToString(), Code128Symbols.Interpret(codewords));
        }
    }

    [Fact]
    public void CreateGs1128()
    {
        #region Barcode_Gs1128
        // A GTIN, an expiry date and a batch number
        var barcode = Barcode.CreateGs1128(
            new Gs1Element("01", "09521234543213"),
            new Gs1Element("17", "250101"),
            new Gs1Element("10", "ABC123"));

        // The human-readable interpretation printed under the bars: the parentheses are not encoded
        Assert.Equal("(01)09521234543213(17)250101(10)ABC123", barcode.Text);
        Assert.Equal(BarcodeType.Gs1128, barcode.Type);
        #endregion

        var codewords = Code128Symbols.Decode(barcode);
        Assert.Equal([105, 102, 1, 9, 52, 12, 34, 54, 32, 13, 17, 25, 1, 1, 10, 100, 33, 34, 35, 17, 99, 23], codewords[..^2]);
        Code128Symbols.AssertValidChecksum(codewords);
    }

    [Fact]
    public void CreateGs1128_VariableLengthElement_IsFollowedByFnc1()
    {
        var barcode = Barcode.CreateGs1128(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123"), new Gs1Element("17", "250101"));

        // Code set C continues over the FNC1 separator, which every code set holds
        var codewords = Code128Symbols.Decode(barcode);
        Assert.Equal([105, 102, 1, 9, 52, 12, 34, 54, 32, 13, 10, 100, 33, 34, 35, 17, 99, 23, 102, 17, 25, 1, 1], codewords[..^2]);
        Code128Symbols.AssertValidChecksum(codewords);
        Assert.Equal("\u00F1010952123454321310ABC123\u00F117250101", Code128Symbols.Interpret(codewords));
        Assert.Equal("(01)09521234543213(10)ABC123(17)250101", barcode.Text);
    }

    [Theory]
    [InlineData(new[] { "00", "123456789012345675" }, "\u00F100123456789012345675")]
    [InlineData(new[] { "3103", "000123", "41", "x" }, null)]
    [InlineData(new[] { "3103", "000123", "410", "1234567890123" }, "\u00F131030001234101234567890123")] // two predefined lengths: no separator
    [InlineData(new[] { "21", "A(1)", "22", "b-2" }, "\u00F121A(1)\u00F122b-2")] // parentheses are data
    [InlineData(new[] { "8200", "http://example.com" }, "\u00F18200http://example.com")]
    [InlineData(new[] { "10", "1234", "21", "5678" }, "\u00F1101234\u00F1215678")]
    public void CreateGs1128_EncodesTheElementStrings(string[] parts, string? expected)
    {
        if (expected is null)
        {
            Assert.Throws<ArgumentException>(() => CreateGs1128(parts));
            return;
        }

        var codewords = Code128Symbols.Decode(CreateGs1128(parts));
        Code128Symbols.AssertValidChecksum(codewords);
        Assert.Equal(expected, Code128Symbols.Interpret(codewords));

        static Barcode CreateGs1128(string[] parts) => Barcode.CreateGs1128([.. parts.Chunk(2).Select(part => new Gs1Element(part[0], part[1]))]);
    }

    [Theory]
    [InlineData("1", "123")]
    [InlineData("12345", "123")]
    [InlineData("0A", "123")]
    [InlineData("310", "000123")] // 31nn has 4 digits
    [InlineData("4100", "1234567890123")] // 41n has 3 digits
    public void Gs1Element_InvalidApplicationIdentifier_ThrowsArgumentException(string applicationIdentifier, string value)
    {
        Assert.Throws<ArgumentException>(nameof(applicationIdentifier), () => new Gs1Element(applicationIdentifier, value));
    }

    [Theory]
    [InlineData("10", "")]
    [InlineData("10", "AB C")] // space is not in character set 82
    [InlineData("10", "AB#")]
    [InlineData("10", "AB\u001d")]
    [InlineData("10", "caf\u00e9")]
    [InlineData("01", "0952123454321")] // 13 digits instead of 14
    [InlineData("01", "095212345432130")]
    [InlineData("17", "25010A")]
    public void Gs1Element_InvalidValue_ThrowsArgumentException(string applicationIdentifier, string value)
    {
        Assert.Throws<ArgumentException>(nameof(value), () => new Gs1Element(applicationIdentifier, value));
    }

    [Fact]
    public void CreateGs1128_InvalidElements_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>("elements", () => Barcode.CreateGs1128());
        Assert.Throws<ArgumentException>("elements", () => Barcode.CreateGs1128([null!]));

        // 48 data characters at most, application identifiers and separators included
        var maximum = Barcode.CreateGs1128(new Gs1Element("10", new string('A', 20)), new Gs1Element("21", new string('B', 23)));
        Assert.Equal(BarcodeType.Gs1128, maximum.Type);
        Assert.Throws<ArgumentException>("elements", () => Barcode.CreateGs1128(new Gs1Element("10", new string('A', 20)), new Gs1Element("21", new string('B', 24))));
    }

    [Fact]
    public void CreateCode128_ElementStrings_AreNotGs1128()
    {
        var codewords = Code128Symbols.Decode(Barcode.CreateCode128("(01)09521234543213"));

        Assert.DoesNotContain(102, codewords);
        Assert.Equal("(01)09521234543213", Code128Symbols.Interpret(codewords));
    }

    [Fact]
    public void Documentation_Decode()
    {
        #region BarcodeDecoder_Decode
        var barcode = Barcode.CreateCode128("SKU-123456");

        var result = BarcodeDecoder.Decode(barcode);

        Assert.Equal((BarcodeType.Code128, "SKU-123456"), (result.Type, result.Text));
        #endregion
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void FindBest_MatchesTheClosestPatternOfAllPatterns()
    {
        // Runs near the patterns, with noise: the sets of candidate patterns must keep the result of testing each pattern
        var patterns = new Internal.Linear.PatternSet([.. Internal.Linear.Code128Encoder.Patterns.Take(106).Select(Internal.Linear.RunPatterns.FromDigits)]);
        var random = new Random(42);
        var matches = 0;
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            var runs = new int[60];
            for (var i = 0; i < runs.Length; i += 6)
            {
                var pattern = patterns[random.Next(patterns.Length)];
                for (var j = 0; j < 6; j++)
                {
                    runs[i + j] = Math.Max(1, (pattern[j] * 8) + random.Next(-6, 7));
                }
            }

            var line = new Internal.Linear.ScanLine(runs);
            for (var start = 0; start + 6 <= line.Count; start++)
            {
                var expected = FindBestReference(line, start, patterns);
                Assert.Equal(expected, Internal.Linear.RunPatterns.FindBest(line, start, patterns, 11));
                if (expected >= 0)
                {
                    matches++;
                }
            }
        }

        Assert.True(matches > 1000);

        static int FindBestReference(Internal.Linear.ScanLine line, int start, Internal.Linear.PatternSet patterns)
        {
            var scale = 11 / line.GetWidth(start, 6);
            var best = -1;
            var bestError = double.MaxValue;
            for (var p = 0; p < patterns.Length; p++)
            {
                var error = 0.0;
                var isClose = true;
                for (var i = 0; i < 6 && isClose; i++)
                {
                    var deviation = (line.Runs[start + i] * scale) - patterns[p][i];
                    isClose = Math.Abs(deviation) <= 0.75;
                    error += deviation * deviation;
                }

                if (isClose && error < bestError)
                {
                    bestError = error;
                    best = p;
                }
            }

            return best;
        }
    }

    [Fact]
    public void Documentation_DecodeScanLines()
    {
        #region BarcodeDecoder_DecodeScanLines
        // A scan line: the widths of its light and dark runs, starting with a light run, here 3 pixels per module
        var barcode = Barcode.CreateEan13("590123412345");
        var runs = new List<int> { 30 };
        for (var column = 0; column < barcode.Width; column++)
        {
            if (barcode[0, column] != (runs.Count % 2 == 0))
            {
                runs.Add(0);
            }

            runs[^1] += 3;
        }

        // The quiet zone after the last bar
        runs.Add(30);

        var results = BarcodeDecoder.DecodeScanLines([runs.ToArray()]);

        var result = Assert.Single(results);
        Assert.Equal((BarcodeType.Ean13, "5901234123457"), (result.Type, result.Text));
        Assert.Equal((30, 30 + (95 * 3)), (result.Start, result.End));
        #endregion
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodeScanLines_Code128_DataBarInsideTheBarsIsNotRead(bool reversed)
    {
        // Read backward, characters of this symbol make a GS1 DataBar symbol whose checksum matches (fuzz regression)
        const string Text = " B\t\0\t\ta\0\u001B\ta\0\u001B\u0011\u0011\tb\0\0c;";
        var barcode = Barcode.CreateCode128(Text);
        var runs = new List<int> { 20 };
        for (var column = 0; column < barcode.Width; column++)
        {
            if (barcode[0, column] != (runs.Count % 2 == 0))
            {
                runs.Add(0);
            }

            runs[^1] += 2;
        }

        runs.Add(20);
        if (reversed)
        {
            runs.Reverse();
        }

        var results = BarcodeDecoder.DecodeScanLines([runs.ToArray(), runs.ToArray()]);

        var result = Assert.Single(results);
        Assert.Equal((BarcodeType.Code128, Text), (result.Type, result.Text));
    }

    [Theory]
    [InlineData("HELLO")]
    [InlineData("hello world")]
    [InlineData("12345678")]
    [InlineData("SKU-123456")]
    [InlineData("A\nB")]
    [InlineData("\u0000\u0001ABC123456\u001f")]
    [InlineData("ab\t\n\rcd 0123456789 XYZ")]
    [InlineData("1")]
    public void Decode_Code128(string data)
    {
        data = System.Text.RegularExpressions.Regex.Unescape(data);
        var result = BarcodeDecoder.Decode(Barcode.CreateCode128(data));
        Assert.Equal((BarcodeType.Code128, data), (result.Type, result.Text));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Decode_Code128_RandomAscii()
    {
        var random = new Random(77);
        for (var i = 0; i < 500; i++)
        {
            var data = string.Concat(Enumerable.Range(0, random.Next(1, 30)).Select(_ => (char)random.Next(0, 128)));
            Assert.Equal(data, BarcodeDecoder.Decode(Barcode.CreateCode128(data)).Text);
        }
    }

    [Fact]
    public void Decode_Gs1128()
    {
        var barcode = Barcode.CreateGs1128(new Gs1Element("01", "09521234543213"), new Gs1Element("17", "250101"), new Gs1Element("10", "ABC123"), new Gs1Element("21", "XYZ"));
        var result = BarcodeDecoder.Decode(barcode);
        Assert.Equal((BarcodeType.Gs1128, barcode.Text), (result.Type, result.Text));
    }
}
