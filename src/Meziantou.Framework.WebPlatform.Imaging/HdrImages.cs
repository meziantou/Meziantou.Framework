using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>The colors of the high dynamic range images: the profile of the encoded ones, and the conversion of the decoded ones.</summary>
internal static class HdrImages
{
    /// <summary>The nominal peak of the display the HLG samples are rendered for (Rec. ITU-R BT.2100), in cd/m².</summary>
    private const double HlgPeakLuminance = 1000;

    private static readonly Lazy<IccProfile> Bt2020PqProfile = new(() => CreatePqProfile(CicpPrimaries.Bt2020, "BT.2020 PQ"));
    private static readonly Lazy<IccProfile> DisplayP3PqProfile = new(() => CreatePqProfile(12, "Display P3 PQ"));

    /// <summary>
    /// Returns the ICC profile of the PQ samples of color primaries (BT.2020 or Display P3), for the formats without CICP color
    /// description (WebP): its <c>cicp</c> tag describes the high dynamic range, and its tone curves give the standard one
    /// (the colors brighter than the white are clipped) to the readers that do not read this tag.
    /// </summary>
    public static IccProfile GetPqProfile(byte primaries) => primaries == CicpPrimaries.Bt2020 ? Bt2020PqProfile.Value : DisplayP3PqProfile.Value;

    /// <summary>Returns whether the samples of a CICP color description are high dynamic range ones that <see cref="ConvertToExtendedSrgb(ReadOnlySpan{Rgba64}, CicpColorDescription)"/> converts.</summary>
    public static bool IsSupported(CicpColorDescription? cicp) => cicp is not null && CicpTransfer.IsHdr(cicp.TransferCharacteristics) && CicpPrimaries.IsSupported(cicp.ColorPrimaries);

    /// <summary>
    /// Converts PQ or HLG samples to sRGB half floats where 1 is the white of the standard dynamic range (203 cd/m²), without
    /// compressing the highlights nor clipping the gamut. The HLG samples are rendered for a display of 1,000 cd/m².
    /// </summary>
    public static RgbaHalf[]? ConvertToExtendedSrgb(ReadOnlySpan<Rgba64> pixels, CicpColorDescription cicp)
    {
        Span<double> matrix = stackalloc double[9];
        if (!TryGetMatrixToSrgb(cicp.ColorPrimaries, matrix))
            return null;

        Span<double> coefficients = [0, 1, 0];
        var isHlg = cicp.TransferCharacteristics == CicpTransfer.Hlg;
        if (isHlg && cicp.ColorPrimaries != 10 && !CicpPrimaries.TryGetLuminanceCoefficients(cicp.ColorPrimaries, coefficients))
            return null;

        var table = CicpTransfer.GetDecode16(cicp.TransferCharacteristics);
        var result = new RgbaHalf[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            var r = table[pixel.R];
            var g = table[pixel.G];
            var b = table[pixel.B];

            // The light of the display: a fraction of 10,000 cd/m² for PQ; for HLG, the light of the scene with the OOTF of
            // the display, whose gamma is 1.2
            double scale;
            if (isHlg)
            {
                var luminance = (coefficients[0] * r) + (coefficients[1] * g) + (coefficients[2] * b);
                scale = luminance > 0 ? HlgPeakLuminance * Math.Pow(luminance, 0.2) / HdrPixels.WhiteLuminance : 0;
            }
            else
            {
                scale = HdrPixels.MaxLinearValue;
            }

            result[i] = Convert(r * scale, g * scale, b * scale, (Half)(pixel.A / 65535f), matrix);
        }

        return result;
    }

    /// <summary>Converts linear light (1 is the white of the standard dynamic range) to sRGB half floats, without clipping.</summary>
    /// <param name="image">The pixels, which a CICP color description or the linear sRGB transfer function describes.</param>
    public static RgbaHalf[]? ConvertToExtendedSrgb(Image<RgbaFloat> image)
    {
        Span<double> matrix = stackalloc double[9];
        if (!TryGetMatrixToSrgb(image.Metadata.Cicp?.ColorPrimaries ?? CicpPrimaries.Bt709, matrix))
            return null;

        var pixels = new RgbaFloat[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels, 0);
        var result = new RgbaHalf[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            result[i] = Convert(pixels[i].R, pixels[i].G, pixels[i].B, (Half)pixels[i].A, matrix);
        }

        return result;
    }

    private static RgbaHalf Convert(double r, double g, double b, Half alpha, ReadOnlySpan<double> matrix)
        => new(
            ToHalf((matrix[0] * r) + (matrix[1] * g) + (matrix[2] * b)),
            ToHalf((matrix[3] * r) + (matrix[4] * g) + (matrix[5] * b)),
            ToHalf((matrix[6] * r) + (matrix[7] * g) + (matrix[8] * b)),
            alpha);

    private static Half ToHalf(double linear) => (Half)Math.Clamp(ColorSpaces.Encode(linear), (float)Half.MinValue, (float)Half.MaxValue);

