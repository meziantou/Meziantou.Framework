using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.Barcodes;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Typography;
using Meziantou.Framework.Imaging.VectorGraphics;
using Meziantou.Framework.VectorGraphics;

namespace Meziantou.Framework.Imaging.Barcodes.Tests;

public sealed class ImageRendererTests
{
    [Fact]
    public void ReadmeExample_QRCodeToImage()
    {
        #region ImagingBarcodes_QRCodeToImage
        var qrCode = QRCode.Create("https://www.meziantou.net", ErrorCorrectionLevel.M);

        // Default options: 10 pixels per module, a 4-module quiet zone, black on white
        using var image = qrCode.ToImage();
        Assert.Equal((330, 330), (image.Width, image.Height));

        // Save to a file (image.Save("qrcode.webp", new WebPEncoder())) or to a stream
        using var webp = new MemoryStream();
        image.Save(webp, new WebPEncoder());

        // Custom options, the same as the SVG renderer takes: any paint, and no background
        using var customImage = qrCode.ToImage(new QRCodeRenderOptions
        {
            ModuleSize = 4,
            QuietZoneModules = 2,
            DarkPaint = new SceneColor(0x00, 0x33, 0x66),
            LightPaint = null,
        });
        Assert.Equal((116, 116), (customImage.Width, customImage.Height));
        Assert.Equal(Colors.Transparent, customImage.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(0x00, 0x33, 0x66), customImage.Frames[0][8, 8]);

        // An indexed PNG stores the two colors in a palette
        using var png = new MemoryStream();
        customImage.Save(png, new PngEncoder { PixelLayout = PngPixelLayout.Indexed });
        #endregion
    }

