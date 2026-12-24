using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The constants of the Radiance picture format (Radiance File Formats, "Picture File Format"; Greg Ward, "Real Pixels",
/// Graphics Gems II) shared by the decoder and the encoder: the identifiers, the variables of the information header, the
/// limits of the run-length encodings, and the conversions between RGBE pixels and floating-point colors.
/// </summary>
/// <remarks>
/// <para>
/// A pixel is four bytes: a mantissa for each of the three colors, then an exponent they share. The exponent 0 is black;
/// otherwise a mantissa <c>m</c> with the exponent <c>e</c> is the color <c>(m + 0.5) × 2^(e - 136)</c>, the middle of the
/// interval the writer truncated the color into (the reference routines of Radiance read it so; FFmpeg reads
/// <c>m × 2^(e - 136)</c>). These values are exact in single precision: 9 significant bits, and the smallest one,
/// <c>0.5 × 2^-135</c>, is a subnormal float.
/// </para>
/// <para>
/// The writer gives the largest color of a pixel the exponent <c>e</c> for which it is in [2^(e - 1), 2^e), and each color
/// the mantissa <c>floor(c × 2^(8 - e))</c>, computed exactly (a scaling by a power of two), so the largest one is in
/// [128, 255]. A pixel whose largest color is at most 1E-32 is black, as Radiance writes it.
/// </para>
/// </remarks>
internal static class RadianceFormat
{
    /// <summary>The standard identifier of the first line of the information header.</summary>
    public static ReadOnlySpan<byte> RadianceSignature => "#?RADIANCE\n"u8;

    /// <summary>The identifier other writers put on the first line.</summary>
    public static ReadOnlySpan<byte> RgbeSignature => "#?RGBE\n"u8;

    /// <summary>The <c>FORMAT</c> value of RGB pixels.</summary>
    public const string RgbeFormat = "32-bit_rle_rgbe";

    /// <summary>The <c>FORMAT</c> value of CIE XYZ pixels.</summary>
    public const string XyzeFormat = "32-bit_rle_xyze";

    /// <summary>The shortest scanline that uses the new run-length encoding.</summary>
    public const int MinEncodedLength = 8;

    /// <summary>The longest scanline that uses the new run-length encoding (its length is a 15-bit number).</summary>
    public const int MaxEncodedLength = 0x7FFF;

    /// <summary>The longest run of one run code of the new encoding (the code is the length plus 128).</summary>
    public const int MaxRun = 127;

    /// <summary>The longest literal of the new encoding: a code of 1 to 128 is followed by as many bytes.</summary>
    public const int MaxLiteral = 128;

    /// <summary>The shortest run the encoder writes with a run code: a shorter one is cheaper in a literal.</summary>
    public const int MinRun = 4;

    /// <summary>The longest resolution string the decoder reads, its line feed included.</summary>
    public const int MaxResolutionLineLength = 64;

    /// <summary>The smallest color that cannot be stored: 2^127, whose exponent byte would be 256.</summary>
    public const double MaxColorExcluded = 1.7014118346046923E+38;

    /// <summary>The largest color of a pixel at or below which the encoder writes black, as Radiance writes it.</summary>
    public const double BlackThreshold = 1e-32;

    /// <summary>The factors of the exponents: <c>2^(e - 136)</c>, and 0 for the exponent 0.</summary>
    private static readonly float[] ExponentScales = CreateExponentScales();

    /// <summary>
    /// Determines whether the data starts with one of the two identifiers, its line ending with a line feed or with a
    /// carriage return and a line feed (a file whose lines were converted to the Windows line ends).
    /// </summary>
    public static bool MatchesSignature(ReadOnlySpan<byte> prefix) => StartsWithLine(prefix, RadianceSignature) || StartsWithLine(prefix, RgbeSignature);

    private static bool StartsWithLine(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> signature)
    {
        var identifier = signature[..^1];
        if (!prefix.StartsWith(identifier))
            return false;

        var end = prefix[identifier.Length..];
        return end.StartsWith("\n"u8) || end.StartsWith("\r\n"u8);
    }

    /// <summary>Gets the factor of an exponent byte: <c>2^(e - 136)</c>, or 0 for the exponent 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float GetScale(byte exponent) => ExponentScales[exponent];

    /// <summary>Converts RGBE pixels to <see cref="PixelFormat.RgbaFloat"/> pixels with an alpha of 1.</summary>
    /// <param name="rgbe">Four bytes per pixel.</param>
    /// <param name="pixels">Four floats per pixel.</param>
    public static void ToFloats(ReadOnlySpan<byte> rgbe, Span<float> pixels)
    {
        var count = rgbe.Length / 4;
        if (pixels.Length < count * 4)
            throw new ArgumentException("The destination cannot hold the pixels.", nameof(pixels));

        for (var i = 0; i < count; i++)
        {
            var offset = i * 4;
            var scale = ExponentScales[rgbe[offset + 3]];
            pixels[offset] = (rgbe[offset] + 0.5f) * scale;
            pixels[offset + 1] = (rgbe[offset + 1] + 0.5f) * scale;
            pixels[offset + 2] = (rgbe[offset + 2] + 0.5f) * scale;
            pixels[offset + 3] = 1f;
        }
    }

    /// <summary>Converts one RGBE pixel to a floating-point pixel with an alpha of 1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ToFloats(ReadOnlySpan<byte> rgbe, int offset, Span<float> pixel)
    {
        var scale = ExponentScales[rgbe[offset + 3]];
        pixel[0] = (rgbe[offset] + 0.5f) * scale;
        pixel[1] = (rgbe[offset + 1] + 0.5f) * scale;
        pixel[2] = (rgbe[offset + 2] + 0.5f) * scale;
        pixel[3] = 1f;
    }

    /// <summary>
    /// Converts a color to an RGBE pixel. The colors must be finite, not negative, and below 2^127 (<see cref="CanStore"/>).
    /// </summary>
    /// <returns>The pixel, red in the low byte and the exponent in the high byte.</returns>
    public static uint FromColor(double red, double green, double blue)
    {
        var max = Math.Max(red, Math.Max(green, blue));
        if (max <= BlackThreshold)
            return 0;

        // max is in [2^(e - 1), 2^e): the scaling by 2^(8 - e) puts it in [128, 256), and is exact
        var exponent = Math.ILogB(max) + 1;
        var shift = 8 - exponent;
        var r = (uint)Math.Floor(Math.ScaleB(red, shift));
        var g = (uint)Math.Floor(Math.ScaleB(green, shift));
        var b = (uint)Math.Floor(Math.ScaleB(blue, shift));
        return r | (g << 8) | (b << 16) | ((uint)(exponent + 128) << 24);
    }

    /// <summary>Determines whether a color can be stored: finite, not negative, and below 2^127.</summary>
    public static bool CanStore(double value) => value >= 0 && value < MaxColorExcluded;

    /// <summary>
    /// Determines whether every pixel of <see cref="PixelFormat.RgbaFloat"/> samples has an alpha of 1 and colors that can be
    /// stored (<see cref="CanStore"/>). With hardware vectors, one pixel is compared at a time; the result equals
    /// <see cref="AreOpaqueAndStorableScalar(ReadOnlySpan{float})"/>.
    /// </summary>
    /// <param name="pixels">Four floats per pixel.</param>
    public static bool AreOpaqueAndStorable(ReadOnlySpan<float> pixels)
    {
        if (!Vector128.IsHardwareAccelerated)
            return AreOpaqueAndStorableScalar(pixels);

        // The alpha is between 1 and the number after 1, excluded, as the colors are between 0 and 2^127
        ref var source = ref unsafe(MemoryMarshal.GetReference(pixels));
        var low = Vector128.Create(0f, 0f, 0f, 1f);
        var high = Vector128.Create((float)MaxColorExcluded, (float)MaxColorExcluded, (float)MaxColorExcluded, MathF.BitIncrement(1f));
        var valid = Vector128<float>.AllBitsSet;
        for (var i = 0; i <= pixels.Length - Vector128<float>.Count; i += Vector128<float>.Count)
        {
            var pixel = unsafe(Vector128.LoadUnsafe(ref source, (nuint)i));
            valid &= Vector128.GreaterThanOrEqual(pixel, low) & Vector128.LessThan(pixel, high);
        }

        return valid.AsUInt32() == Vector128<uint>.AllBitsSet;
    }

    /// <summary>The pixel-at-a-time reference of <see cref="AreOpaqueAndStorable(ReadOnlySpan{float})"/>.</summary>
    /// <param name="pixels">Four floats per pixel.</param>
    internal static bool AreOpaqueAndStorableScalar(ReadOnlySpan<float> pixels)
    {
        for (var i = 0; i + 4 <= pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 1f || !CanStore(pixels[i]) || !CanStore(pixels[i + 1]) || !CanStore(pixels[i + 2]))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Determines whether every pixel of <see cref="PixelFormat.RgbaHalf"/> samples (bit patterns) has an alpha of 1 and
    /// colors that are finite and have no sign bit, which can all be stored: <see langword="false"/> for a negative zero.
    /// </summary>
    /// <param name="pixels">Four halves per pixel.</param>
    public static bool AreOpaqueAndStorable(ReadOnlySpan<ushort> pixels)
    {
        const ushort One = 0x3C00;
        const ushort Largest = 0x7BFF;
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            ref var source = ref unsafe(MemoryMarshal.GetReference(pixels));
            var low = Vector128.Create(0, 0, 0, One, 0, 0, 0, One);
            var high = Vector128.Create(Largest, Largest, Largest, One, Largest, Largest, Largest, One);
            var valid = Vector128<ushort>.AllBitsSet;
            for (; i <= pixels.Length - Vector128<ushort>.Count; i += Vector128<ushort>.Count)
            {
                var pair = unsafe(Vector128.LoadUnsafe(ref source, (nuint)i));
                valid &= Vector128.Equals(Vector128.Clamp(pair, low, high), pair);
            }

            if (valid != Vector128<ushort>.AllBitsSet)
                return false;
        }

        for (; i + 4 <= pixels.Length; i += 4)
        {
            if (pixels[i + 3] != One || pixels[i] > Largest || pixels[i + 1] > Largest || pixels[i + 2] > Largest)
                return false;
        }

        return true;
    }

    public static InvalidImageContentException Invalid(string message) => new("The Radiance HDR file is invalid: " + message, ImageFormat.Radiance);

    public static UnsupportedImageFeatureException Unsupported(string message, string feature) => new(message, ImageFormat.Radiance, feature);

    private static float[] CreateExponentScales()
    {
        var scales = new float[256];
        for (var e = 1; e < scales.Length; e++)
        {
            scales[e] = MathF.ScaleB(1f, e - 136);
        }

        return scales;
    }
}
