namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The quantization parameters of the qualities of a lossy JPEG XR image.</summary>
/// <remarks>
/// The tables are the ones that <c>jxrencoderdecoder/JxrEncApp.c</c> of jxrlib (BSD 2-Clause, see THIRD-PARTY-NOTICES.md)
/// uses for 8-bit samples: each row has the parameters of the DC and low-pass coefficients of the three components, then
/// the ones of their high-pass coefficients. The values between two rows are interpolated. The scale of jxrlib is not the
/// one of other encoders (its 30 looks like a JPEG image of quality 50), and its tables for the other types of samples are
/// almost lossless from 80, so the scale and the other types are calibrated here.
/// </remarks>
internal static class JpegXrQualityTable
{
    private const int Columns = 6;

    private static ReadOnlySpan<byte> Subsampled =>
    [
        66, 65, 70, 72, 72, 77,
        59, 58, 63, 64, 63, 68,
        52, 51, 57, 56, 56, 61,
        48, 48, 54, 51, 50, 55,
        43, 44, 48, 46, 46, 49,
        37, 37, 42, 38, 38, 43,
        26, 28, 31, 27, 28, 31,
        16, 17, 22, 16, 17, 21,
        10, 11, 13, 10, 10, 13,
        5, 5, 6, 5, 5, 6,
        2, 2, 3, 2, 2, 2,
    ];

    private static ReadOnlySpan<byte> UInt8 =>
    [
        67, 79, 86, 72, 90, 98,
        59, 74, 80, 64, 83, 89,
        53, 68, 75, 57, 76, 83,
        49, 64, 71, 53, 70, 77,
        45, 60, 67, 48, 67, 74,
        40, 56, 62, 42, 59, 66,
        33, 49, 55, 35, 51, 58,
        27, 44, 49, 28, 45, 50,
        20, 36, 42, 20, 38, 44,
        13, 27, 34, 13, 28, 34,
        7, 17, 21, 8, 17, 21,
        2, 5, 6, 2, 5, 6,
    ];

    // Measured on photographs with SSIMULACRA 2, so that an image looks like the output of JpegEncoder at the same quality; the
    // positions are hundredths of a row, and the negative ones extend the first two rows
    private static ReadOnlySpan<byte> Qualities => [1, 10, 20, 30, 50, 70, 80, 90, 95, 100];

    private static ReadOnlySpan<short> Positions => [-500, -200, 0, 100, 290, 490, 600, 750, 850, 1100];

    /// <summary>Gets the parameters of each component.</summary>
    /// <param name="quality">The quality, from 1 to 100.</param>
    /// <param name="bitDepth">The type of the samples.</param>
    /// <param name="colorFormat">The color format of the components.</param>
    /// <param name="componentCount">The number of components; the fourth one, the black of CMYK, has the parameters of the first one.</param>
    public static (byte[] LowFrequency, byte[] HighPass) Get(int quality, JpegXrBitDepth bitDepth, JpegXrInternalColorFormat colorFormat, int componentCount)
    {
        var table = colorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 ? Subsampled : UInt8;

        // 16 more make a quantizer twice as large: 128 for the 8 more bits of a 16-bit integer. The steps of a floating-point
        // number have no such relation with the ones of a display: these values are measured too
        var offset = bitDepth switch
        {
            JpegXrBitDepth.UInt8 => 0,
            JpegXrBitDepth.UInt16 => 128,
            JpegXrBitDepth.Half => 75,
            _ => 96,
        };
        var index = 1;
        while (quality > Qualities[index])
        {
            index++;
        }

        var (start, end) = (Positions[index - 1], Positions[index]);
        var position = start + ((end - start) * (quality - Qualities[index - 1]) / (Qualities[index] - Qualities[index - 1]));
        var row = Math.Clamp(position / 100, 0, (table.Length / Columns) - 2);
        var fraction = position - (row * 100);
        var lowFrequency = new byte[componentCount];
        var highPass = new byte[componentCount];
        for (var i = 0; i < componentCount; i++)
        {
            lowFrequency[i] = Interpolate(table, i % 3);
            highPass[i] = Interpolate(table, (i % 3) + 3);
        }

        return (lowFrequency, highPass);

        byte Interpolate(ReadOnlySpan<byte> table, int column)
            => (byte)Math.Clamp(offset + (((table[(row * Columns) + column] * (100 - fraction)) + (table[((row + 1) * Columns) + column] * fraction) + 50) / 100), 1, 255);
    }
}
