using System.Globalization;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Fonts;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.TestHarness;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfRendererTests
{
    // A ToUnicode CMap that maps the code 0001 to H
    private const string ToUnicodeH = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Test def 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfchar <0001> <0048> endbfchar endcmap CMapName currentdict /CMap defineresource pop end end";

    private static readonly PdfSize Size = new(100, 100);

    // The glyph procedure of Type3SquareFont: a square of the glyph space, painted with the fill color (d1)
    private static readonly string Type3SquareProcedure = HandWrittenPdf.Stream("1000 0 0 0 1000 1000 d1 0 0 1000 1000 re f");

    // A 4 x 4 threshold array of 16 levels: at the gray 0.5, the pixels whose x + y is even are white
    private static readonly byte[] BayerThresholds = [8, 136, 40, 168, 200, 72, 232, 104, 56, 184, 24, 152, 248, 120, 216, 88];

    private static readonly PdfRenderOptions HalftoneOptions = new() { UseSystemFonts = false, UseHalftones = true, PathAntialiasing = false };

    [Fact]
    public void SubstitutionFonts_MatchTheSourceFiles()
    {
        // SubstitutionFontData.g.cs is generated from these files: run 'dotnet run ./eng/update-all.cs' after updating them
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "SubstitutionFonts"), "*.woff2");
        Assert.HasCount(13, files);
        foreach (var file in files)
        {
            // LiberationSans-BoldItalic is the family LiberationSans in the style BoldItalic
            var name = Path.GetFileNameWithoutExtension(file);
            var separator = name.IndexOf('-', StringComparison.Ordinal);
            var data = Rendering.Fonts.SubstitutionFontData.Get(name[..separator], name[(separator + 1)..]);
            Assert.True(data.SequenceEqual(File.ReadAllBytes(file)), $"{name}: SubstitutionFontData.g.cs is out of date: run 'dotnet run ./eng/update-all.cs'");
        }
    }

    [Fact]
    public void Example_RenderPage()
    {
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(200, 100)).CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill();

        #region PdfRendering_RenderPage
        var page = document.Pages[0];

        // 144 dpi: two pixels per point
        using var image = PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = 144 });
        using var png = new MemoryStream();
        image.Save(png, new Imaging.Formats.PngEncoder());
        #endregion

        Assert.NotEqual(0, png.Length);
        Assert.Equal(400, image.Width);
        Assert.Equal(200, image.Height);
        AssertColor(image.Frames[0][50, 50], 255, 0, 0);
        AssertColor(image.Frames[0][300, 50], 255, 255, 255);
    }

    [Theory]
    [InlineData(0, 10, 90)]
    [InlineData(90, 90, 90)]
    [InlineData(180, 90, 10)]
    [InlineData(270, 10, 10)]
    public void PageRotation(int rotation, int x, int y)
    {
        // A red square at the top left corner of the page; the rotation turns the page clockwise
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        page.Rotation = rotation;
        page.CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 80, 20, 20).Fill();

        using var image = Render(document);

        AssertColor(image.Frames[0][x, 100 - y - 1], 255, 0, 0);
        AssertColor(image.Frames[0][50, 50], 255, 255, 255);
    }

    [Fact]
    public void CropBox()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.CropBox = new PdfRectangle(50, 50, 150, 150);
        page.CreateContentBuilder().SetFillRgb(0, 0, 1).Rectangle(50, 50, 10, 10).Fill();

        using var image = Render(document);

        Assert.Equal(100, image.Width);
        AssertColor(Pixel(image, 5, 5), 0, 0, 255);
    }

    [Fact]
    public void PathsAndClipping()
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder()
            .SaveGraphicsState()
            .Rectangle(0, 0, 50, 100).Clip().EndPath()
            .SetFillRgb(0, 1, 0).Rectangle(0, 0, 100, 100).Fill()
            .RestoreGraphicsState()
            .SetStrokeRgb(0, 0, 1).SetLineWidth(10).MoveTo(60, 50).LineTo(100, 50).Stroke()

            // Even-odd: the hole of two nested squares is not filled
            .SetFillRgb(1, 0, 0).Rectangle(60, 70, 30, 30).Rectangle(70, 80, 10, 10).Fill(PdfFillRule.EvenOdd);

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 0, 255, 0);
        AssertColor(Pixel(image, 55, 30), 255, 255, 255);
        AssertColor(Pixel(image, 80, 50), 0, 0, 255);
        AssertColor(Pixel(image, 80, 56), 255, 255, 255);
        AssertColor(Pixel(image, 63, 73), 255, 0, 0);
        AssertColor(Pixel(image, 75, 85), 255, 255, 255);
    }

    [Theory]
    [InlineData("/DeviceGray cs 0.5 sc", 128, 128, 128)]
    [InlineData("/DeviceRGB cs 0 0.5 1 sc", 0, 128, 255)]
    [InlineData("/CS0 cs 1 sc", 0, 0, 255)]
    [InlineData("/CS1 cs 0.5 sc", 128, 0, 0)]
    [InlineData("/CS2 cs 100 0 0 sc", 255, 255, 255)]
    [InlineData("/CS3 cs 1 sc", 255, 255, 255)]
    [InlineData("/CS4 cs 1 0 0 sc", 255, 0, 0)]
    [InlineData("/CS4 cs 0.5 0.5 0.5 sc", 128, 128, 128)]
    [InlineData("/CS5 cs 0.5 sc", 128, 128, 128)]
    [InlineData("/CS6 cs 0.5 sc", 188, 188, 188)]
    [InlineData("/CS7 cs 1 0 0 sc", 128, 0, 0)]
    [InlineData("/CS7 cs 2 0 0 sc", 255, 0, 0)]
    [InlineData("/CS8 cs 0 sc", 255, 255, 255)]
    public void ColorSpaces(string setColor, int r, int g, int b)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        var tint = new PdfStream(new PdfDictionary { [PdfName.Create("FunctionType")] = PdfInteger.Get(4), [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1), [PdfName.Create("Range")] = PdfArray.FromNumbers(0, 1, 0, 1, 0, 1) });
        tint.SetData("{ 0 0 }"u8);
        var palette = new PdfArray(PdfName.Create("Indexed"), PdfName.Create("DeviceRGB"), PdfInteger.Get(1), PdfString.FromBytes([255, 0, 0, 0, 0, 255]));
        page.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(setColor + " 0 0 100 100 re f"));
        var resources = page.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? new PdfDictionary();
        page.Dictionary[PdfNames.Resources] = resources;
        resources[PdfNames.ColorSpace] = new PdfDictionary
        {
            [PdfName.Create("CS0")] = palette,
            [PdfName.Create("CS1")] = new PdfArray(PdfName.Create("Separation"), PdfName.Create("Red"), PdfName.Create("DeviceRGB"), document.Objects.Add(tint)),
            [PdfName.Create("CS2")] = new PdfArray(PdfName.Create("Lab"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089) }),
            [PdfName.Create("CS3")] = new PdfArray(PdfName.Create("Separation"), PdfName.Create("None"), PdfName.Create("DeviceGray"), document.Objects.Add(tint)),

            // sRGB as a CIE-based RGB color space: its primaries, the D65 white point, a gamma of 2.2
            [PdfName.Create("CS4")] = new PdfArray(PdfName.Create("CalRGB"), new PdfDictionary
            {
                [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089),
                [PdfName.Create("Gamma")] = PdfArray.FromNumbers(2.2, 2.2, 2.2),
                [PdfNames.Matrix] = PdfArray.FromNumbers(0.4124, 0.2126, 0.0193, 0.3576, 0.7152, 0.1192, 0.1805, 0.0722, 0.9505),
            }),

            // CIE-based grays: the gamma of sRGB gives the gray of sRGB; a gamma of 1 is linear light, 0.5 being 188 in sRGB
            [PdfName.Create("CS5")] = new PdfArray(PdfName.Create("CalGray"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089), [PdfName.Create("Gamma")] = PdfReal.Get(2.2) }),
            [PdfName.Create("CS6")] = new PdfArray(PdfName.Create("CalGray"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089) }),

            // The sRGB profile with components from 0 to 2: 1 is the middle of the range
            [PdfName.Create("CS7")] = new PdfArray(PdfName.Create("ICCBased"), document.Objects.Add(CreateIccStream(IccProfile.Srgb, 3, PdfArray.FromNumbers(0, 2, 0, 2, 0, 2)))),

            // An indexed color space whose base has a range: the bytes of the table are scaled to it
            [PdfName.Create("CS8")] = new PdfArray(PdfName.Create("Indexed"), new PdfArray(PdfName.Create("ICCBased"), document.Objects.Add(CreateIccStream(IccProfile.Srgb, 3, PdfArray.FromNumbers(0, 2, 0, 2, 0, 2)))), PdfInteger.Get(0), PdfString.FromBytes([255, 255, 255])),
        };

        using var image = Render(document);

        AssertColor(Pixel(image, 50, 50), r, g, b, tolerance: 3);
    }

    [Fact]
    public void CmykIsConvertedWithAProfile()
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().SetFillCmyk(1, 0, 0, 0).Rectangle(0, 0, 50, 100).Fill().SetFillCmyk(0, 0, 0, 1).Rectangle(50, 0, 50, 100).Fill();

        using var image = Render(document);

        // Cyan ink: little red, much green and blue; black ink: dark
        var cyan = Pixel(image, 25, 50);
        Assert.True(cyan.R < 80 && cyan.G > 120 && cyan.B > 180, cyan.ToString());
        Assert.True(Pixel(image, 75, 50).R < 60);
    }

    [Fact]
    public void Images()
    {
        var document = new PdfDocument();
        using var rgba = Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 255), new Rgba32(0, 255, 0, 255), new Rgba32(0, 0, 255, 255), new Rgba32(0, 0, 0, 0)], 2, 2);
        using var gray = Image.ImportPixelData<Gray16>([new Gray16(0), new Gray16(65535)], 2, 1);
        using var jpegSource = Image.ImportPixelData<Rgb24>(Enumerable.Repeat(new Rgb24(0, 0, 255), 64).ToArray(), 8, 8);
        using var jpeg = new MemoryStream();
        jpegSource.Save(jpeg, new Imaging.Formats.JpegEncoder());
        document.Pages.Add(Size).CreateContentBuilder()
            .DrawImage(PdfImage.FromImage(rgba), 0, 50, 50, 50)
            .DrawImage(PdfImage.FromImage(gray), 50, 50, 50, 50)
            .DrawImage(PdfImage.Load(jpeg.ToArray()), 0, 0, 50, 50);

        using var image = Render(document);

        AssertColor(Pixel(image, 12, 88), 255, 0, 0);
        AssertColor(Pixel(image, 38, 88), 0, 255, 0);
        AssertColor(Pixel(image, 12, 62), 0, 0, 255);

        // The soft mask makes the last pixel transparent
        AssertColor(Pixel(image, 38, 62), 255, 255, 255);
        AssertColor(Pixel(image, 62, 75), 0, 0, 0);
        AssertColor(Pixel(image, 88, 75), 255, 255, 255);
        AssertColor(Pixel(image, 25, 25), 0, 0, 255, tolerance: 8);
    }

    [Fact]
    public void CmykJpegImages()
    {
        // A CMYK JPEG file of WPT (html/canvas/element/manual/wide-gamut-canvas/resources) written by an Adobe application
        // (APP14 segment, inverted inks) with its CMYK profile: 100% cyan
        var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Generic-CMYK-FF000000.jpg"));
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().DrawImage(PdfImage.FromJpeg(jpeg), 0, 0, 100, 100);

        using var image = Render(document);

        // The color Poppler renders
        AssertColor(Pixel(image, 50, 50), 0, 163, 219, tolerance: 3);
    }

    [Fact]
    public void CmykJpegImagesWithoutProfileUseTheProfileOfTheColorSpace()
    {
        // The same file without its APP2 segments: the CMYK profile is the one of the ICCBased color space of the image
        var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Generic-CMYK-FF000000.jpg"));
        using var profile = new MemoryStream();
        using var withoutProfile = new MemoryStream();
        withoutProfile.Write(jpeg.AsSpan(0, 2));
        var position = 2;
        while (jpeg[position + 1] != 0xDA)
        {
            var length = 2 + ((jpeg[position + 2] << 8) | jpeg[position + 3]);
            var segment = jpeg.AsSpan(position, length);
            if (segment[1] == 0xE2 && segment[4..].StartsWith("ICC_PROFILE\0"u8))
            {
                profile.Write(segment[18..]);
            }
            else
            {
                withoutProfile.Write(segment);
            }

            position += length;
        }

        withoutProfile.Write(jpeg.AsSpan(position));
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("q 100 0 0 100 0 0 cm /Im0 Do Q"u8);
        var iccProfile = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(4) }, profile.ToArray());
        var image = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(2),
            [PdfNames.Height] = PdfInteger.Get(2),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.ColorSpace] = new PdfArray(PdfName.Create("ICCBased"), document.Objects.Add(iccProfile)),
            [PdfNames.Decode] = PdfArray.FromNumbers(1, 0, 1, 0, 1, 0, 1, 0),
        });
        image.SetEncodedData(withoutProfile.ToArray(), PdfNames.DCTDecode);
        var resources = page.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? new PdfDictionary();
        page.Dictionary[PdfNames.Resources] = resources;
        resources[PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im0")] = document.Objects.Add(image) };

        using var rendered = Render(document);

        AssertColor(Pixel(rendered, 50, 50), 0, 163, 219, tolerance: 3);
    }

    [Theory]
    [InlineData("[/Separation /Spot /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 0 0] /N 1 >>]", 1, 0, "255 255 255")]
    [InlineData("[/Separation /Spot /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 0 0] /N 1 >>]", 1, 255, "255 0 0")]
    [InlineData("[/Indexed /DeviceRGB 1 <00FF000000FF>]", 1, 0, "0 255 0")]
    [InlineData("[/CalGray << /WhitePoint [0.9505 1 1.089] >>]", 1, 128, "188 188 188")]
    [InlineData("[/Lab << /WhitePoint [0.9505 1 1.089] >>]", 3, 128, "120 119 119")]
    [InlineData("[/CalRGB << /WhitePoint [0.9505 1 1.089] /Matrix [0.4124 0.2126 0.0193 0.3576 0.7151 0.1192 0.1805 0.0722 0.9505] >>]", 3, 128, "188 188 188")]
    [InlineData("/DeviceGray", 1, 128, "128 128 128")]
    [InlineData("/DeviceRGB", 3, 128, "128 128 128")]
    [InlineData("[/Lab << /WhitePoint [0.9505 1 1.089] >>]", 1, 128, "128 128 128", false)] // Not a color space of one component
    public void CompressedImagesUseTheirColorSpace(string colorSpace, int components, int sample, string expected, bool comparesRaw = true)
    {
        using Image pixels = components == 1
            ? Image.ImportPixelData<Gray8>([.. Enumerable.Repeat(new Gray8((byte)sample), 64)], 8, 8)
            : Image.ImportPixelData<Rgb24>([.. Enumerable.Repeat(new Rgb24((byte)sample, (byte)sample, (byte)sample), 64)], 8, 8);
        var rgb = expected.Split(' ').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        if (comparesRaw)
        {
            Check(new string((char)sample, 64 * components), "");
        }

        Check(Encode(pixels, new Imaging.Formats.JpegEncoder { Quality = 100 }), " /Filter /DCTDecode");
        Check(Encode(pixels, new Imaging.Formats.Jpeg2000Encoder()), " /Filter /JPXDecode");

        void Check(string data, string entries)
        {
            var page = OpenHandWritten(
                "100 0 0 100 0 0 cm /Im1 Do",
                resources: "<< /XObject << /Im1 5 0 R >> >>",
                objects: HandWrittenPdf.Stream(data, " /Type /XObject /Subtype /Image /Width 8 /Height 8 /BitsPerComponent 8 /ColorSpace " + colorSpace + entries)).Pages[0];
            using var rendered = PdfRenderer.RenderPage(page, new PdfRenderOptions { UseSystemFonts = false });
            using var decoded = page.GetImages()[0].Decode();
            AssertColor(Pixel(rendered, 50, 50), rgb[0], rgb[1], rgb[2]);
            AssertColor(Pixel(decoded!, 4, 4), rgb[0], rgb[1], rgb[2]);
        }
    }

    private static string Encode(Image image, Imaging.Formats.ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return Encoding.Latin1.GetString(stream.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheColorsOfASeparationJpegImageAreKeptWhenThePageIsEdited(bool redact)
    {
        // The image is white (no ink of the spot color): a part of it is redacted
        using var pixels = Image.ImportPixelData<Gray8>(new Gray8[64], 8, 8);
        var document = OpenHandWritten(
            "100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encode(pixels, new Imaging.Formats.JpegEncoder()), " /Type /XObject /Subtype /Image /Width 8 /Height 8 /BitsPerComponent 8 /Filter /DCTDecode /ColorSpace [/Separation /Spot /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 0 0] /N 1 >>]"));

        if (redact)
        {
            document.Pages[0].Redact([new PdfRectangle(0, 0, 40, 40)]);
        }
        else
        {
            document.ConvertColors(PdfDeviceColorSpace.Rgb, new PdfColorConversionOptions { PreserveSpotColors = false });
        }

        using var image = Render(PdfDocument.Open(document.ToByteArray()));
        AssertColor(Pixel(image, 20, 20), redact ? 0 : 255, redact ? 0 : 255, redact ? 0 : 255);
        AssertColor(Pixel(image, 80, 80), 255, 255, 255);
    }

    [Theory]
    [InlineData("/DeviceRGB", 3, "[250 255 250 255 250 255]", true)]
    [InlineData("/DeviceRGB", 3, "[250 255 250 255 0 249]", false)]
    [InlineData("/DeviceGray", 1, "[250 255]", true)]
    [InlineData("/DeviceGray", 1, "[0 249]", false)]
    public void TheColorKeyMaskOfCompressedImagesIsApplied(string colorSpace, int components, string mask, bool isMasked)
    {
        // A white image over a red page
        using Image pixels = components == 1
            ? Image.ImportPixelData<Gray8>([.. Enumerable.Repeat(new Gray8(255), 64)], 8, 8)
            : Image.ImportPixelData<Rgb24>([.. Enumerable.Repeat(new Rgb24(255, 255, 255), 64)], 8, 8);
        Check(new string('\u00FF', 64 * components), "");
        Check(Encode(pixels, new Imaging.Formats.JpegEncoder()), " /Filter /DCTDecode");
        Check(Encode(pixels, new Imaging.Formats.Jpeg2000Encoder()), " /Filter /JPXDecode");

        void Check(string data, string entries)
        {
            using var image = RenderHandWritten(
                "1 0 0 rg 0 0 100 100 re f 100 0 0 100 0 0 cm /Im1 Do",
                resources: "<< /XObject << /Im1 5 0 R >> >>",
                objects: HandWrittenPdf.Stream(data, " /Type /XObject /Subtype /Image /Width 8 /Height 8 /BitsPerComponent 8 /ColorSpace " + colorSpace + " /Mask " + mask + entries));
            AssertColor(Pixel(image, 50, 50), 255, isMasked ? 0 : 255, isMasked ? 0 : 255);
        }
    }

    [Fact]
    public void TheColorKeyMaskOfADeepJpeg2000ImageIsInItsSamples()
    {
        // The ranges of a color key mask are the samples of the file: 16 bits here (8.9.6.4)
        using var pixels = Image.ImportPixelData<Gray16>([new Gray16(1000), new Gray16(60000)], 2, 1);

        using var image = RenderHandWritten(
            "1 0 0 rg 0 0 100 100 re f 100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encode(pixels, new Imaging.Formats.Jpeg2000Encoder()), " /Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray /Mask [59000 65535] /Filter /JPXDecode"));

        AssertColor(Pixel(image, 25, 50), 4, 4, 4);
        AssertColor(Pixel(image, 75, 50), 255, 0, 0);
    }

    [Fact]
    public void TheOpacityOfAJpeg2000ImageIsKeptWithItsColorSpace()
    {
        // The samples of a CalRGB space whose gamma is 1, at an alpha of 0.5 (SMaskInData 1)
        using var source = Image.ImportPixelData<Rgba32>([new Rgba32(128, 128, 128, 128), new Rgba32(255, 255, 255, 0)], 2, 1);
        var document = OpenHandWritten(
            "100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encode(source, new Imaging.Formats.Jpeg2000Encoder()), " /Type /XObject /Subtype /Image /Width 2 /Height 1 /Filter /JPXDecode /SMaskInData 1 /ColorSpace [/CalRGB << /WhitePoint [0.9505 1 1.089] /Matrix [0.4124 0.2126 0.0193 0.3576 0.7151 0.1192 0.1805 0.0722 0.9505] >>]"));

        using var image = document.Pages[0].GetImages()[0].Decode();

        AssertColor(Pixel(image!, 0, 0), 188, 188, 188);
        Assert.Equal(128, Pixel(image!, 0, 0).A);
        Assert.Equal(0, Pixel(image!, 1, 0).A);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("/Decode [0 1 0 1 0 1 0 1]", false)]
    [InlineData("/Decode [0 1 0 1 0 1 0 1]", true)]
    [InlineData("/Decode [1 0 1 0 1 0 1 0]", false)]
    [InlineData("/Decode [1 0 1 0 1 0 1 0]", true)]
    [InlineData("/Decode [0 0.5 0 1 1 1 0 0.25]", true)]
    public void TheSamplesOfCmykJpegImagesAreNotInverted(string decode, bool hasAdobeSegment)
    {
        // The encoder stores the inks inverted, with an Adobe segment: the samples are 0, 200, 255, 230. The same samples
        // without compression give the colors
        byte[] samples = [0, 200, 255, 230];
        using var pixels = Image.ImportPixelData<Cmyk32>([.. Enumerable.Repeat(new Cmyk32(255, 55, 0, 25), 64)], 8, 8);
        var jpeg = Encode(pixels, new Imaging.Formats.JpegEncoder { Quality = 100 });
        if (!hasAdobeSegment)
        {
            jpeg = RemoveAdobeSegment(jpeg);
        }

        foreach (var space in new[] { "/DeviceCMYK", "[/DeviceN [/Cyan /Magenta /Yellow /Black] /DeviceRGB 6 0 R]" })
        {
            using var raw = RenderImage(string.Concat(Enumerable.Repeat(Encoding.Latin1.GetString(samples), 64)), space, "");
            using var compressed = RenderImage(jpeg, space, " /Filter /DCTDecode");
            var expected = Pixel(raw, 50, 50);
            AssertColor(Pixel(compressed, 50, 50), expected.R, expected.G, expected.B, tolerance: 3);
        }

        Image<Rgba32> RenderImage(string data, string colorSpace, string entries) => RenderHandWritten(
            "100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects:
            [
                HandWrittenPdf.Stream(data, " /Type /XObject /Subtype /Image /Width 8 /Height 8 /BitsPerComponent 8 /ColorSpace " + colorSpace + " " + decode + entries),
                HandWrittenPdf.Stream("{ pop }", " /FunctionType 4 /Domain [0 1 0 1 0 1 0 1] /Range [0 1 0 1 0 1]"),
            ]);
    }

    private static string RemoveAdobeSegment(string jpeg)
    {
        var start = jpeg.IndexOf("\u00FF\u00EE", StringComparison.Ordinal);
        Assert.True(start > 0, "The file has no APP14 segment");
        return jpeg.Remove(start, 2 + (jpeg[start + 2] << 8) + jpeg[start + 3]);
    }

    [Theory]
    [InlineData(true, false, 0, 174, 239)]
    [InlineData(true, true, 0, 174, 239)]
    [InlineData(false, false, 22, 0, 1)]
    public void FromJpegGivesTheColorsOfCmykFiles(bool hasAdobeSegment, bool hasFillBytes, int r, int g, int b)
    {
        // The samples are 0, 255, 255, 255: only cyan ink with an Adobe segment, which says that the inks are inverted, and
        // the three other inks without it. A marker can have fill bytes before it (ITU-T T.81, B.1.1.2)
        using var pixels = Image.ImportPixelData<Cmyk32>([.. Enumerable.Repeat(new Cmyk32(255, 0, 0, 0), 64)], 8, 8);
        var jpeg = Encode(pixels, new Imaging.Formats.JpegEncoder { Quality = 100 });
        if (!hasAdobeSegment)
        {
            jpeg = RemoveAdobeSegment(jpeg);
        }

        if (hasFillBytes)
        {
            jpeg = jpeg.Insert(2, "\u00FF\u00FF");
        }

        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().DrawImage(PdfImage.FromJpeg(Encoding.Latin1.GetBytes(jpeg)), 0, 0, 100, 100);

        using var image = Render(document);

        AssertColor(Pixel(image, 50, 50), r, g, b, tolerance: 3);
    }

    [Theory]
    [InlineData("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /SMask 6 0 R", "/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /DCTDecode", typeof(InvalidPdfContentException))]
    [InlineData("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /SMask 6 0 R", "/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /JPXDecode", typeof(InvalidPdfContentException))]
    [InlineData("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Mask 6 0 R", "/Width 1 /Height 1 /BitsPerComponent 1 /ImageMask true /Filter /DCTDecode", typeof(InvalidPdfContentException))]
    [InlineData("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /SMask 6 0 R", "/Width 2000000 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", typeof(PdfResourceLimitException))]
    [InlineData("/Width 2000000 /Height 1 /BitsPerComponent 1 /ImageMask true", "", typeof(PdfResourceLimitException))]
    [InlineData("/Width 2000000 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceRGB", "", typeof(PdfResourceLimitException))]
    public void ImagesWhoseMaskCannotBeDecodedAreNotDrawn(string image, string mask, Type exceptionType)
    {
        PdfDocument Open() => OpenHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q 1 0 0 rg 0 0 50 100 re f",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: [HandWrittenPdf.Stream("\u0001\u0002\u0003", " /Type /XObject /Subtype /Image " + image), HandWrittenPdf.Stream("\u0001\u0002\u0003", " /Type /XObject /Subtype /Image " + mask)]);

        using var rendered = Render(Open());

        AssertColor(Pixel(rendered, 25, 50), 255, 0, 0);
        AssertColor(Pixel(rendered, 75, 50), 255, 255, 255);
        Assert.Throws(exceptionType, () => Open().Pages[0].GetImages()[0].Decode());
        Assert.Throws(exceptionType, () => Open().Pages[0].Redact([new PdfRectangle(0, 0, 10, 10)]));
    }

    [Fact]
    public void AnImageOfAnotherFormatThanItsFilterIsDrawnAsItIs()
    {
        // A PNG file with an alpha channel, in an image that says that it is a JPEG file in a Lab color space
        using var source = Image.ImportPixelData<Rgba32>([.. Enumerable.Repeat(new Rgba32(10, 200, 30, 128), 64)], 8, 8);

        using var image = RenderHandWritten(
            "100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encode(source, new Imaging.Formats.PngEncoder()), " /Type /XObject /Subtype /Image /Width 8 /Height 8 /BitsPerComponent 8 /Filter /DCTDecode /Decode [1 0 1 0 1 0] /ColorSpace [/Lab << /WhitePoint [0.9505 1 1.089] >>]"));

        AssertColor(Pixel(image, 50, 50), 10, 200, 30);
    }

    [Theory]
    [InlineData(1, 255, 0, 0)]
    [InlineData(0, 76, 85, 255)] // The YCbCr samples of red drawn as RGB
    public void DctColorTransformIsHonored(int colorTransform, int r, int g, int b)
    {
        using var red = Image.ImportPixelData<Rgb24>([.. Enumerable.Repeat(new Rgb24(255, 0, 0), 64)], 8, 8);
        using var jpeg = new MemoryStream();
        red.Save(jpeg, new Imaging.Formats.JpegEncoder { Quality = 100, ChromaSubsampling = Imaging.Formats.JpegChromaSubsampling.Ratio444 });
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("q 100 0 0 100 0 0 cm /Im0 Do Q"u8);
        var image = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(8),
            [PdfNames.Height] = PdfInteger.Get(8),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.ColorSpace] = PdfNames.DeviceRGB,
        });
        image.SetEncodedData(jpeg.ToArray(), PdfNames.DCTDecode, new PdfDictionary { [PdfName.Create("ColorTransform")] = PdfInteger.Get(colorTransform) });
        var resources = page.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? new PdfDictionary();
        page.Dictionary[PdfNames.Resources] = resources;
        resources[PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im0")] = document.Objects.Add(image) };

        using var rendered = Render(document);

        AssertColor(Pixel(rendered, 50, 50), r, g, b, tolerance: 4);
    }

    [Theory]
    [InlineData("/W 2 /H 1 /BPC 1 /IM true", "@", 0, 255, 0, 255, 255, 255)]
    [InlineData("/W 2 /H 1 /BPC 1 /IM true /D [1 0]", "@", 255, 255, 255, 0, 255, 0)]
    [InlineData("/W 2 /H 1 /BPC 8 /CS /G", "\u0000\u00FF", 0, 0, 0, 255, 255, 255)]
    [InlineData("/W 2 /H 1 /BPC 8 /CS /G /D [1 0]", "\u0000\u00FF", 255, 255, 255, 0, 0, 0)]
    [InlineData("/W 2 /H 1 /BPC 4 /CS /RGB", "\u00F0\u0000\u000F", 255, 0, 0, 0, 0, 255)]
    [InlineData("/W 2 /H 1 /BPC 8 /CS /G /F /AHx", "00FF>", 0, 0, 0, 255, 255, 255)]
    [InlineData("/W 2 /H 1 /BPC 8 /CS /RGB /Mask [0 10 0 0 0 0] /F /AHx", "0A0000C80000>", 255, 255, 255, 200, 0, 0)]
    [InlineData("/W 2 /H 1 /BPC 4 /CS /G /Mask [0 5]", "\u0038", 255, 255, 255, 136, 136, 136)]
    [InlineData("/W 2 /H 1 /BPC 8 /CS /G /Fo#00o 1", "\u0000\u00FF", 0, 0, 0, 255, 255, 255)]
    public void InlineImages(string dictionary, string data, int r1, int g1, int b1, int r2, int g2, int b2)
    {
        var document = new PdfDocument();
        var content = Encoding.Latin1.GetBytes("0 1 0 rg q 100 0 0 100 0 0 cm BI " + dictionary + " ID " + data + " EI Q");
        document.Pages.Add(Size).CreateContentBuilder().AppendRawContent(content);

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), r1, g1, b1);
        AssertColor(Pixel(image, 75, 50), r2, g2, b2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReducedImageKeepsItsThinLines(bool isStencil)
    {
        // An image of 1000 x 100 pixels, whose columns 5, 15, 25... are black, on 100 x 100 pixels: a tenth of each pixel is black
        byte[] row = isStencil
            ? [.. Enumerable.Range(0, 125).Select(i => (byte)Enumerable.Range(0, 8).Sum(bit => ((i * 8) + bit) % 10 == 5 ? 0 : 0x80 >> bit))]
            : [.. Enumerable.Range(0, 1000).Select(x => (byte)(x % 10 == 5 ? 0 : 255))];
        var samples = string.Concat(Enumerable.Repeat(Convert.ToHexString(row), 100));

        using var image = RenderHandWritten(
            "0 0 0 rg q 100 0 0 100 0 0 cm /Im1 Do Q",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(samples + ">", " /Type /XObject /Subtype /Image /Width 1000 /Height 100 /Filter /ASCIIHexDecode" + (isStencil ? " /ImageMask true /BitsPerComponent 1" : " /ColorSpace /DeviceGray /BitsPerComponent 8")));

        for (var x = 0; x < 100; x++)
        {
            AssertColor(Pixel(image, x, 50), 230, 230, 230, tolerance: 3);
        }
    }

    [Fact]
    public void AJpegImageWithoutItsEndMarkerIsDrawn()
    {
        using var source = new Image<Rgba32>(64, 64, new Rgba32(255, 0, 0));
        var jpeg = Encode(source, new Imaging.Formats.JpegEncoder());
        Assert.EndsWith("\u00FF\u00D9", jpeg, StringComparison.Ordinal);

        using var image = RenderHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(jpeg[..^2], " /Type /XObject /Subtype /Image /Width 64 /Height 64 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode"));

        AssertColor(Pixel(image, 50, 50), 255, 0, 0, tolerance: 3);
    }

    [Fact]
    public void AnImageLongerThanTheImagesOfImagingIsDrawn()
    {
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 40_000 } };
        using var source = new Image<Rgba32>(40_000, 8, new Rgba32(255, 0, 0), configuration);

        using var image = RenderHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encode(source, new Imaging.Formats.JpegEncoder()), " /Type /XObject /Subtype /Image /Width 40000 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode"));

        AssertColor(Pixel(image, 50, 50), 255, 0, 0, tolerance: 3);
    }

    [Fact]
    public void ACompressedImageLargerThanTheLimitIsDrawnReduced()
    {
        // 104 million pixels, black on the left and white on the right: the page has a red background
        const int Width = 16_000;
        const int Height = 6_500;
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = (long)Width * Height } };
        using var source = new Image<Gray8>(Width, Height, configuration);
        source.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                rows.GetRowSpan(y)[(Width / 2)..].Fill(new Gray8(255));
            }
        });
        var stream = HandWrittenPdf.Stream(Encode(source, new Imaging.Formats.JpegEncoder()), " /Type /XObject /Subtype /Image /Width 16000 /Height 6500 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode");
        var document = OpenHandWritten("1 0 0 rg 0 0 100 100 re f q 100 0 0 100 0 0 cm /Im1 Do Q", "<< /XObject << /Im1 5 0 R >> >>", objects: stream);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false });

        AssertColor(Pixel(image, 25, 50), 0, 0, 0, tolerance: 3);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255, tolerance: 3);

        // The images that are extracted keep their resolution
        Assert.Throws<PdfResourceLimitException>(() => document.Pages[0].GetImages()[0].Decode());
    }

    [Theory]
    [InlineData("/Mask")]
    [InlineData("/SMask")]
    public void AMaskLargerThanTheLimitIsAppliedReduced(string entry)
    {
        // A mask of 120 million pixels, whose left half hides the image
        const int RowBytes = 20_000 / 8;
        var row = new byte[RowBytes];
        row.AsSpan(entry == "/Mask" ? 0 : RowBytes / 2, RowBytes / 2).Fill(0xFF);
        var mask = Encoding.Latin1.GetString(FlateFilter.Encode([.. Enumerable.Repeat(row, 6_000).SelectMany(value => value)]));

        using var image = RenderHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects:
            [
                HandWrittenPdf.Stream("\u00FF\u0000\u0000", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 " + entry + " 6 0 R"),
                HandWrittenPdf.Stream(mask, " /Type /XObject /Subtype /Image /Width 20000 /Height 6000 /BitsPerComponent 1 /Filter /FlateDecode" + (entry == "/Mask" ? " /ImageMask true" : " /ColorSpace /DeviceGray")),
            ]);

        AssertColor(Pixel(image, 25, 50), 255, 255, 255);
        AssertColor(Pixel(image, 75, 50), 255, 0, 0);
    }

    [Theory]
    [InlineData("/Width 30000 /Height 30000 /BitsPerComponent 1 /ColorSpace /DeviceGray", "")]
    [InlineData("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /SMask 6 0 R", "/Width 30000 /Height 30000 /BitsPerComponent 1 /ColorSpace /DeviceGray")]
    public void AnImageBeyondTheLimitsIsSkippedAndNotThePage(string image, string mask)
    {
        using var rendered = RenderHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q 1 0 0 rg 0 0 50 100 re f",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects: [HandWrittenPdf.Stream("\u0001", " /Type /XObject /Subtype /Image " + image), HandWrittenPdf.Stream("\u0001", " /Type /XObject /Subtype /Image " + mask)]);

        AssertColor(Pixel(rendered, 25, 50), 255, 0, 0);
        AssertColor(Pixel(rendered, 75, 50), 255, 255, 255);
    }

    [Theory]
    [InlineData("Image", 150_000, true)]
    [InlineData("Image", 90_000, false)]
    [InlineData("SMask", 150_000, true)]
    [InlineData("SMask", 90_000, false)]
    public void ThePixelsOfJbig2ImagesAreOperationsOfThePage(string use, int maxOperations, bool isValid)
    {
        // Two images of 1,000 x 1,000 pixels, whose data is short: the arithmetic decoder decodes their rows, which differ from
        // the previous ones, pixel by pixel
        var bitmap = new byte[125 * 1000];
        for (var y = 0; y < 1000; y += 2)
        {
            bitmap.AsSpan(y * 125, 125).Fill(0xFF);
        }

        var data = Encoding.Latin1.GetString(Filters.Jbig2.Jbig2Encoder.Encode(bitmap, 1000, 1000));
        var image = HandWrittenPdf.Stream(data, " /Type /XObject /Subtype /Image /Width 1000 /Height 1000 /BitsPerComponent 1 /ColorSpace /DeviceGray /Filter /JBIG2Decode");
        var masked = " /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /SMask ";
        string[] objects = use == "Image" ? [image, image] : [HandWrittenPdf.Stream("a", masked + "7 0 R"), HandWrittenPdf.Stream("a", masked + "8 0 R"), image, image];
        var options = new PdfRenderOptions { UseSystemFonts = false, MaxOperations = maxOperations };

        if (isValid)
        {
            Render().Dispose();
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(Render);
        }

        Image<Rgba32> Render() => RenderHandWritten("q 100 0 0 100 0 0 cm /Im1 Do /Im2 Do Q", "<< /XObject << /Im1 5 0 R /Im2 6 0 R >> >>", options: options, objects: objects);
    }

    [Fact]
    public void AContentStreamThatIsAJbig2BitmapIsSkipped()
    {
        // The page information segment of a bitmap of 100000 x 100000 pixels, larger than the limit of the filter
        const string Bitmap = "0000000030000100000013000186A0000186A00000000000000000010000>";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents [4 0 R 5 0 R] >>")
            .Add(4, HandWrittenPdf.Stream("1 0 0 rg 0 0 100 100 re f"))
            .Add(5, HandWrittenPdf.Stream(Bitmap, " /Filter [/ASCIIHexDecode /JBIG2Decode]"));
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        using var image = PdfRenderer.RenderPage(page, new PdfRenderOptions { UseSystemFonts = false });

        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
        Assert.Throws<PdfResourceLimitException>(() => page.GetContentData());
    }

    [Theory]
    [InlineData("10 50.5 80 0 re f", 10, 50, 90, 51)]
    [InlineData("90 50.5 -80 0 re f*", 10, 50, 90, 51)]
    [InlineData("50 10 0 80 re f", 50, 10, 51, 90)]
    [InlineData("50.7 10 0 80 re f", 50, 10, 51, 90)]
    [InlineData("q 0 1 -1 0 100 0 cm 10 49.5 80 0 re f Q", 50, 10, 51, 90)]
    [InlineData("10 50 0 0 re f", 0, 0, 0, 0)]
    [InlineData("10 50 80 0 re n", 0, 0, 0, 0)]
    [InlineData("10 50 80 0 re W n 0 0 100 100 re f", 0, 0, 0, 0)]
    public void FilledRectanglesWithoutWidthOrHeightAreOnePixelThick(string content, int left, int bottom, int right, int top)
    {
        using var image = RenderHandWritten("1 0 0 rg " + content);

        Assert.Equal((right - left) * (top - bottom), CountPixels(image, pixel => pixel != new Rgba32(255, 255, 255)));
        Assert.Equal((right - left) * (top - bottom), CountPixels(image, left, bottom, right, top, pixel => pixel == new Rgba32(255, 0, 0)));
    }

    [Theory]
    [InlineData("/W 2 /H 1 /BPC 8 /CS /RGB /F /AHx /D [0 1 0 1 0 1] /Width 1 /Height 2 /BitsPerComponent 4 /ColorSpace /DeviceGray /Filter /ASCII85Decode /Decode [1 0 1 0 1 0]")]
    [InlineData("/Width 1 /Height 2 /BitsPerComponent 4 /ColorSpace /DeviceGray /Filter /ASCII85Decode /Decode [1 0 1 0 1 0] /W 2 /H 1 /BPC 8 /CS /RGB /F /AHx /D [0 1 0 1 0 1]")]
    public void TheAbbreviatedKeysOfAnInlineImageReplaceTheFullOnes(string keys)
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes($"q 100 0 0 100 0 0 cm BI {keys} ID FF00000000FF> EI Q"));

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 0, 0, 255);
        var occurrence = Assert.Single(document.Pages[0].GetImages());
        Assert.Equal((2, 1, 8), (occurrence.Width, occurrence.Height, occurrence.BitsPerComponent));
    }

    [Fact]
    public void InlineImagesHaveTheDecodeLimitsOfTheDocument()
    {
        // An inline image of 200 samples in 4 bytes of RunLengthDecode (two runs of 100 zeros): within the limit of the
        // content stream, beyond the limit of the decoded data the document is opened with
        var document = new PdfDocument();
        var content = Encoding.Latin1.GetBytes("q 100 0 0 100 0 0 cm BI /W 200 /H 1 /BPC 8 /CS /G /F /RL ID \u009D\u0000\u009D\u0000\u0080 EI Q");
        document.Pages.Add(Size).CreateContentBuilder().AppendRawContent(content);
        var data = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });

        using var image = PdfRenderer.RenderPage(PdfDocument.Open(data, new PdfReadOptions { MaxDecodedStreamLength = 1000 }).Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        AssertColor(Pixel(image, 50, 50), 0, 0, 0);
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(PdfDocument.Open(data, new PdfReadOptions { MaxDecodedStreamLength = 150 }).Pages[0], new PdfRenderOptions { UseSystemFonts = false }));
    }

    [Fact]
    public void EmbeddedFontsAreDrawn()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().DrawText("H", font, 100, 10, 20);

        using var image = Render(document);

        // The left stem of the H, and the inside of its upper half
        Assert.True(Pixel(image, 22, 50).R < 64);
        Assert.True(Pixel(image, 40, 70).R > 192);
    }

    [Fact]
    public void FontsThatAreNotEmbeddedAreReplaced()
    {
        var face = Framework.Fonts.FontLoader.Load(File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"), new Framework.Fonts.PooledFontEnvironment(Framework.Fonts.FontResourceLimits.Default, 1 << 24))[0];
        var requests = new List<PdfFontRequest>();
        var options = new PdfRenderOptions { FontResolver = request => { requests.Add(request); return face; }, UseSystemFonts = false };
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().DrawText("H", PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold), 100, 10, 20);

        using var image = PdfRenderer.RenderPage(document.Pages[0], options);

        var request = Assert.Single(requests);
        Assert.Equal("Helvetica-Bold", request.StandardName);
        Assert.True(request.IsBold);
        Assert.True(Pixel(image, 22, 50).R < 64);
    }

    [Fact]
    public void StandardFontsAreReplacedByBundledFonts()
    {
        // Without the fonts of the system, a bundled font draws the H of Helvetica Bold: 72 points wide at 100 points
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder()
            .DrawText("H", PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold), 100, 10, 20);

        using var image = Render(document);

        Assert.True(Pixel(image, 22, 50).R < 64);
        Assert.True(Pixel(image, 50, 70).R > 192);
        Assert.True(Pixel(image, 72, 50).R < 64);
    }

    [Theory]
    [InlineData(PdfStandardFont.Symbol, "\u2022")] // bullet
    [InlineData(PdfStandardFont.ZapfDingbats, "\u25A0")] // black square
    public void SymbolicStandardFontsAreReplacedByBundledFonts(PdfStandardFont font, string text)
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().DrawText(text, PdfFont.GetStandardFont(font), 100, 10, 20);

        using var image = Render(document);

        Assert.True(CountPixels(image, pixel => pixel.R < 64) > 300);
    }

    [Theory]
    [InlineData("Symbol", new[] { "space", "radicalex", "arrowvertex", "arrowhorizex" })]
    [InlineData("ZapfDingbats", new[] { "space" })]
    public void BundledSymbolicFontsHaveTheGlyphsOfTheEncoding(string name, string[] withoutOutline)
    {
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var font = RenderFontFactory.Create(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type1"),
            [PdfNames.BaseFont] = PdfName.Create(name),
        }, cache);
        var names = name == "Symbol" ? FontEncodings.Symbol : FontEncodings.ZapfDingbats;

        Assert.NotNull(font);
        var missing = Enumerable.Range(0, names.Length).Where(code => names[code] is not null && font.GetGlyphPath((uint)code) is null).Select(code => names[code]!);
        Assert.Equal(withoutOutline, missing);
    }

    [Fact]
    public void Type3Glyphs()
    {
        // A Type 3 font whose glyph "square" is a filled square of the glyph space; d1 makes it a stencil of the fill color
        var document = new PdfDocument();
        var procedure = new PdfStream();
        procedure.SetData("1000 0 0 0 1000 1000 d1 0 0 1000 1000 re f"u8);
        var font = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.Type3,
            [PdfNames.FontBBox] = PdfArray.FromNumbers(0, 0, 1000, 1000),
            [PdfNames.FontMatrix] = PdfArray.FromNumbers(0.001, 0, 0, 0.001, 0, 0),
            [PdfNames.CharProcs] = new PdfDictionary { [PdfName.Create("square")] = document.Objects.Add(procedure) },
            [PdfNames.Encoding] = new PdfDictionary { [PdfNames.Differences] = new PdfArray(PdfInteger.Get(65), PdfName.Create("square")) },
            [PdfNames.FirstChar] = PdfInteger.Get(65),
            [PdfNames.LastChar] = PdfInteger.Get(65),
            [PdfNames.Widths] = PdfArray.FromNumbers(1000),
        };
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("0 0 1 rg BT /T3 40 Tf 10 10 Td (AA) Tj ET"u8);
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.Font] = new PdfDictionary { [PdfName.Create("T3")] = document.Objects.Add(font) } };

        using var image = Render(document);

        AssertColor(Pixel(image, 30, 30), 0, 0, 255);
        AssertColor(Pixel(image, 70, 30), 0, 0, 255);
        AssertColor(Pixel(image, 95, 30), 255, 255, 255);
        AssertColor(Pixel(image, 30, 60), 255, 255, 255);
    }

    [Fact]
    public void Type3GlyphNameWithTheNullCharacterHasNoProcedure()
    {
        // The name /squ#00are of the encoding cannot be a key of /CharProcs: the glyph is not drawn
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /T3 5 0 R >> >> >>")
            .Add(4, HandWrittenPdf.Stream("0 0 1 rg BT /T3 40 Tf 10 10 Td (A) Tj ET"))
            .Add(5, "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /square 6 0 R >> /Encoding << /Differences [65 /squ#00are] >> /FirstChar 65 /LastChar 65 /Widths [1000] >>")
            .Add(6, Type3SquareProcedure);

        using var image = PdfRenderer.RenderPage(PdfDocument.Open(file.ToArray()).Pages[0], new PdfRenderOptions { UseSystemFonts = false });

        AssertColor(Pixel(image, 30, 30), 255, 255, 255);
    }

    [Fact]
    public void TextClippingModes()
    {
        // Mode 7 adds the glyphs to the clipping path: the rectangle painted after is visible only inside the H
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder()
            .BeginText().SetFont(font, 100).SetTextRenderingMode(PdfTextRenderingMode.Clip).MoveTextPosition(10, 20).ShowText("H").EndText()
            .SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill();

        using var image = Render(document);

        AssertColor(Pixel(image, 22, 50), 255, 0, 0);
        AssertColor(Pixel(image, 40, 70), 255, 255, 255);
    }

    [Fact]
    public void TextClipWithoutGlyphOutlinesHidesEverything()
    {
        // A space has no outline: the clip of mode 7 is empty
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder()
            .BeginText().SetFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 100).SetTextRenderingMode(PdfTextRenderingMode.Clip).MoveTextPosition(10, 20).ShowText(" ").EndText()
            .SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill();

        using var image = Render(document);

        AssertColor(Pixel(image, 22, 50), 255, 255, 255);
        AssertColor(Pixel(image, 90, 90), 255, 255, 255);
    }

    [Theory]
    [InlineData("20 Tf 10 10 Td ( A) Tj")]
    [InlineData("0 Tf 10 10 Td (A) Tj")] // An outline without area
    [InlineData("1000000000 Tf 10 10 Td (A) Tj")] // An outline beyond the coordinates of the canvas
    public void TextWithAGlyphOutlineClips(string operators)
    {
        using var image = RenderHandWritten("BT 7 Tr /F1 " + operators + " ET 1 0 0 rg 0 0 100 100 re f", "<< /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>");

        AssertColor(Pixel(image, 90, 90), 255, 255, 255);
    }

    [Theory]
    [InlineData("1000 0 0 0 1000 1000 d1", 255, 0, 0)] // A stencil: the color of the pattern
    [InlineData("1000 0 d0 0 0 1 rg", 255, 0, 0)] // The colors of the content of an uncolored pattern are ignored
    public void Type3GlyphsOfAnUncoloredPatternHaveTheColorOfThePattern(string glyph, int r, int g, int b)
    {
        using var image = RenderHandWritten(
            "/CS0 cs 1 0 0 /P0 scn 0 0 100 100 re f",
            "<< /Pattern << /P0 5 0 R >> /ColorSpace << /CS0 [/Pattern /DeviceRGB] >> >>",
            objects:
            [
                HandWrittenPdf.Stream("BT /T3 10 Tf (A) Tj ET", " /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /Resources << /Font << /T3 6 0 R >> >>"),
                "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /square 7 0 R >> /Encoding << /Differences [65 /square] >> /FirstChar 65 /LastChar 65 /Widths [1000] >>",
                HandWrittenPdf.Stream(glyph + " 0 0 1000 1000 re f"),
            ]);

        AssertColor(Pixel(image, 5, 5), r, g, b);
        AssertColor(Pixel(image, 45, 65), r, g, b);
        AssertColor(Pixel(image, 15, 15), 255, 255, 255);
    }

    [Theory]
    [InlineData("/Pattern CS /P0 SCN")]
    [InlineData("1 0 0 RG")]
    public void TheThinnestLineOfAStretchedPageIsOnePixelWide(string color)
    {
        // The units are 50 pixels wide and 0.02 pixels high
        using var image = RenderStretched(color + " 0 w 1.01 0 m 1.01 5000 l 0 1525 m 2 1525 l S");

        AssertColor(Pixel(image, 50, 70), 255, 0, 0);
        AssertColor(Pixel(image, 49, 70), 255, 255, 255);
        AssertColor(Pixel(image, 51, 70), 255, 255, 255);
        AssertColor(Pixel(image, 20, 30), 255, 0, 0);
        AssertColor(Pixel(image, 20, 29), 255, 255, 255);
        AssertColor(Pixel(image, 20, 31), 255, 255, 255);
    }

    [Theory]
    [InlineData("/Pattern CS /P0 SCN")]
    [InlineData("1 0 0 RG")]
    public void ALineOfAStretchedPageHasItsWidth(string color)
    {
        // 5 pixels, then 50 pixels
        using var image = RenderStretched(color + " 0.1 w 1 M 1.01 0 m 1.01 2000 l S 1 w 1 3000 m 1 5000 l S");

        AssertColor(Pixel(image, 48, 20), 255, 0, 0);
        AssertColor(Pixel(image, 52, 20), 255, 0, 0);
        AssertColor(Pixel(image, 47, 20), 255, 255, 255);
        AssertColor(Pixel(image, 53, 20), 255, 255, 255);
        AssertColor(Pixel(image, 28, 80), 255, 0, 0);
        AssertColor(Pixel(image, 72, 80), 255, 0, 0);
        AssertColor(Pixel(image, 20, 80), 255, 255, 255);
        AssertColor(Pixel(image, 80, 80), 255, 255, 255);
    }

    [Theory]
    [InlineData("/Pattern CS /P0 SCN")]
    [InlineData("1 0 0 RG")]
    public void AThinDashedLineOfAStretchedPageKeepsItsDashes(string color)
    {
        // Dashes of 20 pixels, on a line of 2 pixels at most
        using var image = RenderStretched(color + " 0 w [1000] 0 d 1 0 m 1 5000 l S");

        AssertColor(Pixel(image, 49, 10), 255, 0, 0);
        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
        AssertColor(Pixel(image, 50, 30), 255, 255, 255);
        AssertColor(Pixel(image, 47, 10), 255, 255, 255);
        AssertColor(Pixel(image, 52, 10), 255, 255, 255);
    }

    private static Image<Rgba32> RenderStretched(string content) => RenderHandWritten(
        "50 0 0 0.02 0 0 cm " + content,
        "<< /Pattern << /P0 5 0 R >> >>",
        objects: ["<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Extend [true true] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> >>"]);

    [Theory]
    [InlineData("/OFF [7 0 R]", false)]
    [InlineData("", true)]
    public void TheAppearanceOfAnAnnotationIsHiddenWithItsOptionalContentGroup(string configuration, bool isVisible)
    {
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            catalogEntries: "/OCProperties << /OCGs [7 0 R] /D << " + configuration + " >> >>",
            objects:
            [
                "<< /Type /Annot /Subtype /Square /Rect [0 0 100 100] /AP << /N 6 0 R >> >>",
                HandWrittenPdf.Stream("1 0 0 rg 0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10] /OC 7 0 R"),
                "<< /Type /OCG /Name (Layer) >>",
            ]);

        AssertColor(Pixel(image, 50, 50), 255, isVisible ? 0 : 255, isVisible ? 0 : 255);
    }

    [Fact]
    public void TransferFunctionsOfTheGraphicsState()
    {
        // A transfer function that inverts the components: the red paint is cyan; TR2 replaces TR
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("q /GS0 gs 1 0 0 rg 0 0 50 100 re f Q q /GS1 gs 1 0 0 rg 50 0 50 100 re f Q"u8);
        var invert = new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
            [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
            [PdfName.Create("C0")] = PdfArray.FromNumbers(1),
            [PdfName.Create("C1")] = PdfArray.FromNumbers(0),
            [PdfName.Create("N")] = PdfInteger.Get(1),
        };
        var resources = page.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? new PdfDictionary();
        page.Dictionary[PdfNames.Resources] = resources;
        resources[PdfNames.ExtGState] = new PdfDictionary
        {
            [PdfName.Create("GS0")] = new PdfDictionary { [PdfName.Create("TR")] = invert },
            [PdfName.Create("GS1")] = new PdfDictionary { [PdfName.Create("TR")] = invert, [PdfName.Create("TR2")] = PdfName.Create("Default") },
        };

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 0, 255, 255);
        AssertColor(Pixel(image, 75, 50), 255, 0, 0);
    }

    [Theory]
    [InlineData("/TR 5 0 R")]
    [InlineData("/TR [5 0 R 5 0 R 5 0 R 5 0 R]")]
    public void ATransferFunctionMapsTheValuesOfTheComponents(string state)
    {
        // The inversion of a gray of 20% is a gray of 80%, not the inversion of the light it stands for
        using var image = RenderHandWritten(
            "/G gs 0.2 g 0 0 100 100 re f",
            "<< /ExtGState << /G << " + state + " >> >> >>",
            objects: "<< /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>");

        AssertColor(Pixel(image, 50, 50), 204, 204, 204);
    }

    [Fact]
    public void TheTransferFunctionOfASoftMaskMapsItsLuminosity()
    {
        // A mask of 20%, inverted: the red is 80% opaque
        using var image = RenderHandWritten(
            "/G gs 1 0 0 rg 0 0 100 100 re f",
            "<< /ExtGState << /G << /SMask 5 0 R >> >> >>",
            objects:
            [
                "<< /S /Luminosity /G 6 0 R /TR 7 0 R >>",
                HandWrittenPdf.Stream("0.2 g 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>"),
                "<< /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>",
            ]);

        AssertColor(Pixel(image, 50, 50), 255, 51, 51);
    }

    [Fact]
    public void Example_RenderHalftones()
    {
        // A page whose gray is halftoned by a 4 x 4 threshold array (a type 6 halftone)
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        var document = OpenHandWritten("/H gs 0.5 g 0 0 100 100 re f", "<< /ExtGState << /H << /HT 5 0 R >> >> >>", objects: thresholds);

        #region PdfRendering_RenderHalftones
        var page = document.Pages[0];

        // The halftones of the document turn the color components on or off, as a printer would
        var options = new PdfRenderOptions
        {
            UseHalftones = true,
            PathAntialiasing = false,
            TextAntialiasing = false,
        };

        using var image = page.Render(options);
        #endregion

        AssertHalftone(image, (x, y) => (x + y) % 2 == 0);
    }

    [Fact]
    public void HalftonesAreIgnoredByDefault()
    {
        using var image = RenderHandWritten("/H gs 0.5 g 0 0 100 100 re f", "<< /ExtGState << /H << /HT 5 0 R >> >> >>", objects: HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds));

        AssertColor(Pixel(image, 10, 10), 128, 128, 128);
        AssertColor(Pixel(image, 11, 10), 128, 128, 128);
    }

    [Fact]
    public void HalftoneThresholdArray()
    {
        // 10.6.5.3: the first threshold at the device origin (the top left pixel), the rows from the top. A component
        // below the threshold of its pixel is off (black). Ghostscript 10.06 (pbm device) gives the same pixels for gray.
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        using var gray = RenderHalftone("0.5 g 0 0 100 100 re f", "<< /HT 5 0 R >>", thresholds);
        AssertHalftone(gray, (x, y) => (x + y) % 2 == 0);

        // Each component of the device is halftoned on its own: 0.25 × 255 = 63.75 turns on the thresholds up to 64
        using var color = RenderHalftone("1 0.5 0.25 rg 0 0 100 100 re f", "<< /HT 5 0 R >>", thresholds);
        AssertHalftone(color, (x, y) => true, (x, y) => (x + y) % 2 == 0, (x, y) => BayerThresholds[(4 * (y % 4)) + (x % 4)] <= 64);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(128, 129)]
    [InlineData(254, 255)]
    [InlineData(255, 256)]
    public void HalftoneThresholdComparison(int level, int whitePixels)
    {
        // The thresholds 0 to 255: a level turns on the thresholds up to it, and 0 counts as 1, so that black stays
        // black (10.6.4). Ghostscript 10.06 gives these counts for 0, 1, 128 and 255.
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 16 /Height 16", [.. Enumerable.Range(0, 256).Select(value => (byte)value)]);
        using var image = RenderHalftone(string.Create(CultureInfo.InvariantCulture, $"{level / 255.0:0.######} g 0 0 100 100 re f"), "<< /HT 5 0 R >>", thresholds);

        Assert.Equal(whitePixels, CountDevicePixels(image, 0, 0, 16, 16, pixel => pixel.R == 255));
        Assert.Equal(256 - whitePixels, CountDevicePixels(image, 0, 0, 16, 16, pixel => pixel.R == 0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(12)]
    public void HalftoneType10(int level)
    {
        // Two squares of 3 and 2 pixels, the thresholds 10 + 20 × rank: the level 20 × k turns on the ranks below k. The
        // ranks of the pixels of a period of device space were read from the output of Ghostscript 10.06 (pbm device).
        int[] ranks = [5, 0, 9, 2, 11, 7, 1, 12, 4, 8, 3, 10, 6];
        var thresholds = HalftoneStream(" /HalftoneType 10 /Xsquare 3 /Ysquare 2", [.. ranks.Select(rank => (byte)(10 + (20 * rank)))]);
        using var image = RenderHalftone(string.Create(CultureInfo.InvariantCulture, $"{20 * level / 255.0:0.######} g 0 0 100 100 re f"), "<< /HT 5 0 R >>", thresholds);

        var expected = ParseRanks("""
             5  0  9  1 12  4 10  6  2 11  7  8  3
             2 11  7  8  3  5  0  9  1 12  4 10  6
             1 12  4 10  6  2 11  7  8  3  5  0  9
             8  3  5  0  9  1 12  4 10  6  2 11  7
            10  6  2 11  7  8  3  5  0  9  1 12  4
             0  9  1 12  4 10  6  2 11  7  8  3  5
            11  7  8  3  5  0  9  1 12  4 10  6  2
            12  4 10  6  2 11  7  8  3  5  0  9  1
             3  5  0  9  1 12  4 10  6  2 11  7  8
             6  2 11  7  8  3  5  0  9  1 12  4 10
             9  1 12  4 10  6  2 11  7  8  3  5  0
             7  8  3  5  0  9  1 12  4 10  6  2 11
             4 10  6  2 11  7  8  3  5  0  9  1 12
            """);
        AssertHalftone(image, (x, y) => expected[y % 13][x % 13] < level);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(11)]
    public void HalftoneType16WithTwoRectangles(int level)
    {
        // A rectangle of 3 x 2 pixels, and one of 2 x 3 below it, of 16-bit thresholds 257 × (10 + 20 × rank). The ranks
        // of a period of device space are in the order of the output of Ghostscript 10.06 (pbm device), which turns on
        // floor(g × n) pixels of the 12 of a cell instead of comparing the thresholds.
        int[] ranks = [3, 0, 7, 10, 1, 5, 11, 2, 8, 6, 4, 9];
        var data = ranks.SelectMany(rank => new[] { (byte)((257 * (10 + (20 * rank))) >> 8), (byte)(257 * (10 + (20 * rank))) }).ToArray();
        var thresholds = HalftoneStream(" /HalftoneType 16 /Width 3 /Height 2 /Width2 2 /Height2 3", data);
        using var image = RenderHalftone(string.Create(CultureInfo.InvariantCulture, $"{20 * level / 255.0:0.######} g 0 0 100 100 re f"), "<< /HT 5 0 R >>", thresholds);

        var expected = ParseRanks("""
             3  0  7  8  6 10  1  5  4  9 11  2
            10  1  5  4  9 11  2  3  0  7  8  6
            11  2  3  0  7  8  6 10  1  5  4  9
             8  6 10  1  5  4  9 11  2  3  0  7
             4  9 11  2  3  0  7  8  6 10  1  5
             0  7  8  6 10  1  5  4  9 11  2  3
             1  5  4  9 11  2  3  0  7  8  6 10
             2  3  0  7  8  6 10  1  5  4  9 11
             6 10  1  5  4  9 11  2  3  0  7  8
             9 11  2  3  0  7  8  6 10  1  5  4
             7  8  6 10  1  5  4  9 11  2  3  0
             5  4  9 11  2  3  0  7  8  6 10  1
            """);
        AssertHalftone(image, (x, y) => expected[y % 12][x % 12] < level);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(63)]
    public void HalftoneSpotFunction(int level)
    {
        // 9 cells per inch at 72 dpi: cells of 8 x 8 pixels from the device origin. The spot function 0.9 x + 0.1 y
        // whitens the columns from the left, each from the top (10.6.3: the lowest value first), and the gray k / 64
        // whitens k pixels. Ghostscript 10.06 whitens the pixels in the same order, from a cell that starts elsewhere.
        var spotFunction = HandWrittenPdf.Stream("{ 0.1 mul exch 0.9 mul add }", " /FunctionType 4 /Domain [-1 1 -1 1] /Range [-1 1]");
        using var image = RenderHalftone(string.Create(CultureInfo.InvariantCulture, $"{level / 64.0:0.######} g 0 0 100 100 re f"), "<< /HT << /HalftoneType 1 /Frequency 9 /Angle 0 /SpotFunction 5 0 R >> >>", spotFunction);

        AssertHalftone(image, (x, y) => (8 * (x % 8)) + (y % 8) < level);
    }

    [Theory]
    [InlineData("SimpleDot", 0)]
    [InlineData("Round", 0)]
    [InlineData("SimpleDot", 45)]
    [InlineData("Ellipse", 30)]
    public void HalftonePredefinedSpotFunctions(string name, int angle)
    {
        // A cell of n pixels renders a gray g with floor(g × n) white pixels (10.6.2): at 45 degrees, the cell of side
        // 4√2 pixels is spanned by (4, 4) and (-4, 4), two cells of 32 pixels in each 8 x 8 block; the side of 8 pixels at
        // 30 degrees is rounded to (7, 4), cells of 65 pixels. Ghostscript 10.06 gives the same counts at 0 and 45 degrees.
        var frequency = angle == 45 ? 72 / (4 * Math.Sqrt(2)) : 9;
        var halftone = string.Create(CultureInfo.InvariantCulture, $"<< /HT << /HalftoneType 1 /Frequency {frequency:0.######} /Angle {angle} /SpotFunction /{name} >> >>");
        using var image = RenderHalftone("0.3 g 0 0 100 100 re f", halftone);

        if (angle == 30)
        {
            // The lattice of (7, 4) and (-4, 7) repeats every 65 pixels on both axes: 65 x 65 pixels are 65 cells
            Assert.Equal(65 * 19, CountDevicePixels(image, 0, 0, 65, 65, pixel => pixel.R == 255));
            return;
        }

        var cells = angle == 45 ? 2 : 1;
        Assert.Equal(cells * (int)Math.Floor(0.3 * 64 / cells), CountDevicePixels(image, 0, 0, 8, 8, pixel => pixel.R == 255));
        Assert.Equal(64 - (cells * (int)Math.Floor(0.3 * 64 / cells)), CountDevicePixels(image, 0, 0, 8, 8, pixel => pixel.R == 0));
    }

    [Fact]
    public void HalftoneType5()
    {
        // A screen for the red component, and the default one for green and blue (10.6.5.6)
        var red = HalftoneStream(" /HalftoneType 6 /Width 2 /Height 2", [200, 8, 8, 200]);
        var fallback = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        using var image = RenderHalftone("0.5 g 0 0 100 100 re f", "<< /HT << /HalftoneType 5 /Red 5 0 R /Default 6 0 R >> >>", red, fallback);

        AssertHalftone(image, (x, y) => (x + y) % 2 == 1, (x, y) => (x + y) % 2 == 0, (x, y) => (x + y) % 2 == 0);
    }

    [Fact]
    public void HalftoneOrigin()
    {
        // The first threshold at the halftone origin (HTO, PDF 2.0) instead of the device origin. Ghostscript 10.06
        // ignores HTO: the pixels are computed by hand.
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        using var image = RenderHalftone("0.25 g 0 0 100 100 re f", "<< /HT 5 0 R /HTO [1 2] >>", thresholds);

        AssertHalftone(image, (x, y) => BayerThresholds[(4 * ((y + 2) % 4)) + ((x + 3) % 4)] <= 64);
    }

    [Fact]
    public void HalftoneTransferFunction()
    {
        // The transfer function of the halftone replaces the one of the graphics state: here an inversion of the gray
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        var thresholdsWithIdentity = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4 /TransferFunction /Identity", BayerThresholds);
        const string Invert = "<< /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>";
        using var inverted = RenderHalftone("0.25 g 0 0 100 100 re f", "<< /HT 5 0 R /TR " + Invert + " >>", thresholds);
        using var identity = RenderHalftone("0.25 g 0 0 100 100 re f", "<< /HT 5 0 R /TR " + Invert + " >>", thresholdsWithIdentity);

        AssertHalftone(inverted, (x, y) => BayerThresholds[(4 * (y % 4)) + (x % 4)] <= 192);
        AssertHalftone(identity, (x, y) => BayerThresholds[(4 * (y % 4)) + (x % 4)] <= 64);
    }

    [Theory]
    [InlineData("<< /HT 5 0 R /ca 0.5 >>", 191)]
    [InlineData("<< /HT 5 0 R /BM /Multiply >>", 128)]
    [InlineData("<< /HT /Default >>", 128)]
    [InlineData("<< /HT 6 0 R >>", 128)]
    public void HalftonesApplyToOpaqueObjects(string graphicsState, int gray)
    {
        // The halftone of a transparent object is the default halftone (11.7.5.2); /Default and a threshold array that
        // is too short are the default halftone too
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        var tooShort = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", [1, 2, 3]);
        using var image = RenderHandWritten("/H0 gs /H gs 0.5 g 0 0 100 100 re f", "<< /ExtGState << /H0 << /HT 5 0 R >> /H " + graphicsState + " >> >>", options: HalftoneOptions, objects: [thresholds, tooShort]);

        Assert.Equal(10_000, CountPixels(image, pixel => Math.Abs(pixel.R - gray) <= 2));
    }

    [Fact]
    public void HalftonesInGroups()
    {
        // The objects of a group painted with an alpha are not opaque (11.7.5.2); in an opaque group, they are
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        var group = HandWrittenPdf.Stream("0.5 g 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency >>");
        using var transparent = RenderHandWritten("/H gs /A gs /G Do", "<< /ExtGState << /H << /HT 5 0 R >> /A << /ca 0.5 >> >> /XObject << /G 6 0 R >> >>", options: HalftoneOptions, objects: [thresholds, group]);
        using var opaque = RenderHandWritten("/H gs /G Do", "<< /ExtGState << /H << /HT 5 0 R >> >> /XObject << /G 6 0 R >> >>", options: HalftoneOptions, objects: [thresholds, group]);

        Assert.Equal(10_000, CountPixels(transparent, pixel => Math.Abs(pixel.R - 191) <= 2));
        AssertHalftone(opaque, (x, y) => (x + y) % 2 == 0);
    }

    [Fact]
    public void HalftonesOfImages()
    {
        // An image is halftoned in the pixels of the device it covers
        var thresholds = HalftoneStream(" /HalftoneType 6 /Width 4 /Height 4", BayerThresholds);
        var image = HandWrittenPdf.Stream("80>", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode");
        using var rendered = RenderHandWritten("/H gs 100 0 0 100 0 0 cm /I Do", "<< /ExtGState << /H << /HT 5 0 R >> >> /XObject << /I 6 0 R >> >>", options: HalftoneOptions, objects: [thresholds, image]);

        AssertHalftone(rendered, (x, y) => BayerThresholds[(4 * (y % 4)) + (x % 4)] <= 128);
    }

    [Fact]
    public void ANonIsolatedGroupMixesWithThePage()
    {
        // On red, green multiplied by the backdrop is black: a non-isolated group drawn at an alpha of 0.5 is half black
        // over red (11.4.8); an isolated group multiplies green by its transparent backdrop, which keeps green
        foreach (var (isolated, expected) in new[] { (false, (128, 0, 0)), (true, (128, 128, 0)) })
        {
            var document = new PdfDocument();
            var form = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { Isolated = isolated });
            form.CreateContentBuilder().SetGraphicsState(new PdfExtGState { BlendMode = PdfBlendMode.Multiply }).SetFillRgb(0, 1, 0).Rectangle(0, 0, 100, 100).Fill();
            document.Pages.Add(Size).CreateContentBuilder()
                .SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill()
                .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5 }).DrawForm(form);

            using var image = Render(document);

            AssertColor(Pixel(image, 50, 50), expected.Item1, expected.Item2, expected.Item3);
        }
    }

    [Fact]
    public void TheBackdropOfANonIsolatedGroupIsCountedOnce()
    {
        // An isolated group of red at 0.5, then a non-isolated group of blue at 0.5 in it, on white: blue over red over
        // white, (128, 64, 191); without the removal of the backdrop, the red would be composited twice
        var document = new PdfDocument();
        var inner = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup());
        inner.CreateContentBuilder().SetGraphicsState(new PdfExtGState { FillAlpha = 0.5 }).SetFillRgb(0, 0, 1).Rectangle(0, 0, 100, 100).Fill();
        var outer = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { Isolated = true });
        outer.CreateContentBuilder()
            .SaveGraphicsState().SetGraphicsState(new PdfExtGState { FillAlpha = 0.5 }).SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill().RestoreGraphicsState()
            .SetGraphicsState(new PdfExtGState { BlendMode = PdfBlendMode.Normal, FillAlpha = 0.99 })
            .DrawForm(inner);
        document.Pages.Add(Size).CreateContentBuilder().DrawForm(outer);

        using var image = Render(document);

        AssertColor(Pixel(image, 50, 50), 128, 64, 191, tolerance: 3);
    }

    [Fact]
    public void TheElementsOfAKnockoutGroupKnockOutOneAnother()
    {
        // Red from 0 to 60, then blue from 40 to 100, each at an alpha of 0.5: in a knockout group, blue replaces red
        static PdfDocument Create(bool isolated, double groupAlpha, PdfColor page)
        {
            var document = new PdfDocument();
            var form = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { Isolated = isolated, Knockout = true });
            form.CreateContentBuilder()
                .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5 })
                .SetFillRgb(1, 0, 0).Rectangle(0, 0, 60, 100).Fill()
                .SetFillRgb(0, 0, 1).Rectangle(40, 0, 60, 100).Fill();
            document.Pages.Add(Size).CreateContentBuilder()
                .SetFillColor(page).Rectangle(0, 0, 100, 100).Fill()
                .SetGraphicsState(new PdfExtGState { FillAlpha = groupAlpha }).DrawForm(form);
            return document;
        }

        // Isolated, on white: the overlap is blue at 0.5 over white, where a group that is not knockout gives (128, 64, 191)
        using (var image = Render(Create(isolated: true, 1, PdfColor.FromRgb(1, 1, 1))))
        {
            AssertColor(Pixel(image, 20, 50), 255, 128, 128);
            AssertColor(Pixel(image, 50, 50), 128, 128, 255);
            AssertColor(Pixel(image, 80, 50), 128, 128, 255);
        }

        // Non-isolated, on yellow: each element is composited with yellow, blue over yellow is (128, 128, 128)
        using (var image = Render(Create(isolated: false, 1, PdfColor.FromRgb(1, 1, 0))))
        {
            AssertColor(Pixel(image, 20, 50), 255, 128, 0);
            AssertColor(Pixel(image, 50, 50), 128, 128, 128);
        }

        // The group at an alpha of 0.5: half of the result of the group over yellow
        using (var image = Render(Create(isolated: false, 0.5, PdfColor.FromRgb(1, 1, 0))))
        {
            AssertColor(Pixel(image, 50, 50), 191, 191, 64);
        }
    }

    [Theory]
    [InlineData("/ca 0.5 /CA 0.5", false, 255, 128, 128, 128, 128, 255)]
    [InlineData("/ca 0.5 /CA 0.5", true, 255, 128, 128, 128, 128, 255)]
    [InlineData("/ca 1 /CA 0.5", false, 255, 0, 0, 128, 128, 255)]
    [InlineData("/ca 0.5 /CA 1", false, 255, 128, 128, 0, 0, 255)]
    [InlineData("/ca 1 /CA 1 /BM /Multiply", false, 255, 0, 0, 0, 0, 255)]
    [InlineData("/ca 1 /CA 1 /SMask 6 0 R", false, 255, 128, 128, 128, 128, 255)]
    [InlineData("/ca 1 /CA 1 /SMask 6 0 R", true, 255, 128, 128, 128, 128, 255)]
    [InlineData("/ca 0.5 /CA 0.5 /SMask 6 0 R", false, 255, 191, 191, 191, 191, 255)]
    public void TheStrokeOfAnObjectReplacesTheFillUnderIt(string state, bool isKnockoutForm, int fillR, int fillG, int fillB, int strokeR, int strokeG, int strokeB)
    {
        // A square filled in red and stroked in blue, as a path, as an outlined glyph and as the content of a Type 3 glyph:
        // the fill is not seen through the inner half of the stroke (11.7.4.4)
        foreach (var content in (string[])["20 20 60 60 re B", "20 20 m 80 20 l 80 80 l 20 80 l b*", "BT /F1 60 Tf 2 Tr 20 20 Td (A) Tj ET", "BT /T3 60 Tf 20 20 Td (A) Tj ET"])
        {
            var painting = "/G gs 1 0 0 rg 0 0 1 RG 20 w " + content;
            using var image = RenderHandWritten(
                isKnockoutForm ? "/X Do" : painting,
                "<< /ExtGState << /G << " + state + " >> >> /Font << /F1 8 0 R /T3 11 0 R >> /XObject << /X 5 0 R >> >>",
                objects:
                [
                    HandWrittenPdf.Stream(painting, " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /K true >>"),
                    "<< /S /Luminosity /G 7 0 R >>",
                    HandWrittenPdf.Stream("0.5 g 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>"),
                    "<< /Type /Font /Subtype /TrueType /BaseFont /Squares /FirstChar 65 /LastChar 65 /Widths [1000] /Encoding /WinAnsiEncoding /FontDescriptor 9 0 R >>",
                    "<< /Type /FontDescriptor /FontName /Squares /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 1000 /Descent 0 /CapHeight 700 /StemV 80 /FontFile2 10 0 R >>",
                    HandWrittenPdf.Stream(Encoding.Latin1.GetString(CreateTrueTypeProgram(hasCmap: true))),
                    Type3SquareFont(12),
                    HandWrittenPdf.Stream("1000 0 d0 1 0 0 rg 0 0 1 RG 333 w 0 0 1000 1000 re B"),
                ]);

            AssertColor(Pixel(image, 50, 50), fillR, fillG, fillB);
            AssertColor(Pixel(image, 25, 50), strokeR, strokeG, strokeB);
            AssertColor(Pixel(image, 15, 50), strokeR, strokeG, strokeB);
            AssertColor(Pixel(image, 5, 50), 255, 255, 255);
        }
    }

    [Fact]
    public void AnObjectFilledAndStrokedReplacesTheObjectsBeforeItInAKnockoutGroup()
    {
        // In a knockout group, a path filled in red and stroked in blue, each at 0.5, over a green square
        var document = new PdfDocument();
        var form = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { Isolated = true, Knockout = true });
        form.CreateContentBuilder()
            .SetFillRgb(0, 1, 0).Rectangle(0, 0, 100, 100).Fill()
            .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5, StrokeAlpha = 0.5 })
            .SetFillRgb(1, 0, 0).SetStrokeRgb(0, 0, 1).SetLineWidth(10)
            .Rectangle(20, 20, 60, 60).FillAndStroke();
        document.Pages.Add(Size).CreateContentBuilder().DrawForm(form);

        using var image = Render(document);

        AssertColor(Pixel(image, 22, 50), 128, 128, 255);
        AssertColor(Pixel(image, 50, 50), 255, 128, 128);
        AssertColor(Pixel(image, 17, 50), 128, 128, 255);
        AssertColor(Pixel(image, 5, 50), 0, 255, 0);
    }

    [Fact]
    public void ABlendModeOfAFilledAndStrokedPathMixesWithTheBackdrop()
    {
        // On yellow, the cyan stroke multiplied by the backdrop is green, over the magenta fill too, which is red
        using var image = RenderHandWritten(
            "1 1 0 rg 0 0 100 100 re f /G gs 1 0 1 rg 0 1 1 RG 20 w 20 20 60 60 re B",
            "<< /ExtGState << /G << /BM /Multiply >> >> >>");

        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
        AssertColor(Pixel(image, 25, 50), 0, 255, 0);
        AssertColor(Pixel(image, 15, 50), 0, 255, 0);
        AssertColor(Pixel(image, 5, 50), 255, 255, 0);
    }

    [Fact]
    public void AKnockoutPageGroupKnocksOutTheObjectsOfThePage()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder()
            .SetGraphicsState(new PdfExtGState { FillAlpha = 0.5 })
            .SetFillRgb(1, 0, 0).Rectangle(0, 0, 60, 100).Fill()
            .SetFillRgb(0, 0, 1).Rectangle(40, 0, 60, 100).Fill();
        page.Dictionary[PdfNames.Group] = new PdfDictionary
        {
            [PdfNames.S] = PdfName.Create("Transparency"),
            [PdfNames.K] = PdfBoolean.True,
        };

        using var image = Render(document);

        AssertColor(Pixel(image, 20, 50), 255, 128, 128);
        AssertColor(Pixel(image, 50, 50), 128, 128, 255);
    }

    [Fact]
    public void ABlendModeWithASoftMaskMixesWithTheBackdrop()
    {
        // On yellow, cyan multiplied by yellow is green, through a luminosity mask that is white on the left half and
        // black on the right half: the mask is applied after the blend mode (11.6.4.3)
        var document = new PdfDocument();
        var maskGroup = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Rgb });
        maskGroup.CreateContentBuilder().SetFillRgb(1, 1, 1).Rectangle(0, 0, 50, 100).Fill();
        document.Pages.Add(Size).CreateContentBuilder()
            .SetFillRgb(1, 1, 0).Rectangle(0, 0, 100, 100).Fill()
            .SetGraphicsState(new PdfExtGState { BlendMode = PdfBlendMode.Multiply, SoftMask = PdfSoftMask.FromLuminosity(maskGroup) })
            .SetFillRgb(0, 1, 1).Rectangle(0, 0, 100, 100).Fill();

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 0, 255, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, 0);
    }

    [Theory]
    [InlineData("/X Do", "", 0, 255, 0)]
    [InlineData("/X Do", " /Group << /S /Transparency /I true >>", 0, 255, 0)]
    [InlineData("/Nested Do", "", 0, 255, 0)]
    [InlineData("/Own Do", "", 0, 0, 255)]
    [InlineData("/OwnWithoutTheColor Do", "", 255, 255, 255)]
    public void AFormWithoutResourcesUsesTheOnesOfTheContentThatPaintsIt(string content, string entries, int r, int g, int b)
    {
        // The form 5 paints with the graphics state and the form X of the page, green; the form 7 has its own form X, blue
        using var image = RenderHandWritten(
            content,
            "<< /XObject << /X 5 0 R /Nested 6 0 R /Own 7 0 R /OwnWithoutTheColor 9 0 R /Square 8 0 R >> >>",
            objects:
            [
                HandWrittenPdf.Stream("0 1 0 rg /Square Do", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]" + entries),
                HandWrittenPdf.Stream("/X Do", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
                HandWrittenPdf.Stream("0 0 1 rg /X Do", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /X 8 0 R >> >>"),
                HandWrittenPdf.Stream("0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
                HandWrittenPdf.Stream("0 0 1 rg /Square Do", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << >>"),
            ]);

        AssertColor(Pixel(image, 50, 50), r, g, b);
    }

    [Fact]
    public void TheGroupOfASoftMaskWithoutResourcesUsesTheOnesOfTheContentThatSetsIt()
    {
        // Two forms set the same mask, whose group paints the form /M of the content: the left half, then the right half
        const string Mask = "/ExtGState << /G << /SMask 5 0 R >> >>";
        using var image = RenderHandWritten(
            "/A Do /B Do",
            "<< /XObject << /A 7 0 R /B 8 0 R >> >>",
            objects:
            [
                "<< /S /Luminosity /G 6 0 R >>",
                HandWrittenPdf.Stream("/M Do", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>"),
                HandWrittenPdf.Stream("/G gs 1 0 0 rg 0 0 100 100 re f 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /M 9 0 R >> " + Mask + " >>"),
                HandWrittenPdf.Stream("/G gs 0 0 1 rg 0 0 100 100 re f 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /M 10 0 R >> " + Mask + " >>"),
                HandWrittenPdf.Stream("1 g 0 0 50 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
                HandWrittenPdf.Stream("1 g 50 0 50 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            ]);

        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 0, 0, 255);
    }

    [Fact]
    public void AnAppearanceWithoutResourcesUsesTheOnesOfThePage()
    {
        using var image = RenderHandWritten(
            "",
            "<< /XObject << /X 7 0 R >> >>",
            pageEntries: "/Annots [5 0 R]",
            objects:
            [
                "<< /Type /Annot /Subtype /Square /Rect [0 0 100 100] /AP << /N 6 0 R >> >>",
                HandWrittenPdf.Stream("/X Do", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
                HandWrittenPdf.Stream("0 1 0 rg 0 0 100 100 re f", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            ]);

        AssertColor(Pixel(image, 50, 50), 0, 255, 0);
    }

    [Fact]
    public void OptionalContentThatIsOffIsHidden()
    {
        var document = new PdfDocument();
        var group = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfNames.Name] = PdfString.FromText("Hidden") });
        document.Catalog[PdfName.Create("OCProperties")] = new PdfDictionary
        {
            [PdfName.Create("OCGs")] = new PdfArray(group),
            [PdfNames.D] = new PdfDictionary { [PdfName.Create("OFF")] = new PdfArray(group) },
        };
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("/OC /G1 BDC 1 0 0 rg 0 0 50 100 re f EMC 0 0 1 rg 50 0 50 100 re f"u8);
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.Properties] = new PdfDictionary { [PdfName.Create("G1")] = group } };

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 255, 255, 255);
        AssertColor(Pixel(image, 75, 50), 0, 0, 255);
    }

    [Fact]
    public void AVisibilityExpressionSharedByTheOperandsOfOthersIsEvaluatedOnce()
    {
        // Fifteen levels, each with four times the next one: 4^15 paths to the group, but 60 operands
        var objects = new List<string> { "<< /Type /OCG /Name (Off) >>" };
        for (var i = 0; i < 15; i++)
        {
            var operand = i == 14 ? "5 0 R" : string.Create(CultureInfo.InvariantCulture, $"{7 + i} 0 R");
            objects.Add($"[{(i % 2 == 0 ? "/Or" : "/And")} [/Not {operand}] [/Not {operand}] {operand} {operand}]");
        }

        var document = OpenHandWritten(
            "/OC /M BDC 1 0 0 rg 0 0 100 100 re f EMC",
            "<< /Properties << /M << /Type /OCMD /VE 6 0 R >> >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >>",
            objects: [.. objects]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 1000 });

        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
    }

    [Theory]
    [InlineData("[/And 5 0 R 6 0 R]", false)]
    [InlineData("[/And 5 0 R 5 0 R]", true)]
    [InlineData("[/And]", true)]
    [InlineData("[/Or 6 0 R 5 0 R]", true)]
    [InlineData("[/Or 6 0 R 6 0 R]", false)]
    [InlineData("[/Or]", false)]
    [InlineData("[/Not 6 0 R]", true)]
    [InlineData("[/Not 5 0 R 6 0 R]", false)]
    [InlineData("[/Not]", false)]
    [InlineData("[/Or [/Not 5 0 R] [/And 5 0 R [/Not 6 0 R]]]", true)]
    [InlineData("[/And [/Or 5 0 R 6 0 R] [/Not [/Not 6 0 R]]]", false)]
    [InlineData("[/Other 6 0 R]", true)]
    public void VisibilityExpressions(string expression, bool isVisible)
    {
        // The object 5 is on, and the object 6 is off
        using var image = RenderHandWritten(
            "/OC /M BDC 1 0 0 rg 0 0 100 100 re f EMC",
            "<< /Properties << /M << /Type /OCMD /VE " + expression + " >> >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R 6 0 R] /D << /OFF [6 0 R] >> >>",
            objects: ["<< /Type /OCG /Name (On) >>", "<< /Type /OCG /Name (Off) >>"]);

        AssertColor(Pixel(image, 50, 50), 255, isVisible ? 0 : 255, isVisible ? 0 : 255);
    }

    [Theory]
    [InlineData("fill", 1)]
    [InlineData("alpha", 2)]
    [InlineData("multiply", 2)]
    [InlineData("saturation", 32)]
    [InlineData("soft-mask", 15)]
    [InlineData("tiling", 30)]
    [InlineData("shading", 8)]
    [InlineData("image", 8)]
    [InlineData("stencil", 20)]
    [InlineData("knockout", 15)]
    [InlineData("stroke", 1)]
    [InlineData("clip", 1)]
    [InlineData("text", 1)]
    public void ThePixelsOfThePaintingsAreOperationsOfThePage(string construct, int weight)
    {
        // The same painting on the page and on 5 x 5 points of it: 250,000 pixels, and 625
        const int PixelsPerOperation = 4096;
        const double PageScale = 5;
        const int Count = 50;
        const long PagePixels = 100 * 100 * (int)(PageScale * PageScale);
        var minimum = Count * PagePixels * weight / PixelsPerOperation;

        Assert.False(CanRender(isLarge: true, minimum));
        Assert.True(CanRender(isLarge: true, minimum * 100));
        Assert.True(CanRender(isLarge: false, 5000));

        bool CanRender(bool isLarge, long maxOperations)
        {
            var size = isLarge ? 100 : 5;
            var painting = construct switch
            {
                "alpha" => "/Alpha gs 0 0 200 200 re f",
                "multiply" => "/Multiply gs 0 0 200 200 re f",
                "saturation" => "/Saturation gs 0 0 200 200 re f",
                "soft-mask" => "/Mask gs 0 0 200 200 re f",
                "tiling" => "/Pattern cs /Tiling scn 0 0 200 200 re f",
                "shading" => "/Pattern cs /Axial scn 0 0 200 200 re f",
                "image" => "200 0 0 200 0 0 cm BI /W 2 /H 2 /CS /G /BPC 8 ID abcd EI",
                "stencil" => "200 0 0 200 0 0 cm BI /W 2 /H 2 /IM true ID ab EI",
                "knockout" => "/Knockout Do",
                "stroke" => "200 w 0 100 m 200 100 l S",
                "clip" => "100 0 m 0 0 0 200 100 200 c 200 200 200 0 100 0 c W n 0 0 200 200 re f",
                "text" => "BT /F1 300 Tf 0 0 Td (M) Tj ET",
                _ => "0 0 200 200 re f",
            };
            var scale = size / 200d;
            var document = OpenHandWritten(
                string.Create(CultureInfo.InvariantCulture, $"1 0 0 rg {string.Concat(Enumerable.Repeat($"q {scale} 0 0 {scale} 0 0 cm {painting} Q ", Count))}"),
                """
                << /ExtGState << /Alpha << /ca 0.5 >> /Multiply << /BM /Multiply >> /Saturation << /BM /Saturation >> /Mask << /SMask << /Type /Mask /S /Luminosity /G 5 0 R >> >> >>
                /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >> >>
                /Pattern << /Tiling 6 0 R /Axial << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 200 200] /Extend [true true] /Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 0] /C1 [1 0 1] /N 1 >> >> >> >>
                /XObject << /Knockout 7 0 R >> >>
                """,
                objects:
                [
                    HandWrittenPdf.Stream("0.5 g 0 0 200 200 re f", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Group << /S /Transparency /CS /DeviceGray >>"),
                    HandWrittenPdf.Stream("1 0 0 rg 0 0 5 5 re f", " /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>"),
                    HandWrittenPdf.Stream("1 0 0 rg 0 0 200 200 re f", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Group << /S /Transparency /K true >>"),
                ]);
            try
            {
                PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 * PageScale, MaxOperations = maxOperations }).Dispose();
                return true;
            }
            catch (PdfResourceLimitException)
            {
                return false;
            }
        }
    }

    [Theory]
    [InlineData("[0.005 0.005] 0 d 0 0 m 200 200 l S", false)]
    [InlineData("[0.005 0.005] 0 d 0 0 m 100 0 200 100 200 200 c S", false)]
    [InlineData("[0.005 0.005] 0 d 0 0 200 200 re S", false)]
    [InlineData("[7 7] 0 d 0 0 m 200 200 l S", true)]
    [InlineData("[0.005 0.005] 0 d 0 0 m 1 1 l S", true)]
    [InlineData("[0.005 0.005] 0 d 1000 0 m 1000 1000 l S", true)]

    // The canvas cuts the part of the line on the page: the dashes of the rest take no time
    [InlineData("[7 7] 0 d -1000000 -1000000 m 1000000 1000000 l S", true)]
    [InlineData("[3 5] 9000000000000000000000000000000 d 0 0 m 200 200 l S", true)]
    [InlineData("[3 5] -9000000000000000000000000000000 d 0 0 m 200 200 l S", true)]
    public void TheDashesOfTheLinesAreOperationsOfThePage(string line, bool isValid)
    {
        var document = OpenHandWritten(line, "<< >>");
        var options = new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 2000 };
        if (isValid)
        {
            PdfRenderer.RenderPage(document.Pages[0], options).Dispose();
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], options));
        }
    }

    [Theory]
    [InlineData(2, 10_000, true)]
    [InlineData(10, 10_000, false)]
    [InlineData(10, 100_000, true)]
    public void TheClippingPathsAreOperationsOfEachSmallPainting(int clipCount, long maxOperations, bool isValid)
    {
        var clips = string.Concat(Enumerable.Range(0, clipCount).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i} 0 m 0 200 200 200 200 0 c W n ")));
        var document = OpenHandWritten(clips + string.Concat(Enumerable.Repeat("90 90 1 1 re f ", 1000)), "<< >>");
        var options = new PdfRenderOptions { UseSystemFonts = false, MaxOperations = maxOperations };
        if (isValid)
        {
            PdfRenderer.RenderPage(document.Pages[0], options).Dispose();
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], options));
        }
    }

    [Fact]
    public void TheWorkOfAVisibilityExpressionIsChargedToThePage()
    {
        var document = OpenHandWritten(
            "/OC /M BDC 1 0 0 rg 0 0 100 100 re f EMC",
            "<< /Properties << /M << /Type /OCMD /VE [/And " + string.Concat(Enumerable.Repeat("5 0 R ", 2000)) + "] >> >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << >> >>",
            objects: ["<< /Type /OCG /Name (On) >>"]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 5000 });
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 1000 }));
    }

    [Fact]
    public void TheUsagesOfTheGroupsAreAppliedOnceForEachArrayOfGroups()
    {
        // 5000 usage application dictionaries that share an array of 5000 groups: 25 million states to read one by one
        var document = OpenHandWritten(
            "/OC /G BDC 1 0 0 rg 0 0 100 100 re f EMC",
            "<< /Properties << /G 5 0 R >> >>",
            catalogEntries: "/OCProperties << /OCGs 6 0 R /D << /AS 8 0 R >> >>",
            objects:
            [
                "<< /Type /OCG /Name (Off) /Usage << /View << /ViewState /OFF >> >> >>",
                "[" + string.Concat(Enumerable.Repeat("5 0 R ", 5000)) + "]",
                "<< /Event /View /Category [/View] /OCGs 6 0 R >>",
                "[" + string.Concat(Enumerable.Repeat("7 0 R ", 5000)) + "]",
            ]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 20_000 });
        AssertColor(Pixel(image, 50, 50), 255, 255, 255);
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 7000 }));
    }

    [Theory]
    [InlineData("7 0 R 8 0 R", true)]
    [InlineData("8 0 R 7 0 R", false)]
    [InlineData("7 0 R 8 0 R 7 0 R", false)]
    [InlineData("8 0 R 7 0 R 8 0 R", true)]
    [InlineData("7 0 R 9 0 R", false)]
    [InlineData("8 0 R 10 0 R", true)]
    [InlineData("8 0 R 11 0 R", false)]
    public void TheLastUsageApplicationThatGivesAStateToAGroupSetsIt(string applications, bool isVisible)
    {
        // The usage of the group is off for View and on for Zoom at 100%
        using var image = RenderHandWritten(
            "/OC /G BDC 1 0 0 rg 0 0 100 100 re f EMC",
            "<< /Properties << /G 5 0 R >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << /AS [" + applications + "] >> >>",
            objects:
            [
                "<< /Type /OCG /Name (Group) /Usage << /View << /ViewState /OFF >> /Zoom << /min 50 /max 200 >> >> >>",
                "[5 0 R]",
                "<< /Event /View /Category [/View] /OCGs 6 0 R >>",
                "<< /Event /View /Category [/Zoom] /OCGs 6 0 R >>",
                "<< /Event /View /Category [/Print] /OCGs 6 0 R >>",
                "<< /Event /Print /Category [/View] /OCGs 6 0 R >>",
                "<< /Event /View /Category [/Zoom /View] /OCGs 6 0 R >>",
            ]);

        AssertColor(Pixel(image, 50, 50), 255, isVisible ? 0 : 255, isVisible ? 0 : 255);
    }

    [Fact]
    public void AnnotationAppearances()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        var appearance = new PdfStream(new PdfDictionary { [PdfNames.Type] = PdfNames.XObject, [PdfNames.Subtype] = PdfNames.Form, [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 10, 10) });
        appearance.SetData("0 1 0 rg 0 0 10 10 re f"u8);
        PdfDictionary Annotation(double x, int flags) => new()
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Square"),
            [PdfNames.Rect] = PdfArray.FromNumbers(x, 0, x + 50, 100),
            [PdfName.Create("F")] = PdfInteger.Get(flags),
            [PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = document.Objects.Add(appearance) },
        };
        page.Dictionary[PdfNames.Annots] = new PdfArray(document.Objects.Add(Annotation(0, 4)), document.Objects.Add(Annotation(50, 2)));

        using var image = Render(document);
        using var withoutAnnotations = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { RenderAnnotations = false });

        // The appearance is scaled from its bounding box to the rectangle; the hidden annotation is not drawn
        AssertColor(Pixel(image, 25, 50), 0, 255, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255);
        AssertColor(Pixel(withoutAnnotations, 25, 50), 255, 255, 255);
    }

    [Theory]
    [InlineData(0.5, 255, 0, 0)]
    [InlineData(2, 96, 0, 159)]
    public void ExponentialFunctionsOfNegativeInputs(double exponent, int r, int g, int b)
    {
        // t is -0.8 at the pixel 10: 0.64 for an exponent of 2; an exponent that is not an integer is not defined below 0,
        // and gives the color of 0, C0, instead of a color that is not a number (black)
        using var image = RenderHandWritten(
            "/Sh1 sh",
            resources: "<< /Shading << /Sh1 5 0 R >> >>",
            objects: string.Create(CultureInfo.InvariantCulture, $"<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0.5 0 100.5 0] /Domain [-1 1] /Function << /FunctionType 2 /Domain [-1 1] /C0 [1 0 0] /C1 [0 0 1] /N {exponent} >> >>"));

        AssertColor(Pixel(image, 10, 50), r, g, b, tolerance: 4);
        AssertColor(Pixel(image, 99, 50), 0, 0, 255, tolerance: 12);
    }

    [Theory]
    [InlineData("<< /ShadingType 2 /Coords [0 0 100 0] /Domain [0 10]", "[0 10]", 1)]
    [InlineData("<< /ShadingType 3 /Coords [50 50 0 50 50 80] /Domain [-4 -1]", "[-4 -1]", 1)]
    [InlineData("<< /ShadingType 1 /Domain [0 10 0 10] /Matrix [10 0 0 10 0 0]", "[0 10 0 10]", 2)]
    public void AShadingWithAnArrayOfFunctionsIsTheOneOfTheFunctionOfTheirOutputs(string shading, string domain, int inputs)
    {
        // The colors are x/10, 1 - x/10 and the last input: one function of three outputs, then three functions of one
        using var expected = RenderShading("7 0 R");
        using var actual = RenderShading("[8 0 R 9 0 R 10 0 R]");

        Assert.NotEqual(Pixel(expected, 5, 50), Pixel(expected, 60, 50));
        AssertSamePixels(expected, actual);

        Image<Rgba32> RenderShading(string function) => RenderHandWritten("/Sh1 sh", resources: "<< /Shading << /Sh1 6 0 R >> >>", objects: [
            "null",
            $"{shading} /ColorSpace /DeviceRGB /Function {function} >>",
            Calculator($"{{ {(inputs == 1 ? "dup" : "exch dup 3 -1 roll")} 10 div exch abs 10 div dup 1 exch sub 3 -1 roll }}", 3),
            Calculator(inputs == 1 ? "{ abs 10 div }" : "{ pop abs 10 div }", 1),
            Calculator(inputs == 1 ? "{ abs 10 div 1 exch sub }" : "{ pop abs 10 div 1 exch sub }", 1),
            Calculator("{ 10 div }", 1),
        ]);

        string Calculator(string code, int outputs) => HandWrittenPdf.Stream(code, $" /FunctionType 4 /Domain {domain} /Range [{string.Join(' ', Enumerable.Repeat("0 1", outputs))}]");
    }

    [Fact]
    public void AnArrayOfFunctionsClipsTheInputsToTheDomainOfEachFunction()
    {
        // The second function stops at 0.5, the third one starts at 1: the array goes from 0 to 2
        using var cache = new RenderCache(new PdfRenderOptions());
        var function = Rendering.Functions.RenderFunction.Read(new PdfArray(Linear(0, 1), Linear(0, 0.5), Linear(1, 2)), cache);
        var outputs = new double[3];

        function.Evaluate([1.5], outputs);

        Assert.Equal((0d, 2d), function.GetDomain(0));
        Assert.Equal([1, 0.5, 1.5], outputs);

        static PdfDictionary Linear(double start, double end) => new()
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
            [PdfName.Create("Domain")] = PdfArray.FromNumbers(start, end),
            [PdfNames.N] = PdfInteger.Get(1),
        };
    }

    [Fact]
    public void AnArrayOfFunctionsOfDifferentNumbersOfInputsIsInvalid()
    {
        using var cache = new RenderCache(new PdfRenderOptions());
        PdfDictionary Function(params double[] domain) => new() { [PdfName.Create("FunctionType")] = PdfInteger.Get(2), [PdfName.Create("Domain")] = PdfArray.FromNumbers(domain) };

        Assert.Throws<InvalidPdfContentException>(() => Rendering.Functions.RenderFunction.Read(new PdfArray(Function(0, 1), Function(0, 1, 0, 1)), cache));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(12)]
    public void SampledFunctionsInterpolateAllTheirInputs(int inputs)
    {
        // Two samples per input: the output is the first input, then the mean of the inputs
        var samples = new byte[2 << inputs];
        for (var i = 0; i < 1 << inputs; i++)
        {
            samples[2 * i] = (byte)((i & 1) * 255);
            samples[(2 * i) + 1] = (byte)(System.Numerics.BitOperations.PopCount((uint)i) * 20);
        }

        var domain = PdfArray.FromNumbers([.. Enumerable.Repeat(new double[] { 0, 1 }, inputs).SelectMany(pair => pair)]);
        var stream = new PdfStream(new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(0),
            [PdfName.Create("Domain")] = domain,
            [PdfName.Create("Range")] = PdfArray.FromNumbers(0, 1, 0, 255),
            [PdfName.Create("Size")] = PdfArray.FromNumbers([.. Enumerable.Repeat(2d, inputs)]),
            [PdfName.Create("BitsPerSample")] = PdfInteger.Get(8),
        });
        stream.SetData(samples);
        using var cache = new RenderCache(new PdfRenderOptions());
        var function = Rendering.Functions.RenderFunction.Read(stream, cache);

        foreach (var first in new[] { 0, 0.25, 0.5, 1 })
        {
            foreach (var others in new[] { 0, 0.5, 0.75, 1 })
            {
                double[] values = [first, .. Enumerable.Repeat(others, inputs - 1)];
                var outputs = new double[2];
                function.Evaluate(values, outputs);
                Assert.Equal(first, outputs[0], 1e-9);
                Assert.Equal(values.Sum() * 20, outputs[1], 1e-6);
            }
        }
    }

    [Theory]
    [InlineData("{ % inverts the tint\n1 exch sub }")]
    [InlineData("% a comment { before\r{ 1%one\rexch sub% } not the end\r\n}")]
    public void CommentsOfCalculatorFunctionsAreIgnored(string code)
    {
        using var expected = RenderShading("{ 1 exch sub }");
        using var actual = RenderShading(code);

        Assert.NotEqual(Pixel(expected, 5, 50), Pixel(expected, 95, 50));
        AssertSamePixels(expected, actual);

        static Image<Rgba32> RenderShading(string code) => RenderHandWritten(
            "/Sh1 sh",
            resources: "<< /Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 100 0] /Function 5 0 R >> >> >>",
            objects: HandWrittenPdf.Stream(code, " /FunctionType 4 /Domain [0 1] /Range [0 1]"));
    }

    [Theory]
    [InlineData("2 copy add 2 div", "0.75 0.25", 0.5)]
    [InlineData("7 2 idiv 3 sub", "", 0)]
    [InlineData("5 3 mod 4 div", "", 0.5)]
    [InlineData("0.5 neg abs", "", 0.5)]
    [InlineData("1 0 atan 180 div", "", 0.5)]
    [InlineData("0.2 ceiling 0.8 floor sub 0.4 round add 1.5 truncate add 2 div", "", 1)]
    [InlineData("0.7 cvi 0.25 cvr add", "", 0.25)]
    [InlineData("60 cos", "", 0.5)]
    [InlineData("30 sin", "", 0.5)]
    [InlineData("0.25 sqrt", "", 0.5)]
    [InlineData("0.5 2 exp", "", 0.25)]
    [InlineData("1 ln 10 log add 4 div", "", 0.25)]
    [InlineData("1 1 eq 1 2 ne and", "", 1)]
    [InlineData("2 1 gt 2 2 ge and 1 2 lt and 2 2 le and", "", 1)]
    [InlineData("true false or", "", 1)]
    [InlineData("true true xor", "", 0)]
    [InlineData("false not", "", 1)]
    [InlineData("1 3 bitshift 16 div", "", 0.5)]
    [InlineData("0.25 0.5 pop", "", 0.25)]
    [InlineData("0.5 dup mul", "", 0.25)]
    [InlineData("0.25 0.5 exch", "", 0.25)]
    [InlineData("0.25 0.5 0.75 2 index", "", 0.25)]
    [InlineData("0.25 0.5 0.75 3 1 roll", "", 0.5)]
    [InlineData("2 1 gt { 0.25 } { 0.75 } ifelse", "", 0.25)]
    [InlineData("0.5 1 2 gt { unknown } if", "", 0.5)]
    public void CalculatorOperators(string code, string inputs, double expected)
    {
        var program = Rendering.Functions.PostScriptProgram.Parse(Encoding.Latin1.GetBytes($"{{ {inputs} {code} }}"));
        var outputs = new double[1];

        program.Execute([], outputs);

        Assert.Equal(expected, outputs[0], 1e-9);
    }

    [Fact]
    public void CalculatorFunctionsCountTheInstructionsTheyRun()
    {
        var program = Rendering.Functions.PostScriptProgram.Parse("{ 0 gt { 1 2 add } { 1 } ifelse }"u8);

        // 0, gt and ifelse, then one of the two procedures
        Assert.Equal(6, program.Execute([1], new double[1]));
        Assert.Equal(4, program.Execute([-1], new double[1]));
        Assert.Throws<InvalidPdfContentException>(() => Rendering.Functions.PostScriptProgram.Parse("{ unknown }"u8).Execute([1], new double[1]));
    }

    [Theory]
    [InlineData("/Sh1 sh")]
    [InlineData("q 612 0 0 792 0 0 cm /Im1 Do Q")]
    public void TheWorkOfTheFunctionsIsBoundedAndCanceled(string content)
    {
        // A calculator function of 64,000 instructions, for each pixel of a shading or each color of an image. A page
        // that needs all of them would take minutes
        var code = "{ " + string.Concat(Enumerable.Repeat("dup pop ", 32_000)) + "0 }";
        var samples = string.Concat(Enumerable.Range(0, 300 * 300).SelectMany(i => new[] { (char)(i & 255), (char)(i >> 8) }));
        var document = OpenHandWritten(
            content,
            "<< /Shading << /Sh1 << /ShadingType 1 /ColorSpace /DeviceRGB /Matrix [612 0 0 792 0 0] /Function 5 0 R >> >> /XObject << /Im1 6 0 R >> >>",
            pageEntries: "/CropBox [0 0 612 792]",
            objects: [
                HandWrittenPdf.Stream(code, " /FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]"),
                HandWrittenPdf.Stream(samples, " /Type /XObject /Subtype /Image /Width 300 /Height 300 /BitsPerComponent 8 /ColorSpace [/DeviceN [/A /B] /DeviceRGB 5 0 R]"),
            ]);

        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { MaxOperations = 200_000 }));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Assert.Throws<OperationCanceledException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { MaxOperations = long.MaxValue }, cancellation.Token));
    }

    [Theory]
    [InlineData("/DeviceCMYK", 4)]
    [InlineData("[/Separation /Spot /DeviceCMYK 6 0 R]", 1)]
    [InlineData("[/Lab << /WhitePoint [0.9505 1 1.089] >>]", 3)]
    public void AFunctionBasedShadingConvertsTheColorsOfItsFunction(string colorSpace, int components)
    {
        // The colors of a row are converted together: they are those of the same colors painted one by one
        var code = components == 1 ? "{ add 2 div }" : "{ 2 copy" + string.Concat(Enumerable.Repeat(" 2 copy mul", components - 2)) + " }";
        string[] objects =
        [
            HandWrittenPdf.Stream(code, $" /FunctionType 4 /Domain [0 1 0 1] /Range [{string.Join(' ', Enumerable.Repeat("0 1", components))}]"),
            "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 1 0.5 0] /N 1 >>",
        ];
        using var shading = RenderHandWritten("/Sh1 sh", resources: $"<< /Shading << /Sh1 << /ShadingType 1 /ColorSpace {colorSpace} /Matrix [100 0 0 100 0 0] /Function 5 0 R >> >> >>", objects: objects);

        foreach (var (x, y) in new[] { (0, 0), (30, 70), (99, 99), (99, 0) })
        {
            var (u, v) = ((x + 0.5) / 100, (y + 0.5) / 100);
            double[] color = components == 1 ? [(u + v) / 2] : [u, v, .. Enumerable.Repeat(u * v, components - 2)];
            if (components == 4)
            {
                // The program multiplies the two values on top of the stack each time
                color = [u, v, u * v, u * v * v];
            }

            using var solid = RenderHandWritten(string.Create(CultureInfo.InvariantCulture, $"/CS1 cs {string.Join(' ', color.Select(value => value.ToString("F9", CultureInfo.InvariantCulture)))} scn 0 0 100 100 re f"), resources: $"<< /ColorSpace << /CS1 {(colorSpace == "/DeviceCMYK" ? "[/DeviceCMYK]" : colorSpace)} >> >>", objects: objects);
            AssertColor(Pixel(shading, x, y), Pixel(solid, 50, 50).R, Pixel(solid, 50, 50).G, Pixel(solid, 50, 50).B, tolerance: 0);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void TheCacheOfTheIccColorsGivesTheColorsOfTheTransform()
    {
        // More colors than the cache has places, twice: colors that are found, and colors that were replaced
        var transform = IccColorTransform.Create(IccProfile.Cgats001CompatibleCmyk, IccProfile.Srgb);
        var cache = new Rendering.Colors.IccColorCache(transform);
        var source = new byte[4 * 100_000];
        new Random(42).NextBytes(source);
        source.AsSpan(0, 4 * 1000).Clear();
        var expected = new byte[3 * 100_000];
        transform.Convert(source, expected);
        var differences = 0;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < 100_000; i++)
            {
                var color = cache.ToRgb([source[4 * i] / 255.0, source[(4 * i) + 1] / 255.0, source[(4 * i) + 2] / 255.0, source[(4 * i) + 3] / 255.0]);
                if (color != new Rendering.Colors.RgbColor(expected[3 * i] / 255.0, expected[(3 * i) + 1] / 255.0, expected[(3 * i) + 2] / 255.0))
                {
                    differences++;
                }
            }
        }

        Assert.Equal(0, differences);
    }

    [Theory]
    [InlineData("[100 -100 -100 100]")]
    [InlineData("[-100 100 100 -100]")]
    [InlineData("[-100 100 -100 100]")]
    public void ALabColorSpaceWithAReversedRangeHasTheDefaultOne(string range)
    {
        using var image = RenderHandWritten("/CS1 cs 50 60 0 scn 0 0 100 100 re f", resources: $"<< /ColorSpace << /CS1 [/Lab << /WhitePoint [0.95 1 1.09] /Range {range} >>] >> >>");

        AssertColor(Pixel(image, 50, 50), 207, 60, 119, tolerance: 6);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(7)]
    public void OnlyTheLowBitsOfTheFlagsOfAMeshCount(int type)
    {
        using var expected = RenderMesh(type, bitsPerFlag: 8, flagBits: 0);
        using var actual = RenderMesh(type, bitsPerFlag: 8, flagBits: 0xFC);

        Assert.NotEqual(0, CountPixels(expected, 55, 0, 100, 100, pixel => pixel != new Rgba32(255, 255, 255, 255)));
        AssertSamePixels(expected, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(int.MaxValue)]
    public void AMeshWithInvalidBitsPerFlagIsNotPainted(int bitsPerFlag)
    {
        using var image = RenderMesh(type: 4, bitsPerFlag, flagBits: 0);

        Assert.Equal(0, CountPixels(image, pixel => pixel != new Rgba32(255, 255, 255, 255)));
    }

    /// <summary>Renders a mesh of two triangles or patches, the second one continuing the first one at the right of x = 50.</summary>
    private static Image<Rgba32> RenderMesh(int type, int bitsPerFlag, int flagBits)
    {
        var data = new List<byte>();
        if (type == 4)
        {
            data.AddRange([(byte)flagBits, 0, 0, 0, (byte)flagBits, 128, 0, 128, (byte)flagBits, 128, 255, 255, (byte)(flagBits | 1), 255, 128, 0]);
        }
        else
        {
            // The second patch continues the third edge of the first one (flag 2)
            data.Add((byte)flagBits);
            data.AddRange([0, 0, 0, 80, 0, 160, 0, 255, 40, 255, 80, 255, 128, 255, 128, 160, 128, 80, 128, 0, 80, 0, 40, 0]);
            data.AddRange(type == 7 ? [40, 80, 40, 160, 80, 160, 80, 80] : []);
            data.AddRange([0, 80, 160, 255]);
            data.Add((byte)(flagBits | 2));
            data.AddRange([170, 0, 210, 0, 255, 0, 255, 80, 255, 160, 255, 255, 210, 255, 170, 255]);
            data.AddRange(type == 7 ? [170, 160, 170, 80, 210, 80, 210, 160] : []);
            data.AddRange([0, 128]);
        }

        return RenderHandWritten(
            "/Sh1 sh",
            resources: "<< /Shading << /Sh1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encoding.Latin1.GetString([.. data]), $" /ShadingType {type} /ColorSpace /DeviceGray /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag {bitsPerFlag} /Decode [0 100 0 100 0 0.9]"));
    }

    [Fact]
    public void ADefaultColorSpaceThatIsNotSupportedIsTheDeviceColorSpace()
    {
        using var image = RenderHandWritten("1 0 0 rg 0 0 100 100 re f", resources: "<< /ColorSpace << /DefaultRGB [/Unknown] >> >>");

        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
    }

    [Fact]
    public void ImagesOfAnIccBasedColorSpaceWithARangeAreDecodedToTheRange()
    {
        // The default decode array of the image is the range: 255 is 2, the maximum of the components
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        var image = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(2),
            [PdfNames.Height] = PdfInteger.Get(1),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.ColorSpace] = new PdfArray(PdfName.Create("ICCBased"), document.Objects.Add(CreateIccStream(IccProfile.Srgb, 3, PdfArray.FromNumbers(0, 2, 0, 2, 0, 2)))),
        });
        image.SetData([255, 0, 0, 128, 0, 0]);
        page.CreateContentBuilder().AppendRawContent("100 0 0 100 0 0 cm /Im1 Do"u8);
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im1")] = document.Objects.Add(image) } };

        using var rendered = Render(document);

        AssertColor(Pixel(rendered, 25, 50), 255, 0, 0);
        AssertColor(Pixel(rendered, 75, 50), 128, 0, 0);
    }

    [Fact]
    public void OptionalContentSequencesDoNotLeaveTheirContentStream()
    {
        // A form opens a sequence of a hidden group and does not close it: the page after it is drawn. A form whose EMC
        // has no BMC does not end the hidden sequence of the page that paints it
        using var image = RenderHandWritten(
            "/Fm1 Do 1 0 0 rg 0 0 50 100 re f /OC /G BDC /Fm2 Do 0 0 1 rg 50 0 50 100 re f EMC",
            resources: "<< /XObject << /Fm1 6 0 R /Fm2 7 0 R >> /Properties << /G 5 0 R >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >>",
            objects:
            [
                "<< /Type /OCG /Name (Hidden) >>",
                HandWrittenPdf.Stream("/OC /P BDC", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /Properties << /P 5 0 R >> >>"),
                HandWrittenPdf.Stream("EMC EMC", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            ]);

        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255);
    }

    [Fact]
    public void ClipsBeyondTheCoordinatesOfTheCanvasClipToTheirBounds()
    {
        // The clipping paths are beyond 2^24 pixels: the first covers the page, the second is out of it and hides what follows
        using var image = RenderHandWritten(
            "q 100000000 0 0 100000000 0 0 cm -1 -1 2 2 re W n 0.00000001 0 0 0.00000001 0 0 cm 1 0 0 rg 0 0 50 100 re f Q " +
            "q 100000000 0 0 100000000 0 0 cm 1 1 1 1 re W n 0.00000001 0 0 0.00000001 0 0 cm 0 0 1 rg 50 0 50 100 re f Q");

        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255);
    }

    [Theory]
    [InlineData("10 20 60 60 re W n 30 10 50 50 re W n", 30, 20, 70, 60)]
    [InlineData("10 20 60 60 re W n 0 0 100 100 re W n", 10, 20, 70, 80)]
    [InlineData("10 20 60 60 re W* n 20 30 10 10 re W n", 20, 30, 30, 40)]
    [InlineData("10 20 60 60 re W n 80 10 10 50 re W n 10 20 60 60 re W n", 0, 0, 0, 0)]
    [InlineData("q 10 20 60 60 re W n 80 10 10 50 re W n Q 5 5 30 30 re W n", 5, 5, 35, 35)]
    [InlineData("0 1 -1 0 100 0 cm 10 20 60 60 re W n 30 10 50 50 re W n", 40, 30, 80, 70)]
    [InlineData("10 20 m 70 20 l 70 80 l 10 80 l W n 30 10 m 30 60 l 80 60 l 80 10 l 30 10 l h W n", 30, 20, 70, 60)]
    [InlineData("10 20 60 60 re 30 40 20 20 re W* n 30 40 70 70 re W n 0 0 60 100 re W n", 50, 40, 60, 80)]
    public void NestedRectangularClipsClipToTheirIntersection(string clips, int left, int bottom, int right, int top)
    {
        using var image = RenderHandWritten(clips + " 1 0 0 rg -500 -500 1000 1000 re f");

        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                // The last case also shows what is above the hole of its first path
                var isPainted = (x >= left && x < right && y >= bottom && y < top) || (clips.Contains("W* n 30", StringComparison.Ordinal) && x is >= 30 and < 60 && y is >= 60 and < 80);
                AssertColor(Pixel(image, x, y), 255, isPainted ? 0 : 255, isPainted ? 0 : 255, tolerance: 0);
            }
        }
    }

    [Fact]
    public void NestedRectangularClipsAreOneClippingPath()
    {
        // The allocations of a text do not grow with the rectangles that clip it
        long Measure(int count)
        {
            var clips = string.Concat(Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i + 1.3} {i + 1.3} {90 - (2 * i)} {90 - (2 * i)} re W n ")));
            var document = OpenHandWritten(clips + string.Concat(Enumerable.Repeat("30 30 2 2 re f ", 2000)));
            var before = GC.GetAllocatedBytesForCurrentThread();
            PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false }).Dispose();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Measure(1);
        Assert.True(Measure(8) - Measure(1) < 100_000);
    }

    [Fact]
    public void ClipsBeyondTheDepthLimitAfterAnEmptyIntersectionAreNotCombined()
    {
        // Sixteen nested clips, then one out of them: the clip is empty. The glyphs of the text that clips next are stacked
        // on each other, which would take a long time to combine: the intersection with the empty clip is empty without it
        var content = string.Concat(Enumerable.Repeat("-10 -10 m 120 -10 l 110 120 l -20 110 l h W n ", 16)) +
            "200 200 10 10 re W n " +
            "BT /F1 0.3 Tf 7 Tr -0.2 Tc 10 40 Td (" + string.Concat(Enumerable.Repeat("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 160)) + ") Tj ET " +
            "1 0 0 rg 0 0 100 100 re f";
        var document = OpenHandWritten(content, "<< /Font << /F1 5 0 R >> >>", objects: ["<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false }, timeout.Token);

        AssertColor(Pixel(image, 25, 50), 255, 255, 255);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255);
    }

    [Fact]
    public void ClipsBeyondTheDepthLimitChargeTheirIntersectionToThePage()
    {
        // Sixteen nested clips, then text objects that clip with glyphs stacked on each other: each one is intersected with
        // the innermost clip, which collects their segments. The work of the intersections counts in the operations of the page
        var content = string.Concat(Enumerable.Repeat("-10 -10 m 120 -10 l 110 120 l -20 110 l h W n ", 16)) +
            string.Concat(Enumerable.Repeat("BT /F1 40 Tf 7 Tr -20 Tc 10 40 Td (ABCDEFGHIJKLMNOPQRSTUVWXYZ) Tj ET ", 8)) +
            "1 0 0 rg 0 0 100 100 re f";
        var document = OpenHandWritten(content, "<< /Font << /F1 5 0 R >> >>", objects: ["<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 20_000 }));
    }

    [Fact]
    public void LineWidthsBeyondTheCoordinatesOfTheCanvasAreDrawnAsWideAsTheyGo()
    {
        // The width of the line is beyond 2^24: the line covers the page, above and below the segment
        using var image = RenderHandWritten("1 0 0 RG 525162414815.5 w 40 50 m 60 50 l S");

        AssertColor(Pixel(image, 50, 5), 255, 0, 0);
        AssertColor(Pixel(image, 50, 95), 255, 0, 0);
        AssertColor(Pixel(image, 10, 50), 255, 255, 255);
    }

    [Theory]
    [InlineData("1 0 0 RG", 308, 0)]
    [InlineData("1 0 0 RG", 200, 200)]
    [InlineData("/Pattern CS /P0 SCN", 308, 0)]
    [InlineData("/Pattern CS /P0 SCN", 200, 200)]
    [InlineData("/GS0 gs 1 0 0 RG", 200, 200)]
    public void LinesWhoseWidthAndMiterLimitOverflowAreDrawn(string color, int widthZeros, int miterZeros)
    {
        // The half width of the line times its miter limit is not a finite number
        var width = "1" + new string('0', widthZeros);
        var miterLimit = "1" + new string('0', miterZeros);
        using var image = RenderHandWritten(
            $"{color} {width} w {miterLimit} M 40 50 m 60 50 l S",
            "<< /Pattern << /P0 5 0 R >> /ExtGState << /GS0 << /BM /Multiply >> >> >>",
            objects: ["<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Extend [true true] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> >>"]);

        AssertColor(Pixel(image, 50, 5), 255, 0, 0);
        AssertColor(Pixel(image, 50, 95), 255, 0, 0);
        AssertColor(Pixel(image, 10, 50), 255, 255, 255);
    }

    [Fact]
    public void AnnotationOpacityDoesNotApplyToTheAppearanceOfAnAnnotation()
    {
        // /CA 0.5 (12.5.2, table 166): the appearance has its own opacity, on its left half
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects:
            [
                "<< /Type /Annot /Subtype /Square /Rect [0 0 100 100] /CA 0.5 /AP << /N 6 0 R >> >>",
                HandWrittenPdf.Stream("1 0 0 rg 5 0 5 10 re f /GS0 gs 0 0 5 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /ExtGState << /GS0 << /ca 0.5 >> >> >>"),
            ]);

        AssertColor(Pixel(image, 25, 50), 255, 128, 128);
        AssertColor(Pixel(image, 75, 50), 255, 0, 0);
    }

    [Fact]
    public void AnnotationOpacityAppliesToTheGeneratedAppearanceAsAGroup()
    {
        // The two strokes of the drawing cross at the center, which is not darker
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects: ["<< /Type /Annot /Subtype /Ink /Rect [0 0 100 100] /CA 0.5 /C [1 0 0] /BS << /W 20 >> /InkList [[0 50 100 50] [50 0 50 100]] >>"]);

        AssertColor(Pixel(image, 20, 50), 255, 128, 128);
        AssertColor(Pixel(image, 50, 50), 255, 128, 128);
        AssertColor(Pixel(image, 20, 20), 255, 255, 255);
    }

    [Fact]
    public void AnnotationNonStrokingOpacityAppliesToTheFillOfTheGeneratedAppearance()
    {
        // /ca, of PDF 2.0
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects: ["<< /Type /Annot /Subtype /Square /Rect [0 0 100 100] /CA 1 /ca 0.5 /C [0 0 1] /IC [1 0 0] /BS << /W 20 >> >>"]);

        AssertColor(Pixel(image, 50, 50), 255, 128, 128);
        AssertColor(Pixel(image, 15, 50), 0, 0, 255);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("/CA 0.5", 128)]
    [InlineData("/CA 0.25", 191)]
    [InlineData("/CA 1 /ca 0.5", 128)]
    public void AHighlightWithoutAnAppearanceKeepsTheTextDark(string entries, int blue)
    {
        // Yellow multiplied with the black left half of the page stays black, whatever its opacity
        using var image = RenderHandWritten(
            "0 0 50 100 re f",
            pageEntries: "/Annots [5 0 R]",
            objects: ["<< /Type /Annot /Subtype /Highlight /Rect [0 0 100 100] /QuadPoints [0 100 100 100 0 0 100 0] /C [1 1 0] " + entries + " >>"]);

        AssertColor(Pixel(image, 25, 50), 0, 0, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, blue);
    }

    [Fact]
    public void AnnotationAppearancesAreTransparencyGroups()
    {
        // An isolated group: the green multiplied with nothing is green, not the black of green multiplied with the red page
        using var image = RenderHandWritten(
            "1 0 0 rg 0 0 100 100 re f",
            pageEntries: "/Annots [5 0 R]",
            objects:
            [
                "<< /Type /Annot /Subtype /Square /Rect [0 0 50 100] /AP << /N 6 0 R >> >>",
                HandWrittenPdf.Stream("/GS0 gs 0 1 0 rg 0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /I true >> /Resources << /ExtGState << /GS0 << /BM /Multiply >> >> >>"),
            ]);

        AssertColor(Pixel(image, 25, 50), 0, 255, 0);
        AssertColor(Pixel(image, 75, 50), 255, 0, 0);
    }

    [Theory]
    [InlineData(0, 45, 60, 70, 45)]
    [InlineData(16, 70, 45, 45, 70)]
    public void NoRotateAnnotationsAreNotRotatedWithThePage(int flags, int redX, int redY, int whiteX, int whiteY)
    {
        // A rectangle 40 x 10 on a page turned by 90 degrees: tall, or wide from its upper-left corner with NoRotate
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Rotate 90 /Annots [5 0 R]",
            objects:
            [
                string.Create(CultureInfo.InvariantCulture, $"<< /Type /Annot /Subtype /Square /Rect [40 40 80 50] /F {flags} /AP << /N 6 0 R >> >>"),
                HandWrittenPdf.Stream("1 0 0 rg 0 0 40 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 40 10]"),
            ]);

        AssertColor(image.Frames[0][redX, redY], 255, 0, 0);
        AssertColor(image.Frames[0][whiteX, whiteY], 255, 255, 255);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(24)]
    public void TheResolutionIsNotTheZoomOfTheAnnotations(int flags)
    {
        // At 144 dpi, a rectangle of 20 points is 40 pixels, with the NoZoom flag too
        var document = OpenHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects:
            [
                string.Create(CultureInfo.InvariantCulture, $"<< /Type /Annot /Subtype /Square /Rect [0 80 20 100] /F {flags} /AP << /N 6 0 R >> >>"),
                HandWrittenPdf.Stream("1 0 0 rg 0 0 20 20 re f", " /Type /XObject /Subtype /Form /BBox [0 0 20 20]"),
            ]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Dpi = 144 });

        AssertColor(image.Frames[0][10, 10], 255, 0, 0);
        AssertColor(image.Frames[0][38, 38], 255, 0, 0);
        AssertColor(image.Frames[0][42, 42], 255, 255, 255);
    }

    [Theory]
    [InlineData("/Subtype /Line /L [20 50 80 50]")]
    [InlineData("/Subtype /PolyLine /Vertices [20 50 80 50]")]
    [InlineData("/Subtype /Ink /InkList [[20 50 80 50]]")]
    public void TheWidthOfALineIsNotClippedByTheRectangleOfTheAnnotation(string entries)
    {
        // The points are in the rectangle, from 45 to 55, and the line is 30 wide: from 35 to 65
        using var image = RenderHandWritten("", pageEntries: "/Annots [<< /Type /Annot " + entries + " /Rect [20 45 80 55] /C [1 0 0] /BS << /W 30 >> >>]");

        AssertColor(Pixel(image, 50, 38), 255, 0, 0);
        AssertColor(Pixel(image, 50, 62), 255, 0, 0);
        AssertColor(Pixel(image, 50, 30), 255, 255, 255);
        AssertColor(Pixel(image, 50, 70), 255, 255, 255);
    }

    [Theory]
    [InlineData(PdfRenderIntent.View, true, true, false, false)]
    [InlineData(PdfRenderIntent.Export, true, true, false, false)]
    [InlineData(PdfRenderIntent.Print, true, false, true, false)]
    public void TheIntentSelectsTheAnnotations(PdfRenderIntent intent, bool print, bool none, bool printNoView, bool printHidden)
    {
        // Print; no flag; Print and NoView; Print and Hidden
        var document = OpenHandWritten(
            "",
            pageEntries: "/Annots [5 0 R 6 0 R 7 0 R 8 0 R]",
            objects:
            [
                "<< /Type /Annot /Subtype /Square /Rect [0 0 25 100] /F 4 /AP << /N 9 0 R >> >>",
                "<< /Type /Annot /Subtype /Square /Rect [25 0 50 100] /AP << /N 9 0 R >> >>",
                "<< /Type /Annot /Subtype /Square /Rect [50 0 75 100] /F 36 /AP << /N 9 0 R >> >>",
                "<< /Type /Annot /Subtype /Square /Rect [75 0 100 100] /F 6 /AP << /N 9 0 R >> >>",
                HandWrittenPdf.Stream("1 0 0 rg 0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10]"),
            ]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Intent = intent });

        bool[] expected = [print, none, printNoView, printHidden];
        for (var i = 0; i < 4; i++)
        {
            AssertColor(Pixel(image, 12 + (25 * i), 50), 255, expected[i] ? 0 : 255, expected[i] ? 0 : 255);
        }
    }

    [Fact]
    public void AppearancesAreGeneratedForMarkupAnnotations()
    {
        // A square without appearance: its border (/C, /BS) and its interior (/IC); a highlight multiplies its color
        using var image = RenderHandWritten(
            "0 1 1 rg 50 0 50 100 re f",
            pageEntries: "/Annots [5 0 R 6 0 R]",
            objects:
            [
                "<< /Type /Annot /Subtype /Square /Rect [0 0 50 100] /C [0 0 1] /IC [1 0 0] /BS << /W 6 >> >>",
                "<< /Type /Annot /Subtype /Highlight /Rect [50 0 100 50] /C [1 1 0] /QuadPoints [50 50 100 50 50 0 100 0] >>",
            ]);

        AssertColor(Pixel(image, 2, 50), 0, 0, 255);
        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 25), 0, 255, 0);
        AssertColor(Pixel(image, 75, 75), 0, 255, 255);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("/AP << /N 7 0 R >>", "/NeedAppearances true")]
    public void AppearancesAreGeneratedForTextFields(string appearance, string form)
    {
        // A text field without appearance, or whose form asks for new appearances: its value in the default appearance
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            catalogEntries: "/AcroForm << /Fields [5 0 R] /DR << /Font << /Helv 6 0 R >> >> " + form + " >>",
            objects:
            [
                "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (HHHH) /DA (/Helv 40 Tf 1 0 0 rg) /Rect [0 0 100 100] " + appearance + " >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
                HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            ]);

        Assert.True(CountPixels(image, pixel => pixel.R > 200 && pixel.G < 64) > 100);
    }

    [Fact]
    public void AppearancesAreGeneratedForTextFieldsWhoseFontNameHasANullCharacter()
    {
        // The font of the default appearance cannot be a name (it has a null character): the text is drawn in Helvetica
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            catalogEntries: "/AcroForm << /Fields [5 0 R] /DR << /Font << >> >> >>",
            objects: "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (HHHH) /DA (/He\\000lv 40 Tf 1 0 0 rg) /Rect [0 0 100 100] >>");

        Assert.True(CountPixels(image, pixel => pixel.R > 200 && pixel.G < 64) > 100);
    }

    [Theory]
    [InlineData("ClosedArrow", true)]
    [InlineData("Square", true)]
    [InlineData("Circle", true)]
    [InlineData("Diamond", true)]
    [InlineData("RClosedArrow", true)]
    [InlineData("OpenArrow", false)]
    [InlineData("ROpenArrow", false)]
    [InlineData("Butt", false)]
    [InlineData("Slash", false)]
    [InlineData("None", false)]
    public void LineEndingsAreDrawn(string ending, bool isFilled)
    {
        // A horizontal line from (10, 50) to (90, 50), 2 wide: its endings are 10 points; the closed ones are filled in red
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects: "<< /Type /Annot /Subtype /Line /Rect [0 0 100 100] /L [10 50 90 50] /LE [/None /" + ending + "] /C [0 0 1] /IC [1 0 0] /BS << /W 2 >> >>");

        // The line itself, and its other end, which has no ending
        AssertColor(Pixel(image, 50, 50), 0, 0, 255, tolerance: 60);
        AssertColor(Pixel(image, 10, 54), 255, 255, 255);

        var drawn = 0;
        var red = 0;
        for (var x = 78; x <= 100; x++)
        {
            for (var y = 42; y <= 58; y++)
            {
                // The line is blue: red comes from the fill of the ending; outside of the line, anything comes from the ending
                var pixel = Pixel(image, Math.Min(x, 99), y);
                red += pixel.R > 200 && pixel.G < 80 && pixel.B < 80 ? 1 : 0;
                if (y is < 48 or > 52)
                {
                    drawn += pixel.R < 200 || pixel.G < 200 ? 1 : 0;
                }
            }
        }

        Assert.Equal(ending != "None", drawn > 0);
        Assert.Equal(isFilled, red > 0);
    }

    [Fact]
    public void PolylineEndingsAreDrawnAtTheFirstAndLastVertices()
    {
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects: "<< /Type /Annot /Subtype /PolyLine /Rect [0 0 100 100] /Vertices [10 20 50 80 90 20] /LE [/Square /Square] /C [0 0 1] /IC [1 0 0] >>");

        AssertColor(Pixel(image, 10, 20), 255, 0, 0, tolerance: 60);
        AssertColor(Pixel(image, 90, 20), 255, 0, 0, tolerance: 60);
    }

    [Fact]
    public void CombFieldsHaveOneCharacterPerCell()
    {
        // Four cells of 25 points: each character is centered in its cell
        var document = OpenHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            catalogEntries: "/AcroForm << /Fields [5 0 R] /DR << /Font << /Helv 6 0 R >> >> >>",
            objects:
            [
                "<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 16777216 /MaxLen 4 /T (Code) /V (ABCDEF) /DA (/Helv 20 Tf 0 g) /Rect [0 0 100 100] >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            ]);

        var appearance = AppearanceGenerator.Generate(document.Pages[0], document.Pages[0].Annotations[0].Dictionary, new PdfRectangle(0, 0, 100, 100))!;
        var content = Encoding.Latin1.GetString(appearance.GetDecodedData());

        Assert.Contains("1 0 0 1 7.5 44.4 Tm (A) Tj 1 0 0 1 32.5 44.4 Tm (B) Tj 1 0 0 1 57.5 44.4 Tm (C) Tj 1 0 0 1 82.5 44.4 Tm (D) Tj", content, StringComparison.Ordinal);
        Assert.DoesNotContain("(E)", content, StringComparison.Ordinal);
        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        for (var cell = 0; cell < 4; cell++)
        {
            Assert.True(CountPixels(image, cell * 25, 0, (cell + 1) * 25, 100, pixel => pixel.R < 128) > 10, $"cell {cell}");
        }
    }

    [Fact]
    public void RichTextValuesAreDrawnWithTheirStyles()
    {
        var document = OpenHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            catalogEntries: "/AcroForm << /Fields [5 0 R] /DR << /Font << /Helv 6 0 R >> >> >>",
            objects:
            [
                "<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 33558528 /T (Notes) /V (plain) /DA (/Helv 10 Tf 0 g) /DS (font-size:10pt) /Rect [0 0 200 100] /RV ("
                    + "<?xml version=\"1.0\"?><body xmlns=\"http://www.w3.org/1999/xhtml\"><p>Hello <b>bold</b> <span style=\"color:#FF0000;font-style:italic\">red</span></p>"
                    + "<p style=\"font:bold 14pt Times\">Title</p></body>) >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            ]);

        var appearance = AppearanceGenerator.Generate(document.Pages[0], document.Pages[0].Annotations[0].Dictionary, new PdfRectangle(0, 0, 200, 100))!;
        var content = Encoding.Latin1.GetString(appearance.GetDecodedData());
        var fonts = appearance.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!;

        Assert.Equal(["Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Times-Bold"], fonts.Select(entry => ((PdfDictionary)entry.Value).GetName(PdfNames.BaseFont)!.Value));
        Assert.Contains("0 0 0 rg /R0 10 Tf (Hello ) Tj 0 0 0 rg /R1 10 Tf (bold) Tj", content, StringComparison.Ordinal);
        Assert.Contains("1 0 0 rg /R2 10 Tf (red) Tj", content, StringComparison.Ordinal);
        Assert.Contains("/R3 14 Tf (Title) Tj", content, StringComparison.Ordinal);
        Assert.DoesNotContain("(plain)", content, StringComparison.Ordinal);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        Assert.True(CountPixels(image, pixel => pixel.R > 200 && pixel.G < 64) > 5);
    }

    [Fact]
    public void InvalidRichTextValuesAreDrawnAsText()
    {
        var document = OpenHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects: "<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 33554432 /T (Notes) /V (plain) /DA (/Helv 10 Tf 0 g) /Rect [0 0 200 100] /RV (<body><p>unclosed</body>) >>");

        var appearance = AppearanceGenerator.Generate(document.Pages[0], document.Pages[0].Annotations[0].Dictionary, new PdfRectangle(0, 0, 200, 100))!;

        Assert.Contains("(plain) Tj", Encoding.Latin1.GetString(appearance.GetDecodedData()), StringComparison.Ordinal);
    }

    /// <summary>
    /// Full cyan on the page, then magenta over its right half with the overprint parameters of the graphics state /GS0;
    /// then a spot color, Gold (CMYK 0 0.2 1 0 at full tint), over the bottom left quarter, which overprints.
    /// </summary>
    [Theory]
    [InlineData("", "1000 0 0 0 1000 1000 d1 0 0 1000 1000 re f")]
    [InlineData("/OP true /op true /OPM 1", "1000 0 0 0 1000 1000 d1 0 0 1000 1000 re f")]
    [InlineData("/OP true /op true /OPM 1", "1000 0 0 0 1000 1000 d1 q /X Do Q")]
    [InlineData("/OP true /op true /OPM 1", "1000 0 0 0 1000 1000 d1 1000 0 0 1000 0 0 cm BI /W 1 /H 1 /IM true ID \0 EI")]
    [InlineData("/OP true /op true /OPM 1", "1000 0 d0 0 0 1000 1000 re f")]
    public void AType3GlyphPaintsThePlatesAsAPathDoes(string overprint, string procedure)
    {
        // A square of a spot color, as a path and as a glyph, on cyan
        Image<Rgba32> RenderPlate(string square, string plate) => RenderHandWritten(
            "1 0 0 0 k 0 0 100 100 re f /GS0 gs /Spot cs 1 scn " + square,
            "<< /ExtGState << /GS0 << " + overprint + " >> >> /ColorSpace << /Spot [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 1 0] /N 1 >>] >> /Font << /T3 5 0 R >> /XObject << /X 7 0 R >> >>",
            options: new PdfRenderOptions { UseSystemFonts = false, Plate = plate },
            objects: [Type3SquareFont(6), HandWrittenPdf.Stream(procedure), HandWrittenPdf.Stream("0 0 1000 1000 re f", " /Type /XObject /Subtype /Form /BBox [0 0 1000 1000]")]);

        foreach (var plate in (string[])["Cyan", "Gold"])
        {
            using var path = RenderPlate("20 20 60 60 re f", plate);
            using var glyph = RenderPlate("BT /T3 60 Tf 20 20 Td (A) Tj ET", plate);
            AssertSamePixels(path, glyph);
            var expected = plate == "Cyan" && overprint.Length == 0 ? 255 : 0;
            AssertColor(Pixel(glyph, 50, 50), expected, expected, expected);
        }
    }

    private static PdfDocument CreateOverprintDocument(string overprint)
    {
        return OpenHandWritten(
            "1 0 0 0 k 0 0 100 100 re f /GS0 gs 0 1 0 0 k 50 0 50 100 re f /GS1 gs /Spot cs 1 scn 0 0 50 50 re f",
            resources: "<< /ExtGState << /GS0 << " + overprint + " >> /GS1 << /op true >> >> /ColorSpace << /Spot [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 1 0] /N 1 >>] >> >>");
    }

    [Theory]
    [InlineData("", "Cyan", 25, 75, 0)]
    [InlineData("", "Cyan", 75, 75, 255)]
    [InlineData("", "Magenta", 75, 75, 0)]
    [InlineData("/op true", "Cyan", 75, 75, 255)]
    [InlineData("/op true /OPM 1", "Cyan", 75, 75, 0)]
    [InlineData("/OP true /OPM 1", "Cyan", 75, 75, 0)]
    [InlineData("/OP true /op false /OPM 1", "Cyan", 75, 75, 255)]
    [InlineData("", "Gold", 25, 25, 0)]
    [InlineData("", "Gold", 25, 75, 255)]
    [InlineData("", "Cyan", 25, 25, 0)]
    [InlineData("", "Black", 25, 75, 255)]
    public void PlatesAreRenderedWithTheOverprintParameters(string overprint, string plate, int x, int y, int gray)
    {
        // The magenta of the right half does not paint cyan: it erases the cyan plate, unless it overprints with the nonzero
        // overprint mode; the spot color overprints, so the cyan stays under it
        using var image = PdfRenderer.RenderPage(CreateOverprintDocument(overprint).Pages[0], new PdfRenderOptions { UseSystemFonts = false, Plate = plate });

        AssertColor(Pixel(image, x, y), gray, gray, gray);
    }

    [Fact]
    public void OverprintIsSimulated()
    {
        var document = CreateOverprintDocument("/op true /OPM 1");

        #region Pdf_SimulateOverprint
        using var preview = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { SimulateOverprint = true });
        using var cyanPlate = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Plate = "Cyan" });
        #endregion

        // Cyan alone; cyan and magenta overprinted: blue; magenta knocks out without overprint
        AssertColor(Pixel(preview, 25, 75), 0, 255, 255);
        AssertColor(Pixel(preview, 75, 75), 0, 0, 255);
        AssertColor(Pixel(cyanPlate, 75, 75), 0, 0, 0);
        using var knockout = PdfRenderer.RenderPage(CreateOverprintDocument("").Pages[0], new PdfRenderOptions { SimulateOverprint = true, UseSystemFonts = false });
        AssertColor(Pixel(knockout, 75, 75), 255, 0, 255);

        // The gold ink over cyan: both absorb
        var gold = Pixel(preview, 25, 25);
        Assert.True(gold.R < 10 && gold.B < 10 && gold.G > 150, gold.ToString());

        // Without the simulation, the page is composited in RGB: the magenta covers the cyan
        using var screen = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        Assert.True(Pixel(screen, 75, 75).R > 200);
    }

    [Fact]
    public void OverprintSimulationKeepsTheRgbColors()
    {
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().AppendRawContent("0.5 0 0 rg 0 0 50 100 re f 0.2 0.6 0.4 rg 50 0 50 100 re f"u8);

        using var preview = PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { SimulateOverprint = true, UseSystemFonts = false });

        // The inks printed together give the color back: the black is not added to the other inks
        var red = Pixel(preview, 25, 50);
        Assert.True(Math.Abs(red.R - 128) <= 2 && red.G <= 2 && red.B <= 2, red.ToString());
        var other = Pixel(preview, 75, 50);
        Assert.True(Math.Abs(other.R - 51) <= 2 && Math.Abs(other.G - 153) <= 2 && Math.Abs(other.B - 102) <= 2, other.ToString());
    }

    [Fact]
    public void ColorantsAreListed()
    {
        var page = CreateOverprintDocument("/op true").Pages[0];

        #region Pdf_ListColorants
        var colorants = PdfSeparations.GetColorants(page);
        #endregion

        // The CMYK colors ink cyan and magenta only
        Assert.Equal(["Cyan", "Magenta"], colorants.ProcessColorants);
        Assert.Equal(["Gold"], colorants.SpotColorants);
        Assert.Equal(["DeviceCMYK", "Separation"], colorants.ColorSpaces);
        Assert.True(colorants.UsesOverprint);
        Assert.Equal(["Cyan", "Magenta", "Gold"], colorants.Colorants);

        var gray = OpenHandWritten("0.5 g 0 0 10 10 re f /Im Do", resources: "<< /XObject << /Im 5 0 R >> >>", objects: HandWrittenPdf.Stream("\u00FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace [/DeviceN [/Cyan /Varnish] /DeviceCMYK << /FunctionType 2 /Domain [0 1 0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >>]")).Pages[0];
        var grayColorants = PdfSeparations.GetColorants(gray);
        Assert.Equal(["Cyan", "Black"], grayColorants.ProcessColorants);
        Assert.Equal(["Varnish"], grayColorants.SpotColorants);
        Assert.False(grayColorants.UsesOverprint);
    }

    [Fact]
    public void PrintProductionReport()
    {
        var document = OpenHandWritten(
            "0 0 0 1 k 0 0 10 10 re f",
            pageEntries: "/TrimBox [10 10 90 90] /BleedBox [5 5 95 95]",
            catalogEntries: "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (FOGRA39) /RegistryName (http://www.color.org) /OutputCondition (Coated) >>]");
        var page = document.Pages.Add(new PdfSize(100, 100));
        page.Dictionary[PdfName.Create("BleedBox")] = PdfArray.FromNumbers(0, 0, 50, 50);
        page.Dictionary[PdfName.Create("TrimBox")] = PdfArray.FromNumbers(-5, 0, 60, 50);

        #region Pdf_PrintProductionReport
        var report = PdfPrintProductionReport.Create(document);
        #endregion

        var intent = Assert.Single(report.OutputIntents);
        Assert.Equal("GTS_PDFX", intent.Subtype);
        Assert.Equal("FOGRA39", intent.OutputConditionIdentifier);
        Assert.Equal("Coated", intent.OutputCondition);
        Assert.Null(intent.ProfileComponentCount);
        Assert.HasCount(2, report.Pages);
        Assert.Equal(new PdfRectangle(10, 10, 90, 90), report.Pages[0].TrimBox);
        Assert.Equal(new PdfRectangle(5, 5, 95, 95), report.Pages[0].BleedBox);
        Assert.Null(report.Pages[0].ArtBox);
        Assert.Empty(report.Pages[0].Issues);
        Assert.Equal(["Black"], report.Pages[0].Colorants.ProcessColorants);
        Assert.Equal(
            [
                "The trim box [-5 0 60 50] extends outside the media box [0 0 100 100]",
                "The trim box [-5 0 60 50] extends outside the bleed box [0 0 50 50]",
            ],
            report.Pages[1].Issues);
        Assert.Empty(report.SpotColorants);
    }

    [Fact]
    public void ShadingPatternsApplyTheirGraphicsState()
    {
        using var image = RenderHandWritten(
            "/Pattern cs /P1 scn 0 0 100 100 re f",
            resources: "<< /Pattern << /P1 5 0 R >> >>",
            objects: "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> /ExtGState << /ca 0.5 >> >>");

        AssertColor(Pixel(image, 50, 50), 255, 128, 128);
    }

    [Theory]
    [InlineData("Axial", "line")]
    [InlineData("Axial", "rectangle")]
    [InlineData("Axial", "text")]
    [InlineData("Radial", "line")]
    [InlineData("Radial", "text")]
    [InlineData("Tiling", "line")]
    [InlineData("Tiling", "rectangle")]
    [InlineData("Tiling", "text")]
    [InlineData("Stencil", "line")]
    [InlineData("Stencil", "text")]
    public void AStrokeWithAPatternPaintsWhatTheFillOfItsOutlinePaints(string pattern, string shape)
    {
        var (stroke, outline) = shape switch
        {
            "line" => ("16 w 10 60 m 90 60 l S", "10 52 80 16 re f"),
            "rectangle" => ("10 w 25 25 50 50 re S", "20 20 60 60 re 30 30 40 40 re f*"),

            // The glyph is a square of 50 x 50
            _ => ("10 w BT /F1 50 Tf 1 Tr 25 25 Td (A) Tj ET", "20 20 60 60 re 30 30 40 40 re f*"),
        };
        string[] objects =
        [
            "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 10 100 90] /Function 9 0 R /Extend [true true] >> >>",
            "<< /PatternType 2 /Shading << /ShadingType 3 /ColorSpace /DeviceRGB /Coords [30 60 0 50 50 70] /Function 9 0 R /Extend [true true] >> >>",
            HandWrittenPdf.Stream("0 0 1 rg 0 0 12 12 re f 1 0 0 rg 0 0 12 5 re 0 0 4 12 re f", " /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 12 12] /XStep 12 /YStep 12 /Matrix [1 0.2 0 1 3 1] /Resources << >>"),
            HandWrittenPdf.Stream("0 0 6 12 re f", " /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 12 12] /XStep 12 /YStep 12 /Resources << >>"),
            "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>",
            "<< /Type /Font /Subtype /TrueType /BaseFont /Squares /FirstChar 65 /LastChar 65 /Widths [1000] /Encoding /WinAnsiEncoding /FontDescriptor 11 0 R >>",
            "<< /Type /FontDescriptor /FontName /Squares /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 1000 /Descent 0 /CapHeight 700 /StemV 80 /FontFile2 12 0 R >>",
            HandWrittenPdf.Stream(Encoding.Latin1.GetString(CreateTrueTypeProgram(hasCmap: true))),
        ];
        const string Resources = "<< /Pattern << /Axial 5 0 R /Radial 6 0 R /Tiling 7 0 R /Stencil 8 0 R >> /ColorSpace << /Uncolored [/Pattern /DeviceRGB] >> /Font << /F1 10 0 R >> >>";
        var (space, color) = pattern == "Stencil" ? ("/Uncolored", "0 0.5 0 /Stencil") : ("/Pattern", "/" + pattern);

        // The identity, a scale, a rotation, a non-uniform scale and a skew
        foreach (var matrix in (string[])["1 0 0 1 0 0", "2 0 0 2 -40 -70", "0.8 0.6 -0.6 0.8 40 -20", "1.5 0 0 0.5 -20 30", "1 0 0.5 1 -20 0"])
        {
            using var stroked = RenderHandWritten($"{space} CS {color} SCN {matrix} cm {stroke}", Resources, objects: objects);
            using var filled = RenderHandWritten($"{space} cs {color} scn {matrix} cm {outline}", Resources, objects: objects);

            Assert.True(CountPixels(filled, pixel => pixel != new Rgba32(255, 255, 255)) > 300);
            for (var y = 0; y < 100; y++)
            {
                for (var x = 0; x < 100; x++)
                {
                    var expected = Pixel(filled, x, y);
                    AssertColor(Pixel(stroked, x, y), expected.R, expected.G, expected.B, tolerance: 1);
                }
            }
        }
    }

    [Fact]
    public void TheStrokeOfAnUncoloredPatternOverprintsAsAStroke()
    {
        // The cyan of the pattern does not paint the magenta plate, which the overprint of the strokes leaves as it is
        var document = OpenHandWritten(
            "0 1 0 0 k 0 0 100 100 re f /G gs /P cs 1 0 0 0 /P1 scn /P CS 1 0 0 0 /P1 SCN 40 w 0 50 m 100 50 l S",
            "<< /ColorSpace << /P [/Pattern /DeviceCMYK] >> /Pattern << /P1 5 0 R >> /ExtGState << /G << /OP true /op false /OPM 1 >> >> >>",
            objects: HandWrittenPdf.Stream("0 0 10 10 re f", " /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>"));

        using var magenta = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, Plate = "Magenta" });

        AssertColor(Pixel(magenta, 50, 50), 0, 0, 0);
    }

    [Theory]
    [InlineData("50 20 m 50 80 l S")]
    [InlineData("30 30 40 40 re S")]
    public void AStrokedPatternCoversTheWidthOfTheLine(string path)
    {
        using var actual = RenderHandWritten(
            "/Pattern CS /P1 SCN 30 w " + path,
            resources: "<< /Pattern << /P1 5 0 R >> >>",
            objects: "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> >>");
        using var expected = RenderHandWritten("1 0 0 RG 30 w " + path);

        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                Assert.Equal(expected.Frames[0][x, y], actual.Frames[0][x, y]);
            }
        }
    }

    [Fact]
    public void TilingPatternCellsWiderThanTwoStepsAreAllPainted()
    {
        // A cell 30 wide every 10: its band at 25 to 30 is painted at 5 to 10, 15 to 20, ... three steps to the left
        using var image = RenderHandWritten(
            "/Pattern cs /P1 scn 0 0 100 100 re f",
            resources: "<< /Pattern << /P1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream("1 0 0 rg 25 0 5 100 re f", " /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 30 100] /XStep 10 /YStep 100 /Resources << >>"));

        AssertColor(Pixel(image, 7, 50), 255, 0, 0);
        AssertColor(Pixel(image, 2, 50), 255, 255, 255);
        AssertColor(Pixel(image, 17, 50), 255, 0, 0);
        AssertColor(Pixel(image, 12, 50), 255, 255, 255);
    }

    [Theory]
    [InlineData(72, 32767, 32767)]
    [InlineData(300, 32767, 32767)]
    [InlineData(300, -32767, -32767)]
    [InlineData(300, 32767, 60)]
    [InlineData(300, 60, 32767)]
    public void ATilingPatternWithALargeStepIsSharpAndPaintedOnce(int dpi, int xStep, int yStep)
    {
        // Black stripes of 5 every 10, in a cell of 60 x 60 at (20, 20)
        var stripes = string.Concat(Enumerable.Range(0, 6).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i * 10} 0 5 60 re f ")));
        using var image = RenderHandWritten(
            "/Pattern cs /P1 scn 0 0 100 100 re f",
            "<< /Pattern << /P1 5 0 R >> >>",
            options: new PdfRenderOptions { UseSystemFonts = false, Dpi = dpi },
            objects: HandWrittenPdf.Stream(stripes, string.Create(CultureInfo.InvariantCulture, $" /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 60 60] /XStep {xStep} /YStep {yStep} /Matrix [1 0 0 1 20 20] /Resources << >>")));

        for (var y = 2; y < 100; y += 5)
        {
            for (var x = 2; x < 100; x += 5)
            {
                // The small steps repeat the cell
                var isPainted = (Math.Abs(xStep) == 60 || x is > 20 and < 80) && (Math.Abs(yStep) == 60 || y is > 20 and < 80);
                var expected = isPainted && x % 10 < 5 ? 0 : 255;
                AssertColor(Pixel(image, (int)((x + 0.5) * dpi / 72), (int)((y + 0.5) * dpi / 72)), expected, expected, expected, tolerance: 0);
            }
        }
    }

    [Theory]
    [InlineData("1 0 0 1 0 0")]
    [InlineData("0.8 0.6 -0.6 0.8 40 -20")]
    [InlineData("-1 0 0 1 100 5")]
    public void ATilingPatternWithCellsLargerThanAnImageHasTheDetailsOfItsContent(string matrix)
    {
        // Steps of 80, 2667 pixels: the squares of the cells are those of the page painted with the same matrix
        const string Squares = "1 0 0 rg 0 0 40 40 re f 0 0 1 rg 41 41 0.5 0.5 re f 60 10 2 60 re f";
        var options = new PdfRenderOptions { UseSystemFonts = false, Dpi = 2400, Region = new PdfRectangle(30, 30, 50, 50) };
        var copies = string.Concat(from i in Enumerable.Range(-2, 5) from j in Enumerable.Range(-2, 5) select string.Create(CultureInfo.InvariantCulture, $"q 1 0 0 1 {i * 80} {j * 80} cm {Squares} Q "));
        using var expected = RenderHandWritten($"{matrix} cm {copies}", options: options);
        using var actual = RenderHandWritten(
            "/Pattern cs /P1 scn 0 0 100 100 re f",
            "<< /Pattern << /P1 5 0 R >> >>",
            options: options,
            objects: HandWrittenPdf.Stream(Squares, " /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 80 80] /XStep 80 /YStep 80 /Matrix [" + matrix + "] /Resources << >>"));

        var differences = GetPixels(expected).Zip(GetPixels(actual)).Count(pair => Math.Abs(pair.First.R - pair.Second.R) > 8 || Math.Abs(pair.First.B - pair.Second.B) > 8);
        Assert.InRange(differences, 0, matrix.StartsWith("0.8", StringComparison.Ordinal) ? expected.Width * 8 : 0);
        Assert.True(CountPixels(expected, pixel => pixel != new Rgba32(255, 255, 255)) > 1000);
    }

    [Theory]
    [InlineData("/Pattern cs /P1 scn", "1", "/Pattern cs /P1 scn")]
    [InlineData("/Uncolored cs 1 0 0 /P1 scn", "2", "/Uncolored cs 0 0 1 /P1 scn")]
    public void TheCellOfATilingPatternIsRenderedOnceForTheObjectsOfAPage(string color, string paintType, string otherColor)
    {
        // 100 objects, half of each color, and a cell of 1000 operations: they would be 100,000 operations and more
        var content = string.Concat(Enumerable.Range(0, 100).Select(i => string.Create(CultureInfo.InvariantCulture, $"{(i % 2 == 0 ? color : otherColor)} {i % 10 * 10} {i / 10 * 10} 9 9 re f ")));
        var document = OpenHandWritten(
            content,
            "<< /ColorSpace << /Uncolored [/Pattern /DeviceRGB] >> /Pattern << /P1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(string.Concat(Enumerable.Repeat("0 0 5 10 re f ", 500)), " /PatternType 1 /PaintType " + paintType + " /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>"));

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, MaxOperations = 20_000 });

        AssertColor(Pixel(image, 2, 2), paintType == "1" ? 0 : 255, 0, 0);
        AssertColor(Pixel(image, 12, 2), 0, 0, paintType == "1" ? 0 : 255);
        AssertColor(Pixel(image, 7, 2), 255, 255, 255);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" /Group << /S /Transparency /K true >>")]
    public void AFormPaintedManyTimesIsDecodedOnce(string entries)
    {
        // The content of the form is a rectangle and a comment
        long Measure(int length)
        {
            var document = OpenHandWritten(
                string.Concat(Enumerable.Range(0, 100).Select(i => string.Create(CultureInfo.InvariantCulture, $"q 1 0 0 1 {i % 10 * 10} {i / 10 * 10} cm /X Do Q "))),
                "<< /XObject << /X 5 0 R >> >>",
                objects: HandWrittenPdf.Stream("1 0 0 rg 0 0 5 5 re f %" + new string('x', length), " /Type /XObject /Subtype /Form /BBox [0 0 10 10]" + entries));
            var before = GC.GetAllocatedBytesForCurrentThread();
            using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false });
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            AssertColor(Pixel(image, 2, 2), 255, 0, 0);
            AssertColor(Pixel(image, 92, 92), 255, 0, 0);
            AssertColor(Pixel(image, 97, 97), 255, 255, 255);
            return allocated;
        }

        Measure(10);
        Assert.True(Measure(200_000) - Measure(10) < 200_000 * 10);
    }

    [Fact]
    public void TheCacheDropsTheImagesUsedTheLongestAgo()
    {
        // Room for four images of 100 x 100 and the cost of the entries
        using var cache = new RenderCache(new PdfRenderOptions(), maxCachedBytes: (4 * 40_000) + 10_000);
        var streams = Enumerable.Range(0, 16).Select(_ => new PdfStream(new PdfDictionary())).ToArray();
        var decoded = new List<Rendering.Images.DecodedImage>();
        RenderCache.Lease<Rendering.Images.DecodedImage> Rent(int index) => cache.RentImage(streams[index], resources: null, () =>
        {
            var image = new Rendering.Images.DecodedImage(cache.Track(new Image<Rgba32>(100, 100)), isStencil: false, interpolate: false);
            decoded.Add(image);
            return image;
        });

        cache.BeginPage();
        var used = Rent(0);
        for (var i = 1; i < streams.Length; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                using var lease = Rent(i);
                Assert.Same(decoded[^1], lease.Value);
            }

            Assert.HasCount(i + 1, decoded);
            Assert.InRange(cache.CachedBytes, 40_000, 170_000);
        }

        // The image a drawing uses is kept, and dropped once it is not used
        Assert.NotNull(used.Value!.Image.Frames[0]);
        using (var same = Rent(0))
        {
            Assert.Same(used.Value, same.Value);
        }

        used.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoded[1].Image.Clone());
        for (var i = 1; i < 5; i++)
        {
            Rent(i).Dispose();
        }

        Assert.Throws<ObjectDisposedException>(() => decoded[0].Image.Clone());
        Assert.HasCount(20, decoded);
        cache.EndPage();
    }

    [Theory]
    [InlineData(7, 255, 255, 255)]
    [InlineData(4, 0, 0, 255)]
    public void Type3GlyphsClipInTheClippingModes(int mode, int r, int g, int b)
    {
        // The glyph is a square of 40 x 40: the red painted after the text is inside it only; mode 4 also fills it in blue
        using var image = RenderHandWritten(
            string.Create(CultureInfo.InvariantCulture, $"0 0 1 rg BT /T3 40 Tf {mode} Tr 10 10 Td (A) Tj ET 1 0 0 rg 0 0 100 30 re f"),
            resources: "<< /Font << /T3 5 0 R >> >>",
            objects: [Type3SquareFont(6), Type3SquareProcedure]);

        AssertColor(Pixel(image, 30, 20), 255, 0, 0);
        AssertColor(Pixel(image, 70, 20), 255, 255, 255);
        AssertColor(Pixel(image, 30, 40), r, g, b);
    }

    [Theory]
    [InlineData("", 255, 128, 128)]
    [InlineData("/TK false", 255, 64, 64)]
    public void TheGlyphsOfATextKnockOutOneAnother(string textKnockout, int r, int g, int b)
    {
        // Two squares of 40 that overlap by 20, half transparent: their overlap is painted once, unless TK is false
        using var image = RenderHandWritten(
            "/GS0 gs 1 0 0 rg BT /T3 40 Tf -20 Tc 10 10 Td (AA) Tj ET",
            resources: "<< /Font << /T3 5 0 R >> /ExtGState << /GS0 << /ca 0.5 " + textKnockout + " >> >> >>",
            objects: [Type3SquareFont(6), Type3SquareProcedure]);

        AssertColor(Pixel(image, 20, 30), 255, 128, 128);
        AssertColor(Pixel(image, 40, 30), r, g, b);
    }

    [Theory]
    [InlineData(false, 255, 128, 128)]
    [InlineData(true, 128, 0, 128)]
    public void AlphaIsShapeInKnockoutGroups(bool alphaIsShape, int r, int g, int b)
    {
        // In a knockout group, a red of alpha 0.5 over blue: as opacity, the red composited with the white backdrop of the
        // group; as shape, half of the blue knocked out by red
        using var image = RenderHandWritten(
            "/Fm1 Do",
            resources: "<< /XObject << /Fm1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(
                "0 0 1 rg 0 0 100 100 re f /GS0 gs 1 0 0 rg 0 0 50 100 re f",
                " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /K true >> /Resources << /ExtGState << /GS0 << /ca 0.5 /AIS " + (alphaIsShape ? "true" : "false") + " >> >> >>"));

        AssertColor(Pixel(image, 25, 50), r, g, b);
        AssertColor(Pixel(image, 75, 50), 0, 0, 255);
    }

    [Fact]
    public void TheAccentOfASeacGlyphIsPlacedFromTheSideBearingOfTheGlyph()
    {
        // The accent (side bearing 50, from 50 to 200) of a glyph whose side bearing is 20, with adx 150 and ady 120: FreeType
        // moves it by adx - asb + sbx = 120, to 170..320. The base character is a square of 10 at its own side bearing (20).
        const int Seac = 1006;
        (string Name, byte[] Charstring)[] glyphs =
        [
            ("A", Charstring(20, 100, Hsbw, 0, 0, RMoveTo, 10, 0, RLineTo, 0, 10, RLineTo, -10, 0, RLineTo, ClosePath, EndChar)),
            ("acute", Charstring(50, 100, Hsbw, 0, 50, RMoveTo, 100, 50, RLineTo, 50, -30, RLineTo, ClosePath, EndChar)),
            ("Aacute", [.. Charstring(20, 100, Hsbw, 50), 247, 42, 247, 12, .. Charstring(65), 247, 86, .. Charstring(Seac)]),
        ];

        var program = CreateType1Program(glyphs);
        var font = Rendering.Fonts.Type1FontProgram.Read(program, length2: 0);
        using var cache = new RenderCache(new PdfRenderOptions());
        var bounds = font.GetPath("Aacute", cache)!.GetTightBounds();
        Assert.Equal((20, 0, 320, 220), (bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
    }

    // The operators of a Type 1 charstring, for Charstring
    private const int Hsbw = 13 - 139, RMoveTo = 21 - 139, RLineTo = 5 - 139, ClosePath = 9 - 139, CallSubr = 10 - 139, Return = 11 - 139, EndChar = 14 - 139;

    private static byte[] Charstring(params int[] tokens)
    {
        // Numbers from -107 to 107, operators written as their code minus 139, and 1000 + n for the escaped operator 12 n
        var result = new List<byte>();
        foreach (var token in tokens)
        {
            if (token >= 1000)
            {
                result.AddRange([12, (byte)(token - 1000)]);
            }
            else
            {
                result.Add((byte)(token + 139));
            }
        }

        return [.. result];
    }

    private static byte[] Encrypt(byte[] plain, int key)
    {
        var result = new byte[plain.Length];
        var r = key;
        for (var i = 0; i < plain.Length; i++)
        {
            result[i] = (byte)(plain[i] ^ (r >> 8));
            r = (((result[i] + r) * 52845) + 22719) & 0xFFFF;
        }

        return result;
    }

    /// <summary>Creates a Type 1 font whose charstrings are not encrypted, with the glyphs in the order given.</summary>
    private static byte[] CreateType1Program((string Name, byte[] Charstring)[] glyphs, params byte[][][] subroutines)
    {
        var privateText = new List<byte>();
        privateText.AddRange([1, 2, 3, 4]);
        privateText.AddRange(Encoding.Latin1.GetBytes("dup /Private 2 dict dup begin\n/lenIV -1 def\n"));
        foreach (var array in subroutines)
        {
            privateText.AddRange(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"/Subrs {array.Length} array\n")));
            for (var i = 0; i < array.Length; i++)
            {
                privateText.AddRange(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"dup {i} {array[i].Length} RD ")));
                privateText.AddRange(array[i]);
                privateText.AddRange(" NP\n"u8.ToArray());
            }
        }

        privateText.AddRange("2 index /CharStrings 16 dict dup begin\n"u8.ToArray());
        foreach (var (name, charstring) in glyphs)
        {
            privateText.AddRange(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"/{name} {charstring.Length} RD ")));
            privateText.AddRange(charstring);
            privateText.AddRange(" ND\n"u8.ToArray());
        }

        privateText.AddRange("end\nend\nmark currentfile closefile\n"u8.ToArray());
        return [.. "%!PS-AdobeFont-1.0: Test\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n/Encoding StandardEncoding def\ncurrentfile eexec\n"u8.ToArray(), .. Encrypt([.. privateText], 55665)];
    }

    [Fact]
    public void TheFirstSubroutinesOfAType1ProgramAreTheOnesOfItsGlyphs()
    {
        // A program for two resolutions: the second subroutines, for the low one, are empty
        var square = Charstring(30, 0, RLineTo, 0, 30, RLineTo, -30, 0, RLineTo, Return);
        var program = CreateType1Program([("A", Charstring(0, 100, Hsbw, 0, 0, RMoveTo, 0, CallSubr, ClosePath, EndChar))], [square], [Charstring(Return)]);
        using var cache = new RenderCache(new PdfRenderOptions());

        var bounds = Rendering.Fonts.Type1FontProgram.Read(program, length2: 0).GetPath("A", cache)!.GetTightBounds();

        Assert.Equal((30, 30), (bounds.Width, bounds.Height));
    }

    [Fact]
    public void TheLengthsOfAType1ProgramCanBeLargerThanItsData()
    {
        // A PFB segment and a subroutine of 2147483647 bytes: the segment ends with the data, the subroutine is not read
        var program = CreateType1Program([("A", Charstring(0, 100, Hsbw, 0, 0, RMoveTo, 30, 0, RLineTo, 0, 30, RLineTo, ClosePath, EndChar))]);
        var privateIndex = program.AsSpan().IndexOf("eexec\n"u8) + 6;
        var privateText = Rendering.Fonts.Type1FontProgram.Decrypt(program.AsSpan(privateIndex), 55665, skip: 0);
        byte[] data =
        [
            0x80, 1, 0xFF, 0xFF, 0xFF, 0x7F,
            .. program.AsSpan(0, privateIndex),
            .. Encrypt([1, 2, 3, 4, .. "/Subrs 1 array\ndup 0 2147483647 RD "u8, .. privateText.AsSpan(4)], 55665),
        ];
        using var cache = new RenderCache(new PdfRenderOptions());

        var bounds = Rendering.Fonts.Type1FontProgram.Read(data, length2: 0).GetPath("A", cache)!.GetTightBounds();

        Assert.Equal((30, 30), (bounds.Width, bounds.Height));
    }

    [Fact]
    public void AType1GlyphWithoutOutlineIsNotReplacedByNotdef()
    {
        // The space has no outline; the font has no B
        var box = Charstring(0, 100, Hsbw, 0, 0, RMoveTo, 60, 0, RLineTo, 0, 60, RLineTo, -60, 0, RLineTo, ClosePath, EndChar);
        var stream = new PdfStream(new PdfDictionary());
        stream.SetData(CreateType1Program([(".notdef", box), ("space", Charstring(0, 100, Hsbw, EndChar))]));
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var font = RenderFontFactory.Create(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfName.Create("Type1"),
                [PdfNames.Encoding] = PdfName.Create("WinAnsiEncoding"),
                [PdfNames.FontDescriptor] = new PdfDictionary { [PdfNames.FontFile] = stream },
            },
            cache)!;

        Assert.True(font.GetGlyphPath(' ') is null or { IsEmpty: true });
        Assert.Equal(0.06, font.GetGlyphPath('B')!.GetTightBounds().Height, tolerance: 1e-9);
    }

    [Fact]
    public void TheCidsOfACompositeFontWithAType1ProgramAreTheIndexesOfItsGlyphs()
    {
        // The squares of 30, 60 and 90 units, scaled to 1000 units; .notdef, the second one, is exchanged with the first
        static byte[] Square(int side) => Charstring(0, 100, Hsbw, 0, 0, RMoveTo, side, 0, RLineTo, 0, side, RLineTo, -side, 0, RLineTo, ClosePath, EndChar);
        var program = CreateType1Program([("first", Square(30)), (".notdef", Square(60)), ("last", Square(90))]);
        var stream = new PdfStream(new PdfDictionary());
        stream.SetData(program);
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var font = RenderFontFactory.Create(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfName.Create("Type0"),
                [PdfNames.Encoding] = PdfName.Create("Identity-H"),
                [PdfNames.DescendantFonts] = new PdfArray(new PdfDictionary
                {
                    [PdfNames.Subtype] = PdfName.Create("CIDFontType0"),
                    [PdfNames.FontDescriptor] = new PdfDictionary { [PdfNames.FontFile] = stream },
                }),
            },
            cache)!;

        Assert.Equal(0.06, GetHeight(0)!.Value, tolerance: 1e-9);
        Assert.Equal(0.03, GetHeight(1)!.Value, tolerance: 1e-9);
        Assert.Equal(0.09, GetHeight(2)!.Value, tolerance: 1e-9);
        Assert.Null(GetHeight(3));

        double? GetHeight(byte cid) => font.GetGlyphPath(font.Decoder.ReadCode([0, cid]).Code)?.GetTightBounds().Height;
    }

    [Fact]
    public void CompositeFontsWithAnUnreadableType1ProgramAreReplaced()
    {
        // The program has no glyph: the font is replaced, and draws the H of its ToUnicode CMap
        using var image = RenderHandWritten(
            "BT /F1 100 Tf 10 20 Td <0001> Tj ET",
            resources: "<< /Font << /F1 5 0 R >> >>",
            objects:
            [
                "<< /Type /Font /Subtype /Type0 /BaseFont /Test /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode 8 0 R >>",
                "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /Test /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 722 /FontDescriptor 7 0 R >>",
                "<< /Type /FontDescriptor /FontName /Test /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 1000 /Descent 0 /CapHeight 700 /StemV 80 /FontFile 9 0 R >>",
                HandWrittenPdf.Stream(ToUnicodeH),
                HandWrittenPdf.Stream("%!PS-AdobeFont-1.0: Test\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\ncurrentfile eexec\n00000000"),
            ]);

        Assert.True(Pixel(image, 22, 50).R < 64);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(32)]
    public void ACharacterThatATrueTypeFontDoesNotHaveIsNotTheGlyphOfItsCode(int flags)
    {
        // The (3,1) subtable has A only, and the glyphs 32 and 66 are boxes: the codes of the space and of B are not theirs
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var font = CreateTrueTypeFont(CreateTrueTypeProgram(hasCmap: true), flags, cache);

        Assert.Equal(1, font.GetGlyphPath('A')!.Bounds.Height, tolerance: 1e-9);
        Assert.True(font.GetGlyphPath(' ') is null or { IsEmpty: true });
        Assert.Equal(0.3, font.GetGlyphPath('B')!.Bounds.Height, tolerance: 1e-9);
    }

    [Theory]
    [InlineData("<20> <00E4>", true)]
    [InlineData("<20> <0020>", false)]
    [InlineData("<20> <00A0>", false)]
    public void TheCodeOfASpaceCanBeAnotherCharacterOfATrueTypeFont(string mapping, bool isDrawn)
    {
        // A subset without encoding whose first character has the code 32 and the glyph 0
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var toUnicode = new PdfStream(new PdfDictionary());
        toUnicode.SetData(Encoding.ASCII.GetBytes($"begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar {mapping} endbfchar endcmap"));
        var font = CreateTrueTypeFont(CreateTrueTypeProgram(hasCmap: true), flags: 4, cache, encoding: null, toUnicode);

        Assert.Equal(isDrawn, font.GetGlyphPath(' ') is { IsEmpty: false });
    }

    [Theory]
    [InlineData(70, 0.08, 0.08, 0.08)]
    [InlineData(2, 0.08, 0.08, 0.08)]
    [InlineData(0, 0, 0, 0)]
    public void TheSideBearingsPlaceTheGlyphsOfATrueTypeFont(int metricCount, double notdef, double first, double second)
    {
        // The outlines start at 0 and the side bearings are 80; without metrics, the outlines keep their coordinates
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var program = Rendering.Fonts.TrueTypeFontProgram.Read(CreateTrueTypeProgram(hasCmap: true, metricCount: metricCount), cache);

        Assert.Equal(notdef * 1000, program.GetPath(0)!.GetTightBounds().Left, tolerance: 1e-9);
        Assert.Equal(first * 1000, program.GetPath(1)!.GetTightBounds().Left, tolerance: 1e-9);
        Assert.Equal(second * 1000, program.GetPath(2)!.GetTightBounds().Left, tolerance: 1e-9);
    }

    [Fact]
    public void TheCodesOfATrueTypeFontWithoutACmapAreItsGlyphs()
    {
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var font = CreateTrueTypeFont(CreateTrueTypeProgram(hasCmap: false), flags: 4, cache);

        Assert.Equal(0.5, font.GetGlyphPath(' ')!.Bounds.Height, tolerance: 1e-9);
        Assert.Equal(0.5, font.GetGlyphPath('B')!.Bounds.Height, tolerance: 1e-9);
    }

    [Fact]
    public void TheGlyphsOfATrueTypeFontCanBeInAnyOrder()
    {
        // The location of the next glyph is before the one of each glyph: a glyph ends where the next data starts
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var font = CreateTrueTypeFont(CreateTrueTypeProgram(hasCmap: true, isReversed: true), flags: 4, cache);

        Assert.Equal(1, font.GetGlyphPath('A')!.Bounds.Height, tolerance: 1e-9);
        Assert.Equal(0.3, font.GetGlyphPath('B')!.Bounds.Height, tolerance: 1e-9);
    }

    [Fact]
    public void AGlyphNameWithANumberIsTheIdentifierOfAGlyph()
    {
        // B is the glyph 1, a square of 1000, C the glyph 2, of 500, and the font has no glyph 999
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var encoding = new PdfDictionary
        {
            [PdfNames.Differences] = new PdfArray(PdfInteger.Get('B'), PdfName.Create("g1"), PdfName.Create("g2"), PdfName.Create("g999")),
        };
        var font = CreateTrueTypeFont(CreateTrueTypeProgram(hasCmap: true), flags: 32, cache, encoding);

        Assert.Equal(1, font.GetGlyphPath('B')!.Bounds.Height, tolerance: 1e-9);
        Assert.Equal(0.5, font.GetGlyphPath('C')!.Bounds.Height, tolerance: 1e-9);
        Assert.Equal(0.3, font.GetGlyphPath('D')!.Bounds.Height, tolerance: 1e-9);
    }

    [Fact]
    public void TheDataOfTheLastGlyphOfATrueTypeFontCanLackItsPadding()
    {
        // The glyphs end with two bytes of padding: the location of the end of the last one is after the data
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var program = Rendering.Fonts.TrueTypeFontProgram.Read(CreateTrueTypeProgram(hasCmap: true, missingBytes: 2), cache);

        Assert.Equal(1000, program.GetPath(1)!.GetTightBounds().Height, tolerance: 1e-9);
        Assert.Equal(500, program.GetPath(program.GlyphCount - 1)!.GetTightBounds().Height, tolerance: 1e-9);
    }

    [Theory]
    [InlineData("Helvetica", "", 0.278)]
    [InlineData("Times-Roman", "", 0.25)]
    [InlineData("Courier", "", 0.6)]
    [InlineData("Helvetica", "/Widths [500] /FirstChar 65", 0)]
    [InlineData("Helvetica", "/FontDescriptor << /MissingWidth 300 >>", 0.3)]
    public void TheUndefinedCodesOfAStandardFontHaveTheWidthOfItsSpace(string name, string entries, double expected)
    {
        var document = OpenHandWritten("", "<< /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /" + name + " /Encoding /WinAnsiEncoding " + entries + " >> >> >>");
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });

        var font = RenderFontFactory.Create(document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!, cache)!;

        Assert.Equal(expected, font.GetWidth(1), tolerance: 1e-9);
        // The extraction of the text and the redaction place the glyphs with the widths of the decoder
        Assert.Equal(expected, font.Decoder.GetWidth(1), tolerance: 1e-9);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("/FirstChar 65 /LastChar 65 /Widths [1000]", false)]
    public void TheGlyphsOfAFontWithoutWidthsHaveThoseOfTheFontThatReplacesIt(string widths, bool isSecondGlyphNear)
    {
        // The A of the replacement font is a box of 0.25 em, 0.5 em wide
        var builder = new FontBuilder();
        builder.AddGlyph(FontGlyph.Empty(1024));
        builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 256, 768), 'A');
        var face = FontLoader.Load(builder.Build(), new PooledFontEnvironment(FontResourceLimits.Default, 1 << 24))[0];
        using var image = RenderHandWritten(
            "BT /F1 40 Tf 0 0 Td (AA) Tj ET",
            resources: "<< /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Custom /Encoding /WinAnsiEncoding " + widths + " >> >> >>",
            options: new PdfRenderOptions { UseSystemFonts = false, FontResolver = _ => face });

        Assert.True(Pixel(image, 5, 5).R < 64);
        Assert.Equal(isSecondGlyphNear, Pixel(image, 25, 5).R < 64);
        Assert.Equal(!isSecondGlyphNear, Pixel(image, 45, 5).R < 64);
    }

    [Theory]
    [InlineData("Japan1", "Ryumin-Light", "MS Mincho", "MS Gothic")]
    [InlineData("Japan1", "HeiseiMin-W3", "MS Mincho", "MS Gothic")]
    [InlineData("Japan1", "HeiseiKakuGo-W5", "MS Gothic", "MS Mincho")]
    [InlineData("GB1", "STSong-Light", "SimSun", "SimHei")]
    [InlineData("GB1", "SimHei", "SimHei", "SimSun")]
    [InlineData("CNS1", "MSung-Light", "MingLiU", "Microsoft JhengHei")]
    [InlineData("CNS1", "MHei-Medium", "Microsoft JhengHei", "MingLiU")]
    [InlineData("Korea1", "HYSMyeongJo-Medium", "Batang", "Malgun Gothic")]
    [InlineData("KR", "HYGoThic-Medium", "Malgun Gothic", "Batang")]
    [InlineData(null, "SimSun", null, null)]
    public void TheFontsOfACharacterCollectionReplaceItsFonts(string? collection, string name, string? first, string? other)
    {
        var request = new PdfFontRequest(name, standardName: null, isBold: false, isItalic: false, isFixedPitch: false, isSerif: false, isSymbolic: false) { CharacterCollection = collection };

        var families = FontSubstitution.GetFamiliesOfCollection(request).ToArray();

        Assert.Equal(first, families.FirstOrDefault());
        Assert.Equal(other is not null, families.Contains(other));
        Assert.HasCount(families.Length, families.Distinct(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("MS-PGothic", "MS PGothic")]
    [InlineData("MS-Gothic", "MS Gothic")]
    [InlineData("MSPGothic", "MS PGothic")]
    [InlineData("HeiseiKakuGo-W5", "MS Gothic")]
    public void TheFontOfTheNameIsPreferredToTheFontsOfTheCollection(string name, string expected)
    {
        using var directory = TemporaryDirectory.Create();
        foreach (var family in (string[])["MS Gothic", "MS PGothic"])
        {
            var builder = new FontBuilder { FamilyName = family, PostScriptName = family.Replace(' ', '-') };
            builder.AddGlyph(FontGlyph.Empty(1024));
            builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 768), 'A');
            File.WriteAllBytes(directory.GetFullPath(family + ".ttf"), builder.Build());
        }

        var collection = SystemFontCollection.Create([directory.FullPath]);
        var request = new PdfFontRequest(name, standardName: null, isBold: false, isItalic: false, isFixedPitch: false, isSerif: false, isSymbolic: false) { CharacterCollection = "Japan1" };

        Assert.Equal(expected, FontSubstitution.FindFonts(collection, request).First().FamilyName);
    }

    [Fact]
    public void TheLatinLettersOfAJapaneseFontAreNotWidened()
    {
        // The A is 0.5 em wide in the replacement font and 1 em in the document; the width of the B is the one of its CID, 265
        var builder = new FontBuilder();
        builder.AddGlyph(FontGlyph.Empty(1024));
        builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 768), 'A');
        builder.AddGlyph(FontGlyph.Rectangle(1024, 0, 0, 1024, 768), 'B');
        var face = FontLoader.Load(builder.Build(), new PooledFontEnvironment(FontResourceLimits.Default, 1 << 24))[0];
        using var image = RenderHandWritten(
            "BT /F1 40 Tf 0 0 Td (AB) Tj ET",
            resources: "<< /Font << /F1 5 0 R >> >>",
            options: new PdfRenderOptions { UseSystemFonts = false, FontResolver = _ => face },
            objects:
            [
                "<< /Type /Font /Subtype /Type0 /BaseFont /Custom /Encoding /90ms-RKSJ-H /DescendantFonts [6 0 R] >>",
                "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /Custom /CIDSystemInfo << /Registry (Adobe) /Ordering (Japan1) /Supplement 2 >> /DW 1000 /W [265 [500]] >>",
            ]);

        Assert.True(Pixel(image, 10, 5).R < 64);
        Assert.True(Pixel(image, 30, 5).R > 192);
        Assert.True(Pixel(image, 50, 5).R < 64);
        Assert.True(Pixel(image, 70, 5).R > 192);
    }

    private static RenderFont CreateTrueTypeFont(byte[] program, int flags, RenderCache cache, PdfObject? encoding = null, PdfStream? toUnicode = null)
    {
        var stream = new PdfStream(new PdfDictionary());
        stream.SetData(program);
        var font = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("TrueType"),
            [PdfNames.FontDescriptor] = new PdfDictionary { [PdfNames.Flags] = PdfInteger.Get(flags), [PdfNames.FontFile2] = stream },
        };
        if (toUnicode is not null)
        {
            font[PdfNames.ToUnicode] = toUnicode;
        }
        else
        {
            font[PdfNames.Encoding] = encoding ?? PdfName.Create("WinAnsiEncoding");
        }

        return RenderFontFactory.Create(font, cache)!;
    }

    /// <summary>Creates a font of 70 glyphs, squares of 1000 units: the glyph 0 has a side of 300, the glyph 1 (A in the cmap) of 1000, and the others of 500. The data of the glyphs can be in the reverse order of their identifiers. The first glyphs can have an advance width (1000), and all of them a side bearing (80).</summary>
    private static byte[] CreateTrueTypeProgram(bool hasCmap, bool isReversed = false, int metricCount = 0, int missingBytes = 0)
    {
        const int GlyphCount = 70;
        static byte[] Shorts(params int[] values) => [.. values.SelectMany(value => new[] { (byte)(value >> 8), (byte)value })];

        // One contour of four points, whose coordinates are written on two bytes (the flags have the bit of the points on the curve only)
        static byte[] Square(int side) => [.. Shorts(1, 0, 0, side, side, 3, 0), 1, 1, 1, 1, .. Shorts(0, side, 0, -side, 0, 0, side, 0), 0, 0];

        var glyphs = Enumerable.Range(0, GlyphCount).Select(glyph => Square(glyph switch { 0 => 300, 1 => 1000, _ => 500 })).ToArray();
        var tables = new List<(string Tag, byte[] Data)>
        {
            ("glyf", [.. (isReversed ? glyphs.Reverse() : glyphs).SelectMany(glyph => glyph).SkipLast(missingBytes)]),
            ("head", [.. new byte[18], .. Shorts(1000), .. new byte[34]]),
            ("loca", Shorts([.. Enumerable.Range(0, GlyphCount + 1).Select(glyph => (isReversed && glyph < GlyphCount ? GlyphCount - 1 - glyph : glyph) * glyphs[0].Length / 2)])),
            ("maxp", Shorts(0, 1, GlyphCount)),
        };
        if (hasCmap)
        {
            // A subtable of format 6 for the platform 3 and the encoding 1: one character, A, whose glyph is 1
            tables.Add(("cmap", Shorts(0, 1, 3, 1, 0, 12, 6, 12, 0, 'A', 1, 1)));
        }

        if (metricCount > 0)
        {
            tables.Add(("hhea", [.. new byte[34], .. Shorts(metricCount)]));
            tables.Add(("hmtx", Shorts([.. Enumerable.Range(0, GlyphCount).SelectMany(glyph => glyph < metricCount ? new[] { 1000, 80 } : [80])])));
        }

        var directory = new List<byte>(Shorts(0, 1, tables.Count, 0, 0, 0));
        var data = new List<byte>();
        foreach (var (tag, table) in tables)
        {
            directory.AddRange(Encoding.Latin1.GetBytes(tag));
            directory.AddRange(Shorts(0, 0, 0, 12 + (tables.Count * 16) + data.Count, 0, table.Length));
            data.AddRange(table);
        }

        return [.. directory, .. data];
    }

    [Theory]
    [InlineData("dup 65 /box put\ndup 66 /line put")]
    [InlineData("dup 65/box put dup 66/line put")]
    [InlineData("dup 65/box putdup 66/line put")]
    [InlineData("dup\n65\t/box\rput\ndup 8#102 /line put")]
    [InlineData("dup x /box put dup 65/box put dup 66 /line put dup 67 /box")]
    public void TheEncodingOfAType1FontIsReadAsTokens(string entries)
    {
        var program = Rendering.Fonts.Type1FontProgram.Read(Encoding.Latin1.GetBytes("%!PS-AdobeFont-1.0: Test\n/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n" + entries + "\nreadonly def\ncurrentfile eexec\n00000000"), length2: 0);

        var encoding = program.BuiltinEncoding!;
        Assert.Equal("box", encoding[65]);
        Assert.Equal("line", encoding[66]);
        Assert.Equal(2, encoding.Count(name => name is not null));
    }

    [Theory]
    [InlineData(1444, true)]
    [InlineData(361, false)]
    public void ReplacedGlyphsAreFittedToTheWidthsOfTheDocument(int width, bool reachesRight)
    {
        // The H of the replacement font is 722 wide: twice or half that width in the document stretches or narrows it
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Font /Subtype /TrueType /BaseFont /Corporate /FirstChar 72 /LastChar 72 /Widths [{width}] /Encoding /WinAnsiEncoding >>"))
            .Add(5, HandWrittenPdf.Stream("BT /F1 100 Tf 10 20 Td (H) Tj ET"))
            .ToArray();

        using var image = PdfRenderer.RenderPage(PdfDocument.Open(file).Pages[0], new PdfRenderOptions { UseSystemFonts = false });

        var right = Enumerable.Range(0, 200).Where(x => Pixel(image, x, 60).R < 128).DefaultIfEmpty(-1).Max();
        Assert.Equal(reachesRight, right > 120);
        Assert.Equal(!reachesRight, right is > 0 and < 50);
    }

    [Theory]
    [InlineData("Helvetica,Bold")]
    [InlineData("Arial")]
    public void TheGlyphsOfAStandardFontKeepTheirWidths(string name)
    {
        // The document gives a width of 361 to the H, which is 722 wide: the next glyph is closer, the H is not narrowed
        using var image = RenderHandWritten(
            "BT /F1 100 Tf 10 20 Td (H) Tj ET",
            resources: "<< /Font << /F1 << /Type /Font /Subtype /TrueType /BaseFont /" + name + " /FirstChar 72 /LastChar 72 /Widths [361] /Encoding /WinAnsiEncoding >> >> >>");

        Assert.True(Enumerable.Range(0, 100).Where(x => Pixel(image, x, 60).R < 128).Max() > 65);
    }

    [Theory]
    [InlineData("MeziantouBoxes-Regular", "", 2, true)]
    [InlineData("MeziantouBoxes", "", 2, true)]
    [InlineData("MeziantouBoxes-Regular", "/CIDToGIDMap 7 0 R", 1, true)]
    [InlineData("MeziantouBoxes-Regular", "/CIDToGIDMap 7 0 R", 2, false)]
    [InlineData("AnotherFont", "", 2, false)]
    public void TheCidsWithoutTextAreGlyphsOfTheFontTheDocumentNames(string name, string map, int cid, bool isDrawn)
    {
        // The glyph 2 of the font is a rectangle from (128, 0) to (896, 768), on 1024 units; the map gives it to the CID 1
        var face = FontLoader.Load(FontSamples.Boxes().Build(), new PooledFontEnvironment(FontResourceLimits.Default, 1 << 24))[0];
        using var image = RenderHandWritten(
            string.Create(CultureInfo.InvariantCulture, $"BT /F1 100 Tf 0 0 Td <{cid:X4}> Tj ET"),
            resources: "<< /Font << /F1 5 0 R >> >>",
            options: new PdfRenderOptions { UseSystemFonts = false, FontResolver = _ => face },
            objects:
            [
                "<< /Type /Font /Subtype /Type0 /BaseFont /" + name + " /Encoding /Identity-H /DescendantFonts [6 0 R] >>",
                "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /" + name + " /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 " + map + " >>",
                HandWrittenPdf.Stream("\0\0\0\u0002\0\0"),
            ]);

        Assert.Equal(isDrawn, Pixel(image, 50, 40).R < 64);
    }

    [Theory]
    [InlineData("Wingdings-Regular", true)]
    [InlineData("AnotherFont", false)]
    public void TheCodesOfAPictureFontAreThoseOfItsSymbolCmap(string name, bool isDrawn)
    {
        // The code 0x6E is a square of Wingdings, not the letter n of the encoding
        var builder = new FontBuilder { FamilyName = "Wingdings", PostScriptName = "Wingdings-Regular" };
        builder.AddGlyph(FontGlyph.Empty(1024));
        builder.AddGlyph(FontGlyph.Rectangle(1024, 0, 0, 1024, 768), 0xF06E);
        var face = FontLoader.Load(builder.Build(), new PooledFontEnvironment(FontResourceLimits.Default, 1 << 24))[0];
        using var image = RenderHandWritten(
            "BT /F1 100 Tf 0 0 Td (n) Tj ET",
            resources: "<< /Font << /F1 << /Type /Font /Subtype /TrueType /BaseFont /" + name + " /FirstChar 110 /LastChar 110 /Widths [1000] /Encoding /MacRomanEncoding >> >> >>",
            options: new PdfRenderOptions { UseSystemFonts = false, FontResolver = _ => face });

        Assert.Equal(isDrawn, Pixel(image, 50, 40).R < 64);
    }

    [Fact]
    public void ATrueTypeFontWithAChineseNameHasGbkCodes()
    {
        // The name is SimSun in Chinese, in GBK; D6D0 is U+4E2D, 1 em wide, and A has the width of the document
        var builder = new FontBuilder();
        builder.AddGlyph(FontGlyph.Empty(1024));
        builder.AddGlyph(FontGlyph.Rectangle(1024, 0, 0, 1024, 768), 0x4E2D);
        builder.AddGlyph(FontGlyph.Rectangle(512, 0, 0, 512, 256), 'A');
        var face = FontLoader.Load(builder.Build(), new PooledFontEnvironment(FontResourceLimits.Default, 1 << 24))[0];
        var requests = new List<PdfFontRequest>();
        var document = OpenHandWritten(
            "BT /F1 40 Tf 0 0 Td <41D6D041> Tj ET",
            "<< /Font << /F1 << /Type /Font /Subtype /TrueType /BaseFont /#CB#CE#CC#E5,Bold /FirstChar 65 /LastChar 65 /Widths [500] /Encoding /WinAnsiEncoding >> >> >>");

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { UseSystemFonts = false, FontResolver = request => { requests.Add(request); return face; } });

        Assert.Equal("SimSun", Assert.Single(requests).Name);
        Assert.Equal("A\u4E2DA", document.Pages[0].ExtractText());
        Assert.True(Pixel(image, 10, 5).R < 64);
        Assert.True(Pixel(image, 10, 20).R > 192);
        Assert.True(Pixel(image, 40, 20).R < 64);
        Assert.True(Pixel(image, 70, 5).R < 64);
        Assert.True(Pixel(image, 70, 20).R > 192);
        Assert.True(Pixel(image, 90, 5).R > 192);
    }

    [Theory]
    [InlineData("", "", 255)]
    [InlineData("/SMask 8 0 R", "", 0)]
    [InlineData("/SMask 8 0 R", "/Group << /S /Transparency /K true >>", 0)]
    public void TheSoftMaskOfAnImageReplacesTheOneOfTheGraphicsState(string imageMask, string group, int green)
    {
        // The mask of the graphics state hides everything: its group paints nothing
        using var image = RenderHandWritten(
            "/G gs 100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /ExtGState << /G << /SMask 5 0 R >> >> /XObject << /Im1 7 0 R >> >>",
            pageEntries: group,
            objects:
            [
                "<< /S /Luminosity /G 6 0 R >>",
                HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>"),
                HandWrittenPdf.Stream("\u00FF\0\0", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceRGB " + imageMask),
                HandWrittenPdf.Stream("\u00FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray"),
            ]);

        AssertColor(Pixel(image, 50, 50), 255, green, green);
    }

    [Theory]
    [InlineData("/Subtype /Line /L [10 50 90 50]")]
    [InlineData("/Subtype /PolyLine /Vertices [10 50 50 50 90 50]")]
    [InlineData("/Subtype /Ink /InkList [[10 50 50 50 90 50]]")]
    public void AGeneratedAppearanceIsNotClippedByAWrongRectangle(string entries)
    {
        using var image = RenderHandWritten(
            "",
            pageEntries: "/Annots [5 0 R]",
            objects: "<< /Type /Annot " + entries + " /Rect [0 0 20 20] /C [1 0 0] /BS << /W 10 >> >>");

        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
        AssertColor(Pixel(image, 80, 47), 255, 0, 0);
        AssertColor(Pixel(image, 50, 70), 255, 255, 255);
    }

    [Fact]
    public void TheIndexedColorSpaceOfAJpeg2000ImageReplacesThePaletteOfTheFile()
    {
        static byte[] Box(string type, params byte[] content) => [0, 0, (byte)((content.Length + 8) >> 8), (byte)(content.Length + 8), .. Encoding.Latin1.GetBytes(type), .. content];

        // The samples are the indexes 0 and 1: green and blue in the palette of the file, red and white in the one of the document
        using var source = Image.ImportPixelData<Gray8>([new Gray8(0), new Gray8(1)], 2, 1);
        using var gray = new MemoryStream();
        source.Save(gray, new Imaging.Formats.Jpeg2000Encoder());
        var codestream = Rendering.Images.Jpeg2000Boxes.GetCodestream(gray.ToArray())!;
        byte[] jpx =
        [
            .. Box("jP  ", 0x0D, 0x0A, 0x87, 0x0A),
            .. Box("ftyp", [.. "jp2 "u8, 0, 0, 0, 0, .. "jp2 "u8]),
            .. Box("jp2h",
            [
                .. Box("ihdr", 0, 0, 0, 1, 0, 0, 0, 2, 0, 1, 7, 7, 0, 0),
                .. Box("colr", 1, 0, 0, 0, 0, 0, 16),
                .. Box("pclr", 0, 2, 3, 7, 7, 7, 0, 255, 0, 0, 0, 255),
                .. Box("cmap", 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 2),
            ]),
            .. Box("jp2c", codestream),
        ];

        using var ownPalette = RenderJpx("");
        AssertColor(Pixel(ownPalette, 25, 50), 0, 255, 0);
        AssertColor(Pixel(ownPalette, 75, 50), 0, 0, 255);

        using var documentPalette = RenderJpx("/ColorSpace [/Indexed /DeviceRGB 1 <FF0000FFFFFF>]");
        AssertColor(Pixel(documentPalette, 25, 50), 255, 0, 0);
        AssertColor(Pixel(documentPalette, 75, 50), 255, 255, 255);

        Image<Rgba32> RenderJpx(string colorSpace) => RenderHandWritten(
            "100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encoding.Latin1.GetString(jpx), " /Type /XObject /Subtype /Image /Width 2 /Height 1 /Filter /JPXDecode " + colorSpace));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("/W2 [1 [-2000 500 880]]", true)]
    public void VerticalTextUsesTheVerticalMetricsOfTheCids(string metrics, bool lowered)
    {
        // Two H in vertical writing, 20 points: the second is 1 em below the first by default, 2 with a w1y of -2000
        using var image = RenderHandWritten(
            "BT /F1 20 Tf 50 90 Td <00010001> Tj ET",
            resources: "<< /Font << /F1 5 0 R >> >>",
            objects:
            [
                "<< /Type /Font /Subtype /Type0 /BaseFont /Arial /Encoding /Identity-V /DescendantFonts [6 0 R] /ToUnicode 7 0 R >>",
                "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Arial /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " + metrics + " >>",
                HandWrittenPdf.Stream(ToUnicodeH),
            ]);

        Assert.Equal(lowered, CountPixels(image, 40, 35, 55, 45, pixel => pixel.R < 128) > 5);
        Assert.Equal(!lowered, CountPixels(image, 40, 55, 55, 65, pixel => pixel.R < 128) > 5);
    }

    [Fact]
    public void TheMatteOfASoftMaskIsRemovedFromTheColors()
    {
        // Red at an alpha of 0.5, premultiplied with the black matte: (128, 0, 0) in the image, red at half opacity once drawn
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        var mask = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(2),
            [PdfNames.Height] = PdfInteger.Get(1),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.ColorSpace] = PdfName.Create("DeviceGray"),
            [PdfName.Create("Matte")] = PdfArray.FromNumbers(0, 0, 0),
        });
        mask.SetData([128, 255]);
        var image = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(2),
            [PdfNames.Height] = PdfInteger.Get(1),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.ColorSpace] = PdfName.Create("DeviceRGB"),
            [PdfNames.SMask] = document.Objects.Add(mask),
        });
        image.SetData([128, 0, 0, 0, 0, 255]);
        page.CreateContentBuilder().AppendRawContent("100 0 0 100 0 0 cm /Im1 Do"u8);
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im1")] = document.Objects.Add(image) } };

        using var rendered = Render(document);

        AssertColor(Pixel(rendered, 25, 50), 255, 128, 128, tolerance: 3);
        AssertColor(Pixel(rendered, 75, 50), 0, 0, 255);
    }

    public static TheoryData<int, int, bool, bool> RgbSampleCases
    {
        get
        {
            var data = new TheoryData<int, int, bool, bool>();
            for (var bitsPerComponent = 1; bitsPerComponent <= 8; bitsPerComponent++)
            {
                for (var decode = 0; decode < 3; decode++)
                {
                    foreach (var colorKey in new[] { false, true })
                    {
                        foreach (var truncated in new[] { false, true })
                        {
                            data.Add(bitsPerComponent, decode, colorKey, truncated);
                        }
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(RgbSampleCases))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void TheColorsOfTheSamplesAreThoseOfTheConversionPerPixel(int bitsPerComponent, int decode, bool colorKey, bool truncated)
    {
        // The colors that repeat are converted once: the pixels are those of a conversion for each of them. A part of the
        // rows has many colors, more than the table of the colors keeps, and the other rows have a few ones.
        const int Width = 211;
        const int Height = 100;
        var maxValue = (1 << bitsPerComponent) - 1;
        double[] whitePoint = [0.9642, 1, 0.8249];
        Rendering.Colors.RenderColorSpace[] spaces =
        [
            Rendering.Colors.RenderColorSpace.Cmyk,
            new Rendering.Colors.CalRgbSpace(new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(whitePoint), [PdfName.Create("Gamma")] = PdfArray.FromNumbers(1, 1.8, 2.2) }),
            new Rendering.Colors.LabSpace(new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(whitePoint) }),
        ];
        foreach (var colorSpace in spaces)
        {
            var components = colorSpace.ComponentCount;
            var rowBytes = ((Width * components * bitsPerComponent) + 7) / 8;
            var samples = new byte[rowBytes * Height];
            var random = new Random(bitsPerComponent);
            random.NextBytes(samples);
            samples.AsSpan(rowBytes * Height / 4, rowBytes * Height / 2).Fill(samples[0]);
            if (truncated)
            {
                samples = samples[..((rowBytes * Height * 4 / 5) + 1)];
            }

            var decodeArray = colorSpace.GetDefaultDecode(bitsPerComponent);
            if (decode is not 0)
            {
                for (var i = 0; i < components; i++)
                {
                    var (low, high) = (decodeArray[2 * i], decodeArray[(2 * i) + 1]);
                    (decodeArray[2 * i], decodeArray[(2 * i) + 1]) = decode is 1 ? (high, low) : (low + ((high - low) * 0.2), high * 1.5);
                }
            }

            var dictionary = new PdfDictionary();
            double[] ranges = [0, maxValue / 2, 0.5, maxValue, 0, maxValue - 0.5, 0, maxValue];
            if (colorKey)
            {
                dictionary[PdfNames.Mask] = PdfArray.FromNumbers(ranges.AsSpan(0, components * 2));
            }

            using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
            var actual = GetPixels(Rendering.Images.PdfImageDecoder.DecodeSamples(samples, dictionary, colorSpace, decodeArray, Width, Height, bitsPerComponent, cache).Image);

            var values = new double[components];
            for (var i = 0; i < actual.Length; i++)
            {
                var isKeyed = colorKey;
                for (var component = 0; component < components; component++)
                {
                    var bit = ((long)(i / Width) * rowBytes * 8) + (((i % Width * components) + component) * bitsPerComponent);
                    var sample = bit / 8 < samples.Length ? (samples[bit / 8] >> (8 - bitsPerComponent - (int)(bit % 8))) & maxValue : 0;
                    values[component] = decodeArray[2 * component] + (sample * (decodeArray[(2 * component) + 1] - decodeArray[2 * component]) / maxValue);
                    isKeyed = isKeyed && sample >= ranges[2 * component] && sample <= ranges[(2 * component) + 1];
                }

                var color = colorSpace.ToRgb(values);
                var expected = new Rgba32(Rendering.Colors.RenderColorSpace.ToByte(color.R), Rendering.Colors.RenderColorSpace.ToByte(color.G), Rendering.Colors.RenderColorSpace.ToByte(color.B), isKeyed ? (byte)0 : (byte)255);
                Assert.True(expected == actual[i], $"{colorSpace.GetType().Name}, pixel {i}: {actual[i]} instead of {expected}");
            }
        }
    }

    [Fact]
    public void TheColorsThatRepeatInAnImageAreConvertedOnce()
    {
        // 256 x 256 pixels of 8 colors
        var samples = new byte[256 * 256 * 3];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)((((i / 3) * 5 % 8) * 31) + (i % 3));
        }

        var colorSpace = new ConvertedAsDeviceRgbSpace();
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        Rendering.Images.PdfImageDecoder.DecodeSamples(samples, new PdfDictionary(), colorSpace, [0, 1, 0, 1, 0, 1], 256, 256, 8, cache);

        Assert.InRange(colorSpace.ConversionCount, 8, 64);
    }

    [Theory]
    [MemberData(nameof(RgbSampleCases))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void DeviceRgbSamplesGiveThePixelsOfTheConversionPerPixel(int bitsPerComponent, int decode, bool colorKey, bool truncated)
    {
        // DeviceRGB images of up to 8 bits per component are decoded with tables: a color space that converts as DeviceRGB
        // does, but is not DeviceRGB, takes the conversion per pixel. 37 pixels make rows that end inside a byte, and 40 rows
        // more than two batches of 16 rows.
        const int Width = 37;
        const int Height = 40;
        var maxValue = (1 << bitsPerComponent) - 1;
        var rowBytes = ((Width * 3 * bitsPerComponent) + 7) / 8;
        var samples = new byte[rowBytes * Height];
        new Random(bitsPerComponent).NextBytes(samples);
        if (truncated)
        {
            // The data ends in the middle of a row: the missing samples are 0
            samples = samples[..((rowBytes * Height * 3 / 5) + 1)];
        }

        double[] decodeArray = decode switch
        {
            0 => [0, 1, 0, 1, 0, 1],
            1 => [1, 0, 1, 0, 1, 0],
            _ => [0.2, 0.7, -0.5, 1.5, 0.9, 0.1],
        };
        var dictionary = new PdfDictionary();
        if (colorKey)
        {
            // Ranges that key a part of the pixels, one with fractions, and the samples 0 of the missing data
            dictionary[PdfNames.Mask] = PdfArray.FromNumbers(0, maxValue / 2, 0.5, maxValue, 0, maxValue - 0.5);
        }

        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var actual = Rendering.Images.PdfImageDecoder.DecodeSamples(samples, dictionary, Rendering.Colors.RenderColorSpace.Rgb, decodeArray, Width, Height, bitsPerComponent, cache);
        var expected = Rendering.Images.PdfImageDecoder.DecodeSamples(samples, dictionary, new ConvertedAsDeviceRgbSpace(), decodeArray, Width, Height, bitsPerComponent, cache);

        AssertSamePixels(expected.Image, actual.Image);
        if (colorKey)
        {
            Assert.Contains(GetPixels(actual.Image), pixel => pixel.A == 0);
            Assert.Contains(GetPixels(actual.Image), pixel => pixel.A == 255);
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(16, false)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void MaskSamplesAreDecodedWithTheirDecodeArray(int bitsPerComponent, bool stencil)
    {
        // A mask of 37 x 5 samples, with the default decode array, an inverted one and one out of the range: the data ends
        // in the last row, whose missing samples are 0
        const int Width = 37;
        const int Height = 5;
        var maxValue = (1 << bitsPerComponent) - 1;
        var rowBytes = ((Width * bitsPerComponent) + 7) / 8;
        var samples = new byte[(rowBytes * Height) - 3];
        new Random(bitsPerComponent).NextBytes(samples);
        foreach (var (low, high) in new[] { (0.0, 1.0), (1.0, 0.0), (-0.2, 1.3) })
        {
            var mask = new PdfStream(new PdfDictionary
            {
                [PdfNames.Width] = PdfInteger.Get(Width),
                [PdfNames.Height] = PdfInteger.Get(Height),
                [PdfNames.BitsPerComponent] = PdfInteger.Get(bitsPerComponent),
                [PdfNames.Decode] = PdfArray.FromNumbers(low, high),
            });
            mask.SetData(samples);

            using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
            var values = Rendering.Images.PdfImageDecoder.DecodeMaskSamples(mask, cache, Width, Height, stencil);

            Assert.NotNull(values);
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var bit = (y * rowBytes * 8L) + ((long)x * bitsPerComponent);
                    // A sample whose bytes are not all in the data is 0
                    var sample = 0;
                    for (var i = 0; i < bitsPerComponent && ((bit + bitsPerComponent - 1) >> 3) < samples.Length; i++)
                    {
                        sample = (sample << 1) | ((samples[(bit + i) >> 3] >> (7 - (int)((bit + i) & 7))) & 1);
                    }

                    var decoded = low + (sample * (high - low) / maxValue);
                    var expected = stencil ? (decoded < 0.5 ? (byte)255 : (byte)0) : Rendering.Colors.RenderColorSpace.ToByte(decoded);
                    Assert.Equal(expected, values[(y * Width) + x]);
                }
            }
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0.25, 0.75)]
    public void JpegSoftMasksAreDecodedWithTheirDecodeArray(double low, double high)
    {
        using var source = new Image<Gray8>(64, 8);
        source.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = new Gray8((byte)((x * 4) + y));
                }
            }
        });
        using var jpeg = new MemoryStream();
        source.Save(jpeg, new Imaging.Formats.JpegEncoder());
        using var decodedJpeg = Image.Load<Gray8>(jpeg.ToArray());
        var gray = new Gray8[64 * 8];
        decodedJpeg.Frames[0].CopyPixelDataTo(gray);
        var mask = new PdfStream(new PdfDictionary
        {
            [PdfNames.Width] = PdfInteger.Get(64),
            [PdfNames.Height] = PdfInteger.Get(8),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.ColorSpace] = PdfName.Create("DeviceGray"),
            [PdfNames.Decode] = PdfArray.FromNumbers(low, high),
        });
        mask.SetEncodedData(jpeg.ToArray(), PdfNames.DCTDecode);

        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var values = Rendering.Images.PdfImageDecoder.DecodeMaskSamples(mask, cache, 64, 8, stencil: false);

        Assert.Equal(gray.Select(pixel => Rendering.Colors.RenderColorSpace.ToByte(low + (pixel.Value * (high - low) / 255))), values!);
    }

    [Theory]
    [InlineData(null, 128, 0, 0)]
    [InlineData(0, 128, 0, 0)]
    [InlineData(1, 191, 128, 128)]
    [InlineData(2, 255, 128, 128)]
    public void TheOpacityOfJpeg2000ImagesFollowsSMaskInData(int? smaskInData, int r, int g, int b)
    {
        // A JPEG 2000 image with an opacity channel: (128, 0, 0) at an alpha of 0.5, which is red premultiplied by it
        using var source = Image.ImportPixelData<Rgba32>([new Rgba32(128, 0, 0, 128), new Rgba32(0, 0, 255, 255)], 2, 1);
        using var jpx = new MemoryStream();
        source.Save(jpx, new Imaging.Formats.Jpeg2000Encoder());
        var entry = smaskInData is { } value ? string.Create(CultureInfo.InvariantCulture, $" /SMaskInData {value}") : "";

        using var rendered = RenderHandWritten(
            "100 0 0 100 0 0 cm /Im1 Do",
            resources: "<< /XObject << /Im1 5 0 R >> >>",
            objects: HandWrittenPdf.Stream(Encoding.Latin1.GetString(jpx.ToArray()), " /Type /XObject /Subtype /Image /Width 2 /Height 1 /Filter /JPXDecode" + entry));

        AssertColor(Pixel(rendered, 25, 50), r, g, b, tolerance: 3);
        AssertColor(Pixel(rendered, 75, 50), 0, 0, 255);
    }

    [Fact]
    public void RenderingCanBeCanceled()
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.Throws<OperationCanceledException>(() => PdfRenderer.RenderPage(document.Pages[0], options: null, canceled.Token));
        using var target = new Image<Rgba32>(100, 100);
        Assert.Throws<OperationCanceledException>(() => PdfRenderer.RenderPage(document.Pages[0], target, options: null, canceled.Token));
    }

    [Fact]
    public void RenderingIsCanceledWhileThePageIsDrawn()
    {
        // The token is canceled when the font of the second text is resolved: the rendering stops at the next operator
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /TrueType /BaseFont /Corporate-Sans /FirstChar 72 /LastChar 72 /Widths [722] /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 10 Tf 10 20 Td (H) Tj ET 1 0 0 rg 0 0 100 100 re f"))
            .ToArray();
        using var cancellation = new CancellationTokenSource();
        var options = new PdfRenderOptions
        {
            UseSystemFonts = false,
            FontResolver = _ =>
            {
                cancellation.Cancel();
                return null;
            },
        };

        Assert.Throws<OperationCanceledException>(() => PdfRenderer.RenderPage(PdfDocument.Open(file).Pages[0], options, cancellation.Token));
    }

    [Fact]
    public void RenderARegionOfAPage()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(50, 50, 10, 10).Fill();

        #region PdfRendering_RenderRegion
        // The square of 50 x 50 points at (50, 50) of the page, as an image 100 pixels wide
        var options = new PdfRenderOptions
        {
            Region = new PdfRectangle(50, 50, 100, 100),
            Width = 100,
        };
        using var image = page.Render(options);
        #endregion

        Assert.Equal(100, image.Width);
        Assert.Equal(100, image.Height);
        Assert.Equal(new Size(100, 100), PdfRenderer.GetImageSize(page, options));
        AssertColor(Pixel(image, 10, 10), 255, 0, 0);
        AssertColor(Pixel(image, 30, 30), 255, 255, 255);
    }

    [Theory]
    [InlineData(0, 50, 50, 50, 25)]
    [InlineData(90, 50, 50, 25, 50)]
    [InlineData(0, null, 40, 80, 40)]
    [InlineData(0, 30, null, 30, 15)]
    public void RenderAPageToASize(int rotation, int? width, int? height, int expectedWidth, int expectedHeight)
    {
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(200, 100)).Rotation = rotation;

        using var image = document.Pages[0].Render(new PdfRenderOptions { Width = width, Height = height });

        Assert.Equal(expectedWidth, image.Width);
        Assert.Equal(expectedHeight, image.Height);
    }

    [Fact]
    public void InvalidRegionsAndSizesAreRejected()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);

        Assert.Throws<ArgumentException>(() => PdfRenderer.GetImageSize(page, new PdfRenderOptions { Region = new PdfRectangle(200, 200, 300, 300) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfRenderOptions { Width = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfRenderOptions { Height = -1 });
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.GetImageSize(page, new PdfRenderOptions { Width = 1_000_000 }));
    }

    [Fact]
    public void APageLargerThanTheLimitsOfTheImageConfigurationIsRejected()
    {
        // Each side is below the largest side the renderer accepts, but the image has more pixels than the configuration allows
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 61200 65535] >>");
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = 12, UseSystemFonts = false }));
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(page, new PdfRenderOptions
        {
            Width = 100,
            UseSystemFonts = false,
            Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = 1000 } },
        }));
    }

    [Fact]
    public void AJpegImageLargerThanTheLimitsOfTheImageConfigurationIsSkipped()
    {
        // The JPEG image has more pixels than the configuration allows, the page fewer: the image is skipped, not the page
        using var photo = new Image<Rgba32>(200, 200);
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder()
            .DrawImage(PdfImage.FromImageAsJpeg(photo), 0, 0, 50, 100)
            .SetFillRgb(1, 0, 0).Rectangle(50, 0, 50, 100).Fill();

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions
        {
            Width = 100,
            UseSystemFonts = false,
            Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = 20_000 } },
        });

        AssertColor(Pixel(image, 75, 50), 255, 0, 0, tolerance: 0);
        AssertColor(Pixel(image, 25, 50), 255, 255, 255, tolerance: 0);
    }

    [Fact]
    public void RenderToAnImageOfTheApplication()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 100));
        page.CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill();

        #region PdfRendering_RenderToImage
        // A grayscale image of the size of the page, allocated by the application
        var size = PdfRenderer.GetImageSize(page);
        using var gray = new Image<Gray8>(size.Width, size.Height);
        PdfRenderer.RenderPage(page, gray);
        #endregion

        using var rgba = page.Render();
        using var target = new Image<Rgba32>(200, 100);
        PdfRenderer.RenderPage(page, target);
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 200; x++)
            {
                Assert.Equal(rgba.Frames[0][x, y], target.Frames[0][x, y]);
            }
        }

        Assert.Equal(255, gray.Frames[0][150, 50].Value);
        Assert.InRange(gray.Frames[0][50, 50].Value, 40, 100);

        // A smaller image receives the part of the page it has room for
        using var small = new Image<Rgba32>(50, 50);
        PdfRenderer.RenderPage(page, small);
        AssertColor(small.Frames[0][25, 25], 255, 0, 0);
    }

    [Fact]
    public void AntialiasingCanBeTurnedOff()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder()
            .AppendRawContent("0 g 0 0 50.5 50 re f "u8)
            .BeginText().SetFont(font, 40).MoveTextPosition(10, 60).ShowText("H").EndText();
        static bool IsBlended(Rgba32 pixel) => pixel.R is > 0 and < 255;

        using var antialiased = PdfRenderer.RenderPage(document.Pages[0]);
        using var hardPaths = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { PathAntialiasing = false });
        using var hardText = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { TextAntialiasing = false });

        Assert.True(IsBlended(Pixel(antialiased, 50, 25)));
        Assert.False(IsBlended(Pixel(hardPaths, 50, 25)));
        Assert.True(CountPixels(antialiased, 0, 55, 100, 100, IsBlended) > 0);
        Assert.True(CountPixels(hardPaths, 0, 55, 100, 100, IsBlended) > 0);
        Assert.Equal(0, CountPixels(hardText, 0, 55, 100, 100, IsBlended));
        Assert.True(IsBlended(Pixel(hardText, 50, 25)));
    }

    [Fact]
    public void CachedGlyphsAreTheExactGlyphsMovedByUpToAnEighthOfAPixel()
    {
        // Glyphs at fractional positions and sizes, filled, filled and stroked, and turned
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 200)).CreateContentBuilder()
            .SetFillRgb(0.1, 0.2, 0.6)
            .BeginText().SetFont(font, 11.3).MoveTextPosition(10.37, 170.61).ShowText("Hamburgefonstiv quickly").EndText()
            .BeginText().SetFont(font, 9).MoveTextPosition(12.2, 150.15).ShowText("The same glyphs, again and again: aaaa eeee").EndText()
            .SetStrokeRgb(1, 0, 0).SetLineWidth(0.3)
            .BeginText().SetFont(font, 14).SetTextRenderingMode(PdfTextRenderingMode.FillStroke).MoveTextPosition(20.4, 120.7).ShowText("Filled and stroked").EndText()
            .SaveGraphicsState().Transform(new PdfMatrix(0.8, 0.6, -0.6, 0.8, 150, 40)).BeginText().SetFont(font, 12).SetTextRenderingMode(PdfTextRenderingMode.Fill).ShowText("Turned text").EndText().RestoreGraphicsState();

        var exactOptions = new PdfRenderOptions { Dpi = 96, UseSystemFonts = false };
        var cachedOptions = new PdfRenderOptions { Dpi = 96, UseSystemFonts = false, GlyphRendering = PdfGlyphRendering.Cached };
        Assert.Equal(PdfGlyphRendering.Exact, PdfRenderOptions.Default.GlyphRendering);
        using var exact = PdfRenderer.RenderPage(document.Pages[0], exactOptions);
        using var cached = PdfRenderer.RenderPage(document.Pages[0], cachedOptions);
        Assert.Equal((exact.Width, exact.Height), (cached.Width, cached.Height));

        // An edge moved by an eighth of a pixel changes its pixels by a fraction of the contrast, and nothing else
        var largest = 0;
        var differing = 0;
        var inked = 0;
        for (var y = 0; y < exact.Height; y++)
        {
            for (var x = 0; x < exact.Width; x++)
            {
                var (a, b) = (exact.Frames[0][x, y], cached.Frames[0][x, y]);
                var difference = Math.Max(Math.Max(Math.Abs(a.R - b.R), Math.Abs(a.G - b.G)), Math.Abs(a.B - b.B));
                largest = Math.Max(largest, difference);
                differing += difference > 0 ? 1 : 0;
                inked += a.R < 250 ? 1 : 0;
            }
        }

        Assert.True(inked > 1000, $"{inked} inked pixels");
        Assert.True(differing > 0, "The glyphs are moved");
        Assert.True(largest <= 96, $"The pixels differ by up to {largest}");

        // The same pixels from one rendering to the next, in a session that keeps the masks from one page to the next
        using (var session = new PdfRenderSession(document, cachedOptions))
        {
            for (var i = 0; i < 2; i++)
            {
                using var again = session.RenderPage(document.Pages[0]);
                for (var y = 0; y < exact.Height; y++)
                {
                    for (var x = 0; x < exact.Width; x++)
                    {
                        Assert.Equal(cached.Frames[0][x, y], again.Frames[0][x, y]);
                    }
                }
            }
        }

        // Without antialiasing, the two lines of filled glyphs at the top have the color of the ink or of the page, nothing between
        using var hard = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Dpi = 96, UseSystemFonts = false, GlyphRendering = PdfGlyphRendering.Cached, TextAntialiasing = false });
        var colors = new HashSet<Rgba32>();
        for (var y = 0; y < 75; y++)
        {
            for (var x = 0; x < hard.Width; x++)
            {
                colors.Add(hard.Frames[0][x, y]);
            }
        }

        Assert.HasCount(2, colors);

        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfRenderOptions { GlyphRendering = (PdfGlyphRendering)2 });
    }

    [Fact]
    public void Example_CachedGlyphs()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var document = new PdfDocument();
        for (var i = 0; i < 3; i++)
        {
            document.Pages.Add(new PdfSize(200, 100)).CreateContentBuilder().DrawText("Page " + (i + 1).ToString(CultureInfo.InvariantCulture), font, 12, 10, 80);
        }

        #region PdfRendering_CachedGlyphs
        // Thumbnails of many pages: the glyphs are copied from masks the session keeps from one page to the next
        var options = new PdfRenderOptions { Dpi = 36, GlyphRendering = PdfGlyphRendering.Cached };
        using var session = new PdfRenderSession(document, options);
        foreach (var page in document.Pages)
        {
            using var thumbnail = session.RenderPage(page);
            Assert.Equal(100, thumbnail.Width);
        }
        #endregion
    }

    [Theory]
    [InlineData(null, PdfRenderIntent.View, null, true, false, true)]
    [InlineData("Alternate", PdfRenderIntent.View, null, false, true, true)]
    [InlineData(null, PdfRenderIntent.Print, null, false, true, true)]
    [InlineData(null, PdfRenderIntent.View, "Right", true, true, true)]
    public void OptionalContentConfigurationsAndIntents(string? configuration, PdfRenderIntent intent, string? turnedOn, bool left, bool right, bool design)
    {
        // Left is on and Right off by default; the alternate configuration exchanges them, and so does the print usage.
        // The group of the Design intent is off, but the configuration is for viewing: it hides nothing
        var document = OpenHandWritten(
            "/OC /L BDC 1 0 0 rg 0 0 30 100 re f EMC /OC /R BDC 1 0 0 rg 30 0 30 100 re f EMC /OC /D BDC 1 0 0 rg 60 0 40 100 re f EMC",
            resources: "<< /Properties << /L 5 0 R /R 6 0 R /D 7 0 R >> >>",
            catalogEntries: "/OCProperties << /OCGs [5 0 R 6 0 R 7 0 R] /D << /OFF [6 0 R 7 0 R] /AS [<< /Event /Print /Category [/Print] /OCGs [5 0 R 6 0 R] >>] >> /Configs [<< /Name (Alternate) /BaseState /OFF /ON [6 0 R 7 0 R] >>] >>",
            objects:
            [
                "<< /Type /OCG /Name (Left) /Usage << /Print << /PrintState /OFF >> >> >>",
                "<< /Type /OCG /Name (Right) /Usage << /Print << /PrintState /ON >> >> >>",
                "<< /Type /OCG /Name (Design) /Intent /Design >>",
            ]);
        var options = new PdfRenderOptions
        {
            OptionalContentConfiguration = configuration,
            Intent = intent,
            OptionalContentGroupStates = turnedOn is null ? null : new Dictionary<string, bool>(StringComparer.Ordinal) { [turnedOn] = true },
        };

        using var image = PdfRenderer.RenderPage(document.Pages[0], options);

        AssertColor(Pixel(image, 15, 50), 255, left ? 0 : 255, left ? 0 : 255);
        AssertColor(Pixel(image, 45, 50), 255, right ? 0 : 255, right ? 0 : 255);
        AssertColor(Pixel(image, 80, 50), 255, design ? 0 : 255, design ? 0 : 255);
    }

    [Fact]
    public void Example_PrintWithoutALayer()
    {
        // A layer named Watermark, on in the configuration of the document, and an annotation that is not printed
        var document = OpenHandWritten(
            "/OC /W BDC 1 0 0 rg 0 0 50 100 re f EMC",
            resources: "<< /Properties << /W 5 0 R >> >>",
            pageEntries: "/Annots [6 0 R]",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << >> >>",
            objects:
            [
                "<< /Type /OCG /Name (Watermark) >>",
                "<< /Type /Annot /Subtype /Square /Rect [50 0 100 100] /C [0 0 1] /IC [0 0 1] >>",
            ]);
        var page = document.Pages[0];

        #region PdfRendering_Print
        var options = new PdfRenderOptions
        {
            // The annotations and the layers meant for printing
            Intent = PdfRenderIntent.Print,

            // A layer turned off, whatever the document says
            OptionalContentGroupStates = new Dictionary<string, bool>(StringComparer.Ordinal) { ["Watermark"] = false },
            Dpi = 300,
        };
        using var image = page.Render(options);
        #endregion

        using var view = page.Render();
        AssertColor(Pixel(view, 25, 50), 255, 0, 0);
        AssertColor(Pixel(view, 75, 50), 0, 0, 255);
        AssertColor(image.Frames[0][100, 200], 255, 255, 255);
        AssertColor(image.Frames[0][300, 200], 255, 255, 255);
    }

    [Fact]
    public void Example_CancelTheRendering()
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 100, 100).Fill();
        var page = document.Pages[0];

        #region PdfRendering_Cancellation
        // A page that takes too long is abandoned: OperationCanceledException
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var image = PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = 150 }, timeout.Token);
        #endregion

        AssertColor(image.Frames[0][100, 100], 255, 0, 0);
    }

    [Fact]
    public void InvalidOperatorsAreSkipped()
    {
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().AppendRawContent("1 0 0 rg /Missing gs /Missing Do (x) Tj 0 0 50 100 re f /Pattern cs /Missing scn 50 0 50 100 re f"u8);

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255);
    }

    [Fact]
    public void PathsAndGlyphsBeyondTheCoordinatesOfTheCanvasAreSkipped()
    {
        // A scale that takes the paths, the clips, the glyphs and the bounding boxes of forms beyond 2^24 pixels, and
        // points beyond 2^24: they are not drawn, and the page is
        var document = new PdfDocument();
        var form = document.CreateForm(new PdfRectangle(0, 0, 100_000_000, 100_000_000));
        form.CreateContentBuilder().Rectangle(0, 0, 1, 1).Fill();
        var group = document.CreateForm(new PdfRectangle(0, 0, 100_000_000, 100_000_000), group: new PdfTransparencyGroup());
        group.CreateContentBuilder().Rectangle(0, 0, 1, 1).Fill();
        document.Pages.Add(Size).CreateContentBuilder()
            .AppendRawContent("1 0 0 rg 0 0 50 100 re f q 100000000 0 0 100000000 0 0 cm 0 0 1 1 re f 0 0 1 1 re S"u8)
            .DrawText("H", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, 0, 0)
            .AppendRawContent("0 0 1 1 re W n Q 0 0 100000000 1 re f q 0.5 0 0 0.5 0 0 cm"u8)
            .DrawForm(form)
            .DrawForm(group)
            .AppendRawContent("Q 0 0 1 rg 50 0 50 100 re f"u8);

        using var image = Render(document);

        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 0, 0, 255);
    }

    [Fact]
    public void ColorSpacesAndFunctionsWithTooManyComponentsAreSkipped()
    {
        // A DeviceN color space of 1000 colorants, and a function of 1000 outputs: their values would not fit the stack.
        // The color spaces are not set, and the page is rendered.
        var document = new PdfDocument();
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("1 0 0 rg 0 0 100 100 re f /CS0 cs 0 sc 0 0 50 100 re f /CS1 cs 0 sc 50 0 50 100 re f"u8);
        var names = new PdfArray();
        for (var i = 0; i < 1000; i++)
        {
            names.Add(PdfName.Create("Ink" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        var outputs = new PdfArray();
        for (var i = 0; i < 1000; i++)
        {
            outputs.Add(PdfInteger.Get(0));
        }

        var function = new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
            [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
            [PdfName.Create("C0")] = outputs,
            [PdfName.Create("C1")] = outputs,
            [PdfName.Create("N")] = PdfInteger.Get(1),
        };
        var resources = page.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? new PdfDictionary();
        page.Dictionary[PdfNames.Resources] = resources;
        resources[PdfNames.ColorSpace] = new PdfDictionary
        {
            [PdfName.Create("CS0")] = new PdfArray(PdfName.Create("DeviceN"), names, PdfName.Create("DeviceRGB"), function),
            [PdfName.Create("CS1")] = new PdfArray(PdfName.Create("Separation"), PdfName.Create("Ink"), PdfName.Create("DeviceRGB"), function),
        };

        using var image = Render(document);

        Assert.Equal(100, image.Width);
        Assert.Equal(100, image.Height);
    }

    [Fact]
    public void WorkIsBounded()
    {
        // A form that paints itself through another form: the nesting is bounded, and the operators are counted
        var document = new PdfDocument();
        var form = document.CreateForm(new PdfRectangle(0, 0, 100, 100));
        var builder = form.CreateContentBuilder();
        for (var i = 0; i < 100; i++)
        {
            builder.Rectangle(0, 0, 1, 1).Fill();
        }

        var outer = document.CreateForm(new PdfRectangle(0, 0, 100, 100));
        var outerBuilder = outer.CreateContentBuilder();
        for (var i = 0; i < 1000; i++)
        {
            outerBuilder.DrawForm(form);
        }

        var pageBuilder = document.Pages.Add(Size).CreateContentBuilder();
        for (var i = 0; i < 1000; i++)
        {
            pageBuilder.DrawForm(outer);
        }

        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { MaxOperations = 1_000_000 }));
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Dpi = 100_000 }));
    }

    [Fact]
    public void Example_RenderSession()
    {
        var document = new PdfDocument();
        for (var i = 0; i < 3; i++)
        {
            document.Pages.Add(new PdfSize(200, 100)).CreateContentBuilder().SetFillRgb(0, 0, 1).Rectangle(0, 0, 100, 100).Fill();
        }

        #region PdfRendering_RenderSession
        // The pages share the fonts, images and color spaces the session reads
        using var session = new PdfRenderSession(document, new PdfRenderOptions { Dpi = 144 });
        foreach (var page in document.Pages)
        {
            using var image = session.RenderPage(page);
            Assert.Equal(400, image.Width);
        }
        #endregion
    }

    [Fact]
    public void ASessionRendersThePagesAsRenderPageDoes()
    {
        // Two pages paint the same image: the session decodes it for the first one and keeps it for the second one
        var document = new PdfDocument();
        using var source = Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 255), new Rgba32(0, 0, 255, 255)], 2, 1);
        var image = PdfImage.FromImage(source);
        document.Pages.Add(Size).CreateContentBuilder().DrawImage(image, 0, 0, 100, 100);
        document.Pages.Add(Size).CreateContentBuilder().DrawImage(image, 0, 0, 50, 50);
        var reopened = PdfDocument.Open(document.ToByteArray());
        var options = new PdfRenderOptions { UseSystemFonts = false };
        var session = new PdfRenderSession(reopened, options);
        foreach (var page in reopened.Pages)
        {
            using var expected = PdfRenderer.RenderPage(page, options);
            using var actual = session.RenderPage(page);
            AssertSamePixels(expected, actual);
        }

        Assert.Throws<ArgumentException>(() => session.RenderPage(new PdfDocument().Pages.Add(Size)));
        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.RenderPage(reopened.Pages[0]));
    }

    [Fact]
    public void ASessionCountsTheWorkOfEachPage()
    {
        var document = new PdfDocument();
        for (var page = 0; page < 3; page++)
        {
            var builder = document.Pages.Add(Size).CreateContentBuilder();
            for (var i = 0; i < 400; i++)
            {
                builder.Rectangle(0, 0, 1, 1).Fill();
            }
        }

        // The smallest power of 2 that is enough for one page is less than the work of two pages
        var limit = 256L;
        while (!CanRender(document.Pages[0], limit))
        {
            limit *= 2;
        }

        using var session = new PdfRenderSession(document, new PdfRenderOptions { MaxOperations = limit });
        foreach (var page in document.Pages)
        {
            using var image = session.RenderPage(page);
        }

        static bool CanRender(PdfPage page, long limit)
        {
            try
            {
                using var image = PdfRenderer.RenderPage(page, new PdfRenderOptions { MaxOperations = limit });
                return true;
            }
            catch (PdfResourceLimitException)
            {
                return false;
            }
        }
    }

    [Fact]
    public void TheDefaultColorSpacesOfTheResourcesOfAFormApplyToTheObjectsItShares()
    {
        // Two forms paint the same gray image and fill with the same indexed color space; the resources of the second
        // one replace DeviceGray with a separation that is red at 0, and DeviceRGB with a DeviceN that swaps red and blue
        var document = new PdfDocument();
        var imageStream = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfName.Create("Image"),
            [PdfNames.Width] = PdfInteger.Get(1),
            [PdfNames.Height] = PdfInteger.Get(1),
            [PdfNames.ColorSpace] = PdfName.Create("DeviceGray"),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
        });
        imageStream.SetData([0]);
        var image = document.Objects.Add(imageStream);
        var indexed = document.Objects.Add(new PdfArray(PdfName.Create("Indexed"), PdfName.Create("DeviceRGB"), PdfInteger.Get(0), PdfString.FromBytes([255, 0, 0])));
        var red = new PdfArray(PdfName.Create("Separation"), PdfName.Create("Red"), PdfName.Create("DeviceRGB"), new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
            [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
            [PdfName.Create("C0")] = PdfArray.FromNumbers(1, 0, 0),
            [PdfName.Create("C1")] = PdfArray.FromNumbers(1, 1, 1),
            [PdfNames.N] = PdfInteger.Get(1),
        });
        var swap = new PdfStream(new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(4),
            [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1, 0, 1, 0, 1),
            [PdfName.Create("Range")] = PdfArray.FromNumbers(0, 1, 0, 1, 0, 1),
        });
        swap.SetData("{ 3 1 roll exch }"u8);
        var bgr = new PdfArray(PdfName.Create("DeviceN"), new PdfArray(PdfName.Create("B"), PdfName.Create("G"), PdfName.Create("R")), PdfName.Create("DeviceRGB"), document.Objects.Add(swap));
        PdfReference CreateForm(bool hasDefaults)
        {
            var colorSpaces = new PdfDictionary { [PdfName.Create("CS0")] = indexed };
            if (hasDefaults)
            {
                colorSpaces[PdfName.Create("DefaultGray")] = red;
                colorSpaces[PdfName.Create("DefaultRGB")] = bgr;
            }

            var form = new PdfStream(new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Form,
                [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 50, 100),
                [PdfNames.Resources] = new PdfDictionary
                {
                    [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im0")] = image },
                    [PdfNames.ColorSpace] = colorSpaces,
                },
            });
            form.SetData("q 50 0 0 50 0 0 cm /Im0 Do Q /CS0 cs 0 sc 0 50 50 50 re f"u8);
            return document.Objects.Add(form);
        }

        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent("/Fm0 Do q 1 0 0 1 50 0 cm /Fm1 Do Q"u8);
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Fm0")] = CreateForm(hasDefaults: false), [PdfName.Create("Fm1")] = CreateForm(hasDefaults: true) },
        };

        using var rendered = Render(document);

        AssertColor(Pixel(rendered, 25, 25), 0, 0, 0);
        AssertColor(Pixel(rendered, 75, 25), 255, 0, 0);
        AssertColor(Pixel(rendered, 25, 75), 255, 0, 0);
        AssertColor(Pixel(rendered, 75, 75), 0, 0, 255);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASoftMaskMasksEachDrawingAsItMasksTheFirstOne(bool alpha)
    {
        // The first drawing renders the mask, the next ones the image of the mask the page keeps: the pixels are the
        // same as those of one drawing
        PdfDocument Create(params (double X, double Width)[] rectangles)
        {
            var document = new PdfDocument();
            var group = document.CreateForm(new PdfRectangle(0, 0, 100, 100), group: new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Rgb });
            var content = group.CreateContentBuilder();
            if (alpha)
            {
                content.SetGraphicsState(new PdfExtGState { FillAlpha = 0.37 }).SetFillRgb(0.2, 0.5, 0.9).Rectangle(10, 10, 60, 60).Fill()
                    .SetGraphicsState(new PdfExtGState { FillAlpha = 0.8 }).Rectangle(40, 40, 50, 50).Fill();
            }
            else
            {
                content.PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 100, 100, PdfFunction.Exponential([1, 1, 1], [0, 0, 0]), extendStart: true, extendEnd: true));
            }

            var mask = alpha ? PdfSoftMask.FromAlpha(group) : PdfSoftMask.FromLuminosity(group);
            var builder = document.Pages.Add(Size).CreateContentBuilder().SetGraphicsState(new PdfExtGState { SoftMask = mask }).SetFillRgb(1, 0, 0);
            foreach (var (x, width) in rectangles)
            {
                builder.Rectangle(x, 0, width, 100).Fill();
            }

            return document;
        }

        using var whole = Render(Create((0, 100)));
        using var parts = Render(Create((0, 25), (25, 25), (50, 50)));

        AssertSamePixels(whole, parts);
        Assert.NotEqual(Pixel(whole, 5, 5), Pixel(whole, 50, 50));
    }

    [Fact]
    public void TheGlyphProceduresOfAType3FontAreChargedEachTimeTheyRun()
    {
        var document = new PdfDocument();
        var procedure = new PdfStream();
        procedure.SetData(Encoding.ASCII.GetBytes("1000 0 0 0 1000 1000 d1 " + string.Concat(Enumerable.Repeat("0 0 1000 1000 re f ", 25))));
        var font = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.Type3,
            [PdfNames.FontBBox] = PdfArray.FromNumbers(0, 0, 1000, 1000),
            [PdfNames.FontMatrix] = PdfArray.FromNumbers(0.001, 0, 0, 0.001, 0, 0),
            [PdfNames.CharProcs] = new PdfDictionary { [PdfName.Create("square")] = document.Objects.Add(procedure) },
            [PdfNames.Encoding] = new PdfDictionary { [PdfNames.Differences] = new PdfArray(PdfInteger.Get(65), PdfName.Create("square")) },
            [PdfNames.FirstChar] = PdfInteger.Get(65),
            [PdfNames.LastChar] = PdfInteger.Get(65),
            [PdfNames.Widths] = PdfArray.FromNumbers(0),
        };
        var page = document.Pages.Add(Size);
        page.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes("BT /T3 10 Tf 10 10 Td (" + new string('A', 400) + ") Tj ET"));
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.Font] = new PdfDictionary { [PdfName.Create("T3")] = document.Objects.Add(font) } };
        var reopened = PdfDocument.Open(document.ToByteArray());

        using var image = PdfRenderer.RenderPage(reopened.Pages[0], new PdfRenderOptions { MaxOperations = 100_000 });
        AssertColor(Pixel(image, 15, 15), 0, 0, 0);
        Assert.Throws<PdfResourceLimitException>(() => PdfRenderer.RenderPage(reopened.Pages[0], new PdfRenderOptions { MaxOperations = 10_000 }));
    }

    [Fact]
    public void AMeshPatternPaintsEachDrawingWithTheMesh()
    {
        // The mesh is read once for the rectangles it paints: its left triangle is red, its right one blue
        var red = PdfColor.FromRgb(1, 0, 0);
        var blue = PdfColor.FromRgb(0, 0, 1);
        var document = new PdfDocument();
        var mesh = PdfShading.TriangleMesh(PdfDeviceColorSpace.Rgb,
        [
            (new PdfMeshVertex(0, 0, red), new PdfMeshVertex(0, 100, red), new PdfMeshVertex(100, 100, red)),
            (new PdfMeshVertex(0, 0, blue), new PdfMeshVertex(100, 0, blue), new PdfMeshVertex(100, 100, blue)),
        ]);
        document.Pages.Add(Size).CreateContentBuilder().SetFillPattern(new PdfShadingPattern(mesh))
            .Rectangle(0, 50, 30, 50).Fill()
            .Rectangle(70, 0, 30, 50).Fill();

        using var image = Render(document);

        AssertColor(Pixel(image, 10, 90), 255, 0, 0);
        AssertColor(Pixel(image, 90, 10), 0, 0, 255);
        AssertColor(Pixel(image, 50, 50), 255, 255, 255);
    }

    [Fact]
    public void TheTrianglesOfAMeshArePaintedInOrder()
    {
        // The pixels of a mesh are converted in batches: the second triangle, of more pixels than a batch, covers the first
        var document = new PdfDocument();
        var mesh = PdfShading.TriangleMesh(PdfDeviceColorSpace.Cmyk,
        [
            (new PdfMeshVertex(-10, -10, PdfColor.FromCmyk(1, 0, 0, 0)), new PdfMeshVertex(300, -10, PdfColor.FromCmyk(1, 0, 0, 0)), new PdfMeshVertex(-10, 300, PdfColor.FromCmyk(1, 0, 0, 0))),
            (new PdfMeshVertex(-10, -10, PdfColor.FromCmyk(0, 1, 0, 0)), new PdfMeshVertex(300, -10, PdfColor.FromCmyk(0, 1, 0, 0)), new PdfMeshVertex(-10, 300, PdfColor.FromCmyk(0, 1, 0, 0))),
        ]);
        document.Pages.Add(Size).CreateContentBuilder().PaintShading(mesh).SetFillCmyk(0, 1, 0, 0).Rectangle(0, 0, 10, 10).Fill();

        using var image = Render(document);

        var magenta = Pixel(image, 5, 5);
        Assert.Equal(0, CountPixels(image, 0, 0, 100, 100, pixel => pixel != magenta));
    }

    [Fact]
    public void TheColorsOfAColorSpaceConvertedTogetherAreTheColorsConvertedOneByOne()
    {
        // The pixels of a mesh are converted together: each color must be the one it has alone
        var tint = new PdfStream(new PdfDictionary { [PdfName.Create("FunctionType")] = PdfInteger.Get(4), [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1), [PdfName.Create("Range")] = PdfArray.FromNumbers(0, 1, 0, 1, 0, 1, 0, 1) });
        tint.SetData("{ dup 0.2 mul exch dup 0.9 mul exch dup 0.1 mul exch 0.05 mul }"u8);
        PdfObject[] colorSpaces =
        [
            PdfName.Create("DeviceCMYK"),
            new PdfArray(PdfName.Create("ICCBased"), CreateIccStream(IccProfile.Cgats001CompatibleCmyk, 4)),
            new PdfArray(PdfName.Create("ICCBased"), CreateIccStream(IccProfile.Srgb, 3, PdfArray.FromNumbers(0, 2, 0, 2, 0, 2))),
            new PdfArray(PdfName.Create("Separation"), PdfName.Create("Spot"), PdfName.Create("DeviceCMYK"), tint),
        ];
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        foreach (var value in colorSpaces)
        {
            var colorSpace = Rendering.Colors.RenderColorSpace.Read(value, resources: null, cache);
            var count = colorSpace.ComponentCount;
            var components = new double[2000 * count];
            for (var i = 0; i < components.Length; i++)
            {
                components[i] = (i * 37 % 1001) / 1000.0;
            }

            var together = new byte[2000 * 3];
            colorSpace.ToRgb(components, together);
            for (var i = 0; i < 2000; i++)
            {
                var alone = colorSpace.ToRgb(components.AsSpan(i * count, count));
                Assert.Equal([Rendering.Colors.RenderColorSpace.ToByte(alone.R), Rendering.Colors.RenderColorSpace.ToByte(alone.G), Rendering.Colors.RenderColorSpace.ToByte(alone.B)], together.AsSpan(3 * i, 3).ToArray());
            }
        }
    }

    [Fact]
    public void TheRowsOfALargeCmykImageAreConvertedAsOneColor()
    {
        // A row of 300 CMYK pixels is converted with a buffer of the pool, one pixel with a buffer of the stack
        static Rgba32 RenderCmyk(int width)
        {
            var document = new PdfDocument();
            var pixels = string.Concat(Enumerable.Repeat("33669900", width));
            document.Pages.Add(Size).CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes($"q 100 0 0 100 0 0 cm BI /W {width} /H 1 /CS /DeviceCMYK /BPC 8 /F /AHx ID {pixels}> EI Q"));
            using var image = Render(document);
            return Pixel(image, 50, 50);
        }

        Assert.Equal(RenderCmyk(1), RenderCmyk(300));
    }

    [Fact]
    public void AnImageBeyondTheCoordinatesOfTheCanvasIsNotDrawn()
    {
        // A corner of the image is at 5e65: the image is skipped, the content after it is drawn (fuzz regression)
        var document = new PdfDocument();
        document.Pages.Add(Size).CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes("q 500000000000000000000000000000000000000000000000000000000000000000 0 0 50 0 0 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 00> EI Q 1 0 0 rg 50 0 50 100 re f"));
        using var image = Render(document);
        AssertColor(Pixel(image, 25, 50), 255, 255, 255);
        AssertColor(Pixel(image, 75, 50), 255, 0, 0);
    }

    private static void AssertSamePixels(Image<Rgba32> expected, Image<Rgba32> actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        var expectedPixels = new Rgba32[expected.Width * expected.Height];
        var actualPixels = new Rgba32[actual.Width * actual.Height];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        actual.Frames[0].CopyPixelDataTo(actualPixels);
        Assert.True(expectedPixels.AsSpan().SequenceEqual(actualPixels), "The images are different");
    }

    private static Rgba32[] GetPixels(Image<Rgba32> image)
    {
        var pixels = new Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return pixels;
    }

    [Fact]
    public void ExplicitMaskOfAHigherResolutionThanItsImage_KeepsItsResolution()
    {
        // A red image of one pixel painted through a 2 x 2 checkerboard: 0 paints, 1 masks (8.9.6.3)
        var image = RenderHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects:
            [
                HandWrittenPdf.Stream("ÿ\u0000\u0000", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Mask 6 0 R"),
                HandWrittenPdf.Stream("@\u0080", " /Type /XObject /Subtype /Image /Width 2 /Height 2 /ImageMask true /BitsPerComponent 1"),
            ]);

        AssertColor(Pixel(image, 25, 75), 255, 0, 0);
        AssertColor(Pixel(image, 75, 75), 255, 255, 255);
        AssertColor(Pixel(image, 25, 25), 255, 255, 255);
        AssertColor(Pixel(image, 75, 25), 255, 0, 0);
    }

    [Fact]
    public void SoftMaskWithAMatteOfAHigherResolutionThanItsImage_KeepsItsResolution()
    {
        // A red image of one pixel painted through a 2 x 2 soft mask with a matte color (11.6.5.3)
        var image = RenderHandWritten(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "<< /XObject << /Im1 5 0 R >> >>",
            objects:
            [
                HandWrittenPdf.Stream("ÿ\u0000\u0000", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 6 0 R"),
                HandWrittenPdf.Stream("ÿ\u0000\u0000ÿ", " /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 /Matte [0 0 0]"),
            ]);

        AssertColor(Pixel(image, 25, 75), 255, 0, 0);
        AssertColor(Pixel(image, 75, 75), 255, 255, 255);
        AssertColor(Pixel(image, 25, 25), 255, 255, 255);
        AssertColor(Pixel(image, 75, 25), 255, 0, 0);
    }

    private static Image<Rgba32> Render(PdfDocument document) => PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { UseSystemFonts = false });

    /// <summary>Gets a Type 3 font whose glyph of A is a square of the glyph space, its procedure being the object <paramref name="procedure"/>.</summary>
    private static string Type3SquareFont(int procedure) => string.Create(CultureInfo.InvariantCulture, $"<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /square {procedure} 0 R >> /Encoding << /Differences [65 /square] >> /FirstChar 65 /LastChar 65 /Widths [1000] >>");

    private static int CountPixels(Image<Rgba32> image, Func<Rgba32, bool> predicate) => CountPixels(image, 0, 0, image.Width, image.Height, predicate);

    /// <summary>Counts the pixels of a rectangle of the page (y up, as <see cref="Pixel"/>) that match a predicate.</summary>
    private static int CountPixels(Image<Rgba32> image, int left, int bottom, int right, int top, Func<Rgba32, bool> predicate)
    {
        var count = 0;
        for (var y = bottom; y < top; y++)
        {
            for (var x = left; x < right; x++)
            {
                if (predicate(Pixel(image, x, y)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static PdfStream CreateIccStream(IccProfile profile, int components, PdfArray? range = null)
    {
        var stream = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(components) });
        if (range is not null)
        {
            stream.Dictionary[PdfName.Create("Range")] = range;
        }

        stream.SetData(profile.Data.ToArray());
        return stream;
    }

    /// <summary>Gets a halftone stream whose thresholds are written in hexadecimal.</summary>
    private static string HalftoneStream(string entries, byte[] thresholds) => HandWrittenPdf.Stream(Convert.ToHexString(thresholds) + ">", " /Type /Halftone /Filter /ASCIIHexDecode" + entries);

    /// <summary>Renders a page whose content is painted after the graphics state <c>/H</c>, with the halftones applied.</summary>
    private static Image<Rgba32> RenderHalftone(string content, string graphicsState, params string[] objects)
        => RenderHandWritten("/H gs " + content, "<< /ExtGState << /H " + graphicsState + " >> >>", options: HalftoneOptions, objects: objects);

    private static int[][] ParseRanks(string text) => [.. text.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray())];

    /// <summary>Checks that every pixel of the image is fully on or off, as a function of its device coordinates (y down) says.</summary>
    private static void AssertHalftone(Image<Rgba32> image, Func<int, int, bool> isWhite) => AssertHalftone(image, isWhite, isWhite, isWhite);

    private static void AssertHalftone(Image<Rgba32> image, Func<int, int, bool> red, Func<int, int, bool> green, Func<int, int, bool> blue)
    {
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image.Frames[0][x, y];
                var expected = (R: red(x, y) ? 255 : 0, G: green(x, y) ? 255 : 0, B: blue(x, y) ? 255 : 0);
                Assert.True(pixel.R == expected.R && pixel.G == expected.G && pixel.B == expected.B, $"The pixel ({x}, {y}) is ({pixel.R}, {pixel.G}, {pixel.B}), not {expected}");
            }
        }
    }

    /// <summary>Counts the pixels of a rectangle of the device (y down) that match a predicate.</summary>
    private static int CountDevicePixels(Image<Rgba32> image, int left, int top, int right, int bottom, Func<Rgba32, bool> predicate)
    {
        var count = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                if (predicate(image.Frames[0][x, y]))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Renders the page of a document written by hand: object 3 is the page (100 x 100), 4 its content, and the objects given are numbered from 5.</summary>
    private static Image<Rgba32> RenderHandWritten(string content, string resources = "<< >>", string pageEntries = "", string catalogEntries = "", PdfRenderOptions? options = null, params string[] objects)
        => PdfRenderer.RenderPage(OpenHandWritten(content, resources, pageEntries, catalogEntries, objects).Pages[0], options ?? new PdfRenderOptions { UseSystemFonts = false });

    private static PdfDocument OpenHandWritten(string content, string resources = "<< >>", string pageEntries = "", string catalogEntries = "", params string[] objects)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R " + catalogEntries + " >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources " + resources + " /Contents 4 0 R " + pageEntries + " >>")
            .Add(4, HandWrittenPdf.Stream(content));
        for (var i = 0; i < objects.Length; i++)
        {
            file.Add(5 + i, objects[i]);
        }

        return PdfDocument.Open(file.ToArray());
    }

    /// <summary>Gets the pixel at a point of the page at 72 dpi: the y axis of the page goes up.</summary>
    private static Rgba32 Pixel(Image<Rgba32> image, int x, int y) => image.Frames[0][x, image.Height - 1 - y];

    private static void AssertColor(Rgba32 pixel, int r, int g, int b, int tolerance = 2)
    {
        Assert.True(Math.Abs(pixel.R - r) <= tolerance && Math.Abs(pixel.G - g) <= tolerance && Math.Abs(pixel.B - b) <= tolerance, $"The pixel is ({pixel.R}, {pixel.G}, {pixel.B}), not ({r}, {g}, {b})");
    }

    [Fact]
    public void Example_RenderThumbnail()
    {
        using var directory = TemporaryDirectory.Create();
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 150, 150).Fill();
        document.Pages.Add(new PdfSize(300, 150)).Rotation = 90;
        document.Save(directory / "input.pdf");

        RenderThumbnails(directory / "input.pdf", directory);

        using var first = Image.Load<Rgba32>(directory / "page-1.png");
        using var second = Image.Load<Rgba32>(directory / "page-2.png");
        Assert.Equal(200, first.Width);
        Assert.Equal(100, first.Height);
        Assert.Equal(200, second.Width);
        Assert.Equal(400, second.Height);
        AssertColor(first.Frames[0][50, 50], 255, 0, 0);
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region PdfRendering_RenderThumbnails
    public static void RenderThumbnails(string pdfPath, string outputDirectory)
    {
        var document = PdfDocument.Open(pdfPath);
        for (var i = 0; i < document.Pages.Count; i++)
        {
            // The width of the page as it is shown: a rotation of 90 or 270 degrees exchanges its sides
            var page = document.Pages[i];
            var width = page.Rotation is 90 or 270 ? page.CropBox.Height : page.CropBox.Width;

            // 72 dpi is one pixel per point: the resolution that gives images 200 pixels wide
            var options = new PdfRenderOptions
            {
                Dpi = 72 * 200 / width,
                UseSystemFonts = false, // the same pixels on every machine
            };

            using var image = page.Render(options);
            image.Save(Path.Combine(outputDirectory, $"page-{i + 1}.png"));
        }
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void Example_FontResolver()
    {
        var fontData = File.ReadAllBytes(RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /TrueType /BaseFont /Corporate-Sans /FirstChar 72 /LastChar 72 /Widths [722] /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 100 Tf 10 20 Td (H) Tj ET"))
            .ToArray();

        #region PdfRendering_FontResolver
        // A font of the application, loaded once
        var corporateSans = FontLoader.Load(fontData, new PooledFontEnvironment(FontResourceLimits.Default, maxLiveAllocationBytes: 64 * 1024 * 1024))[0];

        var options = new PdfRenderOptions
        {
            // Called for each font a document does not embed; null lets the library choose
            FontResolver = request => request.Name.StartsWith("Corporate", StringComparison.Ordinal) ? corporateSans : null,
            UseSystemFonts = false,
        };

        var document = PdfDocument.Open(file);
        using var image = document.Pages[0].Render(options);
        #endregion

        // The resolver is called once, for the font the document does not embed, and gives the font of the application
        var faces = new List<(string Name, FontFace? Face)>();
        using var recorded = document.Pages[0].Render(new PdfRenderOptions
        {
            FontResolver = request =>
            {
                var face = options.FontResolver!(request);
                faces.Add((request.Name, face));
                return face;
            },
            UseSystemFonts = false,
        });
        var (name, resolved) = Assert.Single(faces);
        Assert.Equal("Corporate-Sans", name);
        Assert.Same(corporateSans, resolved);
        Assert.True(Pixel(image, 22, 50).R < 64);
    }

    [Theory]
    [InlineData("1 0 0 0 k 0 0 0 0 k 0 0 10 10 re f", "", "DeviceCMYK")] // A color that is not used, then no ink
    [InlineData("1 0 0 0 k", "", "")]
    [InlineData("0 0 10 10 re n", "", "")]
    [InlineData("f", "", "")]
    [InlineData("0 0 10 10 re f", "Black", "DeviceGray")] // The initial color
    [InlineData("0 0 m 10 10 l S", "Black", "DeviceGray")]
    [InlineData("0 0 0 0 k 0 1 0 0 sc 0 0 10 10 re f", "Magenta", "DeviceCMYK")] // k selects DeviceCMYK
    [InlineData("/DeviceCMYK cs q /DeviceGray cs Q 0 1 0 0 sc 0 0 10 10 re f", "Magenta", "DeviceCMYK")] // Q restores it
    [InlineData("/DeviceCMYK cs 0 0 10 10 re f", "Black", "DeviceCMYK")]
    [InlineData("1 0 0 0 K 0 1 0 0 k 0 0 10 10 re B", "Cyan,Magenta", "DeviceCMYK")]
    [InlineData("1 0 0 0 K 0 1 0 0 k BT /F 1 Tf 1 Tr (a) Tj 3 Tr (a) Tj ET", "Cyan", "DeviceCMYK")]
    [InlineData("BT /F 1 Tf () Tj [10] TJ ET", "", "")]
    [InlineData("BT /F 1 Tf [(a)] TJ ET", "Black", "DeviceGray")]
    [InlineData("0 0 1 0 k /Fm Do", "Yellow", "DeviceCMYK")] // A form inherits the color
    [InlineData("0 0 1 0 k /Fm Do 1 0 0 0 k /Fm Do", "Cyan,Yellow", "DeviceCMYK")]
    [InlineData("0 0 1 0 k /Mask Do", "Yellow", "DeviceCMYK")]
    [InlineData("0 0 1 0 k BI /W 1 /H 1 /IM true ID \0 EI", "Yellow", "DeviceCMYK")]
    [InlineData("/Uncolored cs 0 1 0 0 /Cell scn 0 0 10 10 re f", "Magenta", "DeviceCMYK,Pattern")]
    [InlineData("/Pattern cs /Colored scn 0 0 10 10 re f", "Cyan", "DeviceCMYK,Pattern")]
    [InlineData("/Pattern cs /Colored scn", "", "")]
    public void ColorantsAreThoseOfWhatIsPainted(string content, string colorants, string colorSpaces)
    {
        var page = OpenHandWritten(
            content,
            resources: "<< /XObject << /Fm 5 0 R /Mask 6 0 R >> /Pattern << /Cell 7 0 R /Colored 8 0 R >> /ColorSpace << /Uncolored [/Pattern /DeviceCMYK] >> >>",
            objects:
            [
                HandWrittenPdf.Stream("0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10]"),
                HandWrittenPdf.Stream("\0", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /BitsPerComponent 1"),
                HandWrittenPdf.Stream("0 0 1 1 re f", " /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /Resources << >>"),
                HandWrittenPdf.Stream("1 0 0 0 k 0 0 1 1 re f", " /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /Resources << >>"),
            ]).Pages[0];

        var usage = PdfSeparations.GetColorants(page);

        Assert.Equal(colorants, string.Join(',', usage.ProcessColorants));
        Assert.Equal(colorSpaces, string.Join(',', usage.ColorSpaces));
        Assert.Empty(usage.SpotColorants);
        Assert.False(usage.IsTruncated);
    }

    [Theory]
    [InlineData("/Spot")]
    [InlineData("[/Indexed /Spot 0 <00>]")]
    public void ColorantsOfImagesInNamedColorSpacesAreListed(string colorSpace)
    {
        var page = OpenHandWritten(
            "/Im Do",
            resources: "<< /XObject << /Im 5 0 R >> /ColorSpace << /Spot [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 0.8 0] /N 1 >>] >> >>",
            objects: HandWrittenPdf.Stream("\0", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace " + colorSpace)).Pages[0];

        var usage = PdfSeparations.GetColorants(page);

        Assert.Equal(["Gold"], usage.SpotColorants);
        Assert.Contains("Separation", usage.ColorSpaces);
        Assert.DoesNotContain("Spot", usage.ColorSpaces);
        Assert.Empty(usage.ProcessColorants);
    }

    [Fact]
    public void ColorantsThatAreNotAllReadAreReported()
    {
        var content = new StringBuilder();
        content.Insert(0, "0 0 m ", 1_000_000);
        content.Append("1 0 0 0 k 0 0 10 10 re f");
        var document = OpenHandWritten(content.ToString());

        Assert.True(PdfSeparations.GetColorants(document.Pages[0]).IsTruncated);
        Assert.Contains("too long", PdfPrintProductionReport.Create(document).Pages[0].Issues[^1], StringComparison.Ordinal);
        Assert.False(PdfSeparations.GetColorants(OpenHandWritten("0 0 10 10 re f").Pages[0]).IsTruncated);
    }

    [Theory]
    [InlineData("[0.0003 0.0003] 0 d")]
    [InlineData("[0.0003] 0 d")]
    [InlineData("[0.00048] 0 d")]
    public void TooShortDashesAreASolidLine(string dashes)
    {
        foreach (var dpi in new[] { 72, 300, 2400 })
        {
            using var solid = PdfRenderer.RenderPage(OpenHandWritten("0 5 m 10 5 l S", pageEntries: "/CropBox [0 0 10 10]").Pages[0], new PdfRenderOptions { Dpi = dpi });
            using var dashed = PdfRenderer.RenderPage(OpenHandWritten(dashes + " 0 5 m 10 5 l S", pageEntries: "/CropBox [0 0 10 10]").Pages[0], new PdfRenderOptions { Dpi = dpi });
            Assert.Equal(Pixel(solid, solid.Width / 2, solid.Height / 2), Pixel(dashed, solid.Width / 2, solid.Height / 2));
        }
    }

    [Fact]
    public void SharedFunctionsAreReadOnce()
    {
        // 14 levels of stitching functions that refer 8 times to the next one: 8^14 paths to the last one
        const int Levels = 14;
        var objects = new List<string>();
        for (var i = 0; i < Levels; i++)
        {
            objects.Add($"<< /FunctionType 3 /Domain [0 1] /Bounds [0.1 0.2 0.3 0.4 0.5 0.6 0.7] /Encode [0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1] /Functions [{string.Join(' ', Enumerable.Repeat($"{6 + i} 0 R", 8))}] >>");
        }

        objects.Add("<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >>");
        var document = OpenHandWritten("/S sh", "<< /Shading << /S << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function 5 0 R >> >> >>", objects: [.. objects]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Dpi = 72, MaxOperations = 100_000 });

        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
    }

    [Fact]
    public void FunctionsNestedTooDeeplyAreNotEvaluated()
    {
        // Each color space reads a chain of functions that ends with the chain of the previous one, already read
        const int Chains = 400;
        const int Length = 10;
        var content = new StringBuilder();
        var spaces = new StringBuilder();
        var objects = new List<string> { "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0] /C1 [0 1 0] /N 1 >>" };
        for (var chain = 0; chain < Chains; chain++)
        {
            for (var i = 0; i < Length; i++)
            {
                objects.Add($"<< /FunctionType 3 /Domain [0 1] /Bounds [] /Encode [0 1] /Functions [{5 + objects.Count - 1} 0 R] >>");
            }

            spaces.Append(System.Globalization.CultureInfo.InvariantCulture, $"/C{chain} [/Separation /Gold /DeviceRGB {5 + objects.Count - 1} 0 R] ");
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"/C{chain} cs 1 scn ");
        }

        content.Append("0 1 0 rg 0 0 100 100 re f");
        var document = OpenHandWritten(content.ToString(), $"<< /ColorSpace << {spaces} >> >>", objects: [.. objects]);

        using var image = PdfRenderer.RenderPage(document.Pages[0], new PdfRenderOptions { Dpi = 72 });

        AssertColor(Pixel(image, 50, 50), 0, 255, 0);
    }

    /// <summary>A color space that converts as DeviceRGB does, but is not DeviceRGB: its images take the conversion per pixel.</summary>
    private sealed class ConvertedAsDeviceRgbSpace : Rendering.Colors.RenderColorSpace
    {
        public override int ComponentCount => 3;

        public int ConversionCount { get; private set; }

        public override Rendering.Colors.RgbColor ToRgb(ReadOnlySpan<double> components)
        {
            ConversionCount++;
            return Rgb.ToRgb(components);
        }
    }
}
