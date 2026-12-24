using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Content-aware resizing by seam carving (Avidan and Shamir, "Seam Carving for Content-Aware Image Resizing", 2007), with
/// the forward energy of Rubinstein, Shamir and Avidan ("Improved Seam Carving for Video Retargeting", 2008).
/// </summary>
/// <remarks>
/// <para>
/// A vertical seam is a path of one pixel per row, each one at most one column away from the one above. Removing the seam
/// of least cost narrows the image by one pixel; the forward energy of a seam is the sum of the absolute differences
/// between the pixels its removal makes neighbors, the pixels beyond the edges being the edge pixels repeated. The pixels
/// are described by integer features: for every frame, its Rec. 709 luma premultiplied by alpha and its alpha, at the
/// storage precision (<see cref="ToneSamples"/>). The differences of all the frames are added, so that one set of seams is
/// removed from every frame and an animation keeps its alignment.
/// </para>
/// <para>
/// The cost of a seam is compared first by the number of protected pixels minus the number of pixels to remove that it
/// crosses (<see cref="SeamCarvingOptions.ProtectedRegion"/>, <see cref="SeamCarvingOptions.RemovedRegion"/>), then by
/// its energy: integers, so the comparisons are exact and the result does not depend on the platform. Among the paths of
/// equal cost, the one that goes straight wins over the one from the left, which wins over the one from the right, and
/// the seam that ends in the leftmost column wins.
/// </para>
/// <para>
/// The width changes first, with vertical seams, then the height, with horizontal seams computed on the planes transposed
/// once. To enlarge, the seams that would be removed are found on a copy, and each one is duplicated: a pixel blended from
/// the seam pixel and its next neighbor (premultiplied by alpha) is inserted after it, or before it at the end of a line. An
/// enlargement inserts at most half of the current size at a time, so that the same seam is not duplicated again and again.
/// </para>
/// <para>
/// The plan is a list of steps (<see cref="SeamStep"/>), each one the pixels of its input that it removes or duplicates: the
/// steps are computed once, from the features (<see cref="SeamGrid"/>), and applied to every frame, line by line. When both
/// sides change, the image between the vertical seams and the horizontal ones is kept in memory. The pixels that are only
/// moved keep their stored bytes; the blends are computed in <see cref="RgbaFloat"/>.
/// </para>
/// </remarks>
internal sealed class SeamCarver : IDisposable
{
    /// <summary>The number of columns that horizontal seams transform at once: the rows of the image are read by blocks of that width.</summary>
    private const int ColumnBlockLength = 64;

    /// <summary>The number of pixels of a block of columns, unless a single column has more.</summary>
    private const int ColumnBlockPixelCount = 1 << 18;

    private readonly List<SeamStep> _verticalSeams = [];
    private readonly List<SeamStep> _horizontalSeams = [];
    private readonly AllocationScope _scope;

    // The working rows of the application of the steps, and the image between the two directions
    private PooledBuffer? _pixels;
    private PooledBuffer? _origins;
    private PooledBuffer? _middleBytes;
    private PooledBuffer? _middlePixels;
    private PooledBuffer? _middleBlends;

    private SeamCarver(AllocationScope scope, Size sourceSize, Size targetSize)
    {
        _scope = scope;
        SourceSize = sourceSize;
        TargetSize = targetSize;
    }

    public Size SourceSize { get; }

    public Size TargetSize { get; }

    /// <summary>
    /// Plans the seams of a resize from the features of the frames: <paramref name="createGrid"/> reads them, by columns
    /// when its argument is <see langword="true"/>.
    /// </summary>
    /// <exception cref="ImageResourceLimitException">The working memory exceeds the allocation limit.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static SeamCarver Create(AllocationScope scope, Size sourceSize, Size targetSize, Func<bool, SeamGrid> createGrid, CancellationToken cancellationToken)
    {
        var carver = new SeamCarver(scope, sourceSize, targetSize);
        try
        {
            carver.Plan(createGrid, cancellationToken);
        }
        catch
        {
            carver.Dispose();
            throw;
        }

        return carver;
    }

    /// <summary>Rents the working memory of <see cref="Apply"/> for frames of a format.</summary>
    /// <exception cref="ImageResourceLimitException">The working memory exceeds the allocation limit.</exception>
    public void PrepareApply(PixelFormat format)
    {
        var rowLength = GetLargestLength(_verticalSeams, SourceSize.Width);
        var columnLength = GetLargestLength(_horizontalSeams, SourceSize.Height);
        var blockLength = _horizontalSeams.Count > 0 ? GetColumnBlockLength(TargetSize.Width, columnLength) : 0;

        // Two rows of the lines, and the rows and the columns of a block
        var lineLength = Math.Max(rowLength, columnLength);
        _pixels = ResampleWeights.Rent<RgbaFloat>(_scope, (2L * lineLength) + blockLength + (2L * blockLength * columnLength));
        _origins = ResampleWeights.Rent<int>(_scope, (4L * lineLength) + ((long)blockLength * columnLength));
        if (_verticalSeams.Count > 0 && _horizontalSeams.Count > 0)
        {
            var count = (long)TargetSize.Width * SourceSize.Height;
            _middleBytes = ResampleWeights.Rent<byte>(_scope, count * PixelFormats.GetBytesPerPixel(format));
            if (HasInsertion(_verticalSeams))
            {
                _middlePixels = ResampleWeights.Rent<RgbaFloat>(_scope, count);
                _middleBlends = ResampleWeights.Rent<byte>(_scope, count);
            }
        }
    }

