using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Golden;
using Meziantou.Framework.Imaging.TestHarness.Pixels;

namespace Meziantou.Framework.Imaging.Tests.Conformance;

/// <summary>
/// Manifest-driven checks of the timing and metadata model. Raw pixel files carry no timing or metadata, so the
/// expectations come from the manifest (exact rational durations, total plays, orientation, resolution, profile hashes,
/// text, separate posters), and the raw encoded fields are read from the fixture inputs by the independent
/// <see cref="EncodedFieldInspector"/> — never from FFmpeg playback timestamps. The library conversions under test turn
/// those raw fields into the public model and back.
/// </summary>
public sealed class TimingAndMetadataConformanceTests
{
    public static TheoryData<string> ValidFixtures => [.. GoldenCorpus.Default.GetIds(kind: FixtureKinds.Valid)];

    public static TheoryData<string> AnimatedFixtures => [.. GoldenCorpus.Default.Fixtures.Where(fixture => fixture.IsValid && fixture.Expected.Animation is not null).Select(fixture => fixture.Id)];

    public static TheoryData<string> ExifFixtures => [.. GoldenCorpus.Default.Fixtures.Where(fixture => fixture.IsValid && fixture.Expected.Profiles.Exif is not null).Select(fixture => fixture.Id)];

    public static TheoryData<string> IccFixtures => [.. GoldenCorpus.Default.Fixtures.Where(fixture => fixture.IsValid && fixture.Expected.Profiles.Icc is not null).Select(fixture => fixture.Id)];

    public static TheoryData<string> ResolutionFixtures => [.. GoldenCorpus.Default.Fixtures.Where(fixture => fixture.IsValid && fixture.Expected.Resolution is not null).Select(fixture => fixture.Id)];

