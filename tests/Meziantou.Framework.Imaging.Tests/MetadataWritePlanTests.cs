using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>Save-time metadata policy and validation of caller-supplied payloads.</summary>
public sealed class MetadataWritePlanTests
{
    private static readonly Size Canvas = new(4, 3);

    // The other formats store a content light level, a mastering display color volume or the shape of the pixels
    private static readonly ImageFormat[] FormatsWithoutHighDynamicRangeFields = [.. Enum.GetValues<ImageFormat>().Where(format => format is not (ImageFormat.Unknown or ImageFormat.Custom or ImageFormat.Avif or ImageFormat.Heic or ImageFormat.Png or ImageFormat.Gif or ImageFormat.Dpx))];

    [Fact]
    public void ValidIccProfilePassesValidation()
    {
        Assert.True(MetadataValidation.TryValidateIccProfile(IccTestBlobs.Create("RGB "), out var error), error);
        Assert.Equal(IccProfileColorSpace.Rgb, new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB "))).ColorSpace);
        Assert.Equal(IccProfileColorSpace.Gray, new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY"))).ColorSpace);
        Assert.Equal(IccProfileColorSpace.Cmyk, new IccProfile(new MetadataBlob(IccTestBlobs.Create("CMYK"))).ColorSpace);
        Assert.Equal(IccProfileColorSpace.Other, new IccProfile(new MetadataBlob(IccTestBlobs.Create("Lab "))).ColorSpace);
    }

    [Fact]
    public void MalformedIccProfilesAreDetected()
    {
        Assert.False(MetadataValidation.TryValidateIccProfile(new byte[100], out _));

        var wrongSize = IccTestBlobs.Create("RGB ");
        BinaryPrimitives.WriteUInt32BigEndian(wrongSize, (uint)wrongSize.Length + 1);
        Assert.False(MetadataValidation.TryValidateIccProfile(wrongSize, out var error));
        Assert.Contains("declares", error, StringComparison.Ordinal);

        var noSignature = IccTestBlobs.Create("RGB ");
        noSignature[36] = (byte)'x';
        Assert.False(MetadataValidation.TryValidateIccProfile(noSignature, out error));
        Assert.Contains("acsp", error, StringComparison.Ordinal);

        var tagOutside = IccTestBlobs.Create("RGB ");
        BinaryPrimitives.WriteUInt32BigEndian(tagOutside.AsSpan(128 + 4 + 8), 1000); // tag size
        Assert.False(MetadataValidation.TryValidateIccProfile(tagOutside, out error));
        Assert.Contains("outside the profile", error, StringComparison.Ordinal);

        var tooManyTags = IccTestBlobs.Create("RGB ");
        BinaryPrimitives.WriteUInt32BigEndian(tooManyTags.AsSpan(128), 100);
        Assert.False(MetadataValidation.TryValidateIccProfile(tooManyTags, out _));
    }

    [Fact]
    public void XmpPacketsMustBeUtf8()
    {
        Assert.True(MetadataValidation.TryValidateXmpPacket("<x:xmpmeta/>"u8, out _));
        Assert.False(MetadataValidation.TryValidateXmpPacket([], out _));
        Assert.False(MetadataValidation.TryValidateXmpPacket([0x3C, 0xFF, 0xFE], out _));
    }

    [Fact]
    public void NoMetadataOrStripWritesNothing()
    {
        Assert.Null(MetadataWritePlan.Create(null, ImageFormat.Png, MetadataHandling.Strict, Canvas).Exif);

        // Strip writes no optional metadata and therefore does not even validate it
        var metadata = CreateFullMetadata();
        metadata.IccProfile = new IccProfile(new MetadataBlob([1, 2, 3]));
        foreach (var format in new[] { ImageFormat.Png, ImageFormat.Gif, ImageFormat.Jpeg })
        {
            var plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strip, Canvas);
            Assert.Null(plan.IccProfile);
            Assert.Null(plan.Exif);
            Assert.Null(plan.XmpProfile);
            Assert.Null(plan.Resolution);
            Assert.Empty(plan.TextEntries);
        }
    }

    [Fact]
    public void PngStoresEverySupportedItem()
    {
        var metadata = CreateFullMetadata();
        var plan = MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, Canvas);
        Assert.Same(metadata.IccProfile, plan.IccProfile);
        Assert.Same(metadata.XmpProfile, plan.XmpProfile);
        Assert.Same(metadata.Resolution, plan.Resolution);
        Assert.Equal(metadata.TextEntries, plan.TextEntries);
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(plan.Exif)); // typed orientation is authoritative
    }

    [Fact]
    public void OrientationIsSynthesizedOnlyWhenNeeded()
    {
        var plain = new ImageMetadata();
        Assert.Null(MetadataWritePlan.Create(plain, ImageFormat.Png, MetadataHandling.Strict, Canvas).Exif);
        Assert.Null(MetadataWritePlan.Create(plain, ImageFormat.Jpeg, MetadataHandling.Strict, Canvas).Exif);

        var rotated = new ImageMetadata { Orientation = ExifOrientation.LeftBottom };
        Assert.Equal(ExifTiff.CreateMinimal(ExifOrientation.LeftBottom), MetadataWritePlan.Create(rotated, ImageFormat.Jpeg, MetadataHandling.Strict, Canvas).Exif);

        // An existing TopLeft profile is rewritten even if its stored tag says otherwise
        var stale = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(ExifTiff.CreateMinimal(ExifOrientation.RightTop))) };
        Assert.Equal(ExifOrientation.TopLeft, ExifTiff.ReadOrientation(MetadataWritePlan.Create(stale, ImageFormat.Png, MetadataHandling.Strict, Canvas).Exif));
    }

    [Fact]
    public void GifRejectsUnsupportedMetadataInStrictModeAndDropsItOtherwise()
    {
        AssertUnsupported(new ImageMetadata { Orientation = ExifOrientation.BottomRight }, ImageFormat.Gif, "EXIF orientation other than TopLeft");
        AssertUnsupported(new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(ExifTiff.CreateMinimal(ExifOrientation.TopLeft))) }, ImageFormat.Gif, "EXIF profile");
        AssertUnsupported(new ImageMetadata { XmpProfile = new XmpProfile(new MetadataBlob("<x>\0</x>"u8)) }, ImageFormat.Gif, "XMP packet with a NUL character (a GIF stores the packet as it is)");

        // An RGB profile and an XMP packet are stored (application extensions); GIF samples are RGB, also for gray pixels
        var rgb = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        Assert.Same(rgb, MetadataWritePlan.Create(new ImageMetadata { IccProfile = rgb }, ImageFormat.Gif, MetadataHandling.Strict, Canvas, PixelFormat.Gray8).IccProfile);
        AssertUnsupported(new ImageMetadata { IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY"))) }, ImageFormat.Gif, "ICC color profile declaring the Gray color space for Rgb24 pixels", PixelFormat.Gray8);
        AssertUnsupported(new ImageMetadata { Resolution = new ImageResolution(72, 72) }, ImageFormat.Gif, "resolution");
        AssertUnsupported(WithText(new ImageTextEntry("Title", "t")), ImageFormat.Gif, "text entry 'Title'");
        AssertUnsupported(WithText(new ImageTextEntry(ImageTextEntry.CommentKeyword, "c", "en")), ImageFormat.Jpeg, "text entry 'Comment'");
        AssertUnsupported(WithText(new ImageTextEntry(ImageTextEntry.CommentKeyword, "c", translatedKeyword: "Kommentar")), ImageFormat.Gif, "text entry 'Comment'");

        // GIF comments are read back as Latin-1: other characters cannot round-trip; any length is fine (sub-blocks)
        AssertUnsupported(WithText(new ImageTextEntry(ImageTextEntry.CommentKeyword, "snow \u2603")), ImageFormat.Gif, "text entry 'Comment'");
        Assert.Single(MetadataWritePlan.Create(WithText(new ImageTextEntry(ImageTextEntry.CommentKeyword, new string('\u00FF', 70_000))), ImageFormat.Gif, MetadataHandling.Strict, Canvas).TextEntries);

        var comment = new ImageTextEntry(ImageTextEntry.CommentKeyword, "kept");
        var metadata = CreateFullMetadata();
        metadata.TextEntries.Add(comment);
        var gif = MetadataWritePlan.Create(metadata, ImageFormat.Gif, MetadataHandling.DiscardUnsupported, Canvas);
        Assert.Equal([comment], gif.TextEntries);
        Assert.Null(gif.Exif);
        Assert.Same(metadata.IccProfile, gif.IccProfile);
        Assert.Same(metadata.XmpProfile, gif.XmpProfile);
    }

    [Theory]
    [InlineData("Title", true)]
    [InlineData("Creation Time", true)]
    [InlineData("Copyright ©", true)] // Latin-1
    [InlineData(" Title", false)]
    [InlineData("Title ", false)]
    [InlineData("Two  spaces", false)]
    [InlineData("Tab\tKeyword", false)]
    [InlineData("Ābc", false)] // outside Latin-1
    [InlineData("\u00A0nbsp", false)] // non-breaking space is not allowed
    public void PngKeywordsFollowTheSpecification(string keyword, bool supported)
    {
        var metadata = WithText(new ImageTextEntry(keyword, "value"));
        if (supported)
        {
            Assert.Single(MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, Canvas).TextEntries);
        }
        else
        {
            Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, Canvas));
            Assert.Empty(MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.DiscardUnsupported, Canvas).TextEntries);
        }
    }

    [Fact]
    public void PngKeywordLengthIsLimited()
    {
        Assert.True(MetadataWritePlan.FormatCapabilities.IsValidPngKeyword(new string('k', 79)));
        Assert.False(MetadataWritePlan.FormatCapabilities.IsValidPngKeyword(new string('k', 80)));
    }

    [Fact]
    public void PngTextEntriesMustBeEncodable()
    {
        Assert.True(MetadataWritePlan.FormatCapabilities.IsValidPngTextEntry(new ImageTextEntry("Title", "中文 😀", "zh-Hans-CN", "标题")));
        Assert.False(MetadataWritePlan.FormatCapabilities.IsValidPngTextEntry(new ImageTextEntry("XML:com.adobe.xmp", "<x/>")));
        Assert.False(MetadataWritePlan.FormatCapabilities.IsValidPngTextEntry(new ImageTextEntry("Title", "a\0b")));
        Assert.False(MetadataWritePlan.FormatCapabilities.IsValidPngTextEntry(new ImageTextEntry("Title", "\udc00")));
        Assert.False(MetadataWritePlan.FormatCapabilities.IsValidPngTextEntry(new ImageTextEntry("Title", "x", "en US")));
        Assert.False(MetadataWritePlan.FormatCapabilities.IsValidPngTextEntry(new ImageTextEntry("Title", "x", "en", "\ud800")));
    }

    [Fact]
    public void IccProfilesMustMatchTheWrittenPixelFormat()
    {
        var gray = new ImageMetadata { IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY"))) };
        Assert.NotNull(MetadataWritePlan.Create(gray, ImageFormat.Png, MetadataHandling.Strict, Canvas).IccProfile); // pixel format unknown
        Assert.NotNull(MetadataWritePlan.Create(gray, ImageFormat.Png, MetadataHandling.Strict, Canvas, PixelFormat.Gray16).IccProfile);
        Assert.Null(MetadataWritePlan.Create(gray, ImageFormat.Jpeg, MetadataHandling.DiscardUnsupported, Canvas, PixelFormat.Rgb24).IccProfile);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(gray, ImageFormat.Png, MetadataHandling.Strict, Canvas, PixelFormat.Rgba32));
        Assert.Equal("Metadata: ICC color profile declaring the Gray color space for Rgba32 pixels", exception.Feature);
    }

    [Fact]
    public void JpegSegmentSizeLimitsAreEnforced()
    {
        var xmp = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(new string('x', MetadataWritePlan.MaxJpegStandardXmpBytes + 1))));
        AssertUnsupported(new ImageMetadata { XmpProfile = xmp }, ImageFormat.Jpeg, "XMP packet larger than one JPEG APP1 segment (extended XMP)");
        Assert.Same(xmp, MetadataWritePlan.Create(new ImageMetadata { XmpProfile = xmp }, ImageFormat.Png, MetadataHandling.Strict, Canvas).XmpProfile);

        var fits = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(new string('x', MetadataWritePlan.MaxJpegStandardXmpBytes))));
        Assert.Same(fits, MetadataWritePlan.Create(new ImageMetadata { XmpProfile = fits }, ImageFormat.Jpeg, MetadataHandling.Strict, Canvas).XmpProfile);
    }

    [Fact]
    public void MalformedPayloadsThrowWhateverThePolicyExceptStrip()
    {
        foreach (var handling in new[] { MetadataHandling.Strict, MetadataHandling.DiscardUnsupported })
        {
            var icc = new ImageMetadata { IccProfile = new IccProfile(new MetadataBlob(new byte[200])) };
            Assert.Equal(ImageFormat.Png, Assert.Throws<InvalidImageContentException>(() => MetadataWritePlan.Create(icc, ImageFormat.Png, handling, Canvas)).Format);

            var exif = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob([.. "Exif\0\0"u8, .. ExifTiff.CreateMinimal(ExifOrientation.TopLeft)])) };
            Assert.Equal(ImageFormat.Jpeg, Assert.Throws<InvalidImageContentException>(() => MetadataWritePlan.Create(exif, ImageFormat.Jpeg, handling, Canvas)).Format);

            var xmp = new ImageMetadata { XmpProfile = new XmpProfile(new MetadataBlob([0xFF])) };
            Assert.Throws<InvalidImageContentException>(() => MetadataWritePlan.Create(xmp, ImageFormat.Png, handling, Canvas));
        }

        // A format that cannot store the payload never validates it: discarding wins
        var unsupported = new ImageMetadata { IccProfile = new IccProfile(new MetadataBlob(new byte[200])) };
        Assert.Null(MetadataWritePlan.Create(unsupported, ImageFormat.Qoi, MetadataHandling.DiscardUnsupported, Canvas).IccProfile);
    }

    [Fact]
    public void ExifDimensionsAreReconciledWithTheCanvas()
    {
        var exif = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 1)).ExifIfd(TiffBuilder.Short(0xA002, 640), TiffBuilder.Short(0xA003, 480)).Build();
        var metadata = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(exif)), Orientation = ExifOrientation.BottomLeft };
        var plan = MetadataWritePlan.Create(metadata, ImageFormat.Jpeg, MetadataHandling.Strict, Canvas);
        Assert.Equal(((uint)Canvas.Width, (uint)Canvas.Height), ExifTiff.ReadPixelDimensions(plan.Exif));
        Assert.Equal(ExifOrientation.BottomLeft, ExifTiff.ReadOrientation(plan.Exif));
        Assert.Equal((640u, 480u), ExifTiff.ReadPixelDimensions(metadata.ExifProfile.Data.Span)); // the source profile is unchanged
    }

    [Theory]
    [InlineData("""<rdf:Description rdf:about="" xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:exif="http://ns.adobe.com/exif/1.0/" tiff:Orientation="6" tiff:ImageWidth = '640' tiff:ImageLength="480" exif:PixelXDimension="640" exif:PixelYDimension="480" tiff:Make="a &gt; b"/>""",
                """<rdf:Description rdf:about="" xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:exif="http://ns.adobe.com/exif/1.0/" tiff:Orientation="1" tiff:ImageWidth = '4' tiff:ImageLength="3" exif:PixelXDimension="4" exif:PixelYDimension="3" tiff:Make="a &gt; b"/>""")]
    [InlineData("""<rdf:Description xmlns:t="http://ns.adobe.com/tiff/1.0/"><t:Make>x</t:Make><t:Orientation>6</t:Orientation></rdf:Description><rdf:Description xmlns:e="http://ns.adobe.com/exif/1.0/"><e:PixelXDimension title=">"> 640 </e:PixelXDimension></rdf:Description>""",
                """<rdf:Description xmlns:t="http://ns.adobe.com/tiff/1.0/"><t:Make>x</t:Make><t:Orientation>1</t:Orientation></rdf:Description><rdf:Description xmlns:e="http://ns.adobe.com/exif/1.0/"><e:PixelXDimension title=">">4</e:PixelXDimension></rdf:Description>""")]
    // Prefixes declared again, a declaration after its use, a value and a namespace with references, and a CDATA section
    [InlineData("""<rdf:Description xmlns:a="http://ns.example.com/" xmlns="http://ns.adobe.com/tiff/1.0/" Orientation="6"><Orientation>6</Orientation><a:Orientation>6</a:Orientation><a:Orientation xmlns:a="http://ns.adobe.com/tiff/1.0/">6</a:Orientation><Orientation xmlns="">6</Orientation></rdf:Description>""",
                """<rdf:Description xmlns:a="http://ns.example.com/" xmlns="http://ns.adobe.com/tiff/1.0/" Orientation="6"><Orientation>1</Orientation><a:Orientation>6</a:Orientation><a:Orientation xmlns:a="http://ns.adobe.com/tiff/1.0/">1</a:Orientation><Orientation xmlns="">6</Orientation></rdf:Description>""")]
    [InlineData("""<R:Description t:Orientation="&#x36;" t:ImageWidth="&#52;" t:ImageLength="&#x33;" xmlns:t="http://ns.adobe.com/tif&#102;/1.0/" xmlns:e="http://ns.adobe.com/exif/1.0/" xmlns:R="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><e:PixelXDimension>6<!-- 4 -->40</e:PixelXDimension><e:PixelYDimension><![CDATA[<3>]]></e:PixelYDimension></R:Description>""",
                """<R:Description t:Orientation="1" t:ImageWidth="&#52;" t:ImageLength="&#x33;" xmlns:t="http://ns.adobe.com/tif&#102;/1.0/" xmlns:e="http://ns.adobe.com/exif/1.0/" xmlns:R="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><e:PixelXDimension>4</e:PixelXDimension><e:PixelYDimension>3</e:PixelYDimension></R:Description>""")]
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/"><tiff:Orientation></tiff:Orientation></rdf:Description>""",
                """<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/"><tiff:Orientation>1</tiff:Orientation></rdf:Description>""")]
    public void TheXmpPropertiesThatDescribeTheFileAreReconciled(string description, string expected)
    {
        foreach (var lineBreak in new[] { "\n", "\r\n", "\r" })
        {
            foreach (var prefix in new[] { "", "\uFEFF", "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n<!-- \u00E9 \U0001F600 -->" })
            {
                var packet = CreateXmp(description, prefix, lineBreak);
                Assert.Equal(CreateXmp(expected, prefix, lineBreak), Reconcile(packet, ExifOrientation.TopLeft));

                // A packet that agrees with the image is not copied
                var profile = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(CreateXmp(expected, prefix, lineBreak))));
                Assert.Same(profile, XmpPacketReconciler.Reconcile(profile, ExifOrientation.TopLeft, Canvas));
            }
        }
    }

    [Theory]
    [InlineData("""<rdf:Description xmlns:dc="http://purl.org/dc/elements/1.1/" dc:format="image/jpeg"/>""")]
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.example.com/tiff" tiff:Orientation="6"/>""")]
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:o="http://ns.example.com/" o:Orientation="6" Orientation="6"/>""")]
    // The document that the image is made from
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:m="http://ns.adobe.com/xap/1.0/mm/"><m:DerivedFrom rdf:parseType="Resource"><tiff:Orientation>6</tiff:Orientation></m:DerivedFrom></rdf:Description>""")]
    // A value with qualifiers
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/"><tiff:Orientation rdf:parseType="Resource"><rdf:value>6</rdf:value></tiff:Orientation></rdf:Description>""")]
    // Not well-formed
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6">""")]
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6" title="&unknown;"/>""")]
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6" undeclared:title=""/>""")]
    [InlineData("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6" tiff:Orientation="6"/>""")]
    // The list of a file without gain map
    [InlineData("""<rdf:Description xmlns:C="http://ns.google.com/photos/1.0/container/" xmlns:I="http://ns.google.com/photos/1.0/container/item/"><C:Directory><rdf:Seq><rdf:li rdf:parseType="Resource"><C:Item I:Semantic="Primary"/></rdf:li></rdf:Seq></C:Directory></rdf:Description>""")]
    // The parameters of a gain map image
    [InlineData("""<rdf:Description xmlns:hdrgm="http://ns.adobe.com/hdr-gain-map/1.0/" xmlns:C="http://ns.google.com/photos/1.0/container/" hdrgm:Version="1.0" hdrgm:GainMapMax="2"/>""")]
    public void TheOtherXmpPropertiesAreKeptByteForByte(string description)
    {
        var packet = CreateXmp(description, "", "\n");
        Assert.Equal(packet, Reconcile(packet, ExifOrientation.TopLeft));
    }

    [Fact]
    public void AnXmpPacketWithADocumentTypeDeclarationIsKept()
    {
        var packet = CreateXmp("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6"/>""", "<!DOCTYPE x:xmpmeta>", "\n");
        Assert.Equal(packet, Reconcile(packet, ExifOrientation.TopLeft));
    }

    [Fact]
    public void TheXmpPropertiesOfAMissingGainMapAreRemoved()
    {
        const string Namespaces = """xmlns:h="http://ns.adobe.com/hdr-gain-map/1.0/" xmlns:C="http://ns.google.com/photos/1.0/container/" xmlns:I="http://ns.google.com/photos/1.0/container/item/" xmlns:tiff="http://ns.adobe.com/tiff/1.0/" """;
        const string Attributes = """<C:Item I:Semantic="GainMap" I:Length="761"/>""";
        const string Elements = """<C:Item><I:Length>761</I:Length><I:Semantic>GainMap</I:Semantic></C:Item>""";
        foreach (var item in new[] { Attributes, Elements })
        {
            var packet = CreateXmp($"""<rdf:Description {Namespaces}h:Version="1.0" tiff:Orientation="8" h:HDRCapacityMax="2"><h:Gamma/><tiff:Make>x</tiff:Make><C:Directory><rdf:Seq><rdf:li rdf:parseType="Resource">{item}</rdf:li></rdf:Seq></C:Directory></rdf:Description>""", "", "\n");
            Assert.Equal(CreateXmp($"""<rdf:Description {Namespaces.TrimEnd()} tiff:Orientation="1"><tiff:Make>x</tiff:Make></rdf:Description>""", "", "\n"), Reconcile(packet, ExifOrientation.TopLeft));
        }
    }

    [Theory]
    [InlineData(ImageFormat.Tiff)]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.WebP)]
    [InlineData(ImageFormat.Gif)]
    [InlineData(ImageFormat.JpegXl)]
    [InlineData(ImageFormat.Jpeg2000)]
    [InlineData(ImageFormat.JpegXr)]
    [InlineData(ImageFormat.Psd)]
    [InlineData(ImageFormat.Dng)]
    public void AnImageThatIsUprightHasNoOtherOrientationInItsXmpPacket(ImageFormat format)
    {
        // Some readers use the orientation of the XMP packet when the file has no other one: the photo would be turned twice
        using var image = new Image<Rgb24>(16, 8);
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(CreateXmp("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6" tiff:ImageWidth="16" tiff:ImageLength="8"/>""", "", "\n"))));
        image.AutoOrient(XunitCancellationToken);
        using var stream = new MemoryStream();
        image.Save(stream, ImageEncoder.Create(format));
        using var saved = Image.Load(stream.ToArray());
        Assert.Equal(new Size(8, 16), saved.Size);
        Assert.Equal(CreateXmp("""<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="1" tiff:ImageWidth="8" tiff:ImageLength="16"/>""", "", "\n"), Encoding.UTF8.GetString(saved.Metadata.XmpProfile!.Data.Span));
    }

    [Fact]
    public void TheTextsAroundARemovedXmpPropertyAreNotJoinedIntoTheEndOfACDataSection()
    {
        // ]]> in a text is not well-formed
        const string Namespaces = """xmlns:h="http://ns.adobe.com/hdr-gain-map/1.0/" xmlns:C="http://ns.google.com/photos/1.0/container/" xmlns:I="http://ns.google.com/photos/1.0/container/item/" """;
        const string Directory = """<C:Directory><C:Item I:Semantic="GainMap"/></C:Directory>""";
        var packet = CreateXmp($"<rdf:Description {Namespaces}>]]<h:a/>{Directory}>]<h:a/>]>]<h:a/>a</rdf:Description>", "", "\n");
        Assert.Equal(CreateXmp($"<rdf:Description {Namespaces}>]]&gt;]&#93;>]a</rdf:Description>", "", "\n"), Reconcile(packet, ExifOrientation.TopLeft));
    }

    private static string CreateXmp(string description, string prefix, string lineBreak)
        => $"{prefix}<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">{lineBreak} <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">{lineBreak}{lineBreak}  {description}{lineBreak} </rdf:RDF></x:xmpmeta>{lineBreak}";

    private static string Reconcile(string packet, ExifOrientation orientation)
        => Encoding.UTF8.GetString(XmpPacketReconciler.Reconcile(new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(packet))), orientation, Canvas).Data.Span);

    [Fact]
    public void AResolutionThatTheExifDataStoresIsNotLost()
    {
        var exif = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Rational(0x011A, 72, 1), TiffBuilder.Rational(0x011B, 72, 1)).Build();
        var metadata = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(exif)), Resolution = new ImageResolution(300, 300) };
        foreach (var format in new[] { ImageFormat.WebP, ImageFormat.Avif, ImageFormat.Heic, ImageFormat.JpegXl })
        {
            var plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas);
            Assert.Null(plan.Resolution);
            Assert.Equal(metadata.Resolution, ExifTiff.ReadResolution(plan.Exif));

            // EXIF data without a resolution gets none
            AssertUnsupported(new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(ExifTiff.CreateMinimal(ExifOrientation.TopLeft))), Resolution = metadata.Resolution }, format, "resolution");
        }

        // The densities of a JFIF segment are 16-bit integers
        metadata.Resolution = new ImageResolution(100_000, 100_000);
        var jpeg = MetadataWritePlan.Create(metadata, ImageFormat.Jpeg, MetadataHandling.Strict, Canvas);
        Assert.Null(jpeg.Resolution);
        Assert.Equal(metadata.Resolution, ExifTiff.ReadResolution(jpeg.Exif));
        Assert.Equal(exif, metadata.ExifProfile.Data.ToArray());
    }

    [Fact]
    public void ExifDataThatFillsItsJpegSegmentKeepsItsResolution()
    {
        // The new values take 16 bytes: they are written when they fit the segment
        var resolution = new ImageResolution(300, 300);
        foreach (var (length, expected) in new[] { (MetadataWritePlan.MaxJpegExifBytes, 72), (MetadataWritePlan.MaxJpegExifBytes - 16, 72), (MetadataWritePlan.MaxJpegExifBytes - 17, 300) })
        {
            using var image = new Image<Rgb24>(8, 8);
            image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(CreateExif(length)));
            image.Metadata.Orientation = ExifOrientation.RightTop;
            image.Metadata.Resolution = resolution;
            using var stream = new MemoryStream();
            image.Save(stream, new JpegEncoder());
            using var saved = Image.Load(stream.ToArray());
            Assert.Equal(resolution, saved.Metadata.Resolution);
            Assert.Equal(ExifOrientation.RightTop, saved.Metadata.Orientation);
            Assert.Equal(new ImageResolution(expected, expected), ExifTiff.ReadResolution(saved.Metadata.ExifProfile!.Data.Span));
        }

        var metadata = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(CreateExif(MetadataWritePlan.MaxJpegExifBytes + 1))), Resolution = resolution };
        AssertUnsupported(metadata, ImageFormat.Jpeg, "EXIF profile larger than one JPEG APP1 segment");

        static byte[] CreateExif(int length)
        {
            TiffEntry[] entries = [TiffBuilder.Short(0x0112, 1), TiffBuilder.Rational(0x011A, 72, 1), TiffBuilder.Rational(0x011B, 72, 1), TiffBuilder.Short(0x0128, 2)];
            var data = new TiffBuilder(bigEndian: true).Ifd0(entries).Build();
            return [.. data, .. new byte[length - data.Length]];
        }
    }

    [Fact]
    public void AnXmpPacketThatFillsItsJpegSegmentKeepsItsDimensions()
    {
        const string Description = """<rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6" tiff:ImageWidth="4" tiff:ImageLength="3"/>""";
        var packet = CreateXmp(Description, "", "\n");
        packet += new string(' ', MetadataWritePlan.MaxJpegStandardXmpBytes - packet.Length);
        var size = new Size(100, 200);
        var metadata = new ImageMetadata { XmpProfile = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(packet))) };
        var plan = MetadataWritePlan.Create(metadata, ImageFormat.Jpeg, MetadataHandling.Strict, size);
        Assert.Equal(packet.Replace("Orientation=\"6\"", "Orientation=\"1\"", StringComparison.Ordinal), Encoding.UTF8.GetString(plan.XmpProfile!.Data.Span));

        // The dimensions are written when they fit the segment, and in the formats without a limit
        var expected = packet.Replace("Orientation=\"6\" tiff:ImageWidth=\"4\" tiff:ImageLength=\"3\"", "Orientation=\"1\" tiff:ImageWidth=\"100\" tiff:ImageLength=\"200\"", StringComparison.Ordinal);
        Assert.Equal(expected, Encoding.UTF8.GetString(MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, size).XmpProfile!.Data.Span));
        metadata.XmpProfile = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(packet[..^4])));
        Assert.Equal(expected[..^4], Encoding.UTF8.GetString(MetadataWritePlan.Create(metadata, ImageFormat.Jpeg, MetadataHandling.Strict, size).XmpProfile!.Data.Span));

        metadata.XmpProfile = new XmpProfile(new MetadataBlob(Encoding.UTF8.GetBytes(packet + " ")));
        AssertUnsupported(metadata, ImageFormat.Jpeg, "XMP packet larger than one JPEG APP1 segment (extended XMP)");
    }

    [Fact]
    public void UnrepresentableResolutionFollowsThePolicy()
    {
        var metadata = new ImageMetadata { Resolution = new ImageResolution(1e15, 72) };
        AssertUnsupported(metadata, ImageFormat.Png, "resolution (outside the range of the format's integer density fields)");
        AssertUnsupported(metadata, ImageFormat.Jpeg, "resolution (outside the range of the format's integer density fields)");
        Assert.Null(MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.DiscardUnsupported, Canvas).Resolution);
    }

    [Fact]
    public void SourceFormatNeverSelectsTheOutput()
    {
        var metadata = new ImageMetadata { SourceFormat = ImageFormat.Gif, Resolution = new ImageResolution(72, 72) };
        Assert.Same(metadata.Resolution, MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, Canvas).Resolution);
        metadata.SourceFormat = ImageFormat.Png;
        Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, ImageFormat.Gif, MetadataHandling.Strict, Canvas));
    }

    [Theory]
    [InlineData(9, 16)] // BT.2020 primaries, PQ
    [InlineData(9, 18)] // BT.2020 primaries, HLG
    [InlineData(12, 13)] // Display P3 primaries with the sRGB transfer function
    [InlineData(1, 1)] // BT.709 primaries with the BT.709 transfer function
    [InlineData(1, 8)] // BT.709 primaries, linear
    [InlineData(2, 16)] // unspecified primaries, PQ
    [InlineData(9, 2)] // BT.2020 primaries, unspecified transfer function
    [InlineData(0, 13)] // reserved primaries
    public void CicpDescriptionThatIsNotSrgbEquivalentIsUnsupportedMetadata(int colorPrimaries, int transferCharacteristics)
    {
        // These formats do not store the description: without it the samples would be displayed as sRGB
        var metadata = new ImageMetadata { Cicp = new CicpColorDescription((byte)colorPrimaries, (byte)transferCharacteristics, matrixCoefficients: 1, fullRange: false) };
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Gif, ImageFormat.WebP })
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas));
            Assert.Equal(format, exception.Format);
            Assert.StartsWith("Metadata: CICP", exception.Feature);
            Assert.Contains("DiscardUnsupported", exception.Message, StringComparison.Ordinal);

            // Dropping the description is an explicit choice
            _ = MetadataWritePlan.Create(metadata, format, MetadataHandling.DiscardUnsupported, Canvas);
            _ = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strip, Canvas);
        }

        // PNG stores it in a cICP chunk, unless an ICC profile is written, which then describes the colors
        Assert.Same(metadata.Cicp, MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, Canvas).Cicp);
        var withProfile = new ImageMetadata { Cicp = metadata.Cicp, IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB "))) };
        Assert.Null(MetadataWritePlan.Create(withProfile, ImageFormat.Png, MetadataHandling.Strict, Canvas).Cicp);
    }

    [Theory]
    [InlineData(1, 13)] // BT.709 primaries, sRGB transfer function: sRGB
    [InlineData(1, 2)] // unspecified transfer function
    [InlineData(2, 13)] // unspecified primaries
    [InlineData(2, 2)] // nothing specified
    public void SrgbEquivalentCicpDescriptionNeverThrows(int colorPrimaries, int transferCharacteristics)
    {
        // The matrix coefficients and the range describe the encoded source and are already applied: they never matter
        foreach (var (matrixCoefficients, fullRange) in new[] { (0, true), (1, false), (6, false), (9, true), (2, false) })
        {
            var metadata = new ImageMetadata { Cicp = new CicpColorDescription((byte)colorPrimaries, (byte)transferCharacteristics, (byte)matrixCoefficients, fullRange) };
            foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Gif })
            {
                foreach (var handling in new[] { MetadataHandling.Strict, MetadataHandling.DiscardUnsupported, MetadataHandling.Strip })
                {
                    _ = MetadataWritePlan.Create(metadata, format, handling, Canvas);
                }
            }
        }
    }

    [Fact]
    public void LightLevelsMasteringDisplayAndPixelShapeAreUnsupportedMetadataWhereNoFieldStoresThem()
    {
        foreach (var format in FormatsWithoutHighDynamicRangeFields)
        {
            // OpenEXR and Radiance HDR store linear light only: an sRGB label would be the first item they cannot store
            var transfer = format is ImageFormat.OpenExr or ImageFormat.Radiance ? ColorTransferFunction.Linear : ColorTransferFunction.Srgb;
            var lightLevel = new ImageMetadata { ContentLightLevel = new ContentLightLevel(1000, 400), TransferFunction = transfer };
            var display = new ImageMetadata { MasteringDisplay = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50), TransferFunction = transfer };
            var wide = new ImageMetadata { PixelAspectRatio = new PixelAspectRatio(2, 1), TransferFunction = transfer };
            AssertUnsupported(lightLevel, format, "content light level");
            AssertUnsupported(display, format, "mastering display color volume");
            AssertUnsupported(wide, format, "pixel aspect ratio");

            var plan = MetadataWritePlan.Create(new ImageMetadata { ContentLightLevel = lightLevel.ContentLightLevel, MasteringDisplay = display.MasteringDisplay, PixelAspectRatio = wide.PixelAspectRatio }, format, MetadataHandling.DiscardUnsupported, Canvas);
            Assert.Null(plan.ContentLightLevel);
            Assert.Null(plan.MasteringDisplay);
            Assert.Null(plan.PixelAspectRatio);

            // Square pixels are what a format without a field for their shape stores: nothing is lost
            var square = MetadataWritePlan.Create(new ImageMetadata { PixelAspectRatio = new PixelAspectRatio(3, 3), TransferFunction = transfer }, format, MetadataHandling.Strict, Canvas);
            Assert.Null(square.PixelAspectRatio);
        }
    }

    [Fact]
    public void DpxStoresTheOrientationThePixelShapeAndTheTransfersOfItsTables()
    {
        var metadata = new ImageMetadata { Orientation = ExifOrientation.RightTop, PixelAspectRatio = new PixelAspectRatio(2, 1), Cicp = new CicpColorDescription(1, 1, 0, fullRange: true) };
        var plan = MetadataWritePlan.Create(metadata, ImageFormat.Dpx, MetadataHandling.Strict, Canvas);
        Assert.Equal(ExifOrientation.RightTop, plan.Orientation);
        Assert.Equal(new PixelAspectRatio(2, 1), plan.PixelAspectRatio);
        Assert.Equal(new CicpColorDescription(1, 1, 0, fullRange: true), plan.Cicp);
        Assert.Equal(ColorTransferFunction.Linear, MetadataWritePlan.Create(new ImageMetadata { TransferFunction = ColorTransferFunction.Linear }, ImageFormat.Dpx, MetadataHandling.Strict, Canvas).TransferFunction);

        // A description Tables 5A and 5B have no code for, and the light levels, are metadata the format cannot store
        AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(9, 16, 0, fullRange: true) }, ImageFormat.Dpx, "CICP color description (the samples would be read as sRGB)");
        AssertUnsupported(new ImageMetadata { ContentLightLevel = new ContentLightLevel(1000, 400) }, ImageFormat.Dpx, "content light level");
        AssertUnsupported(new ImageMetadata { MasteringDisplay = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50) }, ImageFormat.Dpx, "mastering display color volume");
    }

    [Theory]
    [InlineData(ImageFormat.OpenExr, "OpenEXR")]
    [InlineData(ImageFormat.Radiance, "Radiance HDR")]
    public void LinearOnlyFormatsStoreLinearLightOnly(ImageFormat format, string name)
    {
        // The samples are linear light: the transfer function of another label would change their meaning
        var plan = MetadataWritePlan.Create(new ImageMetadata { TransferFunction = ColorTransferFunction.Linear }, format, MetadataHandling.Strict, Canvas);
        Assert.Equal(ColorTransferFunction.Linear, plan.TransferFunction);
        Assert.Null(plan.Cicp);
        AssertUnsupported(new ImageMetadata(), format, $"sRGB transfer function ({name} stores linear-light samples: sRGB-encoded samples would be read as linear light)");
        AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(9, 16, 0, fullRange: true) }, format, $"CICP color description other than linear BT.709, BT.2020 or P3 primaries ({name} stores linear-light samples)");
        AssertUnsupported(new ImageMetadata { TransferFunction = ColorTransferFunction.Linear, IccProfile = IccProfile.Srgb }, format, "ICC color profile");

        // Linear BT.2020, DCI-P3 and Display P3 are written as chromaticities, whatever the transfer function label
        foreach (byte primaries in new byte[] { 9, 11, 12 })
        {
            var cicp = new CicpColorDescription(primaries, 8, 0, fullRange: true);
            Assert.Same(cicp, MetadataWritePlan.Create(new ImageMetadata { Cicp = cicp }, format, MetadataHandling.Strict, Canvas).Cicp);
        }

        Assert.Null(MetadataWritePlan.Create(new ImageMetadata(), format, MetadataHandling.DiscardUnsupported, Canvas).Cicp);
    }

    public static TheoryData<byte, ColorTransferFunction> WideLinearDescriptions => new()
    {
        { 9, ColorTransferFunction.Linear },
        { 9, ColorTransferFunction.Srgb },
        { 12, ColorTransferFunction.Linear },
        { 12, ColorTransferFunction.Srgb },
        { 11, ColorTransferFunction.Linear },
        { 4, ColorTransferFunction.Linear },
    };

    [Theory]
    [MemberData(nameof(WideLinearDescriptions))]
    public void LinearSamplesOfOtherPrimariesAreStoredOrRejected(byte primaries, ColorTransferFunction label)
    {
        // Linear BT.2020 or P3 is not the linear sRGB of the label (ITU-T H.273: the transfer characteristics 8 are linear, the
        // primaries are another code point): a format that has no field for the primaries would relabel the samples
        var cicp = new CicpColorDescription(primaries, 8, 0, fullRange: true);
        var metadata = new ImageMetadata { Cicp = cicp, TransferFunction = label };
        foreach (var format in Enum.GetValues<ImageFormat>().Where(format => format is not (ImageFormat.Unknown or ImageFormat.Custom)))
        {
            foreach (var pixelFormat in new[] { PixelFormat.Rgb24, PixelFormat.RgbaFloat })
            {
                var stored = format switch
                {
                    ImageFormat.Avif or ImageFormat.Heic or ImageFormat.Png => true,
                    ImageFormat.OpenExr or ImageFormat.Radiance or ImageFormat.JpegXl => primaries is 9 or 11 or 12,
                    ImageFormat.Ktx2 => primaries is 9 or 12,
                    _ => false,
                };
                if (stored)
                {
                    Assert.Same(cicp, MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas, pixelFormat).Cicp);
                }
                else
                {
                    var exception = Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas, pixelFormat));
                    Assert.StartsWith("Metadata: ", exception.Feature, StringComparison.Ordinal);
                    Assert.Null(MetadataWritePlan.Create(metadata, format, MetadataHandling.DiscardUnsupported, Canvas, pixelFormat).Cicp);
                }
            }
        }
    }

    [Theory]
    [InlineData(1, 8, ColorTransferFunction.Srgb)]
    [InlineData(1, 8, ColorTransferFunction.Linear)]
    [InlineData(2, 8, ColorTransferFunction.Srgb)]
    [InlineData(2, 2, ColorTransferFunction.Linear)]
    [InlineData(1, 2, ColorTransferFunction.Linear)]
    public void ALinearBt709DescriptionIsTheLinearLabel(byte primaries, byte transfer, ColorTransferFunction label)
    {
        // The matrix coefficients and the range describe the encoded source: they never matter
        foreach (var (matrix, fullRange) in new[] { ((byte)0, true), ((byte)1, false) })
        {
            var metadata = new ImageMetadata { Cicp = new CicpColorDescription(primaries, transfer, matrix, fullRange), TransferFunction = label };
            foreach (var (format, pixelFormat) in new[]
            {
                (ImageFormat.Qoi, PixelFormat.Rgb24), (ImageFormat.JpegXl, PixelFormat.Rgb24), (ImageFormat.Dpx, PixelFormat.Rgb24), (ImageFormat.Ktx2, PixelFormat.Rgb24),
                (ImageFormat.Dng, PixelFormat.Rgb24), (ImageFormat.Dng, PixelFormat.RgbaFloat), (ImageFormat.Tiff, PixelFormat.RgbaFloat), (ImageFormat.Tiff, PixelFormat.GrayHalf),
                (ImageFormat.Psd, PixelFormat.RgbaFloat), (ImageFormat.JpegXr, PixelFormat.RgbaHalf), (ImageFormat.OpenExr, PixelFormat.RgbaHalf), (ImageFormat.Radiance, PixelFormat.RgbaFloat),
            })
            {
                Assert.Equal(ColorTransferFunction.Linear, MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas, pixelFormat).TransferFunction);
            }

            // Their samples are read as sRGB
            foreach (var format in new[] { ImageFormat.Tiff, ImageFormat.Psd, ImageFormat.Jpeg, ImageFormat.Bmp, ImageFormat.WebP, ImageFormat.Tga, ImageFormat.Pnm, ImageFormat.Jpeg2000, ImageFormat.JpegXr })
            {
                Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas, PixelFormat.Rgb24));
            }
        }
    }

    [Theory]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.Avif)]
    [InlineData(ImageFormat.Heic)]
    public void TheLinearLabelIsRedundantWithAStoredLinearDescription(ImageFormat format)
    {
        foreach (var primaries in new byte[] { 1, 2, 9, 12 })
        {
            var cicp = new CicpColorDescription(primaries, 8, 0, fullRange: true);
            var plan = MetadataWritePlan.Create(new ImageMetadata { Cicp = cicp, TransferFunction = ColorTransferFunction.Linear }, format, MetadataHandling.Strict, Canvas);
            Assert.Same(cicp, plan.Cicp);
            Assert.Equal(ColorTransferFunction.Srgb, plan.TransferFunction);
        }

        // Nothing else says that the samples are linear: no description, one without transfer function or with another one,
        // and an ICC profile, which describes the colors in the place of the description
        const string Feature = "linear transfer function (linear-light samples would be read as sRGB)";
        AssertUnsupported(new ImageMetadata { TransferFunction = ColorTransferFunction.Linear }, format, Feature);
        foreach (var transfer in new byte[] { 1, 2, 13, 16, 18 })
        {
            AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(1, transfer, 0, fullRange: true), TransferFunction = ColorTransferFunction.Linear }, format, Feature);
        }

        AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(9, 8, 0, fullRange: true), IccProfile = IccProfile.Srgb, TransferFunction = ColorTransferFunction.Linear }, format, Feature);
    }

    [Fact]
    public void FloatingPointTiffStoresLinearBt709Only()
    {
        // sRGB, or unspecified, like an image without description: TIFF would relabel the samples as linear light
        foreach (var transfer in new byte[] { 13, 2 })
        {
            AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(1, transfer, 0, fullRange: true) }, ImageFormat.Tiff, "sRGB transfer function (floating-point TIFF samples without an ICC profile are read as linear light)", PixelFormat.RgbaFloat);
        }

        foreach (var (primaries, transfer) in new (byte, byte)[] { (9, 8), (12, 8), (1, 1), (9, 16), (1, 18), (12, 13) })
        {
            AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(primaries, transfer, 0, fullRange: true) }, ImageFormat.Tiff, "CICP color description (the samples would be read as linear sRGB)", PixelFormat.RgbaFloat);
        }

        AssertUnsupported(new ImageMetadata { Cicp = new CicpColorDescription(1, 13, 0, fullRange: true), TransferFunction = ColorTransferFunction.Linear }, ImageFormat.Tiff, "CICP color description (the samples would be read as linear sRGB)", PixelFormat.RgbaFloat);

        // A written profile describes the samples in the place of the description
        var profiled = new ImageMetadata { Cicp = new CicpColorDescription(9, 16, 0, fullRange: true), IccProfile = IccProfile.Srgb };
        Assert.Same(profiled.IccProfile, MetadataWritePlan.Create(profiled, ImageFormat.Tiff, MetadataHandling.Strict, Canvas, PixelFormat.RgbaFloat).IccProfile);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    [InlineData(12)]
    public void LinearDescriptionsRoundTripThroughTheFormatsThatStoreThem(byte primaries)
    {
        var cicp = new CicpColorDescription(primaries, 8, 0, fullRange: true);
        foreach (var encoder in new ImageEncoder[] { new PngEncoder(), new AvifEncoder(), new HeicEncoder(), new JpegXlEncoder() })
        {
            using var image = new Image<Rgba32>(16, 16, new Rgba32(100, 50, 20));
            image.Metadata.TransferFunction = ColorTransferFunction.Linear;
            image.Metadata.Cicp = cicp;
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            using var decoded = Image.Load(stream.ToArray());
            if (encoder is JpegXlEncoder && primaries == 1)
            {
                Assert.Equal(ColorTransferFunction.Linear, decoded.Metadata.TransferFunction);
                Assert.Null(decoded.Metadata.Cicp);
            }
            else
            {
                Assert.Equal((primaries, (byte)8), (decoded.Metadata.Cicp!.ColorPrimaries, decoded.Metadata.Cicp.TransferCharacteristics));
            }
        }

        foreach (var encoder in new ImageEncoder[] { new TiffEncoder(), new DpxEncoder(), new OpenExrEncoder(), new RadianceEncoder() })
        {
            foreach (var label in Enum.GetValues<ColorTransferFunction>())
            {
                using var image = new Image<RgbaFloat>(2, 2, new RgbaFloat(0.5f, 0.3f, 0.2f, 1));
                image.Metadata.TransferFunction = label;
                image.Metadata.Cicp = cicp;
                using var stream = new MemoryStream();
                if (primaries != 1 && encoder is (TiffEncoder or DpxEncoder))
                {
                    Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, encoder));
                    Assert.Equal(0, stream.Length);
                    continue;
                }

                image.Save(stream, encoder);
                using var decoded = Image.Load(stream.ToArray());
                Assert.Equal(primaries == 1 ? ColorTransferFunction.Linear : ColorTransferFunction.Srgb, decoded.Metadata.TransferFunction);
                Assert.Equal(primaries == 1 ? null : cicp, decoded.Metadata.Cicp);
            }
        }
    }

    [Fact]
    public void PngStoresLightLevelsAndTheMasteringDisplayOfAColorDescription()
    {
        // mDCV needs the cICP chunk, which is written when no ICC profile is
        var lightLevel = new ContentLightLevel(1000, 400);
        var display = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50);
        var plan = MetadataWritePlan.Create(new ImageMetadata { Cicp = new CicpColorDescription(9, 16, 0, fullRange: true), ContentLightLevel = lightLevel, MasteringDisplay = display }, ImageFormat.Png, MetadataHandling.Strict, Canvas);
        Assert.Same(lightLevel, plan.ContentLightLevel);
        Assert.Same(display, plan.MasteringDisplay);

        Assert.Same(lightLevel, MetadataWritePlan.Create(new ImageMetadata { ContentLightLevel = lightLevel }, ImageFormat.Png, MetadataHandling.Strict, Canvas).ContentLightLevel);
        AssertUnsupported(new ImageMetadata { MasteringDisplay = display }, ImageFormat.Png, "mastering display color volume");
    }

    [Theory]
    [InlineData(ImageFormat.Avif)]
    [InlineData(ImageFormat.Heic)]
    public void AvifAndHeicStoreLightLevelsMasteringDisplayAndPixelShape(ImageFormat format)
    {
        var metadata = new ImageMetadata
        {
            ContentLightLevel = new ContentLightLevel(1000, 400),
            MasteringDisplay = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50),
            PixelAspectRatio = new PixelAspectRatio(2, 1),
        };
        var plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas);
        Assert.Same(metadata.ContentLightLevel, plan.ContentLightLevel);
        Assert.Same(metadata.MasteringDisplay, plan.MasteringDisplay);
        Assert.Same(metadata.PixelAspectRatio, plan.PixelAspectRatio);

        // A square ratio is stored as it is given: the box exists for it too
        var square = new PixelAspectRatio(3, 3);
        Assert.Same(square, MetadataWritePlan.Create(new ImageMetadata { PixelAspectRatio = square }, format, MetadataHandling.Strict, Canvas).PixelAspectRatio);

        plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strip, Canvas);
        Assert.Null(plan.ContentLightLevel);
        Assert.Null(plan.MasteringDisplay);
        Assert.Null(plan.PixelAspectRatio);
    }

    [Fact]
    public void JpegXlStoresTheOrientationTheLinearTransferFunctionAndEnumeratedCicpDescriptionsItself()
    {
        // The orientation is a field of the image header: no EXIF profile is created for it
        var rotated = new ImageMetadata { Orientation = ExifOrientation.LeftBottom };
        var plan = MetadataWritePlan.Create(rotated, ImageFormat.JpegXl, MetadataHandling.Strict, Canvas);
        Assert.Equal(ExifOrientation.LeftBottom, plan.Orientation);
        Assert.Null(plan.Exif);
        Assert.Equal(ExifOrientation.TopLeft, MetadataWritePlan.Create(rotated, ImageFormat.Jpeg, MetadataHandling.Strict, Canvas).Orientation);

        // An existing profile is kept, with the typed orientation
        rotated.ExifProfile = new ExifProfile(new MetadataBlob(ExifTiff.CreateMinimal(ExifOrientation.TopLeft)));
        plan = MetadataWritePlan.Create(rotated, ImageFormat.JpegXl, MetadataHandling.Strict, Canvas);
        Assert.Equal(ExifOrientation.LeftBottom, ExifTiff.ReadOrientation(plan.Exif));
        Assert.Equal(ExifOrientation.LeftBottom, plan.Orientation);

        var linear = new ImageMetadata { TransferFunction = ColorTransferFunction.Linear };
        Assert.Equal(ColorTransferFunction.Linear, MetadataWritePlan.Create(linear, ImageFormat.JpegXl, MetadataHandling.Strict, Canvas).TransferFunction);

        // A description the format enumerates is stored; the matrix and the range describe an encoded source
        var cicp = new CicpColorDescription(colorPrimaries: 9, transferCharacteristics: 16, matrixCoefficients: 9, fullRange: false);
        Assert.Same(cicp, MetadataWritePlan.Create(new ImageMetadata { Cicp = cicp }, ImageFormat.JpegXl, MetadataHandling.Strict, Canvas).Cicp);
        Assert.Null(MetadataWritePlan.Create(new ImageMetadata { Cicp = cicp }, ImageFormat.JpegXl, MetadataHandling.Strip, Canvas).Cicp);

        // A description that is displayed like sRGB is the default encoding; an ICC profile describes the colors in its place
        Assert.Null(MetadataWritePlan.Create(new ImageMetadata { Cicp = new CicpColorDescription(1, 13, 0, fullRange: true) }, ImageFormat.JpegXl, MetadataHandling.Strict, Canvas).Cicp);
        var profiled = new ImageMetadata { Cicp = cicp, IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB "))) };
        plan = MetadataWritePlan.Create(profiled, ImageFormat.JpegXl, MetadataHandling.Strict, Canvas);
        Assert.Null(plan.Cicp);
        Assert.Same(profiled.IccProfile, plan.IccProfile);

        // BT.601 primaries, and a transfer function without a JPEG XL value, cannot be enumerated
        foreach (var other in new[] { new CicpColorDescription(5, 13, 0, fullRange: true), new CicpColorDescription(9, 14, 0, fullRange: true), new CicpColorDescription(2, 16, 0, fullRange: true) })
        {
            AssertUnsupported(new ImageMetadata { Cicp = other }, ImageFormat.JpegXl, "CICP color description (the samples would be read as sRGB)");
            Assert.Null(MetadataWritePlan.Create(new ImageMetadata { Cicp = other }, ImageFormat.JpegXl, MetadataHandling.DiscardUnsupported, Canvas).Cicp);
        }

        // The format has no field for the resolution nor for text
        AssertUnsupported(new ImageMetadata { Resolution = new ImageResolution(72, 72) }, ImageFormat.JpegXl, "resolution");
        AssertUnsupported(WithText(new ImageTextEntry("Title", "t")), ImageFormat.JpegXl, "text entry 'Title'");
    }

    [Fact]
    public void Jp2StoresProfilesAndTheResolutionAndACodestreamStoresNothing()
    {
        var metadata = new ImageMetadata
        {
            ExifProfile = new ExifProfile(new MetadataBlob(ExifTiff.CreateMinimal(ExifOrientation.TopLeft))),
            XmpProfile = new XmpProfile(new MetadataBlob("<x:xmpmeta xmlns:x='adobe:ns:meta/'/>"u8.ToArray())),
            Resolution = new ImageResolution(300, 150),
        };
        var plan = MetadataWritePlan.Create(metadata, ImageFormat.Jpeg2000, MetadataHandling.Strict, Canvas, encoder: new Jpeg2000Encoder());
        Assert.NotNull(plan.Exif);
        Assert.Same(metadata.XmpProfile, plan.XmpProfile);
        Assert.Equal(metadata.Resolution, plan.Resolution);

        // The orientation has no field of its own: it is the one of the EXIF profile, created when there is none
        var rotated = MetadataWritePlan.Create(new ImageMetadata { Orientation = ExifOrientation.RightTop }, ImageFormat.Jpeg2000, MetadataHandling.Strict, Canvas, encoder: new Jpeg2000Encoder());
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(rotated.Exif));

        // A JP2 file has no box for text, and its color specification has no CICP description
        AssertUnsupported(WithText(new ImageTextEntry("Title", "t")), ImageFormat.Jpeg2000, "text entry 'Title'");

        // A codestream has no place for any of them
        var codestream = new Jpeg2000Encoder { Container = Jpeg2000Container.Codestream };
        foreach (var item in new[]
        {
            new ImageMetadata { ExifProfile = metadata.ExifProfile },
            new ImageMetadata { XmpProfile = metadata.XmpProfile },
            new ImageMetadata { Resolution = metadata.Resolution },
            new ImageMetadata { Orientation = ExifOrientation.RightTop },
            new ImageMetadata { IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB "))) },
        })
        {
            Assert.StartsWith("Metadata: ", Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(item, ImageFormat.Jpeg2000, MetadataHandling.Strict, Canvas, encoder: codestream)).Feature, StringComparison.Ordinal);
            var discarded = MetadataWritePlan.Create(item, ImageFormat.Jpeg2000, MetadataHandling.DiscardUnsupported, Canvas, encoder: codestream);
            Assert.Null(discarded.Exif);
            Assert.Null(discarded.XmpProfile);
            Assert.Null(discarded.Resolution);
            Assert.Null(discarded.IccProfile);
        }

        _ = MetadataWritePlan.Create(new ImageMetadata(), ImageFormat.Jpeg2000, MetadataHandling.Strict, Canvas, encoder: codestream);
    }

    [Fact]
    public void SavingACicpDescriptionThatIsNotSrgbEquivalentNeedsAnExplicitSetting()
    {
        using var image = new Image<Rgb24>(2, 2);
        image.Metadata.Cicp = new CicpColorDescription(colorPrimaries: 9, transferCharacteristics: 16, matrixCoefficients: 9, fullRange: false);

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new MemoryStream(), new JpegEncoder()));
        Assert.Equal(ImageFormat.Jpeg, exception.Format);

        using var stream = new MemoryStream();
        image.Save(stream, new JpegEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
        using var reloaded = Image.Load(stream.ToArray());
        Assert.Null(reloaded.Metadata.Cicp);

        // An sRGB label is saved without any setting: nothing is lost
        image.Metadata.Cicp = new CicpColorDescription(colorPrimaries: 1, transferCharacteristics: 13, matrixCoefficients: 6, fullRange: true);
        image.Save(new MemoryStream(), new JpegEncoder());
    }

    private static void AssertUnsupported(ImageMetadata metadata, ImageFormat format, string feature, PixelFormat? pixelFormat = null)
    {
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, Canvas, pixelFormat));
        Assert.Equal(format, exception.Format);
        Assert.Equal("Metadata: " + feature, exception.Feature);
        Assert.Contains("DiscardUnsupported", exception.Message, StringComparison.Ordinal);
        _ = MetadataWritePlan.Create(metadata, format, MetadataHandling.DiscardUnsupported, Canvas, pixelFormat); // never throws for unsupported items
    }

    private static ImageMetadata WithText(ImageTextEntry entry)
    {
        var metadata = new ImageMetadata();
        metadata.TextEntries.Add(entry);
        return metadata;
    }

    private static ImageMetadata CreateFullMetadata()
    {
        var metadata = new ImageMetadata
        {
            Orientation = ExifOrientation.RightTop,
            Resolution = new ImageResolution(300, 300),
            IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB "))),
            ExifProfile = new ExifProfile(new MetadataBlob(ExifTiff.CreateMinimal(ExifOrientation.TopLeft))),
            XmpProfile = new XmpProfile(new MetadataBlob("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8)),
        };
        metadata.TextEntries.Add(new ImageTextEntry("Title", "A title"));
        metadata.TextEntries.Add(new ImageTextEntry("Title", "Un titre", "fr", "Titre"));
        return metadata;
    }
}
