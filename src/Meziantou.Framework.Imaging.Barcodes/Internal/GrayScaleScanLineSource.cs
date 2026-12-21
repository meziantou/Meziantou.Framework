using System.Buffers;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The runs of the lines of a grayscale image, with the edges between the bars and the spaces placed between the pixels:
/// the luminance is sampled along the line, each sample is compared with the middle of the darkest and lightest samples
/// around it, and an edge is where the luminance crosses that threshold. The widths are in eighths of a pixel, so that the
/// narrow bars of a small or blurred barcode, 2 or 3 pixels wide, keep their proportions.
/// </summary>
internal sealed class GrayScaleScanLineSource : ScanLineSource
{
    private const int Units = 8;

    // The window of the threshold spans a few modules of a small barcode, wide bars and spaces included
    internal const int HalfWindow = 12;
    private const int Window = (2 * HalfWindow) + 1;

    // Less contrast than that is noise, not bars
    private const int MinimumContrast = 24;

    private readonly byte[] _luminance;

    private GrayScaleScanLineSource(int width, int height, byte[] luminance)
        : base(width, height, Units)
    {
        _luminance = luminance;
    }

    public static GrayScaleScanLineSource Create(Luminance luminance) => new(luminance.Width, luminance.Height, luminance.Pixels);

    public override int[] GetRuns(PointD direction, PointD normal, double offset, double start, double end)
    {
        var length = Math.Max(0, (int)Math.Ceiling(end - start));

        // The samples outside the image are white, and the edges are found from the samples of a window: beyond a window of white
        // samples, the line is light
        var (first, last) = GetSampleRange(direction, normal, offset, start, length, margin: Window + 1);
        var count = last - first;

        // The buffers of a line: its samples, their window extremes, the queues that find them and the runs
        var floats = ArrayPool<float>.Shared.Rent(count * 7);
        var ints = ArrayPool<int>.Shared.Rent(count + 1);
        try
        {
            var samples = floats.AsSpan(0, count);
            var minimums = floats.AsSpan(count, count);
            var maximums = floats.AsSpan(count * 2, count);
            // The coordinates of a sample in one vector, with the operations of the scalar code on each: the same values. Its
            // pixel is the floor of the coordinates, in the range of an int for the lines of an image.
            var bound = Math.Abs(start) + length + Math.Abs(offset) + 2;
            if (bound < 1 << 30)
            {
                var directionVector = Vector128.Create(direction.X, direction.Y);
                var offsetVector = Vector128.Create(normal.X * offset, normal.Y * offset);
                var half = Vector128.Create(0.5);
                for (var i = 0; i < count; i++)
                {
                    var along = start + (first + i) + 0.5;
                    var point = ((directionVector * Vector128.Create(along)) + offsetVector) - half;
                    var floor = Vector128.Floor(point);
                    var fraction = point - floor;
                    samples[i] = Sample((int)floor.GetElement(0), (int)floor.GetElement(1), (float)fraction.GetElement(0), (float)fraction.GetElement(1));
                }
            }
            else
            {
                for (var i = 0; i < count; i++)
                {
                    var along = start + (first + i) + 0.5;
                    samples[i] = Sample((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset));
                }
            }

            GetWindowExtremes(samples, minimums, maximums, floats.AsSpan(count * 3, count * 4));
            var runs = new RunBuilder(ints.AsSpan(0, count + 1));
            var dark = false;
            var lastEdge = 0;
            for (var i = 0; i < count; i++)
            {
                var contrast = maximums[i] - minimums[i];
                var threshold = (maximums[i] + minimums[i]) / 2;
                var isDark = contrast >= MinimumContrast && samples[i] < threshold;
                if (isDark == dark)
                    continue;

                // The edge between the previous sample and this one, where the luminance crosses the threshold
                var position = (double)(first + i);
                if (i > 0)
                {
                    var previous = samples[i - 1];
                    var difference = previous - samples[i];
                    var fraction = Math.Abs(difference) > 1e-3 ? Math.Clamp((previous - threshold) / difference, 0, 1) : 0.5;
                    position = first + i - 1 + fraction;
                }

                var edge = Math.Max(lastEdge, (int)Math.Round(position * Units, MidpointRounding.AwayFromZero));
                runs.Extend(edge - lastEdge);
                runs.Toggle();
                lastEdge = edge;
                dark = isDark;
            }

            runs.Extend((length * Units) - lastEdge);
            return runs.ToArray();
        }
        finally
        {
            ArrayPool<float>.Shared.Return(floats);
            ArrayPool<int>.Shared.Return(ints);
        }
    }

