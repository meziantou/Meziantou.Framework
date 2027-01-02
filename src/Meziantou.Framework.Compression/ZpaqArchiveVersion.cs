namespace Meziantou.Framework.Compression;

/// <summary>A version of a ZPAQ archive: each update of the archive adds one, and the previous ones stay readable.</summary>
public sealed class ZpaqArchiveVersion
{
    internal ZpaqArchiveVersion(int number, DateTimeOffset date)
    {
        Number = number;
        Date = date;
    }

    /// <summary>Gets the number of the version. The number of the first one is 1.</summary>
    public int Number { get; }

    /// <summary>Gets the date of the version, in UTC.</summary>
    public DateTimeOffset Date { get; }

    /// <summary>Gets the number of bytes that the version adds to the archive.</summary>
    public long CompressedSize { get; internal set; }

    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Number} ({Date:yyyy-MM-dd HH:mm:ss})");
}
