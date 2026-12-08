using System.Buffers;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>The runs of the lines of a binary image, one sample per pixel.</summary>
internal sealed class BinaryScanLineSource(BinaryImage image) : ScanLineSource(image.Width, image.Height, unitsPerPixel: 1)
{
    public override int[] GetRuns(PointD direction, PointD normal, double offset, double start, double end)
    {
        // One sample per pixel: a run per sample at most, and the first light run
        var buffer = ArrayPool<int>.Shared.Rent(Math.Max(0, (int)Math.Ceiling(end - start)) + 2);
        try
        {
            // The samples where the color changes, without a branch per sample: each one is written, and kept when its color
            // differs from the previous one
            var changes = 0;
            var previous = 0;
            var count = 0;
            for (var along = start + 0.5; along < end; along++)
            {
                var value = image.IsDark((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset)) ? 1 : 0;
                buffer[changes] = count;
                changes += value ^ previous;
                previous = value;
                count++;
            }

            return RunBuilder.FromChanges(buffer, changes, count).ToArray();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }
}