    [Theory]
    [MemberData(nameof(ValidFixtures))]
    public void ManifestAgreesWithEncodedFields(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var expected = fixture.Expected;
        var fields = fixture.InspectInput();

        // Timing: every recorded delay field is the one stored in the input, in frame order (a separate poster has none)
        if (expected.Frames.Any(frame => frame.EncodedDelay is not null) || expected.Animation is not null)
        {
            Assert.HasCount(expected.FrameCount, fields.FrameDelays);
            for (var i = 0; i < expected.FrameCount; i++)
            {
                AssertSameDelay(expected.Frames[i].EncodedDelay, fields.FrameDelays[i]);
            }
        }

        if (expected.Animation is { } animation)
        {
            Assert.Equal(animation.EncodedLoopValue, fields.LoopValue);
            Assert.Equal(animation.EditList is null, fields.EditList is null);
            Assert.Equal(animation.EditList?.Repeating, fields.EditList?.Repeating);
            Assert.Equal(animation.EditList?.SegmentDuration, fields.EditList?.SegmentDuration);
            Assert.Equal(animation.EditList?.TrackDuration, fields.EditList?.TrackDuration);
        }

        // The light levels and the mastering display are boxes of AVIF and HEIC, the shape of the pixels is a box or a field of
        // some formats: what the manifest expects is what the inspector reads from them
        Assert.Equal(expected.ContentLightLevel?.ToString(), fields.ContentLightLevel?.ToString());
        Assert.Equal(expected.MasteringDisplay?.ToString(), fields.MasteringDisplay?.ToString());
        Assert.Equal(expected.PixelAspectRatio?.ToString(), fields.PixelAspectRatio?.ToString());
        if (fixture.Entry.Format is not ("avif" or "heic"))
        {
            Assert.Null(expected.ContentLightLevel);
            Assert.Null(expected.MasteringDisplay);
            if (fixture.Entry.Format is not ("dpx" or "png" or "gif"))
            {
                Assert.Null(expected.PixelAspectRatio);
            }
        }

        if (fixture.Entry.Format is "avif" or "heic")
        {
            // The orientation of an AVIF or HEIC image is the composition of its irot and imir properties, and a colr box of type
            // nclx is its color description (without one the bitstream describes the colors, which the inspector does not read)
            Assert.Equal(expected.Orientation, fields.TransformOrientation);
            if (fields.ContainerCicp is { } cicp)
            {
                Assert.Equal(expected.Cicp?.ToString(), cicp.ToString());
            }
            else
            {
                Assert.True(fixture.Entry.HasFeature(fixture.Entry.Format + ".colr=none") || fixture.Entry.HasFeature(fixture.Entry.Format + ".colr=icc"), "A file without nclx color information has the feature that says so.");
            }
        }
        else if (fixture.Entry.Format == "jxl")
        {
            // The orientation of a JPEG XL image is a field of its image header, and its enumerated color encoding, when
            // ITU-T H.273 has code points for it, is its color description
            Assert.Equal(expected.Orientation, fields.TransformOrientation);
            Assert.Equal(expected.Cicp?.ToString(), fields.ContainerCicp?.ToString());
        }
        else if (fixture.Entry.Format is "dpx" or "cin")
        {
            // The orientation code of a DPX or Cineon image header, and the television transfer and colorimetry of a DPX
            // image element, when ITU-T H.273 has code points for them, as its color description
            Assert.Equal(expected.Orientation, fields.TransformOrientation);
            Assert.Equal(expected.Cicp?.ToString(), fields.ContainerCicp?.ToString());
        }
        else if (fixture.Entry.Format is "exr" or "hdr" or "dds")
        {
            // The chromaticities of an OpenEXR file and the primaries of a Radiance HDR file: a CICP description for BT.2020
            // and P3, the linear transfer function for BT.709; the sRGB description of the _SRGB formats of a DDS file
            Assert.Equal(expected.Cicp?.ToString(), fields.ContainerCicp?.ToString());
        }
        else
        {
            Assert.Null(expected.Cicp);
        }

        // Metadata
        Assert.Equal(expected.Resolution?.Encoded.Unit, fields.Resolution?.Unit);
        Assert.Equal(expected.Resolution?.Encoded.X, fields.Resolution?.X);
        Assert.Equal(expected.Resolution?.Encoded.Y, fields.Resolution?.Y);
        Assert.Equal(expected.EffectiveTransferFunction, fields.TransferFunction ?? "srgb");
        if (fields.HasUnreadIccProfile)
        {
            // The ICC profile of a JPEG XL codestream is entropy coded: the inspector only tells that there is one
            Assert.NotNull(expected.Profiles.Icc);
            Assert.NotNull(GoldenCorpusTests.FindCorpusProfile(fixture));
        }
        else
        {
            AssertProfile(expected.Profiles.Icc, fields.Icc);
        }

        AssertProfile(expected.Profiles.Exif, fields.Exif);
        AssertProfile(expected.Profiles.Xmp, fields.Xmp);
        Assert.Equal(
            expected.Text.Select(entry => (entry.Keyword, entry.Value, entry.LanguageTag, entry.TranslatedKeyword)),
            fields.Text.Select(entry => (entry.Keyword, entry.Value, entry.LanguageTag, entry.TranslatedKeyword)));

        // The harness metadata comparison accepts the inspected metadata (and pixel references) as a decoded image
        GoldenAssert.ImageMatches(fixture, GoldenCorpusTests.SnapshotFromReferences(fixture, fixture.CanonicalLayout), new GoldenAssertOptions { WritePreviews = false });
    }

