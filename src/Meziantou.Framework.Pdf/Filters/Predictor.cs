using System.Globalization;
using System.Numerics;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Filters;

/// <summary>The predictors of the <c>FlateDecode</c> and <c>LZWDecode</c> filters (ISO 32000-2, 7.4.4.4): TIFF predictor 2 and the PNG filters.</summary>
/// <remarks>
/// A truncated last row keeps the data it has, and nothing else: the PNG predictors decode the bytes after its filter
/// type, the TIFF predictor the complete samples it holds (the bits of an incomplete sample are left as they are). The
/// decoded data is never longer than the encoded data.
/// </remarks>
internal static class Predictor
{
    /// <summary>Decodes the data of a filter with the predictor of its parameters.</summary>
    /// <param name="data">The output of the filter. The decoding may reuse the array: the caller gives it up.</param>
    /// <param name="parameters">The parameters of the filter.</param>
    /// <param name="limit">The maximum length of the decoded data.</param>
    public static byte[] Decode(byte[] data, PdfDictionary? parameters, long limit)
    {
        if (parameters is null)
            return data;

        var predictor = parameters.GetInteger(PdfNames.Predictor, 1);
        if (predictor <= 1)
            return data;

        var colors = (int)Math.Clamp(parameters.GetInteger(PdfNames.Colors, 1), 1, 32);
        var declaredBitsPerComponent = parameters.GetInteger(PdfNames.BitsPerComponent, 8);
        if (declaredBitsPerComponent is not (1 or 2 or 4 or 8 or 16))
            throw new InvalidPdfContentException(string.Create(CultureInfo.InvariantCulture, $"The BitsPerComponent of a predictor must be 1, 2, 4, 8 or 16, not {declaredBitsPerComponent}"));

        var bitsPerComponent = (int)declaredBitsPerComponent;

        // A row (and its PNG filter type) must fit in an array
        var bitsPerPixel = colors * bitsPerComponent;
        var maxColumns = (Array.MaxLength - 1L) * 8 / bitsPerPixel;
        var columns = parameters.GetInteger(PdfNames.Columns, 1);
        if (columns < 1 || columns > maxColumns)
            throw new InvalidPdfContentException(string.Create(CultureInfo.InvariantCulture, $"The Columns of a predictor must be from 1 to {maxColumns} for {colors} colors of {bitsPerComponent} bits, not {columns}"));

        var rowLength = (int)(((columns * bitsPerPixel) + 7) / 8);
        var bytesPerPixel = Math.Max(1, (bitsPerPixel + 7) / 8);
        if (predictor == 2)
            return DecodeTiff(data, rowLength, colors, bitsPerComponent, columns);

        if (predictor is >= 10 and <= 15)
            return DecodePng(data, rowLength, bytesPerPixel, limit);

        throw new InvalidPdfContentException($"Unknown predictor {predictor}");
    }

    /// <summary>Applies the PNG Up filter to every row (predictor 12), for the cross-reference streams the writer compresses.</summary>
    public static byte[] EncodePngUp(ReadOnlySpan<byte> data, int rowLength)
    {
        var rows = (data.Length + rowLength - 1) / rowLength;
        var output = new byte[rows * (rowLength + 1)];
        for (var row = 0; row < rows; row++)
        {
            var target = output.AsSpan(row * (rowLength + 1), rowLength + 1);
            target[0] = 2;
            for (var i = 0; i < rowLength; i++)
            {
                var index = (row * rowLength) + i;
                var value = index < data.Length ? data[index] : (byte)0;
                var above = row > 0 ? data[index - rowLength] : (byte)0;
                target[i + 1] = (byte)(value - above);
            }
        }

        return output;
    }

    /// <summary>
    /// Applies a PNG filter to each row (predictor 15): the filter whose bytes, as signed values, have the smallest sum of
    /// absolute values, the heuristic of the PNG specification (12.8).
    /// </summary>
    public static byte[] EncodePng(ReadOnlySpan<byte> data, int rowLength, int bytesPerPixel)
    {
        var rows = (int)((data.Length + (long)rowLength - 1) / rowLength);
        var output = new byte[data.Length + rows];
        var candidate = new byte[rowLength];
        for (var row = 0; row < rows; row++)
        {
            var start = row * rowLength;
            EncodePngRow(data, row, rowLength, bytesPerPixel, output.AsSpan(start + row, Math.Min(rowLength, data.Length - start) + 1), candidate);
        }

        return output;
    }

