namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>A file, a directory or a link of a tar archive, as its header, the metadata entries before it and its sparse map describe it.</summary>
internal sealed class TarEntryHeader
{
    public required TarEntryKind Kind { get; init; }

    public required string Name { get; init; }

    /// <summary>Gets the target of a link, or an empty string.</summary>
    public required string LinkName { get; init; }

    public required UnixFileMode Mode { get; init; }

    public required DateTimeOffset? ModificationTime { get; init; }

    public required DateTimeOffset? AccessTime { get; init; }

    public required DateTimeOffset? CreationTime { get; init; }

    /// <summary>Gets the length of the file: the stored content, and the holes of a sparse file.</summary>
    public required long Length { get; init; }

    /// <summary>Gets the length of the content that the archive stores, without the sparse map.</summary>
    public required long StoredLength { get; init; }

    /// <summary>Gets the position of the stored content from the start of the archive.</summary>
    public required long DataOffset { get; init; }

    /// <summary>Gets the segments of a sparse file that the archive stores, or <see langword="null"/> when the file is not sparse.</summary>
    public TarSparseSegment[]? SparseMap { get; init; }

    /// <summary>Gets the content of the file from its stored content.</summary>
    /// <param name="stored">The stored content, that the returned stream owns.</param>
    public Stream CreateContentStream(Stream stored) => SparseMap is null ? stored : new TarSparseStream(stored, SparseMap, Length);
}
