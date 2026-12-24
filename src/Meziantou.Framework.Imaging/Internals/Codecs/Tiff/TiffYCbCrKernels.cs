using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The vector paths of <see cref="TiffYCbCrConverter"/> for the full-range ITU-R BT.601 samples: the samples of the data
/// units are gathered into rows of luma and chroma samples, one per pixel, and 16 pixels are converted at a time.
/// </summary>
/// <remarks>
/// <para>
/// With an integer Y' and the default coefficients, the conversion is <c>R = Y + 1.402 * Cr'</c>, <c>B = Y + 1.772 * Cb'</c>
/// and <c>G = Y - (0.114 * 1.772 * Cb' + 0.299 * 1.402 * Cr') / 0.587</c>, where Cb' and Cr' are integers from -128 to 127.
/// The products are computed with 20 fractional bits and rounded to the nearest integer, ties upward: exactly the
/// results of the double-precision formulas, for every color (a test compares them all). The bias of the rounding of the
/// blue sum is a little more than one half: its tie at Cb' = -125 is otherwise rounded downward.
/// </para>
/// <para>
/// The green sum has two ties, (Cb', Cr') = (-50, 50) and (50, -50), whose double-precision results depend on the rounding
/// errors of the formula: a group of pixels that has one is left to the scalar code.
/// </para>
/// </remarks>
internal static class TiffYCbCrKernels
{
    /// <summary>The number of bytes of the shuffles of a gathered row (<see cref="CreateGatherIndexes"/>).</summary>
    public const int GatherIndexesLength = 48;

    private const int FractionBits = 20;
    private const int Rounding = 1 << (FractionBits - 1);
    private const int BlueRounding = Rounding + 64;
    private const int CrToRed = 1470103;
    private const int CbToBlue = 1858077;
    private const int CbToGreen = -360853;
    private const int CrToGreen = -748826;

    /// <summary>Gets a value indicating whether the vector paths are used.</summary>
    public static bool IsSupported => Vector128.IsHardwareAccelerated;

    /// <summary>
    /// Creates the indexes that gather the samples of 16 pixels from the data units that hold them, when these units have at
    /// most 48 bytes.
    /// </summary>
    /// <param name="indexes">Exactly <see cref="GatherIndexesLength"/> bytes.</param>
    /// <param name="horizontal">The number of pixels of a row of a data unit.</param>
    /// <param name="unitLength">The number of bytes of a data unit.</param>
    /// <param name="offset">The place of the first sample in a data unit.</param>
    /// <param name="isLuma">Whether each pixel of the unit has its own sample; the chroma sample is the one of all of them.</param>
    public static void CreateGatherIndexes(Span<byte> indexes, int horizontal, int unitLength, int offset, bool isLuma)
    {
        // Three shuffles of 16 indexes, one for each vector of the units: 0xFF selects zero
        indexes.Fill(0xFF);
        if (GetGroupLength(horizontal, unitLength) > 48)
            return;

        for (var x = 0; x < 16; x++)
        {
            var position = (x / horizontal * unitLength) + offset + (isLuma ? x % horizontal : 0);
            indexes[(position / 16 * 16) + x] = (byte)(position % 16);
        }
    }

    /// <summary>Gathers the samples of the first pixels of a row, one per pixel, from its data units.</summary>
    /// <param name="units">The data units, from the one of the first pixel.</param>
    /// <param name="samples">The samples, one per pixel.</param>
    /// <param name="indexes">The indexes of <see cref="CreateGatherIndexes"/>.</param>
    /// <param name="horizontal">The number of pixels of a row of a data unit.</param>
    /// <param name="unitLength">The number of bytes of a data unit.</param>
    /// <param name="offset">The place of the first sample in a data unit.</param>
    /// <param name="isLuma">Whether each pixel of the unit has its own sample.</param>
    public static void Gather(ReadOnlySpan<byte> units, Span<byte> samples, ReadOnlySpan<byte> indexes, int horizontal, int unitLength, int offset, bool isLuma)
    {
        var x = 0;
        var groupLength = GetGroupLength(horizontal, unitLength);
        if (IsSupported && groupLength <= 48 && units.Length >= 48)
        {
            var shuffle0 = Vector128.Create(indexes);
            var shuffle1 = Vector128.Create(indexes[16..]);
            var shuffle2 = Vector128.Create(indexes[32..]);
            ref var input = ref unsafe(MemoryMarshal.GetReference(units));
            ref var output = ref unsafe(MemoryMarshal.GetReference(samples));
            for (var position = 0; x <= samples.Length - 16 && position <= units.Length - 48; x += 16, position += groupLength)
            {
                var gathered = Vector128.ShuffleNative(unsafe(Vector128.LoadUnsafe(ref input, (nuint)position)), shuffle0)
                    | Vector128.ShuffleNative(unsafe(Vector128.LoadUnsafe(ref input, (nuint)position + 16)), shuffle1)
                    | Vector128.ShuffleNative(unsafe(Vector128.LoadUnsafe(ref input, (nuint)position + 32)), shuffle2);
                unsafe { gathered.StoreUnsafe(ref output, (nuint)x); }
            }
        }

        // The first pixel left is the first one of its unit: 16 is a multiple of the subsampling factors
        var unit = x / horizontal * unitLength;
        while (x < samples.Length)
        {
            for (var dx = 0; dx < horizontal && x < samples.Length; dx++, x++)
            {
                samples[x] = units[unit + offset + (isLuma ? dx : 0)];
            }

            unit += unitLength;
        }
    }

