using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Tests;

public sealed class MetadataTests
{
    [Fact]
    public void TheMemoryOfABlobIsACopy()
    {
        byte[] source = [1, 2, 3];
        var blob = new MetadataBlob(source);
        var hash = blob.GetHashCode();
        source[0] = 9;
        Assert.True(unsafe(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(blob.Memory, out var segment)));
        segment.AsSpan().Fill(9);
        Assert.Equal(new byte[] { 1, 2, 3 }, blob.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3 }, blob.Memory.ToArray());
        Assert.Equal(hash, blob.GetHashCode());
        Assert.Equal(new MetadataBlob([1, 2, 3]), blob);

        // The clones of the metadata share the blob
        var metadata = new ImageMetadata { XmpProfile = new XmpProfile(blob) };
        var clone = metadata.Clone();
        Assert.True(unsafe(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(clone.XmpProfile!.Data.Memory, out segment)));
        segment.AsSpan().Fill(9);
        Assert.Equal(new byte[] { 1, 2, 3 }, metadata.XmpProfile.Data.ToArray());
    }

    [Fact]
    public void MetadataBlobCopiesItsInput()
    {
        byte[] data = [1, 2, 3];
        var blob = new MetadataBlob(data);
        data[0] = 42;
        Assert.Equal(new byte[] { 1, 2, 3 }, blob.ToArray());

        var copy = blob.ToArray();
        copy[1] = 42;
        Assert.Equal(new byte[] { 1, 2, 3 }, blob.Span.ToArray());
        Assert.Equal(blob, new MetadataBlob([1, 2, 3]));
    }

    [Fact]
    public void ImageMetadataCloneDoesNotAliasMutableState()
    {
        var metadata = new ImageMetadata { Orientation = ExifOrientation.RightTop };
        metadata.TextEntries.Add(new ImageTextEntry("Title", "a"));

        var clone = metadata.Clone();
        clone.TextEntries.Add(new ImageTextEntry("Author", "b"));
        clone.Orientation = ExifOrientation.TopLeft;

        Assert.Single(metadata.TextEntries);
        Assert.Equal(ExifOrientation.RightTop, metadata.Orientation);
        Assert.HasCount(2, clone.TextEntries);
        Assert.Throws<ArgumentNullException>(() => metadata.TextEntries.Add(null!));
    }

    [Fact]
    public void InvalidMetadataValuesAreRejected()
    {
        var metadata = new ImageMetadata();
        Assert.Equal(ExifOrientation.TopLeft, metadata.Orientation);
        Assert.Throws<ArgumentOutOfRangeException>(() => metadata.Orientation = (ExifOrientation)0);
        Assert.Throws<ArgumentOutOfRangeException>(() => metadata.Orientation = (ExifOrientation)9);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageResolution(0, 72));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageResolution(72, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageResolution(double.PositiveInfinity, 72));
        Assert.Throws<ArgumentException>(() => new ImageTextEntry(string.Empty, "value"));
    }

    [Fact]
    public void IccProfileExposesDeclaredColorSpace()
    {
        var header = new byte[128];
        "GRAY"u8.CopyTo(header.AsSpan(16));
        Assert.Equal(IccProfileColorSpace.Gray, new IccProfile(new MetadataBlob(header)).ColorSpace);

        "RGB "u8.CopyTo(header.AsSpan(16));
        Assert.Equal(IccProfileColorSpace.Rgb, new IccProfile(new MetadataBlob(header)).ColorSpace);

        Assert.Equal(IccProfileColorSpace.Unknown, new IccProfile(new MetadataBlob([1, 2, 3])).ColorSpace);
    }

    [Fact]
    public void IccProfileExposesItsCicpTag()
    {
        // ICC.1:2022 section 10.3: type signature, 4 reserved bytes, primaries, transfer, matrix, full range flag
        var srgb = IccProfile.Srgb;
        Assert.Null(srgb.Cicp);
        Assert.Equal(new CicpColorDescription(9, 16, 0, fullRange: true), IccTestProfiles.WithTag(srgb, "cicp", IccTestProfiles.CicpTag(9, 16, 0, 1)).Cicp);
        Assert.Equal(new CicpColorDescription(12, 18, 9, fullRange: false), IccTestProfiles.WithTag(srgb, "cicp", IccTestProfiles.CicpTag(12, 18, 9, 0)).Cicp);

        // A flag other than 0 and 1, another type or a short tag is not a description
        Assert.Null(IccTestProfiles.WithTag(srgb, "cicp", IccTestProfiles.CicpTag(9, 16, 0, 2)).Cicp);
        Assert.Null(IccTestProfiles.WithTag(srgb, "cicp", [.. "curv"u8, 0, 0, 0, 0, 9, 16, 0, 1]).Cicp);
        Assert.Null(IccTestProfiles.WithTag(srgb, "cicp", IccTestProfiles.CicpTag(9, 16, 0, 1)[..11]).Cicp);
        Assert.Null(new IccProfile(new MetadataBlob(new byte[128])).Cicp);
    }

    [Fact]
    public void DisplayP3ProfileConvertsTheColorsOfCssColor4()
    {
        // https://www.w3.org/TR/css-color-4/#color-conversion-code: color(display-p3 1 0 0) is color(srgb 1.0930 -0.2267 -0.1501)
        var profile = IccProfile.DisplayP3;
        Assert.Equal(IccProfileColorSpace.Rgb, profile.ColorSpace);
        Assert.Equal(IccProfileClass.Display, profile.ProfileClass);
        Assert.Same(profile, IccProfile.DisplayP3);

        var toSrgb = IccColorTransform.Create(profile, IccProfile.Srgb, new IccColorTransformOptions { ClipFloatingPointSamples = false });
        float[] colors = [1, 0, 0, 0, 1, 0, 1, 1, 1];
        var converted = new float[colors.Length];
        toSrgb.Convert(colors, converted);
        float[] expected = [1.0930f, -0.2267f, -0.1501f, -0.5116f, 1.0183f, -0.3107f, 1, 1, 1];
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(Math.Abs(expected[i] - converted[i]) < 0.002f, $"Component {i}: {converted[i]} instead of {expected[i]}");
        }

        // The red of sRGB is inside of the gamut of Display P3
        var toDisplayP3 = IccColorTransform.Create(IccProfile.Srgb, profile);
        byte[] red = [255, 0, 0];
        var p3 = new byte[3];
        toDisplayP3.Convert(red, p3);
        Assert.Equal([234, 51, 35], p3);
    }

    [Fact]
    public void IccProfileExposesDeclaredHeaderFields()
    {
        // ICC.1:2022 section 7.2: version at offset 8 (major, then minor and bug fix nibbles), class at 12, intent at 64
        var header = new byte[128];
        header[8] = 4;
        header[9] = 0x31;
        "mntr"u8.CopyTo(header.AsSpan(12));
        "CMYK"u8.CopyTo(header.AsSpan(16));
        header[67] = 1;
        var profile = new IccProfile(new MetadataBlob(header));
        Assert.Equal(new Version(4, 3, 1), profile.Version);
        Assert.Equal(IccProfileClass.Display, profile.ProfileClass);
        Assert.Equal(IccProfileColorSpace.Cmyk, profile.ColorSpace);
        Assert.Equal(IccRenderingIntent.RelativeColorimetric, profile.RenderingIntent);

        header[8] = 2;
        header[9] = 0x40;
        header[67] = 4;
        profile = new IccProfile(new MetadataBlob(header));
        Assert.Equal(new Version(2, 4, 0), profile.Version);
        Assert.Null(profile.RenderingIntent);

        header[67] = 3;
        header[64] = 1;
        Assert.Null(new IccProfile(new MetadataBlob(header)).RenderingIntent);

        var shortProfile = new IccProfile(new MetadataBlob(new byte[127]));
        Assert.Equal(new Version(0, 0, 0), shortProfile.Version);
        Assert.Equal(IccProfileClass.Unknown, shortProfile.ProfileClass);
        Assert.Equal(IccProfileColorSpace.Unknown, shortProfile.ColorSpace);
        Assert.Null(shortProfile.RenderingIntent);
    }

    [Theory]
    [InlineData("scnr", IccProfileClass.Input)]
    [InlineData("mntr", IccProfileClass.Display)]
    [InlineData("prtr", IccProfileClass.Output)]
    [InlineData("link", IccProfileClass.DeviceLink)]
    [InlineData("spac", IccProfileClass.ColorSpace)]
    [InlineData("abst", IccProfileClass.Abstract)]
    [InlineData("nmcl", IccProfileClass.NamedColor)]
    [InlineData("zzzz", IccProfileClass.Other)]
    public void IccProfileExposesDeclaredProfileClass(string signature, IccProfileClass expected)
    {
        var header = new byte[128];
        Encoding.ASCII.GetBytes(signature).CopyTo(header, 12);
        Assert.Equal(expected, new IccProfile(new MetadataBlob(header)).ProfileClass);
    }

    [Theory]
    [InlineData(0, IccRenderingIntent.Perceptual)]
    [InlineData(1, IccRenderingIntent.RelativeColorimetric)]
    [InlineData(2, IccRenderingIntent.Saturation)]
    [InlineData(3, IccRenderingIntent.AbsoluteColorimetric)]
    public void IccProfileExposesDeclaredRenderingIntent(byte value, IccRenderingIntent expected)
    {
        var header = new byte[128];
        header[67] = value;
        Assert.Equal(expected, new IccProfile(new MetadataBlob(header)).RenderingIntent);
    }

    [Fact]
    public void MetadataBlobIsImmutableAndComparedByValue()
    {
        var source = new byte[] { 1, 2, 3, 4 };
        var blob = new MetadataBlob(source.AsSpan(1, 2));
        source[1] = 99;
        Assert.Equal(new byte[] { 2, 3 }, blob.ToArray());
        Assert.Equal(2, blob.Length);
        Assert.Equal(new byte[] { 2, 3 }, blob.Memory.ToArray());
        Assert.NotSame(blob.ToArray(), blob.ToArray());
        Assert.Equal(new MetadataBlob([2, 3]).GetHashCode(), blob.GetHashCode());
        Assert.NotEqual(new MetadataBlob([2, 4]), blob);
        Assert.Equal(0, new MetadataBlob([]).Length);

        // Library-owned arrays are adopted without copying (internal decoders), and compared by value
        var owned = new byte[] { 2, 3 };
        Assert.Equal(blob, MetadataBlob.FromOwnedArray(owned));
    }

    [Fact]
    public void ProfilesShareImmutableBlobs()
    {
        var blob = new MetadataBlob([1, 2, 3]);
        Assert.Same(blob, new ExifProfile(blob).Data);
        Assert.Same(blob, new XmpProfile(blob).Data);
        Assert.Same(blob, new IccProfile(blob).Data);
        Assert.Throws<ArgumentNullException>(() => new XmpProfile(null!));
        Assert.Throws<ArgumentNullException>(() => new IccProfile(null!));
    }

    [Fact]
    public void CicpColorDescriptionIsAnImmutableValue()
    {
        var description = new CicpColorDescription(colorPrimaries: 9, transferCharacteristics: 16, matrixCoefficients: 6, fullRange: false);
        Assert.Equal((9, 16, 6, false), (description.ColorPrimaries, description.TransferCharacteristics, description.MatrixCoefficients, description.FullRange));
        Assert.Equal("9/16/6 limited", description.ToString());
        Assert.Equal("1/13/0 full", new CicpColorDescription(1, 13, 0, fullRange: true).ToString());

        // Every code point is accepted, reserved values included, so that a description round-trips unchanged
        var reserved = new CicpColorDescription(255, 0, 3, fullRange: true);
        Assert.Equal("255/0/3 full", reserved.ToString());

        var same = new CicpColorDescription(9, 16, 6, fullRange: false);
        Assert.NotSame(description, same);
        Assert.Equal(description, same);
        Assert.True(description.Equals((object)same));
        Assert.Equal(description.GetHashCode(), same.GetHashCode());
        Assert.True(EqualityComparer<CicpColorDescription>.Default.Equals(description, same));

        // Each of the four components takes part in the equality
        Assert.NotEqual(description, new CicpColorDescription(1, 16, 6, fullRange: false));
        Assert.NotEqual(description, new CicpColorDescription(9, 18, 6, fullRange: false));
        Assert.NotEqual(description, new CicpColorDescription(9, 16, 9, fullRange: false));
        Assert.NotEqual(description, new CicpColorDescription(9, 16, 6, fullRange: true));
        Assert.False(description.Equals(null));
        Assert.False(description.Equals((object)"9/16/6 limited"));
    }

    [Fact]
    public void ContentLightLevelIsAnImmutableValue()
    {
        var level = new ContentLightLevel(maxContentLightLevel: 1000, maxPictureAverageLightLevel: 400);
        Assert.Equal(1000, level.MaxContentLightLevel);
        Assert.Equal(400, level.MaxPictureAverageLightLevel);
        Assert.Equal("MaxCLL 1000 cd/m2, MaxPALL 400 cd/m2", level.ToString());

        // 0 means unknown, and the largest values are stored as they are
        Assert.Equal(0, new ContentLightLevel(0, 0).MaxContentLightLevel);
        Assert.Equal(ushort.MaxValue, new ContentLightLevel(ushort.MaxValue, ushort.MaxValue).MaxPictureAverageLightLevel);

        var same = new ContentLightLevel(1000, 400);
        Assert.Equal(level, same);
        Assert.True(level.Equals((object)same));
        Assert.Equal(level.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(level, new ContentLightLevel(1001, 400));
        Assert.NotEqual(level, new ContentLightLevel(1000, 401));
        Assert.False(level.Equals(null));
    }

    [Fact]
    public void MasteringDisplayColorVolumeKeepsTheStoredIntegers()
    {
        // The BT.2020 primaries and D65, a display of 0.005 to 1000 cd/m2 (SMPTE ST 2086 units)
        var display = new MasteringDisplayColorVolume(redX: 35400, redY: 14600, greenX: 8500, greenY: 39850, blueX: 6550, blueY: 2300, whitePointX: 15635, whitePointY: 16450, maxLuminance: 10_000_000, minLuminance: 50);
        Assert.Equal((35400, 14600), (display.RedX, display.RedY));
        Assert.Equal((8500, 39850), (display.GreenX, display.GreenY));
        Assert.Equal((6550, 2300), (display.BlueX, display.BlueY));
        Assert.Equal((15635, 16450), (display.WhitePointX, display.WhitePointY));
        Assert.Equal(10_000_000u, display.MaxLuminance);
        Assert.Equal(50u, display.MinLuminance);
        Assert.Equal(1000, display.MaxLuminanceCandelasPerSquareMeter, 9);
        Assert.Equal(0.005, display.MinLuminanceCandelasPerSquareMeter, 9);

        var same = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50);
        Assert.Equal(display, same);
        Assert.Equal(display.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(display, new MasteringDisplayColorVolume(35401, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50));
        Assert.NotEqual(display, new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16451, 10_000_000, 50));
        Assert.NotEqual(display, new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_001, 50));
        Assert.NotEqual(display, new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 51));
        Assert.False(display.Equals(null));

        // Values that no display has are kept: the description round-trips unchanged
        var extreme = new MasteringDisplayColorVolume(ushort.MaxValue, 0, 0, ushort.MaxValue, 0, 0, 0, 0, uint.MaxValue, uint.MaxValue);
        Assert.Equal(uint.MaxValue, extreme.MaxLuminance);
        Assert.Equal(ushort.MaxValue, extreme.GreenY);
    }

    [Fact]
    public void PixelAspectRatioIsAnImmutableValueWithPositiveTerms()
    {
        var ratio = new PixelAspectRatio(horizontalSpacing: 4, verticalSpacing: 2);
        Assert.Equal(4u, ratio.HorizontalSpacing);
        Assert.Equal(2u, ratio.VerticalSpacing);
        Assert.Equal(2d, ratio.Ratio);
        Assert.False(ratio.IsSquare);
        Assert.Equal("4:2", ratio.ToString());

        // The terms are not reduced: 4:2 and 2:1 are two descriptions of the same shape
        Assert.NotEqual(ratio, new PixelAspectRatio(2, 1));
        Assert.Equal(ratio, new PixelAspectRatio(4, 2));
        Assert.Equal(ratio.GetHashCode(), new PixelAspectRatio(4, 2).GetHashCode());
        Assert.True(new PixelAspectRatio(7, 7).IsSquare);
        Assert.Equal(uint.MaxValue, new PixelAspectRatio(uint.MaxValue, 1).HorizontalSpacing);

        Assert.Throws<ArgumentOutOfRangeException>("horizontalSpacing", () => new PixelAspectRatio(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>("verticalSpacing", () => new PixelAspectRatio(1, 0));
    }

    [Fact]
    public void ImageMetadataCloneKeepsTheHighDynamicRangeAndPixelShapeLabels()
    {
        var empty = new ImageMetadata();
        Assert.Null(empty.ContentLightLevel);
        Assert.Null(empty.MasteringDisplay);
        Assert.Null(empty.PixelAspectRatio);

        var metadata = new ImageMetadata
        {
            ContentLightLevel = new ContentLightLevel(1000, 400),
            MasteringDisplay = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50),
            PixelAspectRatio = new PixelAspectRatio(2, 1),
        };
        var clone = metadata.Clone();
        Assert.Same(metadata.ContentLightLevel, clone.ContentLightLevel); // immutable values are shared
        Assert.Same(metadata.MasteringDisplay, clone.MasteringDisplay);
        Assert.Same(metadata.PixelAspectRatio, clone.PixelAspectRatio);

        clone.ContentLightLevel = null;
        clone.MasteringDisplay = null;
        clone.PixelAspectRatio = null;
        Assert.NotNull(metadata.ContentLightLevel);
        Assert.NotNull(metadata.MasteringDisplay);
        Assert.NotNull(metadata.PixelAspectRatio);
    }

    [Fact]
    public void ImageMetadataCloneKeepsTheCicpDescription()
    {
        Assert.Null(new ImageMetadata().Cicp);

        var description = new CicpColorDescription(12, 13, 1, fullRange: false);
        var metadata = new ImageMetadata { Cicp = description };
        var clone = metadata.Clone();
        Assert.Same(description, clone.Cicp); // immutable values are shared

        // Mutating either side never affects the other
        clone.Cicp = null;
        Assert.Same(description, metadata.Cicp);
        metadata.Cicp = new CicpColorDescription(1, 13, 1, fullRange: false);
        Assert.Null(clone.Cicp);
    }

    [Fact]
    public void MetadataClonesAreIndependent()
    {
        var icc = new IccProfile(new MetadataBlob(new byte[128]));
        var exif = new ExifProfile(new MetadataBlob([1]));
        var xmp = new XmpProfile(new MetadataBlob([2]));
        var resolution = new ImageResolution(72, 96);
        var metadata = new ImageMetadata
        {
            SourceFormat = ImageFormat.Jpeg,
            Orientation = ExifOrientation.BottomLeft,
            Resolution = resolution,
            IccProfile = icc,
            ExifProfile = exif,
            XmpProfile = xmp,
        };
        metadata.TextEntries.Add(new ImageTextEntry("Title", "a"));

        var clone = metadata.Clone();
        Assert.NotSame(metadata.TextEntries, clone.TextEntries);
        Assert.Equal(metadata.TextEntries, clone.TextEntries);
        Assert.Equal((ImageFormat.Jpeg, ExifOrientation.BottomLeft), (clone.SourceFormat, clone.Orientation));
        Assert.Same(resolution, clone.Resolution); // immutable values are shared
        Assert.Same(icc, clone.IccProfile);
        Assert.Same(exif, clone.ExifProfile);
        Assert.Same(xmp, clone.XmpProfile);

        // Mutating either side never affects the other
        clone.SourceFormat = ImageFormat.Png;
        clone.Orientation = ExifOrientation.TopLeft;
        clone.Resolution = null;
        clone.IccProfile = null;
        clone.TextEntries[0] = new ImageTextEntry("Title", "b");
        metadata.TextEntries.Add(new ImageTextEntry("Author", "c"));
        Assert.Equal((ImageFormat.Jpeg, ExifOrientation.BottomLeft), (metadata.SourceFormat, metadata.Orientation));
        Assert.Same(resolution, metadata.Resolution);
        Assert.Same(icc, metadata.IccProfile);
        Assert.Equal("a", metadata.TextEntries[0].Value);
        Assert.Single(clone.TextEntries);
        Assert.Throws<ArgumentNullException>(() => clone.TextEntries[0] = null!);
    }

    [Fact]
    public void AnEmptyLanguageTagOrTranslatedKeywordIsAnAbsentOne()
    {
        var entry = new ImageTextEntry("Title", "hello", "", "");
        Assert.Null(entry.LanguageTag);
        Assert.Null(entry.TranslatedKeyword);
        Assert.Equal(new ImageTextEntry("Title", "hello"), entry);
        Assert.Equal(new ImageTextEntry("Title", "hello").GetHashCode(), entry.GetHashCode());
        Assert.Equal("", new ImageTextEntry("Title", "").Value);
    }

    [Theory]
    // The examples of PNG 3 (section 11.3.3.4) and of RFC 5646 (appendix A)
    [InlineData("en", true)]
    [InlineData("en-GB", true)]
    [InlineData("es-419", true)]
    [InlineData("zh-Hans", true)]
    [InlineData("zh-Hans-CN", true)]
    [InlineData("tlh-Cyrl-AQ", true)]
    [InlineData("ar-AE-u-nu-latn", true)]
    [InlineData("x-private", true)]
    [InlineData("i-enochian", true)]
    [InlineData("zh-cmn-Hans-CN", true)]
    [InlineData("zh-yue-HK", true)]
    [InlineData("sl-rozaj-biske", true)]
    [InlineData("de-CH-1901", true)]
    [InlineData("sl-IT-nedis", true)]
    [InlineData("hy-Latn-IT-arevela", true)]
    [InlineData("de-CH-x-phonebk", true)]
    [InlineData("az-Arab-x-AZE-derbend", true)]
    [InlineData("x-whatever", true)]
    [InlineData("qaa-Qaaa-QM-x-southern", true)]
    [InlineData("en-US-u-islamcal", true)]
    [InlineData("zh-CN-a-myext-x-private", true)]
    [InlineData("en-a-myext-b-another", true)]
    // Two regions and a primary language of one letter (appendix A); repeated variants and singletons are not valid, but they are well-formed (section 2.2.9)
    [InlineData("de-419-DE", false)]
    [InlineData("a-DE", false)]
    [InlineData("ar-a-aaa-b-bbb-a-ccc", true)]
    [InlineData("de-1901-1901", true)]
    // The irregular tags, whose case does not matter, and the regular ones, which the other productions match
    [InlineData("EN-gb-OED", true)]
    [InlineData("i-klingon", true)]
    [InlineData("sgn-CH-DE", true)]
    [InlineData("art-lojban", true)]
    [InlineData("zh-min-nan", true)]
    [InlineData("i-unknown", false)]
    [InlineData("en-GB-oe", false)]
    // At most three extended languages, after a language of 2 or 3 letters
    [InlineData("zh-aaa-bbb-ccc", true)]
    [InlineData("abcd", true)]
    [InlineData("abcdefgh", true)]
    [InlineData("abcd-efgh", true)]
    [InlineData("zh-aaa-bbb-ccc-ddd", false)]
    [InlineData("abcd-efg", false)]
    [InlineData("x-a-1-bb", true)]
    [InlineData("x-12345678", true)]
    [InlineData("x-123456789", false)]
    [InlineData("x", false)]
    [InlineData("x-", false)]
    [InlineData("x--a", false)]
    // Subtags of 1 to 8 ASCII letters and digits
    [InlineData("-", false)]
    [InlineData("e", false)]
    [InlineData("12", false)]
    [InlineData("e1", false)]
    [InlineData("en--US", false)]
    [InlineData("-en", false)]
    [InlineData("en-", false)]
    [InlineData("en_US", false)]
    [InlineData("abcdefghi", false)]
    [InlineData("en-abcdefghi", false)]
    [InlineData("é", false)]
    [InlineData("en-É1", false)]
    // The order and the length of the subtags
    [InlineData("en-US-Latn", false)]
    [InlineData("en-12", false)]
    [InlineData("en-a1bc", false)]
    [InlineData("en-a", false)]
    [InlineData("en-a-b", false)]
    [InlineData("en-a-x-1", false)]
    [InlineData("en-a-bb-x", false)]
    [InlineData("en-x", false)]
    [InlineData("", false)]
    [InlineData("en US", false)]
    public void TheSyntaxOfLanguageTagsIsTheOneOfRfc5646(string tag, bool wellFormed) => Assert.Equal(wellFormed, LanguageTagSyntax.IsWellFormed(tag));

    [Fact]
    public void FrameAndAnimationClonesAreIndependent()
    {
        var frame = new FrameMetadata();
        Assert.Equal(FrameDuration.Zero, frame.Duration); // default duration is a valid zero
        frame.Duration = new FrameDuration(1, 3);
        var frameClone = frame.Clone();
        frameClone.Duration = FrameDuration.Zero;
        Assert.Equal(new FrameDuration(1, 3), frame.Duration);

        Assert.False(frame.WaitsForUserInput);
        frame.WaitsForUserInput = true;
        var inputClone = frame.Clone();
        Assert.True(inputClone.WaitsForUserInput);
        inputClone.WaitsForUserInput = false;
        Assert.True(frame.WaitsForUserInput);

        Assert.Null(frame.Hotspot); // a frame is not a cursor image by default
        frame.Hotspot = new Point(3, 4);
        var cursorClone = frame.Clone();
        Assert.Equal(new Point(3, 4), cursorClone.Hotspot);
        cursorClone.Hotspot = null;
        Assert.Equal(new Point(3, 4), frame.Hotspot);

        // Settings that belong to no frame have no size to check: only negative coordinates are rejected
        frame.Hotspot = new Point(int.MaxValue, 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.Hotspot = new Point(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.Hotspot = new Point(0, -1));
        Assert.Equal(new Point(int.MaxValue, 0), frame.Hotspot);

        var animation = new AnimationMetadata { TotalPlays = 2 };
        var animationClone = animation.Clone();
        animationClone.TotalPlays = null;
        Assert.Equal(2, animation.TotalPlays);
        Assert.Null(animationClone.TotalPlays);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void TotalPlaysMustBePositiveOrInfinite(int value)
    {
        var animation = new AnimationMetadata { TotalPlays = 5 };
        Assert.Throws<ArgumentOutOfRangeException>(() => animation.TotalPlays = value);
        Assert.Equal(5, animation.TotalPlays); // unchanged after a rejected value
        animation.TotalPlays = null;
        animation.TotalPlays = int.MaxValue;
        Assert.Equal(int.MaxValue, animation.TotalPlays);
    }

    [Theory]
    [InlineData(0.0, 72.0)]
    [InlineData(-1.0, 72.0)]
    [InlineData(72.0, -0.0)]
    [InlineData(double.NaN, 72.0)]
    [InlineData(72.0, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 72.0)]
    public void ResolutionMustBePositiveAndFinite(double horizontal, double vertical)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ImageResolution(horizontal, vertical));

    [Fact]
    public void ResolutionValues()
    {
        var resolution = new ImageResolution(double.Epsilon, double.MaxValue);
        Assert.Equal((double.Epsilon, double.MaxValue), (resolution.HorizontalDpi, resolution.VerticalDpi));
        Assert.Equal(new ImageResolution(72, 96), new ImageResolution(72, 96));
        Assert.NotEqual(new ImageResolution(72, 96), new ImageResolution(96, 72));
        Assert.Equal(new ImageResolution(72, 96).GetHashCode(), new ImageResolution(72, 96).GetHashCode());
        Assert.Equal("72x96 dpi", new ImageResolution(72, 96).ToString());
    }

    [Fact]
    public void OrientationAcceptsExactlyTheEightExifValues()
    {
        var metadata = new ImageMetadata();
        for (var value = -1; value <= 10; value++)
        {
            if (value is >= 1 and <= 8)
            {
                metadata.Orientation = (ExifOrientation)value;
                Assert.Equal(value, (int)metadata.Orientation);
            }
            else
            {
                var current = metadata.Orientation;
                var v = value;
                Assert.Throws<ArgumentOutOfRangeException>(() => metadata.Orientation = (ExifOrientation)v);
                Assert.Equal(current, metadata.Orientation);
            }
        }
    }

    [Fact]
    public void TextEntryValidationAndEquality()
    {
        Assert.Throws<ArgumentNullException>(() => new ImageTextEntry(null!, "v"));
        Assert.Throws<ArgumentNullException>(() => new ImageTextEntry("k", null!));
        var entry = new ImageTextEntry("Title", string.Empty, "fr", "Titre");
        Assert.Equal((string.Empty, "fr", "Titre"), (entry.Value, entry.LanguageTag, entry.TranslatedKeyword));
        Assert.Equal(entry, new ImageTextEntry("Title", string.Empty, "fr", "Titre"));
        Assert.NotEqual(entry, new ImageTextEntry("Title", string.Empty, "FR", "Titre"));
        Assert.Equal(entry.GetHashCode(), new ImageTextEntry("Title", string.Empty, "fr", "Titre").GetHashCode());
        Assert.Equal("Comment", ImageTextEntry.CommentKeyword);
    }

    [Fact]
    public void WriterOptionsSnapshotDoesNotAliasMutableState()
    {
        var metadata = new ImageMetadata { Orientation = ExifOrientation.RightTop };
        var animation = new AnimationMetadata { TotalPlays = 4 };
        var encoder = new Formats.GifEncoder();
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = 2 };
        var options = new ImageWriterOptions(3, 2) { Metadata = metadata, Animation = animation, Encoder = encoder, ExpectedFrameCount = 5, Configuration = configuration, LeaveOpen = false };

        var snapshot = options.CreateSnapshot();
        metadata.Orientation = ExifOrientation.TopLeft;
        metadata.TextEntries.Add(new ImageTextEntry("Title", "late"));
        animation.TotalPlays = null;

        Assert.Equal(new Size(3, 2), snapshot.CanvasSize);
        Assert.Equal(ExifOrientation.RightTop, snapshot.Metadata!.Orientation);
        Assert.Empty(snapshot.Metadata.TextEntries);
        Assert.Equal(4, snapshot.Animation!.TotalPlays);
        Assert.Same(encoder, snapshot.Encoder); // immutable settings are shared
        Assert.Same(configuration, snapshot.Configuration);
        Assert.Equal((5, false), (snapshot.ExpectedFrameCount, snapshot.LeaveOpen));
        Assert.Null(new ImageWriterOptions(1, 1).CreateSnapshot().Metadata);
    }
}
