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
            var runs = new RunBuilder(buffer);
            for (var along = start + 0.5; along < end; along++)
            {
                runs.Add(image.IsDark((direction.X * along) + (normal.X * offset), (direction.Y * along) + (normal.Y * offset)), 1);
            }

            return runs.ToArray();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }
}
