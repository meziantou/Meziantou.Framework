using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A rectangle of the canvas that a filter works on: four single-precision values per pixel, red, green, blue and alpha,
/// the colors multiplied by the alpha, as fractions of one. Rented from an allocation scope.
/// </summary>
internal sealed class FilterSurface : IDisposable
{
    private PooledBuffer? _buffer;

    /// <param name="scope">The scope the surface is rented from.</param>
    /// <param name="bounds">The pixels of the canvas the surface holds.</param>
    /// <param name="clear">
    /// <see langword="true"/> to make every pixel transparent; <see langword="false"/> when every pixel is written before it
    /// is read: clearing a large surface takes as long as the simplest filters.
    /// </param>
    /// <exception cref="ImageResourceLimitException">The surface exceeds the allocation limit.</exception>
    public FilterSurface(AllocationScope scope, Rectangle bounds, bool clear = true)
    {
        Bounds = bounds;
        _buffer = ResampleWeights.Rent<float>(scope, 4L * Math.Max(bounds.Width, 1) * Math.Max(bounds.Height, 1), clear);
    }

    /// <summary>Gets the pixels of the canvas the surface holds.</summary>
    public Rectangle Bounds { get; }

    /// <summary>Gets every value, row by row.</summary>
    public Span<float> Values => unsafe(MemoryMarshal.Cast<byte, float>(_buffer!.Span))[..(4 * Bounds.Width * Bounds.Height)];

    /// <summary>Gets the index of the red of a pixel of the canvas in <see cref="Values"/>.</summary>
    public int IndexOf(int x, int y) => 4 * (((y - Bounds.Top) * Bounds.Width) + (x - Bounds.Left));

    /// <summary>Gets the values of a row of the canvas, from the left of the surface.</summary>
    public Span<float> GetRow(int y) => Values.Slice(4 * (y - Bounds.Top) * Bounds.Width, 4 * Bounds.Width);

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
    }
}