    [Theory]
    [MemberData(nameof(AnimatedFixtures))]
    public void EncodedDelaysImportExactly(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var fields = fixture.InspectInput();
        for (var i = 0; i < fixture.Expected.FrameCount; i++)
        {
            var expected = ToFrameDuration(fixture.GetDuration(i));
            var raw = fields.FrameDelays[i];
            FrameDuration actual;
            if (raw is null && fixture.Entry.Format == "avif")
            {
                // An image that the edit list of the track shows for a part of its duration has no delay field: its
                // duration is derived from the edits (AvifDecoderConformanceTests compares it with the manifest)
                Assert.True(fixture.Entry.HasFeature("avif.seq.partialDurations"));
                continue;
            }

            if (raw is null)
            {
                actual = default; // a GIF frame without Graphic Control Extension has no delay: valid zero duration
            }
            else if (fixture.Entry.Format == "png")
            {
                actual = AnimationTiming.FromApngDelay((ushort)raw.Numerator!.Value, (ushort)raw.Denominator!.Value);
                Assert.Equal(expected, actual);

                // Exact export: the normalized fraction always fits because it is not larger than the encoded one
                var (numerator, denominator) = AnimationTiming.ToApngDelay(actual, FrameDurationRounding.RequireExact);
                Assert.Equal(actual, new FrameDuration(numerator, denominator));
                Assert.NotEqual(0, denominator);
            }
            else if (fixture.Entry.Format is "avif" or "heic")
            {
                // The duration of a sample over the time scale of its media: an exact rational, whatever the time scale
                actual = new FrameDuration(raw.SampleDelta!.Value, raw.Timescale!.Value);
                Assert.Equal(expected, actual);
                Assert.Equal((double)raw.SampleDelta.Value / raw.Timescale.Value, actual.TotalSeconds);
            }
            else if (fixture.Entry.Format == "jxl")
            {
                // A number of ticks over the ticks per second of the animation, itself a fraction: an exact rational
                actual = new FrameDuration(raw.Ticks!.Value * raw.TicksPerSecondDenominator!.Value, raw.TicksPerSecondNumerator!.Value);
                Assert.Equal(expected, actual);
                Assert.Equal((double)raw.Ticks.Value * raw.TicksPerSecondDenominator.Value / raw.TicksPerSecondNumerator.Value, actual.TotalSeconds, 12);
            }
            else if (fixture.Entry.Format == "webp")
            {
                actual = AnimationTiming.FromWebPDuration(raw.Milliseconds!.Value);
                Assert.Equal(expected, actual);
                Assert.Equal(raw.Milliseconds.Value, AnimationTiming.ToWebPDuration(actual, FrameDurationRounding.RequireExact));

                // Milliseconds are whole ticks: the TimeSpan view is exact
                Assert.Equal(TimeSpan.FromMilliseconds(raw.Milliseconds.Value), actual.ToTimeSpan());
            }
            else
            {
                actual = AnimationTiming.FromGifDelay((ushort)raw.Hundredths!.Value);
                Assert.Equal(expected, actual);
                Assert.Equal(raw.Hundredths.Value, AnimationTiming.ToGifDelay(actual, FrameDurationRounding.RequireExact));

                // Hundredths are whole ticks: the TimeSpan view is exact
                Assert.Equal(TimeSpan.FromMilliseconds(raw.Hundredths.Value * 10), actual.ToTimeSpan());
            }

            Assert.Equal(expected, actual);
            Assert.Equal(fixture.GetDuration(i).Numerator, actual.Numerator);
            Assert.Equal(fixture.GetDuration(i).Denominator, actual.Denominator);
        }
    }

    [Theory]
    [MemberData(nameof(AnimatedFixtures))]
    public void EncodedLoopFieldsImportAsTotalPlays(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var animation = fixture.Expected.Animation!;
        var loop = fixture.InspectInput().LoopValue;
        if (fixture.Entry.Format is "avif" or "heic")
        {
            // No loop field: the edit list of the track and the duration of its header give the plays
            Assert.Null(loop);
            Assert.Equal(animation.TotalPlays, EditListExpectation.GetTotalPlays(fixture.InspectInput().EditList));
        }
        else if (fixture.Entry.Format == "png")
        {
            Assert.NotNull(loop);
            Assert.Equal(animation.TotalPlays, AnimationTiming.FromApngNumPlays((uint)loop.Value));
            Assert.Equal((uint)loop.Value, AnimationTiming.ToApngNumPlays(animation.TotalPlays));
        }
        else if (fixture.Entry.Format == "jxl")
        {
            // num_loops: the total number of plays, 0 repeats forever
            Assert.NotNull(loop);
            Assert.Equal(animation.TotalPlays, loop.Value == 0 ? null : loop.Value);
        }
        else if (fixture.Entry.Format == "webp")
        {
            Assert.NotNull(loop);
            Assert.Equal(animation.TotalPlays, AnimationTiming.FromWebPLoopCount((ushort)loop.Value));
            Assert.Equal((ushort)loop.Value, AnimationTiming.ToWebPLoopCount(animation.TotalPlays));
        }
        else
        {
            Assert.Equal(animation.TotalPlays, AnimationTiming.FromGifLoopCount(loop is null ? null : (ushort)loop.Value));
            Assert.Equal(loop is null ? null : (ushort)loop.Value, AnimationTiming.ToGifLoopCount(animation.TotalPlays));
        }

        // The public container accepts every imported value (null = infinite, positive counts include the first play)
        var metadata = new AnimationMetadata { TotalPlays = animation.TotalPlays };
        Assert.Equal(animation.TotalPlays, metadata.Clone().TotalPlays);
    }