    /// <summary>Applies the steps to one frame, in the format given to <see cref="PrepareApply"/>.</summary>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public void Apply(scoped in PixelLease source, scoped in PixelLease destination, PixelFormat format, CancellationToken cancellationToken)
    {
        if (_horizontalSeams.Count == 0)
        {
            ApplyVerticalSeams(source, new Rows(destination), format, cancellationToken);
        }
        else if (_verticalSeams.Count == 0)
        {
            ApplyHorizontalSeams(new Rows(source), destination, format, cancellationToken);
        }
        else
        {
            var middle = new Rows(_middleBytes!, _middlePixels, _middleBlends, TargetSize.Width, PixelFormats.GetBytesPerPixel(format));
            ApplyVerticalSeams(source, middle, format, cancellationToken);
            ApplyHorizontalSeams(middle, destination, format, cancellationToken);
        }
    }

    /// <summary>Gets where a pixel of the source lands in the result.</summary>
    public bool TryMapPoint(Point source, out Point destination)
    {
        var x = source.X;
        var y = source.Y;
        foreach (var step in _verticalSeams)
        {
            if (!step.TryMapPosition(line: y, position: x, out x))
            {
                destination = default;
                return false;
            }
        }

        foreach (var step in _horizontalSeams)
        {
            if (!step.TryMapPosition(line: x, position: y, out y))
            {
                destination = default;
                return false;
            }
        }

        destination = new Point(x, y);
        return true;
    }

    public void Dispose()
    {
        foreach (var step in _verticalSeams)
        {
            step.Dispose();
        }

        foreach (var step in _horizontalSeams)
        {
            step.Dispose();
        }

        _verticalSeams.Clear();
        _horizontalSeams.Clear();
        _pixels?.Dispose();
        _pixels = null;
        _origins?.Dispose();
        _origins = null;
        _middleBytes?.Dispose();
        _middleBytes = null;
        _middlePixels?.Dispose();
        _middlePixels = null;
        _middleBlends?.Dispose();
        _middleBlends = null;
    }

    private static bool HasInsertion(List<SeamStep> steps) => steps is [{ IsInsertion: true }, ..];

    /// <summary>Gets the largest length of a line through the steps.</summary>
    private static int GetLargestLength(List<SeamStep> steps, int length) => steps is [.., var last] ? Math.Max(length, last.OutputLength) : length;

    private static int GetColumnBlockLength(int width, int columnLength) => Math.Min(width, Math.Clamp(ColumnBlockPixelCount / columnLength, 1, ColumnBlockLength));

    private void Plan(Func<bool, SeamGrid> createGrid, CancellationToken cancellationToken)
    {
        var grid = createGrid(TargetSize.Width == SourceSize.Width);
        try
        {
            if (!grid.IsTransposed)
            {
                Resize(grid, TargetSize.Width, _verticalSeams, cancellationToken);
                if (TargetSize.Height != SourceSize.Height)
                {
#pragma warning disable CA2000 // The transposed grid replaces the grid, which the finally block disposes
                    var transposed = grid.Transpose();
#pragma warning restore CA2000
                    grid.Dispose();
                    grid = transposed;
                }
            }

            if (grid.IsTransposed)
            {
                Resize(grid, TargetSize.Height, _horizontalSeams, cancellationToken);
            }
        }
        finally
        {
            grid.Dispose();
        }
    }

    /// <summary>Removes or inserts seams in the grid until its lines have <paramref name="target"/> positions, recording the steps.</summary>
    private static void Resize(SeamGrid grid, int target, List<SeamStep> steps, CancellationToken cancellationToken)
    {
        if (target < grid.Length)
        {
            steps.Add(grid.RemoveSeams(grid.Length - target, cancellationToken));
            return;
        }

        while (grid.Length < target)
        {
            var count = Math.Min(target - grid.Length, Math.Max(1, grid.Length / 2));
            steps.Add(grid.InsertSeams(count, cancellationToken));
        }
    }

