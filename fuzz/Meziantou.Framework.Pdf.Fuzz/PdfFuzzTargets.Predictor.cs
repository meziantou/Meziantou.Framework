using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Writing;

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

    private static byte[][] PngImageDataTokens => FuzzDictionary.Binary("\u0000", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "IDAT", "IEND", "IHDR", "\u0000\u0000\u0000\u0000", "ÿÿÿÿ", "\u0000\u0000\u0000\u000d", "x\u0001", "xÚ");

    /// <summary>
    /// The image data of a PNG file (<see cref="PngImageData"/>): the data that is accepted decodes to the samples of the image,
    /// whatever the file, and the data of a file that is not damaged is accepted. The input is a byte of options (the color
    /// type, the depth, the level of the compression and the number of chunks), a byte of columns, a byte with the number of
    /// changes of the file, the changes (two bytes of position and a byte to combine), then the rows of the file, each after
    /// its filter type, which are decoded to get the samples.
    /// </summary>
    [FuzzTarget("pdf-png-image-data", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetPngImageDataSeeds))]
    [FuzzDictionary(nameof(PngImageDataTokens))]
    internal static void PngImageDataOfAFile(byte options, byte columnsByte, byte changeCountByte, ReadOnlySpan<byte> data)
    {
        var colors = (options & 1) == 0 ? 1 : 3;
        var bitsPerComponent = (options & 2) == 0 ? 8 : 16;
        var predictor = new PdfPngPredictor(colors, bitsPerComponent, 1 + columnsByte);
        var changeLength = Math.Min(changeCountByte % 8, data.Length / 3) * 3;
        var changes = data[..changeLength];
        data = data[changeLength..];
        var stride = predictor.RowLength + 1;
        var rows = data.Length / stride;
        if (rows < 2)
            return;

        var filtered = data[..(rows * stride)].ToArray();
        for (var row = 0; row < rows; row++)
        {
            filtered[row * stride] %= 5;
        }

        var samples = Predictor.Decode(filtered.ToArray(), predictor.CreateParameters(), filtered.Length);
        using var compressed = new MemoryStream();

        // The faster levels are refused: their data is too large
        using (var zlib = new ZLibStream(compressed, new ZLibCompressionOptions { CompressionLevel = 6 + ((options >> 2) % 4) }, leaveOpen: true))
        {
            zlib.Write(filtered);
        }

        var file = CreatePng(predictor, rows, compressed.ToArray(), chunkCount: 1 + (options >> 6));
        for (var i = 0; i < changes.Length; i += 3)
        {
            file[BinaryPrimitives.ReadUInt16BigEndian(changes[i..]) % file.Length] ^= changes[i + 2];
        }

        // Every size is accepted: the bands of an image and their length only tell which data is small enough
        var choice = new PngPredictorChoice(PngPredictorCandidates.Png, ZLibCompressionStrategy.Default, new PngPredictorBands(rows, Count: 2, RowCount: 1), BandsLength: int.MaxValue);
        ReadOnlyMemory<byte> accepted = default;
        var isAccepted = PngImageData.Find(file, predictor.Columns, rows, colors, bitsPerComponent) is { } source && source.TryGetData(samples, predictor, choice, out accepted);
        if (changes.IsEmpty)
        {
            FuzzAssert.True(isAccepted, "The data of a valid file is refused");
        }

        if (isAccepted)
        {
            var inflated = FlateFilter.Decode(accepted, filtered.Length + 1L, out var isDamaged);
            FuzzAssert.False(isDamaged, "The accepted data is damaged");
            var decoded = Predictor.Decode(inflated, predictor.CreateParameters(), inflated.Length);
            FuzzAssert.True(samples.AsSpan().SequenceEqual(decoded), "The accepted data does not decode to the samples of the image");
        }
    }

    private static byte[] CreatePng(PdfPngPredictor predictor, int rows, ReadOnlySpan<byte> data, int chunkCount)
    {
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, predictor.Columns);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], rows);
        header[8] = (byte)predictor.BitsPerComponent;
        header[9] = predictor.Colors == 1 ? (byte)0 : (byte)2;
        WriteChunk(file, "IHDR"u8, header);
        for (var i = 0; i < chunkCount; i++)
        {
            WriteChunk(file, "IDAT"u8, data[(data.Length * i / chunkCount)..(data.Length * (i + 1) / chunkCount)]);
        }

        WriteChunk(file, "IEND"u8, []);
        return file.ToArray();

        static void WriteChunk(MemoryStream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> content)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, content.Length);
            file.Write(length);
            file.Write(type);
            file.Write(content);
            file.Write([0, 0, 0, 0]);
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating seeds, and the fixed seed keeps them reproducible.")]
    private static IEnumerable<(string Name, byte[] Data)> GetPngImageDataSeeds()
    {
        // Each color type and depth, with other levels and numbers of chunks, without a change, then with a change of the
        // header, of the length of a chunk, and of the compressed data
        var random = new Random(27);
        for (var layout = 0; layout < 4; layout++)
        {
            const int Columns = 21;
            var rowLength = Columns * ((layout & 1) == 0 ? 1 : 3) * ((layout & 2) == 0 ? 1 : 2);
            var rows = new byte[(rowLength + 1) * 8];
            for (var i = 0; i < rows.Length; i++)
            {
                rows[i] = i % (rowLength + 1) == 0 ? (byte)(i / (rowLength + 1)) : (byte)random.Next(6);
            }

            var options = (byte)(layout | ((layout * 3) << 2) | (layout << 6));
            yield return ($"valid-{layout}", [options, Columns - 1, 0, .. rows]);
            yield return ($"header-{layout}", [options, Columns - 1, 1, 0, 28, 1, .. rows]);
            yield return ($"chunk-{layout}", [options, Columns - 1, 1, 0, 36, 1, .. rows]);
            yield return ($"data-{layout}", [options, Columns - 1, 2, 0, 60, 4, 0, 41, 255, .. rows]);
        }
    }
}
