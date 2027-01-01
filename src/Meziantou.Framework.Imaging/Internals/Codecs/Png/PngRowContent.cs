using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// What the scanlines of a rendered page show, measured on their bytes: text and flat areas, whose changes are large, or
/// continuous tones (gradients, shadows, photographs), whose changes are small.
/// </summary>
/// <remarks>
/// A byte is changed when it differs from the same byte of the pixel on the left and of the pixel above. Text and flat areas
/// compress better without a filter: the same pixels come back, and a filter gives different bytes for the same glyph on
/// another background. Continuous tones compress better with one: the values hardly come back, but their differences do.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal struct PngRowContent
{
    /// <summary>The largest difference with the pixel on the left that counts as small.</summary>
    private const int SmallDifference = 8;

    private long _bytes;
    private long _changed;
    private long _small;

    /// <summary>Gets the number of changed bytes.</summary>
    public readonly long Changed => _changed;

    /// <summary>Gets a value indicating whether many changes are small (about one in ten for text, a third for a photograph with text beside it), or almost every byte changes.</summary>
    public readonly bool IsContinuousTone => _changed > 0 && ((_small * 3 > _changed) || (_changed * 10 > _bytes * 7));

    /// <summary>Gets a value indicating whether at least a quarter of the bytes change, as when a photograph covers a part of the page.</summary>
    public readonly bool IsBusy => _changed * 4 > _bytes;

    /// <summary>Gets a value indicating whether the changes are everywhere, as in a photograph: the matches of the deflater are rare, and searching them longer hardly helps.</summary>
    public readonly bool IsNoisy => _changed * 2 > _bytes;

    /// <summary>Adds a scanline.</summary>
    /// <param name="row">The unfiltered bytes of the scanline.</param>
    /// <param name="previous">The unfiltered bytes of the scanline above, as long as <paramref name="row"/>.</param>
    /// <param name="bytesPerPixel">The number of bytes per pixel.</param>
    public void Add(ReadOnlySpan<byte> row, ReadOnlySpan<byte> previous, int bytesPerPixel)
    {
        var (changed, small) = Count(row, previous, bytesPerPixel);
        _bytes += row.Length;
        _changed += changed;
        _small += small;
    }

    /// <summary>Lowers the weight of the scanlines added so far, so that the last few ones decide.</summary>
    public void Fade()
    {
        _bytes -= _bytes >> 2;
        _changed -= _changed >> 2;
        _small -= _small >> 2;
    }

    /// <summary>Counts the changed bytes of a scanline, and the ones whose difference with the pixel on the left is small. The first pixel is skipped.</summary>
    /// <remarks>The result is identical to <see cref="CountScalar"/>, the reference.</remarks>
    internal static (int Changed, int Small) Count(ReadOnlySpan<byte> row, ReadOnlySpan<byte> previous, int bytesPerPixel)
    {
        previous = previous[..row.Length];
        var (changed, small) = (0, 0);
        var i = bytesPerPixel;
        if (Vector.IsHardwareAccelerated)
        {
            var size = Vector<byte>.Count;
            var limit = new Vector<byte>(SmallDifference);
            while (i + size <= row.Length)
            {
                // The masks are subtracted from byte counters, added up before they can overflow
                var changedCounts = Vector<byte>.Zero;
                var smallCounts = Vector<byte>.Zero;
                for (var block = 0; block < byte.MaxValue && i + size <= row.Length; block++, i += size)
                {
                    var current = new Vector<byte>(row[i..]);
                    var left = new Vector<byte>(row[(i - bytesPerPixel)..]);
                    var above = new Vector<byte>(previous[i..]);
                    var mask = ~(Vector.Equals(current, left) | Vector.Equals(current, above));
                    changedCounts -= mask;
                    smallCounts -= mask & Vector.LessThanOrEqual(Vector.Max(current, left) - Vector.Min(current, left), limit);
                }

                changed += Sum(changedCounts);
                small += Sum(smallCounts);
            }
        }

        var (changedEnd, smallEnd) = CountScalar(row, previous, bytesPerPixel, i);
        return (changed + changedEnd, small + smallEnd);

        static int Sum(Vector<byte> counts)
        {
            Vector.Widen(counts, out var low, out var high);
            return Vector.Sum(low + high);
        }
    }

    /// <summary>The scalar reference of <see cref="Count"/>, from a byte of the scanline.</summary>
    internal static (int Changed, int Small) CountScalar(ReadOnlySpan<byte> row, ReadOnlySpan<byte> previous, int bytesPerPixel, int start)
    {
        var (changed, small) = (0, 0);
        for (var i = start; i < row.Length; i++)
        {
            var left = row[i - bytesPerPixel];
            if (row[i] == left || row[i] == previous[i])
                continue;

            changed++;
            if (Math.Abs(row[i] - left) <= SmallDifference)
            {
                small++;
            }
        }

        return (changed, small);
    }
}