    /// <summary>
    /// Applies a PNG filter to each row (predictor 15), as <see cref="EncodePng(ReadOnlySpan{byte}, int, int)"/>, and
    /// writes the rows to a stream: the filtered data is never held as a whole, which a large image would double.
    /// </summary>
    public static void EncodePng(ReadOnlySpan<byte> data, int rowLength, int bytesPerPixel, Stream output)
        => EncodePng(data, 0, (int)((data.Length + (long)rowLength - 1) / rowLength), rowLength, bytesPerPixel, output);

    /// <summary>Applies a PNG filter to some rows of the data, and writes them to a stream.</summary>
    public static void EncodePng(ReadOnlySpan<byte> data, int firstRow, int rowCount, int rowLength, int bytesPerPixel, Stream output)
    {
        var target = new byte[rowLength + 1];
        var candidate = new byte[rowLength];
        for (var row = firstRow; row < firstRow + rowCount; row++)
        {
            var length = Math.Min(rowLength, data.Length - (row * rowLength)) + 1;
            EncodePngRow(data, row, rowLength, bytesPerPixel, target.AsSpan(0, length), candidate);
            output.Write(target, 0, length);
        }
    }

    /// <summary>Applies a PNG filter (0 to 4) to a row of the data: the bytes that follow the type of the filter in the encoded row.</summary>
    public static void FilterPngRow(byte filter, ReadOnlySpan<byte> data, int row, int rowLength, int bytesPerPixel, Span<byte> target)
    {
        var start = row * rowLength;
        var current = data.Slice(start, rowLength);
        if (filter == 0)
        {
            current.CopyTo(target);
            return;
        }

        Filter(filter, current, row > 0 ? data.Slice(start - rowLength, rowLength) : [], target, bytesPerPixel);
    }

    /// <summary>Writes a row with its PNG filter, the one of the smallest cost, to the target: the filter type, then the filtered bytes.</summary>
    private static void EncodePngRow(ReadOnlySpan<byte> data, int row, int rowLength, int bytesPerPixel, Span<byte> target, byte[] candidate)
    {
        var start = row * rowLength;
        var current = data.Slice(start, target.Length - 1);
        var previous = row > 0 ? data.Slice(start - rowLength, current.Length) : [];
        var best = target[1..];

        // A row like the one above is common in a flat image and in a shadow: the difference is 0 (the filter Up, the first
        // one whose cost is 0 unless the row is 0 itself)
        if (!previous.IsEmpty && current.SequenceEqual(previous))
        {
            target[0] = current.ContainsAnyExcept((byte)0) ? (byte)2 : (byte)0;
            best.Clear();
            return;
        }

        current.CopyTo(best);
        target[0] = 0;
        var bestCost = Cost(best);

        // No filter has a cost lower than 0
        for (var filter = (byte)1; filter <= 4 && bestCost > 0; filter++)
        {
            var filtered = candidate.AsSpan(0, current.Length);
            Filter(filter, current, previous, filtered, bytesPerPixel);
            var cost = Cost(filtered);
            if (cost < bestCost)
            {
                filtered.CopyTo(best);
                target[0] = filter;
                bestCost = cost;
            }
        }
    }

    /// <summary>Gets the sum of the absolute values of the bytes, as signed values.</summary>
    private static long Cost(ReadOnlySpan<byte> filtered)
    {
        var cost = 0L;
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            // The absolute value of a signed byte is at most 128 (-128 stays -128, which is 128 as an unsigned byte): the
            // sums of the 16-bit lanes are added to the total before they can exceed 65535
            const int MaxIterations = 65535 / (2 * 255);
            while (i + Vector<byte>.Count <= filtered.Length)
            {
                var sums = Vector<ushort>.Zero;
                for (var iteration = 0; iteration < MaxIterations && i + Vector<byte>.Count <= filtered.Length; iteration++, i += Vector<byte>.Count)
                {
                    var absolute = Vector.AsVectorByte(Vector.Abs(Vector.AsVectorSByte(new Vector<byte>(filtered[i..]))));
                    Vector.Widen(absolute, out var low, out var high);
                    sums += low + high;
                }

                Vector.Widen(sums, out var lowSums, out var highSums);
                cost += Vector.Sum(lowSums + highSums);
            }
        }

