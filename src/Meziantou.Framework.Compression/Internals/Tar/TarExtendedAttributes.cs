using System.Text;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>The attributes of a PAX extended header (<c>length key=value\n</c> records) that the library uses.</summary>
internal sealed class TarExtendedAttributes
{
    private readonly long _maxMemoryUsage;
    private List<TarSparseSegment>? _sparseSegments;
    private long _sparseOffset = -1;

    private TarExtendedAttributes(long maxMemoryUsage) => _maxMemoryUsage = maxMemoryUsage;

    public string? Path { get; private set; }

    public string? LinkPath { get; private set; }

    public long? Size { get; private set; }

    // The times: null when the attribute is absent, and an empty string when it has no value, which removes the global time
    public string? ModificationTime { get; private set; }

    public string? AccessTime { get; private set; }

    public string? CreationTime { get; private set; }

    /// <summary>Gets the name of a sparse file, whose <see cref="Path"/> is a placeholder in the formats 0.1 and 1.0 of GNU tar.</summary>
    public string? SparseName { get; private set; }

    /// <summary>Gets the length of a sparse file, holes included.</summary>
    public long? SparseLength { get; private set; }

    public string? SparseMajorVersion { get; private set; }

    public string? SparseMinorVersion { get; private set; }

    /// <summary>Gets a value indicating whether the entry is a sparse file whose map is at the start of its content (the format 1.0).</summary>
    public bool HasSparseMapInContent => SparseMajorVersion is "1" && SparseMinorVersion is "0";

    /// <summary>Gets the map of a sparse file, in the formats 0.0 and 0.1, or <see langword="null"/>.</summary>
    public List<TarSparseSegment>? SparseSegments => _sparseSegments;

    /// <param name="data">The content of the extended header.</param>
    /// <param name="maxMemoryUsage">The maximum size of the map of a sparse file.</param>
    public static TarExtendedAttributes Parse(ReadOnlySpan<byte> data, long maxMemoryUsage)
    {
        var attributes = new TarExtendedAttributes(maxMemoryUsage);

        // Some writers pad the records with zeros
        data = data.TrimEnd((byte)0);
        while (!data.IsEmpty)
        {
            // The length counts the whole record: its own digits, the space and the final line feed
            var space = data.IndexOf((byte)' ');
            if (space < 0 || !int.TryParse(data[..space], NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length <= space + 1 || length > data.Length || data[length - 1] is not (byte)'\n')
                throw Invalid();

            var record = data[(space + 1)..(length - 1)];
            var separator = record.IndexOf((byte)'=');
            if (separator < 0)
                throw Invalid();

            attributes.Add(record[..separator], record[(separator + 1)..]);
            data = data[length..];
        }

        return attributes;
    }

    private void Add(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        // An attribute replaces the same one before it, and an empty value removes it
        var text = value.IsEmpty ? null : Encoding.UTF8.GetString(value);
        switch (Encoding.UTF8.GetString(key))
        {
            case "path":
                Path = text;
                break;
            case "linkpath":
                LinkPath = text;
                break;
            case "size":
                Size = ParseLength(text);
                break;
            case "mtime":
                ModificationTime = text ?? "";
                break;
            case "atime":
                AccessTime = text ?? "";
                break;

            // (ctime is the time of the last change of the inode, not the creation time)
            case "LIBARCHIVE.creationtime":
                CreationTime = text ?? "";
                break;
            case "GNU.sparse.name":
                SparseName = text;
                break;
            case "GNU.sparse.size" or "GNU.sparse.realsize":
                SparseLength = ParseLength(text);
                break;
            case "GNU.sparse.major":
                SparseMajorVersion = text;
                break;
            case "GNU.sparse.minor":
                SparseMinorVersion = text;
                break;

            // The format 0.0: a pair of attributes for each segment
            case "GNU.sparse.offset":
                _sparseOffset = ParseLength(text) ?? throw Invalid();
                break;
            case "GNU.sparse.numbytes":
                if (_sparseOffset < 0)
                    throw Invalid();

                TarSparseSegment.Add(_sparseSegments ??= [], new TarSparseSegment(_sparseOffset, ParseLength(text) ?? throw Invalid()), _maxMemoryUsage);
                _sparseOffset = -1;
                break;

            // The format 0.1: the offsets and the lengths of all the segments
            case "GNU.sparse.map":
                _sparseSegments = ParseSparseMap(text, _maxMemoryUsage);
                break;
        }
    }

    private static List<TarSparseSegment> ParseSparseMap(string? map, long maxMemoryUsage)
    {
        var segments = new List<TarSparseSegment>();
        var offset = -1L;
        foreach (var range in map.AsSpan().Split(','))
        {
            var text = map.AsSpan(range);
            if (text.IsEmpty)
                continue;

            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                throw Invalid();

            if (offset < 0)
            {
                offset = value;
            }
            else
            {
                TarSparseSegment.Add(segments, new TarSparseSegment(offset, value), maxMemoryUsage);
                offset = -1;
            }
        }

        return offset < 0 ? segments : throw Invalid();
    }

    private static long? ParseLength(string? text)
    {
        if (text is null)
            return null;

        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid();
    }

    private static InvalidDataException Invalid() => new("The tar archive is corrupted: the extended attributes of an entry are invalid.");
}
