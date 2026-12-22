namespace Meziantou.Framework.Fonts;

/// <summary>
/// Reads the lookups of the features of a GSUB or GPOS table as an instance of a font has them: OpenType
/// specification, "Feature List Table" and "FeatureVariations Table".
/// </summary>
/// <remarks>
/// A font is untrusted input: thousands of features, repeated by a language system or that share their table, can each
/// name thousands of lookups with a few kilobytes. The caller reads a feature once (<see cref="TryVisit"/>), and the
/// lookup indexes a reader gives are limited in number, all the features together.
/// </remarks>
internal ref struct LayoutFeatures
{
    /// <summary>
    /// The lookup indexes read, together: a run cannot apply more subtables than that. The features of a language
    /// system of an ordinary font name less than 200 of them.
    /// </summary>
    internal const int MaxLookupIndexes = 1 << 16;

    private const int SubstitutionRecordSize = 6;

    private readonly LayoutTable _table;
    private readonly ReadOnlySpan<byte> _data;

    // The table of the features the instance replaces, or 0, and the positions of its records that can be found, by
    // increasing index of feature.
    private readonly int _substitutions;
    private int[]? _records;
    private int _recordCount;

    private ulong[]? _visited;
    private int _remaining;

    /// <param name="table">The table.</param>
    /// <param name="data">The data of the table.</param>
    /// <param name="coordinates">
    /// The normalized coordinates of the instance, empty for the default one. The conditions are tested for the default
    /// instance too: a range can contain it.
    /// </param>
    /// <exception cref="InvalidFontException">The feature variations of the table are malformed.</exception>
    public LayoutFeatures(LayoutTable table, ReadOnlySpan<byte> data, ReadOnlySpan<int> coordinates)
    {
        _table = table;
        _data = data;
        _substitutions = table.FindFeatureSubstitutions(data, coordinates);
        _remaining = MaxLookupIndexes;
    }

    /// <summary>Records that a feature is read.</summary>
    /// <param name="feature">The index of the feature in the feature list.</param>
    /// <returns><see langword="false"/> when it was already read.</returns>
    public bool TryVisit(int feature)
    {
        _visited ??= new ulong[(_table.GetFeatureListCount(_data) + 63) >> 6];
        var word = feature >> 6;
        var bit = 1UL << (feature & 63);
        if ((uint)word >= (uint)_visited.Length || (_visited[word] & bit) != 0)
            return false;

        _visited[word] |= bit;
        return true;
    }

    /// <summary>Gets the indexes of the lookups of a feature, each one a big-endian 16-bit number: the ones of the feature that replaces it in the instance, if any.</summary>
    /// <param name="feature">The index of the feature in the feature list.</param>
    /// <exception cref="InvalidFontException">The feature is malformed, or the features name more lookups than a font can need.</exception>
    public ReadOnlySpan<byte> ReadLookups(int feature)
    {
        var position = FindReplacement(feature);
        if (position == 0)
        {
            position = _table.GetFeature(_data, feature);
        }

        var count = FontBinary.UInt16(_data, position + 2);
        if (count > _remaining)
            throw FontErrors.Invalid("the features of a layout table have an unreasonable number of lookups.");

        _remaining -= count;
        return FontBinary.Slice(_data, position + 4L, count * 2L);
    }

    /// <summary>
    /// Gets the lookups of the features of a language system that have a tag, in the order of the lookup list, each one
    /// once. The lookups the table does not have are ignored.
    /// </summary>
    /// <exception cref="InvalidFontException">The table is malformed, or the features name more lookups than a font can need.</exception>
    public int[] GetLookups(int languageSystem, uint tag)
    {
        var lookups = new List<int>();
        _visited?.AsSpan().Clear();
        var count = LayoutTable.GetFeatureCount(_data, languageSystem);
        for (var i = 0; i < count; i++)
        {
            var feature = LayoutTable.GetFeatureIndex(_data, languageSystem, i);
            if (_table.GetFeatureTag(_data, feature) == tag && TryVisit(feature))
            {
                AddLookups(feature, lookups);
            }
        }

        return SortDistinct(lookups);
    }

    /// <summary>
    /// Gets the lookups of all the features of the feature list that have a tag, whatever lists them, in the order of the
    /// lookup list, each one once. The lookups the table does not have are ignored.
    /// </summary>
    /// <exception cref="InvalidFontException">The table is malformed, or the features name more lookups than a font can need.</exception>
    public int[] GetLookups(uint tag)
    {
        var lookups = new List<int>();
        var count = _table.GetFeatureListCount(_data);
        for (var feature = 0; feature < count; feature++)
        {
            if (_table.GetFeatureTag(_data, feature) == tag)
            {
                AddLookups(feature, lookups);
            }
        }

        return SortDistinct(lookups);
    }

    private void AddLookups(int feature, List<int> lookups)
    {
        var lookupCount = _table.GetLookupCount(_data);
        var indexes = ReadLookups(feature);
        for (var i = 0; i < indexes.Length; i += 2)
        {
            var lookup = FontBinary.UInt16(indexes, i);
            if (lookup < lookupCount)
            {
                lookups.Add(lookup);
            }
        }
    }

    private static int[] SortDistinct(List<int> lookups)
    {
        lookups.Sort();
        var count = 0;
        for (var i = 0; i < lookups.Count; i++)
        {
            if (count == 0 || lookups[count - 1] != lookups[i])
            {
                lookups[count++] = lookups[i];
            }
        }

        lookups.RemoveRange(count, lookups.Count - count);
        return [.. lookups];
    }

    /// <summary>Finds the feature table that replaces a feature in the instance, or 0.</summary>
    private int FindReplacement(int feature)
    {
        if (_substitutions == 0)
            return 0;

        var records = FontBinary.Slice(_data, _substitutions + 6L, FontBinary.UInt16(_data, _substitutions + 4) * (long)SubstitutionRecordSize);
        if (_records is null)
        {
            // The records are sorted by the index of the feature they replace, and a search ends at the first record of a
            // higher index: a record that is out of order is never found.
            _records = new int[records.Length / SubstitutionRecordSize];
            var last = -1;
            for (var i = 0; i < records.Length; i += SubstitutionRecordSize)
            {
                var replaced = FontBinary.UInt16(records, i);
                if (replaced > last)
                {
                    _records[_recordCount++] = i;
                    last = replaced;
                }
            }
        }

        var low = 0;
        var high = _recordCount - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var replaced = FontBinary.UInt16(records, _records[middle]);
            if (replaced == feature)
                return FontBinary.AddOffset(_substitutions, FontBinary.Offset32(records, _records[middle] + 2));

            if (replaced < feature)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return 0;
    }
}
