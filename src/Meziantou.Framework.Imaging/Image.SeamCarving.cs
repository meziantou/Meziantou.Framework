using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging;

// Internal entry point of the seam carving of ImageProcessingExtensions, called after argument validation
public abstract partial class Image
{
    /// <summary>
    /// Resizes every displayed frame and the poster by seam carving, transactionally: the features of every frame are read,
    /// the seams planned (<see cref="SeamCarver"/>), then applied to each frame. A size that does not change leaves the image
    /// unchanged.
    /// </summary>
    internal void SeamCarveCore(Size size, SeamCarvingOptions options, CancellationToken cancellationToken)
    {
        const string Operation = "seam carve the image";
        Owner.EnsureCanModify(Operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (size == _size)
            return;

        // The plan holds the largest intermediate canvas: check the limits before reading anything
        _configuration.Limits.EnsureCanvasWithinLimits(size.Width, _size.Height);
        _configuration.Limits.EnsureCanvasWithinLimits(size.Width, size.Height);
        var frames = GetAllFrames();
        using var carver = SeamCarver.Create(Owner.Scope, _size, size, transposed => CreateSeamGrid(frames, transposed, options, cancellationToken), cancellationToken);
        ReplaceGeometry(size, normalizeOrientation: false, Operation, new SeamCarvingFiller(carver, PixelFormat), cancellationToken);
    }

    /// <summary>
    /// Reads the features of the frames, two planes per frame: the Rec. 709 luma premultiplied by alpha, and the alpha. The
    /// lines of the grid are the columns of the image when <paramref name="transposed"/> is <see langword="true"/>.
    /// </summary>
    private SeamGrid CreateSeamGrid(ImageFrame[] frames, bool transposed, SeamCarvingOptions options, CancellationToken cancellationToken)
    {
        var width = _size.Width;
        var format = PixelFormat;
        var max = ToneSamples.GetLevelCount(format) - 1;
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var grid = new SeamGrid(Owner.Scope, _size, max, transposed);
        try
        {
            using var row = ToneSamples.RentRow(Owner.Scope, width);
            var samples = ToneSamples.GetSamples(row, width);
            var luma = ToneSamples.GetLuma(row, width);
            foreach (var frame in frames)
            {
                using var lease = frame.GetStorage().AcquireLease();
                for (var isAlpha = false; ; isAlpha = true)
                {
                    var plane = grid.AddPlane();
                    for (var y = 0; y < _size.Height; y++)
                    {
                        if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        ToneSamples.Read(format, lease.GetRowBytes(y)[..(width * bytesPerPixel)], samples);
                        ToneSamples.ComputeLuma(samples, luma);
                        for (var x = 0; x < width; x++)
                        {
                            var alpha = samples[(4 * x) + 3];
                            var index = transposed ? (x * grid.Capacity) + y : (y * width) + x;
                            plane[index] = isAlpha ? alpha : (ushort)((((long)luma[x] * alpha) + (max / 2)) / max);
                        }
                    }

                    grid.RemoveUniformPlane();
                    if (isAlpha || !PixelFormats.HasAlpha(format))
                        break;
                }
            }

            grid.SetScores(options.ProtectedRegion, options.RemovedRegion);
        }
        catch
        {
            grid.Dispose();
            throw;
        }

        return grid;
    }

    /// <summary>Applies a seam carving plan to each frame.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct SeamCarvingFiller(SeamCarver carver, PixelFormat format) : IGeometryFiller
    {
        public bool TryMapPoint(Point source, out Point destination) => carver.TryMapPoint(source, out destination);

        public void Prepare(AllocationScope scope) => carver.PrepareApply(format);

        public void Fill(ImageFrame frame, scoped in PixelLease source, scoped in PixelLease destination, CancellationToken cancellationToken)
            => carver.Apply(source, destination, format, cancellationToken);
    }
}
