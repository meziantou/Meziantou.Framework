namespace Meziantou.Framework.Geo;

/// <summary>The options of the KMZ reader, <see cref="Kmz"/>.</summary>
public sealed class KmzReaderOptions
{
    /// <summary>
    /// Gets or sets the largest size of the KML document once decompressed, in bytes, or <see langword="null"/> for no
    /// limit. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// The document can be 1,000 times larger than the archive, and it is loaded whole in memory, where it takes several
    /// times its size: set a limit for the files that come from users. The size is checked while the document is
    /// decompressed, as the one that the archive announces can be wrong. The reader throws a <see cref="FormatException"/>
    /// when the document is larger.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long? MaxDocumentLength
    {
        get;
        set
        {
            if (value is { } length)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(length, nameof(value));
            }

            field = value;
        }
    }
}