    /// <summary>Converts groups of 16 pixels to interleaved RGB samples, up to the first one that is left to the scalar code.</summary>
    /// <returns>The number of pixels converted.</returns>
    public static int Convert(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blue, ReadOnlySpan<byte> red, Span<byte> destination)
    {
        if (!IsSupported)
            return 0;

        var length = Math.Min(Math.Min(luma.Length, destination.Length / 3), Math.Min(blue.Length, red.Length));
        ref var lumaStart = ref unsafe(MemoryMarshal.GetReference(luma));
        ref var blueStart = ref unsafe(MemoryMarshal.GetReference(blue));
        ref var redStart = ref unsafe(MemoryMarshal.GetReference(red));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        var x = 0;
        for (; x <= length - 16; x += 16)
        {
            var y = unsafe(Vector128.LoadUnsafe(ref lumaStart, (nuint)x));
            var cb = unsafe(Vector128.LoadUnsafe(ref blueStart, (nuint)x));
            var cr = unsafe(Vector128.LoadUnsafe(ref redStart, (nuint)x));
            var ties = (Vector128.Equals(cb, Vector128.Create((byte)78)) & Vector128.Equals(cr, Vector128.Create((byte)178)))
                | (Vector128.Equals(cb, Vector128.Create((byte)178)) & Vector128.Equals(cr, Vector128.Create((byte)78)));
            if (ties != Vector128<byte>.Zero)
                break;

            var (yLow, yHigh) = Vector128.Widen(y);
            var center = Vector128.Create((short)128);
            var (cbLow, cbHigh) = Vector128.Widen(cb);
            var (crLow, crHigh) = Vector128.Widen(cr);
            var (redLow, greenLow, blueLow) = Convert8(yLow.AsInt16(), cbLow.AsInt16() - center, crLow.AsInt16() - center);
            var (redHigh, greenHigh, blueHigh) = Convert8(yHigh.AsInt16(), cbHigh.AsInt16() - center, crHigh.AsInt16() - center);
            JpegRowWriter.Interleave16(Narrow(redLow, redHigh), Narrow(greenLow, greenHigh), Narrow(blueLow, blueHigh), ref unsafe(Unsafe.Add(ref output, 3 * x)));
        }

        return x;
    }

    /// <summary>Gets the number of bytes of the data units of 16 pixels of a row.</summary>
    private static int GetGroupLength(int horizontal, int unitLength) => 16 / horizontal * unitLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<short> Red, Vector128<short> Green, Vector128<short> Blue) Convert8(Vector128<short> luma, Vector128<short> cb, Vector128<short> cr)
    {
        var (cbLow, cbHigh) = Vector128.Widen(cb);
        var (crLow, crHigh) = Vector128.Widen(cr);
        var rounding = Vector128.Create(Rounding);
        var red = Vector128.Narrow(((crLow * CrToRed) + rounding) >> FractionBits, ((crHigh * CrToRed) + rounding) >> FractionBits);
        var blueRounding = Vector128.Create(BlueRounding);
        var blue = Vector128.Narrow(((cbLow * CbToBlue) + blueRounding) >> FractionBits, ((cbHigh * CbToBlue) + blueRounding) >> FractionBits);
        var green = Vector128.Narrow(((cbLow * CbToGreen) + (crLow * CrToGreen) + rounding) >> FractionBits, ((cbHigh * CbToGreen) + (crHigh * CrToGreen) + rounding) >> FractionBits);
        return (luma + red, luma + green, luma + blue);
    }

    /// <summary>Clamps the values of two vectors to 0..255.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Narrow(Vector128<short> low, Vector128<short> high)
    {
        var max = Vector128.Create((short)255);
        return Vector128.Narrow(Vector128.Clamp(low, Vector128<short>.Zero, max).AsUInt16(), Vector128.Clamp(high, Vector128<short>.Zero, max).AsUInt16());
    }
}
