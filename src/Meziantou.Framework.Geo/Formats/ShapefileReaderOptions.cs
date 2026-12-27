using System.Text;

namespace Meziantou.Framework.Geo;

/// <summary>The options of the shapefile reader, <see cref="Shapefile"/>.</summary>
public sealed class ShapefileReaderOptions
{
    // Most software, such as GDAL by default, does not write a .shp or a .dbf file larger than 2 GB
    internal const long DefaultMaxDocumentLength = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets or sets the encoding of the text of the <c>.dbf</c> file, or <see langword="null"/> to get it from the <c>.cpg</c>
    /// file, else from the language driver ID of the <c>.dbf</c> file. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Set it for a file whose encoding is not declared, or declared with a code page that .NET only provides once the
    /// application registers <c>CodePagesEncodingProvider</c>, such as 437, 850 or 1251.
    /// </remarks>
    public Encoding? Encoding { get; set; }

    /// <summary>
    /// Gets or sets a value that indicates whether the coordinates are converted to longitudes and latitudes of WGS 84 from
    /// the coordinate reference system of the <c>.prj</c> file, such as Lambert 93 or UTM. The default is <see langword="false"/>:
    /// the coordinates are those of the file.
    /// </summary>
    /// <remarks>
    /// The <see cref="GeoFeatureCollection.CoordinateReferenceSystem"/> of the features is then <see cref="CoordinateReferenceSystem.Wgs84"/>.
    /// Without a <c>.prj</c> file, the coordinates are not converted. The reader throws a <see cref="FormatException"/>
    /// when the <c>.prj</c> file is not valid, and a <see cref="NotSupportedException"/> when its projection is not supported.
    /// </remarks>
    public bool TransformToWgs84 { get; set; }

    /// <summary>
    /// Gets or sets the largest size of the <c>.shp</c> and <c>.dbf</c> files of a zip archive once decompressed, together,
    /// in bytes, or <see langword="null"/> for no limit. The default is 4,294,967,296 (4 GB), which is enough for two files
    /// of 2 GB, the largest ones that most software writes.
    /// </summary>
    /// <remarks>
    /// The files can be 1,000 times larger than the archive, and the features take as much memory as the files or more: set
    /// a smaller limit for the archives that come from users. The size is checked while the files are decompressed, as the
    /// one that the archive announces can be wrong. The reader throws a <see cref="FormatException"/> when the files are
    /// larger. The limit does not apply to the files that are not in an archive.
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
    } = DefaultMaxDocumentLength;
}
