using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Barcodes;

namespace Meziantou.Framework.Barcodes.Fuzz;

/// <summary>
/// The QR code decoder reads arbitrary module matrices: it must fail with <see cref="FormatException"/> only, and a result
/// must describe a symbol of the size of the matrix, whose segments give its text, and which decodes the same way twice.
/// The seeds are the symbols of the unit tests, which the mutations damage module by module.
/// </summary>
internal static class QRDecodeFuzzTargets
{
    private static readonly string[] SeedTexts =
    [
        "HELLO WORLD", "12345", "0123456789", "https://www.meziantou.net", "Hello, World!", "café", "日本語", "ABC12345678901234567890abc日本語",
    ];

    private static readonly byte[][] ModuleTokens = FuzzDictionary.Binary("\0\0\0\0", "\xFF\xFF\xFF\xFF", "\x55\x55", "\xAA\xAA", "\x7F", "\x80");

    private static readonly string[] Barcode2DSeedTexts =
    [
        "Hello", "HELLO WORLD 12345", "hello world", "*ABC>123*\r", "@ABC^_@DEF", "0123456789012345678901234567890123", "caf\u00E9", "Ελληνικά 漢字",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetReadQRCodeRoundTripSeeds() => SeedTexts.Select((text, index) => FuzzSeed.FromText($"roundtrip-{index}", [(byte)index, (byte)(index * 37)], text));

    private static readonly string[] ReadQRCodeRoundTripTokens = ["HELLO", "0123456789", "https://", "日本"];

    private static IEnumerable<(string Name, byte[] Data)> GetRead2DRoundTripSeeds() => Barcode2DSeedTexts.Select((text, index) => FuzzSeed.FromText($"roundtrip-2d-{index}", [(byte)index, (byte)(index * 37)], text));

    private static readonly string[] Read2DRoundTripTokens = ["HELLO", "0123456789", "abc", "*>\r", "@^_"];

    private static readonly byte[][] ReadPhotoRoundTripTokens = FuzzDictionary.Binary("HELLO", "0123456789", "https://", "\x00\x00\x00\x00", "\xFF\xFF\xFF\xFF");

    private static IEnumerable<(string Name, byte[] Data)> GetReadLinearRoundTripSeeds() => Enumerable.Range(0, 8).Select(index => FuzzSeed.FromText($"roundtrip-linear-{index}", [(byte)index, (byte)(index * 37)], index % 2 == 0 ? "590123412345" : "SKU-123"));

    private static readonly string[] ReadLinearRoundTripTokens = ["0123456789", "ABC", "abc", "-. $/+%"];

    private static readonly string[] DecodeLinearTokens = ["\x01\x01\x01", "\x02\x02", "\x03", "\x04", "\x0A", "\x00"];

    internal static bool[,] GetModules(QRCode qr)
    {
        var modules = new bool[qr.Height, qr.Width];
        for (var row = 0; row < qr.Height; row++)
        {
            for (var column = 0; column < qr.Width; column++)
            {
                modules[row, column] = qr[row, column];
            }
        }

        return modules;
    }

    // The first byte selects the type and the second the size; the next bytes are the modules, row by row, 8 per byte
    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var index = 0; index < SeedTexts.Length; index++)
        {
            foreach (var level in new[] { ErrorCorrectionLevel.L, ErrorCorrectionLevel.M, ErrorCorrectionLevel.Q, ErrorCorrectionLevel.H })
            {
                yield return CreateSeed($"decode-standard-{index}-{level}", 0, QRCode.Create(SeedTexts[index], level));
            }

            foreach (var level in new[] { ErrorCorrectionLevel.M, ErrorCorrectionLevel.H })
            {
                yield return CreateSeed($"decode-rmqr-{index}-{level}", 2, QRCode.CreateRMQR(SeedTexts[index], level));
            }
        }

