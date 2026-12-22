using System.Buffers;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>The runs of the lines of a binary image, one sample per pixel.</summary>
internal sealed class BinaryScanLineSource(BinaryImage image) : ScanLineSource(image.Width, image.Height, unitsPerPixel: 1)
{
    public override int[] GetRuns(PointD direction, PointD normal, double offset, double start, double end)
    {
        // One sample per pixel, those before the end
        var length = Math.Max(0, (int)Math.Ceiling(end - start - 0.5));
        var (first, last) = GetSampleRange(direction, normal, offset, start, length, margin: 1);

        // A run per sample at most, and the first light run
        var buffer = ArrayPool<int>.Shared.Rent(last - first + 2);
        try
        {
            // The samples where the color changes, without a branch per sample: each one is written, and kept when its color
            // differs from the previous one
            var changes = 0;
            var previous = 0;
            for (var i = first; i < last; i++)
            {
                var along = start + 0.5 + i;
                var value = image.IsDark((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset)) ? 1 : 0;
                buffer[changes] = i;
                changes += value ^ previous;
                previous = value;
            }

            return RunBuilder.FromChanges(buffer, changes, length).ToArray();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }
}