    [Fact]
    public void SeparatePosterIsNotAnAnimationFrame()
    {
        var fixture = GoldenCorpus.Default.Get("apng/separate-poster");
        Assert.True(fixture.Entry.HasFeature("apng.poster=separate"));
        Assert.NotNull(fixture.Expected.Poster);
        Assert.Null(fixture.Expected.Poster!.Duration);
        Assert.Null(fixture.Expected.Poster.EncodedDelay);

        // Only displayed frames have fcTL delays; the poster (IDAT without fcTL) is excluded from the frame count
        Assert.HasCount(fixture.Expected.FrameCount, fixture.InspectInput().FrameDelays);
        Assert.NotEqual(fixture.GetPoster(RawPixelLayout.Rgba8).ToArray(), fixture.GetFrame(0, RawPixelLayout.Rgba8).ToArray());
    }

    [Fact]
    public void CorpusCoversTimingEdgeCases()
    {
        var delays = GoldenCorpus.Default.Fixtures.Where(fixture => fixture.IsValid)
            .SelectMany(fixture => fixture.Expected.Frames.Select(frame => (fixture.Entry.Format, frame.EncodedDelay, Duration: RationalDuration.Parse(frame.Duration!))))
            .ToList();
        Assert.Contains(delays, item => item.Format == "png" && item.EncodedDelay is { Numerator: 0, Denominator: 0 }); // 0/0: den 0 means /100
        Assert.Contains(delays, item => item.Format == "png" && item.EncodedDelay is { Numerator: 3, Denominator: 30 }); // reducible fraction
        Assert.Contains(delays, item => item.Format == "png" && item.Duration == RationalDuration.Create(7, 1000));
        Assert.Contains(delays, item => item.Format == "png" && item.Duration == RationalDuration.Create(1, 3)); // not a whole number of ticks
        Assert.Contains(delays, item => item.Format == "gif" && item.EncodedDelay is { Hundredths: 0 }); // zero delay kept
        Assert.Contains(delays, item => item.Format == "gif" && item.EncodedDelay is { Hundredths: 7 });
        Assert.Contains(delays, item => item.Format == "webp" && item.EncodedDelay is { Milliseconds: 0 });
        Assert.Contains(delays, item => item.Format == "webp" && item.EncodedDelay is { Milliseconds: 7 });
        Assert.Contains(delays, item => item.Format == "webp" && item.EncodedDelay is { Milliseconds: 655350 });
        Assert.Contains(delays, item => item.Format == "avif" && item.EncodedDelay is { SampleDelta: 1001, Timescale: 30000 }); // not a whole number of milliseconds
        Assert.Contains(delays, item => item.Format == "avif" && item.EncodedDelay is { SampleDelta: 3, Timescale: 10 });
        Assert.Contains(delays, item => item.Format == "avif" && item.EncodedDelay is { SampleDelta: 1000, Timescale: 1000 });

        var plays = GoldenCorpus.Default.Fixtures.Where(fixture => fixture.IsValid && fixture.Expected.Animation is not null).Select(fixture => (fixture.Entry.Format, fixture.Expected.Animation!.TotalPlays)).ToList();
        Assert.Contains(plays, item => item is ("png", null));
        Assert.Contains(plays, item => item.Format == "png" && item.TotalPlays > 1);
        Assert.Contains(plays, item => item is ("gif", null));
        Assert.Contains(plays, item => item.Format == "gif" && item.TotalPlays > 1);
        Assert.Contains(plays, item => item is ("webp", null));
        Assert.Contains(plays, item => item.Format == "webp" && item.TotalPlays > 1);
        Assert.Contains(plays, item => item is ("avif", null));
        Assert.Contains(plays, item => item is ("avif", 1));
        Assert.Contains(plays, item => item.Format == "avif" && item.TotalPlays > 1);
    }

