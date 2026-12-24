using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Fills the pixels of a mask from the pixels around it with the fast marching method of Telea ("An Image Inpainting
/// Technique Based on the Fast Marching Method", Journal of Graphics Tools, 2004).
/// </summary>
/// <remarks>
/// <para>
/// The known pixels next to the mask (4-neighbors) form the initial band, at distance <c>T = 0</c>. The pixel of the band
/// with the smallest distance is accepted; each of its 4-neighbors in the mask gets the distance of the eikonal equation
/// <c>|∇T| = 1</c> from its accepted neighbors (the upwind solution: <c>min + 1</c> when the two axes differ by at least 1,
/// <c>(a + b + sqrt(2 - (a - b)²)) / 2</c> otherwise), then, the first time, its color: the weighted mean of the first-order
/// estimates <c>I(q) + ∇I(q) · (p - q)</c> of the pixels <c>q</c> already filled or known within the radius. A weight is the
/// product of the alignment of <c>p - q</c> with the gradient of <c>T</c> at <c>p</c> (at least 10⁻⁶), of
/// <c>1 / |p - q|²</c>, and of <c>1 / (1 + |T(q) - T(p)|)</c>. The front thus moves inward and every pixel is filled from
/// the ones nearer to the boundary.
/// </para>
/// <para>
/// The colors are filled premultiplied by alpha, in double precision, and each channel is clamped to the range of the
/// values it is estimated from, so that the gradient term never overshoots. A sample the fill reads that is not a finite
/// number (or that makes an estimate infinite) fails the operation instead of spreading into the mask. The band is a binary
/// heap ordered by distance, then by pixel index in row order: the order is total, so the result does not depend on the
/// platform.
/// </para>
/// <para>
/// A filled pixel depends only on the pixels up to one pixel farther than the radius (the neighbors of a pixel at the
/// radius): the method works on the window that holds them all, the bounding box of the mask extended by that distance. The
/// working memory is 49 bytes per pixel of the window (flags, distances, the heap and its positions, and the samples),
/// charged to the image. The pixels outside the mask keep their stored bytes.
/// </para>
/// </remarks>
internal sealed class Inpainter : IDisposable
{
    private const byte Known = 0;
    private const byte Band = 1;
    private const byte Inside = 2;

    private const double Unknown = 1e9;

    // The window: the coordinates of the method are relative to its origin
    private readonly Rectangle _window;
    private readonly int _width;
    private readonly int _height;
    private readonly int _radius;
    private readonly PixelMask _mask;
    private PooledBuffer? _flags;
    private PooledBuffer? _distances;
    private PooledBuffer? _heap;
    private PooledBuffer? _positions;
    private PooledBuffer? _pixels;
    private PooledBuffer? _row;
    private int _heapCount;

    /// <summary>Rents the working memory of the inpainting of frames of the size of the mask, which is not empty.</summary>
    /// <exception cref="ImageResourceLimitException">The working memory exceeds the allocation limit.</exception>
    public Inpainter(AllocationScope scope, PixelMask mask, int radius)
    {
        _window = GetWindow(mask, radius);
        _width = _window.Width;
        _height = _window.Height;
        _radius = radius;
        _mask = mask;
        var count = (long)_width * _height;
        try
        {
            _flags = ResampleWeights.Rent<byte>(scope, count);
            _distances = ResampleWeights.Rent<double>(scope, count);
            _heap = ResampleWeights.Rent<int>(scope, count);
            _positions = ResampleWeights.Rent<int>(scope, count);
            _pixels = ResampleWeights.Rent<double>(scope, 4 * count);
            _row = ResampleWeights.Rent<RgbaFloat>(scope, _width);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private int Count => _width * _height;

    private Span<byte> Flags => _flags!.Span[..Count];

    private Span<double> Distances => unsafe(MemoryMarshal.Cast<byte, double>(_distances!.Span))[..Count];

    private Span<int> Heap => unsafe(MemoryMarshal.Cast<byte, int>(_heap!.Span))[..Count];

    private Span<int> Positions => unsafe(MemoryMarshal.Cast<byte, int>(_positions!.Span))[..Count];

    /// <summary>A row of the window.</summary>
    private Span<RgbaFloat> Row => unsafe(MemoryMarshal.Cast<byte, RgbaFloat>(_row!.Span))[.._width];

    /// <summary>The pixels of the window, premultiplied by alpha: red, green, blue and alpha.</summary>
    private Span<double> Pixels => unsafe(MemoryMarshal.Cast<byte, double>(_pixels!.Span))[..(4 * Count)];

    /// <summary>Copies a frame to the destination with the pixels of the mask filled.</summary>
    /// <exception cref="UnsupportedImageFeatureException">A sample that the fill reads is not a finite number.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public void Apply(scoped in PixelLease source, scoped in PixelLease destination, PixelFormat format, CancellationToken cancellationToken)
    {
        Load(source, format);
        Initialize();
        March(cancellationToken);
        source.CopyTo(destination);
        Store(destination, format);
    }

    public void Dispose()
    {
        _flags?.Dispose();
        _flags = null;
        _distances?.Dispose();
        _distances = null;
        _heap?.Dispose();
        _heap = null;
        _positions?.Dispose();
        _positions = null;
        _pixels?.Dispose();
        _pixels = null;
        _row?.Dispose();
        _row = null;
    }

    /// <summary>Gets the pixels the fill of the mask reads and writes.</summary>
    private static Rectangle GetWindow(PixelMask mask, int radius)
    {
        var left = mask.Width;
        var right = 0;
        var top = mask.Height;
        var bottom = 0;
        for (var y = 0; y < mask.Height; y++)
        {
            var rowStart = y * mask.Width;
            var rowEnd = rowStart + mask.Width;
            var start = mask.IndexOfSet(rowStart, rowEnd);
            if (start == rowEnd)
                continue;

            top = Math.Min(top, y);
            bottom = y + 1;
            left = Math.Min(left, start - rowStart);
            while (start < rowEnd)
            {
                var end = mask.IndexOfClear(start, rowEnd);
                right = Math.Max(right, end - rowStart);
                start = mask.IndexOfSet(end, rowEnd);
            }
        }

        var margin = (long)radius + 1;
        left = (int)Math.Max(left - margin, 0);
        top = (int)Math.Max(top - margin, 0);
        right = (int)Math.Min(right + margin, mask.Width);
        bottom = (int)Math.Min(bottom + margin, mask.Height);
        return new Rectangle(left, top, right - left, bottom - top);
    }

    /// <summary>Gets the index in the mask of the first pixel of a row of the window.</summary>
    private int GetMaskIndex(int y) => ((_window.Y + y) * _mask.Width) + _window.X;

    /// <summary>Gets the stored bytes of a row of the window.</summary>
    private Span<byte> GetRowBytes(scoped in PixelLease frame, int y, int bytesPerPixel) => frame.GetRowBytes(_window.Y + y).Slice(_window.X * bytesPerPixel, _width * bytesPerPixel);

    private void Load(scoped in PixelLease source, PixelFormat format)
    {
        var pixels = Pixels;
        var row = Row;
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        for (var y = 0; y < _height; y++)
        {
            PixelConverter.ConvertRow(format, GetRowBytes(source, y, bytesPerPixel), PixelFormat.RgbaFloat, unsafe(MemoryMarshal.AsBytes(row)));
            for (var x = 0; x < row.Length; x++)
            {
                var pixel = row[x];
                var index = 4 * ((y * _width) + x);
                pixels[index] = (double)pixel.R * pixel.A;
                pixels[index + 1] = (double)pixel.G * pixel.A;
                pixels[index + 2] = (double)pixel.B * pixel.A;
                pixels[index + 3] = pixel.A;
            }
        }
    }

    /// <summary>Writes the pixels of the mask, unpremultiplied.</summary>
    private void Store(scoped in PixelLease destination, PixelFormat format)
    {
        var pixels = Pixels;
        var row = Row;
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        for (var y = 0; y < _height; y++)
        {
            var target = GetRowBytes(destination, y, bytesPerPixel);
            var rowStart = GetMaskIndex(y);
            var rowEnd = rowStart + _width;
            var start = _mask.IndexOfSet(rowStart, rowEnd);
            while (start < rowEnd)
            {
                var end = _mask.IndexOfClear(start, rowEnd);
                for (var x = start - rowStart; x < end - rowStart; x++)
                {
                    var index = 4 * ((y * _width) + x);
                    var alpha = pixels[index + 3];
                    row[x] = alpha == 0
                        ? new RgbaFloat(0, 0, 0, 0)
                        : new RgbaFloat((float)(pixels[index] / alpha), (float)(pixels[index + 1] / alpha), (float)(pixels[index + 2] / alpha), (float)alpha);
                }

                WorkingPixels.Store(row[(start - rowStart)..(end - rowStart)], format, target[((start - rowStart) * bytesPerPixel)..((end - rowStart) * bytesPerPixel)]);
                start = _mask.IndexOfSet(end, rowEnd);
            }
        }
    }

    /// <summary>Flags the pixels of the mask as inside, and puts the known pixels next to them in the band.</summary>
    private void Initialize()
    {
        var flags = Flags;
        var distances = Distances;
        var positions = Positions;
        _heapCount = 0;
        positions.Fill(-1);
        flags.Clear(); // Known
        distances.Clear();
        for (var y = 0; y < _height; y++)
        {
            var rowStart = GetMaskIndex(y);
            var rowEnd = rowStart + _width;
            var offset = (y * _width) - rowStart;
            var start = _mask.IndexOfSet(rowStart, rowEnd);
            while (start < rowEnd)
            {
                var end = _mask.IndexOfClear(start, rowEnd);
                flags[(offset + start)..(offset + end)].Fill(Inside);
                distances[(offset + start)..(offset + end)].Fill(Unknown);
                start = _mask.IndexOfSet(end, rowEnd);
            }
        }

        for (var y = 0; y < _height; y++)
        {
            // A row is in the band only next to a pixel of the mask: in it, or in the rows above and below
            if (!flags[(Math.Max(y - 1, 0) * _width)..Math.Min((y + 2) * _width, Count)].Contains(Inside))
                continue;

            for (var x = 0; x < _width; x++)
            {
                var index = (y * _width) + x;
                if (flags[index] == Known && (IsInside(flags, x - 1, y) || IsInside(flags, x + 1, y) || IsInside(flags, x, y - 1) || IsInside(flags, x, y + 1)))
                {
                    flags[index] = Band;
                    Push(index);
                }
            }
        }
    }

    private bool IsInside(ReadOnlySpan<byte> flags, int x, int y) => (uint)x < (uint)_width && (uint)y < (uint)_height && flags[(y * _width) + x] == Inside;

    private void March(CancellationToken cancellationToken)
    {
        var flags = Flags;
        var distances = Distances;
        var pixels = Pixels;
        var accepted = 0;
        while (_heapCount > 0)
        {
            if (++accepted % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var index = Pop();
            flags[index] = Known;
            var x = index % _width;
            var y = index / _width;
            for (var n = 0; n < 4; n++)
            {
                var nx = x + (n switch { 0 => -1, 1 => 1, _ => 0 });
                var ny = y + (n switch { 2 => -1, 3 => 1, _ => 0 });
                if ((uint)nx >= (uint)_width || (uint)ny >= (uint)_height)
                    continue;

                var neighbor = (ny * _width) + nx;
                if (flags[neighbor] == Known)
                    continue;

                var left = GetAcceptedDistance(flags, distances, nx - 1, ny);
                var right = GetAcceptedDistance(flags, distances, nx + 1, ny);
                var up = GetAcceptedDistance(flags, distances, nx, ny - 1);
                var down = GetAcceptedDistance(flags, distances, nx, ny + 1);
                var distance = Math.Min(Math.Min(Solve(left, up), Solve(right, up)), Math.Min(Solve(left, down), Solve(right, down)));
                if (flags[neighbor] == Inside)
                {
                    // The pixel has no color until it is filled: its neighbors do not read it
                    distances[neighbor] = distance;
                    Fill(flags, distances, pixels, nx, ny);
                    flags[neighbor] = Band;
                    Push(neighbor);
                }
                else if (distance < distances[neighbor])
                {
                    distances[neighbor] = distance;
                    MoveUp(Positions[neighbor]);
                }
            }
        }
    }

    /// <summary>Solves the eikonal equation at a pixel from a horizontal and a vertical neighbor, from the accepted ones only.</summary>
    private static double Solve(double a, double b)
    {
        if (a >= Unknown && b >= Unknown)
            return Unknown;

        if (a >= Unknown || b >= Unknown || Math.Abs(a - b) >= 1)
            return Math.Min(a, b) + 1;

        var difference = a - b;
        return (a + b + Math.Sqrt(2 - (difference * difference))) / 2;
    }

    private double GetAcceptedDistance(ReadOnlySpan<byte> flags, ReadOnlySpan<double> distances, int x, int y)
    {
        if ((uint)x >= (uint)_width || (uint)y >= (uint)_height)
            return Unknown;

        var index = (y * _width) + x;
        return flags[index] == Known ? distances[index] : Unknown;
    }

    /// <summary>Gets whether a pixel has a color: known, or already filled (in the band).</summary>
    private bool HasColor(ReadOnlySpan<byte> flags, int x, int y) => (uint)x < (uint)_width && (uint)y < (uint)_height && flags[(y * _width) + x] != Inside;

    /// <summary>Fills a pixel from the pixels with a color within the radius.</summary>
    private void Fill(ReadOnlySpan<byte> flags, ReadOnlySpan<double> distances, Span<double> pixels, int x, int y)
    {
        var index = (y * _width) + x;
        var distance = distances[index];

        // The gradient of the distance at the pixel, from the neighbors that have one
        var gradientX = GetDistanceDerivative(flags, distances, x, y, 1, 0);
        var gradientY = GetDistanceDerivative(flags, distances, x, y, 0, 1);
        Span<double> sums = stackalloc double[4];
        Span<double> minimums = stackalloc double[4];
        Span<double> maximums = stackalloc double[4];
        sums.Clear();
        minimums.Fill(double.PositiveInfinity);
        maximums.Fill(double.NegativeInfinity);
        var totalWeight = 0.0;
        var radiusSquared = _radius * _radius;
        for (var qy = Math.Max(y - _radius, 0); qy <= Math.Min(y + _radius, _height - 1); qy++)
        {
            for (var qx = Math.Max(x - _radius, 0); qx <= Math.Min(x + _radius, _width - 1); qx++)
            {
                var dx = x - qx;
                var dy = y - qy;
                var lengthSquared = (dx * dx) + (dy * dy);
                if (lengthSquared == 0 || lengthSquared > radiusSquared || !HasColor(flags, qx, qy))
                    continue;

                var q = (qy * _width) + qx;
                var direction = Math.Abs((dx * gradientX) + (dy * gradientY)) / Math.Sqrt(lengthSquared);
                var weight = Math.Max(direction, 1e-6) / lengthSquared / (1 + Math.Abs(distances[q] - distance));

                // The neighbors of q with a color, the same for the 4 channels
                var hasLeft = HasColor(flags, qx - 1, qy);
                var hasRight = HasColor(flags, qx + 1, qy);
                var hasUp = HasColor(flags, qx, qy - 1);
                var hasDown = HasColor(flags, qx, qy + 1);
                for (var c = 0; c < 4; c++)
                {
                    var value = pixels[(4 * q) + c];
                    var derivativeX = GetColorDerivative(pixels, value, hasLeft, hasRight, (4 * (q - 1)) + c, (4 * (q + 1)) + c);
                    var derivativeY = GetColorDerivative(pixels, value, hasUp, hasDown, (4 * (q - _width)) + c, (4 * (q + _width)) + c);
                    var estimate = value + (derivativeX * dx) + (derivativeY * dy);
                    if (!double.IsFinite(estimate))
                        ThrowNotFinite(_window.X + qx, _window.Y + qy);

                    sums[c] += weight * estimate;
                    minimums[c] = Math.Min(minimums[c], value);
                    maximums[c] = Math.Max(maximums[c], value);
                }

                totalWeight += weight;
            }
        }

        for (var c = 0; c < 4; c++)
        {
            pixels[(4 * index) + c] = Math.Clamp(sums[c] / totalWeight, minimums[c], maximums[c]);
        }
    }

    /// <summary>A pixel a fill reads (or one of the neighbors of its gradient) has a sample that is not a finite number: it would spread into the mask.</summary>
    [DoesNotReturn]
    private static void ThrowNotFinite(int x, int y)
        => throw new UnsupportedImageFeatureException(
            string.Create(CultureInfo.InvariantCulture, $"Cannot inpaint the image: the pixel ({x}, {y}), or a neighbor of it, which the fill of the mask reads, has a sample that is not a finite number."),
            ImageFormat.Unknown,
            "Inpainting from samples that are not finite");

    /// <summary>Gets the derivative of the distance along an axis: central when both neighbors have one, one-sided otherwise, 0 without any.</summary>
    private double GetDistanceDerivative(ReadOnlySpan<byte> flags, ReadOnlySpan<double> distances, int x, int y, int stepX, int stepY)
    {
        var center = distances[(y * _width) + x];
        var hasBefore = HasColor(flags, x - stepX, y - stepY);
        var hasAfter = HasColor(flags, x + stepX, y + stepY);
        var before = hasBefore ? distances[((y - stepY) * _width) + x - stepX] : 0;
        var after = hasAfter ? distances[((y + stepY) * _width) + x + stepX] : 0;
        return hasBefore && hasAfter ? (after - before) / 2 : hasAfter ? after - center : hasBefore ? center - before : 0;
    }

    /// <summary>Gets the derivative of a channel along an axis at a pixel with a color, from its neighbors with a color (the sample indices are read only when the neighbor has one).</summary>
    private static double GetColorDerivative(ReadOnlySpan<double> pixels, double center, bool hasBefore, bool hasAfter, int beforeIndex, int afterIndex)
    {
        var before = hasBefore ? pixels[beforeIndex] : 0;
        var after = hasAfter ? pixels[afterIndex] : 0;
        return hasBefore && hasAfter ? (after - before) / 2 : hasAfter ? after - center : hasBefore ? center - before : 0;
    }

    // The band: a binary heap of pixel indices ordered by distance, then by index, with the position of each index in it

    private bool IsBefore(int first, int second)
    {
        var distances = Distances;
        return distances[first] < distances[second] || (distances[first] == distances[second] && first < second);
    }

    private void Push(int index)
    {
        Heap[_heapCount] = index;
        Positions[index] = _heapCount;
        _heapCount++;
        MoveUp(_heapCount - 1);
    }

    private int Pop()
    {
        var heap = Heap;
        var positions = Positions;
        var first = heap[0];
        _heapCount--;
        positions[first] = -1;
        if (_heapCount > 0)
        {
            heap[0] = heap[_heapCount];
            positions[heap[0]] = 0;
            MoveDown(0);
        }

        return first;
    }

    private void MoveUp(int position)
    {
        var heap = Heap;
        var positions = Positions;
        var item = heap[position];
        while (position > 0)
        {
            var parent = (position - 1) / 2;
            if (!IsBefore(item, heap[parent]))
                break;

            heap[position] = heap[parent];
            positions[heap[position]] = position;
            position = parent;
        }

        heap[position] = item;
        positions[item] = position;
    }

    private void MoveDown(int position)
    {
        var heap = Heap;
        var positions = Positions;
        var item = heap[position];
        while (true)
        {
            var child = (2 * position) + 1;
            if (child >= _heapCount)
                break;

            if (child + 1 < _heapCount && IsBefore(heap[child + 1], heap[child]))
            {
                child++;
            }

            if (!IsBefore(heap[child], item))
                break;

            heap[position] = heap[child];
            positions[heap[position]] = position;
            position = child;
        }

        heap[position] = item;
        positions[item] = position;
    }
}