        yield return CreateSeed("decode-micro-1", 1, QRCode.CreateMicroQR("12345"));
        yield return CreateSeed("decode-micro-2", 1, QRCode.CreateMicroQR("HELLO"));
        yield return CreateSeed("decode-micro-3", 1, QRCode.CreateMicroQR("hello", ErrorCorrectionLevel.M));
        yield return CreateSeed("decode-micro-4", 1, QRCode.CreateMicroQR("日本", ErrorCorrectionLevel.Q));
        yield return CreateSeed("decode-structured-append", 0, QRCode.CreateStructuredAppend(new string('7', 100), ErrorCorrectionLevel.M, new QRCodeOptions { MaximumVersion = 2 })[1]);
        yield return CreateSeed("decode-rmqr-eci", 2, QRCode.CreateRMQR("Café", ErrorCorrectionLevel.M, new RMQRCodeOptions { EciAssignmentNumber = QRCodeOptions.Utf8EciAssignmentNumber }));
        yield return CreateSeed("decode-eci", 0, QRCode.Create("Café", ErrorCorrectionLevel.M, new QRCodeOptions { EciAssignmentNumber = QRCodeOptions.Utf8EciAssignmentNumber }));
    }

    private static (string Name, byte[] Data) CreateSeed(string name, byte type, QRCode qr)
    {
        var size = type switch
        {
            0 => (qr.Size - 21) / 4,
            1 => (qr.Size - 11) / 2,
            _ => Array.IndexOf(RMQRSizes, (qr.Height, qr.Width)),
        };

        var modules = GetModules(qr);
        byte[] bytes = [type, (byte)size, .. PackModules(modules)];
        EnsureSameModules(modules, ReadQRCodeModules(bytes), name);
        return (name, bytes);
    }

    private static byte[] PackModules(bool[,] modules)
    {
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);
        var bytes = new byte[((width * height) + 7) / 8];
        for (var i = 0; i < width * height; i++)
        {
            if (modules[i / width, i % width])
            {
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return bytes;
    }

    private static bool[,] ReadModules(ReadOnlySpan<byte> data, int height, int width)
    {
        var modules = new bool[height, width];
        for (var i = 0; i < height * width && i / 8 < data.Length; i++)
        {
            modules[i / width, i % width] = (data[i / 8] & (0x80 >> (i % 8))) != 0;
        }

        return modules;
    }

    private static void EnsureSameModules(bool[,] expected, bool[,] actual, string name)
    {
        if (expected.GetLength(0) != actual.GetLength(0) || expected.GetLength(1) != actual.GetLength(1) || !expected.Cast<bool>().SequenceEqual(actual.Cast<bool>()))
            throw new InvalidOperationException($"The seed {name} does not give back its {expected.GetLength(0)}x{expected.GetLength(1)} symbol, but {actual.GetLength(0)}x{actual.GetLength(1)} modules");
    }

    private static byte ToSizeByte(int size, string name)
    {
        if (size is < 1 or > 256)
            throw new InvalidOperationException($"The seed {name} has a size of {size}, which does not fit in a byte");

        return (byte)(size - 1);
    }

    // The first two bytes are the width and the height minus one, the next ones the gray levels, row by row
    private static (string Name, byte[] Data) CreateImageSeed(string name, Image<Rgba32> image)
    {
        var pixels = new Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        byte[] bytes = [ToSizeByte(image.Width, name), ToSizeByte(image.Height, name), .. pixels.Select(pixel => pixel.R)];
        var (width, height, grays) = ReadGrayPixels(bytes);
        if (width != image.Width || height != image.Height || !grays.Select(gray => gray.Value).SequenceEqual(pixels.Select(pixel => pixel.R)))
            throw new InvalidOperationException($"The seed {name} does not give back its {image.Width}x{image.Height} image, but {width}x{height} pixels");

        return (name, bytes);
    }

    private static (int Width, int Height, Gray8[] Pixels) ReadGrayPixels(ReadOnlySpan<byte> data)
    {
        var width = 1 + FuzzReader.ReadByte(ref data);
        var height = 1 + FuzzReader.ReadByte(ref data);
        var pixels = new Gray8[width * height];
        for (var i = 0; i < pixels.Length && i < data.Length; i++)
        {
            pixels[i] = new Gray8(data[i]);
        }

        return (width, height, pixels);
    }

    private static readonly (int Height, int Width)[] RMQRSizes =
    [
        (7, 43), (7, 59), (7, 77), (7, 99), (7, 139),
        (9, 43), (9, 59), (9, 77), (9, 99), (9, 139),
        (11, 27), (11, 43), (11, 59), (11, 77), (11, 99), (11, 139),
        (13, 27), (13, 43), (13, 59), (13, 77), (13, 99), (13, 139),
        (15, 43), (15, 59), (15, 77), (15, 99), (15, 139),
        (17, 43), (17, 59), (17, 77), (17, 99), (17, 139),
    ];

    private static bool[,] ReadQRCodeModules(ReadOnlySpan<byte> data)
    {
        var type = FuzzReader.ReadByte(ref data) % 4;
        var size = FuzzReader.ReadByte(ref data);
        var (height, width) = type switch
        {
            0 => (21 + (4 * (size % 40)), 21 + (4 * (size % 40))),
            1 => (11 + (2 * (size % 4)), 11 + (2 * (size % 4))),
            2 => RMQRSizes[size % RMQRSizes.Length],
            _ => (1 + (size % 24), 1 + (size / 24 % 24)), // Any size
        };

        return ReadModules(data, height, width);
    }

    [FuzzTarget("barcodes-decode-qrcode")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(ModuleTokens))]
    internal static void DecodeTarget(ReadOnlySpan<byte> data)
    {
        CheckDecoding(ReadQRCodeModules(data));
    }

    internal static void CheckDecoding(bool[,] modules)
    {
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);

        QRCodeDecodeResult result;
        try
        {
            result = QRCodeDecoder.Decode(modules);
        }
        catch (FormatException)
        {
            FuzzAssert.False(QRCodeDecoder.TryDecode(modules, out _), "TryDecode succeeds where Decode fails");
            return;
        }

        var (expectedType, versionRange) = (height, width) switch
        {
            _ when height != width => (QRCodeType.RMQR, (1, 32)),
            _ when height < 21 => (QRCodeType.MicroQR, (1, 4)),
            _ => (QRCodeType.Standard, (1, 40)),
        };

        FuzzAssert.Equal(expectedType, result.Type, "The type of the symbol");
        FuzzAssert.True(result.Version >= versionRange.Item1 && result.Version <= versionRange.Item2, $"Version {result.Version}");
        FuzzAssert.True(result.CorrectedErrorCount >= 0, "The number of corrected errors");
        FuzzAssert.True(result.StructuredAppend is null || (result.StructuredAppend.Index < result.StructuredAppend.Count && result.StructuredAppend.Count <= 16), "The structured append header");
        FuzzAssert.True(result.Type is not QRCodeType.RMQR || result.MaskPattern is null, "An rMQR code has no mask pattern number");

        // The text is the one of the segments, and the matrix decodes the same way twice
        FuzzAssert.True(result.Segments.All(segment => segment.Mode is QRCodeSegmentMode.Byte or QRCodeSegmentMode.Eci || segment.Text is not null), "A segment of characters has no text");
        FuzzAssert.True(QRCodeDecoder.TryDecode(modules, out var other) && other.Text == result.Text && other.CorrectedErrorCount == result.CorrectedErrorCount, "Decoding twice gives different results");

        // Without structured append, the decoded segments can be encoded again, in a symbol that decodes to the same text
        if (result.StructuredAppend is null && result.Type is QRCodeType.Standard && result.Segments.Any(segment => segment.Mode is not QRCodeSegmentMode.Eci))
        {
            QRCode reencoded;
            try
            {
                reencoded = QRCode.Create(result.Segments, result.ErrorCorrectionLevel);
            }
            catch (ArgumentException)
            {
                // A Kanji segment has characters that the encoder does not accept, or a segment is empty
                return;
            }
            catch (InvalidOperationException)
            {
                // The empty segments of the symbol cost bits
                return;
            }

            FuzzAssert.Equal(result.Text, QRCodeDecoder.Decode(reencoded).Text, "The text of the encoded segments");
        }
    }

    // The first byte selects the type, the next two the height and the width; the next bytes are the modules, row by row
    private static IEnumerable<(string Name, byte[] Data)> Get2DSeeds()
    {
        for (var index = 0; index < Barcode2DSeedTexts.Length; index++)
        {
            var text = Barcode2DSeedTexts[index];
            yield return Create2DSeed($"decode-datamatrix-{index}", Barcode2D.CreateDataMatrix(text));
            yield return Create2DSeed($"decode-pdf417-{index}", Barcode2D.CreatePdf417(text, new Pdf417Options { RowHeight = 1 }));
            yield return Create2DSeed($"decode-aztec-{index}", Barcode2D.CreateAztec(text));
        }

        yield return Create2DSeed("decode-datamatrix-rectangle", Barcode2D.CreateDataMatrix("ABC-12345", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }));
        yield return Create2DSeed("decode-datamatrix-gs1", Barcode2D.CreateGs1DataMatrix(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123"), new Gs1Element("21", "XYZ")));
        yield return Create2DSeed("decode-datamatrix-binary", Barcode2D.CreateDataMatrix([0x00, 0xFF, 0x10, 0x80, 0x7F]));
        yield return Create2DSeed("decode-aztec-full", Barcode2D.CreateAztec("Full-range", new AztecOptions { Compact = false }));
        yield return Create2DSeed("decode-aztec-binary", Barcode2D.CreateAztec([0x00, 0xFF, 0x10, 0x80, 0x7F]));
    }

    // The reader adds one to the stored height and width, so that every byte value is a valid size
    private static (string Name, byte[] Data) Create2DSeed(string name, Barcode2D barcode)
    {
        var modules = new bool[barcode.Height, barcode.Width];
        for (var row = 0; row < barcode.Height; row++)
        {
            for (var column = 0; column < barcode.Width; column++)
            {
                modules[row, column] = barcode[row, column];
            }
        }

        byte[] bytes = [(byte)barcode.Type, ToSizeByte(barcode.Height, name), ToSizeByte(barcode.Width, name), .. PackModules(modules)];
        var (type, readModules) = Read2DModules(bytes);
        if (type != barcode.Type)
            throw new InvalidOperationException($"The seed {name} is read as a {type} symbol");

        EnsureSameModules(modules, readModules, name);
        return (name, bytes);
    }

    private static (Barcode2DType Type, bool[,] Modules) Read2DModules(ReadOnlySpan<byte> data)
    {
        var type = (Barcode2DType)(FuzzReader.ReadByte(ref data) % 3);
        var height = 1 + FuzzReader.ReadByte(ref data);
        var width = 1 + FuzzReader.ReadByte(ref data);
        return (type, ReadModules(data, height, width));
    }

    [FuzzTarget("barcodes-decode-2d")]
    [FuzzSeedSource(nameof(Get2DSeeds))]
    [FuzzDictionary(nameof(ModuleTokens))]
    internal static void Decode2DTarget(ReadOnlySpan<byte> data)
    {
        var (type, modules) = Read2DModules(data);
        CheckDecoding(modules, type);
    }

    internal static void CheckDecoding(bool[,] modules, Barcode2DType type)
    {
        Barcode2DDecodeResult result;
        try
        {
            result = Barcode2DDecoder.Decode(modules, type);
        }
        catch (FormatException)
        {
            FuzzAssert.False(Barcode2DDecoder.TryDecode(modules, type, out _), "TryDecode succeeds where Decode fails");
            return;
        }

        FuzzAssert.Equal(type, result.Type, "The type of the symbol");
        FuzzAssert.True(result.CorrectedErrorCount >= 0, "The number of corrected errors");
        FuzzAssert.True(result.EciAssignmentNumber is null or (>= 0 and <= 999999 + 810900), $"ECI {result.EciAssignmentNumber}");
        FuzzAssert.True(!result.IsGs1 || type is Barcode2DType.DataMatrix or Barcode2DType.Aztec, "A PDF417 symbol is read as GS1 data");
        FuzzAssert.True(Barcode2DDecoder.TryDecode(modules, type, out var other) && other.Text == result.Text && other.Bytes.Span.SequenceEqual(result.Bytes.Span), "Decoding twice gives different results");
    }

    // Each byte is the width of a run; a 0 byte separates the scan lines
    private static IEnumerable<(string Name, byte[] Data)> GetLinearSeeds()
    {
        Barcode[] barcodes =
        [
            Barcode.CreateCode39("ABC-123", includeChecksum: true), Barcode.CreateCode93("Hello 93"), Barcode.CreateCode128("SKU-123456"),
            Barcode.CreateGs1128(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC")), Barcode.CreateEan8("5512345", "12"),
            Barcode.CreateEan13("590123412345", "12345"), Barcode.CreateUpcA("03600029145"), Barcode.CreateUpcE("0425261"),
            Barcode.CreateCodabar("40156"), Barcode.CreateItf("12345678"), Barcode.CreateGs1DataBar("0950110153001"),
            Barcode.CreateGs1DataBarLimited("1501234567890"), Barcode.CreateGs1DataBarStacked("0950110153001"),
            Barcode.CreateGs1DataBarExpanded(new Gs1Element("01", "90012345678908"), new Gs1Element("3103", "001750")),
            Barcode.CreateGs1DataBarExpandedStacked(2, new Gs1Element("10", "ABC123"), new Gs1Element("21", "xyz")),
        ];

        foreach (var barcode in barcodes)
        {
            var bytes = new List<byte>();
            var previous = -1;
            for (var row = 0; row < barcode.Height; row++)
            {
                if (row > 0 && previous == row - 1 && Enumerable.Range(0, barcode.Width).All(column => barcode[row, column] == barcode[row - 1, column]))
                    continue;

                previous = row;
                if (bytes.Count > 0)
                {
                    bytes.Add(0);
                }

                bytes.Add(20);
                var runs = new List<int> { 0 };
                for (var column = 0; column < barcode.Width; column++)
                {
                    if (barcode[row, column] != (runs.Count % 2 == 0))
                    {
                        runs.Add(0);
                    }

                    runs[^1] += 2;
                }

                // The quiet zones: the line starts with a light run, and ends with one
                var tail = runs.Skip(1).ToList();
                if (runs.Count % 2 == 1)
                {
                    tail[^1] += 20;
                }
                else
                {
                    tail.Add(20);
                }

                bytes.AddRange(tail.Select(width => (byte)width));
            }

            yield return ($"decode-linear-{barcode.Type}", bytes.ToArray());
        }
    }

    [FuzzTarget("barcodes-decode-linear")]
    [FuzzSeedSource(nameof(GetLinearSeeds))]
    [FuzzDictionary(nameof(DecodeLinearTokens))]
    internal static void DecodeLinearTarget(ReadOnlySpan<byte> data)
    {
        var lines = new List<int[]>();
        var current = new List<int>();
        foreach (var value in data)
        {
            if (value is 0)
            {
                lines.Add([.. current]);
                current.Clear();
                continue;
            }

            current.Add(value);
        }

        lines.Add([.. current]);
        var results = BarcodeDecoder.DecodeScanLines(lines);
        foreach (var result in results)
        {
            FuzzAssert.True(result.FirstScanLine >= 0 && result.FirstScanLine <= result.LastScanLine && result.LastScanLine < lines.Count, "The scan lines of a result");
            var width = lines.Skip(result.FirstScanLine).Take(result.LastScanLine - result.FirstScanLine + 1).Max(line => line.Sum());
            FuzzAssert.True(result.Start >= 0 && result.Start < result.End && result.End <= width + 1, $"The position {result.Start}-{result.End} of a result on lines {width} wide");
            FuzzAssert.True(result.Text.Length > 0, "A result without text");
        }

        // Reading the lines again gives the same results
        var again = BarcodeDecoder.DecodeScanLines(lines);
        FuzzAssert.Equal(results.Count, again.Count, "The number of results of the same lines");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetImageSeeds()
    {
        foreach (var (name, qr) in new[] { ("standard", QRCode.Create("HELLO")), ("micro", QRCode.CreateMicroQR("12345")), ("rmqr", QRCode.CreateRMQR("HELLO")) })
        {
            using var image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = 2, QuietZoneModules = 2 });
            yield return CreateImageSeed($"image-{name}", image);
        }
    }

    [FuzzTarget("barcodes-read-qrcode-image")]
    [FuzzSeedSource(nameof(GetImageSeeds))]
    [FuzzDictionary(nameof(ModuleTokens))]
    internal static void ReadQRCodeImageTarget(ReadOnlySpan<byte> data)
    {
        var (width, height, pixels) = ReadGrayPixels(data);

        using var image = Image.ImportPixelData<Gray8>(pixels, width, height);
        foreach (var result in image.ReadQRCodes())
        {
            FuzzAssert.Equal(4, result.Corners.Count, "The number of corners");
            FuzzAssert.True(result.Corners.All(corner => double.IsFinite(corner.X) && double.IsFinite(corner.Y)), "A corner is not finite");
            var center = new PointD(result.Corners.Average(corner => corner.X), result.Corners.Average(corner => corner.Y));
            FuzzAssert.True(center.X >= 0 && center.Y >= 0 && center.X <= width && center.Y <= height, $"The center {center} of a symbol is outside the image");
        }
    }

    // A QR code rendered with modules of 3 to 6 pixels, turned by a multiple of 90°, is read back
    [FuzzTarget("barcodes-read-qrcode-roundtrip")]
    [FuzzSeedSource(nameof(GetReadQRCodeRoundTripSeeds))]
    [FuzzDictionary(nameof(ReadQRCodeRoundTripTokens))]
    internal static void ReadQRCodeRoundTripTarget(byte typeByte, byte flags, string text)
    {
        var type = (QRCodeType)(typeByte % 3);
        QRCode qr;
        try
        {
            qr = type switch
            {
                QRCodeType.MicroQR => QRCode.CreateMicroQR(text),
                QRCodeType.RMQR => QRCode.CreateRMQR(text),
                _ => QRCode.Create(text),
            };
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (qr.Width * qr.Height > 80 * 80)
            return;

        using var image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = 3 + (flags % 4) });
        if ((flags & 0x30) is not 0)
        {
            image.Rotate((flags >> 4 & 3) switch { 1 => RotateMode.Rotate90, 2 => RotateMode.Rotate180, _ => RotateMode.Rotate270 });
        }

        var results = image.ReadQRCodes();
        var expected = System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(text));
        FuzzAssert.True(results.Count is 1 && results[0].Text == expected && results[0].Result.Type == type, $"The {type} code of version {qr.Version} is read as [{string.Join(", ", results.Select(result => result.Result.Type + " " + result.Text))}]");
    }

    private static IEnumerable<(string Name, byte[] Data)> Get2DImageSeeds()
    {
        foreach (var (name, barcode) in new[] { ("datamatrix", Barcode2D.CreateDataMatrix("HELLO")), ("pdf417", Barcode2D.CreatePdf417("HELLO", new Pdf417Options { Columns = 1, RowHeight = 2 })), ("aztec", Barcode2D.CreateAztec("HELLO")) })
        {
            using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 2, QuietZoneModules = 2 });
            yield return CreateImageSeed($"image-2d-{name}", image);
        }
    }

    [FuzzTarget("barcodes-read-2d-image", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(Get2DImageSeeds))]
    [FuzzDictionary(nameof(ModuleTokens))]
    internal static void Read2DImageTarget(ReadOnlySpan<byte> data)
    {
        var (width, height, pixels) = ReadGrayPixels(data);

        using var image = Image.ImportPixelData<Gray8>(pixels, width, height);
        foreach (var result in image.ReadBarcodes2D())
        {
            FuzzAssert.Equal(4, result.Corners.Count, "The number of corners");
            FuzzAssert.True(result.Corners.All(corner => double.IsFinite(corner.X) && double.IsFinite(corner.Y)), "A corner is not finite");
            var center = new PointD(result.Corners.Average(corner => corner.X), result.Corners.Average(corner => corner.Y));
            FuzzAssert.True(center.X >= -1 && center.Y >= -1 && center.X <= width + 1 && center.Y <= height + 1, $"The center {center} of a symbol is outside the image");
        }
    }

    // A Data Matrix, PDF417 or Aztec symbol rendered with modules of 3 to 6 pixels, turned by a multiple of 90°, is read back
    [FuzzTarget("barcodes-read-2d-roundtrip")]
    [FuzzSeedSource(nameof(GetRead2DRoundTripSeeds))]
    [FuzzDictionary(nameof(Read2DRoundTripTokens))]
    internal static void Read2DRoundTripTarget(byte typeByte, byte flags, string text)
    {
        var type = (Barcode2DType)(typeByte % 3);
        Barcode2D barcode;
        try
        {
            barcode = type switch
            {
                Barcode2DType.DataMatrix => Barcode2D.CreateDataMatrix(text),
                Barcode2DType.Pdf417 => Barcode2D.CreatePdf417(text),
                _ => Barcode2D.CreateAztec(text),
            };
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (barcode.Width * barcode.Height > 100 * 100)
            return;

        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 3 + (flags % 4) });
        if ((flags & 0x30) is not 0)
        {
            image.Rotate((flags >> 4 & 3) switch { 1 => RotateMode.Rotate90, 2 => RotateMode.Rotate180, _ => RotateMode.Rotate270 });
        }

        var results = image.ReadBarcodes2D();
        var expected = Barcode2DDecoder.Decode(barcode).Text;
        FuzzAssert.True(results.Count is 1 && results[0].Text == expected && results[0].Result.Type == type, $"The {type} symbol of {barcode.Width}x{barcode.Height} modules is read as [{string.Join(", ", results.Select(result => result.Result.Type + " " + result.Text))}]");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLinearImageSeeds()
    {
        foreach (var (name, barcode) in new[] { ("ean13", Barcode.CreateEan13("590123412345")), ("code128", Barcode.CreateCode128("AB12")), ("databar", Barcode.CreateGs1DataBarLimited("1501234567890")) })
        {
            using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 8, QuietZoneModules = 4 });
            yield return CreateImageSeed($"image-linear-{name}", image);
        }
    }

    [FuzzTarget("barcodes-read-linear-image")]
    [FuzzSeedSource(nameof(GetLinearImageSeeds))]
    [FuzzDictionary(nameof(ModuleTokens))]
    internal static void ReadLinearImageTarget(ReadOnlySpan<byte> data)
    {
        var (width, height, pixels) = ReadGrayPixels(data);

        using var image = Image.ImportPixelData<Gray8>(pixels, width, height);
        foreach (var result in image.ReadBarcodes())
        {
            FuzzAssert.Equal(4, result.Corners.Count, "The number of corners");
            FuzzAssert.True(result.Corners.All(corner => corner.X >= -1 && corner.Y >= -1 && corner.X <= width + 1 && corner.Y <= height + 1), "A corner is outside the image");
        }
    }

    // A linear barcode rendered with modules of 2 to 4 pixels, turned by a multiple of 90°, is read back
    [FuzzTarget("barcodes-read-linear-roundtrip")]
    [FuzzSeedSource(nameof(GetReadLinearRoundTripSeeds))]
    [FuzzDictionary(nameof(ReadLinearRoundTripTokens))]
    internal static void ReadLinearRoundTripTarget(byte kindByte, byte flags, string text)
    {
        var kind = kindByte % 4;
        Barcode barcode;
        try
        {
            barcode = kind switch
            {
                0 => Barcode.CreateEan13(text),
                1 => Barcode.CreateCode128(text),
                2 => Barcode.CreateCode39(text, includeChecksum: true),
                _ => Barcode.CreateItf(text),
            };
        }
        catch (ArgumentException)
        {
            return;
        }

        // The image reader reads ITF symbols of 6 digits or more: shorter ones are mostly the patterns of other things
        if (barcode.Width > 400 || (barcode.Type is BarcodeType.Itf && barcode.Text.Length < 6))
            return;

        // The reader needs the bars of the symbologies with a weak check (Code 39, ITF) to be at least 4% of the length of
        // the barcode high: the bars are 6% of it (fuzz regression: 40 pixels of a Code 39 barcode of 1168 pixels)
        var moduleWidth = 2 + (flags % 3);
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = moduleWidth, ModuleHeight = Math.Max(40, Math.Ceiling(barcode.Width * moduleWidth * 0.06)) });
        if ((flags & 0x30) is not 0)
        {
            image.Rotate((flags >> 4 & 3) switch { 1 => RotateMode.Rotate90, 2 => RotateMode.Rotate180, _ => RotateMode.Rotate270 });
        }

        var results = image.ReadBarcodes();
        var expected = barcode.Type is BarcodeType.Ean13 && barcode.Text[0] == '0' ? barcode.Text[1..] : barcode.Text;
        FuzzAssert.True(results.Count is 1 && results[0].Text == expected, $"The {barcode.Type} barcode '{barcode.Text}' is read as [{string.Join(", ", results.Select(result => result.Result.Type + " " + result.Text))}]");
    }

    // The seeds of the photograph target: the 3 symbologies, with no distortion, then with each distortion
    private static IEnumerable<(string Name, byte[] Data)> GetPhotoSeeds()
    {
        byte[][] distortions = [[0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [12, 0, 0, 20, 0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0, 0, 0, 128, 0], [0, 0, 0, 0, 0, 0, 0, 0, 0, 200], [3, 30, 8, 0, 25, 4, 30, 6, 64, 120]];
        for (var type = 0; type < 3; type++)
        {
            for (var index = 0; index < distortions.Length; index++)
            {
                yield return FuzzSeed.FromText($"photo-{type}-{index}", [(byte)type, (byte)index, .. distortions[index]], SeedTexts[index % SeedTexts.Length]);
            }
        }
    }

    // A QR code, Data Matrix or Aztec symbol, photographed: in perspective, turned, blurred, under uneven lighting. The
    // readers may not read it, but what they read is its text: the error correction of these symbologies keeps the
    // misreads out.
    [FuzzTarget("barcodes-read-photo-roundtrip")]
    [FuzzSeedSource(nameof(GetPhotoSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadPhotoRoundTripTarget(ReadOnlySpan<byte> data)
    {
        var type = FuzzReader.ReadByte(ref data) % 3;
        var moduleSize = 3 + (FuzzReader.ReadByte(ref data) % 4);
        var corners = new byte[8];
        for (var i = 0; i < corners.Length; i++)
        {
            corners[i] = FuzzReader.ReadByte(ref data);
        }

        var blur = FuzzReader.ReadByte(ref data);
        var lighting = FuzzReader.ReadByte(ref data);
        var text = FuzzText.Decode(data);
        string expected;
        Image<Rgba32> image;
        try
        {
            switch (type)
            {
                case 0:
                    var qr = QRCode.Create(text);
                    if (qr.Width > 57)
                        return;

                    expected = QRCodeDecoder.Decode(qr).Text;
                    image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize });
                    break;
                default:
                    var barcode = type is 1 ? Barcode2D.CreateDataMatrix(text) : Barcode2D.CreateAztec(text);
                    if (barcode.Width > 60 || barcode.Height > 60)
                        return;

                    expected = Barcode2DDecoder.Decode(barcode).Text;
                    image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = moduleSize });
                    break;
            }
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        using (image)
        {
            // Each corner moves inward by up to a fifth of the side: the perspective of a photograph taken at an angle
            var size = image.Width;
            var maximum = size / 5.0;
            double Offset(int index) => corners[index] / 255.0 * maximum;
            var transform = ProjectiveTransform.CreateFromQuadrilateral(
                new RectangleD(0, 0, image.Width, image.Height),
                new PointD(Offset(0), Offset(1)),
                new PointD(image.Width - Offset(2), Offset(3)),
                new PointD(image.Width - Offset(4), image.Height - Offset(5)),
                new PointD(Offset(6), image.Height - Offset(7)));
            image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
            if (blur > 0)
            {
                image.GaussianBlur(blur / 255.0 * moduleSize * 0.6);
            }

            // A shadow across the image: the luminance falls from left to right
            if (lighting > 0)
            {
                var pixels = new Rgba32[image.Width * image.Height];
                image.Frames[0].CopyPixelDataTo(pixels);
                for (var i = 0; i < pixels.Length; i++)
                {
                    var factor = 1 - (lighting / 255.0 * 0.6 * (i % image.Width) / image.Width);
                    var pixel = pixels[i];
                    pixels[i] = new Rgba32((byte)(pixel.R * factor), (byte)(pixel.G * factor), (byte)(pixel.B * factor), pixel.A);
                }

                using var shaded = Image.ImportPixelData<Rgba32>(pixels, image.Width, image.Height);
                AssertNoMisread(shaded, type, expected);
                return;
            }

            AssertNoMisread(image, type, expected);
        }
    }

    private static void AssertNoMisread(Image image, int type, string expected)
    {
        var texts = type is 0 ? image.ReadQRCodes().Select(result => result.Text) : image.ReadBarcodes2D().Select(result => result.Text);
        foreach (var text in texts)
        {
            FuzzAssert.Equal(expected, text, "The text read in the photograph");
        }
    }
}