    /// <summary>Applies the vertical seams to every row.</summary>
    private void ApplyVerticalSeams(scoped in PixelLease source, scoped in Rows destination, PixelFormat format, CancellationToken cancellationToken)
    {
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var hasInsertion = HasInsertion(_verticalSeams);
        for (var y = 0; y < SourceSize.Height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var line = GetLine(Math.Max(SourceSize.Width, TargetSize.Width));
            var sourceRow = source.GetRowBytes(y)[..(SourceSize.Width * bytesPerPixel)];
            if (hasInsertion)
            {
                PixelConverter.ConvertRow(format, sourceRow, PixelFormat.RgbaFloat, unsafe(MemoryMarshal.AsBytes(line.Pixels)));
            }

            ApplySteps(_verticalSeams, y, ref line, SourceSize.Width, hasInsertion);
            var origins = line.Origins[..TargetSize.Width];
            var row = destination.GetRowBytes(y)[..(TargetSize.Width * bytesPerPixel)];
            if (hasInsertion)
            {
                var pixels = line.Pixels[..TargetSize.Width];
                WorkingPixels.Store(pixels, format, row);
                if (destination.HasPixels)
                {
                    pixels.CopyTo(destination.GetPixels(y));
                    var blends = destination.GetBlends(y);
                    for (var x = 0; x < origins.Length; x++)
                    {
                        blends[x] = origins[x] < 0 ? (byte)1 : (byte)0;
                    }
                }
            }

            for (var x = 0; x < origins.Length; x++)
            {
                if (origins[x] >= 0)
                {
                    sourceRow.Slice(origins[x] * bytesPerPixel, bytesPerPixel).CopyTo(row[(x * bytesPerPixel)..]);
                }
            }
        }
    }

