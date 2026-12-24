namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Limits the decompressed bytes that the columns of a row group hold at the same time: each one has a page and a dictionary,
/// and a few kilobytes can be decompressed to 1 GB.
/// </summary>
internal sealed class ParquetPageBudget(long limit)
{
    private long _used;

    /// <summary>Counts bytes before they are decompressed.</summary>
    /// <exception cref="NotSupportedException">The columns hold too many bytes.</exception>
    public void Add(long length)
    {
        if (length > limit - _used)
            throw new NotSupportedException($"The columns of a row group of the Parquet file need more than {limit} bytes of decompressed pages at the same time, which is not supported.");

        _used += length;
    }

    /// <summary>Counts bytes that are not referenced anymore.</summary>
    public void Remove(long length) => _used -= length;
}