    [Fact]
    public void NonTickDurationRoundsToNearestTick()
    {
        var fixture = GoldenCorpus.Default.Get("apng/dispose-background-previous");
        var oneThird = ToFrameDuration(fixture.GetDuration(2));
        Assert.Equal(new FrameDuration(1, 3), oneThird);
        Assert.Equal(TimeSpan.FromTicks(3_333_333), oneThird.ToTimeSpan()); // 3,333,333.33 ticks: nearest
        Assert.NotEqual(oneThird, FrameDuration.FromTimeSpan(oneThird.ToTimeSpan())); // the TimeSpan view is lossy; FrameDuration is not
    }

    [Theory]
    [MemberData(nameof(ExifFixtures))]
    public void ExifOrientationAndPayloadArePreserved(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var exif = fixture.InspectInput().Exif!.Value.ToArray();
        Assert.True(MetadataValidation.TryValidateExif(exif, out var error), error);
        if (fixture.Entry.Format is "avif" or "heic" or "jxl")
        {
            // The orientation of an AVIF or HEIC image comes from its irot and imir properties, and the one of a JPEG XL image from
            // its image header; their EXIF orientation tag is ignored
            Assert.Equal(fixture.Expected.Orientation, fixture.InspectInput().TransformOrientation);
        }
        else
        {
            Assert.Equal((ExifOrientation)fixture.Expected.Orientation, ExifTiff.ReadOrientation(exif));
        }

        // The container preserves the exact source bytes; the typed orientation imported from them is authoritative
        var profile = new ExifProfile(new MetadataBlob(exif));
        Assert.True(fixture.Expected.Profiles.Exif!.Matches(profile.Data.Span));
        var metadata = new ImageMetadata { ExifProfile = profile, Orientation = (ExifOrientation)fixture.Expected.Orientation };
        var clone = metadata.Clone();
        Assert.Same(profile, clone.ExifProfile);
        Assert.True(fixture.Expected.Profiles.Exif.Matches(clone.ExifProfile!.Data.Span));
    }

