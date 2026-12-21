namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>The runs of the scan lines of an image that cross its linear barcodes.</summary>
internal abstract class ScanLineSource
{
    protected ScanLineSource(int width, int height, int unitsPerPixel)
    {
        Width = width;
        Height = height;
        UnitsPerPixel = unitsPerPixel;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets the number of units of the widths of the runs in a pixel.</summary>
    public int UnitsPerPixel { get; }

    /// <summary>Gets the number of samples of the lines read so far.</summary>
    public long SampleCount { get; private set; }

    /// <summary>
    /// Gets the runs of a line, alternately light and dark, starting with a light run: the points
    /// <c>direction * along + normal * offset</c> for <c>along</c> from <paramref name="start"/> to <paramref name="end"/>.
    /// The pixels outside the image are light.
    /// </summary>
    public abstract int[] GetRuns(PointD direction, PointD normal, double offset, double start, double end);

    // A line that crosses fewer pixels, with the one around the image, has not enough bars for a barcode, nor to be in one
    private const double MinimumCrossing = 8;

    /// <summary>
    /// Gets the samples of a line that can be in the image: the sample <c>i</c> is at <c>start + i + 0.5</c> along the line.
    /// The lines of an angle have the length of the image along it, but a line near a corner, or any line of an image that is
    /// much longer than wide, only crosses a few pixels.
    /// </summary>
    /// <param name="direction">The direction of the line.</param>
    /// <param name="normal">The normal of the line.</param>
    /// <param name="offset">The distance of the line from the origin, along the normal.</param>
    /// <param name="start">The start of the line.</param>
    /// <param name="count">The number of samples of the line.</param>
    /// <param name="margin">The number of samples to add on each side: they are outside the image, and light.</param>
    /// <returns>The first sample, and the one after the last. The others are light. Empty when the line crosses too few pixels.</returns>
    protected (int First, int End) GetSampleRange(PointD direction, PointD normal, double offset, double start, int count, int margin)
    {
        var (from, to) = (double.NegativeInfinity, double.PositiveInfinity);
        Clip(direction.X, normal.X * offset, Width, ref from, ref to);
        Clip(direction.Y, normal.Y * offset, Height, ref from, ref to);
        if (!(to - from >= MinimumCrossing))
            return (0, 0);

        var first = (int)Math.Clamp(Math.Floor(from - start) - margin, 0, count);
        var end = (int)Math.Clamp(Math.Ceiling(to - start) + margin, first, count);
        SampleCount += end - first;
        return (first, end);

        // The part of the line where a coordinate is in the image, with a pixel around it for the samples between two pixels
        static void Clip(double slope, double origin, double size, ref double from, ref double to)
        {
            if (Math.Abs(slope) < 1e-9)
            {
                if (origin < -1 || origin > size + 1)
                {
                    to = double.NegativeInfinity;
                }

                return;
            }

            var a = (-1 - origin) / slope;
            var b = (size + 1 - origin) / slope;
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
        }
    }
}
