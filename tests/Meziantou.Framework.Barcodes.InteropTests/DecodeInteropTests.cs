using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Barcodes;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.VectorGraphics;
using Meziantou.Framework.VectorGraphics;

namespace Meziantou.Framework.Barcodes.InteropTests;

/// <summary>
/// Decodes the images of the library with two independent readers: ZXingReader reads every type, zbarimg every type
/// except Micro QR and rMQR. The images come from <c>ToImage</c>, at scale 1 and 2, and from the canvas drawing, with
/// fractional sizes, transforms and gradient brushes.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
public sealed class DecodeInteropTests
{
    private const int RandomPayloadsPerType = 40;

    public static TheoryData<string> DrawingVariants() => ["ToImage", "ToImageScaled", "Canvas", "CanvasFractional", "CanvasGradient", "CanvasRotated"];

    [Theory]
    [MemberData(nameof(DrawingVariants))]
    public async Task QRCodes_AreDecoded(string variant)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, QRCode QRCode, string Data)>();
        foreach (var (qr, data) in GetSampleQRCodes())
        {
            var path = directory.FullPath / $"qr-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, RenderQRCode(qr, variant), XunitCancellationToken);
            cases.Add((path, qr, data));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, qr, data) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: $"{qr.Type} {qr.ErrorCorrectionLevel} {Escape(data)}");
            Assert.Equal(data, result.Text);
            Assert.Equal(qr.ErrorCorrectionLevel.ToString(), result.ErrorCorrectionLevel);

            if (qr.Type is QRCodeType.Standard)
            {
                Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(path));
            }
        }
    }

    [Theory]
    [MemberData(nameof(DrawingVariants))]
    public async Task QRCodesWithLogo_AreDecoded(string variant)
    {
        // At each level, a large logo the level accepts on the modules it clears in every variant (fractional sizes clear
        // the modules the logo partly covers), then one with a backdrop
        using var logoImage = new Image<Rgba32>(32, 32, Colors.White);
        logoImage.Draw(canvas => canvas.FillCircle(new SolidBrush(new Rgba32(0x25, 0x63, 0xeb)), new PointD(16, 16), 14));
        var logo = PngRendering.Encode(logoImage);
        var data = new string('a', 120);
        (ErrorCorrectionLevel Level, int SizePercent, int Margin, bool Backdrop)[] logos =
        [
            (ErrorCorrectionLevel.L, 10, 0, false),
            (ErrorCorrectionLevel.M, 20, 1, false),
            (ErrorCorrectionLevel.Q, 25, 1, false),
            (ErrorCorrectionLevel.H, 30, 1, false),
            (ErrorCorrectionLevel.H, 20, 1, true),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, ErrorCorrectionLevel Level)>();
        foreach (var (level, sizePercent, margin, backdrop) in logos)
        {
            var path = directory.FullPath / $"qr-logo-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            var barcodeLogo = new BarcodeLogo(logo) { SizePercent = sizePercent, MarginModules = margin, BackdropPaint = backdrop ? (ScenePaint)new SceneColor(0xf0, 0xf0, 0xf0) : null, BackdropCornerRadius = backdrop ? 1.5 : 0 };
            await File.WriteAllBytesAsync(path, RenderQRCode(QRCode.Create(data, level), variant, barcodeLogo), XunitCancellationToken);
            cases.Add((path, level));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, level) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: $"{level} {path}");
            Assert.Equal(data, result.Text);
            Assert.Equal(level.ToString(), result.ErrorCorrectionLevel);
            Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(path));
        }
    }

    [Theory]
    [MemberData(nameof(DrawingVariants))]
    public async Task Barcodes_AreDecoded(string variant)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, Barcode Barcode)>();
        foreach (var barcode in GetSampleBarcodes())
        {
            var path = directory.FullPath / $"barcode-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, RenderBarcode(barcode, variant), XunitCancellationToken);
            cases.Add((path, barcode));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, barcode) in cases)
        {
            var (main, addOn) = SplitAddOn(barcode);
            var found = results.Where(result => result.FilePath == path).Select(result => result.Text).ToList();
            Assert.Contains(GetExpectedZXingText(barcode.Type, main, addOn), found);

            var zbar = await tools.ReadWithZBarAsync(path);
            Assert.Contains(GetZBarText(barcode.Type, main), zbar);
        }
    }

    [Theory]
    [InlineData(QRCodeType.Standard)]
    [InlineData(QRCodeType.MicroQR)]
    [InlineData(QRCodeType.RMQR)]
    public async Task RandomQRCodePayloads_AreDecoded(QRCodeType type)
    {
        var tools = await BarcodeTools.GetAsync();
        var random = new Random(20261025 + (int)type);
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data, ErrorCorrectionLevel Level)>();
        while (cases.Count < RandomPayloadsPerType)
        {
            var data = CreateRandomText(random, type switch { QRCodeType.MicroQR => 8, QRCodeType.RMQR => 40, _ => 300 });
            var level = type switch
            {
                QRCodeType.MicroQR => random.Next(2) == 0 ? ErrorCorrectionLevel.L : ErrorCorrectionLevel.M,
                QRCodeType.RMQR => random.Next(2) == 0 ? ErrorCorrectionLevel.M : ErrorCorrectionLevel.H,
                _ => (ErrorCorrectionLevel)random.Next(4),
            };

            QRCode qr;
            try
            {
                qr = type switch
                {
                    QRCodeType.MicroQR => QRCode.CreateMicroQR(data, level),
                    QRCodeType.RMQR => QRCode.CreateRMQR(data, level),
                    _ => QRCode.Create(data, level),
                };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // The data does not fit (or Micro QR cannot encode a character): another payload is drawn
                continue;
            }

            var path = directory.FullPath / $"random-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
            cases.Add((path, data, qr.ErrorCorrectionLevel));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data, level) in cases)
        {
            var result = results.SingleOrDefault(result => result.FilePath == path);
            Assert.NotNull(result);
            Assert.Equal(data, result.Text, message: $"{type} {level} {Escape(data)}");
        }
    }

    [Theory]
    [InlineData(QRCodeType.Standard)]
    [InlineData(QRCodeType.MicroQR)]
    [InlineData(QRCodeType.RMQR)]
    public async Task AmbiguousShiftJisCharacters_AreDecoded(QRCodeType type)
    {
        // Pairs of characters that share a Shift JIS code, through a best-fit mapping of the encoder or because the
        // JIS X 0208 table and code page 932 decode the code differently
        string[] values = ["\u00A2", "\uFFE0", "\u00A3", "\uFFE1", "\u00AC", "\uFFE2", "\u301C", "\uFF5E", "\u2016", "\u2225", "\u2212", "\uFF0D", "\u2014", "\u2015", "\uFF3C", "\u00A2\u00A3\u00AC", "\uFFE0\uFFE1\uFFE2"];
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        foreach (var data in values)
        {
            var qr = type switch
            {
                QRCodeType.MicroQR => QRCode.CreateMicroQR(data, ErrorCorrectionLevel.L),
                QRCodeType.RMQR => QRCode.CreateRMQR(data, ErrorCorrectionLevel.M),
                _ => QRCode.Create(data, ErrorCorrectionLevel.M),
            };

            var path = directory.FullPath / $"sjis-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 4 }), XunitCancellationToken);
            cases.Add((path, data));
        }

        // zbarimg guesses the encoding of byte mode, and takes a few UTF-8 bytes for Shift JIS: ECI removes the guess
        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: Escape(data));
            Assert.Equal(data, result.Text, message: Escape(data));
        }
    }

    [Fact]
    public async Task MixedModeQRCodes_AreDecoded()
    {
        (string Data, ErrorCorrectionLevel Level)[] values =
        [
            ("a" + new string('1', 300), ErrorCorrectionLevel.L),
            ("a" + new string('7', 7080), ErrorCorrectionLevel.L),
            ("Order 1234567890123456789012345678901234567890, ROOM 42, ok", ErrorCorrectionLevel.M),
            ("漢字テスト abc 12345678901234567890 ABCDEFGHIJ 漢字", ErrorCorrectionLevel.Q),
            ("Café 2026-11-01 1234567890123456789012345678901234567890 ÉÀ", ErrorCorrectionLevel.H), // one byte segment without ECI
            ("https://example.com/PRODUCT/12345678901234567890?ref=ABCDEFGHIJKLMNOPQRSTUVWXYZ", ErrorCorrectionLevel.L),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        foreach (var (data, level) in values)
        {
            var path = directory.FullPath / $"mixed-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, QRCode.Create(data, level).ToPngBytes(new QRCodeRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
            cases.Add((path, data));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: Escape(data));
            Assert.Equal(data, result.Text, message: Escape(data));
            Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(path));
        }
    }

    [Fact]
    public async Task EciQRCodes_AreDecoded()
    {
        // Short sequences that zbarimg guesses as another encoding without ECI ("¢" is EUC-JP 瞽), accented and non-Latin
        // texts, kanji (UTF-8 with ECI, not Kanji mode), and mixed modes
        string[] values =
        [
            "\u00A2",
            "\uFFE0",
            "é",
            "Café 2026-11-01 1234567890123456789012345678901234567890 ÉÀ",
            "Ελληνικά, кириллица, עברית, العربية",
            "漢字テスト abc 12345678901234567890",
            "😀 0123456789012345678901234567890123456789 😀",
            "a" + new string('1', 300),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        var options = new QRCodeOptions { EciAssignmentNumber = QRCodeOptions.Utf8EciAssignmentNumber };
        foreach (var data in values)
        {
            var path = directory.FullPath / $"eci-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, QRCode.Create(data, ErrorCorrectionLevel.M, options).ToPngBytes(new QRCodeRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
            cases.Add((path, data));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: Escape(data));
            Assert.Equal(data, result.Text, message: Escape(data));
            Assert.True(result.HasEci, message: Escape(data));
            Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(path));
        }
    }

    [Fact]
    public async Task BinaryEciQRCode_IsDecodedWithTheDeclaredEncoding()
    {
        // 0xE9 is é in ISO-8859-1 (ECI 3), and invalid UTF-8
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "latin1.png";
        await File.WriteAllBytesAsync(path, QRCode.Create([0x63, 0x61, 0x66, 0xE9], ErrorCorrectionLevel.M, new QRCodeOptions { EciAssignmentNumber = 3 }).ToPngBytes(new QRCodeRenderOptions { ModuleSize = 3 }), XunitCancellationToken);

        var result = Assert.Single(await tools.ReadWithZXingAsync([path]));
        Assert.Equal("café", result.Text);
        Assert.True(result.HasEci);
        Assert.Equal(["QR-Code:café"], await tools.ReadWithZBarAsync(path));
    }

    [Fact]
    public async Task MixedModeSmallQRCodes_AreDecoded()
    {
        (QRCodeType Type, string Data, ErrorCorrectionLevel Level)[] values =
        [
            (QRCodeType.MicroQR, "abc12345678", ErrorCorrectionLevel.L),
            (QRCodeType.MicroQR, "ab12345678901234567890", ErrorCorrectionLevel.L),
            (QRCodeType.MicroQR, "HELLO 123456789012", ErrorCorrectionLevel.M),
            (QRCodeType.MicroQR, "漢字12345678", ErrorCorrectionLevel.L),
            (QRCodeType.RMQR, "Order 12345678901234567890", ErrorCorrectionLevel.M),
            (QRCodeType.RMQR, "https://example.com/ITEM/1234567890123456789012345", ErrorCorrectionLevel.M),
            (QRCodeType.RMQR, "漢字テスト abc 12345678901234567890 ABCDEFGHIJ", ErrorCorrectionLevel.H),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        foreach (var (type, data, level) in values)
        {
            var qr = type is QRCodeType.MicroQR ? QRCode.CreateMicroQR(data, level) : QRCode.CreateRMQR(data, level);
            var path = directory.FullPath / $"small-mixed-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 4 }), XunitCancellationToken);
            cases.Add((path, data));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: Escape(data));
            Assert.Equal(data, result.Text, message: Escape(data));
        }
    }

    [Fact]
    public async Task SegmentQRCodes_AreDecoded()
    {
        (QRCode QRCode, string Data, bool ZBar)[] values =
        [
            (QRCode.Create([QRCodeSegment.CreateAlphanumeric("ORDER "), QRCodeSegment.CreateNumeric("0123456789"), QRCodeSegment.CreateByte("/item"), QRCodeSegment.CreateKanji("漢字")]), "ORDER 0123456789/item漢字", true),
            (QRCode.Create([QRCodeSegment.CreateEci(QRCodeOptions.Utf8EciAssignmentNumber), QRCodeSegment.CreateByte("Café "), QRCodeSegment.CreateNumeric("20261110")]), "Café 20261110", true),
            (QRCode.Create([QRCodeSegment.CreateByte([0x63, 0x61, 0x66, 0xE9]), QRCodeSegment.CreateNumeric("42")], ErrorCorrectionLevel.Q, new QRCodeOptions { EciAssignmentNumber = 3 }), "café42", true),
            (QRCode.Create([QRCodeSegment.CreateEci(3), QRCodeSegment.CreateByte([0xE9]), QRCodeSegment.CreateEci(QRCodeOptions.Utf8EciAssignmentNumber), QRCodeSegment.CreateByte("€")]), "é€", false),
            (QRCode.CreateMicroQR([QRCodeSegment.CreateNumeric("12345")]), "12345", false),
            (QRCode.CreateMicroQR([QRCodeSegment.CreateAlphanumeric("AB"), QRCodeSegment.CreateNumeric("1234")], ErrorCorrectionLevel.M), "AB1234", false),
            (QRCode.CreateMicroQR([QRCodeSegment.CreateByte("ab"), QRCodeSegment.CreateKanji("漢"), QRCodeSegment.CreateNumeric("123456")]), "ab漢123456", false),
            (QRCode.CreateRMQR("héllo 漢字 12345678901234567890", ErrorCorrectionLevel.M, new RMQRCodeOptions { EciAssignmentNumber = QRCodeOptions.Utf8EciAssignmentNumber }), "héllo 漢字 12345678901234567890", false),
            (QRCode.CreateRMQR([QRCodeSegment.CreateEci(3), QRCodeSegment.CreateByte([0x63, 0x61, 0x66, 0xE9]), QRCodeSegment.CreateNumeric("42")], ErrorCorrectionLevel.H), "café42", false),
            (QRCode.CreateRMQR([QRCodeSegment.CreateNumeric("12"), QRCodeSegment.CreateEci(7), QRCodeSegment.CreateByte([0xBA, 0xD8])]), "12Ки", false),
            (QRCode.CreateRMQR([QRCodeSegment.CreateByte("item "), QRCodeSegment.CreateNumeric("12345678901234567890"), QRCodeSegment.CreateAlphanumeric(" OK")]), "item 12345678901234567890 OK", false),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data, bool ZBar)>();
        foreach (var (qr, data, zbar) in values)
        {
            var path = directory.FullPath / $"segments-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 4 }), XunitCancellationToken);
            cases.Add((path, data, zbar));
        }

        // zbarimg reads no Micro QR or rMQR code, and switches encodings between ECI designators of one symbol
        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data, zbar) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: Escape(data));
            Assert.Equal(data, result.Text, message: Escape(data));
            if (zbar)
            {
                Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(path));
            }
        }
    }

    [Fact]
    public async Task StructuredAppendQRCodes_AreDecoded()
    {
        var latin1 = new byte[300];
        for (var i = 0; i < latin1.Length; i++)
        {
            latin1[i] = (byte)(0x41 + (i % 26) + (i % 3 is 0 ? 0x80 : 0));
        }

        (IReadOnlyList<QRCode> Symbols, string Data)[] values =
        [
            (QRCode.CreateStructuredAppend("HELLO"), "HELLO"),
            (QRCode.CreateStructuredAppend(string.Join(' ', Enumerable.Repeat("Lorem ipsum dolor sit amet 0123456789", 10)), ErrorCorrectionLevel.M, new QRCodeOptions { MaximumVersion = 5 }), string.Join(' ', Enumerable.Repeat("Lorem ipsum dolor sit amet 0123456789", 10))),
            (QRCode.CreateStructuredAppend("漢字のテスト 12345678901234567890 ABCDEF 漢字のテスト 漢字のテスト", ErrorCorrectionLevel.L, new QRCodeOptions { MaximumVersion = 1 }), "漢字のテスト 12345678901234567890 ABCDEF 漢字のテスト 漢字のテスト"),
            (QRCode.CreateStructuredAppend("Café crème brûlée 😀 à la française, s'il vous plaît", ErrorCorrectionLevel.M, new QRCodeOptions { MaximumVersion = 2, EciAssignmentNumber = QRCodeOptions.Utf8EciAssignmentNumber }), "Café crème brûlée 😀 à la française, s'il vous plaît"),
            (QRCode.CreateStructuredAppend(latin1, ErrorCorrectionLevel.H, new QRCodeOptions { MaximumVersion = 4, EciAssignmentNumber = 3 }), Encoding.Latin1.GetString(latin1)),
            (QRCode.CreateStructuredAppend([QRCodeSegment.CreateAlphanumeric("PART LIST "), QRCodeSegment.CreateNumeric(new string('7', 120)), QRCodeSegment.CreateEci(QRCodeOptions.Utf8EciAssignmentNumber), QRCodeSegment.CreateByte(" end ✓")], ErrorCorrectionLevel.M, new QRCodeOptions { MaximumVersion = 1 }), "PART LIST " + new string('7', 120) + " end ✓"),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        foreach (var (symbols, data) in values)
        {
            Assert.InRange(symbols.Count, 1, 16);

            // zbarimg trims the text it prints
            Assert.Equal(data.Trim(), data);

            // ZXingReader reads each symbol, then puts the sequence back together when it reads all of them
            var paths = new List<string>();
            foreach (var symbol in symbols)
            {
                var path = directory.FullPath / $"sequence-{paths.Count.ToString(CultureInfo.InvariantCulture)}.png";
                await File.WriteAllBytesAsync(path, symbol.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 4 }), XunitCancellationToken);
                paths.Add(path);
            }

            var results = await tools.ReadWithZXingAsync(paths);
            var parts = paths.Select(path => results.First(result => result.FilePath == path).Text);
            Assert.Equal(data, string.Concat(parts), message: Escape(data));
            Assert.Contains(data, results.Select(result => result.Text));

            // zbarimg reads a sequence only when all of its symbols are in the image
            var imagePath = directory.FullPath / "sequence.png";
            await File.WriteAllBytesAsync(imagePath, RenderQRCodes(symbols), XunitCancellationToken);
            Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(imagePath));
        }
    }

    [Fact]
    public async Task MacroPdf417_AreDecoded()
    {
        var options = new Pdf417Options { Columns = 5, MaximumRows = 25 };
        var macroOptions = new MacroPdf417Options { FileId = "123045678", FileName = "report.txt", Timestamp = DateTimeOffset.UnixEpoch.AddDays(20000), Sender = "Jane", Addressee = "John" };
        var lorem = string.Join(' ', Enumerable.Repeat("Lorem ipsum dolor sit amet 0123456789", 10));
        var multilingual = string.Join(' ', Enumerable.Repeat("漢字のテスト 12345678901234567890 Café 😀", 10));
        (IReadOnlyList<Barcode2D> Symbols, string Data)[] values =
        [
            (Barcode2D.CreateMacroPdf417("HELLO"), "HELLO"),
            (Barcode2D.CreateMacroPdf417(lorem, options, macroOptions), lorem),
            (Barcode2D.CreateMacroPdf417(multilingual, options), multilingual),
            (Barcode2D.CreateMacroPdf417(lorem, new Pdf417Options { MaximumRows = 10, SecurityLevel = 5 }, macroOptions), lorem),
        ];

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        foreach (var (symbols, data) in values)
        {
            // ZXingReader reads each symbol, then puts the sequence back together when it reads all of them
            var paths = new List<string>();
            foreach (var symbol in symbols)
            {
                var path = directory.FullPath / $"sequence-{paths.Count.ToString(CultureInfo.InvariantCulture)}.png";
                await File.WriteAllBytesAsync(path, symbol.ToPngBytes(new Barcode2DRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
                paths.Add(path);
            }

            var results = await tools.ReadWithZXingAsync(paths);
            var parts = paths.Select(path => results.First(result => result.FilePath == path).Text);
            Assert.Equal(data, string.Concat(parts), message: Escape(data));
            Assert.Contains(data, results.Select(result => result.Text));
        }
    }

    [Fact]
    public async Task SizeConstrainedQRCodes_AreDecoded()
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, QRCode QRCode, string Data, string Version)>();
        void Add(QRCode qr, string data, string version)
        {
            cases.Add((directory.FullPath / $"size-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png", qr, data, version));
        }

        foreach (var version in new[] { 1, 2, 7, 15, 26, 27, 40 })
        {
            Add(QRCode.Create("Fixed 123", ErrorCorrectionLevel.Q, new QRCodeOptions { MinimumVersion = version, MaximumVersion = version }), "Fixed 123", version.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var version in new[] { 2, 3, 4 })
        {
            Add(QRCode.CreateMicroQR("12", ErrorCorrectionLevel.M, new MicroQRCodeOptions { MinimumVersion = version, MaximumVersion = version }), "12", "M" + version.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var (height, width) in new[] { (7, 43), (9, 139), (11, 27), (13, 77), (17, 99) })
        {
            Add(QRCode.CreateRMQR("12", ErrorCorrectionLevel.H, new RMQRCodeOptions { Height = height, Width = width }), "12", "R" + height.ToString(CultureInfo.InvariantCulture) + "x" + width.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var (path, qr, _, _) in cases)
        {
            await File.WriteAllBytesAsync(path, qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, _, data, version) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path, message: version);
            Assert.Equal(data, result.Text, message: version);
            Assert.Equal(version, result.Version);
        }
    }

    [Fact]
    public async Task KanjiModeCharacters_AreDecoded()
    {
        // Every character of JIS X 0208 that the readers decode the same way (zbarimg decodes 0x815C as U+2014 and code page
        // 932 as U+2015, the JIS X 0208 table and code page 932 differ on the other excluded codes): chunks of 1,500
        // characters only fit in a version 40 symbol in Kanji mode (their UTF-8 bytes would not)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var shiftJis = Encoding.GetEncoding("shift_jis", EncoderFallback.ExceptionFallback, new DecoderReplacementFallback(""));
        var characters = new StringBuilder();
        for (var lead = 0x81; lead <= 0xEA; lead++)
        {
            for (var trail = 0x40; trail <= 0xFC; trail++)
            {
                var code = (lead << 8) | trail;
                var row = ((lead - (lead <= 0x9F ? 0x81 : 0xC1)) * 2) + (trail >= 0x9F ? 2 : 1);
                if (lead is > 0x9F and < 0xE0 || trail is 0x7F || row is (> 8 and < 16) or > 84 || code is 0x815C or 0x815F or 0x8160 or 0x8161 or 0x817C or 0x8191 or 0x8192 or 0x81CA)
                    continue;

                var decoded = shiftJis.GetString([(byte)lead, (byte)trail]);
                if (decoded.Length is 1)
                {
                    characters.Append(decoded);
                }
            }
        }

        var text = characters.ToString();
        Assert.HasCount(6879 - 8, text); // JIS X 0208-1990 has 6,879 characters

        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        for (var i = 0; i < text.Length; i += 1500)
        {
            var data = text.Substring(i, Math.Min(1500, text.Length - i));
            var path = directory.FullPath / $"kanji-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, QRCode.Create(data, ErrorCorrectionLevel.L).ToPngBytes(new QRCodeRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
            cases.Add((path, data));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            var result = Assert.Single(results, result => result.FilePath == path);
            Assert.Equal(data, result.Text);
            Assert.Equal(["QR-Code:" + data], await tools.ReadWithZBarAsync(path));
        }
    }

    [Fact]
    public async Task RandomBarcodePayloads_AreDecoded()
    {
        var tools = await BarcodeTools.GetAsync();
        var random = new Random(20261025);
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, Barcode Barcode)>();
        foreach (var type in Enum.GetValues<BarcodeType>())
        {
            for (var i = 0; i < RandomPayloadsPerType / 4; i++)
            {
                var barcode = CreateRandomBarcode(random, type);
                var path = directory.FullPath / $"random-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
                await File.WriteAllBytesAsync(path, barcode.ToPngBytes(new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 40 }), XunitCancellationToken);
                cases.Add((path, barcode));
            }
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, barcode) in cases)
        {
            var (main, addOn) = SplitAddOn(barcode);
            var expected = GetExpectedZXingText(barcode.Type, main, addOn);
            var found = results.Where(result => result.FilePath == path).Select(result => IsGs1(barcode.Type) ? result.HumanReadableText : result.Text).ToList();
            Assert.Contains(expected, found);
        }
    }

    // A reader reports a GS1-128 symbol with the symbology identifier ]C1, and its FNC1 separators as GS (U+001D)
    [Theory]
    [MemberData(nameof(DrawingVariants))]
    public async Task Gs1128_IsReadAsGs1(string variant)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        (Barcode Barcode, string Data)[] samples =
        [
            (Barcode.CreateGs1128(new Gs1Element("01", "09521234543213"), new Gs1Element("17", "250101"), new Gs1Element("10", "ABC123")), "01095212345432131725010110ABC123"),
            (Barcode.CreateGs1128(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123"), new Gs1Element("21", "XY")), "010952123454321310ABC123\u001D21XY"),
            (Barcode.CreateGs1128(new Gs1Element("00", "123456789012345675")), "00123456789012345675"),
            (Barcode.CreateGs1128(new Gs1Element("10", "1234"), new Gs1Element("21", "5678"), new Gs1Element("3103", "000123")), "101234\u001D215678\u001D3103000123"),
        ];

        foreach (var (barcode, data) in samples)
        {
            var path = directory.FullPath / "gs1.png";
            await File.WriteAllBytesAsync(path, RenderBarcode(barcode, variant), XunitCancellationToken);

            var result = Assert.Single(await tools.ReadWithZXingAsync([path]));
            Assert.Equal("]C1", result.SymbologyIdentifier);
            Assert.Equal("GS1", result.ContentType);
            Assert.Equal(data, result.Text);
            Assert.Equal(barcode.Text, result.HumanReadableText);

            Assert.Equal(["CODE-128:" + data], await tools.ReadWithZBarAsync(path));
        }
    }

    // A reader reports a GS1 DataBar symbol with the symbology identifier ]e0, and its FNC1 separators as GS (U+001D)
    [Theory]
    [MemberData(nameof(DrawingVariants))]
    public async Task Gs1DataBar_IsReadAsGs1(string variant)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        Gs1Element[] elements = [new("01", "09501101530003"), new("17", "250101"), new("10", "ABC123"), new("21", "XY")];
        (Barcode Barcode, string Format, string Data)[] samples =
        [
            (Barcode.CreateGs1DataBar("0950110153000"), "DataBar Omni", "0109501101530003"),
            (Barcode.CreateGs1DataBarStacked("0950110153000"), "DataBar Stacked", "0109501101530003"),
            (Barcode.CreateGs1DataBarStackedOmnidirectional("2997220033224"), "DataBar Stacked", "0129972200332241"),
            (Barcode.CreateGs1DataBarLimited("1501234567890"), "DataBar Limited", "0115012345678907"),
            (Barcode.CreateGs1DataBarExpanded(elements), "DataBar Expanded", "01095011015300031725010110ABC123\u001D21XY"),
            (Barcode.CreateGs1DataBarExpanded(new Gs1Element("01", "98898765432106"), new Gs1Element("3202", "012345"), new Gs1Element("15", "991231")), "DataBar Expanded", "0198898765432106320201234515991231"),
            (Barcode.CreateGs1DataBarExpandedStacked(4, elements), "DataBar Expanded Stacked", "01095011015300031725010110ABC123\u001D21XY"),
            (Barcode.CreateGs1DataBarExpandedStacked(6, elements), "DataBar Expanded Stacked", "01095011015300031725010110ABC123\u001D21XY"),
        ];

        foreach (var (barcode, format, data) in samples)
        {
            var path = directory.FullPath / "databar.png";
            await File.WriteAllBytesAsync(path, RenderBarcode(barcode, variant), XunitCancellationToken);

            var result = Assert.Single(await tools.ReadWithZXingAsync([path]));
            Assert.Equal(format, result.Format);
            Assert.Equal("]e0", result.SymbologyIdentifier);
            Assert.Equal("GS1", result.ContentType);
            Assert.Equal(data, result.Text);
            Assert.Equal(barcode.Text, result.HumanReadableText);
        }
    }

    [Fact]
    public async Task Code128_IsNotReadAsGs1()
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "code128.png";
        await File.WriteAllBytesAsync(path, Barcode.CreateCode128("0109521234543213").ToPngBytes(new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 60 }), XunitCancellationToken);

        var result = Assert.Single(await tools.ReadWithZXingAsync([path]));
        Assert.Equal("]C0", result.SymbologyIdentifier);
        Assert.Equal("0109521234543213", result.Text);
    }

    public static TheoryData<Barcode2DType, string> Barcode2DVariants()
    {
        var data = new TheoryData<Barcode2DType, string>();
        foreach (var type in Enum.GetValues<Barcode2DType>())
        {
            foreach (var variant in new[] { "ToImage", "ToImageScaled", "Canvas", "CanvasFractional", "CanvasGradient", "CanvasRotated" })
            {
                data.Add(type, variant);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Barcode2DVariants))]
    public async Task Barcode2D_AreDecoded(Barcode2DType type, string variant)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        foreach (var (barcode, data) in GetSampleBarcode2D(type))
        {
            Assert.Equal(type, barcode.Type);
            var path = directory.FullPath / $"2d-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, RenderBarcode2D(barcode, variant), XunitCancellationToken);
            cases.Add((path, data));
        }

        Assert.NotEmpty(cases);
        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            // ZXingReader can also see a linear barcode in the modules of a large symbol
            var result = Assert.Single(results, result => result.FilePath == path && result.Format == GetZXingFormat(type), message: $"{type} {Escape(data)}");
            Assert.Equal(data, result.Text, message: $"{type} {Escape(data)}");
        }
    }

    [Theory]
    [InlineData(Barcode2DType.DataMatrix)]
    [InlineData(Barcode2DType.Pdf417)]
    [InlineData(Barcode2DType.Aztec)]
    public async Task RandomBarcode2DPayloads_AreDecoded(Barcode2DType type)
    {
        var tools = await BarcodeTools.GetAsync();
        var random = new Random(20261108 + (int)type);
        await using var directory = TemporaryDirectory.Create();
        var cases = new List<(string Path, string Data)>();
        while (cases.Count < RandomPayloadsPerType)
        {
            var data = CreateRandomText(random, 300);
            Barcode2D barcode;
            try
            {
                barcode = type switch
                {
                    Barcode2DType.DataMatrix => Barcode2D.CreateDataMatrix(data),
                    Barcode2DType.Pdf417 => Barcode2D.CreatePdf417(data),
                    _ => Barcode2D.CreateAztec(data),
                };
            }
            catch (InvalidOperationException)
            {
                // The data does not fit: another payload is drawn
                continue;
            }

            var path = directory.FullPath / $"random-{cases.Count.ToString(CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(path, barcode.ToPngBytes(new Barcode2DRenderOptions { ModuleSize = 3 }), XunitCancellationToken);
            cases.Add((path, data));
        }

        var results = await tools.ReadWithZXingAsync([.. cases.Select(item => item.Path)]);
        foreach (var (path, data) in cases)
        {
            var result = results.SingleOrDefault(result => result.FilePath == path && result.Format == GetZXingFormat(type));
            Assert.NotNull(result, message: $"{type} {Escape(data)}");
            Assert.Equal(data, result.Text, message: $"{type} {Escape(data)}");
        }
    }

    // A reader reports a GS1 Data Matrix symbol with the symbology identifier ]d2, and its FNC1 separators as GS (U+001D)
    [Fact]
    public async Task Gs1DataMatrix_IsReadAsGs1()
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        (Barcode2D Barcode, string Data, string HumanReadableText)[] samples =
        [
            (Barcode2D.CreateGs1DataMatrix(new Gs1Element("01", "09521234543213"), new Gs1Element("17", "250101"), new Gs1Element("10", "ABC123")), "01095212345432131725010110ABC123", "(01)09521234543213(17)250101(10)ABC123"),
            (Barcode2D.CreateGs1DataMatrix(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123"), new Gs1Element("21", "XY")), "010952123454321310ABC123\u001D21XY", "(01)09521234543213(10)ABC123(21)XY"),
            (Barcode2D.CreateGs1DataMatrix([new Gs1Element("10", "1234"), new Gs1Element("21", "abc-def"), new Gs1Element("3103", "000123")], new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }), "101234\u001D21abc-def\u001D3103000123", "(10)1234(21)abc-def(3103)000123"),
        ];

        foreach (var (barcode, data, humanReadableText) in samples)
        {
            var path = directory.FullPath / "gs1-datamatrix.png";
            await File.WriteAllBytesAsync(path, barcode.ToPngBytes(new Barcode2DRenderOptions { ModuleSize = 4 }), XunitCancellationToken);

            var result = Assert.Single(await tools.ReadWithZXingAsync([path]), result => result.Format == "Data Matrix");
            Assert.Equal("]d2", result.SymbologyIdentifier);
            Assert.Equal("GS1", result.ContentType);
            Assert.Equal(data, result.Text);
            Assert.Equal(humanReadableText, result.HumanReadableText);
        }
    }

    // A reader reports a GS1 QR code with the symbology identifier ]Q3, and its FNC1 separators as GS (U+001D)
    [Fact]
    public async Task Gs1QRCode_IsReadAsGs1()
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        (QRCode QRCode, string Data, string HumanReadableText)[] samples =
        [
            (QRCode.CreateGs1(new Gs1Element("01", "09521234543213"), new Gs1Element("17", "250101"), new Gs1Element("10", "ABC123")), "01095212345432131725010110ABC123", "(01)09521234543213(17)250101(10)ABC123"),
            (QRCode.CreateGs1(new Gs1Element("10", "ABCDEF"), new Gs1Element("21", "GHIJKL")), "10ABCDEF\u001D21GHIJKL", "(10)ABCDEF(21)GHIJKL"),
            (QRCode.CreateGs1([new Gs1Element("10", "1234"), new Gs1Element("21", "abc-def"), new Gs1Element("3103", "000123")], ErrorCorrectionLevel.H), "101234\u001D21abc-def\u001D3103000123", "(10)1234(21)abc-def(3103)000123"),
            (QRCode.CreateGs1(new Gs1Element("10", "ABCDEF%GHIJKL"), new Gs1Element("21", "50%")), "10ABCDEF%GHIJKL\u001D2150%", "(10)ABCDEF%GHIJKL(21)50%"),
        ];

        foreach (var (qrCode, data, humanReadableText) in samples)
        {
            var path = directory.FullPath / "gs1-qrcode.png";
            await File.WriteAllBytesAsync(path, qrCode.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 4 }), XunitCancellationToken);

            var result = Assert.Single(await tools.ReadWithZXingAsync([path]));
            Assert.Equal("]Q3", result.SymbologyIdentifier);
            Assert.Equal("GS1", result.ContentType);
            Assert.Equal(data, result.Text);
            Assert.Equal(humanReadableText, result.HumanReadableText);
        }
    }

    [Fact]
    public async Task DataMatrix_IsNotReadAsGs1()
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "datamatrix.png";
        await File.WriteAllBytesAsync(path, Barcode2D.CreateDataMatrix("0109521234543213").ToPngBytes(), XunitCancellationToken);

        var result = Assert.Single(await tools.ReadWithZXingAsync([path]), result => result.Format == "Data Matrix");
        Assert.Equal("]d1", result.SymbologyIdentifier);
        Assert.Equal("0109521234543213", result.Text);
    }

    private static IEnumerable<(Barcode2D Barcode, string Data)> GetSampleBarcode2D(Barcode2DType type) => type switch
    {
        Barcode2DType.DataMatrix => GetSampleDataMatrixCodes(),
        Barcode2DType.Pdf417 => GetSamplePdf417Codes(),
        _ => GetSampleAztecCodes(),
    };

    private static IEnumerable<(Barcode2D Barcode, string Data)> GetSampleDataMatrixCodes()
    {
        // ASCII and digit pairs, C40, Text, X12, EDIFACT, Base 256, UTF-8 with ECI, rectangular and fixed sizes, several blocks
        string[] values =
        [
            "https://www.meziantou.net/", "0123456789012345678901234567890123456789", "HELLO WORLD 2026 DATA MATRIX", "hello world from a data matrix",
            "ABC>123*DEF\rXYZ>", ".A.C1.3.DATA.123DATA.123DATA", "\u00E9\u00E8\u00E0\u00FC\u00DF\u00FF\u0080\u00A9", "Ελληνικά, кириллица, 漢字 😀",
            "Mixed: abc ABC 123 *>\r @^_ \u00E9 \u0001\u007F",
        ];

        foreach (var value in values)
        {
            yield return (Barcode2D.CreateDataMatrix(value), value);
        }

        yield return (Barcode2D.CreateDataMatrix("RECTANGLE 12345", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }), "RECTANGLE 12345");
        yield return (Barcode2D.CreateDataMatrix("16x48", new DataMatrixOptions { Height = 16, Width = 48 }), "16x48");
        yield return (Barcode2D.CreateDataMatrix("Rectangular extension: a long text in a narrow space", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle, AllowRectangularExtension = true }), "Rectangular extension: a long text in a narrow space");
        yield return (Barcode2D.CreateDataMatrix("8x144", new DataMatrixOptions { Height = 8, Width = 144 }), "8x144");
        yield return (Barcode2D.CreateDataMatrix("26x48", new DataMatrixOptions { Height = 26, Width = 48 }), "26x48");
        yield return (Barcode2D.CreateDataMatrix("Padded", new DataMatrixOptions { Height = 52, Width = 52 }), "Padded");
        yield return (Barcode2D.CreateDataMatrix(string.Concat(Enumerable.Repeat("Data Matrix, 144 x 144 modules. ", 30))), string.Concat(Enumerable.Repeat("Data Matrix, 144 x 144 modules. ", 30)));
    }

    private static IEnumerable<(Barcode2D Barcode, string Data)> GetSamplePdf417Codes()
    {
        (string Data, Pdf417Options? Options)[] samples =
        [
            ("HELLO WORLD", null),
            ("01234567890123456789012345678901234567890123456789", null),
            ("Invoice #2026-11-08: 3 items, total $42.50 (paid)", null),
            ("lowercase text; with [punctuation] & symbols: ~!@{}|\"'\t\r\n", new Pdf417Options { Columns = 4 }),
            ("Ab1cD2 ef3GH4 1234567890123 x", new Pdf417Options { SecurityLevel = 6, Columns = 8 }),
            ("héllo wörld, Ελληνικά, 漢字", new Pdf417Options { SecurityLevel = 3 }),
            ("a\u0001b\u007fc\u001fd", new Pdf417Options { SecurityLevel = 0, Columns = 2 }),
            (string.Concat(Enumerable.Repeat("PDF417 is a stacked barcode. ", 12)), new Pdf417Options { Columns = 12, RowHeight = 4 }),
            ("TALL", new Pdf417Options { Columns = 1, SecurityLevel = 4, RowHeight = 8 }),
            ("Hello World! 123 #tag; a@b.c\t[x]\n", null),

            // A single byte between texts is a shift from the Text compaction, after a padding value in each sub-mode
            ("HELLO\u0001WORLD hello\u0002world AB1;;\u0003CDEFG", new Pdf417Options { Columns = 5 }),
        ];

        foreach (var (data, options) in samples)
        {
            yield return (Barcode2D.CreatePdf417(data, options), data);
        }
    }

    private static IEnumerable<(Barcode2D Barcode, string Data)> GetSampleAztecCodes()
    {
        yield return (Barcode2D.CreateAztec("Hello"), "Hello");
        yield return (Barcode2D.CreateAztec("0123456789012345678901234567890123456789"), "0123456789012345678901234567890123456789");
        yield return (Barcode2D.CreateAztec("Hello, World! It's 10:30. Mixed CASE, punctuation: {[(<>)]} @#$%^&*_~|\\\r\n"), "Hello, World! It's 10:30. Mixed CASE, punctuation: {[(<>)]} @#$%^&*_~|\\\r\n");
        yield return (Barcode2D.CreateAztec("NUL\0\0\0 is a binary shift"), "NUL\0\0\0 is a binary shift");
        yield return (Barcode2D.CreateAztec([0x00, 0x01, 0xE9, 0xFF, 0x41, 0x42]), "\0\u0001\u00E9\u00FFAB");
        yield return (Barcode2D.CreateAztec("héllo wörld, 漢字 Ελληνικά"), "héllo wörld, 漢字 Ελληνικά");
        yield return (Barcode2D.CreateAztec("COMPACT", new AztecOptions { Compact = true, Layers = 4 }), "COMPACT");
        yield return (Barcode2D.CreateAztec("FULL RANGE", new AztecOptions { Compact = false }), "FULL RANGE");
        yield return (Barcode2D.CreateAztec("Ten layers", new AztecOptions { Layers = 10 }), "Ten layers");
        yield return (Barcode2D.CreateAztec("More error correction", new AztecOptions { ErrorCorrectionPercent = 80 }), "More error correction");
        yield return (Barcode2D.CreateAztec(string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 40))), string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 40)));
    }

    private static string GetZXingFormat(Barcode2DType type) => type switch
    {
        Barcode2DType.DataMatrix => "Data Matrix",
        Barcode2DType.Pdf417 => "PDF417",
        _ => "Aztec",
    };

    private static byte[] RenderBarcode2D(Barcode2D barcode, string variant)
    {
        if (variant is "ToImageScaled")
            return barcode.ToPngBytes(new Barcode2DRenderOptions { ModuleSize = 2 }, new SceneImageOptions { Scale = 2 });

        if (variant is "ToImage")
            return barcode.ToPngBytes(new Barcode2DRenderOptions { ModuleSize = 4 });

        var options = variant switch
        {
            "CanvasFractional" => new Barcode2DRenderOptions { ModuleSize = 3.5, SnapToPixels = false },
            "CanvasGradient" => new Barcode2DRenderOptions { ModuleSize = 4, DarkPaint = new LinearGradientPaint(0, 0, 400, 400, [new SceneGradientStop(0, SceneColor.Black), new SceneGradientStop(1, new SceneColor(0x00, 0x33, 0x66))]) },
            _ => new Barcode2DRenderOptions { ModuleSize = 4 },
        };

        var size = Barcode2DImageRenderer.MeasureBarcode2D(barcode, options);
        if (variant is "CanvasRotated")
        {
            var side = (int)Math.Ceiling(Math.Max(size.Width, size.Height)) + 80;
            using var rotated = new Image<Rgba32>(side, side, Colors.White);
            rotated.Draw((barcode, options, size, side), static (canvas, state) =>
            {
                var center = new PointD(state.side / 2.0, state.side / 2.0);
                var angle = state.barcode.Type is Barcode2DType.Pdf417 ? 3 : 10;
                canvas.Transform(AffineTransform.CreateRotation(angle, center), state, static (canvas, state) => canvas.DrawBarcode2D(state.barcode, new PointD((state.side - state.size.Width) / 2, (state.side - state.size.Height) / 2), state.options));
            });
            return PngRendering.Encode(rotated);
        }

        using var canvas = new Image<Rgba32>((int)Math.Ceiling(size.Width) + 60, (int)Math.Ceiling(size.Height) + 60, Colors.White);
        canvas.Draw((barcode, options), static (canvas, state) => canvas.DrawBarcode2D(state.barcode, new PointD(30.3, 30.6), state.options));
        return PngRendering.Encode(canvas);
    }

    private static IEnumerable<(QRCode QRCode, string Data)> GetSampleQRCodes()
    {
        foreach (var level in Enum.GetValues<ErrorCorrectionLevel>())
        {
            yield return (QRCode.Create("https://www.meziantou.net/", level), "https://www.meziantou.net/");
        }

        yield return (QRCode.Create("Mixed 0123456789 ÉÀ 漢字", ErrorCorrectionLevel.Q), "Mixed 0123456789 ÉÀ 漢字");
        yield return (QRCode.Create(QRCodePayload.Wifi("MyNetwork", "p@ss;word"), ErrorCorrectionLevel.M), QRCodePayload.Wifi("MyNetwork", "p@ss;word"));
        yield return (QRCode.CreateMicroQR("12345", ErrorCorrectionLevel.L), "12345");
        yield return (QRCode.CreateMicroQR("HELLO", ErrorCorrectionLevel.M), "HELLO");
        yield return (QRCode.CreateMicroQR("micro", ErrorCorrectionLevel.L), "micro");
        yield return (QRCode.CreateRMQR("https://example.com", ErrorCorrectionLevel.M), "https://example.com");
        yield return (QRCode.CreateRMQR("RMQR 123", ErrorCorrectionLevel.H), "RMQR 123");
    }

    private static IEnumerable<Barcode> GetSampleBarcodes()
    {
        yield return Barcode.CreateCode39("ABC-123", includeChecksum: true);
        yield return Barcode.CreateCode93("Code93 test");
        yield return Barcode.CreateCode128("Hello 12345678");
        yield return Barcode.CreateEan8("9638507");
        yield return Barcode.CreateEan13("590123412345");
        yield return Barcode.CreateEan13("590123412345", extension: "12345");
        yield return Barcode.CreateUpcA("03600029145", extension: "12");
        yield return Barcode.CreateCodabar("40156");
        yield return Barcode.CreateItf("12345678");
        yield return Barcode.CreateUpcE("0425261");
        yield return Barcode.CreateUpcE("0123456", extension: "12");
    }

    private static byte[] RenderQRCode(QRCode qr, string variant, BarcodeLogo? logo = null)
    {
        if (variant is "ToImageScaled")
            return qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 2, Logo = logo }, new SceneImageOptions { Scale = 2 });

        if (variant is "ToImage")
            return qr.ToPngBytes(new QRCodeRenderOptions { ModuleSize = 4, Logo = logo });

        var options = variant switch
        {
            // The rMQR detector of ZXingReader misses some fractional sizes, of zint's symbols as well as ours (3.4, 4.6, 5.3)
            "CanvasFractional" => new QRCodeRenderOptions { ModuleSize = 3.5, SnapToPixels = false },
            "CanvasGradient" => new QRCodeRenderOptions { ModuleSize = 4, DarkPaint = new LinearGradientPaint(0, 0, 400, 400, [new SceneGradientStop(0, SceneColor.Black), new SceneGradientStop(1, new SceneColor(0x00, 0x33, 0x66))]) },
            _ => new QRCodeRenderOptions { ModuleSize = 4 },
        };
        options.Logo = logo;

        var size = QRCodeImageRenderer.MeasureQRCode(qr, options);
        if (variant is "CanvasRotated")
        {
            // ZXingReader reads rMQR codes rotated by a few degrees unreliably, zint's as well as ours: they are turned a quarter
            var side = (int)Math.Ceiling(Math.Max(size.Width, size.Height)) + 80;
            using var rotated = new Image<Rgba32>(side, side, Colors.White);
            rotated.Draw((qr, options, size, side), static (canvas, state) =>
            {
                var center = new PointD(state.side / 2.0, state.side / 2.0);
                var angle = state.qr.Type is QRCodeType.RMQR ? 90 : 10;
                canvas.Transform(AffineTransform.CreateRotation(angle, center), state, static (canvas, state) => canvas.DrawQRCode(state.qr, new PointD((state.side - state.size.Width) / 2, (state.side - state.size.Height) / 2), state.options));
            });
            return PngRendering.Encode(rotated);
        }

        using var canvas = new Image<Rgba32>((int)Math.Ceiling(size.Width) + 60, (int)Math.Ceiling(size.Height) + 60, Colors.White);
        canvas.Draw((qr, options), static (canvas, state) => canvas.DrawQRCode(state.qr, new PointD(30.3, 30.6), state.options));
        return PngRendering.Encode(canvas);
    }

    // The symbols side by side, each with its quiet zone
    private static byte[] RenderQRCodes(IReadOnlyList<QRCode> symbols)
    {
        var options = new QRCodeRenderOptions { ModuleSize = 4 };
        var sizes = symbols.Select(symbol => QRCodeImageRenderer.MeasureQRCode(symbol, options)).ToArray();
        using var canvas = new Image<Rgba32>((int)Math.Ceiling(sizes.Sum(size => size.Width)) + 20, (int)Math.Ceiling(sizes.Max(size => size.Height)) + 20, Colors.White);
        canvas.Draw((symbols, sizes, options), static (canvas, state) =>
        {
            var x = 10.0;
            for (var i = 0; i < state.symbols.Count; i++)
            {
                canvas.DrawQRCode(state.symbols[i], new PointD(x, 10), state.options);
                x += state.sizes[i].Width;
            }
        });
        return PngRendering.Encode(canvas);
    }

    private static byte[] RenderBarcode(Barcode barcode, string variant)
    {
        if (variant is "ToImageScaled")
            return barcode.ToPngBytes(new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 30 }, new SceneImageOptions { Scale = 2 });

        // With the text: the digits of EAN and UPC are between longer guards, and the bars of an add-on are shorter
        if (variant is "ToImage")
            return barcode.ToPngBytes(new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 60, Text = new BarcodeTextOptions() });

        var options = variant switch
        {
            "CanvasFractional" => new BarcodeRenderOptions { ModuleWidth = 2.4, ModuleHeight = 60.5, SnapToPixels = false },
            "CanvasGradient" => new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 60, DarkPaint = new LinearGradientPaint(0, 0, 600, 0, [new SceneGradientStop(0, SceneColor.Black), new SceneGradientStop(1, new SceneColor(0x00, 0x33, 0x66))]) },
            _ => new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 60 },
        };

        var size = BarcodeImageRenderer.MeasureBarcode(barcode, options);
        using var canvas = new Image<Rgba32>((int)Math.Ceiling(size.Width) + 60, (int)Math.Ceiling(size.Height) + 60, Colors.White);
        canvas.Draw((barcode, options, size, rotated: variant is "CanvasRotated"), static (canvas, state) =>
        {
            if (state.rotated)
            {
                var center = new PointD(30 + (state.size.Width / 2), 30 + (state.size.Height / 2));
                canvas.Transform(AffineTransform.CreateRotation(3, center), state, static (canvas, state) => canvas.DrawBarcode(state.barcode, new PointD(30, 30), state.options));
            }
            else
            {
                canvas.DrawBarcode(state.barcode, new PointD(30.3, 30.6), state.options);
            }
        });
        return PngRendering.Encode(canvas);
    }

    // The text of an EAN or UPC symbol with an add-on is the main digits, a space, and the add-on digits
    private static (string Main, string? AddOn) SplitAddOn(Barcode barcode)
    {
        var text = barcode.Text;
        var index = barcode.Type is BarcodeType.Ean8 or BarcodeType.Ean13 or BarcodeType.UpcA or BarcodeType.UpcE ? text.IndexOf(' ', StringComparison.Ordinal) : -1;
        return index < 0 ? (text, null) : (text[..index], text[(index + 1)..]);
    }

    // ZXingReader reads a UPC-A symbol as the EAN-13 number it is part of, with a leading 0, and gives a symbol with an
    // add-on as its main digits followed by the add-on digits (sometimes with a second result of the main digits alone).
    // It reads a UPC-E symbol as the EAN-13 number of the UPC-A number it stands for.
    private static string GetExpectedZXingText(BarcodeType type, string main, string? addOn) => type switch
    {
        BarcodeType.UpcA => "0" + main,
        BarcodeType.UpcE => "0" + ExpandUpcE(main),
        _ => main,
    } + addOn;

    // The UPC-A number of the 8 digits of a UPC-E number (GS1 General Specifications, section 5.2.2.4.2)
    private static string ExpandUpcE(string upcE) => upcE[6] switch
    {
        '0' or '1' or '2' => upcE[..3] + upcE[6] + "0000" + upcE[3..6],
        '3' => upcE[..4] + "00000" + upcE[4..6],
        '4' => upcE[..5] + "00000" + upcE[5],
        _ => upcE[..6] + "0000" + upcE[6],
    } + upcE[7];

    private static string GetZBarText(BarcodeType type, string text) => type switch
    {
        BarcodeType.Code39 => "CODE-39:" + text,
        BarcodeType.Code93 => "CODE-93:" + text,
        BarcodeType.Code128 => "CODE-128:" + text,
        BarcodeType.Ean8 => "EAN-8:" + text,
        BarcodeType.Ean13 => "EAN-13:" + text,
        BarcodeType.UpcA => "EAN-13:0" + text,
        BarcodeType.UpcE => "EAN-13:0" + ExpandUpcE(text),
        BarcodeType.Codabar => "Codabar:" + text,
        BarcodeType.Itf => "I2/5:" + text,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, message: null),
    };

    private static string CreateRandomText(Random random, int maxLength)
    {
        // Runs of one class of characters, so that the encoder switches between the modes
        string[] classes = ["0123456789", "ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:", "abcdefghijklmnopqrstuvwxyz!\"#&'(),;<=>?@[\\]^_`{|}~", "éàçüßøæœ€£", "漢字日本語東京", "😀🎉"];
        var builder = new StringBuilder();
        var length = random.Next(1, maxLength + 1);
        while (builder.Length < length)
        {
            var characters = classes[random.Next(classes.Length)];
            var runLength = random.Next(1, 12);
            for (var i = 0; i < runLength && builder.Length < length; i++)
            {
                if (char.IsHighSurrogate(characters[0]))
                {
                    var index = random.Next(characters.Length / 2) * 2;
                    builder.Append(characters, index, 2);
                }
                else
                {
                    builder.Append(characters[random.Next(characters.Length)]);
                }
            }
        }

        return builder.ToString();
    }

    private static Barcode CreateRandomBarcode(Random random, BarcodeType type)
    {
        string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + random.Next(10))));
        string From(string characters, int min, int max) => string.Concat(Enumerable.Range(0, random.Next(min, max + 1)).Select(_ => characters[random.Next(characters.Length)]));
        string? AddOn() => random.Next(3) switch { 0 => null, 1 => Digits(2), _ => Digits(5) };

        return type switch
        {
            // Without $ / + %: a reader may take "/F" for the Full ASCII "&" of Code 39 Extended
            BarcodeType.Code39 => Barcode.CreateCode39(From("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. ", 1, 20), includeChecksum: random.Next(2) == 0),
            BarcodeType.Code93 => Barcode.CreateCode93(From("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-. $/+%", 1, 20)),
            BarcodeType.Code128 => Barcode.CreateCode128(From("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz !#$%&()*+,-./:;<=>?@[]^_{|}~\t\n\r\u001b\u001d\u007f", 1, 30)),
            BarcodeType.Ean8 => Barcode.CreateEan8(Digits(7), AddOn()),
            BarcodeType.Ean13 => Barcode.CreateEan13(Digits(12), AddOn()),
            BarcodeType.UpcA => Barcode.CreateUpcA(Digits(11), AddOn()),
            BarcodeType.Codabar => Barcode.CreateCodabar(From("0123456789-$:/.+", 1, 20), "ABCD"[random.Next(4)], "ABCD"[random.Next(4)]),
            // ZXingReader reads ITF symbols of 6 digits or more
            BarcodeType.Itf => Barcode.CreateItf(Digits(2 * random.Next(3, 10))),
            BarcodeType.Gs1128 => Barcode.CreateGs1128([.. ZintMatrixTests.ParseGs1(ZintMatrixTests.CreateRandomGs1Data(random))]),
            // A last digit of 5 to 9 after a 5th digit other than 0 is a valid UPC-E form
            BarcodeType.UpcE => Barcode.CreateUpcE("0" + Digits(4) + (char)('1' + random.Next(9)) + (char)('5' + random.Next(5)), AddOn()),
            BarcodeType.Gs1DataBar => Barcode.CreateGs1DataBar(Digits(13)),
            BarcodeType.Gs1DataBarStacked => Barcode.CreateGs1DataBarStacked(Digits(13)),
            BarcodeType.Gs1DataBarStackedOmnidirectional => Barcode.CreateGs1DataBarStackedOmnidirectional(Digits(13)),
            BarcodeType.Gs1DataBarLimited => Barcode.CreateGs1DataBarLimited((char)('0' + random.Next(2)) + Digits(12)),
            BarcodeType.Gs1DataBarExpanded => Barcode.CreateGs1DataBarExpanded([.. ZintMatrixTests.ParseGs1(ZintMatrixTests.CreateRandomGs1Data(random))]),
            BarcodeType.Gs1DataBarExpandedStacked => Barcode.CreateGs1DataBarExpandedStacked(2 * random.Next(1, 11), [.. ZintMatrixTests.ParseGs1(ZintMatrixTests.CreateRandomGs1Data(random))]),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, message: null),
        };
    }

    private static bool IsGs1(BarcodeType type) => type is BarcodeType.Gs1128 or BarcodeType.Gs1DataBar or BarcodeType.Gs1DataBarStacked or BarcodeType.Gs1DataBarStackedOmnidirectional or BarcodeType.Gs1DataBarLimited or BarcodeType.Gs1DataBarExpanded or BarcodeType.Gs1DataBarExpandedStacked;

    private static string Escape(string value) => string.Concat(value.Select(c => c < 0x20 || c > 0x7E ? $"\\u{(int)c:X4}" : c.ToString()));

    // zint renders the symbols with its own drawing code: the reader of this library reads them
    public static TheoryData<string, string, string> ZintQRCodeImages() => new()
    {
        { "58", "--scale=1", "Rendered by zint" },
        { "58", "--scale=0.5", "HELLO 0123456789" },
        { "58", "--scale=3 --rotate=90", "https://www.meziantou.net" },
        { "58", "--scale=2 --rotate=180 --secure=4", "Error correction H" },
        { "58", "--scale=1 --vers=12", "Version 12 with alignment patterns and version information" },
        { "97", "--scale=2", "12345" },
        { "97", "--scale=3 --rotate=270", "MICRO" },
        { "145", "--scale=2", "HELLO RMQR" },
        { "145", "--scale=1 --rotate=90", "https://www.meziantou.net" },
    };

    [Theory]
    [MemberData(nameof(ZintQRCodeImages))]
    public async Task ZintQRCodeImage_IsRead(string symbology, string options, string data)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "zint.png";
        await tools.RenderWithZintAsync(["-b", symbology, "--quietzones", .. options.Split(' ')], data, path);
        using var image = Image.Load(path);

        var result = Assert.Single(image.ReadQRCodes());

        Assert.Equal(data, result.Text);
    }

    public static TheoryData<string, string, string> ZintBarcode2DImages() => new()
    {
        { "71", "--scale=1", "Data Matrix rendered by zint" },
        { "71", "--scale=2 --rotate=90", "HELLO 0123456789" },
        { "71", "--scale=1 --square", string.Concat(Enumerable.Repeat("Large Data Matrix ", 12)) },
        { "71", "--scale=2 --vers=27", "RECTANGLE 12x26" },
        { "55", "--scale=1", "PDF417 rendered by zint" },
        { "55", "--scale=2 --rotate=180 --cols=4", "https://www.meziantou.net" },
        { "92", "--scale=1", "Aztec rendered by zint" },
        { "92", "--scale=2 --rotate=270", "HELLO AZTEC 0123456789" },
        { "92", "--scale=1 --vers=12", string.Concat(Enumerable.Repeat("Full-range Aztec ", 10)) },
    };

    [Theory]
    [MemberData(nameof(ZintBarcode2DImages))]
    public async Task ZintBarcode2DImage_IsRead(string symbology, string options, string data)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "zint.png";
        await tools.RenderWithZintAsync(["-b", symbology, "--quietzones", .. options.Split(' ')], data, path);
        using var image = Image.Load(path);

        var result = Assert.Single(image.ReadBarcodes2D());

        Assert.Equal(data, result.Text);
    }

    // zint renders the bars and the human-readable text with its own drawing code
    public static TheoryData<string, string, string, string> ZintBarcodeImages() => new()
    {
        { "20", "--scale=1", "SKU-123456", "SKU-123456" },
        { "20", "--scale=2 --rotate=90", "Hello zint 0123", "Hello zint 0123" },
        { "8", "--scale=1", "ABC-123", "ABC-123" },
        { "25", "--scale=1", "Code 93", "Code 93" },
        { "15", "--scale=1", "590123412345", "5901234123457" },
        { "15", "--scale=2 --rotate=180", "590123412345+12345", "5901234123457 12345" },
        { "34", "--scale=1", "03600029145", "036000291452" },
        { "37", "--scale=2", "0425261", "04252614" },
        { "18", "--scale=2", "A40156B", "A40156B" },
        { "3", "--scale=2", "12345678", "12345678" },
        { "16", "--scale=1 --gs1nocheck", "[01]09521234543213[10]ABC123", "(01)09521234543213(10)ABC123" },
        { "29", "--scale=2", "0950110153001", "(01)09501101530010" },
        { "30", "--scale=2", "1501234567890", "(01)15012345678907" },
        { "79", "--scale=2", "0950110153001", "(01)09501101530010" },
        { "31", "--scale=1 --gs1nocheck", "[01]98898765432106[3202]012345[15]991231", "(01)98898765432106(3202)012345(15)991231" },
        { "81", "--scale=1 --gs1nocheck --cols=2", "[01]09501101530003[17]250101[10]ABC123", "(01)09501101530003(17)250101(10)ABC123" },
    };

    [Theory]
    [MemberData(nameof(ZintBarcodeImages))]
    public async Task ZintBarcodeImage_IsRead(string symbology, string options, string data, string expected)
    {
        var tools = await BarcodeTools.GetAsync();
        await using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "zint.png";
        await tools.RenderWithZintAsync(["-b", symbology, "--quietzones", .. options.Split(' ')], data, path);
        using var image = Image.Load(path);

        var result = Assert.Single(image.ReadBarcodes());

        Assert.Equal(expected, result.Text);
    }
}
