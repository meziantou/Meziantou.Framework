using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The PNG filter types (the unknown ones are copied), and runs of the bytes that make the Paeth predictor tie
    private static byte[][] PngPredictorTokens => FuzzDictionary.Binary("\u0000", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "ÿ", "\u0080", "\u0000\u0000\u0000\u0000", "ÿÿÿÿ");

    /// <summary>
    /// The PNG predictors (<c>/Predictor 15</c>): the rows the vectorized filters reverse are those of the scalar reference,
    /// and the data the encoder filters is decoded back. The input is a byte of bytes per pixel (1 to 16), a byte of columns
    /// (1 to 256), then the filtered rows, each after its filter type (any byte), the last one possibly truncated; the same
    /// bytes are then the samples the encoder filters.
    /// </summary>
    [FuzzTarget("pdf-png-predictor", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetPngPredictorSeeds))]
    [FuzzDictionary(nameof(PngPredictorTokens))]
    internal static void PngPredictor(byte bytesPerPixelByte, byte columnsByte, ReadOnlySpan<byte> data)
    {
        var bytesPerPixel = 1 + (bytesPerPixelByte % 16);
        var columns = 1 + columnsByte;
        var rowLength = columns * bytesPerPixel;
        var parameters = new PdfDictionary
        {
            [PdfNames.Predictor] = PdfInteger.Get(15),
            [PdfNames.Colors] = PdfInteger.Get(bytesPerPixel),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
            [PdfNames.Columns] = PdfInteger.Get(columns),
        };

        var decoded = Predictor.Decode(data.ToArray(), parameters, data.Length);

        // The rows of the scalar reference, as the decoder cuts them: each row after its filter type, a last row with its
        // type alone has no data
        var stride = rowLength + 1;
        var expected = new byte[((data.Length / stride) * rowLength) + Math.Max(0, (data.Length % stride) - 1)];
        FuzzAssert.Equal(expected.Length, decoded.Length, "The decoded data has another length");
        for (var row = 0; (row * stride) + 1 < data.Length; row++)
        {
            var offset = row * stride;
            var available = Math.Min(rowLength, data.Length - offset - 1);
            var current = expected.AsSpan(row * rowLength, available);
            var previous = row > 0 ? expected.AsSpan((row - 1) * rowLength, available) : [];
            Predictor.UnfilterScalar(data[offset], data.Slice(offset + 1, available), current, previous, bytesPerPixel);
        }

        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.True(expected[i] == decoded[i], $"The byte {i} of the decoded data is {decoded[i]}, not {expected[i]} as the scalar reference ({bytesPerPixel} bytes per pixel, {columns} columns, filter type {data[i / rowLength * stride]})");
        }

        var encoded = Predictor.EncodePng(data, rowLength, bytesPerPixel);
        var roundTrip = Predictor.Decode(encoded, parameters, data.Length);
        FuzzAssert.Equal(data.Length, roundTrip.Length, "The encoded data decodes to another length");
        for (var i = 0; i < data.Length; i++)
        {
            FuzzAssert.True(data[i] == roundTrip[i], $"The byte {i} of the encoded data decodes to {roundTrip[i]}, not {data[i]} ({bytesPerPixel} bytes per pixel, {columns} columns)");
        }

        // Some of the rows are encoded as they are with the others
        var rows = (data.Length + rowLength - 1) / rowLength;
        using var parts = new MemoryStream();
        Predictor.EncodePng(data, 0, rows / 3, rowLength, bytesPerPixel, parts);
        Predictor.EncodePng(data, rows / 3, rows - (rows / 3), rowLength, bytesPerPixel, parts);
        FuzzAssert.True(parts.ToArray().AsSpan().SequenceEqual(encoded), "The rows encoded in two parts are not those encoded together");
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating seeds, and the fixed seed keeps them reproducible.")]
    private static IEnumerable<(string Name, byte[] Data)> GetPngPredictorSeeds()
    {
        // The rows of the unit tests: one byte per pixel, three columns; then three bytes per pixel, two columns
        yield return ("unit-one-byte", [1, 2, 1, 10, 5, 5, 2, 1, 1, 1, 3, 2, 2, 2, 4, 1, 1, 1]);
        yield return ("unit-three-bytes", [3, 1, 1, 10, 20, 30, 1, 1, 1, 4, 1, 1, 1, 1, 1, 1, 3, 4, 4, 4, 10, 10, 10]);

        // Rows longer than several vectors for each pixel size, every filter type in turn, the last row truncated: random
        // bytes, then a smooth gradient (small differences, many ties of the Paeth predictor)
        var random = new Random(15);
        foreach (var bytesPerPixel in (int[])[1, 2, 3, 4, 5, 6, 7, 8, 9, 16])
        {
            var columns = 37 + bytesPerPixel;
            var rowLength = columns * bytesPerPixel;
            var noise = new byte[(rowLength + 1) * 6];
            random.NextBytes(noise);
            var gradient = new byte[noise.Length];
            for (var row = 0; row < 6; row++)
            {
                noise[row * (rowLength + 1)] = (byte)(row % 5);
                gradient[row * (rowLength + 1)] = (byte)((row + 1) % 5);
                for (var i = 1; i <= rowLength; i++)
                {
                    gradient[(row * (rowLength + 1)) + i] = (byte)((i / 7) + (row % 3));
                }
            }

            yield return ($"noise-{bytesPerPixel}", [(byte)(bytesPerPixel - 1), (byte)(columns - 1), .. noise.AsSpan(0, noise.Length - (rowLength / 3))]);
            yield return ($"gradient-{bytesPerPixel}", [(byte)(bytesPerPixel - 1), (byte)(columns - 1), .. gradient.AsSpan(0, gradient.Length - 1)]);
        }
    }
}