    [Theory]
    [MemberData(nameof(ExifFixtures))]
    public void SerializationRewritesOrientationFromTypedValue(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var exif = fixture.InspectInput().Exif!.Value.ToArray();
        var storedOrientation = ExifTiff.ReadOrientation(exif);
        var size = new Size(fixture.Expected.Width, fixture.Expected.Height);
        var metadata = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(exif)), Orientation = ExifOrientation.BottomRight };

        foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg })
        {
            var plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, size);
            Assert.Equal(ExifOrientation.BottomRight, ExifTiff.ReadOrientation(plan.Exif));
        }

        // The source profile is immutable: serialization never changes it
        Assert.True(fixture.Expected.Profiles.Exif!.Matches(metadata.ExifProfile!.Data.Span));
        Assert.Equal(storedOrientation, ExifTiff.ReadOrientation(metadata.ExifProfile.Data.Span));
    }

    [Fact]
    public void GeometryChangeReconcilesFixtureExifAndRemovesStaleThumbnail()
    {
        var fixture = GoldenCorpus.Default.Get("png/metadata-rgb8-profiles");
        var exif = fixture.InspectInput().Exif!.Value.ToArray();
        Assert.True(ExifTiff.HasThumbnail(exif));
        Assert.Equal((3u, 2u), ExifTiff.ReadPixelDimensions(exif));
        Assert.Contains("stale-thumbnail-placeholder!", Encoding.ASCII.GetString(exif), StringComparison.Ordinal);

        var metadata = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(exif)), Orientation = ExifOrientation.LeftBottom };
        var original = metadata.ExifProfile;
        metadata.ReconcileGeometry(new Size(70_000, 2)); // the LONG/SHORT dimension tags must hold values above 65535

        Assert.NotSame(original, metadata.ExifProfile);
        var updated = metadata.ExifProfile!.Data.ToArray();
        Assert.False(ExifTiff.HasThumbnail(updated));
        Assert.DoesNotContain("stale-thumbnail-placeholder!", Encoding.ASCII.GetString(updated), StringComparison.Ordinal);
        Assert.Equal((70_000u, 2u), ExifTiff.ReadPixelDimensions(updated));
        Assert.Equal(ExifOrientation.LeftBottom, ExifTiff.ReadOrientation(updated)); // the geometry change keeps the orientation
        Assert.Contains("corpus generator", Encoding.ASCII.GetString(updated), StringComparison.Ordinal); // unrelated tags are kept
        Assert.True(MetadataValidation.TryValidateExif(updated, out _));
        Assert.True(fixture.Expected.Profiles.Exif!.Matches(original!.Data.Span)); // the previous blob is untouched
    }

    [Theory]
    [MemberData(nameof(IccFixtures))]
    public void IccProfileIsPreservedAndLabeled(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        // The ICC profile of a JPEG XL codestream is entropy coded: the inspector does not read it, and the profile is the one
        // of the corpus that the fixture expects
        var icc = (fixture.InspectInput().Icc ?? GoldenCorpusTests.FindCorpusProfile(fixture))!.Value.ToArray();
        Assert.True(MetadataValidation.TryValidateIccProfile(icc, out var error), error);
        var profile = new IccProfile(new MetadataBlob(icc));
        Assert.True(fixture.Expected.Profiles.Icc!.Matches(profile.Data.Span));
        Assert.Equal(fixture.Expected.IccProfile switch { "gray" => IccProfileColorSpace.Gray, "rgb" => IccProfileColorSpace.Rgb, _ => IccProfileColorSpace.Unknown }, profile.ColorSpace);
    }

    [Theory]
    [MemberData(nameof(ResolutionFixtures))]
    public void ResolutionConvertsExactlyFromEncodedFields(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var expected = fixture.Expected.Resolution!;
        var encoded = expected.Encoded;
        var actual = encoded.Unit == ResolutionExpectation.Meter
            ? ResolutionConversion.FromPngPhys((uint)encoded.X, (uint)encoded.Y, 1)
            : ResolutionConversion.FromJfifDensity(encoded.Unit == ResolutionExpectation.Inch ? (byte)1 : (byte)2, (ushort)encoded.X, (ushort)encoded.Y);
        Assert.NotNull(actual);
        Assert.Equal(expected.HorizontalDpi, actual.HorizontalDpi);
        Assert.Equal(expected.VerticalDpi, actual.VerticalDpi);

        // Export reproduces the encoded integers
        if (encoded.Unit == ResolutionExpectation.Meter)
        {
            Assert.Equal(((uint)encoded.X, (uint)encoded.Y), ResolutionConversion.ToPngPhys(actual));
        }
        else
        {
            Assert.Equal((encoded.Unit == ResolutionExpectation.Inch ? (byte)1 : (byte)2, (ushort)encoded.X, (ushort)encoded.Y), ResolutionConversion.ToJfifDensity(actual));
        }
    }

    [Fact]
    public void AspectRatioOnlyResolutionIsAPixelAspectRatio()
    {
        var fixture = GoldenCorpus.Default.Get("png/metadata-gray8-icc");
        Assert.Null(fixture.Expected.Resolution);
        Assert.True(fixture.Entry.HasFeature("png.chunk=pHYs"));
        Assert.Null(ResolutionConversion.FromPngPhys(2, 1, 0));
        Assert.Equal("1:2", fixture.Expected.PixelAspectRatio?.ToString());
        using var image = Image.Load(fixture.ReadInput());
        Assert.Equal(new PixelAspectRatio(1, 2), image.Metadata.PixelAspectRatio);
    }

    public static TheoryData<string> PixelEdits => ["indexer", "rows", "rows-state", "bytes", "bytes-state", "custom", "throw"];

    [Theory]
    [MemberData(nameof(PixelEdits))]
    public void PixelEditsRemoveTheThumbnail(string edit)
    {
        using var image = Image.Load<Rgb24>(GoldenCorpus.Default.Get("png/metadata-rgb8-profiles").ReadInput());
        var original = image.Metadata.ExifProfile!;
        var (resolution, icc, xmp, orientation) = (image.Metadata.Resolution, image.Metadata.IccProfile, image.Metadata.XmpProfile, image.Metadata.Orientation);

        // The reads keep it
        var frame = image.Frames[0];
        _ = frame[0, 0];
        var pixels = new Rgb24[image.Width * image.Height];
        frame.CopyPixelDataTo(pixels);
        frame.CopyPixelBytesTo(new byte[pixels.Length * 3]);
        Assert.Same(original, image.Metadata.ExifProfile);

        var color = new Rgb24(1, 2, 3);
        switch (edit)
        {
            case "indexer":
                frame[0, 0] = color;
                break;

            case "rows":
                frame.ProcessPixelRows(accessor => accessor.GetRowSpan(0)[0] = color);
                break;

            case "rows-state":
                frame.ProcessPixelRows(color, static (accessor, value) => accessor.GetRowSpan(0)[0] = value);
                break;

            case "bytes":
                frame.ProcessPixelBytes(accessor => accessor.GetRowSpan(0)[0] = 1);
                break;

            case "bytes-state":
                frame.ProcessPixelBytes((byte)1, static (accessor, value) => accessor.GetRowSpan(0)[0] = value);
                break;

            case "custom":
                frame.ProcessCustomPixelRows<InvertedPixel>(static (row, _) => row[0] = default);
                break;

            default:
                Assert.Throws<InvalidOperationException>(() => frame.ProcessPixelRows(accessor =>
                {
                    accessor.GetRowSpan(0)[0] = color;
                    throw new InvalidOperationException();
                }));
                break;
        }

        Assert.DoesNotContain("stale-thumbnail-placeholder!", Encoding.ASCII.GetString(image.Metadata.ExifProfile!.Data.Span), StringComparison.Ordinal);
        Assert.Contains("stale-thumbnail-placeholder!", Encoding.ASCII.GetString(original.Data.Span), StringComparison.Ordinal);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());
        Assert.DoesNotContain("stale-thumbnail-placeholder!", Encoding.ASCII.GetString(stream.ToArray()), StringComparison.Ordinal);
        using var saved = Image.Load(stream.ToArray());
        Assert.NotNull(saved.Metadata.ExifProfile);
        Assert.Equal(resolution, saved.Metadata.Resolution);
        Assert.Equal(icc?.Data, saved.Metadata.IccProfile?.Data);
        Assert.Equal(xmp?.Data, saved.Metadata.XmpProfile?.Data);
        Assert.Equal(orientation, saved.Metadata.Orientation);

        // A profile set after an edit is examined by the next one
        image.Metadata.ExifProfile = original;
        frame[0, 0] = color;
        Assert.NotSame(original, image.Metadata.ExifProfile);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct InvertedPixel(byte R, byte G, byte B) : ICustomPixel<InvertedPixel>
    {
        public static PixelFormat StorageFormat => PixelFormat.Rgb24;

        public static void FromStorage(ReadOnlySpan<byte> source, Span<InvertedPixel> destination)
        {
            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = new InvertedPixel((byte)~source[i * 3], (byte)~source[(i * 3) + 1], (byte)~source[(i * 3) + 2]);
            }
        }

        public static void ToStorage(ReadOnlySpan<InvertedPixel> source, Span<byte> destination)
        {
            for (var i = 0; i < source.Length; i++)
            {
                (destination[i * 3], destination[(i * 3) + 1], destination[(i * 3) + 2]) = ((byte)~source[i].R, (byte)~source[i].G, (byte)~source[i].B);
            }
        }
    }

    [Theory]
    [InlineData("png/metadata-rgb8-profiles")]
    [InlineData("jpeg/metadata-density-xmp-comment")]
    [InlineData("jpeg/exif-orientation-6")]
    public void SaveTimeMetadataPolicyUsesFixtureMetadata(string id)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var metadata = MetadataFromFixture(fixture);
        var size = new Size(fixture.Expected.Width, fixture.Expected.Height);

        // PNG stores everything
        var png = MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, size);
        Assert.Equal(metadata.TextEntries, png.TextEntries);
        Assert.Same(metadata.IccProfile, png.IccProfile);
        Assert.Same(metadata.XmpProfile, png.XmpProfile);
        Assert.Equal(metadata.Resolution, png.Resolution);
        Assert.Equal(metadata.ExifProfile is not null || metadata.Orientation != ExifOrientation.TopLeft, png.Exif is not null);

        // GIF stores comments, an RGB ICC profile and an XMP packet: strict throws for the rest, DiscardUnsupported drops it,
        // Strip writes nothing
        var hasUnsupportedForGif = metadata.ExifProfile is not null || metadata.Resolution is not null
            || metadata.Orientation != ExifOrientation.TopLeft || metadata.TextEntries.Any(entry => entry.Keyword != ImageTextEntry.CommentKeyword || entry.LanguageTag is not null);
        Assert.True(hasUnsupportedForGif);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => MetadataWritePlan.Create(metadata, ImageFormat.Gif, MetadataHandling.Strict, size));
        Assert.Equal(ImageFormat.Gif, exception.Format);
        Assert.StartsWith("Metadata: ", exception.Feature, StringComparison.Ordinal);
        var gif = MetadataWritePlan.Create(metadata, ImageFormat.Gif, MetadataHandling.DiscardUnsupported, size);
        Assert.Equal(metadata.IccProfile?.ColorSpace == IccProfileColorSpace.Rgb ? metadata.IccProfile : null, gif.IccProfile);
        Assert.Null(gif.Exif);
        Assert.Same(metadata.XmpProfile, gif.XmpProfile);
        Assert.Null(gif.Resolution);
        Assert.All(gif.TextEntries, entry => Assert.Equal(ImageTextEntry.CommentKeyword, entry.Keyword));
        var stripped = MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strip, size);
        Assert.Null(stripped.Exif);
        Assert.Empty(stripped.TextEntries);

        // The source format never selects anything
        metadata.SourceFormat = ImageFormat.Gif;
        Assert.Equal(png.TextEntries, MetadataWritePlan.Create(metadata, ImageFormat.Png, MetadataHandling.Strict, size).TextEntries);
    }

    private static ImageMetadata MetadataFromFixture(GoldenFixture fixture)
    {
        var fields = fixture.InspectInput();
        var metadata = new ImageMetadata
        {
            SourceFormat = Enum.Parse<ImageFormat>(fixture.Entry.Format, ignoreCase: true),
            Orientation = (ExifOrientation)fixture.Expected.Orientation,
            IccProfile = fields.Icc is { } icc ? new IccProfile(new MetadataBlob(icc.Span)) : null,
            ExifProfile = fields.Exif is { } exif ? new ExifProfile(new MetadataBlob(exif.Span)) : null,
            XmpProfile = fields.Xmp is { } xmp ? new XmpProfile(new MetadataBlob(xmp.Span)) : null,
            Resolution = fixture.Expected.Resolution is { } resolution ? new ImageResolution(resolution.HorizontalDpi, resolution.VerticalDpi) : null,
        };
        foreach (var entry in fields.Text)
        {
            metadata.TextEntries.Add(new ImageTextEntry(entry.Keyword, entry.Value, entry.LanguageTag, entry.TranslatedKeyword));
        }

        return metadata;
    }

    private static FrameDuration ToFrameDuration(RationalDuration duration) => new(duration.Numerator, duration.Denominator);

    private static void AssertSameDelay(EncodedDelayExpectation? expected, EncodedDelayExpectation? actual)
    {
        Assert.Equal(expected?.Numerator, actual?.Numerator);
        Assert.Equal(expected?.Denominator, actual?.Denominator);
        Assert.Equal(expected?.Hundredths, actual?.Hundredths);
        Assert.Equal(expected?.Milliseconds, actual?.Milliseconds);
    }

    private static void AssertProfile(ProfileExpectation? expected, ReadOnlyMemory<byte>? actual)
    {
        if (expected is null)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.NotNull(actual);
            Assert.True(expected.Matches(actual.Value.Span), $"Expected {expected}, actual {actual.Value.Length} bytes.");
        }
    }
}
