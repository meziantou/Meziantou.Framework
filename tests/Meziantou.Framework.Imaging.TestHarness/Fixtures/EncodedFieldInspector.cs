using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Meziantou.Framework.Imaging.TestHarness.Fixtures;

/// <summary>
/// A small, independent container walker that reads the raw timing, loop and metadata fields of PNG/APNG, GIF, JPEG, WebP,
/// QOI, BMP, TGA, Netpbm, AVIF, HEIC, JPEG XL, JPEG 2000, OpenEXR, Radiance HDR, DPX and Cineon fixture inputs. It never uses the library under test, so tests can check that (1) the manifest agrees with the encoded
/// bytes and (2) the library's conversions of these raw fields produce the expected exact values. It only parses
/// container structure (chunks, blocks, marker segments, RIFF chunks); it never decodes pixels.
/// </summary>
public static class EncodedFieldInspector
{
    private const int MaxInflatedBytes = 16 * 1024 * 1024;
    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Inspects an encoded input.</summary>
    /// <param name="format">The fixture format (<c>png</c>, <c>gif</c>, <c>jpeg</c>, <c>webp</c>, <c>qoi</c>, <c>bmp</c>, <c>tga</c>, <c>pnm</c> or <c>avif</c>).</param>
    /// <param name="data">The encoded bytes.</param>
    /// <returns>The raw fields.</returns>
    /// <exception cref="InvalidDataException">The container structure is malformed.</exception>
    public static EncodedFields Inspect(string format, ReadOnlySpan<byte> data) => format switch
    {
        "png" => InspectPng(data),
        "gif" => InspectGif(data),
        "jpeg" => InspectJpeg(data),
        "webp" => InspectWebP(data),
        "qoi" => InspectQoi(data),
        "bmp" => InspectBmp(data),
        "tga" => InspectTga(data),
        "pnm" => InspectPnm(data),
        "avif" => InspectHeif(data, "AVIF", "AV1"),
        "heic" => InspectHeif(data, "HEIC", "HEVC"),
        "jxl" => InspectJpegXl(data),
        "jp2" => InspectJpeg2000(data),
        "exr" => InspectOpenExr(data),
        "hdr" => InspectRadiance(data),
        "psd" => InspectPsd(data),
        "dng" => InspectDng(data),
        "jxr" => InspectJpegXr(data),
        "dds" => InspectDds(data),
        "dpx" => InspectDpx(data),
        "cin" => InspectCineon(data),
        _ => throw new ArgumentException($"Unknown fixture format '{format}'.", nameof(format)),
    };

    /// <summary>
    /// PSD: the image resources (<see cref="Psd.ReferencePsd"/>): the resolution (1005, 16.16 fixed-point pixels per inch,
    /// whole numbers in the fixtures), the ICC profile (1039), EXIF data (1058) and XMP metadata (1060); the samples of a
    /// 32-bit document without ICC profile are linear light.
    /// </summary>
    private static EncodedFields InspectPsd(ReadOnlySpan<byte> data)
    {
        var picture = Psd.ReferencePsd.Read(data);
        var result = new EncodedFields();
        if (picture.Resources.TryGetValue(1005, out var resolution) && resolution.Length >= 16)
        {
            var x = BinaryPrimitives.ReadInt32BigEndian(resolution);
            var y = BinaryPrimitives.ReadInt32BigEndian(resolution.AsSpan(8));
            if (x > 0 && y > 0)
            {
                result.Resolution = new EncodedResolution { Unit = ResolutionExpectation.Inch, X = x >> 16, Y = y >> 16 };
            }
        }

        if (picture.Resources.TryGetValue(1039, out var icc))
        {
            result.Icc = icc;
        }
        else if (picture.Depth == 32)
        {
            // 32-bit documents are linear light
            result.TransferFunction = "linear";
        }

        if (picture.Resources.TryGetValue(1058, out var exif))
        {
            result.Exif = exif;
        }

        if (picture.Resources.TryGetValue(1060, out var xmp))
        {
            result.Xmp = xmp;
        }

        return result;
    }

    /// <summary>
    /// DNG: the XMP packet of IFD 0 (<see cref="Dng.TiffFile"/>) and the EXIF profile the decoder assembles from the EXIF IFD
    /// (<see cref="Dng.DngExifReference"/>); the rendering is linear light.
    /// </summary>
    private static EncodedFields InspectDng(ReadOnlySpan<byte> data)
    {
        var file = new Dng.TiffFile(data.ToArray());
        var ifd0 = file.ReadDirectory(file.FirstDirectory);
        var result = new EncodedFields { TransferFunction = "linear" };
        if (ifd0.TryBytes(700) is { } xmp)
        {
            result.Xmp = xmp;
        }

        if (Dng.DngExifReference.Build(data.ToArray()) is { } exif)
        {
            result.Exif = exif;
        }

        return result;
    }

