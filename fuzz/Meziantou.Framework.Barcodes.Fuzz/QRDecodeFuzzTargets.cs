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

    private static IEnumerable<(string Name, byte[] Data)> GetRead2DRoundTripSeeds() => Barcode2DSeedTexts.SelectMany((text, index) => new[] { FuzzSeed.FromText($"roundtrip-2d-{index}", [(byte)index, (byte)(index * 37)], text), FuzzSeed.FromText($"roundtrip-2d-datamatrix-rectangle-{index}", [0, (byte)(0x40 | (index * 17 % 0x40))], text) });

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

        FuzzAssert.True(!result.IsGs1 || result.ApplicationIndicator is null, "A symbol has a single FNC1 mode indicator");
        FuzzAssert.True(result.ApplicationIndicator is null || result.Text.StartsWith(result.ApplicationIndicator, StringComparison.Ordinal), "The text starts with the application indicator");
        FuzzAssert.True(result.Type is not QRCodeType.MicroQR || (!result.IsGs1 && result.ApplicationIndicator is null), "A Micro QR code has no FNC1 mode indicator");

        // Without structured append and FNC1, the decoded segments can be encoded again, in a symbol that decodes to the same text
        if (result.StructuredAppend is null && !result.IsGs1 && result.ApplicationIndicator is null && result.Type is QRCodeType.Standard && result.Segments.Any(segment => segment.Mode is not QRCodeSegmentMode.Eci))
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

        yield return Create2DSeed("decode-pdf417-macro", Barcode2D.CreateMacroPdf417("Macro PDF417 0123456789", new Pdf417Options { Columns = 3, RowHeight = 1 }, new MacroPdf417Options { FileId = "001", FileName = "a.txt" })[0]);
        yield return Create2DSeed("decode-datamatrix-rectangle", Barcode2D.CreateDataMatrix("ABC-12345", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }));
        yield return Create2DSeed("decode-datamatrix-extension-8x96", Barcode2D.CreateDataMatrix("ABC-12345", new DataMatrixOptions { Height = 8, Width = 96 }));
        yield return Create2DSeed("decode-datamatrix-extension-26x40", Barcode2D.CreateDataMatrix("ABC-12345", new DataMatrixOptions { Height = 26, Width = 40 }));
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
        if (result.MacroPdf417 is { } info)
        {
            FuzzAssert.Equal(Barcode2DType.Pdf417, type, "The type of a symbol that has a Macro PDF417 control block");
            FuzzAssert.True(info.SegmentIndex is >= 0 and <= 99_999 && info.SegmentCount is null or (>= 1 and <= 99_999), $"The symbol {info}");
            FuzzAssert.True(info.FileId.Length % 3 is 0 && info.FileId.All(char.IsAsciiDigit), $"The file identifier {info.FileId}");
            FuzzAssert.True(info.FileSize is null or >= 0 && info.Checksum is null or (>= 0 and <= ushort.MaxValue), "The size and the checksum of the file");

            // A sequence of one symbol has the data of the symbol
            if (info.SegmentIndex is 0 && (info.SegmentCount ?? (info.IsLastSegment ? 1 : 0)) is 1)
            {
                var merged = Barcode2DDecoder.MergeMacroPdf417([result]);
                FuzzAssert.Equal((result.Text, result.EciAssignmentNumber), (merged.Text, merged.EciAssignmentNumber), "The data of a sequence of one symbol");
                FuzzAssert.True(merged.Bytes.Span.SequenceEqual(result.Bytes.Span), "The bytes of a sequence of one symbol");
            }
        }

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
        foreach (var (name, barcode) in new[] { ("datamatrix", Barcode2D.CreateDataMatrix("HELLO")), ("datamatrix-extension", Barcode2D.CreateDataMatrix("HELLO", new DataMatrixOptions { Height = 8, Width = 48 })), ("pdf417", Barcode2D.CreatePdf417("HELLO", new Pdf417Options { Columns = 1, RowHeight = 2 })), ("aztec", Barcode2D.CreateAztec("HELLO")) })
        {
            using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 2, QuietZoneModules = 2 });
            yield return CreateImageSeed($"image-2d-{name}", image);
        }

        // Each cell looks like a bullseye of an Aztec symbol
        using var checkerboard = new Image<Rgba32>(48, 48, Colors.White);
        for (var y = 0; y < checkerboard.Height; y++)
        {
            for (var x = 0; x < checkerboard.Width; x++)
            {
                if (((x / 2) + (y / 2)) % 2 is 0)
                {
                    checkerboard.Frames[0][x, y] = Colors.Black;
                }
            }
        }

        yield return CreateImageSeed("image-2d-checkerboard", checkerboard);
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

    // A Data Matrix (square, or rectangular with the sizes of the rectangular extension), PDF417 or Aztec symbol rendered with
    // modules of 3 to 6 pixels, turned by a multiple of 90°, is read back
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
                Barcode2DType.DataMatrix when (flags & 0x40) is not 0 => Barcode2D.CreateDataMatrix(text, new DataMatrixOptions { Shape = DataMatrixShape.Rectangle, AllowRectangularExtension = true }),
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
            using var photograph = Photograph(image, corners, blur, lighting, moduleSize);
            AssertNoMisread(photograph, type, expected);
        }
    }

    private static Image<Rgba32> Photograph(Image<Rgba32> image, byte[] corners, byte blur, byte lighting, int moduleSize)
    {
        // Each corner moves inward by up to a fifth of the side: the perspective of a photograph taken at an angle
        var maximum = Math.Min(image.Width, image.Height) / 5.0;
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
        var pixels = new Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        for (var i = 0; lighting > 0 && i < pixels.Length; i++)
        {
            var factor = 1 - (lighting / 255.0 * 0.6 * (i % image.Width) / image.Width);
            var pixel = pixels[i];
            pixels[i] = new Rgba32((byte)(pixel.R * factor), (byte)(pixel.G * factor), (byte)(pixel.B * factor), pixel.A);
        }

        return Image.ImportPixelData<Rgba32>(pixels, image.Width, image.Height);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQRSurfaceSeeds()
    {
        // Version, module size, arc, pitch, roll, noise
        byte[][] distortions = [[0, 1, 0, 0, 0, 0], [2, 2, 170, 180, 0, 0], [6, 1, 170, 75, 80, 0], [9, 1, 200, 180, 140, 0], [1, 3, 0, 250, 0, 0], [4, 3, 0, 5, 30, 0], [0, 3, 0, 128, 0, 150], [3, 2, 128, 160, 20, 60]];
        for (var index = 0; index < distortions.Length; index++)
        {
            yield return FuzzSeed.FromText($"surface-{index}", distortions[index], SeedTexts[index % SeedTexts.Length]);
        }
    }

    // A QR code on a curved label, photographed at an angle, with noise. The reader may not read it, but what it reads is its
    // text, where the symbol is.
    [FuzzTarget("barcodes-read-qr-surface-roundtrip")]
    [FuzzSeedSource(nameof(GetQRSurfaceSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadQRSurfaceRoundTripTarget(ReadOnlySpan<byte> data)
    {
        var version = 1 + (FuzzReader.ReadByte(ref data) % 10);
        var moduleSize = 3 + (FuzzReader.ReadByte(ref data) % 4);
        var arc = FuzzReader.ReadByte(ref data) * 90 / 255.0;
        var pitch = (FuzzReader.ReadByte(ref data) - 128) * 60 / 128.0;
        var roll = FuzzReader.ReadByte(ref data) * 360 / 256.0;
        var noise = FuzzReader.ReadByte(ref data) * 100 / 255.0;
        QRCode qrCode;
        try
        {
            qrCode = QRCode.Create(FuzzText.Decode(data), ErrorCorrectionLevel.M, new QRCodeOptions { MinimumVersion = version });
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (qrCode.Version > 10)
            return;

        var expected = QRCodeDecoder.Decode(qrCode).Text;
        using var image = PhotographCylinder(qrCode, moduleSize, arc, pitch, roll, noise, out var corners);
        foreach (var result in image.ReadQRCodes())
        {
            FuzzAssert.Equal(expected, result.Text, "The text read on the surface");
            for (var i = 0; i < 4; i++)
            {
                FuzzAssert.True(result.Corners[i].DistanceTo(corners[i]) <= 5 * moduleSize, $"The corner {i} is at {result.Corners[i]} instead of {corners[i]}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQRBentSeeds()
    {
        // Type and size, module size, bow, wave, wavelength, torn finder pattern, blur
        byte[][] distortions =
        [
            [0, 1, 128, 0, 0, 0, 0], [3, 2, 128, 100, 60, 0, 0], [12, 1, 160, 120, 100, 0, 0], [6, 2, 128, 0, 0, 1, 0], [3, 2, 128, 0, 0, 2, 0], [18, 1, 128, 0, 0, 3, 0],
            [0, 2, 128, 0, 0, 0, 245], [1, 2, 160, 0, 0, 0, 0], [1, 3, 128, 60, 40, 0, 0], [2, 2, 200, 0, 0, 0, 0], [50, 2, 170, 40, 60, 0, 0], [92, 1, 90, 0, 0, 0, 200],
        ];
        for (var index = 0; index < distortions.Length; index++)
        {
            yield return FuzzSeed.FromText($"bent-{index}", distortions[index], distortions[index][0] % 3 is 0 ? SeedTexts[index % SeedTexts.Length] : "BENT 42");
        }
    }

    // A QR code on a crumpled or bent surface, out of focus, or whose finder pattern is torn off. The reader may not read it,
    // but what it reads is its text.
    [FuzzTarget("barcodes-read-qr-bent-roundtrip")]
    [FuzzSeedSource(nameof(GetQRBentSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadQRBentRoundTripTarget(ReadOnlySpan<byte> data)
    {
        var typeAndSize = FuzzReader.ReadByte(ref data);
        var moduleSize = 3 + (FuzzReader.ReadByte(ref data) % 4);
        var bow = (FuzzReader.ReadByte(ref data) - 128) / 32.0;
        var wave = FuzzReader.ReadByte(ref data) / 170.0;
        var wavelength = 10 + (FuzzReader.ReadByte(ref data) / 8.0);
        var tornCorner = (FuzzReader.ReadByte(ref data) % 4) - 1;
        var blur = FuzzReader.ReadByte(ref data) * 0.6 / 255;
        var text = FuzzText.Decode(data);
        QRCode qrCode;
        try
        {
            var size = typeAndSize / 3;
            var (height, width) = RMQRSizes[size % RMQRSizes.Length];
            qrCode = (typeAndSize % 3) switch
            {
                0 => QRCode.Create(text, ErrorCorrectionLevel.M, new QRCodeOptions { MinimumVersion = 1 + (size % 10) }),
                1 => QRCode.CreateMicroQR(text),
                _ => QRCode.CreateRMQR(text, ErrorCorrectionLevel.M, new RMQRCodeOptions { Height = height, Width = width }),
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

        if (qrCode.Type is QRCodeType.Standard && qrCode.Version > 10)
            return;

        using var image = DrawBent(qrCode, moduleSize, bow, wave, wavelength, tornCorner, blur);
        AssertNoMisread(image, type: 0, QRCodeDecoder.Decode(qrCode).Text);
    }

    /// <summary>Draws a symbol on a surface that bends as its waves do, blurred, with one of its finder patterns torn off.</summary>
    /// <param name="qrCode">The symbol.</param>
    /// <param name="moduleSize">The size of the modules, in pixels.</param>
    /// <param name="bow">How much the middle of the rows is above their ends, in modules.</param>
    /// <param name="wave">How far the wrinkles move the modules, in modules.</param>
    /// <param name="wavelength">The distance between two wrinkles, in modules.</param>
    /// <param name="tornCorner">The finder pattern to hide: 0 for the top-left one, 1 for the top-right one, 2 for the bottom-left one, or -1.</param>
    /// <param name="blur">The standard deviation of the blur, in modules.</param>
    private static Image<Gray8> DrawBent(QRCode qrCode, double moduleSize, double bow, double wave, double wavelength, int tornCorner, double blur)
    {
        const int Margin = 8;
        const int Samples = 3;
        var width = (int)Math.Ceiling((qrCode.Width + (2 * Margin)) * moduleSize);
        var height = (int)Math.Ceiling((qrCode.Height + (2 * Margin)) * moduleSize);
        var pixels = new Gray8[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var dark = 0;
                for (var sample = 0; sample < Samples * Samples; sample++)
                {
                    if (IsDark(((x + (((sample % Samples) + 0.5) / Samples)) / moduleSize) - Margin, ((y + (((sample / Samples) + 0.5) / Samples)) / moduleSize) - Margin))
                    {
                        dark++;
                    }
                }

                pixels[(y * width) + x] = new Gray8((byte)(220 - (190 * dark / (Samples * Samples))));
            }
        }

        var image = Image.ImportPixelData<Gray8>(pixels, width, height);
        if (blur > 0)
        {
            image.GaussianBlur(blur * moduleSize);
        }

        return image;

        bool IsDark(double x, double y)
        {
            var fromMiddle = (x - (qrCode.Width / 2.0)) / (qrCode.Width / 2.0);
            var column = x + (wave * Math.Sin((y + (x / 3)) * 2 * Math.PI / wavelength));
            var row = y + (wave * Math.Sin((x - (y / 4)) * 2 * Math.PI / wavelength)) + (bow * (1 - (fromMiddle * fromMiddle)));
            if (column < 0 || row < 0 || column >= qrCode.Width || row >= qrCode.Height)
                return false;

            var isTorn = tornCorner switch
            {
                0 => column < 7 && row < 7,
                1 => column >= qrCode.Width - 7 && row < 7,
                2 => column < 7 && row >= qrCode.Height - 7,
                _ => false,
            };
            return !isTorn && qrCode[(int)row, (int)column];
        }
    }

    /// <summary>
    /// Draws a symbol stuck on a cylinder, as a camera in front of it sees it (a ray per sample): the symbol bends away from
    /// the camera on both sides, and the pitch of the camera turns its rows into curves.
    /// </summary>
    /// <param name="qrCode">The symbol.</param>
    /// <param name="moduleSize">The size of the modules nearest to the camera, in pixels.</param>
    /// <param name="arc">The angle of the cylinder the symbol covers, in degrees; 0 for a flat symbol.</param>
    /// <param name="pitch">The angle between the camera and the middle of the symbol, in degrees.</param>
    /// <param name="roll">The rotation of the camera, in degrees.</param>
    /// <param name="noise">The standard deviation of the noise of the levels.</param>
    /// <param name="corners">The corners of the symbol in the image.</param>
    private static Image<Gray8> PhotographCylinder(QRCode qrCode, double moduleSize, double arc, double pitch, double roll, double noise, out PointD[] corners)
    {
        const int QuietZone = 4;
        const int Samples = 3;
        const double Ink = 30;
        const double Paper = 220;

        // The unit is a module. The camera looks at the middle of the symbol from 2.5 times its width, the cylinder is
        // vertical, behind the symbol.
        var width = qrCode.Width;
        var cameraDistance = 2.5 * width;
        var radius = arc is 0 ? 1e6 : width / (arc * Math.PI / 180);
        var focal = moduleSize * cameraDistance;
        var (pitchSin, pitchCos) = Math.SinCos(pitch * Math.PI / 180);
        var (rollSin, rollCos) = Math.SinCos(roll * Math.PI / 180);
        var side = (int)Math.Ceiling((width + (2 * QuietZone)) * moduleSize * 1.5);
        var middle = side / 2.0;

        corners = [Project(0, 0), Project(width, 0), Project(width, width), Project(0, width)];
        var random = new Random(42);
        var pixels = new Gray8[side * side];
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                var sum = 0d;
                for (var sample = 0; sample < Samples * Samples; sample++)
                {
                    sum += GetLevel(x + (((sample % Samples) + 0.5) / Samples), y + (((sample / Samples) + 0.5) / Samples));
                }

                var level = sum / (Samples * Samples);
                if (noise > 0)
                {
#pragma warning disable CA5394 // The noise must be the same each time the input runs
                    level += noise * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
#pragma warning restore CA5394
                }

                pixels[(y * side) + x] = new Gray8((byte)Math.Clamp(Math.Round(level, MidpointRounding.AwayFromZero), 0, 255));
            }
        }

        return Image.ImportPixelData<Gray8>(pixels, side, side);

        // The position in the image of a point of the symbol
        PointD Project(double column, double row)
        {
            var angle = (column - (width / 2.0)) / radius;
            var worldX = radius * Math.Sin(angle);
            var worldY = row - (width / 2.0);
            var worldZ = radius * (1 - Math.Cos(angle));
            var cameraY = (worldY * pitchCos) - (worldZ * pitchSin);
            var cameraZ = (worldY * pitchSin) + (worldZ * pitchCos) + cameraDistance;
            var imageX = focal * worldX / cameraZ;
            var imageY = focal * cameraY / cameraZ;
            return new PointD(middle + (imageX * rollCos) - (imageY * rollSin), middle + (imageX * rollSin) + (imageY * rollCos));
        }

        double GetLevel(double x, double y)
        {
            // The ray from the camera through the point, in the axes of the cylinder
            var imageX = (((x - middle) * rollCos) + ((y - middle) * rollSin)) / focal;
            var imageY = (((y - middle) * rollCos) - ((x - middle) * rollSin)) / focal;
            var directionY = (imageY * pitchCos) + pitchSin;
            var directionZ = pitchCos - (imageY * pitchSin);
            var originY = -cameraDistance * pitchSin;
            var originZ = -cameraDistance * pitchCos;

            // The nearest intersection with x² + (z - radius)² = radius²
            var a = (imageX * imageX) + (directionZ * directionZ);
            var b = directionZ * (originZ - radius);
            var c = (originZ * originZ) - (2 * originZ * radius);
            var discriminant = (b * b) - (a * c);
            if (discriminant < 0)
                return Paper;

            // The product of the roots, more accurate than their difference for a large radius
            var distance = c / (-b + Math.Sqrt(discriminant));
            var column = (radius * Math.Asin(Math.Clamp(distance * imageX / radius, -1, 1))) + (width / 2.0);
            var row = originY + (distance * directionY) + (width / 2.0);
            return column >= 0 && row >= 0 && column < width && row < width && qrCode[(int)row, (int)column] ? Ink : Paper;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRMQRPhotoSeeds()
    {
        byte[][] distortions = [[0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 0, 60, 40, 0, 90, 40, 0, 0, 0], [0, 0, 60, 40, 60, 90, 60, 0, 64, 0], [30, 90, 0, 0, 80, 0, 0, 60, 30, 120]];
        for (var size = 0; size < 32; size += 5)
        {
            for (var index = 0; index < distortions.Length; index++)
            {
                yield return FuzzSeed.FromText($"rmqr-{size}-{index}", [(byte)size, (byte)(index + 1), .. distortions[index]], "P42");
            }
        }
    }

    // An rMQR code, photographed as the symbols of the previous target.
    [FuzzTarget("barcodes-read-rmqr-photo-roundtrip")]
    [FuzzSeedSource(nameof(GetRMQRPhotoSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadRMQRPhotoRoundTripTarget(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<int> heights = [7, 9, 11, 13, 15, 17];
        ReadOnlySpan<int> widths = [27, 43, 59, 77, 99, 139];
        var size = FuzzReader.ReadByte(ref data) % 36;
        var moduleSize = 3 + (FuzzReader.ReadByte(ref data) % 4);
        var corners = new byte[8];
        for (var i = 0; i < corners.Length; i++)
        {
            corners[i] = FuzzReader.ReadByte(ref data);
        }

        var blur = FuzzReader.ReadByte(ref data);
        var lighting = FuzzReader.ReadByte(ref data);
        QRCode qrCode;
        try
        {
            qrCode = QRCode.CreateRMQR(FuzzText.Decode(data), ErrorCorrectionLevel.M, new RMQRCodeOptions { Height = heights[size / 6], Width = widths[size % 6] });
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var expected = QRCodeDecoder.Decode(qrCode).Text;
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize }).CloneAs<Rgba32>();
        using var photograph = Photograph(image, corners, blur, lighting, moduleSize);
        AssertNoMisread(photograph, type: 0, expected);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMicroQRPhotoSeeds()
    {
        string[] texts = ["12345", "HELLO", "hello mic", "hello micro qr"];
        byte[][] distortions = [[0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 0, 60, 40, 200, 220, 40, 90, 0, 0], [0, 0, 120, 80, 240, 250, 60, 130, 64, 0], [90, 90, 0, 0, 80, 0, 0, 60, 30, 120]];
        for (var text = 0; text < texts.Length; text++)
        {
            for (var index = 0; index < distortions.Length; index++)
            {
                yield return FuzzSeed.FromText($"micro-{text}-{index}", [(byte)(index + 1), .. distortions[index]], texts[text]);
            }
        }
    }

    // A Micro QR code, photographed as the symbols of the previous target.
    [FuzzTarget("barcodes-read-micro-qr-photo-roundtrip")]
    [FuzzSeedSource(nameof(GetMicroQRPhotoSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadMicroQRPhotoRoundTripTarget(ReadOnlySpan<byte> data)
    {
        var moduleSize = 3 + (FuzzReader.ReadByte(ref data) % 4);
        var corners = new byte[8];
        for (var i = 0; i < corners.Length; i++)
        {
            corners[i] = FuzzReader.ReadByte(ref data);
        }

        var blur = FuzzReader.ReadByte(ref data);
        var lighting = FuzzReader.ReadByte(ref data);
        QRCode qrCode;
        try
        {
            qrCode = QRCode.CreateMicroQR(FuzzText.Decode(data));
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var expected = QRCodeDecoder.Decode(qrCode).Text;
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize });
        using var photograph = Photograph(image, corners, blur, lighting, moduleSize);
        AssertNoMisread(photograph, type: 0, expected);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdf417PhotoSeeds()
    {
        byte[][] distortions = [[0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 0, 60, 40, 60, 40, 0, 0, 0, 0], [0, 0, 60, 90, 90, 60, 20, 0, 64, 0], [30, 90, 0, 0, 0, 0, 0, 60, 30, 120]];
        for (var index = 0; index < SeedTexts.Length; index++)
        {
            yield return FuzzSeed.FromText($"pdf417-{index}", [(byte)index, (byte)index, (byte)(index * 23), .. distortions[index % distortions.Length]], SeedTexts[index]);
        }
    }

    // A PDF417 symbol, turned by any angle and photographed as the symbols of the previous targets
    [FuzzTarget("barcodes-read-pdf417-photo-roundtrip")]
    [FuzzSeedSource(nameof(GetPdf417PhotoSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadPdf417PhotoRoundTripTarget(ReadOnlySpan<byte> data)
    {
        var columns = 1 + (FuzzReader.ReadByte(ref data) % 8);
        var moduleSize = 2 + (FuzzReader.ReadByte(ref data) % 3);
        var angle = FuzzReader.ReadByte(ref data) * 360 / 256.0;
        var corners = new byte[8];
        for (var i = 0; i < corners.Length; i++)
        {
            corners[i] = FuzzReader.ReadByte(ref data);
        }

        var blur = FuzzReader.ReadByte(ref data);
        var lighting = FuzzReader.ReadByte(ref data);
        Barcode2D barcode;
        try
        {
            barcode = Barcode2D.CreatePdf417(FuzzText.Decode(data), new Pdf417Options { Columns = columns });
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (barcode.Height > 120)
            return;

        var expected = Barcode2DDecoder.Decode(barcode).Text;
        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = moduleSize }).CloneAs<Rgba32>();
        image.Rotate(angle, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
        using var photograph = Photograph(image, corners, blur, lighting, moduleSize);
        AssertNoMisread(photograph, type: 1, expected);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStretchedDataMatrixSeeds()
    {
        for (var index = 0; index < SeedTexts.Length; index++)
        {
            yield return FuzzSeed.FromText($"stretched-{index}", [(byte)index, 0, 0, 0, 1, 1, 2, 2, 2, 0, 0, 0, 0, 1, 1, 1, 1], SeedTexts[index]);
        }
    }

    // A Data Matrix symbol whose columns and rows have different sizes: the reader may not read it, but what it reads is its text
    [FuzzTarget("barcodes-read-stretched-data-matrix")]
    [FuzzSeedSource(nameof(GetStretchedDataMatrixSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadStretchedDataMatrixTarget(ReadOnlySpan<byte> data)
    {
        const int Margin = 16;
        var rotation = FuzzReader.ReadByte(ref data) % 4;
        var columnSizes = new byte[8];
        var rowSizes = new byte[8];
        for (var i = 0; i < 16; i++)
        {
            (i < 8 ? columnSizes : rowSizes)[i % 8] = FuzzReader.ReadByte(ref data);
        }

        Barcode2D barcode;
        try
        {
            barcode = Barcode2D.CreateDataMatrix(FuzzText.Decode(data));
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (barcode.Width > 60)
            return;

        var expected = Barcode2DDecoder.Decode(barcode).Text;
        var columns = GetEdges(barcode.Width, columnSizes);
        var rows = GetEdges(barcode.Height, rowSizes);
        var width = columns[^1] + Margin;
        var pixels = new Rgba32[width * (rows[^1] + Margin)];
        Array.Fill(pixels, Colors.White);
        for (var row = 0; row < barcode.Height; row++)
        {
            for (var column = 0; column < barcode.Width; column++)
            {
                for (var y = rows[row]; y < rows[row + 1] && barcode[row, column]; y++)
                {
                    pixels.AsSpan((y * width) + columns[column], columns[column + 1] - columns[column]).Fill(Colors.Black);
                }
            }
        }

        using var image = Image.ImportPixelData<Rgba32>(pixels, width, rows[^1] + Margin);
        if (rotation is not 0)
        {
            image.Rotate(rotation switch { 1 => RotateMode.Rotate90, 2 => RotateMode.Rotate180, _ => RotateMode.Rotate270 });
        }

        AssertNoMisread(image, type: 1, expected);

        // Modules of 3 to 6 pixels: each size is the one of an eighth of the symbol
        static int[] GetEdges(int count, byte[] sizes)
        {
            var edges = new int[count + 1];
            edges[0] = Margin;
            for (var i = 0; i < count; i++)
            {
                edges[i + 1] = edges[i] + 3 + (sizes[i * sizes.Length / count] % 4);
            }

            return edges;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSmallModuleSeeds()
    {
        for (var kind = 0; kind < 8; kind++)
        {
            for (var size = 0; size < 3; size++)
            {
                yield return FuzzSeed.FromText($"small-{kind}-{size}", [(byte)kind, (byte)(60 + (size * 70)), (byte)(118 + (size * 9)), 140], kind is 6 ? "590123412345" : SeedTexts[0]);
            }
        }
    }

    // A symbol of a low-resolution photograph, whose modules are 1 to 3 pixels wide: the reader enlarges the image. The
    // smallest ones are not always read, but must not be read as something else.
    [FuzzTarget("barcodes-read-small-modules")]
    [FuzzSeedSource(nameof(GetSmallModuleSeeds))]
    [FuzzDictionary(nameof(ReadPhotoRoundTripTokens))]
    internal static void ReadSmallModulesTarget(ReadOnlySpan<byte> data)
    {
        const int ModuleSize = 8;
        var kind = FuzzReader.ReadByte(ref data) % 8;
        var targetSize = 1 + (FuzzReader.ReadByte(ref data) / 127.5);
        var angle = (FuzzReader.ReadByte(ref data) - 128) / 8.0;
        var blur = FuzzReader.ReadByte(ref data) / 255.0 * ModuleSize * 0.5;
        var text = FuzzText.Decode(data);
        string expected;
        Image<Rgba32> image;
        try
        {
            switch (kind)
            {
                case < 3:
                    var qrCode = kind switch { 0 => QRCode.Create(text), 1 => QRCode.CreateMicroQR(text), _ => QRCode.CreateRMQR(text) };
                    if (qrCode.Width > 80)
                        return;

                    expected = QRCodeDecoder.Decode(qrCode).Text;
                    image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = ModuleSize });
                    break;
                case < 6:
                    var symbol = kind switch { 3 => Barcode2D.CreateDataMatrix(text), 4 => Barcode2D.CreateAztec(text), _ => Barcode2D.CreatePdf417(text) };
                    if (symbol.Width > 140 || symbol.Height > 80)
                        return;

                    expected = Barcode2DDecoder.Decode(symbol).Text;
                    image = symbol.ToImage(new Barcode2DRenderOptions { ModuleSize = ModuleSize });
                    break;
                default:
                    var barcode = kind is 6 ? Barcode.CreateEan13(text) : Barcode.CreateCode128(text);
                    if (barcode.Width > 200)
                        return;

                    expected = barcode.Type is BarcodeType.Ean13 && barcode.Text[0] == '0' ? barcode.Text[1..] : barcode.Text;
                    image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = ModuleSize, ModuleHeight = 400 });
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
            image.Rotate(angle, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
            if (blur > 0)
            {
                image.GaussianBlur(blur);
            }

            image.Resize(new ResizeOptions(Math.Max(1, (int)(image.Width * targetSize / ModuleSize)), Math.Max(1, (int)(image.Height * targetSize / ModuleSize))));
            if (kind < 6)
            {
                AssertNoMisread(image, kind < 3 ? 0 : 1, expected);
                return;
            }

            // The blurred bars can look like a symbol of the symbologies whose check is weak or missing
            foreach (var result in image.ReadBarcodes().Where(result => result.Result.Type is not (BarcodeType.Code39 or BarcodeType.Codabar or BarcodeType.Itf or BarcodeType.Gs1DataBarLimited)))
            {
                FuzzAssert.Equal(expected, result.Text, "The text read in the small barcode");
            }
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