    // The bilinear interpolation of the luminance; outside the image, white
    private float Sample(double x, double y)
    {
        x -= 0.5;
        y -= 0.5;
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        return Sample(x0, y0, (float)(x - x0), (float)(y - y0));
    }

    // The bilinear interpolation of the luminance from a pixel and the fractions of the point between it and the next ones
    private float Sample(int x0, int y0, float fx, float fy)
    {
        // The 4 pixels are in the image for most samples: they are read without testing each one
        float topLeft, topRight, bottomLeft, bottomRight;
        if ((uint)x0 < (uint)(Width - 1) && (uint)y0 < (uint)(Height - 1))
        {
            var pixels = _luminance.AsSpan((y0 * Width) + x0);
            topLeft = pixels[0];
            topRight = pixels[1];
            bottomLeft = pixels[Width];
            bottomRight = pixels[Width + 1];
        }
        else
        {
            topLeft = Get(x0, y0);
            topRight = Get(x0 + 1, y0);
            bottomLeft = Get(x0, y0 + 1);
            bottomRight = Get(x0 + 1, y0 + 1);
        }

        var top = (topLeft * (1 - fx)) + (topRight * fx);
        var bottom = (bottomLeft * (1 - fx)) + (bottomRight * fx);
        return (top * (1 - fy)) + (bottom * fy);
    }

    private float Get(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height ? _luminance[(y * Width) + x] : 255;

    // The minimum and the maximum of the samples in a window around each sample, clipped to the line. The line is cut in
    // blocks of a window: a window spans two blocks at most, and its extremes are those of the end of the first block from
    // its start and of the start of the second block to its end (van Herk / Gil-Werman).
    internal static void GetWindowExtremes(ReadOnlySpan<float> samples, Span<float> minimums, Span<float> maximums, Span<float> buffer)
    {
        var count = samples.Length;
        var minimumsFromBlockStart = buffer[..count];
        var maximumsFromBlockStart = buffer.Slice(count, count);
        var minimumsToBlockEnd = buffer.Slice(count * 2, count);
        var maximumsToBlockEnd = buffer.Slice(count * 3, count);
        for (var i = 0; i < count; i++)
        {
            var value = samples[i];
            var isBlockStart = i % Window is 0;
            minimumsFromBlockStart[i] = isBlockStart ? value : Math.Min(minimumsFromBlockStart[i - 1], value);
            maximumsFromBlockStart[i] = isBlockStart ? value : Math.Max(maximumsFromBlockStart[i - 1], value);
        }

        for (var i = count - 1; i >= 0; i--)
        {
            var value = samples[i];
            var isBlockEnd = i % Window == Window - 1 || i == count - 1;
            minimumsToBlockEnd[i] = isBlockEnd ? value : Math.Min(minimumsToBlockEnd[i + 1], value);
            maximumsToBlockEnd[i] = isBlockEnd ? value : Math.Max(maximumsToBlockEnd[i + 1], value);
        }

        // The windows clipped by the start of the line are in the first block, from its start
        var head = Math.Min(HalfWindow, count);
        for (var i = 0; i < head; i++)
        {
            var last = Math.Min(count - 1, i + HalfWindow);
            minimums[i] = minimumsFromBlockStart[last];
            maximums[i] = maximumsFromBlockStart[last];
        }

        // A whole window spans two blocks, or is one: the block from its start and to its end are then the same
        var tail = Math.Max(head, count - HalfWindow);
        for (var i = head; i < tail; i++)
        {
            minimums[i] = Math.Min(minimumsToBlockEnd[i - HalfWindow], minimumsFromBlockStart[i + HalfWindow]);
            maximums[i] = Math.Max(maximumsToBlockEnd[i - HalfWindow], maximumsFromBlockStart[i + HalfWindow]);
        }

        // The windows clipped by the end of the line end the last block
        for (var i = tail; i < count; i++)
        {
            var first = i - HalfWindow;
            var isOneBlock = first / Window == (count - 1) / Window;
            minimums[i] = isOneBlock ? minimumsToBlockEnd[first] : Math.Min(minimumsToBlockEnd[first], minimumsFromBlockStart[count - 1]);
            maximums[i] = isOneBlock ? maximumsToBlockEnd[first] : Math.Max(maximumsToBlockEnd[first], maximumsFromBlockStart[count - 1]);
        }
    }
}
