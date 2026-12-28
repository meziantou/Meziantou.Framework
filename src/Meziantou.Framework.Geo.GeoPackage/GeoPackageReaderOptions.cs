namespace Meziantou.Framework.Geo;

/// <summary>The options of the GeoPackage reader, <see cref="GeoPackage"/>.</summary>
public sealed class GeoPackageReaderOptions
{
    internal const int DefaultMaxValueLength = 64 * 1024 * 1024;

    /// <summary>
    /// Gets or sets a box to read only the features whose bounds intersect it, or <see langword="null"/> to read every
    /// feature. A box whose west side is east of its east side crosses the 180th meridian. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// When the table has an R-tree spatial index, only the rows that the index finds are read. Otherwise every row is read,
    /// and the geometries whose stored envelope does not intersect the box are skipped without being decoded. The features
    /// are kept whole: use <see cref="GeoGeometry.Clip(GeoBounds)"/> to cut them to the box.
    /// </remarks>
    public GeoBounds? Bounds { get; set; }

    /// <summary>
    /// Gets or sets the largest size of a value, or of a row, that is read from a file, in bytes. A larger one throws a
    /// <see cref="FormatException"/>. The default is 67,108,864 (64 MB), a geometry of about four million positions. SQLite
    /// does not read more than 1,000,000,000 bytes, whatever this value.
    /// </summary>
    /// <remarks>It protects the application from a small file that computes huge values. It is not used with a connection opened by the application, which has its own limits.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public int MaxValueLength
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = DefaultMaxValueLength;

    /// <summary>
    /// Gets or sets a value indicating whether the feature table can be a view, as GeoPackage allows. When it is
    /// <see langword="false"/>, reading a view, or a virtual table, which can read a view, throws a <see cref="FormatException"/>.
    /// The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>A view is a query that SQLite runs as it is read: the one of a file that is not trusted can run forever, or return any number of rows.</remarks>
    public bool AllowViews { get; set; } = true;
}
