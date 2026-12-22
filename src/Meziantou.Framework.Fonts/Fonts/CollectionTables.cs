namespace Meziantou.Framework.Fonts;

/// <summary>
/// The tables the faces of a font collection have already read: the faces that have the same table share what was read
/// from it.
/// </summary>
/// <remarks>
/// <para>
/// OpenType specification, "Font Collections": the faces of a collection share the tables they have in common. A small
/// file can so declare a thousand faces with the same large tables, or with tables that overlap without being the same.
/// Each table is read once, and the tables and the directories that are read are bounded by twice the length of the file
/// plus <see cref="Slack"/>, as <see cref="SystemFontScanner"/> bounds what it reads: the ones of a collection whose tables
/// do not overlap fit in the file. The time to load the faces and the memory they keep are linear in its length.
/// </para>
/// <para>
/// What is shared is immutable (or caches that depend on nothing else), and depends only on the bytes of the table. The
/// object lives while the faces are created.
/// </para>
/// </remarks>
internal sealed class CollectionTables
{
    private const int Slack = 64 * 1024;

    // The keys come from the file: a tuple hashes them with the random seed of the process
    private readonly Dictionary<(uint Tag, int Offset, int Length), object?> _tables = [];
    private readonly long _maxBytes;
    private long _bytes;

    public CollectionTables(long fileLength)
    {
        _maxBytes = (2 * fileLength) + Slack;
    }

    /// <summary>Gets what a face that has the table at the same place read from it, or reads it.</summary>
    /// <param name="tag">The tag of the table.</param>
    /// <param name="offset">Where the table starts in <paramref name="file"/>.</param>
    /// <param name="length">The length of the table.</param>
    /// <param name="file">The bytes of the collection.</param>
    /// <param name="read">Reads the table. The result, <see langword="null"/> included, depends only on the bytes of the table.</param>
    /// <exception cref="FontResourceLimitException">The faces read more than the collection can hold without overlapping tables.</exception>
    public T? GetOrRead<T>(uint tag, int offset, int length, ReadOnlySpan<byte> file, Func<ReadOnlySpan<byte>, T?> read)
        where T : class
    {
        if (_tables.TryGetValue((tag, offset, length), out var table))
            return (T?)table;

        Charge(length);
        var result = read(file.Slice(offset, length));
        _tables.Add((tag, offset, length), result);
        return result;
    }

    /// <summary>Charges bytes that are read, before they are read.</summary>
    public void Charge(long length)
    {
        _bytes += length;
        if (_bytes > _maxBytes)
            throw new FontResourceLimitException(FontResourceLimitKind.FontBytes, _maxBytes, _bytes);
    }
}
