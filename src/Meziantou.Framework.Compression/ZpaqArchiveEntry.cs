using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression;

/// <summary>An entry of a ZPAQ archive: a file or a directory. The format does not store links.</summary>
public sealed class ZpaqArchiveEntry : ArchiveEntry
{
    private const byte UnixAttributes = (byte)'u';
    private const byte WindowsAttributes = (byte)'w';
    private const uint UnixRegularFile = 0x8000;
    private const uint UnixDirectory = 0x4000;

    private bool _isOpened;

    internal ZpaqArchiveEntry(ZpaqArchive archive, ZpaqFileItem item, bool isNew)
    {
        Archive = archive;
        Item = item;
        IsNew = isNew;
    }

    internal ZpaqFileItem Item { get; }

    /// <summary>Gets a value indicating whether the entry is added to the version that is written.</summary>
    internal bool IsNew { get; }

    /// <summary>Gets a value indicating whether the metadata of an entry of the previous version are changed.</summary>
    internal bool IsModified { get; private set; }

    internal bool IsDeleted { get; set; }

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

    /// <summary>
    /// Opens the content of the entry: a read-only stream for an entry of the archive, or a write-only stream for a new entry
    /// (once). The read stream checks the SHA-1 of each fragment before it returns its data.
    /// </summary>
    /// <returns>The content of the entry.</returns>
    /// <exception cref="InvalidOperationException">The entry is deleted, it is a new directory, or another new entry is being written.</exception>
    /// <exception cref="IOException">The new entry is already opened.</exception>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it is an index (<see cref="ZpaqArchive.IsIndex"/>).</exception>
    public override Stream Open()
    {
        ThrowIfDeleted();
        return IsNew ? OpenForWrite(expectedLength: 0) : Archive.OpenEntry(this);
    }

    /// <summary>Opens the content of a new entry.</summary>
    /// <param name="expectedLength">The length of the content, or 0 when it is not known.</param>
    internal ZpaqEntryWriteStream OpenForWrite(long expectedLength)
    {
        if (IsDirectory)
            throw new InvalidOperationException("The entry is a directory: it has no content.");

        if (_isOpened)
            throw new IOException("A new entry can be opened only once.");

        var stream = Archive.OpenWrite(this, expectedLength);
        _isOpened = true;
        return stream;
    }

    /// <summary>
    /// Deletes the entry from the version that is written. The previous versions still have it: its content stays in the archive.
    /// </summary>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    /// <exception cref="InvalidOperationException">The entry is already deleted, or it is being written.</exception>
    public void Delete()
    {
        EnsureWritable();
        Archive.ThrowIfOpen(this);
        IsDeleted = true;
        Archive.Remove(this);
    }

    /// <summary>Sets the last time the entry was modified. The archive stores it with a precision of a second.</summary>
    /// <param name="value">The time.</param>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    public void SetLastWriteTime(DateTimeOffset value)
    {
        EnsureWritable();
        Item.Date = ZpaqArchiveWriter.ToDate(value);
        MarkModified();
    }

    /// <summary>Sets the Windows attributes of the entry. They replace the Unix permissions: the archive stores one of them.</summary>
    /// <param name="value">The attributes, or <see langword="null"/> to not store them.</param>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    public void SetAttributes(FileAttributes? value)
    {
        EnsureWritable();
        Item.Attributes = value is { } attributes ? WindowsAttributes | ((ulong)(uint)attributes << 8) : 0;
        MarkModified();
    }

    /// <summary>Sets the Unix permissions of the entry. They replace the Windows attributes: the archive stores one of them.</summary>
    /// <param name="value">The permissions, or <see langword="null"/> to not store them.</param>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    public void SetUnixFileMode(UnixFileMode? value)
    {
        EnsureWritable();
        Item.Attributes = value is { } mode ? GetUnixAttributes(mode) : 0;
        MarkModified();
    }

    /// <summary>Sets the date and the attributes of a file or of a directory, when they are different.</summary>
    internal void SetMetadata(FileSystemInfo info)
    {
        var date = ZpaqArchiveWriter.ToDate(new DateTimeOffset(info.LastWriteTimeUtc));
        var attributes = OperatingSystem.IsWindows() ? WindowsAttributes | ((ulong)(uint)info.Attributes << 8) : GetUnixAttributes(info.UnixFileMode);
        if (date == Item.Date && attributes == Item.Attributes)
            return;

        Item.Date = date;
        Item.Attributes = attributes;
        MarkModified();
    }

    private ulong GetUnixAttributes(UnixFileMode mode)
    {
        return UnixAttributes | ((ulong)((IsDirectory ? UnixDirectory : UnixRegularFile) | ((uint)mode & 0xFFF)) << 8);
    }

    private void MarkModified()
    {
        IsModified = true;
        Archive.MarkModified();
    }

    private void EnsureWritable()
    {
        ThrowIfDeleted();
        Archive.EnsureWritable();
    }

    private void ThrowIfDeleted()
    {
        if (IsDeleted)
            throw new InvalidOperationException("The entry is deleted.");
    }
}
