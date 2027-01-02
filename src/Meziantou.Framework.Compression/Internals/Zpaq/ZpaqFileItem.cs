namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>A file or a directory of an archive.</summary>
internal sealed class ZpaqFileItem
{
    public required string Name { get; init; }

    /// <summary>Gets the name when it is not valid UTF-8.</summary>
    public byte[]? RawName { get; init; }

    /// <summary>Gets or sets the date of the last write, in UTC, as the decimal digits <c>yyyyMMddHHmmss</c>, or 0.</summary>
    public long Date { get; set; }

    /// <summary>Gets or sets the operating system of the attributes, <c>u</c> or <c>w</c>, then the attributes.</summary>
    public ulong Attributes { get; set; }

    /// <summary>Gets or sets the identifiers of the fragments of the content, in a journaling archive.</summary>
    public uint[] Fragments { get; set; } = [];

    /// <summary>Gets the segments of the content, in a streaming archive.</summary>
    public List<ZpaqSegment>? Segments { get; init; }

    /// <summary>Gets or sets the length of the content, or -1 when it is not known.</summary>
    public long Length { get; set; }

    /// <summary>Gets or sets a value that sorts the files that have the same first fragment.</summary>
    public long Order { get; set; }

    public bool IsDirectory => Name.EndsWith('/', StringComparison.Ordinal);
}