    /// <summary>
    /// JPEG XR: the resolution, the ICC profile and the XMP packet of the directory (ITU-T T.832 annex A), and the EXIF profile
    /// the decoder assembles from the EXIF IFD; the fixed-point, floating-point and RGBE samples of the codestream are linear
    /// light without ICC profile.
    /// </summary>
    private static EncodedFields InspectJpegXr(ReadOnlySpan<byte> data)
    {
        var file = new Dng.TiffFile(data.ToArray());
        var directory = file.ReadDirectory(file.FirstDirectory);
        var result = new EncodedFields();
        if (directory.TryNumber(0xBC82) is > 0 and var x && directory.TryNumber(0xBC83) is > 0 and var y)
        {
            result.Resolution = new EncodedResolution { Unit = ResolutionExpectation.Inch, X = (int)x, Y = (int)y };
        }

        if (directory.TryBytes(34675) is { } icc)
        {
            result.Icc = icc;
        }
        else
        {
            // OUTPUT_CLR_FMT and OUTPUT_BITDEPTH, after the signature and three bytes of versions and flags
            var format = data[(int)directory.Number(0xBCC0) + 11];
            if (format >> 4 == 8 || (format & 15) is 3 or 4 or 6 or 7)
            {
                result.TransferFunction = "linear";
            }
        }

        if (directory.TryBytes(700) is { } xmp)
        {
            result.Xmp = xmp;
        }

        if (Dng.DngExifReference.Build(data.ToArray()) is { } exif)
        {
            result.Exif = exif;
        }

        return result;
    }

    /// <summary>
    /// DDS: the color labels of the pixel format (<see cref="Dds.ReferenceDds"/>): the CICP description of sRGB for the
    /// <c>_SRGB</c> formats, the linear transfer function for the floating-point formats.
    /// </summary>
    private static EncodedFields InspectDds(ReadOnlySpan<byte> data)
    {
        var (isSrgb, isLinear) = Dds.ReferenceDds.ReadColorLabels(data);
        var result = new EncodedFields();
        if (isSrgb)
        {
            result.ContainerCicp = new CicpExpectation { ColorPrimaries = 1, TransferCharacteristics = 13, MatrixCoefficients = 0, FullRange = true };
        }
        else if (isLinear)
        {
            result.TransferFunction = "linear";
        }

        return result;
    }