    [Fact]
    public void ReadmeExample_BarcodeToImage()
    {
        #region ImagingBarcodes_BarcodeToImage
        var barcode = Barcode.CreateEan13("5901234123457");
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 3, ModuleHeight = 100 });
        Assert.Equal((351, 100), (image.Width, image.Height));
        #endregion
    }

    [Fact]
    public void ReadmeExample_Barcode2DToImage()
    {
        #region ImagingBarcodes_Barcode2DToImage
        var dataMatrix = Barcode2D.CreateDataMatrix("https://www.meziantou.net");

        // Default options: 4 pixels per module and a 2-module quiet zone
        using var image = dataMatrix.ToImage();
        Assert.Equal((104, 104), (image.Width, image.Height));

        // Draw a PDF417 symbol at the bottom of a ticket
        var pdf417 = Barcode2D.CreatePdf417("TICKET 0042", new Pdf417Options { Columns = 3 });
        var options = new Barcode2DRenderOptions { ModuleSize = 2 };
        var size = Barcode2DImageRenderer.MeasureBarcode2D(pdf417, options);
        using var ticket = new Image<Rgba32>(400, 200, Colors.White);
        ticket.Draw(canvas => canvas.DrawBarcode2D(pdf417, new PointD((400 - size.Width) / 2, 200 - 16 - size.Height), options));
        #endregion

        Assert.Equal(((17 * (3 + 4)) + 1 + 4) * 2, size.Width);
        Assert.Equal(Colors.Black, ticket.Frames[0][(int)((400 - size.Width) / 2) + 4, 200 - 16 - 4 - 1]);
    }

    [Fact]
    public void ReadmeExample_DrawQRCode()
    {
        #region ImagingBarcodes_DrawQRCode
        using var ticket = new Image<Rgba32>(400, 200, Colors.White); // or Image.Load<Rgba32>("ticket.png")
        var qrCode = QRCode.Create("TICKET-0042");
        var options = new QRCodeRenderOptions { ModuleSize = 4, QuietZoneModules = 2 };

        // The size of the drawing, quiet zone included, to lay out the page before drawing
        var size = QRCodeImageRenderer.MeasureQRCode(qrCode, options);
        Assert.Equal((100, 100), (size.Width, size.Height)); // (21 modules + 2 x 2) x 4 pixels

        // Drawn as a vector shape: the transform and the clip of the canvas apply, any brush works
        ticket.Draw(canvas => canvas.DrawQRCode(qrCode, new PointD(400 - 16 - size.Width, 16), options));
        Assert.Equal(Colors.Black, ticket.Frames[0][284 + 8, 16 + 8]); // the top-left finder pattern, after the 8-pixel quiet zone

        // Save to a file (ticket.Save("ticket-with-qrcode.png")) or to a stream
        using var png = new MemoryStream();
        ticket.Save(png, new PngEncoder());
        #endregion

        DocumentationImages.AssertImage("DrawQRCode", ticket);
    }

    [Fact]
    public void ReadmeExample_DrawBarcode()
    {
        #region ImagingBarcodes_DrawBarcode
        var barcode = Barcode.CreateEan13("590123412345");
        var options = new BarcodeRenderOptions
        {
            ModuleWidth = 2,
            ModuleHeight = 60,
            QuietZoneModules = 9,
            DarkPaint = new SceneColor(0x00, 0x33, 0x66),
            Text = new BarcodeTextOptions { Fonts = BarcodeFonts.OcrB, FontSize = 24 }, // prints the digits of barcode.Text in groups under the bars
        };

        var size = BarcodeImageRenderer.MeasureBarcode(barcode, options);
        Assert.Equal(226, size.Width); // (95 modules + 2 x 9) x 2 pixels

        using var label = new Image<Rgba32>(300, 140, Colors.White);
        label.Draw(canvas => canvas.DrawBarcode(barcode, new PointD(20, 20), options));
        Assert.Equal(new Rgba32(0x00, 0x33, 0x66), label.Frames[0][20 + 18, 50]); // the first guard bar
        #endregion

        DocumentationImages.AssertImage("DrawBarcode", label);
    }

    [Fact]
    public void Documentation_GradientQRCode()
    {
        #region ImagingBarcodes_GradientQRCode
        var qrCode = QRCode.Create("https://www.meziantou.net", ErrorCorrectionLevel.Q);

        // The paints are in the coordinates of the scene: (0, 0) is the top-left corner of the quiet zone, and the
        // gradient goes across the whole symbol
        var options = new QRCodeRenderOptions
        {
            ModuleSize = 5,
            QuietZoneModules = 2,
            DarkPaint = new LinearGradientPaint(0, 0, 165, 165, [new SceneGradientStop(0, new SceneColor(0x7c, 0x3a, 0xed)), new SceneGradientStop(1, new SceneColor(0x0e, 0x74, 0x90))]),
        };

        using var image = qrCode.ToImage(options);
        #endregion

        DocumentationImages.AssertImage("GradientQRCode", image);
    }

    [Fact]
    public void Documentation_OcrFonts()
    {
        #region ImagingBarcodes_OcrFonts
        // The TrueType files of the fonts, loaded with Meziantou.Framework.Imaging
        var ocrA = Font.Load(BarcodeFonts.OcrA.Faces[0].Data.Span);
        var ocrB = Font.Load(BarcodeFonts.OcrB.Faces[0].Data.Span);

        using var image = new Image<Rgba32>(280, 72, Colors.White);
        image.Draw(canvas =>
        {
            var ink = new SolidBrush(Colors.Black);
            canvas.FillText(ink, "OCR-A 0123456789", ocrA, size: 24, new PointD(8, 6));
            canvas.FillText(ink, "OCR-B 0123456789", ocrB, size: 24, new PointD(8, 38));
        });
        #endregion

        DocumentationImages.AssertImage("OcrFonts", image);
    }

    public static TheoryData<QRCodeType, int, int> QRCodeLayouts()
    {
        var data = new TheoryData<QRCodeType, int, int>();
        foreach (var type in new[] { QRCodeType.Standard, QRCodeType.MicroQR, QRCodeType.RMQR })
        {
            // A module size of 1 with no quiet zone gives widths that are not a multiple of 8,
            // which the 1-bit PNG renderer packs differently from whole bytes.
            foreach (var moduleSize in new[] { 1, 2, 3, 7 })
            {
                foreach (var quietZoneModules in new[] { 0, 1, 4 })
                {
                    data.Add(type, moduleSize, quietZoneModules);
                }
            }
        }

        return data;
    }

    public static TheoryData<BarcodeType, int, int, int> BarcodeLayouts()
    {
        var data = new TheoryData<BarcodeType, int, int, int>();
        foreach (var type in Enum.GetValues<BarcodeType>())
        {
            data.Add(type, 1, 1, 0);
            data.Add(type, 2, 80, 10);
            data.Add(type, 3, 5, 1);
        }

        return data;
    }

    [Fact]
    public void QRCode_ToImage_DefaultOptions_UsesModuleSize10_QuietZone4()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        using var image = qr.ToImage();

        Assert.Equal(290, image.Width);
        Assert.Equal(290, image.Height);
        Assert.Equal(1, image.Frames.Count);

        var pixels = GetPixels(image);
        Assert.Equal(Colors.White, pixels[0]);
        Assert.Equal(Colors.Black, pixels[(40 * 290) + 40]); // Top-left corner of the finder pattern
    }

    [Theory]
    [MemberData(nameof(QRCodeLayouts))]
    public void QRCode_ToImage_PixelsMatchTheModuleMatrix(QRCodeType type, int moduleSize, int quietZoneModules)
    {
        var qr = CreateSample(type);
        using var image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize, QuietZoneModules = quietZoneModules });

        Assert.Equal((qr.Width + (2 * quietZoneModules)) * moduleSize, image.Width);
        Assert.Equal((qr.Height + (2 * quietZoneModules)) * moduleSize, image.Height);

        var pixels = GetPixels(image);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var row = (y / moduleSize) - quietZoneModules;
                var column = (x / moduleSize) - quietZoneModules;
                var expected = row >= 0 && row < qr.Height && column >= 0 && column < qr.Width && qr[row, column] ? Colors.Black : Colors.White;
                if (expected != pixels[(y * image.Width) + x])
                {
                    Assert.Fail($"Pixel ({x}, {y}) is {pixels[(y * image.Width) + x]} but module ({column}, {row}) is {expected}.");
                }
            }
        }
    }

    [Theory]
    [InlineData(ErrorCorrectionLevel.L, 15, 0)]
    [InlineData(ErrorCorrectionLevel.M, 20, 1)]
    [InlineData(ErrorCorrectionLevel.Q, 25, 1)]
    [InlineData(ErrorCorrectionLevel.H, 30, 1)]
    public void QRCode_ToImage_LogoOnClearedModules_IsDecoded(ErrorCorrectionLevel level, int sizePercent, int margin)
    {
        // The largest logo each level recovers, for 120 characters (versions 6 to 11): the logo is dark in its middle
        var data = new string('a', 120);
        var qr = QRCode.Create(data, level);
        using var logo = new Image<Rgba32>(32, 32, Colors.White);
        logo.Draw(canvas => canvas.FillCircle(new SolidBrush(new Rgba32(0x25, 0x63, 0xeb)), new PointD(16, 16), 14));
        using var logoStream = new MemoryStream();
        logo.Save(logoStream, new PngEncoder());
        var options = new QRCodeRenderOptions
        {
            ModuleSize = 4,
            Logo = new BarcodeLogo(logoStream.ToArray()) { SizePercent = sizePercent, MarginModules = margin, BackdropPaint = new SceneColor(0xf0, 0xf0, 0xf0), BackdropCornerRadius = 1 },
        };

        using var image = qr.ToImage(options);

        var result = Assert.Single(image.ReadQRCodes());
        Assert.Equal(data, result.Text);
        Assert.Equal(level, result.Result.ErrorCorrectionLevel);
    }

    [Fact]
    public void QRCode_ToImage_UsesCustomColors()
    {
        var qr = QRCode.Create("SCAN ME", ErrorCorrectionLevel.L);
        var dark = new Rgba32(0x00, 0x33, 0x66, 0xC0);
        var light = Colors.Transparent;

        using var image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = 3, QuietZoneModules = 1, DarkPaint = Paint(dark), LightPaint = null });

        var pixels = GetPixels(image);
        Assert.Equal(light, pixels[0]);
        Assert.Equal(dark, pixels[(3 * image.Width) + 3]);
        Assert.All(pixels, pixel => Assert.True(pixel == dark || pixel == light, $"Unexpected pixel {pixel}"));
    }

    [Fact]
    public void QRCode_ToImage_IndexedPngRoundTrip()
    {
        var qr = QRCode.CreateRMQR("https://example.com", ErrorCorrectionLevel.M);
        using var image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = 2, LightPaint = null });

        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder { PixelLayout = PngPixelLayout.Indexed });

        AssertSamePixels(stream.ToArray(), image);
    }

    [Fact]
    public void QRCode_ToImage_CanBeDrawnOntoAnotherImage()
    {
        var qr = QRCode.Create("TICKET-0042", ErrorCorrectionLevel.L);
        using var qrImage = qr.ToImage(new QRCodeRenderOptions { ModuleSize = 1, QuietZoneModules = 0 });
        using var ticket = new Image<Rgba32>(qrImage.Width + 32, qrImage.Height + 32, Colors.Red);

        ticket.Draw(canvas => canvas.DrawImage(qrImage.Frames[0], new PointD(16, 16)));

        var expected = GetPixels(qrImage);
        var actual = GetPixels(ticket);
        Assert.Equal(Colors.Red, actual[0]);
        for (var y = 0; y < qrImage.Height; y++)
        {
            for (var x = 0; x < qrImage.Width; x++)
            {
                Assert.Equal(expected[(y * qrImage.Width) + x], actual[((y + 16) * ticket.Width) + x + 16]);
            }
        }
    }

    [Fact]
    public void QRCode_ToImage_NullQRCode_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodeImageRenderer.ToImage(qrCode: null!));
    }

    [Fact]
    public void QRCode_ToImage_NullOptions_UsesTheDefaults()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        using var image = qr.ToImage(options: null);

        Assert.Equal((290, 290), (image.Width, image.Height));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void QRCode_ToImage_InvalidModuleSize_Throws(int moduleSize)
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);

        Assert.Throws<ArgumentOutOfRangeException>(() => qr.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize }));
    }

    [Fact]
    public void QRCode_ToImage_NegativeQuietZone_Throws()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);

        Assert.Throws<ArgumentOutOfRangeException>(() => qr.ToImage(new QRCodeRenderOptions { QuietZoneModules = -1 }));
    }

    [Fact]
    public void QRCode_ToImage_DimensionsTooLarge_Throws()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => qr.ToImage(new QRCodeRenderOptions { ModuleSize = int.MaxValue }));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void Barcode_ToImage_DefaultOptions()
    {
        var barcode = Barcode.CreateCode128("Hello");
        using var image = barcode.ToImage();

        Assert.Equal((barcode.Width + 20) * 2, image.Width);
        Assert.Equal(barcode.Height * 80, image.Height);

        var pixels = GetPixels(image);
        Assert.Equal(Colors.White, pixels[0]);
        Assert.Equal(Colors.Black, pixels[20]); // Code 128 starts with a bar
    }

    [Theory]
    [MemberData(nameof(BarcodeLayouts))]
    public void Barcode_ToImage_PixelsMatchTheModules(BarcodeType type, int moduleWidth, int moduleHeight, int quietZoneModules)
    {
        var barcode = CreateSample(type);
        using var expected = CreateExpectedImage(barcode, moduleWidth, moduleHeight, quietZoneModules);

        using var actual = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = moduleWidth, ModuleHeight = moduleHeight, QuietZoneModules = quietZoneModules });

        AssertDrawnAt(expected, actual, 0, 0);
    }

    [Fact]
    public void Barcode_ToImage_UsesCustomColors()
    {
        var barcode = Barcode.CreateEan13("5901234123457", extension: "12");
        var dark = new Rgba32(0x10, 0x20, 0x30);
        var light = new Rgba32(0xF0, 0xE0, 0xD0, 0x80);

        using var image = barcode.ToImage(new BarcodeRenderOptions { DarkPaint = Paint(dark), LightPaint = Paint(light) });

        var pixels = GetPixels(image);
        Assert.Contains(dark, pixels);
        Assert.Contains(light, pixels);
        Assert.All(pixels, pixel => Assert.True(pixel == dark || pixel == light, $"Unexpected pixel {pixel}"));
    }

    [Fact]
    public void Barcode_ToImage_NullBarcode_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => BarcodeImageRenderer.ToImage(barcode: null!));
    }

    [Fact]
    public void Barcode_ToImage_NullOptions_UsesTheDefaults()
    {
        var barcode = Barcode.CreateCode39("ABC");
        using var image = barcode.ToImage(options: null);

        Assert.Equal(((barcode.Width + 20) * 2, 80), (image.Width, image.Height));
    }

    [Fact]
    public void Barcode_ToImage_InvalidModuleWidth_Throws()
    {
        var barcode = Barcode.CreateCode39("ABC");

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 0 }));
    }

    [Fact]
    public void Barcode_ToImage_InvalidModuleHeight_Throws()
    {
        var barcode = Barcode.CreateCode39("ABC");

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToImage(new BarcodeRenderOptions { ModuleHeight = 0 }));
    }

    [Fact]
    public void Barcode_ToImage_NegativeQuietZone_Throws()
    {
        var barcode = Barcode.CreateCode39("ABC");

        Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToImage(new BarcodeRenderOptions { QuietZoneModules = -1 }));
    }

    [Fact]
    public void Barcode_ToImage_DimensionsTooLarge_Throws()
    {
        var barcode = Barcode.CreateCode39("ABC");

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = int.MaxValue }));
        Assert.Equal("options", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(QRCodeLayouts))]
    public void DrawQRCode_PixelsMatchTheModules(QRCodeType type, int moduleSize, int quietZoneModules)
    {
        var qr = CreateSample(type);
        using var expected = CreateExpectedImage(qr, moduleSize, quietZoneModules);
        var options = new QRCodeRenderOptions { ModuleSize = moduleSize, QuietZoneModules = quietZoneModules };

        using var actual = new Image<Rgba32>(expected.Width + 20, expected.Height + 20, Colors.Red);
        var bounds = DrawOn(actual, (qr, options), static (canvas, state) => canvas.DrawQRCode(state.qr, new PointD(10, 10), state.options));

        Assert.Equal(new RectangleD(10, 10, expected.Width, expected.Height), bounds);
        Assert.Equal(bounds, Offset(QRCodeImageRenderer.MeasureQRCode(qr, options), 10, 10));
        AssertDrawnAt(expected, actual, 10, 10);
    }

    [Theory]
    [MemberData(nameof(BarcodeLayouts))]
    public void DrawBarcode_PixelsMatchTheModules(BarcodeType type, int moduleWidth, int moduleHeight, int quietZoneModules)
    {
        var barcode = CreateSample(type);
        using var expected = CreateExpectedImage(barcode, moduleWidth, moduleHeight, quietZoneModules);
        var options = new BarcodeRenderOptions { ModuleWidth = moduleWidth, ModuleHeight = moduleHeight, QuietZoneModules = quietZoneModules };

        using var actual = new Image<Rgba32>(expected.Width + 20, expected.Height + 20, Colors.Red);
        var bounds = DrawOn(actual, (barcode, options), static (canvas, state) => canvas.DrawBarcode(state.barcode, new PointD(10, 10), state.options));

        Assert.Equal(new RectangleD(10, 10, expected.Width, expected.Height), bounds);
        Assert.Equal(bounds, Offset(BarcodeImageRenderer.MeasureBarcode(barcode, options), 10, 10));
        AssertDrawnAt(expected, actual, 10, 10);
    }

    [Fact]
    public void DrawQRCode_NullLightBrush_KeepsTheBackground()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        var options = new QRCodeRenderOptions { ModuleSize = 2, QuietZoneModules = 1, LightPaint = null };

        using var actual = new Image<Rgba32>(50, 50, Colors.Red);
        DrawOn(actual, (qr, options), static (canvas, state) => canvas.DrawQRCode(state.qr, default, state.options));

        var pixels = GetPixels(actual);
        for (var y = 0; y < actual.Height; y++)
        {
            for (var x = 0; x < actual.Width; x++)
            {
                var row = (y / 2) - 1;
                var column = (x / 2) - 1;
                var isDark = row >= 0 && row < qr.Height && column >= 0 && column < qr.Width && qr[row, column];
                Assert.Equal(isDark ? Colors.Black : Colors.Red, pixels[(y * actual.Width) + x]);
            }
        }
    }

    [Fact]
    public void DrawQRCode_GradientBrush_PaintsOnlyTheDarkModules()
    {
        var qr = QRCode.Create("GRADIENT", ErrorCorrectionLevel.L);
        var gradient = new LinearGradientPaint(0, 0, 100, 0, [new SceneGradientStop(0, Paint(Colors.Blue)), new SceneGradientStop(1, Paint(Colors.Green))]);
        var options = new QRCodeRenderOptions { ModuleSize = 4, QuietZoneModules = 0, DarkPaint = gradient };

        using var actual = new Image<Rgba32>(qr.Width * 4, qr.Height * 4, Colors.Red);
        DrawOn(actual, (qr, options), static (canvas, state) => canvas.DrawQRCode(state.qr, default, state.options));

        var pixels = GetPixels(actual);
        var darkColors = new HashSet<Rgba32>();
        for (var row = 0; row < qr.Height; row++)
        {
            for (var column = 0; column < qr.Width; column++)
            {
                var pixel = pixels[(((row * 4) + 2) * actual.Width) + (column * 4) + 2];
                if (qr[row, column])
                {
                    Assert.NotEqual(Colors.White, pixel);
                    darkColors.Add(pixel);
                }
                else
                {
                    Assert.Equal(Colors.White, pixel);
                }
            }
        }

        Assert.HasCountGreaterThan(1, darkColors);
    }

    [Fact]
    public void DrawQRCode_SnapToPixels_RoundsTheModuleSizeAndThePosition()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        var options = new QRCodeRenderOptions { ModuleSize = 2.6, QuietZoneModules = 1 };

        using var actual = new Image<Rgba32>(100, 100, Colors.Red);
        var bounds = DrawOn(actual, (qr, options), static (canvas, state) => canvas.DrawQRCode(state.qr, new PointD(10.4, 10.6), state.options));

        Assert.Equal(new RectangleD(10, 11, 23 * 3, 23 * 3), bounds);
        Assert.Equal(new RectangleD(0, 0, 23 * 3, 23 * 3), QRCodeImageRenderer.MeasureQRCode(qr, options));
        using var expected = CreateExpectedImage(qr, 3, 1);
        AssertDrawnAt(expected, actual, 10, 11);
    }

    [Fact]
    public void DrawQRCode_WithoutSnapping_UsesTheExactSizeAndPosition()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        var options = new QRCodeRenderOptions { ModuleSize = 2.5, QuietZoneModules = 1, SnapToPixels = false };

        using var actual = new Image<Rgba32>(100, 100, Colors.Red);
        var bounds = DrawOn(actual, (qr, options), static (canvas, state) => canvas.DrawQRCode(state.qr, new PointD(10.25, 10.5), state.options));

        Assert.Equal(new RectangleD(10.25, 10.5, 23 * 2.5, 23 * 2.5), bounds);
        Assert.Equal(new RectangleD(0, 0, 23 * 2.5, 23 * 2.5), QRCodeImageRenderer.MeasureQRCode(qr, options));

        // A partly covered edge pixel is a mix of the background and the quiet zone, a fully covered one is the quiet zone
        var pixels = GetPixels(actual);
        Assert.Equal(Colors.Red, pixels[(5 * actual.Width) + 5]);
        Assert.NotEqual(Colors.Red, pixels[(20 * actual.Width) + 10]);
        Assert.NotEqual(Colors.White, pixels[(20 * actual.Width) + 10]);
        Assert.Equal(Colors.White, pixels[(20 * actual.Width) + 11]);
    }

    [Fact]
    public void DrawQRCode_UnderATransform_IsScaled()
    {
        var qr = QRCode.Create("SCALE", ErrorCorrectionLevel.L);
        using var expected = CreateExpectedImage(qr, 2, 2);
        var options = new QRCodeRenderOptions { ModuleSize = 1, QuietZoneModules = 2 };

        using var actual = new Image<Rgba32>(expected.Width + 20, expected.Height + 20, Colors.Red);
        DrawOn(actual, (qr, options), static (canvas, state) =>
        {
            canvas.Transform(AffineTransform.CreateScale(2, 2), state, static (canvas, state) => canvas.DrawQRCode(state.qr, new PointD(5, 5), state.options));
            return default;
        });

        AssertDrawnAt(expected, actual, 10, 10);
    }

    [Fact]
    public void DrawBarcode_WithFont_DrawsTheTextUnderTheBars()
    {
        var font = LoadAhem();
        var barcode = Barcode.CreateCode39("AB");
        var options = new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 40, QuietZoneModules = 7, Text = new BarcodeTextOptions { Fonts = LoadAhemFonts(), FontSize = 10, Spacing = 3 } };
        var text = TextLayout.Create(barcode.Text, font, 10);
        Assert.Equal("AB", barcode.Text);

        var size = BarcodeImageRenderer.MeasureBarcode(barcode, options);
        Assert.Equal(barcode.Width + 14, size.Width); // the text (2 boxes of 10 pixels) is narrower than the bars
        Assert.Equal(40 + 3 + text.Height, size.Height);

        using var actual = new Image<Rgba32>(200, 100, Colors.Red);
        var bounds = DrawOn(actual, (barcode, options), static (canvas, state) => canvas.DrawBarcode(state.barcode, new PointD(4, 4), state.options));
        Assert.Equal(Offset(size, 4, 4), bounds);

        var pixels = GetPixels(actual);
        var textTop = 4 + 43;
        var textLeft = 4 + (int)((size.Width - text.Width) / 2);
        Assert.Equal(Colors.White, pixels[((textTop - 1) * actual.Width) + textLeft + 2]); // the spacing
        Assert.Equal(Colors.Black, pixels[((textTop + (int)text.Baseline - 2) * actual.Width) + textLeft + 2]); // inside the first box
        Assert.Equal(Colors.Red, pixels[((4 + (int)size.Height + 1) * actual.Width) + 20]); // under the drawing
    }

    [Fact]
    public void DrawBarcode_Ean8WithFont_GroupsTheDigitsBetweenTheLongerGuards()
    {
        var barcode = Barcode.CreateEan8("5512345");
        var options = new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 40, QuietZoneModules = 7, Text = new BarcodeTextOptions { Fonts = LoadAhemFonts(), FontSize = 10, Spacing = 3 } };

        // The guards extend 5 modules (10 pixels) below the data bars; each group, 4 boxes of 10 pixels, is centered in 28 modules
        var size = BarcodeImageRenderer.MeasureBarcode(barcode, options);
        Assert.Equal(((67 + 14) * 2, 43 + 10), (size.Width, size.Height));

        using var actual = new Image<Rgba32>(200, 100, Colors.Red);
        DrawOn(actual, (barcode, options), static (canvas, state) => canvas.DrawBarcode(state.barcode, new PointD(4, 4), state.options));
        var pixels = GetPixels(actual);
        var groupLeft = 4 + 14 + (3 * 2) + (((28 * 2) - 40) / 2);
        Assert.Equal(Colors.Black, pixels[((4 + 45) * actual.Width) + 4 + 14]); // the start guard, below the data bars
        Assert.Equal(Colors.White, pixels[((4 + 41) * actual.Width) + groupLeft + 2]); // under the data bars, above the digits
        Assert.Equal(Colors.Black, pixels[((4 + 48) * actual.Width) + groupLeft + 2]); // inside the first box of "5512"
        Assert.Equal(Colors.White, pixels[((4 + 48) * actual.Width) + groupLeft - 2]); // left of the group
    }

    [Fact]
    public void DrawBarcode_TextWiderThanTheBars_WidensTheDrawing()
    {
        var barcode = Barcode.CreateCode128("WIDE");
        var options = new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 10, QuietZoneModules = 0, Text = new BarcodeTextOptions { Fonts = LoadAhemFonts(), FontSize = 40, Paint = Paint(Colors.Blue) } };

        var size = BarcodeImageRenderer.MeasureBarcode(barcode, options);
        Assert.Equal(160, size.Width);

        using var actual = new Image<Rgba32>(200, 100, Colors.Red);
        DrawOn(actual, (barcode, options), static (canvas, state) => canvas.DrawBarcode(state.barcode, default, state.options));
        var pixels = GetPixels(actual);
        var barsLeft = (160 - barcode.Width) / 2;
        Assert.Equal(Colors.White, pixels[5 + (barsLeft - 1)]); // left of the centered bars
        Assert.Equal(Colors.Black, pixels[(5 * actual.Width) + barsLeft]); // Code 128 starts with a bar
        Assert.Equal(Colors.Blue, pixels[(30 * actual.Width) + 5]); // the text brush
    }

    [Fact]
    public void DrawBarcode_TextWithANewLine_StaysInTheMeasuredBounds()
    {
        // Code 128 encodes the new line: the text is still one line, drawn inside the measured rectangle
        var barcode = Barcode.CreateCode128("AB\nCD");
        var options = new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 10, QuietZoneModules = 2, Text = new BarcodeTextOptions { Fonts = LoadAhemFonts(), FontSize = 10 } };
        var size = BarcodeImageRenderer.MeasureBarcode(barcode, options);

        using var actual = new Image<Rgba32>((int)size.Width + 20, (int)size.Height + 40, Colors.Red);
        DrawOn(actual, (barcode, options), static (canvas, state) => canvas.DrawBarcode(state.barcode, new PointD(10, 10), state.options));

        var pixels = GetPixels(actual);
        for (var y = 0; y < actual.Height; y++)
        {
            for (var x = 0; x < actual.Width; x++)
            {
                var inside = x >= 10 && x < 10 + size.Width && y >= 10 && y < 10 + size.Height;
                if (!inside && pixels[(y * actual.Width) + x] != Colors.Red)
                {
                    Assert.Fail($"Pixel ({x}, {y}) is outside the measured bounds {size} but was painted.");
                }
            }
        }
    }

    [Fact]
    public void Measure_InvalidOptions_Throw()
    {
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        var barcode = Barcode.CreateCode39("ABC");
        var font = LoadAhemFonts();

        Assert.Throws<ArgumentNullException>(() => QRCodeImageRenderer.MeasureQRCode(qrCode: null!));
        Assert.Throws<ArgumentNullException>(() => BarcodeImageRenderer.MeasureBarcode(barcode: null!));
        Assert.Throws<ArgumentNullException>(() => QRCodeImageRenderer.MeasureQRCode(qr, new QRCodeRenderOptions { DarkPaint = null! }));
        Assert.Throws<ArgumentNullException>(() => BarcodeImageRenderer.MeasureBarcode(barcode, new BarcodeRenderOptions { DarkPaint = null! }));

        foreach (var size in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            Assert.Equal(nameof(QRCodeRenderOptions.ModuleSize), Assert.Throws<ArgumentOutOfRangeException>(() => QRCodeImageRenderer.MeasureQRCode(qr, new QRCodeRenderOptions { ModuleSize = size })).ParamName);
            Assert.Equal(nameof(BarcodeRenderOptions.ModuleWidth), Assert.Throws<ArgumentOutOfRangeException>(() => BarcodeImageRenderer.MeasureBarcode(barcode, new BarcodeRenderOptions { ModuleWidth = size })).ParamName);
            Assert.Equal(nameof(BarcodeRenderOptions.ModuleHeight), Assert.Throws<ArgumentOutOfRangeException>(() => BarcodeImageRenderer.MeasureBarcode(barcode, new BarcodeRenderOptions { ModuleHeight = size })).ParamName);
            Assert.Equal(nameof(BarcodeTextOptions.FontSize), Assert.Throws<ArgumentOutOfRangeException>(() => BarcodeImageRenderer.MeasureBarcode(barcode, new BarcodeRenderOptions { Text = new BarcodeTextOptions { Fonts = font, FontSize = size } })).ParamName);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => QRCodeImageRenderer.MeasureQRCode(qr, new QRCodeRenderOptions { QuietZoneModules = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => BarcodeImageRenderer.MeasureBarcode(barcode, new BarcodeRenderOptions { QuietZoneModules = -1 }));
        Assert.Equal(nameof(BarcodeTextOptions.Spacing), Assert.Throws<ArgumentOutOfRangeException>(() => BarcodeImageRenderer.MeasureBarcode(barcode, new BarcodeRenderOptions { Text = new BarcodeTextOptions { Fonts = font, Spacing = -1 } })).ParamName);


        // A module size below 0.5 rounds up to 1 when snapping
        Assert.Equal(qr.Width + 8, QRCodeImageRenderer.MeasureQRCode(qr, new QRCodeRenderOptions { ModuleSize = 0.1 }).Width);
    }

    [Fact]
    public void Draw_InvalidArguments_ThrowBeforeDrawing()
    {
        using var image = new Image<Rgba32>(10, 10, Colors.Red);
        var qr = QRCode.Create("A", ErrorCorrectionLevel.L);
        var exceptions = new List<Exception>();

        image.Draw((qr, exceptions), static (canvas, state) =>
        {
            try
            {
                canvas.DrawQRCode(qrCode: null!, default);
            }
            catch (ArgumentNullException ex)
            {
                state.exceptions.Add(ex);
            }

            try
            {
                canvas.DrawQRCode(state.qr, new PointD(double.NaN, 0), new QRCodeRenderOptions { SnapToPixels = false });
            }
            catch (ArgumentException ex)
            {
                state.exceptions.Add(ex);
            }

            try
            {
                canvas.DrawBarcode(barcode: null!, default);
            }
            catch (ArgumentNullException ex)
            {
                state.exceptions.Add(ex);
            }
        });

        Assert.HasCount(3, exceptions);
        Assert.All(GetPixels(image), pixel => Assert.Equal(Colors.Red, pixel));
    }

    [Fact]
    public void BarcodeFonts_MapThePrintableAsciiCharacters()
    {
        foreach (var font in new[] { OcrFonts.OcrA, OcrFonts.OcrB })
        {
            Assert.True(font.IsMonospaced);
            for (var c = 0x21; c <= 0x7E; c++)
            {
                Assert.True(font.ContainsGlyph(new Rune(c)), $"{font.FamilyName} has no glyph for U+{c:X4}");

                // Every glyph has the advance of the 0.1 inch pitch: 0.6 em
                Assert.Equal(60, TextLayout.Create(((char)c).ToString(), font, 100).Width, tolerance: 0.001);
            }
        }

        Assert.Equal("Meziantou OCR-A", OcrFonts.OcrA.FamilyName);
        Assert.Equal("Meziantou OCR-B", OcrFonts.OcrB.FamilyName);
        Assert.True(OcrFonts.OcrA.ContainsGlyph(new Rune(0x2440)));
        Assert.True(OcrFonts.OcrB.ContainsGlyph(new Rune('\u00C4')));
        Assert.Same(OcrFonts.OcrB, OcrFonts.OcrB);
    }

    [Theory]
    [InlineData("A", 'H', 2.40 + 0.35, 1.40 + 0.35)]
    [InlineData("A", '0', 2.40 + 0.35, 1.40 + 0.35)]
    [InlineData("B", '8', 2.39 + 0.35, 1.40 + 0.35)]
    [InlineData("B", '0', 2.39 + 0.35, 1.40 + 0.35)]
    public void BarcodeFonts_HaveTheDimensionsOfTheStandards(string standard, char character, double heightMillimeters, double widthMillimeters)
    {
        // Size I: the 2.54 mm pitch is the advance (600 units), the ink is the centerline size plus a stroke
        var font = standard == "A" ? OcrFonts.OcrA : OcrFonts.OcrB;
        var bounds = TextLayout.Create(character.ToString(), font, 1000).InkBounds;
        const double UnitsPerMillimeter = 600 / 2.54;
        var tolerance = standard == "A" ? 2 : 0.06 * UnitsPerMillimeter; // OCR-B is traced from an illustration
        Assert.Equal(heightMillimeters * UnitsPerMillimeter, bounds.Height, tolerance);
        Assert.Equal(widthMillimeters * UnitsPerMillimeter, bounds.Width, tolerance);
    }

    [Fact]
    public void BarcodeFonts_AreTheOutputOfTheGenerator()
    {
        // tools/Meziantou.Framework.Imaging.Barcodes.FontGenerator writes the embedded fonts: they must be up to date.
        // The rendering is compared, not the bytes, as the rounding of the outlines can differ between math libraries.
        foreach (var (embedded, generated) in new[] { (OcrFonts.OcrA, FontGenerator.OcrA.Font), (OcrFonts.OcrB, FontGenerator.OcrB.Font) })
        {
            var fresh = Font.Load(generated.Build());
            Assert.Equal(embedded.GlyphCount, fresh.GlyphCount);
            for (var c = 0x20; c < 0x2500; c++)
            {
                if (!embedded.ContainsGlyph(new Rune(c)) && !fresh.ContainsGlyph(new Rune(c)))
                    continue;

                Assert.True(embedded.ContainsGlyph(new Rune(c)) && fresh.ContainsGlyph(new Rune(c)), $"U+{c:X4} is not in both {embedded.FamilyName} fonts");
                var differences = CountDifferentPixels(RenderGlyph(embedded, c), RenderGlyph(fresh, c));
                Assert.True(differences <= 4, $"U+{c:X4} of {embedded.FamilyName}: {differences} pixels differ; run the generator");
            }
        }

        static Rgba32[] RenderGlyph(Font font, int codePoint)
        {
            using var image = new Image<Rgba32>(120, 160, Colors.White);
            var layout = TextLayout.Create(char.ConvertFromUtf32(codePoint), font, 160);
            image.Draw(canvas => canvas.FillText(new SolidBrush(Colors.Black), layout, new PointD(0, 0)));
            return GetPixels(image);
        }

        static int CountDifferentPixels(Rgba32[] a, Rgba32[] b) => a.Zip(b).Count(pair => Math.Abs(pair.First.R - pair.Second.R) > 64);
    }

    private static Font LoadAhem()
    {
        using var stream = typeof(ImageRendererTests).Assembly.GetManifestResourceStream("Ahem.ttf")!;
        return Font.Load(stream);
    }

    private static SceneFontCollection LoadAhemFonts()
    {
        using var stream = typeof(ImageRendererTests).Assembly.GetManifestResourceStream("Ahem.ttf")!;
        return new SceneFontCollection(SceneFontFace.Load(stream));
    }

    private static SceneColor Paint(Rgba32 color) => new(color.R, color.G, color.B, color.A);

    /// <summary>The image of the modules, one color per pixel, as the renderers must draw them.</summary>
    private static Image<Rgba32> CreateExpectedImage(QRCode qrCode, int moduleSize, int quietZoneModules)
    {
        var width = (qrCode.Width + (2 * quietZoneModules)) * moduleSize;
        var height = (qrCode.Height + (2 * quietZoneModules)) * moduleSize;
        var image = new Image<Rgba32>(width, height, Colors.White);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var row = (y / moduleSize) - quietZoneModules;
                var column = (x / moduleSize) - quietZoneModules;
                if (row >= 0 && row < qrCode.Height && column >= 0 && column < qrCode.Width && qrCode[row, column])
                {
                    image.Frames[0][x, y] = Colors.Black;
                }
            }
        }

        return image;
    }

    /// <summary>The image of the bars, one color per pixel, as the renderers must draw them.</summary>
    private static Image<Rgba32> CreateExpectedImage(Barcode barcode, int moduleWidth, int moduleHeight, int quietZoneModules)
    {
        var rowHeight = barcode.IsStacked ? moduleWidth : moduleHeight;
        var width = (barcode.Width + (2 * quietZoneModules)) * moduleWidth;
        var height = barcode.Height * rowHeight;
        var image = new Image<Rgba32>(width, height, Colors.White);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var column = (x / moduleWidth) - quietZoneModules;
                if (column >= 0 && column < barcode.Width && barcode[y / rowHeight, column])
                {
                    image.Frames[0][x, y] = Colors.Black;
                }
            }
        }

        return image;
    }

    /// <summary>The OCR fonts, loaded with Imaging, to measure and draw their glyphs.</summary>
    private static class OcrFonts
    {
        public static Font OcrA { get; } = Font.Load(BarcodeFonts.OcrA.Faces[0].Data.Span);

        public static Font OcrB { get; } = Font.Load(BarcodeFonts.OcrB.Faces[0].Data.Span);
    }

    private static RectangleD Offset(RectangleD rectangle, double dx, double dy) => new(rectangle.X + dx, rectangle.Y + dy, rectangle.Width, rectangle.Height);

    private static RectangleD DrawOn<TState>(Image<Rgba32> image, TState state, Func<DrawingCanvas, TState, RectangleD> draw)
    {
        var result = new StrongBox<RectangleD>();
        image.Draw((state, draw, result), static (canvas, context) => context.result.Value = context.draw(canvas, context.state));
        return result.Value;
    }

    private static void AssertDrawnAt(Image<Rgba32> expected, Image<Rgba32> actual, int left, int top)
    {
        var expectedPixels = GetPixels(expected);
        var actualPixels = GetPixels(actual);
        for (var y = 0; y < actual.Height; y++)
        {
            for (var x = 0; x < actual.Width; x++)
            {
                var inside = x >= left && x < left + expected.Width && y >= top && y < top + expected.Height;
                var expectedPixel = inside ? expectedPixels[((y - top) * expected.Width) + x - left] : Colors.Red;
                var actualPixel = actualPixels[(y * actual.Width) + x];
                if (expectedPixel != actualPixel)
                {
                    Assert.Fail($"Pixel ({x}, {y}) is {actualPixel}; expected {expectedPixel}.");
                }
            }
        }
    }

    private static QRCode CreateSample(QRCodeType type)
    {
        return type switch
        {
            QRCodeType.MicroQR => QRCode.CreateMicroQR("12345", ErrorCorrectionLevel.L),
            QRCodeType.RMQR => QRCode.CreateRMQR("https://example.com", ErrorCorrectionLevel.M),
            _ => QRCode.Create("https://www.meziantou.net/", ErrorCorrectionLevel.M),
        };
    }

    private static Barcode CreateSample(BarcodeType type)
    {
        return type switch
        {
            BarcodeType.Code39 => Barcode.CreateCode39("ABC-123"),
            BarcodeType.Code93 => Barcode.CreateCode93("ABC-123"),
            BarcodeType.Code128 => Barcode.CreateCode128("Hello 12345678"),
            BarcodeType.Ean8 => Barcode.CreateEan8("9638507"),
            BarcodeType.Ean13 => Barcode.CreateEan13("590123412345", extension: "12345"),
            BarcodeType.UpcA => Barcode.CreateUpcA("03600029145"),
            BarcodeType.Codabar => Barcode.CreateCodabar("40156"),
            BarcodeType.Itf => Barcode.CreateItf("12345678"),
            BarcodeType.Gs1128 => Barcode.CreateGs1128(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123")),
            BarcodeType.UpcE => Barcode.CreateUpcE("0425261", extension: "12"),
            BarcodeType.Gs1DataBar => Barcode.CreateGs1DataBar("0950110153000"),
            BarcodeType.Gs1DataBarStacked => Barcode.CreateGs1DataBarStacked("0950110153000"),
            BarcodeType.Gs1DataBarStackedOmnidirectional => Barcode.CreateGs1DataBarStackedOmnidirectional("0950110153000"),
            BarcodeType.Gs1DataBarLimited => Barcode.CreateGs1DataBarLimited("1501234567890"),
            BarcodeType.Gs1DataBarExpanded => Barcode.CreateGs1DataBarExpanded(new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123")),
            BarcodeType.Gs1DataBarExpandedStacked => Barcode.CreateGs1DataBarExpandedStacked(4, new Gs1Element("01", "09521234543213"), new Gs1Element("10", "ABC123"), new Gs1Element("21", "XY")),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, message: null),
        };
    }

    [Fact]
    public void ReadmeExample_ReadQRCodes()
    {
        #region ImagingBarcodes_ReadQRCodes
        using var image = QRCode.Create("https://www.meziantou.net").ToImage(); // or Image.Load("photo.png")

        var results = image.ReadQRCodes();

        var result = Assert.Single(results);
        Assert.Equal("https://www.meziantou.net", result.Text);

        // The corners of the symbol in the image: top-left, top-right, bottom-right, bottom-left
        var topLeft = result.Corners[0];
        Assert.True(topLeft.DistanceTo(new PointD(40, 40)) < 1); // after the quiet zone of 4 modules of 10 pixels
        #endregion
    }

    public static TheoryData<string, QRCodeType, int> ReadableQRCodes()
    {
        var data = new TheoryData<string, QRCodeType, int>();
        foreach (var moduleSize in (int[])[2, 3, 5, 10])
        {
            data.Add("HELLO WORLD", QRCodeType.Standard, moduleSize);
            data.Add("https://www.example.com/a-long-url-to-get-a-larger-version-of-the-qr-code?query=string&other=value", QRCodeType.Standard, moduleSize);
            data.Add("12345", QRCodeType.MicroQR, moduleSize);
            data.Add("MICRO QR", QRCodeType.MicroQR, moduleSize);
            data.Add("hello micro", QRCodeType.MicroQR, moduleSize);

            // An M4 symbol whose top-left 13x13 modules also decode as an M2 symbol
            data.Add("\0\0\0\0\0\u0001\0\u0010\0\0\0\0\0", QRCodeType.MicroQR, moduleSize);
            data.Add("HELLO", QRCodeType.RMQR, moduleSize);
            data.Add("https://www.meziantou.net", QRCodeType.RMQR, moduleSize);
        }

        data.Add(string.Concat(Enumerable.Repeat("Large QR code with version information. ", 20)), QRCodeType.Standard, 3);
        return data;
    }

    [Theory]
    [MemberData(nameof(ReadableQRCodes))]
    public void ReadQRCodes_RendersReadBack(string text, QRCodeType type, int moduleSize)
    {
        var qrCode = CreateQRCode(text, type);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize });

        var result = Assert.Single(image.ReadQRCodes());

        Assert.Equal((text, type, qrCode.Version), (result.Text, result.Result.Type, result.Result.Version));
        var quietZone = 4 * moduleSize;
        Assert.True(result.Corners[0].DistanceTo(new PointD(quietZone, quietZone)) < moduleSize / 2.0, $"Top-left corner {result.Corners[0]}");
        Assert.True(result.Corners[2].DistanceTo(new PointD(quietZone + (qrCode.Width * moduleSize), quietZone + (qrCode.Height * moduleSize))) < moduleSize / 2.0, $"Bottom-right corner {result.Corners[2]}");
    }

    [Fact]
    public void ReadQRCodes_FinderPatternInTheDataIsNotAMicroQRCode()
    {
        // The data of the symbol draws a finder-like pattern, whose modules decode as a Micro QR code
        var text = "\uFFFD\uFFFD.\u0006\u0000\u0000\u0006\u0000\u0000\u0000\u0022\uFFFD\uFFFD\uFFFD\uFFFD(\uFFFD\uFFFD.\uFFFD\uFFFDC\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\u07B9~\u0000\u0000\u0000\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\u07B9\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\u0009\u0009\u0009\u0009\u0009\u0009\u0009\u0009\u0009\u0009\u0009\u0009\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\uFFFD\u8A9E\uFFFD";
        var qrCode = QRCode.Create(text);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 5 });
        image.Rotate(RotateMode.Rotate180);

        var result = Assert.Single(image.ReadQRCodes());

        Assert.Equal((text, QRCodeType.Standard, 13), (result.Text, result.Result.Type, result.Result.Version));
    }

    [Theory]
    [InlineData("MICRO QR")]
    [InlineData("hello micro")]
    public void ReadQRCodes_MicroQRWithDamagedTimingPattern(string text)
    {
        var qrCode = QRCode.CreateMicroQR(text);
        Assert.True(qrCode.Width >= 13);
        const int ModuleSize = 4;
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = ModuleSize });

        // The modules 11 and 12 of the top timing pattern, which hold no data, are flipped
        var quietZone = 4 * ModuleSize;
        foreach (var column in (int[])[11, 12])
        {
            var color = qrCode[0, column] ? Colors.White : Colors.Black;
            for (var y = 0; y < ModuleSize; y++)
            {
                for (var x = 0; x < ModuleSize; x++)
                {
                    image.Frames[0][quietZone + (column * ModuleSize) + x, quietZone + y] = color;
                }
            }
        }

        var result = Assert.Single(image.ReadQRCodes());
        Assert.Equal((text, QRCodeType.MicroQR, qrCode.Version), (result.Text, result.Result.Type, result.Result.Version));
    }

    [Theory]
    [InlineData(QRCodeType.Standard, 15)]
    [InlineData(QRCodeType.Standard, 33)]
    [InlineData(QRCodeType.Standard, 90)]
    [InlineData(QRCodeType.Standard, 180)]
    [InlineData(QRCodeType.Standard, 271)]
    [InlineData(QRCodeType.MicroQR, 20)]
    [InlineData(QRCodeType.MicroQR, 135)]
    [InlineData(QRCodeType.MicroQR, 270)]
    [InlineData(QRCodeType.RMQR, 10)]
    [InlineData(QRCodeType.RMQR, 90)]
    [InlineData(QRCodeType.RMQR, 200)]
    public void ReadQRCodes_Rotated(QRCodeType type, double degrees)
    {
        var qrCode = CreateQRCode("ROTATED 42", type);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 6 });
        image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        var result = Assert.Single(image.ReadQRCodes());

        Assert.Equal(("ROTATED 42", type), (result.Text, result.Result.Type));
    }

    // A row crosses a turned finder pattern up to 1.41 times wider than its modules
    [Theory]
    [InlineData(1, 8, 45)]
    [InlineData(7, 5, 45)]
    [InlineData(10, 5, 42)]
    [InlineData(20, 5, 30)]
    [InlineData(20, 5, 135)]
    [InlineData(30, 4, 60)]
    [InlineData(40, 5, 25)]
    [InlineData(40, 5, 45)]
    [InlineData(40, 5, 225)]
    public void ReadQRCodes_LargeVersionsTurned(int version, int moduleSize, double degrees)
    {
        var qrCode = QRCode.Create("Turned", ErrorCorrectionLevel.L, new QRCodeOptions { MinimumVersion = version });
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = moduleSize });
        image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        var result = Assert.Single(image.ReadQRCodes());

        Assert.Equal(("Turned", version), (result.Text, result.Result.Version));
    }

    // The edges in the middle of a pixel are gray: the dark modules are a pixel wider than the light ones once in black and white
    [Theory]
    [InlineData(QRCodeType.MicroQR, 4)]
    [InlineData(QRCodeType.MicroQR, 5)]
    [InlineData(QRCodeType.MicroQR, 6)]
    [InlineData(QRCodeType.RMQR, 4)]
    [InlineData(QRCodeType.RMQR, 5)]
    [InlineData(QRCodeType.RMQR, 6)]
    [InlineData(QRCodeType.Standard, 4)]
    public void ReadQRCodes_EdgesInTheMiddleOfAPixel(QRCodeType type, int moduleSize)
    {
        foreach (var text in (string[])["AB12", "hello micro"])
        {
            var qrCode = CreateQRCode(text, type);
            foreach (var rotation in (RotateMode[])[RotateMode.None, RotateMode.Rotate90, RotateMode.Rotate180, RotateMode.Rotate270])
            {
                using var image = new Image<Rgba32>(((qrCode.Width + 8) * moduleSize) + 1, ((qrCode.Height + 8) * moduleSize) + 1, Colors.White);
                image.Draw(canvas => canvas.DrawQRCode(qrCode, new PointD(0.5, 0.5), new QRCodeRenderOptions { ModuleSize = moduleSize }));
                for (var y = 0; y < image.Height; y++)
                {
                    for (var x = 0; x < image.Width; x++)
                    {
                        image.Frames[0][x, y] = image.Frames[0][x, y].R < 255 ? Colors.Black : Colors.White;
                    }
                }

                if (rotation is not RotateMode.None)
                {
                    image.Rotate(rotation);
                }

                var result = Assert.Single(image.ReadQRCodes());
                Assert.Equal((text, type), (result.Text, result.Result.Type));
            }
        }
    }

    [Fact]
    public void ReadQRCodes_Mirrored()
    {
        using var image = QRCode.Create("Mirrored symbol").ToImage(new QRCodeRenderOptions { ModuleSize = 4 });
        image.Flip(FlipMode.Horizontal);

        var result = Assert.Single(image.ReadQRCodes());

        Assert.Equal("Mirrored symbol", result.Text);
        Assert.True(result.Result.IsMirrored);
    }

    [Fact]
    public void ReadQRCodes_Perspective()
    {
        var qrCode = QRCode.Create("Perspective: the symbol is photographed at an angle", ErrorCorrectionLevel.M);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 8 });
        var size = image.Width;
        var transform = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, size, size), new PointD(30, 10), new PointD(size - 10, 40), new PointD(size - 40, size - 20), new PointD(5, size - 5));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        Assert.Equal("Perspective: the symbol is photographed at an angle", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Theory]
    [InlineData(11, 27)]
    [InlineData(7, 43)]
    [InlineData(9, 59)]
    [InlineData(17, 77)]
    [InlineData(13, 99)]
    [InlineData(7, 139)]
    [InlineData(17, 139)]
    public void ReadQRCodes_RMQRInPerspective(int height, int width)
    {
        var qrCode = QRCode.CreateRMQR("P42", ErrorCorrectionLevel.M, new RMQRCodeOptions { Height = height, Width = width });
        foreach (var rotation in (RotateMode[])[RotateMode.None, RotateMode.Rotate90, RotateMode.Rotate180])
        {
            foreach (var mirrored in (bool[])[false, true])
            {
                var (w, h) = ((qrCode.Width + 4) * 6, (qrCode.Height + 4) * 6);
                using var image = new Image<Rgba32>(w, h + 60, Colors.White);
                image.Draw(canvas => canvas.DrawQRCode(qrCode, new PointD(0, 30), new QRCodeRenderOptions { ModuleSize = 6 }));

                // The sides are not at right angles, and the right one is farther than the left one
                var transform = ProjectiveTransform.CreateFromQuadrilateral(
                    new RectangleD(0, 30, w, h),
                    new PointD(0, 20),
                    new PointD(w * 0.94, 32),
                    new PointD((w * 0.94) + (h * 0.12), 32 + (h * 0.85)),
                    new PointD(h * 0.1, 20 + h));
                image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
                if (mirrored)
                {
                    image.Flip(FlipMode.Horizontal);
                }

                if (rotation is not RotateMode.None)
                {
                    image.Rotate(rotation);
                }

                var result = Assert.Single(image.ReadQRCodes());
                Assert.Equal(("P42", QRCodeType.RMQR), (result.Text, result.Result.Type));
                Assert.InRange(result.Corners[0].DistanceTo(result.Corners[1]), width * 6 * 0.9, width * 6);
            }
        }
    }

    [Theory]
    [InlineData("12345", 11)]
    [InlineData("HELLO", 13)]
    [InlineData("hello mic", 15)]
    [InlineData("hello micro qr", 17)]
    public void ReadQRCodes_MicroQRInPerspective(string text, int size)
    {
        var qrCode = QRCode.CreateMicroQR(text);
        Assert.Equal(size, qrCode.Width);
        foreach (var rotation in (RotateMode[])[RotateMode.None, RotateMode.Rotate90, RotateMode.Rotate180, RotateMode.Rotate270])
        {
            foreach (var mirrored in (bool[])[false, true])
            {
                using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 8 }).CloneAs<Rgba32>();
                var side = image.Width;

                // The corner opposite to the finder pattern is the farthest: the modules are smaller, and the sides are not at
                // right angles
                var transform = ProjectiveTransform.CreateFromQuadrilateral(
                    new RectangleD(0, 0, side, side),
                    new PointD(0, 0),
                    new PointD(side * 0.9, side * 0.1),
                    new PointD(side * 0.75, side * 0.72),
                    new PointD(side * 0.05, side * 0.85));
                image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
                if (mirrored)
                {
                    image.Flip(FlipMode.Horizontal);
                }

                if (rotation is not RotateMode.None)
                {
                    image.Rotate(rotation);
                }

                var result = Assert.Single(image.ReadQRCodes());
                Assert.Equal((text, QRCodeType.MicroQR), (result.Text, result.Result.Type));
            }
        }
    }

    // The local threshold reads the first symbol only: a corner of the second one is faded, with less contrast than the noise
    // of a uniform area. The threshold of the whole image separates its modules.
    [Fact]
    public void ReadQRCodes_SymbolsThatNeedDifferentThresholds()
    {
        var small = QRCode.Create("SMALL");
        var standard = QRCode.Create("A veil on the symbol, 0123456789", ErrorCorrectionLevel.L);
        using (var image = CreateImageWithFadedSymbol(small.Width, small.Height, (row, column) => small[row, column], standard.Width, standard.Height, (row, column) => standard[row, column], moduleSize: 6, dark: 118, light: 138))
        {
            Assert.Equal(["A veil on the symbol, 0123456789", "SMALL"], image.ReadQRCodes().Select(result => result.Text).Order(StringComparer.Ordinal));
            Assert.Equal("SMALL", Assert.Single(image.ReadQRCodes(new QRCodeReadingOptions { MaximumResults = 1 })).Text);
        }

        var micro = QRCode.CreateMicroQR("VEIL 01");
        using (var image = CreateImageWithFadedSymbol(small.Width, small.Height, (row, column) => small[row, column], micro.Width, micro.Height, (row, column) => micro[row, column], moduleSize: 4, dark: 110, light: 130))
        {
            Assert.Equal(["SMALL", "VEIL 01"], image.ReadQRCodes().Select(result => result.Text).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ReadBarcodes2D_SymbolsThatNeedDifferentThresholds()
    {
        var small = Barcode2D.CreateDataMatrix("SMALL");
        var faded = Barcode2D.CreateDataMatrix("A veil on the symbol, 0123456789");
        using var image = CreateImageWithFadedSymbol(small.Width, small.Height, (row, column) => small[row, column], faded.Width, faded.Height, (row, column) => faded[row, column], moduleSize: 4, dark: 118, light: 138);

        Assert.Equal(["A veil on the symbol, 0123456789", "SMALL"], image.ReadBarcodes2D().Select(result => result.Text).Order(StringComparer.Ordinal));
    }

    // A symbol, and below it another one whose bottom-right quarter is faded, without its 2 last rows and columns
    private static Image<Rgba32> CreateImageWithFadedSymbol(int width, int height, Func<int, int, bool> isDark, int fadedWidth, int fadedHeight, Func<int, int, bool> isDarkInFaded, int moduleSize, byte dark, byte light)
    {
        const int Margin = 40;
        const int Top = 220;
        var image = new Image<Rgba32>((fadedWidth * moduleSize) + (2 * Margin), (fadedHeight * moduleSize) + Top + Margin, Colors.White);
        Draw(Margin, 4, width, height, (row, column) => isDark(row, column) ? (byte)0 : (byte)255);
        Draw(Top, moduleSize, fadedWidth, fadedHeight, (row, column) =>
        {
            var isFaded = row >= fadedHeight / 2.0 && column >= fadedWidth / 2.0 && row < fadedHeight - 2 && column < fadedWidth - 2;
            return (isFaded, isDarkInFaded(row, column)) switch
            {
                (true, true) => dark,
                (true, false) => light,
                (false, true) => 0,
                _ => 255,
            };
        });
        return image;

        void Draw(int top, int size, int columns, int rows, Func<int, int, byte> getLevel)
        {
            for (var y = 0; y < rows * size; y++)
            {
                for (var x = 0; x < columns * size; x++)
                {
                    var level = getLevel(y / size, x / size);
                    image.Frames[0][Margin + x, top + y] = new Rgba32(level, level, level, 255);
                }
            }
        }
    }

    [Fact]
    public void ReadQRCodes_ResizedBlurredAndCompressed()
    {
        var qrCode = QRCode.Create("Resized, blurred and compressed", ErrorCorrectionLevel.Q);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 7 });
        image.Resize(new ResizeOptions(image.Width * 5 / 7, image.Height * 5 / 7));
        image.GaussianBlur(0.8);
        using var jpeg = new MemoryStream();
        image.Save(jpeg, new JpegEncoder { Quality = 60 });
        using var decoded = Image.Load(jpeg.ToArray());

        Assert.Equal("Resized, blurred and compressed", Assert.Single(decoded.ReadQRCodes()).Text);
    }

    [Fact]
    public void ReadQRCodes_ShadowAcrossTheSymbol()
    {
        // The light modules on the dark side are darker than the dark modules on the light side: no threshold of the whole
        // image separates them
        var qrCode = QRCode.Create("A shadow across the symbol", ErrorCorrectionLevel.M);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 6 });
        ApplyShadow(image, darkest: 0.15);

        Assert.Equal("A shadow across the symbol", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Fact]
    public void ReadQRCodes_StrongPerspectiveOfAVersion1Symbol()
    {
        // A version 1 symbol has no alignment pattern: the corners of the finder patterns give the perspective
        var qrCode = QRCode.Create("PERSPECTIVE", ErrorCorrectionLevel.L);
        Assert.Equal(1, qrCode.Version);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 10 });
        var size = image.Width;
        var transform = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, size, size), new PointD(30, 50), new PointD(size - 20, 10), new PointD(size - 15, size - 10), new PointD(50, size - 45));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        Assert.Equal("PERSPECTIVE", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Theory]
    [InlineData(1, 5, 55, 25, 0)]
    [InlineData(3, 5, 60, 25, 0)]
    [InlineData(5, 4, 80, 20, 30)]
    [InlineData(5, 5, 60, -30, 100)]
    [InlineData(7, 4, 60, 30, 0)]
    [InlineData(10, 4, 70, 20, 200)]
    [InlineData(14, 4, 60, -25, 0)]
    public void ReadQRCodes_CurvedSurface(int version, double moduleSize, double arc, double pitch, double roll)
    {
        // The rows of a label on a bottle are curves: no perspective gives the positions of its modules
        var qrCode = QRCode.Create("CURVED", ErrorCorrectionLevel.M, new QRCodeOptions { MinimumVersion = version });
        Assert.Equal(version, qrCode.Version);
        using var image = PhotographCylinder(qrCode, moduleSize, arc, pitch, roll, noise: 0, out var corners);

        AssertReadAt(image, "CURVED", corners, moduleSize * 2);
    }

    [Theory]
    [InlineData(2, 6, 60, 0)]
    [InlineData(2, 6, -55, 45)]
    [InlineData(5, 6, 55, 30)]
    [InlineData(7, 6, 55, 160)]
    [InlineData(12, 5, 50, 0)]
    public void ReadQRCodes_SteepAngle(int version, double moduleSize, double pitch, double roll)
    {
        // The farthest finder patterns are much smaller than the nearest ones, and a leg of their triangle can be longer than
        // its hypotenuse
        var qrCode = QRCode.Create("STEEP", ErrorCorrectionLevel.M, new QRCodeOptions { MinimumVersion = version });
        using var image = PhotographCylinder(qrCode, moduleSize, arc: 0, pitch, roll, noise: 0, out var corners);

        AssertReadAt(image, "STEEP", corners, moduleSize * 2);
    }

    [Theory]
    [InlineData(QRCodeType.Standard, 4, 45)]
    [InlineData(QRCodeType.Standard, 6, 60)]
    [InlineData(QRCodeType.Standard, 12, 100)]
    [InlineData(QRCodeType.MicroQR, 8, 60)]
    public void ReadQRCodes_Noise(QRCodeType type, double moduleSize, double noise)
    {
        // The noise of a photograph taken in the dark breaks the runs of the finder patterns
        var qrCode = type is QRCodeType.MicroQR ? QRCode.CreateMicroQR("NOISE") : QRCode.Create("NOISE", ErrorCorrectionLevel.M);
        using var image = PhotographCylinder(qrCode, moduleSize, arc: 0, pitch: 0, roll: 0, noise, out var corners);

        AssertReadAt(image, "NOISE", corners, moduleSize);
    }

    [Theory]
    [InlineData(2, 5, 0.6, 30)]
    [InlineData(4, 5, 0.6, 30)]
    [InlineData(7, 5, 0.6, 30)]
    [InlineData(12, 4, 0.8, 45)]
    public void ReadQRCodes_WrinkledSurface(int version, double moduleSize, double wave, double wavelength)
    {
        // The wrinkles cross the symbol in two directions: its timing patterns do not give the positions of the other modules
        var qrCode = QRCode.Create("WRINKLED", ErrorCorrectionLevel.M, new QRCodeOptions { MinimumVersion = version });
        using var image = DrawBent(qrCode, moduleSize, bow: 0, wave, wavelength, tornCorner: -1, blur: 0);

        Assert.Equal("WRINKLED", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Theory]
    [InlineData(QRCodeType.RMQR, 7, 77, 2)]
    [InlineData(QRCodeType.RMQR, 11, 43, 1.5)]
    [InlineData(QRCodeType.RMQR, 17, 139, 3)]
    [InlineData(QRCodeType.MicroQR, 15, 15, 1)]
    [InlineData(QRCodeType.MicroQR, 17, 17, -1)]
    public void ReadQRCodes_CurvedSmallSymbols(QRCodeType type, int height, int width, double bow)
    {
        var qrCode = type is QRCodeType.RMQR
            ? QRCode.CreateRMQR("CURVED", ErrorCorrectionLevel.M, new RMQRCodeOptions { Height = height, Width = width })
            : QRCode.CreateMicroQR(height is 15 ? "curved" : "curved label");
        Assert.Equal((height, width), (qrCode.Height, qrCode.Width));
        using var image = DrawBent(qrCode, moduleSize: 5, bow, wave: 0, wavelength: 1, tornCorner: -1, blur: 0);

        Assert.Equal(height is 17 && width is 17 ? "curved label" : height is 15 ? "curved" : "CURVED", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(6, 0)]
    [InlineData(6, 1)]
    [InlineData(6, 2)]
    [InlineData(10, 0)]
    public void ReadQRCodes_TornFinderPattern(int version, int tornCorner)
    {
        // The corners of the two other finder patterns give the transform of the symbol
        var qrCode = QRCode.Create("TORN", ErrorCorrectionLevel.M, new QRCodeOptions { MinimumVersion = version });
        using var image = DrawBent(qrCode, moduleSize: 5, bow: 0, wave: 0, wavelength: 1, tornCorner, blur: 0);
        image.Rotate(20d, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        Assert.Equal("TORN", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Theory]
    [InlineData(QRCodeType.Standard, 4)]
    [InlineData(QRCodeType.Standard, 6)]
    [InlineData(QRCodeType.MicroQR, 6)]
    [InlineData(QRCodeType.RMQR, 5)]
    public void ReadQRCodes_OutOfFocus(QRCodeType type, double moduleSize)
    {
        var qrCode = type switch
        {
            QRCodeType.Standard => QRCode.Create("out of focus", ErrorCorrectionLevel.M),
            QRCodeType.MicroQR => QRCode.CreateMicroQR("out of focus"),
            _ => QRCode.CreateRMQR("out of focus"),
        };
        using var image = DrawBent(qrCode, moduleSize, bow: 0, wave: 0, wavelength: 1, tornCorner: -1, blur: 0.57);

        Assert.Equal("out of focus", Assert.Single(image.ReadQRCodes()).Text);
    }

    [Theory]
    [InlineData(6, 45, 0)]
    [InlineData(6, 50, 30)]
    [InlineData(8, -55, 120)]
    public void ReadQRCodes_MicroQRAtASteepAngle(double moduleSize, double pitch, double roll)
    {
        using var image = PhotographCylinder(QRCode.CreateMicroQR("steep label"), moduleSize, arc: 0, pitch, roll, noise: 0, out var corners);

        AssertReadAt(image, "steep label", corners, moduleSize * 1.5);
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

    private static void AssertReadAt(Image image, string text, PointD[] corners, double tolerance)
    {
        var result = Assert.Single(image.ReadQRCodes());
        Assert.Equal(text, result.Text);
        for (var i = 0; i < 4; i++)
        {
            Assert.True(result.Corners[i].DistanceTo(corners[i]) <= tolerance, $"The corner {i} is at {result.Corners[i]} instead of {corners[i]}");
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
#pragma warning disable CA5394 // The noise must be the same each time the test runs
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

    [Fact]
    public void ReadQRCodes_PhotographWhoseDataLooksLikeAnEmptyVersion1Symbol()
    {
        // Three patterns of the data of this blurred version 6 symbol, photographed at an angle, look like the finder
        // patterns of a version 1 symbol. Its modules are corrected into a symbol whose data starts with the terminator: an
        // empty text, which is not read (fuzz regression)
        var text = new string('\0', 7) + "O\b" + new string('\0', 86) + "LL\0\0 W\u001C\0" + "0\u0002";
        var qrCode = QRCode.Create(text);
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 3 });
        var size = image.Width;
        var offset = size / 5d;
        var transform = ProjectiveTransform.CreateFromQuadrilateral(
            new RectangleD(0, 0, size, size),
            new PointD(48 / 255d * offset, 49 / 255d * offset),
            new PointD(size - (50 / 255d * offset), 51 / 255d * offset),
            new PointD(size - (52 / 255d * offset), size - (53 / 255d * offset)),
            new PointD(54 / 255d * offset, size - (55 / 255d * offset)));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
        image.GaussianBlur(56 / 255d * 3 * 0.6);
        ApplyShadow(image, darkest: 1 - (26 / 255d * 0.6));

        Assert.Equal(QRCodeDecoder.Decode(qrCode).Text, Assert.Single(image.ReadQRCodes()).Text);
    }

    private static void ApplyShadow(Image<Rgba32> image, double darkest)
    {
        // The luminance falls from the left edge to the right edge, down to `darkest` of it
        image.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var factor = 1 - ((1 - darkest) * x / row.Length);
                    var pixel = row[x];
                    row[x] = new Rgba32((byte)(pixel.R * factor), (byte)(pixel.G * factor), (byte)(pixel.B * factor), pixel.A);
                }
            }
        });
    }

    [Fact]
    public void ReadQRCodes_ColorsTransparencyAndInversion()
    {
        var qrCode = QRCode.Create("Colors");
        using var gradient = qrCode.ToImage(new QRCodeRenderOptions
        {
            ModuleSize = 5,
            DarkPaint = new LinearGradientPaint(0, 0, 200, 200, [new SceneGradientStop(0, new SceneColor(0x00, 0x33, 0x66)), new SceneGradientStop(1, new SceneColor(0x66, 0x00, 0x33))]),
            LightPaint = Paint(new Rgba32(0xFF, 0xF8, 0xE0)),
        });
        Assert.Equal("Colors", Assert.Single(gradient.ReadQRCodes()).Text);

        using var transparent = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 5, LightPaint = null });
        Assert.Equal("Colors", Assert.Single(transparent.ReadQRCodes()).Text);

        using var inverted = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 5, DarkPaint = Paint(Colors.White), LightPaint = Paint(Colors.Black) });
        Assert.Equal("Colors", Assert.Single(inverted.ReadQRCodes()).Text);
        Assert.Empty(inverted.ReadQRCodes(new QRCodeReadingOptions { TryInverted = false }));
    }

    [Fact]
    public void ReadQRCodes_SeveralSymbols()
    {
        using var image = new Image<Rgba32>(900, 500, Colors.White);
        var options = new QRCodeRenderOptions { ModuleSize = 4 };
        image.Draw(canvas =>
        {
            canvas.DrawQRCode(QRCode.Create("First"), new PointD(10, 10), options);
            canvas.DrawQRCode(QRCode.Create("Second", ErrorCorrectionLevel.H), new PointD(300, 20), options);
            canvas.DrawQRCode(QRCode.CreateMicroQR("MICRO"), new PointD(600, 30), options);
            canvas.DrawQRCode(QRCode.CreateRMQR("RECTANGULAR"), new PointD(20, 300), options);
            canvas.DrawQRCode(QRCode.Create("Third"), new PointD(700, 300), options);
        });

        var results = image.ReadQRCodes();

        Assert.Equal(["First", "MICRO", "RECTANGULAR", "Second", "Third"], results.Select(result => result.Text).Order(StringComparer.Ordinal).ToArray());
        foreach (var result in results)
        {
            Assert.All(result.Corners, corner => corner.X >= 0 && corner.Y >= 0 && corner.X <= image.Width && corner.Y <= image.Height);
        }

        Assert.HasCount(2, image.ReadQRCodes(new QRCodeReadingOptions { MaximumResults = 2 }));
        Assert.Equal("MICRO", Assert.Single(image.ReadQRCodes(new QRCodeReadingOptions { Types = [QRCodeType.MicroQR] })).Text);
    }

    [Fact]
    public void ReadQRCodes_SheetOfSymbols()
    {
        using var image = new Image<Rgba32>(1000, 1000, Colors.White);
        var options = new QRCodeRenderOptions { ModuleSize = 3 };
        image.Draw(canvas =>
        {
            for (var i = 0; i < 64; i++)
            {
                canvas.DrawQRCode(QRCode.Create($"Label {i}"), new PointD(10 + (i % 8 * 120), 10 + (i / 8 * 120)), options);
            }
        });

        var results = image.ReadQRCodes();

        Assert.Equal(Enumerable.Range(0, 64).Select(i => $"Label {i}").Order(StringComparer.Ordinal), results.Select(result => result.Text).Order(StringComparer.Ordinal));
        Assert.Single(image.ReadQRCodes(new QRCodeReadingOptions { MaximumResults = 1 }));
    }

    [Fact]
    public void ReadQRCodes_NoSymbol()
    {
        using var blank = new Image<Rgba32>(200, 100, Colors.White);
        Assert.Empty(blank.ReadQRCodes());

        using var barcode = Barcode.CreateEan13("590123412345").ToImage();
        Assert.Empty(barcode.ReadQRCodes());

        Assert.Throws<ArgumentNullException>("image", () => QRCodeImageReader.ReadQRCodes(null!));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new QRCodeReadingOptions { MaximumResults = 0 });
        using var canceled = QRCode.Create("Canceled").ToImage();
        Assert.Throws<OperationCanceledException>(() => canceled.ReadQRCodes(cancellationToken: new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ReadmeExample_ReadBarcodes2D()
    {
        #region ImagingBarcodes_ReadBarcodes2D
        using var image = Barcode2D.CreateDataMatrix("https://www.meziantou.net").ToImage(); // or Image.Load("label.png")

        var results = image.ReadBarcodes2D();

        var result = Assert.Single(results);
        Assert.Equal((Barcode2DType.DataMatrix, "https://www.meziantou.net"), (result.Result.Type, result.Text));
        #endregion
    }

    public static TheoryData<Barcode2DType, string, int> ReadableBarcodes2D()
    {
        var data = new TheoryData<Barcode2DType, string, int>();
        foreach (var moduleSize in (int[])[2, 3, 5])
        {
            foreach (var type in (Barcode2DType[])[Barcode2DType.DataMatrix, Barcode2DType.Pdf417, Barcode2DType.Aztec])
            {
                data.Add(type, "Hello", moduleSize);
                data.Add(type, "https://www.example.com/a-longer-text-for-a-larger-symbol-0123456789", moduleSize);
            }
        }

        data.Add(Barcode2DType.DataMatrix, string.Concat(Enumerable.Repeat("Data Matrix with several data regions. ", 8)), 2);
        data.Add(Barcode2DType.Aztec, string.Concat(Enumerable.Repeat("Full-range Aztec symbol with a reference grid. ", 8)), 2);
        return data;
    }

    [Theory]
    [MemberData(nameof(ReadableBarcodes2D))]
    public void ReadBarcodes2D_RendersReadBack(Barcode2DType type, string text, int moduleSize)
    {
        using var image = CreateBarcode2D(type, text).ToImage(new Barcode2DRenderOptions { ModuleSize = moduleSize });

        var result = Assert.Single(image.ReadBarcodes2D());

        Assert.Equal((type, text), (result.Result.Type, result.Text));
        Assert.All(result.Corners, corner => corner.X >= 0 && corner.Y >= 0 && corner.X <= image.Width && corner.Y <= image.Height);
    }

    [Theory]
    [InlineData(Barcode2DType.DataMatrix, 90)]
    [InlineData(Barcode2DType.DataMatrix, 180)]
    [InlineData(Barcode2DType.DataMatrix, 17)]
    [InlineData(Barcode2DType.DataMatrix, 300)]
    [InlineData(Barcode2DType.Aztec, 90)]
    [InlineData(Barcode2DType.Aztec, 25)]
    [InlineData(Barcode2DType.Aztec, 200)]
    [InlineData(Barcode2DType.Pdf417, 90)]
    [InlineData(Barcode2DType.Pdf417, 180)]
    [InlineData(Barcode2DType.Pdf417, 270)]
    public void ReadBarcodes2D_Rotated(Barcode2DType type, double degrees)
    {
        using var image = CreateBarcode2D(type, "Rotated 2D symbol").ToImage(new Barcode2DRenderOptions { ModuleSize = 5 });
        image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        var result = Assert.Single(image.ReadBarcodes2D());

        Assert.Equal((type, "Rotated 2D symbol"), (result.Result.Type, result.Text));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(10)]
    public void ReadBarcodes2D_AztecAtAnyAngle(int moduleSize)
    {
        // A compact symbol, and a full-range one
        foreach (var text in (string[])["Rotated 2D symbol", new string('x', 100)])
        {
            var barcode = Barcode2D.CreateAztec(text);
            for (var degrees = 5; degrees < 360; degrees += 10)
            {
                using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = moduleSize });
                image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

                var results = image.ReadBarcodes2D();
                Assert.True(results.Count is 1 && results[0].Text == text, $"The {barcode.Width}x{barcode.Height} symbol turned by {degrees} degrees is not read");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ReadBarcodes2D_AztecOnACheckerboard(int cellSize)
    {
        // Each cell of a checkerboard looks like a small bullseye: there are more of them than the reader looks at, before
        // the symbol in the order of the rows
        using var image = new Image<Rgba32>(500, 500, Colors.White);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                image.Frames[0][x, y] = ((x / cellSize) + (y / cellSize)) % 2 is 0 ? Colors.Black : Colors.White;
            }
        }

        image.Draw(canvas => canvas.DrawBarcode2D(Barcode2D.CreateAztec("Aztec"), new PointD(330, 330), new Barcode2DRenderOptions { ModuleSize = 6 }));

        Assert.Equal("Aztec", Assert.Single(image.ReadBarcodes2D(new Barcode2DReadingOptions { Types = [Barcode2DType.Aztec] })).Text);
    }

    [Theory]
    [InlineData(150)]
    [InlineData(600)]
    public void LocateAztec_Checkerboard_LooksAtALimitedNumberOfModules(int size)
    {
        // The last bullseye can go over the limit by the modules looked at for one symbol
        using var binary = CreateBinaryImage(size, size, (x, y) => ((x / 2) + (y / 2)) % 2 is 0);
        var sampledModules = Internal.Barcode2DLocator.LocateAztec(binary, [], [], maximumResults: 1, CancellationToken.None);
        Assert.InRange(sampledModules, 1, Internal.Barcode2DLocator.MaximumSampledModules + 1_000_000);
    }

    [Theory]
    [InlineData("8x18", RotateMode.Rotate90)]
    [InlineData("8x18", RotateMode.Rotate270)]
    [InlineData("Portrait 8x32", RotateMode.Rotate90)]
    [InlineData("Portrait rectangle of 12x36", RotateMode.Rotate270)]
    public void ReadBarcodes2D_RectangularDataMatrixInPortrait(string text, RotateMode rotation)
    {
        using var image = Barcode2D.CreateDataMatrix(text, new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }).ToImage(new Barcode2DRenderOptions { ModuleSize = 4 });
        image.Rotate(rotation);

        Assert.True(image.Height > image.Width);
        Assert.Equal(text, Assert.Single(image.ReadBarcodes2D()).Text);
    }

    [Theory]
    [InlineData(8, 48)]
    [InlineData(8, 64)]
    [InlineData(8, 80)]
    [InlineData(8, 96)]
    [InlineData(8, 120)]
    [InlineData(8, 144)]
    [InlineData(12, 64)]
    [InlineData(12, 88)]
    [InlineData(16, 64)]
    [InlineData(20, 36)]
    [InlineData(20, 44)]
    [InlineData(20, 64)]
    [InlineData(22, 48)]
    [InlineData(24, 48)]
    [InlineData(24, 64)]
    [InlineData(26, 40)]
    [InlineData(26, 48)]
    [InlineData(26, 64)]
    public void ReadBarcodes2D_DataMatrixRectangularExtension(int height, int width)
    {
        var text = $"DMRE {height}x{width}";
        var barcode = Barcode2D.CreateDataMatrix(text, new DataMatrixOptions { Height = height, Width = width });
        foreach (var moduleSize in (int[])[3, 5])
        {
            foreach (var degrees in (int[])[0, 11, 45, 90, 180, 200, 270, 300])
            {
                using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = moduleSize }).CloneAs<Rgba32>();
                image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

                var results = image.ReadBarcodes2D();
                Assert.True(results.Count is 1 && results[0].Text == text, $"The symbol with modules of {moduleSize} pixels turned by {degrees} degrees is not read");
            }
        }
    }

    [Theory]
    [InlineData(8, 48)]
    [InlineData(8, 144)]
    [InlineData(12, 88)]
    [InlineData(26, 64)]
    public void ReadBarcodes2D_DataMatrixRectangularExtensionWithSmallModules(int height, int width)
    {
        // Modules of 2 pixels, slightly turned and blurred
        const int RenderedModuleSize = 12;
        var text = $"DMRE {height}x{width}";
        var barcode = Barcode2D.CreateDataMatrix(text, new DataMatrixOptions { Height = height, Width = width });
        foreach (var degrees in (double[])[0, 1.2, 3])
        {
            using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = RenderedModuleSize }).CloneAs<Rgba32>();
            image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
            image.GaussianBlur(RenderedModuleSize * 0.35);
            image.Resize(new ResizeOptions(image.Width / (RenderedModuleSize / 2), image.Height / (RenderedModuleSize / 2)));

            var results = image.ReadBarcodes2D();
            Assert.True(results.Count is 1 && results[0].Text == text, $"The symbol turned by {degrees} degrees is not read");
        }
    }

    [Theory]
    [InlineData(8, 48)]
    [InlineData(8, 144)]
    [InlineData(12, 88)]
    [InlineData(26, 40)]
    [InlineData(26, 64)]
    public void ReadBarcodes2D_DataMatrixRectangularExtensionInPerspective(int height, int width)
    {
        var text = $"DMRE {height}x{width}";
        using var image = Barcode2D.CreateDataMatrix(text, new DataMatrixOptions { Height = height, Width = width }).ToImage(new Barcode2DRenderOptions { ModuleSize = 6 }).CloneAs<Rgba32>();
        var (w, h) = (image.Width, image.Height);
        var transform = ProjectiveTransform.CreateFromQuadrilateral(
            new RectangleD(0, 0, w, h),
            new PointD(0, 0),
            new PointD(w * 0.96, h * 0.06),
            new PointD(w * 0.94, h * 0.92),
            new PointD(w * 0.02, h));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        Assert.Equal(text, Assert.Single(image.ReadBarcodes2D()).Text);
    }

    [Fact]
    public void ReadBarcodes2D_DataMatrixWhoseDataLooksLikeAnAztecSymbol()
    {
        // The modules of this 72x72 symbol have an Aztec bullseye, and an Aztec symbol is read inside it (fuzz regression)
        const string Text = "^_o\uDC911\uDC91\uDC91\uDC91\uDC91\u0011\u0000\u0000@^_*ABC\u0009\u0000\u0000\u0000\u0000\uDCCB\uDCCB\uDCCB\uDCCB;\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\u0000\u0000\u0000\u0000\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCBN\uDCC3\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\uDCCB\u0000\u0000>\u0000-";
        var barcode = Barcode2D.CreateDataMatrix(Text);
        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 3 });

        var result = Assert.Single(image.ReadBarcodes2D());

        Assert.Equal((Barcode2DType.DataMatrix, Barcode2DDecoder.Decode(barcode).Text), (result.Result.Type, result.Text));
    }

    [Fact]
    public void ReadBarcodes2D_PhotographOfADataMatrixWhoseDataLooksLikeAnAztecSymbol()
    {
        // A row and a column of this blurred 52x52 symbol, photographed at an angle, look like the bullseye of a compact
        // Aztec symbol, but the modules around them do not (fuzz regression)
        var text = "\uFFFD\uFFFDWW" + new string('\uFFFD', 50) + "WWWWWWWLORH;;";
        var barcode = Barcode2D.CreateDataMatrix(text);
        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 3 });
        var size = image.Width;
        var offset = size / 5d;
        var transform = ProjectiveTransform.CreateFromQuadrilateral(
            new RectangleD(0, 0, size, size),
            new PointD(offset, offset),
            new PointD(size - offset, offset),
            new PointD(size - (79 / 255d * offset), size - (82 / 255d * offset)),
            new PointD(76 / 255d * offset, size - (68 / 255d * offset)));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
        image.GaussianBlur(87 / 255d * 3 * 0.6);

        // The reader may not read the Data Matrix symbol of this photograph, but there is no Aztec symbol to read
        Assert.DoesNotContain(image.ReadBarcodes2D(), result => result.Result.Type is Barcode2DType.Aztec);
    }

    [Fact]
    public void ReadBarcodes2D_PhotographOfAFullRangeAztecSymbolSampledOnAWrongGrid()
    {
        // Sampled on the grid of a 1-layer symbol, the center of this 37x37 symbol photographed at an angle has a mode
        // message corrected to 2 check codewords, and its data are corrected to another text. Its reference grid is not
        // there, so the reader reads the 5-layer symbol (fuzz regression)
        var text = new string('\0', 7) + "\uDCD3\uDCD3f" + new string('\uDCFF', 20) + "\uDCD3";
        var barcode = Barcode2D.CreateAztec(text);
        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 6 });
        var size = image.Width;
        var offset = size / 5d;
        var transform = ProjectiveTransform.CreateFromQuadrilateral(
            new RectangleD(0, 0, size, size),
            new PointD(offset, offset),
            new PointD(size, 0),
            new PointD(size - (16 / 255d * offset), size - (211 / 255d * offset)),
            new PointD(211 / 255d * offset, size - (211 / 255d * offset)));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
        image.GaussianBlur(48 / 255d * 6 * 0.6);

        var result = Assert.Single(image.ReadBarcodes2D());
        Assert.Equal((Barcode2DType.Aztec, Barcode2DDecoder.Decode(barcode).Text), (result.Result.Type, result.Text));
    }

    [Theory]
    [InlineData("Same label", "Same label", false)]
    [InlineData("Upper label", "Lower label", false)]
    [InlineData("Upper label", "Lower label", true)]
    public void ReadBarcodes2D_Pdf417LabelsAboveEachOther(string upper, string lower, bool rotate)
    {
        var options = new Pdf417Options { Columns = 2 };
        using var image = new Image<Rgba32>(400, 400, Colors.White);
        image.Draw(canvas =>
        {
            canvas.DrawBarcode2D(Barcode2D.CreatePdf417(upper, options), new PointD(20, 20), new Barcode2DRenderOptions { ModuleSize = 2 });
            canvas.DrawBarcode2D(Barcode2D.CreatePdf417(lower, options), new PointD(20, 200), new Barcode2DRenderOptions { ModuleSize = 2 });
        });
        if (rotate)
        {
            image.Rotate(RotateMode.Rotate90);
        }

        var results = image.ReadBarcodes2D().OrderBy(result => rotate ? -result.Corners[0].X : result.Corners[0].Y).ToList();

        Assert.Equal([upper, lower], results.Select(result => result.Text).ToArray());
        Assert.True(results[0].Corners.Max(corner => rotate ? -corner.X : corner.Y) < results[1].Corners.Min(corner => rotate ? -corner.X : corner.Y));
    }

    [Theory]
    [InlineData(Barcode2DType.DataMatrix)]
    [InlineData(Barcode2DType.Pdf417)]
    [InlineData(Barcode2DType.Aztec)]
    public void ReadBarcodes2D_MirroredInvertedAndCompressed(Barcode2DType type)
    {
        var barcode = CreateBarcode2D(type, "Mirrored 2D symbol");
        using var mirrored = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 4 });
        mirrored.Flip(FlipMode.Horizontal);
        Assert.Equal("Mirrored 2D symbol", Assert.Single(mirrored.ReadBarcodes2D()).Text);

        using var inverted = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 4, DarkPaint = Paint(Colors.White), LightPaint = Paint(Colors.Black) });
        Assert.Equal("Mirrored 2D symbol", Assert.Single(inverted.ReadBarcodes2D()).Text);
        Assert.Empty(inverted.ReadBarcodes2D(new Barcode2DReadingOptions { TryInverted = false }));

        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 5 });
        image.GaussianBlur(0.7);
        using var jpeg = new MemoryStream();
        image.Save(jpeg, new JpegEncoder { Quality = 70 });
        using var decoded = Image.Load(jpeg.ToArray());
        Assert.Equal("Mirrored 2D symbol", Assert.Single(decoded.ReadBarcodes2D()).Text);
    }

    [Theory]
    [InlineData(Barcode2DType.DataMatrix)]
    [InlineData(Barcode2DType.Aztec)]
    public void ReadBarcodes2D_Perspective(Barcode2DType type)
    {
        // A photograph taken at an angle: the symbol is not a rectangle
        var text = "Perspective: the symbol is photographed at an angle";
        using var image = CreateBarcode2D(type, text).ToImage(new Barcode2DRenderOptions { ModuleSize = 8 });
        var size = image.Width;
        var transform = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, size, size), new PointD(30, 10), new PointD(size - 10, 50), new PointD(size - 40, size - 20), new PointD(5, size - 5));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        Assert.Equal((type, text), (Assert.Single(image.ReadBarcodes2D()).Result.Type, Assert.Single(image.ReadBarcodes2D()).Text));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(30)]
    public void ReadBarcodes2D_Pdf417InPerspective(int columns)
    {
        const string Text = "A PDF417 symbol photographed at an angle, 0123456789";
        var barcode = Barcode2D.CreatePdf417(Text, new Pdf417Options { Columns = columns });
        foreach (var rotation in (RotateMode[])[RotateMode.None, RotateMode.Rotate90, RotateMode.Rotate180])
        {
            foreach (var mirrored in (bool[])[false, true])
            {
                using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 4 }).CloneAs<Rgba32>();
                var (w, h) = (image.Width, image.Height);

                // The stop pattern is farther than the start pattern: its modules are narrower
                var transform = ProjectiveTransform.CreateFromQuadrilateral(
                    new RectangleD(0, 0, w, h),
                    new PointD(0, 0),
                    new PointD(w * 0.96, h * 0.12),
                    new PointD(w * 0.94, h * 0.88),
                    new PointD(w * 0.02, h));
                image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
                if (mirrored)
                {
                    image.Flip(FlipMode.Horizontal);
                }

                if (rotation is not RotateMode.None)
                {
                    image.Rotate(rotation);
                }

                var result = Assert.Single(image.ReadBarcodes2D());
                Assert.Equal((Text, Barcode2DType.Pdf417), (result.Text, result.Result.Type));
            }
        }
    }

    [Theory]
    [InlineData(5, 3)]
    [InlineData(-14, 3)]
    [InlineData(30, 3)]
    [InlineData(45, 5)]
    [InlineData(-60, 3)]
    [InlineData(110, 3)]
    [InlineData(200, 3)]
    public void ReadBarcodes2D_TurnedPdf417(double angle, int rowHeight)
    {
        const string Text = "A turned PDF417 symbol";
        using var image = Barcode2D.CreatePdf417(Text, new Pdf417Options { Columns = 4, RowHeight = rowHeight }).ToImage(new Barcode2DRenderOptions { ModuleSize = 4 }).CloneAs<Rgba32>();
        var (width, height) = (image.Width - (2 * 2 * 4), image.Height - (2 * 2 * 4));
        image.Rotate(angle, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        var result = Assert.Single(image.ReadBarcodes2D());
        Assert.Equal((Text, Barcode2DType.Pdf417), (result.Text, result.Result.Type));

        // The corners are those of the symbol, without its quiet zone of 2 modules
        double[] sides = [.. Enumerable.Range(0, 4).Select(i => result.Corners[i].DistanceTo(result.Corners[(i + 1) % 4])).Order()];
        Assert.InRange(sides[0], height - 6, height + 6);
        Assert.InRange(sides[1], height - 6, height + 6);
        Assert.InRange(sides[2], width - 6, width + 6);
        Assert.InRange(sides[3], width - 6, width + 6);
    }

    // A stain on the data and one on the start pattern: the codewords after the stain are read, and the side goes on after it
    [Fact]
    public void ReadBarcodes2D_StainedPdf417InPerspective()
    {
        const string Text = "A stained PDF417 symbol";
        using var image = Barcode2D.CreatePdf417(Text, new Pdf417Options { Columns = 5, SecurityLevel = 5 }).ToImage(new Barcode2DRenderOptions { ModuleSize = 4 }).CloneAs<Rgba32>();
        var (w, h) = (image.Width, image.Height);
        image.Draw(canvas =>
        {
            canvas.FillRectangle(new SolidBrush(Colors.Black), new RectangleD(w * 0.4, h * 0.3, w * 0.12, h * 0.2));
            canvas.FillRectangle(new SolidBrush(Colors.Black), new RectangleD(16, h * 0.7, 60, h * 0.06));
        });
        var transform = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, w, h), new PointD(0, 0), new PointD(w * 0.96, h * 0.12), new PointD(w * 0.94, h * 0.88), new PointD(w * 0.02, h));
        image.Transform(transform, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        Assert.Equal(Text, Assert.Single(image.ReadBarcodes2D()).Text);
    }

    // Each side of a symbol faces the sides of the other ones too
    [Theory]
    [InlineData(-8)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(172)]
    public void ReadBarcodes2D_ManyTurnedPdf417(double angle)
    {
        var barcodes = Enumerable.Range(0, 8).Select(index => Barcode2D.CreatePdf417($"LABEL {index}", new Pdf417Options { Columns = 4 })).ToArray();
        using var image = CreateTurnedColumn(barcodes, angle);

        Assert.Equal(Enumerable.Range(0, 8).Select(index => $"LABEL {index}"), image.ReadBarcodes2D().Select(result => result.Text).Order(StringComparer.Ordinal));
    }

    // The middle of the first symbol is between the sides of the second one and its own
    [Theory]
    [InlineData(-15)]
    [InlineData(8)]
    [InlineData(15)]
    public void ReadBarcodes2D_TurnedPdf417NextToANarrowerOne(double angle)
    {
        Barcode2D[] barcodes = [Barcode2D.CreatePdf417(new string('x', 90), new Pdf417Options { Columns = 4 }), Barcode2D.CreatePdf417("WIDE", new Pdf417Options { Columns = 9 })];
        using var image = CreateTurnedColumn(barcodes, angle);

        Assert.Equal(["WIDE", new string('x', 90)], image.ReadBarcodes2D().Select(result => result.Text).Order(StringComparer.Ordinal));
    }

    // Symbols with modules of 3 pixels, one below the other, turned by an angle
    private static Image<Rgba32> CreateTurnedColumn(Barcode2D[] barcodes, double angle)
    {
        const int ModuleSize = 3;
        const int Margin = 40;
        var width = (barcodes.Max(barcode => barcode.Width) * ModuleSize) + (2 * Margin);
        var image = new Image<Rgba32>(width, barcodes.Sum(barcode => (barcode.Height * ModuleSize) + Margin) + Margin, Colors.White);
        var top = Margin;
        foreach (var barcode in barcodes)
        {
            var left = (width - (barcode.Width * ModuleSize)) / 2;
            for (var y = 0; y < barcode.Height * ModuleSize; y++)
            {
                for (var x = 0; x < barcode.Width * ModuleSize; x++)
                {
                    if (barcode[y / ModuleSize, x / ModuleSize])
                    {
                        image.Frames[0][left + x, top + y] = Colors.Black;
                    }
                }
            }

            top += (barcode.Height * ModuleSize) + Margin;
        }

        image.Rotate(angle, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
        return image;
    }

    // Thousands of sides that do not match: start patterns, then start patterns that are read from the right
    [Fact]
    public void ReadBarcodes2D_ManySidesOfPdf417()
    {
        const int Size = 1200;
        int[] start = [8, 1, 1, 1, 1, 1, 1, 3];
        int[] reversedStart = [3, 1, 1, 1, 1, 1, 1, 8];
        using var image = new Image<Rgba32>(Size, Size, Colors.White);
        for (var x = 0; x < Size; x++)
        {
            var (pattern, isBar, position) = x < Size / 2 ? (start, 0, x % 17) : (reversedStart, 1, x % 17);
            var index = 0;
            while (position >= pattern[index])
            {
                position -= pattern[index++];
            }

            for (var y = 0; y < Size && index % 2 == isBar; y++)
            {
                if (y % 9 < 5)
                {
                    image.Frames[0][x, y] = Colors.Black;
                }
            }
        }

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        Assert.Empty(image.ReadBarcodes2D(new Barcode2DReadingOptions { Types = [Barcode2DType.Pdf417] }));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocatedBytes, 0, 200_000_000);
    }

    // The transform of a square to these corners is bounded only when they are convex
    [Fact]
    public void IsConvexQuadrilateral()
    {
        Assert.True(Internal.Geometry.IsConvexQuadrilateral([new(0, 0), new(10, 1), new(9, 8), new(1, 10)]));
        Assert.True(Internal.Geometry.IsConvexQuadrilateral([new(1, 10), new(9, 8), new(10, 1), new(0, 0)]));

        // A corner inside the others, sides that cross, and three corners on a line
        Assert.False(Internal.Geometry.IsConvexQuadrilateral([new(0, 0), new(120, 60), new(130, 130), new(100, 70)]));
        Assert.False(Internal.Geometry.IsConvexQuadrilateral([new(0, 0), new(10, 10), new(10, 0), new(0, 10)]));
        Assert.False(Internal.Geometry.IsConvexQuadrilateral([new(0, 0), new(5, 0), new(10, 0), new(0, 10)]));
    }

    // The image is within the resource limits, the enlarged one is not: it is not searched
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadSmallModules_EnlargedImageOverTheResourceLimits(bool customLimits)
    {
        var configuration = customLimits ? new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 900 } } : null;
        var width = customLimits ? 800 : 17_000;
        using var qrCode = Reduce(QRCode.Create("SMALL 42").ToImage(new QRCodeRenderOptions { ModuleSize = 12 }), moduleSize: 1.4, angle: 1.2);
        using var barcode = Reduce(Barcode.CreateEan13("590123412345").ToImage(new BarcodeRenderOptions { ModuleWidth = 12, ModuleHeight = 400 }), moduleSize: 1.4, angle: 1.4, blur: 5.4);
        Assert.Single(qrCode.ReadQRCodes());
        Assert.Single(barcode.ReadBarcodes());

        using var wideQRCode = Widen(qrCode);
        using var wideBarcode = Widen(barcode);

        Assert.Empty(wideQRCode.ReadQRCodes());
        Assert.Empty(wideBarcode.ReadBarcodes());

        Image<Rgba32> Widen(Image<Rgba32> source)
        {
            var image = new Image<Rgba32>(width, source.Height, Colors.White, configuration);
            for (var y = 0; y < source.Height; y++)
            {
                for (var x = 0; x < source.Width; x++)
                {
                    image.Frames[0][x, y] = source.Frames[0][x, y];
                }
            }

            return image;
        }
    }

    // The symbols of a low-resolution photograph: their modules do not fall on whole pixels
    [Theory]
    [InlineData(QRCodeType.Standard, 1.4)]
    [InlineData(QRCodeType.Standard, 1.6)]
    [InlineData(QRCodeType.MicroQR, 2)]
    [InlineData(QRCodeType.RMQR, 1.4)]
    public void ReadQRCodes_SmallModules(QRCodeType type, double moduleSize)
    {
        var qrCode = CreateQRCode("SMALL 42", type);
        foreach (var angle in (double[])[-3, 1.2, 4])
        {
            using var image = Reduce(qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 12 }), moduleSize, angle);
            var expectedWidth = qrCode.Width * moduleSize;

            var result = Assert.Single(image.ReadQRCodes());
            Assert.Equal(("SMALL 42", type), (result.Text, result.Result.Type));

            // The corners are those of the image, not of the enlarged one
            Assert.InRange(result.Corners[0].DistanceTo(result.Corners[1]), expectedWidth * 0.93, expectedWidth * 1.07);
            Assert.All(result.Corners, corner => Assert.True(corner.X > 0 && corner.X < image.Width && corner.Y > 0 && corner.Y < image.Height));
        }
    }

    [Theory]
    [InlineData(Barcode2DType.DataMatrix, 1.8)]
    [InlineData(Barcode2DType.DataMatrix, 2)]
    [InlineData(Barcode2DType.Aztec, 1.8)]
    [InlineData(Barcode2DType.Pdf417, 1.4)]
    public void ReadBarcodes2D_SmallModules(Barcode2DType type, double moduleSize)
    {
        const string Text = "https://www.meziantou.net/";
        var barcode = CreateBarcode2D(type, Text);
        foreach (var angle in (double[])[-3, 1.2, 4])
        {
            using var image = Reduce(barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 12 }), moduleSize, angle);
            var expectedWidth = barcode.Width * moduleSize;

            var result = Assert.Single(image.ReadBarcodes2D());
            Assert.Equal((Text, type), (result.Text, result.Result.Type));
            Assert.InRange(result.Corners[0].DistanceTo(result.Corners[1]), expectedWidth * 0.93, expectedWidth * 1.07);
        }
    }

    [Theory]
    [InlineData(-3.5)]
    [InlineData(-2.8)]
    [InlineData(1.4)]
    [InlineData(3.5)]
    public void ReadBarcodes_NarrowBars(double angle)
    {
        var barcode = Barcode.CreateEan13("590123412345");
        using var image = Reduce(barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 12, ModuleHeight = 400 }), moduleSize: 1.4, angle, blur: 5.4);

        var result = Assert.Single(image.ReadBarcodes());
        Assert.Equal(("5901234123457", BarcodeType.Ean13), (result.Text, result.Result.Type));

        // The corners are those of the image, not of the enlarged one
        Assert.InRange(result.Corners[0].DistanceTo(result.Corners[1]), barcode.Width * 1.4 * 0.95, barcode.Width * 1.4 * 1.05);
    }

    // The bars are too blurred for their symbology, and those of the enlarged image look like a GS1 DataBar symbol
    [Fact]
    public void ReadBarcodes_TooBlurredNarrowBars()
    {
        using var image = Reduce(Barcode.CreateCode128("MEZIANTOU-42").ToImage(new BarcodeRenderOptions { ModuleWidth = 12, ModuleHeight = 400 }), moduleSize: 2, angle: 0, blur: 7.2);

        Assert.Empty(image.ReadBarcodes());
    }

    // Turns and blurs an image whose modules are 12 pixels wide, then reduces it
    private static Image<Rgba32> Reduce(Image<Rgba32> image, double moduleSize, double angle, double blur = 4)
    {
        image.Rotate(angle, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });
        image.GaussianBlur(blur);
        image.Resize(new ResizeOptions((int)(image.Width * moduleSize / 12), (int)(image.Height * moduleSize / 12)));
        return image;
    }

    // The modules are 5 pixels wide on a side of the symbol and 2 or 3 on the other one, as on a label around a cylinder
    [Theory]
    [InlineData("STRETCHED", true, false)]
    [InlineData("STRETCHED", false, true)]
    [InlineData("STRETCHED", true, true)]
    [InlineData("A longer text, for a symbol with several data regions: 0123456789", true, true)]
    public void ReadBarcodes2D_StretchedDataMatrix(string text, bool stretchColumns, bool stretchRows)
    {
        var barcode = Barcode2D.CreateDataMatrix(text);
        var columns = GetEdges(barcode.Width, stretchColumns);
        var rows = GetEdges(barcode.Height, stretchRows);
        using var image = new Image<Rgba32>(columns[^1] + 20, rows[^1] + 20, Colors.White);
        for (var row = 0; row < barcode.Height; row++)
        {
            for (var column = 0; column < barcode.Width; column++)
            {
                for (var y = rows[row]; y < rows[row + 1] && barcode[row, column]; y++)
                {
                    for (var x = columns[column]; x < columns[column + 1]; x++)
                    {
                        image.Frames[0][x, y] = Colors.Black;
                    }
                }
            }
        }

        foreach (var degrees in (double[])[0, 90, 180, 270, 20])
        {
            using var turned = image.Clone();
            turned.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

            var result = Assert.Single(turned.ReadBarcodes2D());
            Assert.Equal((Barcode2DType.DataMatrix, text), (result.Result.Type, result.Text));
        }

        static int[] GetEdges(int count, bool stretch)
        {
            var edges = new int[count + 1];
            edges[0] = 20;
            for (var i = 0; i < count; i++)
            {
                edges[i + 1] = 20 + (int)Math.Round(stretch ? (5 * (i + 1)) - (1.25 * (i + 1) * (i + 1) / count) : 4 * (i + 1), MidpointRounding.AwayFromZero);
            }

            return edges;
        }
    }

    [Theory]
    [InlineData(Barcode2DType.DataMatrix)]
    [InlineData(Barcode2DType.Aztec)]
    public void ReadBarcodes2D_ShadowAcrossTheSymbol(Barcode2DType type)
    {
        using var image = CreateBarcode2D(type, "A shadow across the symbol").ToImage(new Barcode2DRenderOptions { ModuleSize = 6 });
        ApplyShadow(image, darkest: 0.15);

        Assert.Equal("A shadow across the symbol", Assert.Single(image.ReadBarcodes2D()).Text);
    }

    [Fact]
    public void ReadBarcodes2D_CompactAztecWhoseRingsContinueInTheModeMessage()
    {
        // The modules of the mode message around this compact bullseye alternate like the rings of a full-range one
        using var image = Barcode2D.CreateAztec("XEv").ToImage(new Barcode2DRenderOptions { ModuleSize = 4 });
        image.Rotate(RotateMode.Rotate90);

        Assert.Equal("XEv", Assert.Single(image.ReadBarcodes2D()).Text);
    }

    [Fact]
    public void ReadBarcodes2D_SeveralSymbols()
    {
        using var image = new Image<Rgba32>(800, 400, Colors.White);
        var options = new Barcode2DRenderOptions { ModuleSize = 3 };
        image.Draw(canvas =>
        {
            canvas.DrawBarcode2D(Barcode2D.CreateDataMatrix("Data Matrix"), new PointD(10, 10), options);
            canvas.DrawBarcode2D(Barcode2D.CreateAztec("Aztec"), new PointD(200, 20), options);
            canvas.DrawBarcode2D(Barcode2D.CreatePdf417("PDF417 symbol"), new PointD(20, 200), options);
            canvas.DrawBarcode2D(Barcode2D.CreateDataMatrix("Rectangle", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }), new PointD(450, 40), options);
        });

        var results = image.ReadBarcodes2D();

        Assert.Equal(["Aztec", "Data Matrix", "PDF417 symbol", "Rectangle"], results.Select(result => result.Text).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Aztec", Assert.Single(image.ReadBarcodes2D(new Barcode2DReadingOptions { Types = [Barcode2DType.Aztec] })).Text);
        Assert.Single(image.ReadBarcodes2D(new Barcode2DReadingOptions { MaximumResults = 1 }));
    }

    [Fact]
    public void ReadBarcodes2D_NoSymbol()
    {
        using var blank = new Image<Rgba32>(200, 100, Colors.White);
        Assert.Empty(blank.ReadBarcodes2D());

        using var qrCode = QRCode.Create("Not a 2D barcode of this reader").ToImage();
        Assert.Empty(qrCode.ReadBarcodes2D());

        Assert.Throws<ArgumentNullException>("image", () => Barcode2DImageReader.ReadBarcodes2D(null!));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new Barcode2DReadingOptions { MaximumResults = 0 });
    }

    private static Barcode2D CreateBarcode2D(Barcode2DType type, string text) => type switch
    {
        Barcode2DType.DataMatrix => Barcode2D.CreateDataMatrix(text),
        Barcode2DType.Pdf417 => Barcode2D.CreatePdf417(text),
        _ => Barcode2D.CreateAztec(text, new AztecOptions { Compact = text.Length > 200 ? false : null }),
    };

    [Fact]
    public void ReadmeExample_ReadBarcodes()
    {
        #region ImagingBarcodes_ReadBarcodes
        using var image = Barcode.CreateEan13("590123412345").ToImage(); // or Image.Load("product.jpg")

        var results = image.ReadBarcodes();

        var result = Assert.Single(results);
        Assert.Equal((BarcodeType.Ean13, "5901234123457"), (result.Result.Type, result.Text));
        #endregion
    }

    public static TheoryData<BarcodeType, int> ReadableBarcodes()
    {
        var data = new TheoryData<BarcodeType, int>();
        foreach (var type in Enum.GetValues<BarcodeType>())
        {
            foreach (var moduleWidth in (int[])[2, 3])
            {
                data.Add(type, moduleWidth);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ReadableBarcodes))]
    public void ReadBarcodes_RendersReadBack(BarcodeType type, int moduleWidth)
    {
        var barcode = CreateSample(type);
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = moduleWidth });

        var result = Assert.Single(image.ReadBarcodes());

        // An EAN-13 symbol whose first digit is 0 is a UPC-A symbol; a single-row Expanded Stacked symbol is Expanded
        Assert.Equal(barcode.Text, result.Text);
        Assert.Equal(type, result.Result.Type);
    }

    [Theory]
    [InlineData(BarcodeType.Code128, 90)]
    [InlineData(BarcodeType.Code128, 180)]
    [InlineData(BarcodeType.Code128, 270)]
    [InlineData(BarcodeType.Code128, 30)]
    [InlineData(BarcodeType.Ean13, 180)]
    [InlineData(BarcodeType.Ean13, 120)]
    [InlineData(BarcodeType.Code39, 90)]
    [InlineData(BarcodeType.Gs1DataBar, 90)]
    [InlineData(BarcodeType.Gs1DataBarStacked, 180)]
    [InlineData(BarcodeType.Gs1DataBarExpandedStacked, 90)]
    public void ReadBarcodes_Rotated(BarcodeType type, double degrees)
    {
        var barcode = CreateSample(type);
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 3, ModuleHeight = 120 });
        image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        var result = Assert.Single(image.ReadBarcodes());

        Assert.Equal((type, barcode.Text), (result.Result.Type, result.Text));
    }

    // The bounding boxes of the labels overlap although the labels do not
    [Theory]
    [InlineData(0, 40, "LABEL-B")]
    [InlineData(30, 40, "LABEL-B")]
    [InlineData(30, 150, "LABEL-B")]
    [InlineData(60, 40, "LABEL-B")]
    [InlineData(90, 40, "LABEL-B")]
    [InlineData(120, 40, "LABEL-B")]
    [InlineData(120, 150, "LABEL-B")]
    [InlineData(150, 40, "LABEL-B")]
    [InlineData(30, 40, "LABEL-A")]
    [InlineData(120, 40, "LABEL-A")]
    public void ReadBarcodes_ParallelLabels(double degrees, int distance, string secondLabel)
    {
        var options = new BarcodeRenderOptions { ModuleWidth = 3, ModuleHeight = 80 };
        using var image = new Image<Rgba32>(500, 260 + distance, Colors.White);
        image.Draw(canvas =>
        {
            canvas.DrawBarcode(Barcode.CreateCode128("LABEL-A"), new PointD(50, 50), options);
            canvas.DrawBarcode(Barcode.CreateCode128(secondLabel), new PointD(50, 130 + distance), options);
        });
        image.Rotate(degrees, new TransformOptions { BackgroundColor = Rgba64.FromRgba32(Colors.White) });

        var results = image.ReadBarcodes();

        Assert.Equal(["LABEL-A", secondLabel], results.Select(result => result.Text).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(RotateMode.None)]
    [InlineData(RotateMode.Rotate90)]
    [InlineData(RotateMode.Rotate180)]
    [InlineData(RotateMode.Rotate270)]
    public void ReadBarcodes_Code128WhoseBarsReadBackwardAsADataBar(RotateMode rotation)
    {
        // Read backward, characters of this symbol make a GS1 DataBar symbol whose checksum matches (fuzz regression)
        const string Text = " B\t\0\t\ta\0\u001B\ta\0\u001B\u0011\u0011\tb\0\0c;";
        var barcode = Barcode.CreateCode128(Text);
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 40 });
        if (rotation is not RotateMode.None)
        {
            image.Rotate(rotation);
        }

        var result = Assert.Single(image.ReadBarcodes());

        Assert.Equal((BarcodeType.Code128, Text), (result.Result.Type, result.Text));
    }

    [Fact]
    public void ReadBarcodes_MirroredBlurredCompressedAndInverted()
    {
        var barcode = Barcode.CreateCode128("Mirrored barcode");
        using var mirrored = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 3 });
        mirrored.Flip(FlipMode.Horizontal);
        Assert.Equal("Mirrored barcode", Assert.Single(mirrored.ReadBarcodes()).Text);

        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 4 });
        image.GaussianBlur(1);
        using var jpeg = new MemoryStream();
        image.Save(jpeg, new JpegEncoder { Quality = 60 });
        using var decoded = Image.Load(jpeg.ToArray());
        Assert.Equal("Mirrored barcode", Assert.Single(decoded.ReadBarcodes()).Text);

        using var inverted = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 3, DarkPaint = Paint(Colors.White), LightPaint = Paint(Colors.Black) });
        Assert.Equal("Mirrored barcode", Assert.Single(inverted.ReadBarcodes()).Text);
        Assert.Empty(inverted.ReadBarcodes(new BarcodeReadingOptions { TryInverted = false }));
    }

    [Fact]
    public void ReadBarcodes_SeveralBarcodesWithText()
    {
        using var image = new Image<Rgba32>(700, 420, Colors.White);
        var options = new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 60, Text = new BarcodeTextOptions() };
        image.Draw(canvas =>
        {
            canvas.DrawBarcode(Barcode.CreateEan13("590123412345"), new PointD(20, 20), options);
            canvas.DrawBarcode(Barcode.CreateCode128("SKU-123456"), new PointD(350, 20), options);
            canvas.DrawBarcode(Barcode.CreateCodabar("40156"), new PointD(20, 220), options);
            canvas.DrawBarcode(Barcode.CreateGs1DataBarLimited("1501234567890"), new PointD(380, 220), options);
        });

        var results = image.ReadBarcodes();

        Assert.Equal(["(01)15012345678907", "5901234123457", "A40156B", "SKU-123456"], results.Select(result => result.Text).Order(StringComparer.Ordinal).ToArray());
        var ean = results.Single(result => result.Result.Type is BarcodeType.Ean13);
        Assert.True(ean.Corners[0].X is > 15 and < 50 && ean.Corners[0].Y is > 15 and < 90, $"{ean.Corners[0]}");
        Assert.Equal("SKU-123456", Assert.Single(image.ReadBarcodes(new BarcodeReadingOptions { Types = [BarcodeType.Code128] })).Text);
        Assert.Single(image.ReadBarcodes(new BarcodeReadingOptions { MaximumResults = 1 }));
    }

    [Theory]
    [InlineData(BarcodeType.Code128)]
    [InlineData(BarcodeType.Ean13)]
    [InlineData(BarcodeType.Codabar)]
    [InlineData(BarcodeType.Code39)]
    public void ReadBarcodes_CroppedAtTheFirstAndLastBars(BarcodeType type)
    {
        // An image cropped at the bars has no quiet zone: the reader takes the outside of the image as light
        var barcode = CreateSample(type);
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 3, ModuleHeight = 60, QuietZoneModules = 0 });

        Assert.Equal((type, barcode.Text), (Assert.Single(image.ReadBarcodes()).Result.Type, Assert.Single(image.ReadBarcodes()).Text));
    }

    [Theory]
    [InlineData(BarcodeType.Code128)]
    [InlineData(BarcodeType.Ean13)]
    public void ReadBarcodes_SmallAndBlurred(BarcodeType type)
    {
        // Narrow bars of 2 pixels, blurred and shaded: the edges of the bars are found between the pixels
        var barcode = type is BarcodeType.Ean13 ? Barcode.CreateEan13("590123412345") : Barcode.CreateCode128("SKU-123456");
        using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 50 });
        image.GaussianBlur(1);
        ApplyShadow(image, darkest: 0.5);

        Assert.Equal((type, barcode.Text), (Assert.Single(image.ReadBarcodes()).Result.Type, Assert.Single(image.ReadBarcodes()).Text));
    }

    [Theory]
    [InlineData(BarcodeType.Gs1DataBarExpanded, false)]
    [InlineData(BarcodeType.Gs1DataBarExpanded, true)]
    [InlineData(BarcodeType.Gs1DataBarExpandedStacked, false)]
    [InlineData(BarcodeType.Gs1DataBarExpandedStacked, true)]
    [InlineData(BarcodeType.Gs1DataBarStacked, false)]
    [InlineData(BarcodeType.Gs1DataBarStackedOmnidirectional, true)]
    public void ReadBarcodes_SameDataBarLabelTwice(BarcodeType type, bool aboveEachOther)
    {
        var barcode = CreateSample(type);
        var options = new BarcodeRenderOptions { ModuleWidth = 2, ModuleHeight = 40 };
        using var label = barcode.ToImage(options);
        using var image = new Image<Rgba32>(aboveEachOther ? label.Width + 40 : (2 * label.Width) + 80, aboveEachOther ? (2 * label.Height) + 80 : label.Height + 40, Colors.White);
        image.Draw(canvas =>
        {
            canvas.DrawBarcode(barcode, new PointD(20, 20), options);
            canvas.DrawBarcode(barcode, aboveEachOther ? new PointD(20, label.Height + 60) : new PointD(label.Width + 60, 20), options);
        });

        var results = image.ReadBarcodes().OrderBy(result => aboveEachOther ? result.Corners[0].Y : result.Corners[0].X).ToList();

        Assert.Equal([barcode.Text, barcode.Text], results.Select(result => result.Text).ToArray());
        Assert.True(aboveEachOther
            ? results[0].Corners.Max(corner => corner.Y) < results[1].Corners.Min(corner => corner.Y)
            : results[0].Corners.Max(corner => corner.X) < results[1].Corners.Min(corner => corner.X));
    }

    [Fact]
    public void ReadBarcodes_NoBarcode()
    {
        using var blank = new Image<Rgba32>(200, 100, Colors.White);
        Assert.Empty(blank.ReadBarcodes());

        using var qrCode = QRCode.Create("Not a linear barcode").ToImage();
        Assert.Empty(qrCode.ReadBarcodes());

        Assert.Throws<ArgumentNullException>("image", () => BarcodeImageReader.ReadBarcodes(null!));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new BarcodeReadingOptions { MaximumResults = 0 });
    }

    private static QRCode CreateQRCode(string text, QRCodeType type) => type switch
    {
        QRCodeType.MicroQR => QRCode.CreateMicroQR(text),
        QRCodeType.RMQR => QRCode.CreateRMQR(text),
        _ => QRCode.Create(text),
    };

    private static Rgba32[] GetPixels(Image<Rgba32> image)
    {
        var pixels = new Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return pixels;
    }

    private static void AssertSamePixels(byte[] expectedPng, Image<Rgba32> actual)
    {
        using var expected = Image.Load<Rgba32>(expectedPng);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);

        var expectedPixels = GetPixels(expected);
        var actualPixels = GetPixels(actual);
        for (var i = 0; i < expectedPixels.Length; i++)
        {
            if (expectedPixels[i] != actualPixels[i])
            {
                Assert.Fail($"Pixel ({i % actual.Width}, {i / actual.Width}) is {actualPixels[i]}; the PNG renderer gives {expectedPixels[i]}.");
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void GrayScaleScanLineSource_WindowExtremes_MatchTheExtremesOfEachWindow()
    {
        var random = new Random(42);
        for (var count = 0; count <= 120; count++)
        {
            for (var iteration = 0; iteration < 20; iteration++)
            {
                // Few distinct values: many ties
                var samples = new float[count];
                for (var i = 0; i < count; i++)
                {
                    samples[i] = random.Next(iteration % 2 is 0 ? 4 : 256);
                }

                var minimums = new float[count];
                var maximums = new float[count];
                Internal.GrayScaleScanLineSource.GetWindowExtremes(samples, minimums, maximums, new float[count * 4]);
                for (var i = 0; i < count; i++)
                {
                    var first = Math.Max(0, i - Internal.GrayScaleScanLineSource.HalfWindow);
                    var last = Math.Min(count - 1, i + Internal.GrayScaleScanLineSource.HalfWindow);
                    var window = samples[first..(last + 1)];
                    Assert.Equal((window.Min(), window.Max()), (minimums[i], maximums[i]));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void BinaryImage_ColumnRuns_MatchThePixelsOfEachColumn()
    {
        var random = new Random(42);
        foreach (var (width, height) in new[] { (1, 1), (3, 1), (1, 7), (17, 23), (40, 64), (5, 200) })
        {
            // Columns of each kind: light, dark, random, and runs of a few pixels
            using var binary = CreateBinaryImage(width, height, (x, y) => (x % 4) switch
            {
                0 => false,
                1 => true,
                2 => random.Next(2) is 0,
                _ => (y / (x + 1)) % 2 is 0,
            });
            var buffer = new int[binary.RunBufferLength];
            for (var x = -1; x <= width; x++)
            {
                Assert.Equal(GetRuns(height, y => binary.IsDark(x, y)), binary.GetColumnRuns(x, buffer).ToArray());
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void DarkComponents_MatchAFloodFillOfThePixels()
    {
        var random = new Random(42);
        // Sparse to dense random pixels, whose regions touch by their sides and by their corners, then the patterns with the
        // most runs: a checkerboard of pixels (one region by their corners) and stripes of a pixel (a region per stripe)
        foreach (var (width, height, density) in new[] { (1, 1, 2), (5, 1, 2), (1, 5, 2), (20, 20, 2), (37, 29, 3), (64, 48, 5), (50, 50, 10), (61, 40, -1), (60, 41, -2) })
        {
            var pixels = new bool[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                var (x, y) = (i % width, i / width);
                pixels[i] = density switch
                {
                    -1 => (x + y) % 2 is 0,
                    -2 => x % 2 is 0,
                    _ => random.Next(density) is not 0,
                };
            }

            using var binary = CreateBinaryImage(width, height, (x, y) => pixels[(y * width) + x]);
            using var components = Internal.DarkComponents.Create(binary, CancellationToken.None);

            // The regions of a flood fill, in the order of their first pixel
            var labels = new int[width * height];
            var expected = new List<List<(int X, int Y)>>();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (!pixels[(y * width) + x] || labels[(y * width) + x] is not 0)
                        continue;

                    var region = new List<(int X, int Y)>();
                    var stack = new Stack<(int X, int Y)>();
                    labels[(y * width) + x] = expected.Count + 1;
                    stack.Push((x, y));
                    while (stack.Count > 0)
                    {
                        var (px, py) = stack.Pop();
                        region.Add((px, py));
                        for (var ny = py - 1; ny <= py + 1; ny++)
                        {
                            for (var nx = px - 1; nx <= px + 1; nx++)
                            {
                                if (nx >= 0 && nx < width && ny >= 0 && ny < height && pixels[(ny * width) + nx] && labels[(ny * width) + nx] is 0)
                                {
                                    labels[(ny * width) + nx] = expected.Count + 1;
                                    stack.Push((nx, ny));
                                }
                            }
                        }
                    }

                    expected.Add(region);
                }
            }

            Assert.Equal(expected.Count, components.Count);
            var minimums = new int[height];
            var maximums = new int[height];
            for (var i = 0; i < expected.Count; i++)
            {
                var region = expected[i];
                var expectedRows = region.Select(pixel => pixel.Y).Distinct().Order().ToList();
                Assert.Equal(region.Count, components.GetPixelCount(i));
                Assert.Equal(expectedRows.Count, components.GetRowCount(i));
                Assert.Equal((expectedRows[0], expectedRows[^1]), components.GetRowExtents(i, minimums, maximums));
                foreach (var y in expectedRows)
                {
                    Assert.Equal(region.Where(pixel => pixel.Y == y).Min(pixel => pixel.X), minimums[y]);
                    Assert.Equal(region.Where(pixel => pixel.Y == y).Max(pixel => pixel.X), maximums[y]);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void BinaryImage_RowRuns_MatchThePixelsOfEachRow()
    {
        var random = new Random(42);
        foreach (var (width, height) in new[] { (1, 1), (1, 3), (7, 1), (16, 5), (17, 9), (23, 17), (33, 8), (48, 9), (64, 9), (65, 13), (200, 12) })
        {
            // Rows of each kind: light, dark, random, and runs of a few pixels to more than a vector of pixels
            using var binary = CreateBinaryImage(width, height, (x, y) => (y % 4) switch
            {
                0 => false,
                1 => true,
                2 => random.Next(2) is 0,
                _ => (x / (y + 1)) % 2 is 1,
            });
            var buffer = new int[binary.RunBufferLength];
            for (var y = -1; y <= height; y++)
            {
                Assert.Equal(GetRuns(width, x => binary.IsDark(x, y)), binary.GetRowRuns(y, buffer).ToArray());
            }

            // The columns of the images that are not too wide are in 16 bits. The buffer has no more columns than needed.
            var changes = new int[width + 1];
            var narrowChanges = new ushort[width + 1];
            for (var y = 0; y < height; y++)
            {
                var expected = Enumerable.Range(0, width).Where(x => binary.IsDark(x, y) != binary.IsDark(x - 1, y)).ToArray();
                Assert.Equal(expected, changes[..binary.GetRowChanges(y, changes.AsSpan())]);
                Assert.Equal(expected, Array.ConvertAll(narrowChanges[..binary.GetRowChanges(y, narrowChanges.AsSpan())], x => (int)x));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void BinaryImage_ColumnBits_MatchThePixelsOfEachColumn()
    {
        const int GuaranteedPixels = Internal.BinaryImage.MaximumColumnRuns + 1;
        var random = new Random(42);
        foreach (var (width, height) in new[] { (1, 1), (3, 7), (16, 8), (17, 9), (33, 64), (40, 65), (5, 300) })
        {
            using var binary = CreateBinaryImage(width, height, (x, y) => x % 3 is 0 ? random.Next(2) is 0 : x % 3 is 1);

            // From the top to the bottom, as the locators do, then in any order
            foreach (var y in Enumerable.Range(0, height).Concat(Enumerable.Range(0, 100).Select(_ => random.Next(height))))
            {
                var x = random.Next(width);
                var up = binary.GetColumnBitsUp(x, y);
                var down = binary.GetColumnBitsDown(x, y);
                for (var i = 0; i < GuaranteedPixels; i++)
                {
                    Assert.Equal(binary.IsDark(x, y - i), (up >> (63 - i) & 1) is not 0);
                    Assert.Equal(binary.IsDark(x, y + i), (down >> i & 1) is not 0);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void PatternFinder_CountsTheRunsOfAColumn()
    {
        // The runs read from the bits of a column are the ones read pixel by pixel, up to the edges of the image and to the limit
        var random = new Random(42);
        var found = 0;
        for (var iteration = 0; iteration < 20_000; iteration++)
        {
            var maximumRun = random.Next(1, 30);
            var pixels = new byte[random.Next(1, 100)];
            for (var (i, dark) = (0, true); i < pixels.Length; dark = !dark)
            {
                for (var run = random.Next(1, maximumRun + 1); run > 0 && i < pixels.Length; run--)
                {
                    pixels[i++] = dark ? (byte)1 : (byte)0;
                }
            }

            var limit = random.Next(1, Internal.BinaryImage.MaximumColumnRuns + 1);
            var expected = Internal.PatternFinder.TryCountRuns(pixels, 0, 1, Math.Min(pixels.Length, limit), pixels.Length, out var center, out var light, out var lastDark);

            using var down = CreateBinaryImage(1, pixels.Length, (_, y) => pixels[y] is not 0);
            Assert.Equal(expected, Internal.PatternFinder.TryCountRunsDown(down.GetColumnBitsDown(0, 0), limit, out var centerDown, out var lightDown, out var darkDown));
            using var up = CreateBinaryImage(1, pixels.Length, (_, y) => pixels[^(y + 1)] is not 0);
            Assert.Equal(expected, Internal.PatternFinder.TryCountRunsUp(up.GetColumnBitsUp(0, pixels.Length - 1), limit, out var centerUp, out var lightUp, out var darkUp));
            if (expected)
            {
                found++;
                Assert.Equal((center, light, lastDark), (centerDown, lightDown, darkDown));
                Assert.Equal((center, light, lastDark), (centerUp, lightUp, darkUp));
            }
        }

        Assert.InRange(found, 1000, 19_000);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void PatternFinder_FindsTheGroupsOfRunsOfAPattern()
    {
        // Runs close to the widths of a pattern, of modules of all sizes, among others
        var random = new Random(42);
        int[] ratios = [1, 1, 3, 1, 1];
        var total = 0;
        var narrowTotal = 0;
        for (var iteration = 0; iteration < 20_000; iteration++)
        {
            var moduleSize = iteration % 100 is 0 ? random.Next(1, 4000) : random.Next(1, 12);
            var runs = new int[random.Next(0, 60)];
            for (var i = 0; i < runs.Length; i++)
            {
                runs[i] = Math.Max(i is 0 ? 0 : 1, (int)Math.Round((i % 6 is 3 ? 3 : 1) * moduleSize * (0.3 + (1.4 * random.NextDouble())), MidpointRounding.ToEven));
            }

            var edges = new int[runs.Length + 1];
            for (var i = 0; i < runs.Length; i++)
            {
                edges[i + 1] = edges[i] + runs[i];
            }

            var matches = new int[runs.Length + 1];
            var count = Internal.PatternFinder.FindRatios<int>(edges, matches);
            var expected = Enumerable.Range(0, runs.Length).Where(last => last >= 5 && last % 2 is 1 && IsPattern(runs.AsSpan(last - 4, 5))).ToArray();
            Assert.Equal(expected, matches[..count]);
            total += count;

            // The rows of the images that are not too wide have their columns in 16 bits
            if (edges[^1] <= Internal.PatternFinder.MaximumUInt16Width)
            {
                Array.Clear(matches);
                Assert.Equal(count, Internal.PatternFinder.FindRatios<ushort>(Array.ConvertAll(edges, edge => (ushort)edge), matches));
                Assert.Equal(expected, matches[..count]);
                narrowTotal += count;
            }
        }

        Assert.InRange(total, 1000, 1_000_000);
        Assert.InRange(narrowTotal, 1000, total - 1);

        // The width of each run differs from the one of its modules by 0.6 module at most, or 1.5 modules for the center
        bool IsPattern(ReadOnlySpan<int> counts)
        {
            var width = counts[0] + counts[1] + counts[2] + counts[3] + counts[4];
            for (var i = 0; i < counts.Length; i++)
            {
                if (Math.Abs(counts[i] - (ratios[i] * width / 7m)) > (i is 2 ? 1.5m : 0.6m) * width / 7m)
                    return false;
            }

            return width >= 7;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void PatternFinder_WidestImageOf16BitColumns_FindsThePatternsOfTheEdges()
    {
        // The same rows, in an image whose columns fit in 16 bits and in one a pixel wider
        foreach (var width in new[] { Internal.PatternFinder.MaximumUInt16Width, Internal.PatternFinder.MaximumUInt16Width + 1 })
        {
            // A pattern on the left, one as large as the image on the bottom, and one on the right
            using var binary = CreateBinaryImage(width, 40 + width, (x, y) => y < 35
                ? IsPatternPixel(x / 5, y / 5) || IsPatternPixel((width - 1 - x) / 5, y / 5)
                : y >= 40 && IsPatternPixel(x * 7 / width, (y - 40) * 7 / width));
            var centers = Internal.PatternFinder.Find(binary, TestContext.Current.CancellationToken).OrderBy(center => center.X).ToArray();
            Assert.HasCount(3, centers);
            Assert.Equal((17.5, 17.5, 5), (centers[0].X, centers[0].Y, centers[0].ModuleSize));
            Assert.InRange(centers[1].ModuleSize, (width / 7.0) - 1, (width / 7.0) + 1);
            Assert.Equal((width - 17.5, 17.5, 5), (centers[2].X, centers[2].Y, centers[2].ModuleSize));
        }

        static bool IsPatternPixel(int column, int row) => column is >= 0 and < 7 && row is >= 0 and < 7 && Math.Max(Math.Abs(column - 3), Math.Abs(row - 3)) is not 2;
    }

    [Fact]
    public void PatternFinder_RepeatedRows_CountLikeTheOthers()
    {
        // The rows of the second image alternate, because of the pixels of a column far from the pattern
        const int ModuleSize = 6;
        foreach (var offset in new[] { 0, 3, 14 })
        {
            foreach (var isRepeated in new[] { true, false })
            {
                using var image = CreateBinaryImage(100, 80, (x, y) => IsDark(x, y) || (!isRepeated && x is 98 && y % 2 is 0));
                var center = Assert.Single(Internal.PatternFinder.Find(image, TestContext.Current.CancellationToken));
                Assert.Equal((offset + 21.0, offset + 21.0, 6.0, 3 * ModuleSize), (center.X, center.Y, center.ModuleSize, center.Count));
            }

            bool IsDark(int x, int y)
            {
                var (column, row) = ((int)Math.Floor((x - offset) / (double)ModuleSize), (int)Math.Floor((y - offset) / (double)ModuleSize));
                return column is >= 0 and < 7 && row is >= 0 and < 7 && Math.Max(Math.Abs(column - 3), Math.Abs(row - 3)) is not 2;
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void BinaryImage_LocalBlocks_AreTheMeansOfTheBlocksAround()
    {
        var random = new Random(42);
        int[] sizes = [1, 5, 7, 8, 9, 15, 16, 17, 24, 31, 32, 33, 39, 40, 41, 47, 63, 64, 65, 71, 100, 131];
        foreach (var width in sizes)
        {
            foreach (var height in new[] { 1, 7, 8, 9, 23, 40, 41, 66 })
            {
                // Even areas, light and dark, next to areas of contrast, some of them close to the minimum contrast
                var levels = Enumerable.Range(0, ((width / 12) + 1) * ((height / 12) + 1)).Select(_ => (Level: random.Next(256), Noise: random.Next(4) switch { 0 => 0, 1 => 12, 2 => 25, _ => 256 })).ToArray();
                using var image = CreateGrayImage(width, height, (x, y) =>
                {
                    var (level, noise) = levels[((y / 12) * ((width / 12) + 1)) + (x / 12)];
                    return (byte)Math.Clamp(level + random.Next(-noise / 2, (noise / 2) + 1), 0, 255);
                });
                using var luminance = Internal.Luminance.Create(image);
                using var binary = Internal.BinaryImage.CreateLocalBlocks(luminance, TestContext.Current.CancellationToken);
                Assert.Equal(GetLocalBlocks(luminance.Pixels.ToArray(), width, height), binary.Pixels.ToArray());
            }
        }

        // The definition of the method, a pixel at a time
        static byte[] GetLocalBlocks(byte[] pixels, int width, int height)
        {
            const int BlockSize = 8;
            var (blocksX, blocksY) = ((width + BlockSize - 1) / BlockSize, (height + BlockSize - 1) / BlockSize);
            var blackPoints = new Dictionary<(int X, int Y), int>();
            for (var by = 0; by < blocksY; by++)
            {
                for (var bx = 0; bx < blocksX; bx++)
                {
                    var (x0, y0) = (Math.Max(0, Math.Min(bx * BlockSize, width - BlockSize)), Math.Max(0, Math.Min(by * BlockSize, height - BlockSize)));
                    var block = new List<int>();
                    for (var y = y0; y < Math.Min(height, y0 + BlockSize); y++)
                    {
                        for (var x = x0; x < Math.Min(width, x0 + BlockSize); x++)
                        {
                            block.Add(pixels[(y * width) + x]);
                        }
                    }

                    blackPoints[(bx, by)] = block.Sum() / block.Count;
                    if (block.Max() - block.Min() <= 24)
                    {
                        var neighbors = bx > 0 && by > 0 ? (blackPoints[(bx, by - 1)] + (2 * blackPoints[(bx - 1, by)]) + blackPoints[(bx - 1, by - 1)]) / 4 : 0;
                        blackPoints[(bx, by)] = block.Min() < neighbors ? neighbors : block.Min() / 2;
                    }
                }
            }

            var dark = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var (left, top) = (Math.Clamp(x / BlockSize, 2, Math.Max(2, blocksX - 3)), Math.Clamp(y / BlockSize, 2, Math.Max(2, blocksY - 3)));
                    var around = new List<int>();
                    for (var by = top - 2; by <= Math.Min(top + 2, blocksY - 1); by++)
                    {
                        for (var bx = left - 2; bx <= Math.Min(left + 2, blocksX - 1); bx++)
                        {
                            around.Add(blackPoints[(bx, by)]);
                        }
                    }

                    dark[(y * width) + x] = pixels[(y * width) + x] <= around.Sum() / around.Count ? (byte)1 : (byte)0;
                }
            }

            return dark;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Luminance_Reduce_IsTheMeanOfThePixelsCovered()
    {
        var random = new Random(42);
        foreach (var (width, height) in new[] { (44, 2), (2, 44), (44, 44), (64, 30), (66, 45), (67, 44), (77, 51), (130, 98) })
        {
            using var image = CreateGrayImage(width, height, (_, _) => (byte)random.Next(256));
            using var luminance = Internal.Luminance.Create(image);
            using var reduced = luminance.Reduce(0.5, TestContext.Current.CancellationToken);
            Assert.NotNull(reduced);
            image.Resize(new ResizeOptions((width + 1) / 2, (height + 1) / 2) { Filter = ResamplingFilter.Box }, TestContext.Current.CancellationToken);
            var expected = new byte[image.Width * image.Height];
            image.Frames[0].CopyPixelBytesTo(expected);
            Assert.Equal((image.Width, image.Height), (reduced.Width, reduced.Height));
            Assert.Equal(expected, reduced.Pixels.ToArray());
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Luminance_BlackAndAnotherLevel_HasTheSameSauvolaAndOtsuImages()
    {
        var random = new Random(42);
        foreach (var other in new byte[] { 1, 2, 100, 254, 255 })
        {
            using var image = CreateGrayImage(90, 70, (x, y) => (x / 20) % 3 is 0 || random.Next(3) is 0 ? (byte)0 : other);
            using var luminance = Internal.Luminance.Create(image);
            Assert.True(luminance.IsBlackAndAnotherLevel(TestContext.Current.CancellationToken));
            using var otsu = Internal.BinaryImage.CreateOtsu(luminance, TestContext.Current.CancellationToken);
            using var sauvola = Internal.BinaryImage.Create(luminance, new ThresholdOptions { Method = ThresholdMethod.Sauvola, WindowSize = 15 }, TestContext.Current.CancellationToken);
            Assert.True(otsu.HasSamePixels(sauvola));
            using var inverted = otsu.Invert();
            Assert.False(otsu.HasSamePixels(inverted));
        }

        Assert.False(IsBlackAndAnotherLevel((_, _) => 0));
        Assert.False(IsBlackAndAnotherLevel((_, _) => 255));
        Assert.False(IsBlackAndAnotherLevel((x, _) => x < 5 ? (byte)1 : (byte)255));
        Assert.False(IsBlackAndAnotherLevel((x, y) => (x, y) is (3, 4) ? (byte)254 : x < 5 ? (byte)0 : (byte)255));

        static bool IsBlackAndAnotherLevel(Func<int, int, byte> getLevel)
        {
            using var image = CreateGrayImage(10, 10, getLevel);
            using var luminance = Internal.Luminance.Create(image);
            return luminance.IsBlackAndAnotherLevel(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void BinarizationPasses_SearchTheDifferentImagesOnly()
    {
        // The three thresholds give the same image: it is searched once, and inverted once
        using var blackAndWhite = CreateGrayImage(80, 80, (x, y) => ((x / 4) + (y / 4)) % 2 is 0 ? (byte)0 : (byte)255);
        Assert.Equal(2, CountSearches(blackAndWhite, Internal.LocateOutcome.None));

        // A symbol was read in the image: the other thresholds can give the other ones
        Assert.Equal(3, CountSearches(blackAndWhite, Internal.LocateOutcome.Partial));
        Assert.Equal(1, CountSearches(blackAndWhite, Internal.LocateOutcome.Complete));

        // The threshold of the whole image does not follow the gradient
        using var gradient = CreateGrayImage(160, 80, (x, y) => (byte)(x + (((x / 4) + (y / 4)) % 2 is 0 ? 0 : 60)));
        Assert.Equal(6, CountSearches(gradient, Internal.LocateOutcome.None));

        static int CountSearches(Image image, Internal.LocateOutcome outcome)
        {
            var count = 0;
            using var luminance = Internal.Luminance.Create(image);
            Internal.BinarizationPasses.Run(luminance, Internal.BinarizationPasses.AllMethods, tryInverted: true, _ =>
            {
                count++;
                return outcome;
            }, TestContext.Current.CancellationToken);
            return count;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Homography_PixelIndexes_AreTheOnesOfTheTransformedPoints()
    {
        const int Width = 640;
        const int Height = 480;
        var random = new Random(42);
        var insideCount = 0;
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            var size = random.Next(1, 60);
            PointD GetPoint(int left, int top) => new(left + (random.NextDouble() * Width * 0.55), top + (random.NextDouble() * Height * 0.55));
            if (Internal.Homography.Create([new(0, 0), new(size, 0), new(size, size), new(0, size)], [GetPoint(-20, -20), GetPoint(Width / 2, -20), GetPoint(Width / 2, Height / 2), GetPoint(-20, Height / 2)]) is not { } transform)
                continue;

            if (!transform.IsInside(size, size, Width, Height))
                continue;

            insideCount++;
            var indexes = new int[size];
            for (var row = 0; row < size; row++)
            {
                transform.GetPixelIndexes(row + 0.5, Width, indexes);
                for (var column = 0; column < size; column++)
                {
                    var (x, y) = transform.Transform(column + 0.5, row + 0.5);
                    Assert.InRange(x, 0, Width - 1);
                    Assert.InRange(y, 0, Height - 1);
                    Assert.Equal(((int)y * Width) + (int)x, indexes[column]);
                }
            }
        }

        Assert.InRange(insideCount, 500, 1999);

        // x = (300 - 2.5u) / (1 - 0.01u): the last columns are behind the camera, and their corners are in the image all the same
        var horizon = Internal.Homography.Create([new(0, 0), new(50, 0), new(0, 10), new(50, 10)], [new(300, 200), new(350, 200), new(300, 201), new(350, 202)]);
        Assert.NotNull(horizon);
        Assert.InRange(horizon.Value.Transform(200, 10).X, 199, 201);
        Assert.InRange(horizon.Value.Transform(200, 10).Y, 198, 200);
        Assert.True(horizon.Value.IsInside(50, 10, Width, Height));
        Assert.False(horizon.Value.IsInside(200, 10, Width, Height));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Luminance_Smooth_IsTheMeanOfThePixelsAround()
    {
        var random = new Random(42);
        foreach (var (width, height) in new[] { (1, 1), (1, 9), (9, 1), (2, 2), (15, 4), (16, 5), (17, 6), (50, 40), (301, 200) })
        {
            using var image = new Image<Gray8>(width, height);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    image.Frames[0][x, y] = new Gray8((byte)(y % 3 is 0 ? random.Next(250, 256) : random.Next(256)));
                }
            }

            using var luminance = Internal.Luminance.Create(image);
            using var smoothed = luminance.Smooth(TestContext.Current.CancellationToken);
            image.BoxBlur(radius: 1);
            var expected = new byte[width * height];
            image.Frames[0].CopyPixelBytesTo(expected);
            Assert.Equal(expected, smoothed.Pixels.ToArray());

            var actual = new byte[width * height];
            smoothed.Image.Frames[0].CopyPixelBytesTo(actual);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 30)]
    [InlineData(5, 45)]
    [InlineData(8, 17)]
    public void PatternCorners_Squareness_TellsThePatternsFromTheNoise(double moduleSize, double angle)
    {
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        var center = new PointD(50.3, 49.8);
        using var pattern = CreateBinaryImage(100, 100, (x, y) => GetRing(x, y) is < 1.5 or (>= 2.5 and < 3.5));
        Assert.InRange(Internal.PatternCorners.GetSquareness(pattern, center, moduleSize), 0.9, 1);

        // The same runs in the row and in the column of the center only
        using var cross = CreateBinaryImage(100, 100, (x, y) => (Math.Abs(x + 0.5 - center.X) < 1 || Math.Abs(y + 0.5 - center.Y) < 1) && GetRing(x, y) is < 1.5 or (>= 2.5 and < 3.5) && (x + y) % 3 is 0);
        Assert.InRange(Internal.PatternCorners.GetSquareness(cross, center, moduleSize), 0, 0.5);

        double GetRing(int x, int y)
        {
            var (dx, dy) = (x + 0.5 - center.X, y + 0.5 - center.Y);
            return Math.Max(Math.Abs((dx * cos) + (dy * sin)), Math.Abs((dy * cos) - (dx * sin))) / moduleSize;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ReadQRCodes_TheGrainOfAPhotographIsNotAFinderPattern()
    {
        // The local threshold turns the noise of the even areas around the symbol into hundreds of patterns of 7 pixels
        using var symbol = QRCode.Create("https://www.meziantou.net/", ErrorCorrectionLevel.M).ToImage(new QRCodeRenderOptions { ModuleSize = 5 });
        using var image = new Image<Gray8>(800, 600);
        var random = new Random(42);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var (column, row) = (x - 300, y - 200);
                var isDark = column >= 0 && row >= 0 && column < symbol.Width && row < symbol.Height && symbol.Frames[0][column, row].R < 128;
                image.Frames[0][x, y] = new Gray8((byte)((isDark ? 60 : 190) + random.Next(-22, 23)));
            }
        }

        using var luminance = Internal.Luminance.Create(image);
        using var binary = Internal.BinaryImage.CreateLocalBlocks(luminance, TestContext.Current.CancellationToken);
        var finders = Internal.PatternFinder.Find(binary, TestContext.Current.CancellationToken);
        Assert.InRange(finders.Count, 100, 10_000);
        Assert.InRange(Internal.QRCodeLocator.FindTriples(binary, finders, TestContext.Current.CancellationToken).Count, 1, 1000);
        Assert.Equal("https://www.meziantou.net/", Assert.Single(image.ReadQRCodes(cancellationToken: TestContext.Current.CancellationToken)).Text);
    }

    [Theory]
    [InlineData(1.8, 5, 8)] // a single row of the first binary image finds a pattern of the small symbol
    [InlineData(3.1, 1, 26)] // the reduced image does not show the small symbol, the enlarged one gives it
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ReadQRCodes_NoisySmallSymbolNextToALargeOne(double moduleSize, double angle, double noise)
    {
        const string LargeText = "https://example.com/1";
        const string SmallText = "https://example.com/a-longer-address-of-a-page/2";
        (QRCode QRCode, double X, double Y, double ModuleSize, double Angle)[] symbols =
        [
            (QRCode.Create(LargeText, ErrorCorrectionLevel.M), 110, 200, 5, 0),
            (QRCode.Create(SmallText, ErrorCorrectionLevel.M), 320, 200, moduleSize, angle * Math.PI / 180),
        ];

        // Whether a symbol is read depends on the noise: most of the images must give both
        var smallCount = 0;
        for (var seed = 2; seed < 14; seed++)
        {
            var random = new Random(seed);
            using var image = new Image<Gray8>(440, 400);
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var darkSamples = 0;
                    foreach (var (qrCode, centerX, centerY, size, radians) in symbols)
                    {
                        for (var sample = 0; sample < 9; sample++)
                        {
                            var dx = (x + (((sample % 3) + 0.5) / 3) - centerX) / size;
                            var dy = (y + (((sample / 3) + 0.5) / 3) - centerY) / size;
                            var column = (int)Math.Floor((dx * Math.Cos(radians)) + (dy * Math.Sin(radians)) + (qrCode.Width / 2.0));
                            var row = (int)Math.Floor((dy * Math.Cos(radians)) - (dx * Math.Sin(radians)) + (qrCode.Height / 2.0));
                            if (column >= 0 && row >= 0 && column < qrCode.Width && row < qrCode.Height && qrCode[row, column])
                            {
                                darkSamples++;
                            }
                        }
                    }

                    var level = 170 - (darkSamples * 110 / 9.0) + (noise * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));
                    image.Frames[0][x, y] = new Gray8((byte)Math.Clamp(level, 0, 255));
                }
            }

            var texts = image.ReadQRCodes(new QRCodeReadingOptions { Types = [QRCodeType.Standard], MaximumResults = int.MaxValue }, TestContext.Current.CancellationToken).Select(result => result.Text).ToArray();
            Assert.Contains(LargeText, texts);
            smallCount += texts.Contains(SmallText, StringComparer.Ordinal) ? 1 : 0;
        }

        Assert.InRange(smallCount, 6, 12);
    }

    [Fact]
    public void FindTriples_FewRowsOfAnEnlargedImageFindTheSquares()
    {
        // The modules are 9 pixels wide in the enlarged image, and the noise leaves 5 rows that find two of the patterns
        using var qrImage = QRCode.Create("https://www.meziantou.net/", ErrorCorrectionLevel.M).ToImage(new QRCodeRenderOptions { ModuleSize = 3 });
        using var luminance = Internal.Luminance.Create(qrImage);
        using var enlarged = luminance.Enlarge(3, ResamplingFilter.Bicubic, TestContext.Current.CancellationToken);
        Assert.NotNull(enlarged);
        using var binary = Internal.BinaryImage.CreateLocalBlocks(enlarged, TestContext.Current.CancellationToken);
        var corners = Internal.PatternFinder.Find(binary, TestContext.Current.CancellationToken).OrderByDescending(finder => finder.Count).Take(3).ToArray();
        List<Internal.PatternCenter> finders = [corners[0], .. corners[1..].Select(finder => new Internal.PatternCenter(finder.X, finder.Y, finder.ModuleSize, 5))];
        Assert.All(finders, finder => Assert.InRange(finder.ModuleSize, 8.5, 9.5));
        Assert.Single(Internal.QRCodeLocator.FindTriples(binary, finders, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(20_000, 1)]
    [InlineData(1, 20_000)]
    [InlineData(3000, 40)]
    public void ScanLines_AreSampledInTheImageOnly(int width, int height)
    {
        // The lines at an angle have the length of the projection of the image, but cross a few pixels of a thin one
        using var image = new Image<Rgba32>(width, height, Colors.White);
        for (var i = 0; i < Math.Max(width, height); i += 2)
        {
            image.Frames[0][Math.Min(i, width - 1), Math.Min(i, height - 1)] = Colors.Black;
        }

        using var luminance = Internal.Luminance.Create(image);
        using var binary = Internal.BinaryImage.CreateOtsu(luminance, CancellationToken.None);
        foreach (var source in new Internal.ScanLineSource[] { new Internal.BinaryScanLineSource(binary), Internal.GrayScaleScanLineSource.Create(luminance) })
        {
            var results = new List<BarcodeImageResult>();
            Internal.LinearLocator.Locate(source, Internal.LinearLocator.Angles, _ => true, results, 10, TestContext.Current.CancellationToken);
            Assert.Empty(results);

            // Without the clipping, 200 million samples for the images of a pixel in height
            Assert.InRange(source.SampleCount, Math.Max(width, height), 100L * width * height);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ScanLines_ClippedToTheImage_HaveTheRunsOfThePixels()
    {
        // The runs of the clipped lines are those of the samples of the whole lines
        var random = new Random(42);
        foreach (var (width, height) in new[] { (60, 40), (200, 7), (9, 150), (33, 33) })
        {
            using var binary = CreateBinaryImage(width, height, (x, y) => random.Next(3) is 0);
            var source = new Internal.BinaryScanLineSource(binary);
            for (var iteration = 0; iteration < 200; iteration++)
            {
                var angle = iteration < 6 ? Internal.LinearLocator.Angles[iteration] * Math.PI / 180 : random.NextDouble() * Math.PI;
                var direction = new PointD(Math.Cos(angle), Math.Sin(angle));
                var normal = new PointD(-direction.Y, direction.X);
                var offset = (random.NextDouble() * 2 * (width + height)) - (width + height);
                var start = -(random.NextDouble() * 2 * (width + height));
                var length = 4 * (width + height);
                bool IsDark(int i)
                {
                    var along = start + 0.5 + i;
                    return binary.IsDark((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset));
                }

                var inside = Enumerable.Range(0, length).Count(i =>
                {
                    var along = start + 0.5 + i;
                    var (x, y) = ((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset));
                    return x >= 0 && y >= 0 && x < width && y < height;
                });

                // A line that only crosses a corner of the image is light
                var runs = source.GetRuns(direction, normal, offset, start, start + length);
                if (inside >= 8 || runs.Length > 1)
                {
                    Assert.Equal(GetRuns(length, IsDark), runs);
                }
            }
        }
    }

    [Fact]
    public void ReadQRCodes_ManyFinderPatterns_KeepsTheMostLikelyTriples()
    {
        // 900 finder patterns: every one of them can be in the same symbol as most of the others, and their right isosceles
        // triangles are millions
        using var image = CreateFinderPatternTiles(240, 240);
        using var luminance = Internal.Luminance.Create(image);
        using var binary = Internal.BinaryImage.CreateOtsu(luminance, CancellationToken.None);
        var finders = Internal.PatternFinder.Find(binary, TestContext.Current.CancellationToken);
        Assert.HasCount(900, finders);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var triples = Internal.QRCodeLocator.FindTriples(binary, finders, TestContext.Current.CancellationToken);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 64 * 1024 * 1024);
        Assert.InRange(triples.Count, 10_000, 131_072);

        // The best ones first, in the order of their patterns
        for (var i = 1; i < triples.Count; i++)
        {
            Assert.True(triples[i - 1].CompareTo(triples[i]) < 0);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void CenterGrid_FindsTheFirstCenterAroundAPoint()
    {
        var random = new Random(42);
        var centers = new List<(double X, double Y, double Radius)>();
        var grid = new Internal.CenterGrid();
        var tests = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var (x, y) = (random.NextDouble() * 3000, random.NextDouble() * 3000);
            bool Matches(int index) => Math.Abs(centers[index].X - x) <= centers[index].Radius && Math.Abs(centers[index].Y - y) <= centers[index].Radius;
            var actual = grid.FindFirst(x, y, index =>
            {
                tests++;
                return Matches(index);
            });

            // All the centers are compared for some of the points only
            if (i < 1000 || i % 50 is 0)
            {
                Assert.Equal(Enumerable.Range(0, centers.Count).FirstOrDefault(Matches, -1), actual);
            }

            if (actual < 0)
            {
                var radius = random.Next(100) is 0 ? 100 * random.NextDouble() : 6 * random.NextDouble();
                grid.Add(centers.Count, x, y, radius);
                centers.Add((x, y, radius));
            }
            else
            {
                var previous = centers[actual];
                var current = ((previous.X + x) / 2, (previous.Y + y) / 2, Math.Max(0.1, previous.Radius * (0.5 + random.NextDouble())));
                grid.Move(actual, previous, current);
                centers[actual] = current;
            }
        }

        // A few centers are tested for each point, not all of those found before it
        Assert.InRange(centers.Count, 2000, 20_000);
        Assert.InRange(tests, 1000, 5 * 20_000);
    }

    [Fact]
    public void ReadBarcodes2D_Pdf417StopPatternIsLookedForInTheWidestSymbol()
    {
        // The start pattern of a PDF417 symbol, over and over: the stop pattern of each one is looked for as far as the
        // widest symbol, 706 modules (42 start patterns of 4 dark runs), not up to the end of the row
        using var binary = CreateBinaryImage(8, 8, (_, _) => false);
        int[] start = [8, 1, 1, 1, 1, 1, 1, 3];
        const int Count = 3000;
        int[] runs = [4, .. Enumerable.Repeat(start, Count).SelectMany(pattern => pattern)];
        var positions = new double[runs.Length + 1];
        for (var i = 0; i < runs.Length; i++)
        {
            positions[i + 1] = positions[i] + runs[i];
        }

        List<(int Line, double Start, double End, int Columns, bool[] Modules)> rows = [];
        Assert.InRange(Internal.Barcode2DLocator.FindPdf417Rows(binary, runs, positions, line: 0, vertical: false, rows), 100 * Count, 200 * Count);
        Assert.Empty(rows);

        // The widest symbol, with 30 data columns, is read
        using var widest = Barcode2D.CreatePdf417(new string('A', 1000), new Pdf417Options { Columns = 30 }).ToImage(new Barcode2DRenderOptions { ModuleSize = 2 });
        Assert.Equal(new string('A', 1000), Assert.Single(widest.ReadBarcodes2D(cancellationToken: TestContext.Current.CancellationToken)).Text);
    }

    // An image tiled with finder patterns of QR codes, with modules of a pixel
    private static Image<Rgba32> CreateFinderPatternTiles(int width, int height)
    {
        var image = new Image<Rgba32>(width, height, Colors.White);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (column, row) = (x % 8, y % 8);
                if (column < 7 && row < 7 && Math.Max(Math.Abs(column - 3), Math.Abs(row - 3)) is not 2)
                {
                    image.Frames[0][x, y] = Colors.Black;
                }
            }
        }

        return image;
    }

    private static Image<Gray8> CreateGrayImage(int width, int height, Func<int, int, byte> getLevel)
    {
        var image = new Image<Gray8>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                image.Frames[0][x, y] = new Gray8(getLevel(x, y));
            }
        }

        return image;
    }

    // The runs of a line of pixels, from a light run (0 wide when the first pixel is dark)
    private static List<int> GetRuns(int length, Func<int, bool> isDark)
    {
        var runs = new List<int> { 0 };
        var dark = false;
        for (var i = 0; i < length; i++)
        {
            if (isDark(i) != dark)
            {
                runs.Add(0);
                dark = !dark;
            }

            runs[^1]++;
        }

        return runs;
    }

    private static Internal.BinaryImage CreateBinaryImage(int width, int height, Func<int, int, bool> isDark)
    {
        using var image = new Image<Rgba32>(width, height, Colors.White);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (isDark(x, y))
                {
                    image.Frames[0][x, y] = Colors.Black;
                }
            }
        }

        using var luminance = Internal.Luminance.Create(image);
        return Internal.BinaryImage.CreateOtsu(luminance, CancellationToken.None);
    }
}