    /// <summary>Applies the horizontal seams to every column, by blocks of columns.</summary>
    private void ApplyHorizontalSeams(scoped in Rows source, scoped in PixelLease destination, PixelFormat format, CancellationToken cancellationToken)
    {
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var width = TargetSize.Width;
        var sourceHeight = SourceSize.Height;
        var height = TargetSize.Height;
        var columnLength = Math.Max(sourceHeight, height);
        var lineLength = Math.Max(GetLargestLength(_verticalSeams, SourceSize.Width), columnLength);
        var blockLength = GetColumnBlockLength(width, columnLength);
        var usesPixels = HasInsertion(_horizontalSeams) || source.HasPixels;
        var buffer = unsafe(MemoryMarshal.Cast<byte, RgbaFloat>(_pixels!.Span))[(2 * lineLength)..];
        var row = buffer[..blockLength];
        var sourceColumns = buffer.Slice(blockLength, blockLength * columnLength);
        var columns = buffer.Slice(blockLength + (blockLength * columnLength), blockLength * columnLength);
        var origins = unsafe(MemoryMarshal.Cast<byte, int>(_origins!.Span)).Slice(4 * lineLength, blockLength * columnLength);
        for (var start = 0; start < width; start += blockLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(blockLength, width - start);
            if (usesPixels)
            {
                for (var y = 0; y < sourceHeight; y++)
                {
                    scoped ReadOnlySpan<RgbaFloat> sourceRow;
                    if (source.HasPixels)
                    {
                        sourceRow = source.GetPixels(y).Slice(start, count);
                    }
                    else
                    {
                        PixelConverter.ConvertRow(format, source.GetRowBytes(y).Slice(start * bytesPerPixel, count * bytesPerPixel), PixelFormat.RgbaFloat, unsafe(MemoryMarshal.AsBytes(row)));
                        sourceRow = row[..count];
                    }

                    for (var x = 0; x < sourceRow.Length; x++)
                    {
                        sourceColumns[(x * columnLength) + y] = sourceRow[x];
                    }
                }
            }

            for (var x = 0; x < count; x++)
            {
                var line = GetLine(columnLength);
                if (usesPixels)
                {
                    sourceColumns.Slice(x * columnLength, sourceHeight).CopyTo(line.Pixels);
                }

                ApplySteps(_horizontalSeams, start + x, ref line, sourceHeight, usesPixels);
                line.Origins[..height].CopyTo(origins[(x * columnLength)..]);
                if (usesPixels)
                {
                    line.Pixels[..height].CopyTo(columns[(x * columnLength)..]);
                }
            }

            for (var y = 0; y < height; y++)
            {
                var destinationRow = destination.GetRowBytes(y).Slice(start * bytesPerPixel, count * bytesPerPixel);
                if (usesPixels)
                {
                    for (var x = 0; x < count; x++)
                    {
                        row[x] = columns[(x * columnLength) + y];
                    }

                    WorkingPixels.Store(row[..count], format, destinationRow);
                }

                for (var x = 0; x < count; x++)
                {
                    var origin = origins[(x * columnLength) + y];
                    if (origin >= 0 && (!source.HasPixels || source.GetBlends(origin)[start + x] == 0))
                    {
                        source.GetRowBytes(origin).Slice((start + x) * bytesPerPixel, bytesPerPixel).CopyTo(destinationRow[(x * bytesPerPixel)..]);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Applies the steps to a line of <paramref name="length"/> pixels: the line receives the origin of each pixel of the
    /// result, -1 for a blended one, and its pixels when <paramref name="usesPixels"/> is <see langword="true"/>.
    /// </summary>
    private static void ApplySteps(List<SeamStep> steps, int index, ref Line line, int length, bool usesPixels)
    {
        for (var i = 0; i < length; i++)
        {
            line.Origins[i] = i;
        }

        foreach (var step in steps)
        {
            var first = line.First[..step.OutputLength];
            var second = line.Second[..step.OutputLength];
            step.GetSources(index, first, second);
            for (var i = 0; i < first.Length; i++)
            {
                line.NextOrigins[i] = first[i] == second[i] ? line.Origins[first[i]] : -1;
            }

            if (usesPixels)
            {
                for (var i = 0; i < first.Length; i++)
                {
                    line.NextPixels[i] = first[i] == second[i] ? line.Pixels[first[i]] : Blend(line.Pixels[first[i]], line.Pixels[second[i]]);
                }
            }

            line.Swap();
        }
    }

    /// <summary>Gets the mean of two pixels, premultiplied by alpha.</summary>
    private static RgbaFloat Blend(RgbaFloat a, RgbaFloat b)
    {
        var alpha = ((double)a.A + b.A) / 2;
        if (alpha == 0)
            return new RgbaFloat((float)(((double)a.R + b.R) / 2), (float)(((double)a.G + b.G) / 2), (float)(((double)a.B + b.B) / 2), 0);

        return new RgbaFloat(
            (float)((((double)a.R * a.A) + ((double)b.R * b.A)) / 2 / alpha),
            (float)((((double)a.G * a.A) + ((double)b.G * b.A)) / 2 / alpha),
            (float)((((double)a.B * a.A) + ((double)b.B * b.A)) / 2 / alpha),
            (float)alpha);
    }

    private Line GetLine(int length)
        => new(unsafe(MemoryMarshal.Cast<byte, RgbaFloat>(_pixels!.Span)), unsafe(MemoryMarshal.Cast<byte, int>(_origins!.Span)), length);

    /// <summary>The working rows of a line: its pixels and their origins, those of the next step, and the sources of the step.</summary>
    private ref struct Line(Span<RgbaFloat> pixels, Span<int> origins, int length)
    {
        public Span<RgbaFloat> Pixels = pixels[..length];
        public Span<RgbaFloat> NextPixels = pixels.Slice(length, length);
        public Span<int> Origins = origins[..length];
        public Span<int> NextOrigins = origins.Slice(length, length);
        public readonly Span<int> First = origins.Slice(2 * length, length);
        public readonly Span<int> Second = origins.Slice(3 * length, length);

        public void Swap()
        {
            var previousPixels = Pixels;
            Pixels = NextPixels;
            NextPixels = previousPixels;
            var previousOrigins = Origins;
            Origins = NextOrigins;
            NextOrigins = previousOrigins;
        }
    }

    /// <summary>
    /// The rows of a frame, or of the image between the vertical seams and the horizontal ones, which also has the pixels in
    /// <see cref="RgbaFloat"/> and the flags of the blended ones when the vertical seams insert pixels.
    /// </summary>
    private readonly ref struct Rows
    {
        private readonly PixelLease _lease;
        private readonly Span<byte> _bytes;
        private readonly Span<RgbaFloat> _pixels;
        private readonly Span<byte> _blends;
        private readonly int _width;
        private readonly int _bytesPerPixel;

        public Rows(scoped in PixelLease lease)
        {
            _lease = lease;
        }

        public Rows(PooledBuffer bytes, PooledBuffer? pixels, PooledBuffer? blends, int width, int bytesPerPixel)
        {
            _bytes = bytes.Span;
            _pixels = pixels is null ? default : unsafe(MemoryMarshal.Cast<byte, RgbaFloat>(pixels.Span));
            _blends = blends is null ? default : blends.Span;
            _width = width;
            _bytesPerPixel = bytesPerPixel;
        }

        public bool HasPixels => !_pixels.IsEmpty;

        public Span<byte> GetRowBytes(int y) => _bytes.IsEmpty ? _lease.GetRowBytes(y) : _bytes.Slice(y * _width * _bytesPerPixel, _width * _bytesPerPixel);

        public Span<RgbaFloat> GetPixels(int y) => _pixels.Slice(y * _width, _width);

        /// <summary>Gets the flags of a row: 1 for a blended pixel, which has no stored bytes to keep.</summary>
        public Span<byte> GetBlends(int y) => _blends.Slice(y * _width, _width);
    }
}
