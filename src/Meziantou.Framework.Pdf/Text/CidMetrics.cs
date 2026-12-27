using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>Reads the metrics of the CIDs of a CIDFont (ISO 32000-2, 9.7.4.3): the widths (<c>/W</c>) and the vertical metrics (<c>/W2</c>).</summary>
internal static class CidMetrics
{
    /// <summary>Gets the widths of a <c>/W</c> array: <c>c [w1 w2 ...]</c> or <c>cFirst cLast w</c>. The fonts that refer to the array share them.</summary>
    public static CidMetrics<double> GetWidths(PdfArray array, DerivedObjectCache cache)
        => Get(array, cache, valuesPerCid: 1, static (array, index) => array.GetNumber(index) / 1000);

    /// <summary>Gets the vertical metrics of a <c>/W2</c> array: <c>c [w1y vx vy w1y vx vy ...]</c> or <c>cFirst cLast w1y vx vy</c>. The fonts that refer to the array share them.</summary>
    public static CidMetrics<(double Advance, double OriginX, double OriginY)> GetVerticalMetrics(PdfArray array, DerivedObjectCache cache)
        => Get(array, cache, valuesPerCid: 3, static (array, index) => (array.GetNumber(index) / 1000, array.GetNumber(index + 1) / 1000, array.GetNumber(index + 2) / 1000));

    private static CidMetrics<T> Get<T>(PdfArray array, DerivedObjectCache cache, int valuesPerCid, Func<PdfArray, int, T> read)
        => cache.GetOrCreate(array, () => Read(array, cache, valuesPerCid, read), static metrics => metrics.Count)!;

    private static CidMetrics<T> Read<T>(PdfArray array, DerivedObjectCache cache, int valuesPerCid, Func<PdfArray, int, T> read)
    {
        // The CIDs have two bytes (9.7.4.1); the CIDs of the Adobe collections and of the Identity CMaps too
        const int MaxListLength = 65536;

        var ranges = new RangeMap<(T Value, T[]? List)>();
        var i = 0;
        while (i < array.Count)
        {
            if (!array.TryGetResolved<PdfNumber>(i, out var first))
                break;

            if (array.TryGetResolved<PdfArray>(i + 1, out var list))
            {
                // Several entries can refer to the same list
                var values = cache.GetOrCreate(list, () => ReadList(list, valuesPerCid, read), static values => values.Length)!;
                if (values.Length > 0)
                {
                    var start = (uint)Math.Clamp(first.DoubleValue, 0, int.MaxValue - MaxListLength);
                    ranges.Add(start, start + (uint)values.Length - 1, (default!, values));
                }

                i += 2;
            }
            else if (array.TryGetResolved<PdfNumber>(i + 1, out var last) && HasNumbers(array, i + 2, valuesPerCid))
            {
                var start = (uint)Math.Clamp(first.DoubleValue, 0, int.MaxValue);
                var end = (uint)Math.Clamp(last.DoubleValue, 0, int.MaxValue);
                if (end >= start)
                {
                    ranges.Add(start, end, (read(array, i + 2), null));
                }

                i += 2 + valuesPerCid;
            }
            else
            {
                break;
            }
        }

        ranges.Build();
        return new CidMetrics<T>(ranges);

        static T[] ReadList(PdfArray list, int valuesPerCid, Func<PdfArray, int, T> read)
        {
            var result = new T[Math.Min(list.Count / valuesPerCid, MaxListLength)];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = read(list, i * valuesPerCid);
            }

            return result;
        }

        static bool HasNumbers(PdfArray array, int index, int count)
        {
            for (var i = 0; i < count; i++)
            {
                if (!array.TryGetResolved<PdfNumber>(index + i, out _))
                    return false;
            }

            return true;
        }
    }
}

/// <summary>The metrics of the CIDs of a CIDFont: a value for each range of CIDs, or a list of values. It is immutable.</summary>
internal sealed class CidMetrics<T>(RangeMap<(T Value, T[]? List)> ranges)
{
    /// <summary>Gets the count of ranges.</summary>
    public int Count => ranges.Count;

    public bool TryGetValue(int cid, out T value)
    {
        if (cid < 0 || !ranges.TryFind((uint)cid, out var range, out var first))
        {
            value = default!;
            return false;
        }

        value = range.List is null ? range.Value : range.List[(uint)cid - first];
        return true;
    }
}