    /// <summary>
    /// Radiance HDR: the <c>PRIMARIES</c> variables of the header (<see cref="Radiance.ReferenceRadiance"/>), the last one of
    /// the primaries the fixtures use (the others are values the decoder skips). The samples are linear light: without the
    /// variable, with the standard primaries of Radiance or with those of BT.709, the linear transfer function; with those
    /// of BT.2020 or P3, the CICP description with the linear transfer characteristics.
    /// </summary>
    private static EncodedFields InspectDpx(ReadOnlySpan<byte> data)
    {
        // SMPTE ST 268: the orientation code (field 17), the transfer characteristic and colorimetric specification of the
        // first image element (21.7, 21.8) and the pixel aspect ratio (field 41), in the byte order of the magic number
        var bigEndian = data[..4].SequenceEqual("SDPX"u8);
        if (!bigEndian && !data[..4].SequenceEqual("XPDS"u8))
            throw new InvalidDataException("The DPX magic number is missing.");

        uint U32(ReadOnlySpan<byte> bytes, int offset) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]) : BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
        var orientation = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[768..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[768..]);
        var result = new EncodedFields
        {
            TransformOrientation = orientation switch
            {
                0 => 1,
                1 => 2,
                2 => 4,
                3 => 3,
                4 => 5,
                5 => 6,
                6 => 8,
                7 => 7,
                _ => throw new InvalidDataException("The DPX orientation code is reserved."),
            },
        };
        var (transfer, colorimetric) = (data[801], data[802]);
        if (transfer == 2)
        {
            result.TransferFunction = "linear";
        }
        else
        {
            (int Primaries, int Transfer)? code = (transfer, colorimetric) switch
            {
                (5 or 6, 5 or 6) => (1, 1),
                (7, 7) => (5, 6),
                (8, 8) => (6, 6),
                _ => null,
            };
            if (code is { } value)
            {
                result.ContainerCicp = new CicpExpectation { ColorPrimaries = value.Primaries, TransferCharacteristics = value.Transfer, MatrixCoefficients = 0, FullRange = true };
            }
        }

        var horizontal = U32(data, 1628);
        var vertical = U32(data, 1632);
        if (horizontal is not (0 or uint.MaxValue) && vertical is not (0 or uint.MaxValue) && horizontal != vertical)
        {
            result.PixelAspectRatio = new PixelAspectRatioExpectation { HorizontalSpacing = horizontal, VerticalSpacing = vertical };
        }

        return result;
    }

    private static EncodedFields InspectCineon(ReadOnlySpan<byte> data)
    {
        // The Cineon 4.5 draft: the orientation code (field 1.12); the format has no color label
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != 0x802A5FD7 && BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x802A5FD7)
            throw new InvalidDataException("The Cineon magic number is missing.");

        return new EncodedFields
        {
            TransformOrientation = data[192] switch
            {
                0 => 1,
                1 => 4,
                2 => 2,
                3 => 3,
                4 => 5,
                5 => 6,
                6 => 8,
                7 => 7,
                _ => throw new InvalidDataException("The Cineon orientation code is not defined."),
            },
        };
    }

    private static EncodedFields InspectRadiance(ReadOnlySpan<byte> data)
    {
        var picture = Radiance.ReferenceRadiance.Read(data);
        var code = 1;
        foreach (var line in picture.HeaderLines.Where(line => line.StartsWith("PRIMARIES=", StringComparison.Ordinal)))
        {
            var values = line["PRIMARIES=".Length..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (values.Length != 8)
                continue;

            var primaries = values.Select(value => (float)double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            code = primaries switch
            {
                _ when primaries.SequenceEqual([0.640f, 0.330f, 0.290f, 0.600f, 0.150f, 0.060f, 0.333f, 0.333f]) => 1,
                _ when primaries.SequenceEqual([0.64f, 0.33f, 0.30f, 0.60f, 0.15f, 0.06f, 0.3127f, 0.3290f]) => 1,
                _ when primaries.SequenceEqual([0.708f, 0.292f, 0.170f, 0.797f, 0.131f, 0.046f, 0.3127f, 0.3290f]) => 9,
                _ when primaries.SequenceEqual([0.680f, 0.320f, 0.265f, 0.690f, 0.150f, 0.060f, 0.314f, 0.351f]) => 11,
                _ when primaries.SequenceEqual([0.680f, 0.320f, 0.265f, 0.690f, 0.150f, 0.060f, 0.3127f, 0.3290f]) => 12,
                _ => code,
            };
        }

        var result = new EncodedFields();
        if (code == 1)
        {
            result.TransferFunction = "linear";
        }
        else
        {
            result.ContainerCicp = new CicpExpectation { ColorPrimaries = code, TransferCharacteristics = 8, MatrixCoefficients = 0, FullRange = true };
        }

        return result;
    }

    /// <summary>
    /// OpenEXR: the attributes of the header, read from the OpenEXR File Layout. The samples are linear light: the
    /// <c>chromaticities</c> attribute of BT.2020 or P3 primaries is the CICP description with the linear transfer
    /// characteristics, and those of BT.709 (the default) the linear transfer function.
    /// </summary>
    private static EncodedFields InspectOpenExr(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || BinaryPrimitives.ReadInt32LittleEndian(data) != 20000630)
            throw new InvalidDataException("Not an OpenEXR file.");

        var position = 8;
        float[]? chromaticities = null;
        while (true)
        {
            if (position >= data.Length)
                throw new InvalidDataException("The OpenEXR header is truncated.");

            if (data[position] == 0)
                break;

            var name = ReadNullTerminated(data, ref position);
            _ = ReadNullTerminated(data, ref position);
            var size = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
            position += 4;
            if (name == "chromaticities" && size == 32)
            {
                chromaticities = new float[8];
                for (var i = 0; i < 8; i++)
                {
                    chromaticities[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(position + (4 * i))..]);
                }
            }

            position += size;
        }

        float[] bt709 = [0.64f, 0.33f, 0.30f, 0.60f, 0.15f, 0.06f, 0.3127f, 0.3290f];
        var primaries = chromaticities switch
        {
            null => 1,
            _ when chromaticities.SequenceEqual(bt709) => 1,
            _ when chromaticities.SequenceEqual([0.708f, 0.292f, 0.170f, 0.797f, 0.131f, 0.046f, 0.3127f, 0.3290f]) => 9,
            _ when chromaticities.SequenceEqual([0.680f, 0.320f, 0.265f, 0.690f, 0.150f, 0.060f, 0.314f, 0.351f]) => 11,
            _ when chromaticities.SequenceEqual([0.680f, 0.320f, 0.265f, 0.690f, 0.150f, 0.060f, 0.3127f, 0.3290f]) => 12,
            _ => 0,
        };
        var result = new EncodedFields();
        if (primaries == 1)
        {
            result.TransferFunction = "linear";
        }
        else if (primaries != 0)
        {
            result.ContainerCicp = new CicpExpectation { ColorPrimaries = primaries, TransferCharacteristics = 8, MatrixCoefficients = 0, FullRange = true };
        }

        return result;

        static string ReadNullTerminated(ReadOnlySpan<byte> data, ref int position)
        {
            var end = data[position..].IndexOf((byte)0);
            if (end < 0)
                throw new InvalidDataException("An OpenEXR name is not terminated.");

            var value = Encoding.UTF8.GetString(data.Slice(position, end));
            position += end + 1;
            return value;
        }
    }

    /// <summary>
    /// JPEG 2000: the fields come from <see cref="Jpeg2000.ReferenceJpeg2000"/>. The ICC profile of the first color
    /// specification box, the UUID boxes of the EXIF profile and of the XMP packet, and the capture resolution box of a
    /// JP2 file are read; a codestream has none of them. The resolution is reported when it is a whole number of grid
    /// points per meter (a denominator of 1 and an exponent of 0 on both axes).
    /// </summary>
    private static EncodedFields InspectJpeg2000(ReadOnlySpan<byte> data)
    {
        var file = Jpeg2000.ReferenceJpeg2000.Parse(data);
        var result = new EncodedFields
        {
            Icc = file.IccProfile,
            Exif = file.Exif,
            Xmp = file.Xmp,
        };
        if (file.CaptureResolution is { VerticalDenominator: 1, HorizontalDenominator: 1, VerticalExponent: 0, HorizontalExponent: 0 } resolution)
        {
            result.Resolution = new EncodedResolution { Unit = ResolutionExpectation.Meter, X = resolution.HorizontalNumerator, Y = resolution.VerticalNumerator };
        }

        return result;
    }

    /// <summary>
    /// JPEG XL: the fields come from <see cref="JpegXl.ReferenceJpegXl"/>. The <c>Exif</c> and <c>xml </c> boxes, the
    /// orientation, the ticks and the loops of the image header, and the duration of each shown frame are read. The color
    /// encoding of the header gives the linear transfer function and the equivalent CICP description. An ICC profile is
    /// entropy coded in the codestream: it is reported as present (<see cref="EncodedFields.HasUnreadIccProfile"/>), not read.
    /// </summary>
    private static EncodedFields InspectJpegXl(ReadOnlySpan<byte> data)
    {
        var file = JpegXl.ReferenceJpegXl.Parse(data);
        var result = new EncodedFields
        {
            Exif = file.Exif,
            Xmp = file.Xmp,
            TransformOrientation = file.Orientation,
            HasUnreadIccProfile = file.HasIccProfile,
        };

        if (!file.HasIccProfile)
        {
            // The primaries of ITU-T H.273 include their white point; the transfer functions are numbered with its code points
            var isSrgbSpace = file.WhitePoint == 1 && (file.ColorSpace == 1 || file.Primaries == 1);
            if (isSrgbSpace && file.Gamma is null && file.TransferFunction == 8)
            {
                result.TransferFunction = "linear";
            }
            else if (!(isSrgbSpace && file.Gamma is null && file.TransferFunction == 13) && file.Gamma is null)
            {
                int? primaries = (file.ColorSpace, file.Primaries, file.WhitePoint) switch
                {
                    (1, _, 1) => 1,
                    (0, 1, 1) => 1,
                    (0, 9, 1) => 9,
                    (0, 11, 11) => 11,
                    (0, 11, 1) => 12,
                    _ => null,
                };
                if (primaries is { } value)
                {
                    result.ContainerCicp = new CicpExpectation { ColorPrimaries = value, TransferCharacteristics = file.TransferFunction, MatrixCoefficients = 0, FullRange = true };
                }
            }
        }

        if (file.HasAnimation)
        {
            result.LoopValue = checked((int)file.LoopCount);
            foreach (var frame in file.GetDisplayedFrames())
            {
                result.FrameDelays.Add(new EncodedDelayExpectation { Ticks = frame.Duration, TicksPerSecondNumerator = file.TicksPerSecondNumerator, TicksPerSecondDenominator = file.TicksPerSecondDenominator });
            }
        }
        else
        {
            result.FrameDelays.Add(null);
        }

        return result;
    }

    /// <summary>
    /// AVIF and HEIC, which share the HEIF container: the fields come from <see cref="Heif.ReferenceHeif"/>. A file with
    /// the brand of the image sequences presents its track (the durations of its images over the time scale of the media:
    /// the sample deltas, or the distances between the composition times when composition offsets reorder the samples;
    /// the edit list; the <c>colr</c> boxes of the sample entry; and the <c>Exif</c> and XMP items of
    /// <see cref="Heif.ReferenceHeif.FindSequenceMetadata"/>); any other file its primary item (<c>colr</c> properties,
    /// <c>Exif</c> and XMP items, <c>irot</c> and <c>imir</c>).
    /// </summary>
    private static EncodedFields InspectHeif(ReadOnlySpan<byte> data, string formatName, string codecName)
    {
        var file = Heif.ReferenceHeif.Parse(data);
        var result = new EncodedFields();
        Heif.ReferenceHeif.ColorDescription? nclx;
        Heif.ReferenceHeif.ContentLightLevel? lightLevel;
        Heif.ReferenceHeif.MasteringDisplay? display;
        Heif.ReferenceHeif.PixelAspectRatio? pixelAspectRatio;
        if (file.IsSequence)
        {
            var track = file.ColorTrack ?? throw new InvalidDataException($"The {formatName} image sequence has no track of {codecName} images.");
            nclx = track.Nclx;
            lightLevel = track.ContentLightLevel;
            display = track.MasteringDisplay;
            pixelAspectRatio = track.PixelAspectRatio;
            result.Icc = track.IccProfile;
            result.TransformOrientation = track.Orientation;
            var (exif, xmp) = file.FindSequenceMetadata();
            if (exif is not null)
                result.Exif = file.ReadExifPayload(exif);

            if (xmp is not null)
                result.Xmp = file.ReadItemData(xmp);

            // The images that the edit list shows: the duration of the sample is the encoded field of an image that is
            // shown for all of it, and an image that is shown for a part of it has no field of its own
            // The samples of a codec that reorders its images have composition offsets: an image lasts until the
            // presentation time of the next one
            var presentation = track.CompositionOffsets is null ? track.GetPresentation(file.MovieTimescale) : null;
            if ((presentation?.Count ?? track.Samples.Count) > 1)
            {
                if (presentation is null)
                {
                    foreach (var (_, duration) in track.PresentationOrder)
                    {
                        result.FrameDelays.Add(new EncodedDelayExpectation { SampleDelta = duration, Timescale = track.Timescale });
                    }
                }
                else
                {
                    foreach (var image in presentation)
                    {
                        var sample = track.Samples[image.SampleIndex];
                        result.FrameDelays.Add(image.Numerator * track.Timescale == sample.Duration * image.Denominator ? new EncodedDelayExpectation { SampleDelta = sample.Duration, Timescale = track.Timescale } : null);
                    }
                }

                if (track.EditList is { Entries.Count: > 0 } edits)
                {
                    result.EditList = new EditListExpectation
                    {
                        Repeating = edits.IsRepeating,
                        SegmentDuration = edits.TotalSegmentDuration is { } segment ? checked((long)segment) : null,
                        TrackDuration = track.Duration is { } duration ? checked((long)duration) : null,
                    };
                }
            }
        }
        else
        {
            var primary = file.PrimaryItem ?? throw new InvalidDataException($"The {formatName} file has no primary item.");

            // An identity derivation is described by its own properties, or else by those of its input, and the samples
            // of the coded image go through the transformations of every item of the chain
            var chain = file.GetIdentityChain(primary);
            nclx = chain.Select(item => item.Nclx).FirstOrDefault(value => value is not null);
            if (file.IsBuiltImage(primary))
            {
                // An image that is built from other images has the color primaries and the transfer characteristics of
                // its own colr box, or else of the first image of its tree that has one; its pixels are red, green and
                // blue ones in full range
                var description = file.GetImageTree(primary).Select(item => item.Nclx).FirstOrDefault(value => value is not null);
                nclx = description is null ? null : new Heif.ReferenceHeif.ColorDescription(description.ColorPrimaries, description.TransferCharacteristics, 0, FullRange: true);
            }

            lightLevel = chain.Select(item => item.ContentLightLevel).FirstOrDefault(value => value is not null);
            display = chain.Select(item => item.MasteringDisplay).FirstOrDefault(value => value is not null);
            pixelAspectRatio = chain.Select(item => item.PixelAspectRatio).FirstOrDefault(value => value is not null);
            result.Icc = (file.IsBuiltImage(primary) ? file.GetImageTree(primary) : chain).Select(item => item.IccProfile).FirstOrDefault(value => value is not null);
            result.TransformOrientation = file.IsBuiltImage(primary) ? primary.Orientation : Heif.ReferenceHeif.ComposeOrientation(Heif.ReferenceHeif.GetTransforms(chain));
            foreach (var item in file.FindDescriptions(primary.Id))
            {
                if (item.Type == "Exif")
                {
                    result.Exif ??= file.ReadExifPayload(item);
                }
                else if (item.ContentType == "application/rdf+xml")
                {
                    result.Xmp ??= file.ReadItemData(item);
                }
            }
        }

        if (nclx is not null)
        {
            result.ContainerCicp = new CicpExpectation { ColorPrimaries = nclx.ColorPrimaries, TransferCharacteristics = nclx.TransferCharacteristics, MatrixCoefficients = nclx.MatrixCoefficients, FullRange = nclx.FullRange };
        }

        if (lightLevel is not null)
        {
            result.ContentLightLevel = new ContentLightLevelExpectation { MaxContentLightLevel = lightLevel.MaxContentLightLevel, MaxPictureAverageLightLevel = lightLevel.MaxPictureAverageLightLevel };
        }

        if (display is not null)
        {
            result.MasteringDisplay = new MasteringDisplayExpectation
            {
                Red = [display.Red.X, display.Red.Y],
                Green = [display.Green.X, display.Green.Y],
                Blue = [display.Blue.X, display.Blue.Y],
                WhitePoint = [display.WhitePoint.X, display.WhitePoint.Y],
                MaxLuminance = display.MaxLuminance,
                MinLuminance = display.MinLuminance,
            };
        }

        if (pixelAspectRatio is not null)
        {
            result.PixelAspectRatio = new PixelAspectRatioExpectation { HorizontalSpacing = pixelAspectRatio.HorizontalSpacing, VerticalSpacing = pixelAspectRatio.VerticalSpacing };
        }

        return result;
    }

    /// <summary>QOI has no metadata, timing or loop field: only the header colorspace (a transfer-function label) is read.</summary>
    private static EncodedFields InspectQoi(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14 || !data[..4].SequenceEqual("qoif"u8))
            throw new InvalidDataException("Missing QOI header.");

        return new EncodedFields
        {
            TransferFunction = data[13] switch
            {
                0 => "srgb",
                1 => "linear",
                _ => throw new InvalidDataException("Invalid QOI colorspace."),
            },
        };
    }

    /// <summary>
    /// BMP stores only the physical resolution (<c>biXPelsPerMeter</c>/<c>biYPelsPerMeter</c>, pixels per meter). The 12-byte
    /// OS/2 header has none; an OS/2 2.x header (16 to 64 bytes, other than the Windows lengths 40, 52 and 56) may stop
    /// before it, and stores pixels per meter only when its <c>usUnits</c> field is 0.
    /// </summary>
    private static EncodedFields InspectBmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14 || !data[..2].SequenceEqual("BM"u8))
            throw new InvalidDataException("Missing BMP file header.");

        Require(data, 14, 4);
        var headerLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        if (headerLength is not (12 or (>= 16 and <= 64) or 108 or 124))
            throw new InvalidDataException("The DIB header length is not one of the BMP headers.");

        Require(data, 14, headerLength);
        var result = new EncodedFields();
        if (headerLength < 32)
            return result;

        var isOs2 = headerLength is not (40 or 52 or 56 or 108 or 124);
        if (isOs2 && headerLength >= 42 && BinaryPrimitives.ReadUInt16LittleEndian(data[54..]) != 0)
            return result;

        var x = BinaryPrimitives.ReadInt32LittleEndian(data[38..]);
        var y = BinaryPrimitives.ReadInt32LittleEndian(data[42..]);
        if (x > 0 && y > 0)
        {
            result.Resolution = new EncodedResolution { Unit = "meter", X = x, Y = y };
        }

        return result;
    }

    /// <summary>TGA stores no timing, loop or metadata field this library exposes; the header is validated for plausibility.</summary>
    private static EncodedFields InspectTga(ReadOnlySpan<byte> data)
    {
        if (data.Length < 18)
            throw new InvalidDataException("Missing TGA header.");

        if (data[1] > 1 || data[2] is not (1 or 2 or 3 or 9 or 10 or 11))
            throw new InvalidDataException("Implausible TGA header.");

        return new EncodedFields();
    }

    /// <summary>Netpbm files store no timing, loop or metadata field; the magic number is validated.</summary>
    private static EncodedFields InspectPnm(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3 || data[0] != (byte)'P' || data[1] is < (byte)'1' or > (byte)'7')
            throw new InvalidDataException("Missing Netpbm magic number.");

        return new EncodedFields();
    }

    private static EncodedFields InspectPng(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || !data[..8].SequenceEqual(PngSignature))
            throw new InvalidDataException("Missing PNG signature.");

        var result = new EncodedFields();
        var offset = 8;
        while (offset < data.Length)
        {
            Require(data, offset, 8);
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[offset..]));
            var type = Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            Require(data, offset + 8, length + 4);
            var body = data.Slice(offset + 8, length);
            offset += 12 + length;
            switch (type)
            {
                case "acTL":
                    result.LoopValue = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                    break;
                case "fcTL":
                    result.FrameDelays.Add(new EncodedDelayExpectation { Numerator = BinaryPrimitives.ReadUInt16BigEndian(body[20..]), Denominator = BinaryPrimitives.ReadUInt16BigEndian(body[22..]) });
                    break;
                case "pHYs":
                    var x = BinaryPrimitives.ReadUInt32BigEndian(body);
                    var y = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                    result.Resolution = body[8] == 1 && x > 0 && y > 0 ? new EncodedResolution { Unit = ResolutionExpectation.Meter, X = (int)x, Y = (int)y } : null;

                    // Densities without unit: a pixel is as wide as the Y density for a height of the X density
                    result.PixelAspectRatio = body[8] == 0 && x > 0 && y > 0 ? new PixelAspectRatioExpectation { HorizontalSpacing = y, VerticalSpacing = x } : null;
                    break;
                case "iCCP":
                    var nameEnd = body.IndexOf((byte)0);
                    result.Icc = Inflate(body[(nameEnd + 2)..]);
                    break;
                case "eXIf":
                    result.Exif = body.ToArray();
                    break;
                case "tEXt":
                {
                    var separator = body.IndexOf((byte)0);
                    result.Text.Add(Text(Encoding.Latin1.GetString(body[..separator]), Encoding.Latin1.GetString(body[(separator + 1)..])));
                    break;
                }

                case "zTXt":
                {
                    var separator = body.IndexOf((byte)0);
                    result.Text.Add(Text(Encoding.Latin1.GetString(body[..separator]), Encoding.Latin1.GetString(Inflate(body[(separator + 2)..]))));
                    break;
                }

                case "iTXt":
                {
                    var separator = body.IndexOf((byte)0);
                    var keyword = Encoding.Latin1.GetString(body[..separator]);
                    var compressed = body[separator + 1] != 0;
                    var rest = body[(separator + 3)..];
                    var languageEnd = rest.IndexOf((byte)0);
                    var language = Encoding.ASCII.GetString(rest[..languageEnd]);
                    rest = rest[(languageEnd + 1)..];
                    var translatedEnd = rest.IndexOf((byte)0);
                    var translated = Encoding.UTF8.GetString(rest[..translatedEnd]);
                    var text = rest[(translatedEnd + 1)..];
                    var bytes = compressed ? Inflate(text) : text.ToArray();
                    if (keyword == "XML:com.adobe.xmp")
                    {
                        result.Xmp = bytes;
                    }
                    else
                    {
                        result.Text.Add(new TextEntryExpectation { Keyword = keyword, Value = Encoding.UTF8.GetString(bytes), LanguageTag = language.Length == 0 ? null : language, TranslatedKeyword = translated.Length == 0 ? null : translated });
                    }

                    break;
                }
            }

            if (type == "IEND")
                break;
        }

        return result;
    }

    private static EncodedFields InspectGif(ReadOnlySpan<byte> data)
    {
        if (data.Length < 13 || !(data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
            throw new InvalidDataException("Missing GIF signature.");

        var result = new EncodedFields();
        if (data[12] != 0)
        {
            // GIF89a section 18: the width of a pixel divided by its height is (value + 15) / 64, in lowest terms here
            var (numerator, denominator) = (data[12] + 15, 64);
            while (numerator % 2 == 0 && denominator > 1)
            {
                (numerator, denominator) = (numerator / 2, denominator / 2);
            }

            result.PixelAspectRatio = new PixelAspectRatioExpectation { HorizontalSpacing = numerator, VerticalSpacing = denominator };
        }

        var offset = 13;
        if ((data[10] & 0x80) != 0)
        {
            offset += 3 * (2 << (data[10] & 7));
        }

        EncodedDelayExpectation? pendingDelay = null;
        while (true)
        {
            Require(data, offset, 1);
            var introducer = data[offset];
            if (introducer == 0x3B)
                break;

            if (introducer == 0x21)
            {
                Require(data, offset, 2);
                var label = data[offset + 1];
                offset += 2;
                var body = new List<byte>();
                var first = true;
                while (true)
                {
                    Require(data, offset, 1);
                    var size = data[offset];
                    if (size == 0)
                    {
                        offset++;
                        break;
                    }

                    Require(data, offset + 1, size);
                    var block = data.Slice(offset + 1, size);
                    if (label == 0xFF && !first && body.Count >= 11 && (Encoding.ASCII.GetString([.. body.Take(11)]) is "NETSCAPE2.0" or "ANIMEXTS1.0") && block[0] == 1)
                    {
                        result.LoopValue = BinaryPrimitives.ReadUInt16LittleEndian(block[1..]);
                    }

                    body.AddRange(block);
                    first = false;
                    offset += 1 + size;
                }

                if (label == 0xF9)
                {
                    pendingDelay = new EncodedDelayExpectation { Hundredths = body[1] | (body[2] << 8) };
                }
                else if (label == 0xFE)
                {
                    result.Text.Add(Text("Comment", Encoding.Latin1.GetString([.. body])));
                }

                continue;
            }

            if (introducer != 0x2C)
                throw new InvalidDataException($"Unexpected GIF block 0x{introducer:X2} at offset {offset}.");

            Require(data, offset, 10);
            var flags = data[offset + 9];
            offset += 10;
            if ((flags & 0x80) != 0)
            {
                offset += 3 * (2 << (flags & 7));
            }

            offset++; // LZW minimum code size
            while (true)
            {
                Require(data, offset, 1);
                var size = data[offset];
                offset += 1 + size;
                if (size == 0)
                    break;
            }

            result.FrameDelays.Add(pendingDelay);
            pendingDelay = null;
        }

        return result;
    }

    private static EncodedFields InspectJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2 || data[0] != 0xFF || data[1] != 0xD8)
            throw new InvalidDataException("Missing JPEG SOI marker.");

        var result = new EncodedFields();
        var iccChunks = new SortedDictionary<int, byte[]>();
        var offset = 2;
        while (offset + 4 <= data.Length)
        {
            if (data[offset] != 0xFF)
                throw new InvalidDataException($"Expected a JPEG marker at offset {offset}.");

            var marker = data[offset + 1];
            if (marker is 0xD9 or 0xDA)
                break; // Metadata segments precede the first scan

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
            Require(data, offset + 2, length);
            var body = data.Slice(offset + 4, length - 2);
            offset += 2 + length;
            if (marker == 0xE0 && body.StartsWith("JFIF\0"u8))
            {
                var units = body[7];
                var x = BinaryPrimitives.ReadUInt16BigEndian(body[8..]);
                var y = BinaryPrimitives.ReadUInt16BigEndian(body[10..]);
                result.Resolution = units is 1 or 2 && x > 0 && y > 0 ? new EncodedResolution { Unit = units == 1 ? ResolutionExpectation.Inch : ResolutionExpectation.Centimeter, X = x, Y = y } : null;
            }
            else if (marker == 0xE1 && body.StartsWith("Exif\0\0"u8))
            {
                result.Exif = body[6..].ToArray();
            }
            else if (marker == 0xE1 && body.StartsWith("http://ns.adobe.com/xap/1.0/\0"u8))
            {
                result.Xmp = body[29..].ToArray();
            }
            else if (marker == 0xE2 && body.StartsWith("ICC_PROFILE\0"u8))
            {
                iccChunks[body[12]] = body[14..].ToArray();
            }
            else if (marker == 0xFE)
            {
                result.Text.Add(Text("Comment", Encoding.Latin1.GetString(body)));
            }
        }

        if (iccChunks.Count > 0)
        {
            result.Icc = iccChunks.Values.SelectMany(chunk => chunk).ToArray();
        }

        return result;
    }

    private static EncodedFields InspectWebP(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
            throw new InvalidDataException("Missing RIFF/WEBP signature.");

        var riffEnd = 8 + (long)BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (riffEnd > data.Length)
            throw new InvalidDataException("The RIFF size exceeds the data.");

        var result = new EncodedFields();
        var offset = 12;
        var extended = false;
        while (offset < riffEnd)
        {
            Require(data, offset, 8);
            var type = Encoding.ASCII.GetString(data.Slice(offset, 4));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            if (length > int.MaxValue - 9)
                throw new InvalidDataException($"Chunk '{type}' declares {length} bytes.");

            Require(data, offset + 8, (int)length);
            var body = data.Slice(offset + 8, (int)length);
            offset += 8 + (int)length + ((int)length & 1);
            switch (type)
            {
                case "VP8X":
                    extended = true;
                    break;
                case "ANIM":
                    result.LoopValue = BinaryPrimitives.ReadUInt16LittleEndian(body[4..]);
                    break;
                case "ANMF":
                    result.FrameDelays.Add(new EncodedDelayExpectation { Milliseconds = body[12] | (body[13] << 8) | (body[14] << 16) });
                    break;

                // Metadata chunks are only meaningful in the extended layout (a simple file ends with its image chunk)
                case "ICCP" when extended:
                    result.Icc = body.ToArray();
                    break;
                case "EXIF" when extended:
                    result.Exif = body.StartsWith("Exif\0\0"u8) ? body[6..].ToArray() : body.ToArray();
                    break;
                case "XMP " when extended:
                    result.Xmp = body.ToArray();
                    break;
            }
        }

        return result;
    }

    private static TextEntryExpectation Text(string keyword, string value) => new() { Keyword = keyword, Value = value, LanguageTag = null, TranslatedKeyword = null };

    private static byte[] Inflate(ReadOnlySpan<byte> zlibData)
    {
        using var input = new MemoryStream(zlibData.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = zlib.Read(buffer)) > 0)
        {
            output.Write(buffer, 0, read);
            if (output.Length > MaxInflatedBytes)
                throw new InvalidDataException("Compressed metadata exceeds the inspection bound.");
        }

        return output.ToArray();
    }

    private static void Require(ReadOnlySpan<byte> data, int offset, int count)
    {
        if (offset < 0 || count < 0 || (long)offset + count > data.Length)
            throw new InvalidDataException($"Truncated container: {count} bytes needed at offset {offset}, {data.Length} available.");
    }
}