    /// <summary>Computes the matrix from linear light of color primaries to linear sRGB (the white points are adapted).</summary>
    private static bool TryGetMatrixToSrgb(byte primaries, Span<double> matrix)
    {
        if (primaries == CicpPrimaries.Bt709)
        {
            matrix.Clear();
            matrix[0] = matrix[4] = matrix[8] = 1;
            return true;
        }

        Span<double> source = stackalloc double[9];
        Span<double> srgb = stackalloc double[9];
        Span<double> inverse = stackalloc double[9];
        if (!new CicpColorSpace(primaries, CicpTransfer.Linear, IsGray: false).TryGetToConnectionSpace(source)
            || !new CicpColorSpace(CicpPrimaries.Bt709, CicpTransfer.Linear, IsGray: false).TryGetToConnectionSpace(srgb)
            || !ChromaticityMath.TryInvert(srgb, inverse))
        {
            return false;
        }

        ChromaticityMath.Multiply(inverse, source, matrix);
        return true;
    }

    private static IccProfile CreatePqProfile(byte primaries, string description)
    {
        const int CurveLength = 4096;
        const string Copyright = "Public domain (CC0-1.0)";
        ReadOnlySpan<double> d50 = [IccColorimetry.D50X, IccColorimetry.D50Y, IccColorimetry.D50Z];
        var colorants = new double[9];
        var adaptation = new double[9];
        _ = new CicpColorSpace(primaries, CicpTransfer.Linear, IsGray: false).TryGetToConnectionSpace(colorants);
        _ = ChromaticityMath.TryGetBradfordAdaptation(0.3127, 0.3290, d50, adaptation);

        var curve = new byte[12 + (CurveLength * 2)];
        "curv"u8.CopyTo(curve);
        BinaryPrimitives.WriteUInt32BigEndian(curve.AsSpan(8), CurveLength);
        for (var i = 0; i < CurveLength; i++)
        {
            var value = CicpTransfer.Decode(CicpTransfer.Pq, i / (CurveLength - 1.0)) * HdrPixels.MaxLinearValue;
            BinaryPrimitives.WriteUInt16BigEndian(curve.AsSpan(12 + (i * 2)), ColorSpaces.ToUInt16((float)value));
        }

        (string Signature, byte[] Data)[] tags =
        [
            ("desc", CreateText(description)),
            ("cprt", CreateText(Copyright)),
            ("wtpt", CreateNumbers("XYZ ", d50)),
            ("chad", CreateNumbers("sf32", adaptation)),
            ("cicp", [.. "cicp"u8, 0, 0, 0, 0, primaries, CicpTransfer.Pq, 0, 1]),
            ("rXYZ", CreateNumbers("XYZ ", [colorants[0], colorants[3], colorants[6]])),
            ("gXYZ", CreateNumbers("XYZ ", [colorants[1], colorants[4], colorants[7]])),
            ("bXYZ", CreateNumbers("XYZ ", [colorants[2], colorants[5], colorants[8]])),
            ("rTRC", curve),
            ("gTRC", curve),
            ("bTRC", curve),
        ];

        // Layout: header, tag table, then each distinct tag data on a 4-byte boundary (the three curves share theirs)
        const int HeaderSize = 128;
        const int TagEntrySize = 12;
        var data = new List<byte>(new byte[HeaderSize + 4 + (tags.Length * TagEntrySize)]);
        var offsets = new int[tags.Length];
        for (var i = 0; i < tags.Length; i++)
        {
            if (i > 0 && ReferenceEquals(tags[i].Data, tags[i - 1].Data))
            {
                offsets[i] = offsets[i - 1];
                continue;
            }

            offsets[i] = data.Count;
            data.AddRange(tags[i].Data);
            data.AddRange(new byte[-data.Count & 3]);
        }

        var profile = data.ToArray();
        var span = profile.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, (uint)profile.Length);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], 0x04400000);
        "mntr"u8.CopyTo(span[12..]);
        "RGB "u8.CopyTo(span[16..]);
        "XYZ "u8.CopyTo(span[20..]);

        // Creation date: 2026-01-01 00:00:00 UTC
        BinaryPrimitives.WriteUInt16BigEndian(span[24..], 2026);
        BinaryPrimitives.WriteUInt16BigEndian(span[26..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(span[28..], 1);
        "acsp"u8.CopyTo(span[36..]);
        WriteNumbers(span[68..], d50);
        BinaryPrimitives.WriteUInt32BigEndian(span[HeaderSize..], (uint)tags.Length);
        for (var i = 0; i < tags.Length; i++)
        {
            var entry = span.Slice(HeaderSize + 4 + (i * TagEntrySize), TagEntrySize);
            Encoding.ASCII.GetBytes(tags[i].Signature, entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)offsets[i]);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)tags[i].Data.Length);
        }

        return new IccProfile(new MetadataBlob(profile));

        static byte[] CreateNumbers(string type, ReadOnlySpan<double> values)
        {
            var tag = new byte[8 + (values.Length * 4)];
            Encoding.ASCII.GetBytes(type, tag);
            WriteNumbers(tag.AsSpan(8), values);
            return tag;
        }

        static void WriteNumbers(Span<byte> destination, ReadOnlySpan<double> values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(destination[(i * 4)..], (int)Math.Round(values[i] * 65536, MidpointRounding.AwayFromZero));
            }
        }

        // multiLocalizedUnicodeType, with one record (en-US)
        static byte[] CreateText(string text)
        {
            var tag = new byte[28 + (text.Length * 2)];
            "mluc"u8.CopyTo(tag);
            BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(8), 1);
            BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(12), 12);
            "enUS"u8.CopyTo(tag.AsSpan(16));
            BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(20), (uint)(text.Length * 2));
            BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(24), 28);
            Encoding.BigEndianUnicode.GetBytes(text, tag.AsSpan(28));
            return tag;
        }
    }
}
