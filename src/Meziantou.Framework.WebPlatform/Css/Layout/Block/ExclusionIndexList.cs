using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The indexes of the floats of a block formatting context (see <see cref="ExclusionIndex"/>), kept while floats are added: each index
/// contains consecutive floats, and the last floats, which are not indexed yet, are read one by one. The floats read one by one are
/// indexed once reading them took as long as creating their index, together with the previous indexes that are not larger: each
/// float is indexed a number of times logarithmic in the number of floats, and there are as many indexes.
/// </summary>
/// <param name="useFloatAreas">Whether the floats with a float area defined by <c>shape-outside</c> are not indexed (see <see cref="ExclusionIndex"/>).</param>
internal sealed class ExclusionIndexList(bool useFloatAreas)
{
    /// <summary>The number of floats from which they are indexed: fewer floats are read one by one.</summary>
    private const int MinIndexedCount = 16;

    /// <summary>The number of searches with the same floats before they are indexed.</summary>
    private const int MinSearchCount = 8;

    /// <summary>The number of times each float can be read one by one in the time that takes its addition to an index.</summary>
    private const int IndexingCost = 64;

    private readonly List<(ExclusionIndex Index, int End)> _indexes = [];

    /// <summary>The number of searches since the floats changed.</summary>
    private int _searchCount;

    /// <summary>The number of floats read one by one by the searches since the last index was created.</summary>
    private long _readCount;

    /// <summary>The number of floats in the indexes: the first ones.</summary>
    public int Count => _indexes.Count == 0 ? 0 : _indexes[^1].End;

    /// <summary>The number of floats read one by one or indexed by the searches, for the tests.</summary>
    public long ReadCount { get; private set; }

    /// <summary>Called when the floats change after the first <paramref name="count"/> ones: removes the indexes that contain other floats.</summary>
    public void Keep(int count)
    {
        _searchCount = 0;
        while (Count > count)
        {
            _indexes.RemoveAt(_indexes.Count - 1);
        }
    }

    /// <summary>Called before each search in the floats: indexes the ones read one by one when it is faster.</summary>
    public void OnSearch(ReadOnlySpan<Exclusion> exclusions)
    {
        var start = Count;
        var remaining = exclusions.Length - start;
        ReadCount += remaining;
        if (remaining < MinIndexedCount)
            return;

        if (_searchCount < MinSearchCount && _readCount < (long)remaining * IndexingCost)
        {
            _searchCount++;
            _readCount += remaining;
            return;
        }

        while (_indexes.Count > 0)
        {
            var previousStart = _indexes.Count > 1 ? _indexes[^2].End : 0;
            if (start - previousStart > exclusions.Length - start)
                break;

            start = previousStart;
            _indexes.RemoveAt(_indexes.Count - 1);
        }

        ReadCount += exclusions.Length - start - remaining;
        _indexes.Add((new ExclusionIndex(exclusions[start..], useFloatAreas), exclusions.Length));
        _readCount = 0;
    }

    /// <summary>Returns the space next to the indexed floats that intrude into a band (see <see cref="ExclusionIndex.GetBand"/>).</summary>
    public ExclusionBand GetBand(double blockStart, double blockEnd)
    {
        var result = ExclusionBand.Empty;
        foreach (var (index, _) in _indexes)
        {
            result = result.Intersect(index.GetBand(blockStart, blockEnd));
        }

        return result;
    }

    /// <summary>Returns the first position after a block offset where an indexed float starts or ends, or +∞.</summary>
    public double GetNextEdge(double blockOffset)
    {
        var result = double.PositiveInfinity;
        foreach (var (index, _) in _indexes)
        {
            result = Math.Min(result, index.GetNextEdge(blockOffset));
        }

        return result;
    }

    /// <summary>Returns the floats to read one by one, in the order of <paramref name="exclusions"/>.</summary>
    public UnindexedEnumerator GetUnindexed(ReadOnlySpan<Exclusion> exclusions) => new(_indexes, exclusions[Count..]);

    /// <summary>Enumerates the floats of the indexes that are not indexed (see <see cref="ExclusionIndex.Unindexed"/>), then the floats after them.</summary>
    [StructLayout(LayoutKind.Auto)]
    public ref struct UnindexedEnumerator(List<(ExclusionIndex Index, int End)> indexes, ReadOnlySpan<Exclusion> last)
    {
        private readonly ReadOnlySpan<Exclusion> _last = last;
        private ReadOnlySpan<Exclusion> _current;
        private int _next;
        private int _position = -1;

        public readonly ref readonly Exclusion Current => ref _current[_position];

        public readonly UnindexedEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            _position++;
            while (_position >= _current.Length)
            {
                if (_next > indexes.Count)
                    return false;

                _current = _next < indexes.Count ? indexes[_next].Index.Unindexed : _last;
                _next++;
                _position = 0;
            }

            return true;
        }
    }
}
