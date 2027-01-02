using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression;

/// <summary>An entry of a ZPAQ archive: a file or a directory. The format does not store links.</summary>
public sealed class ZpaqArchiveEntry : ArchiveEntry
{
    private const byte UnixAttributes = (byte)'u';
    private const byte WindowsAttributes = (byte)'w';

    internal ZpaqArchiveEntry(ZpaqArchive archive, ZpaqFileItem item)
    {
        Archive = archive;
        Item = item;
    }

    internal ZpaqFileItem Item { get; }

    /// <summary>Gets the archive of the entry.</summary>
    public ZpaqArchive Archive { get; }

    /// <summary>
    /// Gets the path of the entry in the archive, with <c>/</c> separators. The name of a directory ends with <c>/</c>. The
    /// zpaq tool stores the paths as they are on its command line: they can be absolute, such as <c>/home/user/file.txt</c> or
    /// <c>C:/Users/file.txt</c>.
    /// </summary>
    public override string FullName => Item.Name;

    /// <summary>Gets the length of the content of the entry, or -1 when the archive does not store it, or when a part of the content is missing.</summary>
    public override long Length => Item.Length;

    /// <summary>Gets -1: the content of the entries is split into fragments, which are compressed together and which several entries can share.</summary>
    public override long CompressedLength => -1;

    /// <summary>Gets the last time the entry was modified, in UTC with a precision of a second, or <see langword="null"/> when the archive does not store it.</summary>
    public override DateTimeOffset? LastWriteTime => Item.Date is not 0 && ZpaqIndexReader.TryGetDate(Item.Date, out var date) ? date : null;

    /// <inheritdoc/>
    public override bool IsDirectory => Item.IsDirectory;

    /// <summary>Gets a value indicating whether the archive is encrypted with AES-256.</summary>
    public override bool IsEncrypted => Archive.IsEncrypted;

    /// <summary>Gets the Windows attributes of the entry, or <see langword="null"/> for an entry that was not added on Windows.</summary>
    public override FileAttributes? Attributes => (byte)Item.Attributes is WindowsAttributes ? (FileAttributes)(uint)(Item.Attributes >> 8) : null;

    /// <summary>Gets the Unix permissions of the entry, or <see langword="null"/> for an entry that was not added on Unix.</summary>
    public override UnixFileMode? UnixFileMode => (byte)Item.Attributes is UnixAttributes ? (UnixFileMode)((Item.Attributes >> 8) & 0xFFF) : null;

    /// <summary>Opens the content of the entry. The stream checks the SHA-1 of each fragment before it returns its data.</summary>
    /// <returns>A read-only stream of the content of the entry.</returns>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it is an index (<see cref="ZpaqArchive.IsIndex"/>).</exception>
    public override Stream Open() => Archive.OpenEntry(this);
}
