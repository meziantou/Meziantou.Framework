using System.Buffers;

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
    private const int HalfWindow = 12;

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
        var count = Math.Max(0, (int)Math.Ceiling(end - start));

        // The buffers of a line: its samples, their window extremes, the queues that find them and the runs
        var floats = ArrayPool<float>.Shared.Rent(count * 3);
        var ints = ArrayPool<int>.Shared.Rent((count * 3) + 1);
        try
        {
            var samples = floats.AsSpan(0, count);
            var minimums = floats.AsSpan(count, count);
            var maximums = floats.AsSpan(count * 2, count);
            for (var i = 0; i < count; i++)
            {
                var along = start + i + 0.5;
                samples[i] = Sample((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset));
            }

            GetWindowExtremes(samples, HalfWindow, minimums, maximums, ints.AsSpan(0, count), ints.AsSpan(count, count));
            var runs = new RunBuilder(ints.AsSpan(count * 2, count + 1));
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
                var position = (double)i;
                if (i > 0)
                {
                    var previous = samples[i - 1];
                    var difference = previous - samples[i];
                    var fraction = Math.Abs(difference) > 1e-3 ? Math.Clamp((previous - threshold) / difference, 0, 1) : 0.5;
                    position = i - 1 + fraction;
                }

                var edge = Math.Max(lastEdge, (int)Math.Round(position * Units, MidpointRounding.AwayFromZero));
                runs.Extend(edge - lastEdge);
                runs.Toggle();
                lastEdge = edge;
                dark = isDark;
            }

            runs.Extend((count * Units) - lastEdge);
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
        var fx = (float)(x - x0);
        var fy = (float)(y - y0);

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

    // The minimum and the maximum of the samples in a window around each sample (monotonic queues)
    private static void GetWindowExtremes(ReadOnlySpan<float> samples, int halfWindow, Span<float> minimums, Span<float> maximums, Span<int> minQueue, Span<int> maxQueue)
    {
        int minHead = 0, minTail = 0, maxHead = 0, maxTail = 0;
        var next = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            // Add the samples up to i + halfWindow, remove those before i - halfWindow
            for (; next < samples.Length && next <= i + halfWindow; next++)
            {
                while (minTail > minHead && samples[minQueue[minTail - 1]] >= samples[next])
                {
                    minTail--;
                }

                minQueue[minTail++] = next;
                while (maxTail > maxHead && samples[maxQueue[maxTail - 1]] <= samples[next])
                {
                    maxTail--;
                }

                maxQueue[maxTail++] = next;
            }

            while (minQueue[minHead] < i - halfWindow)
            {
                minHead++;
            }

            while (maxQueue[maxHead] < i - halfWindow)
            {
                maxHead++;
            }

            minimums[i] = samples[minQueue[minHead]];
            maximums[i] = samples[maxQueue[maxHead]];
        }
    }
}