        for (; i < filtered.Length; i++)
        {
            var value = filtered[i];
            cost += value < 128 ? value : 256 - value;
        }

        return cost;
    }

    /// <summary>Applies a PNG filter to a row (PNG, 9.2): the previous row is empty for the first row, whose bytes above are 0.</summary>
    private static void Filter(byte filter, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> target, int bytesPerPixel)
    {
        // The bytes of the first pixel have no byte on their left (0), and the bytes of the first row no byte above (0). The
        // other bytes are filtered by vectors when the hardware accelerates them: an image can have hundreds of megabytes
        var first = Math.Min(bytesPerPixel, current.Length);
        switch (filter)
        {
            case 1:
            // Without the row above, the Paeth predictor is the byte on the left (PNG, 9.4)
            case 4 when previous.IsEmpty:
                current[..first].CopyTo(target);
                Subtract(current[first..], current[..^first], target[first..]);
                break;

            case 2 when previous.IsEmpty:
                current.CopyTo(target);
                break;

            case 2:
                Subtract(current, previous, target);
                break;

            case 3 when previous.IsEmpty:
                current[..first].CopyTo(target);
                SubtractAverage(current[first..], current[..^first], up: [], target[first..]);
                break;

            case 3:
                SubtractAverage(current[..first], left: [], previous[..first], target);
                SubtractAverage(current[first..], current[..^first], previous[first..], target[first..]);
                break;

            default:
                // The Paeth predictor of the bytes of the first pixel is the byte above: the bytes on their left are 0
                Subtract(current[..first], previous[..first], target);
                SubtractPaeth(current[first..], current[..^first], previous[first..], previous[..^first], target[first..]);
                break;
        }
    }

    /// <summary>Writes <c>value - predicted</c> for each byte.</summary>
    private static void Subtract(ReadOnlySpan<byte> values, ReadOnlySpan<byte> predicted, Span<byte> target)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i + Vector<byte>.Count <= values.Length; i += Vector<byte>.Count)
            {
                (new Vector<byte>(values[i..]) - new Vector<byte>(predicted[i..])).CopyTo(target[i..]);
            }
        }

        for (; i < values.Length; i++)
        {
            target[i] = (byte)(values[i] - predicted[i]);
        }
    }

    /// <summary>Writes <c>value - floor((left + up) / 2)</c> for each byte: an empty <paramref name="left"/> or <paramref name="up"/> is bytes of 0.</summary>
    private static void SubtractAverage(ReadOnlySpan<byte> values, ReadOnlySpan<byte> left, ReadOnlySpan<byte> up, Span<byte> target)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i + Vector<byte>.Count <= values.Length; i += Vector<byte>.Count)
            {
                var a = left.IsEmpty ? Vector<byte>.Zero : new Vector<byte>(left[i..]);
                var b = up.IsEmpty ? Vector<byte>.Zero : new Vector<byte>(up[i..]);

                // The average of two bytes without overflow: (a + b) / 2 = (a & b) + ((a ^ b) / 2)
                var average = (a & b) + Vector.ShiftRightLogical(a ^ b, 1);
                (new Vector<byte>(values[i..]) - average).CopyTo(target[i..]);
            }
        }

        for (; i < values.Length; i++)
        {
            var a = left.IsEmpty ? 0 : left[i];
            var b = up.IsEmpty ? 0 : up[i];
            target[i] = (byte)(values[i] - ((a + b) >> 1));
        }
    }

    /// <summary>Writes <c>value - Paeth(left, up, upLeft)</c> for each byte.</summary>
    private static void SubtractPaeth(ReadOnlySpan<byte> values, ReadOnlySpan<byte> left, ReadOnlySpan<byte> up, ReadOnlySpan<byte> upLeft, Span<byte> target)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i + Vector<byte>.Count <= values.Length; i += Vector<byte>.Count)
            {
                Vector.Widen(new Vector<byte>(left[i..]), out var leftLow, out var leftHigh);
                Vector.Widen(new Vector<byte>(up[i..]), out var upLow, out var upHigh);
                Vector.Widen(new Vector<byte>(upLeft[i..]), out var upLeftLow, out var upLeftHigh);
                var predicted = Vector.Narrow(PaethVector(leftLow, upLow, upLeftLow), PaethVector(leftHigh, upHigh, upLeftHigh));
                (new Vector<byte>(values[i..]) - predicted).CopyTo(target[i..]);
            }
        }

        for (; i < values.Length; i++)
        {
            target[i] = (byte)(values[i] - Paeth(left[i], up[i], upLeft[i]));
        }

        // The Paeth predictor of 16-bit lanes holding bytes: the differences fit in 16 bits
        static Vector<ushort> PaethVector(Vector<ushort> left, Vector<ushort> up, Vector<ushort> upLeft)
        {
            var a = Vector.AsVectorInt16(left);
            var b = Vector.AsVectorInt16(up);
            var c = Vector.AsVectorInt16(upLeft);
            var distanceLeft = Vector.Abs(b - c);
            var distanceUp = Vector.Abs(a - c);
            var distanceUpLeft = Vector.Abs(a + b - c - c);
            var useLeft = Vector.LessThanOrEqual(distanceLeft, distanceUp) & Vector.LessThanOrEqual(distanceLeft, distanceUpLeft);
            var useUp = Vector.LessThanOrEqual(distanceUp, distanceUpLeft);
            return Vector.AsVectorUInt16(Vector.ConditionalSelect(useLeft, a, Vector.ConditionalSelect(useUp, b, c)));
        }
    }

    private static byte[] DecodePng(byte[] data, int rowLength, int bytesPerPixel, long limit)
    {
        // Each row is its filter type and its bytes; a last row with its type alone has no data
        var stride = rowLength + 1L;
        var fullRows = data.Length / stride;
        var lastRow = (int)(data.Length % stride);
        var length = (fullRows * rowLength) + Math.Max(0, lastRow - 1);
        if (length > limit)
            throw new PdfResourceLimitException(string.Create(CultureInfo.InvariantCulture, $"The decoded data of a stream exceeds {limit} bytes ({nameof(PdfReadOptions)}.{nameof(PdfReadOptions.MaxDecodedStreamLength)})"));

        var output = new byte[length];
        var rows = fullRows + (lastRow > 1 ? 1 : 0);
        for (var row = 0L; row < rows; row++)
        {
            var offset = (int)(row * stride);
            var available = (int)Math.Min(rowLength, data.Length - offset - 1);
            var current = output.AsSpan((int)(row * rowLength), available);
            var previous = row > 0 ? output.AsSpan((int)((row - 1) * rowLength), available) : [];
            Unfilter(data[offset], data.AsSpan(offset + 1, available), current, previous, bytesPerPixel);
        }

        return output;
    }

    /// <summary>Reverses the PNG filter of a row (PNG, 9.2): the previous row is empty for the first row, whose bytes above are 0.</summary>
    /// <remarks>
    /// After the first row, Sub, Average and Paeth are reversed in place by the vectorized filters of the PNG codec
    /// (<see cref="PngFilters.Unfilter"/>), whose results are those of <see cref="UnfilterScalar"/>.
    /// </remarks>
    internal static void Unfilter(byte filter, ReadOnlySpan<byte> source, Span<byte> current, ReadOnlySpan<byte> previous, int bytesPerPixel)
    {
        if (!previous.IsEmpty && filter is PngFilters.Sub or PngFilters.Average or PngFilters.Paeth)
        {
            source.CopyTo(current);
            PngFilters.Unfilter(filter, current, previous, bytesPerPixel);
            return;
        }

        UnfilterScalar(filter, source, current, previous, bytesPerPixel);
    }

    /// <summary>The scalar reference of <see cref="Unfilter"/>.</summary>
    internal static void UnfilterScalar(byte filter, ReadOnlySpan<byte> source, Span<byte> current, ReadOnlySpan<byte> previous, int bytesPerPixel)
    {
        var first = Math.Min(bytesPerPixel, source.Length);
        switch (filter)
        {
            case 1:
                Sub(source, current, first, bytesPerPixel);
                break;

            case 2 when !previous.IsEmpty:
                var i = 0;
                if (Vector.IsHardwareAccelerated)
                {
                    for (; i + Vector<byte>.Count <= source.Length; i += Vector<byte>.Count)
                    {
                        (new Vector<byte>(source[i..]) + new Vector<byte>(previous[i..])).CopyTo(current[i..]);
                    }
                }

                for (; i < source.Length; i++)
                {
                    current[i] = (byte)(source[i] + previous[i]);
                }

                break;

            case 3 when previous.IsEmpty:
                source[..first].CopyTo(current);
                for (var j = first; j < source.Length; j++)
                {
                    current[j] = (byte)(source[j] + (current[j - bytesPerPixel] >> 1));
                }

                break;

            case 3:
                for (var j = 0; j < first; j++)
                {
                    current[j] = (byte)(source[j] + (previous[j] >> 1));
                }

                for (var j = first; j < source.Length; j++)
                {
                    current[j] = (byte)(source[j] + ((current[j - bytesPerPixel] + previous[j]) >> 1));
                }

                break;

            case 4 when previous.IsEmpty:
                // The bytes above are 0: the Paeth predictor is the byte on the left
                Sub(source, current, first, bytesPerPixel);
                break;

            case 4:
                for (var j = 0; j < first; j++)
                {
                    current[j] = (byte)(source[j] + previous[j]);
                }

                for (var j = first; j < source.Length; j++)
                {
                    current[j] = (byte)(source[j] + Paeth(current[j - bytesPerPixel], previous[j], previous[j - bytesPerPixel]));
                }

                break;

            default:
                // None, Up on the first row, and the unknown types
                source.CopyTo(current);
                break;
        }
    }

    private static void Sub(ReadOnlySpan<byte> source, Span<byte> current, int first, int bytesPerPixel)
    {
        source[..first].CopyTo(current);
        for (var i = first; i < source.Length; i++)
        {
            current[i] = (byte)(source[i] + current[i - bytesPerPixel]);
        }
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var distanceLeft = Math.Abs(estimate - left);
        var distanceUp = Math.Abs(estimate - up);
        var distanceUpLeft = Math.Abs(estimate - upLeft);
        if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
            return left;

        return distanceUp <= distanceUpLeft ? up : upLeft;
    }

    /// <summary>Reverses the TIFF predictor 2 (TIFF 6.0, section 14) in place: each sample is the difference with the sample of the same component on its left.</summary>
    private static byte[] DecodeTiff(byte[] data, int rowLength, int colors, int bitsPerComponent, long columns)
    {
        for (var offset = 0L; offset < data.Length; offset += rowLength)
        {
            var current = data.AsSpan((int)offset, (int)Math.Min(rowLength, data.Length - offset));
            switch (bitsPerComponent)
            {
                case 8:
                    for (var i = colors; i < current.Length; i++)
                    {
                        current[i] = (byte)(current[i] + current[i - colors]);
                    }

                    break;

                case 16:
                    for (var i = colors * 2; i + 1 < current.Length; i += 2)
                    {
                        var value = (current[i] << 8) | current[i + 1];
                        var left = (current[i - (colors * 2)] << 8) | current[i - (colors * 2) + 1];
                        var sum = (value + left) & 0xFFFF;
                        current[i] = (byte)(sum >> 8);
                        current[i + 1] = (byte)sum;
                    }

                    break;

                default:
                    // The complete samples of the row: the last bits of a row are padding
                    var samples = Math.Min(columns * colors, (long)current.Length * 8 / bitsPerComponent);
                    var mask = (1 << bitsPerComponent) - 1;
                    for (var sample = (long)colors; sample < samples; sample++)
                    {
                        var value = ReadBits(current, sample * bitsPerComponent, bitsPerComponent);
                        var left = ReadBits(current, (sample - colors) * bitsPerComponent, bitsPerComponent);
                        WriteBits(current, sample * bitsPerComponent, bitsPerComponent, (value + left) & mask);
                    }

                    break;
            }
        }

        return data;
    }

    private static int ReadBits(ReadOnlySpan<byte> data, long bitOffset, int bitCount)
    {
        var shift = 8 - bitCount - (int)(bitOffset & 7);
        return (data[(int)(bitOffset >> 3)] >> shift) & ((1 << bitCount) - 1);
    }

    private static void WriteBits(Span<byte> data, long bitOffset, int bitCount, int value)
    {
        var shift = 8 - bitCount - (int)(bitOffset & 7);
        var mask = ((1 << bitCount) - 1) << shift;
        var index = (int)(bitOffset >> 3);
        data[index] = (byte)((data[index] & ~mask) | (value << shift));
    }
}
