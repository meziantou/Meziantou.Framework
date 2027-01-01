using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>An entry of a tar archive.</summary>
internal sealed class TarEntryAdapter : ArchiveEntry
{
    private readonly TarEntryHeader _header;
    private readonly Func<TarEntryHeader, Stream> _open;

    /// <param name="header">The header of the entry.</param>
    /// <param name="open">Opens the content of an entry that is not empty.</param>
    public TarEntryAdapter(TarEntryHeader header, Func<TarEntryHeader, Stream> open)
    {
        _header = header;
        _open = open;
    }

    public override string FullName => _header.Name;

    public override long Length => _header.Length;

    public override long CompressedLength => _header.StoredLength;

    public override DateTimeOffset? LastWriteTime => _header.ModificationTime;

    public override DateTimeOffset? CreationTime => _header.CreationTime;

    public override DateTimeOffset? LastAccessTime => _header.AccessTime;

    public override bool IsDirectory => _header.Kind is TarEntryKind.Directory;

    public override string? LinkTarget => _header.Kind is TarEntryKind.SymbolicLink ? _header.LinkName : null;

    public override string? HardLinkTarget => _header.Kind is TarEntryKind.HardLink ? _header.LinkName : null;

    public override UnixFileMode? UnixFileMode => _header.Mode;

    public override Stream Open()
    {
        if (IsDirectory)
            throw new InvalidOperationException("The entry is a directory.");

        return _open(_header);
    }
}
