using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression;

/// <content>The modes that write the archive.</content>
public sealed partial class ZpaqArchive
{
    private readonly ZpaqArchiveWriter? _writer;

    // The names of the entries of the previous version that are deleted, with their items
    private readonly Dictionary<string, ZpaqFileItem> _deletedItems = new(StringComparer.Ordinal);
    private ZpaqEntryWriteStream? _openWriteStream;
    private bool _modified;
    private bool _aborted;
    private bool _closed;

    /// <summary>Gets the file the archive is written to, when it is opened from a path.</summary>
    internal ArchiveFileTarget? FileTarget { get; private init; }

    /// <summary>
    /// Adds an entry. <see cref="ZpaqArchiveEntry.Open"/> then opens its content for writing. An entry of the same name is
    /// replaced: a version has one entry for each name.
    /// </summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators. A name that ends with <c>/</c> is a directory.</param>
    /// <returns>The entry. The date of its last write is the one of the version.</returns>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    /// <exception cref="InvalidOperationException">The archive is aborted, or the entry of the same name is being written.</exception>
    /// <exception cref="IOException">A previous write failed.</exception>
    public ZpaqArchiveEntry CreateEntry(string entryName)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        EnsureWritable();
        if (entryName.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The name of an entry cannot contain a null character.", nameof(entryName));

        if (GetEntry(entryName) is { } existing)
        {
            existing.Delete();
        }

        var entry = new ZpaqArchiveEntry(this, new ZpaqFileItem { Name = entryName, Date = _writer!.Date }, isNew: true);
        _entries.Add(entry);
        OnEntryAdded(entry);
        _modified = true;
        return entry;
    }

    /// <summary>Adds a file, with the date of its last write and its attributes. The format does not store links: the content of a link is the one of its target.</summary>
    /// <param name="sourceFileName">The path of the file.</param>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The entry.</returns>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    /// <exception cref="InvalidOperationException">The archive is aborted, or another entry is being written.</exception>
    /// <exception cref="IOException">The file cannot be read, or a previous write failed.</exception>
    public ZpaqArchiveEntry CreateEntryFromFile(string sourceFileName, string entryName)
    {
        return CreateEntryFromFileAsync(async: false, sourceFileName, entryName, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Adds a file, as <see cref="CreateEntryFromFile"/> does.</summary>
    /// <param name="sourceFileName">The path of the file.</param>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The entry.</returns>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    /// <exception cref="InvalidOperationException">The archive is aborted, or another entry is being written.</exception>
    /// <exception cref="IOException">The file cannot be read, or a previous write failed.</exception>
    public Task<ZpaqArchiveEntry> CreateEntryFromFileAsync(string sourceFileName, string entryName, CancellationToken cancellationToken = default)
    {
        return CreateEntryFromFileAsync(async: true, sourceFileName, entryName, cancellationToken).AsTask();
    }

    internal async ValueTask<ZpaqArchiveEntry> CreateEntryFromFileAsync(bool async, string sourceFileName, string entryName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceFileName);
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        if (entryName[^1] is '/')
            throw new ArgumentException("The name of the entry of a file cannot end with '/'.", nameof(entryName));

        EnsureWritable();
        ThrowIfEntryIsOpen();
        cancellationToken.ThrowIfCancellationRequested();

        // The file is opened before the entry is created, so that a missing or a locked file does not add an entry
        var info = ResolveLink(new FileInfo(sourceFileName));
        var source = new FileStream(sourceFileName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, useAsync: async);
        try
        {
            var replaced = GetEntry(entryName);
            var entry = CreateEntry(entryName);
            entry.SetMetadata(info);
            ZpaqEntryWriteStream? destination = null;
            try
            {
                destination = entry.OpenForWrite(source.CanSeek ? source.Length : 0);
                if (async)
                {
                    await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    source.CopyTo(destination);
                }
            }
            catch
            {
                // The fragments that are written are not used
                destination?.Discard();
                Remove(entry);
                if (replaced is not null)
                {
                    Restore(replaced);
                }

                throw;
            }

            await DisposeStreamAsync(destination, async).ConfigureAwait(false);
            return entry;
        }
        finally
        {
            await DisposeStreamAsync(source, async).ConfigureAwait(false);
        }
    }

    /// <summary>Gets the target of a link, whose metadata are the ones of the content.</summary>
    internal static FileSystemInfo ResolveLink(FileSystemInfo info)
    {
        return info.LinkTarget is null ? info : info.ResolveLinkTarget(returnFinalTarget: true) ?? info;
    }

    /// <summary>
    /// Cancels the changes: the version is not added to the archive when it is disposed, and the previous versions do not change.
    /// A new archive is incomplete, and it is deleted when it is opened from a path.
    /// </summary>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZpaqArchiveMode.Read"/> mode.</exception>
    public void Abort()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_writer is null)
            throw new NotSupportedException("An archive opened in Read mode cannot be aborted.");

        _aborted = true;
    }

    internal void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_writer is null)
            throw new NotSupportedException("An archive opened in Read mode cannot be modified.");

        ThrowIfAborted();
        _writer.ThrowIfFailed();
    }

    private void ThrowIfAborted()
    {
        if (_aborted)
            throw new InvalidOperationException("The ZPAQ archive is aborted.");
    }

    private void ThrowIfEntryIsOpen()
    {
        if (_openWriteStream is not null)
            throw new InvalidOperationException("Another entry of the archive is being written: dispose its stream before opening another entry.");
    }

    internal void ThrowIfOpen(ZpaqArchiveEntry entry)
    {
        if (_openWriteStream?.Item == entry.Item)
            throw new InvalidOperationException("The entry is being written: dispose its stream first.");
    }

    internal void MarkModified() => _modified = true;

    internal void Remove(ZpaqArchiveEntry entry)
    {
        _entries.Remove(entry);
        OnEntryRemoved(entry);
        if (!entry.IsNew)
        {
            _deletedItems.TryAdd(entry.FullName, entry.Item);
            _modified = true;
        }
    }

    private void Restore(ZpaqArchiveEntry entry)
    {
        entry.IsDeleted = false;
        _entries.Add(entry);
        OnEntryAdded(entry);
        if (!entry.IsNew)
        {
            _deletedItems.Remove(entry.FullName);
        }
    }

    internal ZpaqEntryWriteStream OpenWrite(ZpaqArchiveEntry entry, long expectedLength)
    {
        EnsureWritable();
        ThrowIfEntryIsOpen();
        _writer!.StartFile(expectedLength);
        _openWriteStream = new ZpaqEntryWriteStream(_writer, entry.Item, () => _openWriteStream = null);
        return _openWriteStream;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CloseAsync(async: false).GetCompletedResult();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    protected override async ValueTask DisposeAsyncCore()
    {
        await CloseAsync(async: true).ConfigureAwait(false);
        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    private async ValueTask CloseAsync(bool async)
    {
        if (_closed)
            return;

        _closed = true;
        try
        {
            if (_writer is not null)
            {
                await CompleteAsync(_writer, async).ConfigureAwait(false);
            }
        }
        finally
        {
            _reader?.Dispose();
            _source?.Dispose();
            _newCipher?.Dispose();
            try
            {
                if (!_leaveOpen)
                {
                    await DisposeStreamAsync(_stream, async).ConfigureAwait(false);
                }
            }
            finally
            {
                FileTarget?.Dispose();
            }
        }
    }

    private async ValueTask CompleteAsync(ZpaqArchiveWriter writer, bool async)
    {
        var isCompleted = false;
        try
        {
            if (_aborted)
                return;

            writer.ThrowIfFailed();
            if (_openWriteStream is not null)
            {
                await DisposeStreamAsync(_openWriteStream, async).ConfigureAwait(false);
            }

            // A new archive has a version, even without entries
            if (_modified || Versions.Count is 0)
            {
                foreach (var entry in _entries)
                {
                    if (entry is { IsNew: true, IsDirectory: false, Item.Fragments.Length: 0 })
                    {
                        // The content is not opened
                        writer.StartFile(expectedLength: 0);
                        (entry.Item.Fragments, _) = await writer.CompleteFileAsync(async, CancellationToken.None).ConfigureAwait(false);
                    }
                }

                var changes = _entries.Where(entry => entry.IsNew || entry.IsModified).Select(entry => entry.Item).ToList();
                foreach (var item in changes)
                {
                    _deletedItems.Remove(item.Name);
                }

                if (changes.Count > 0 || _deletedItems.Count > 0 || Versions.Count is 0)
                {
                    await writer.CompleteAsync(changes, _deletedItems.Values, async).ConfigureAwait(false);
                }
            }

            isCompleted = true;
        }
        finally
        {
            if (!isCompleted)
            {
                await writer.AbortAsync(async).ConfigureAwait(false);
            }
        }

        if (FileTarget is { TemporaryFileName: not null })
        {
            await FileTarget.CommitAsync((FileStream)_stream, async).ConfigureAwait(false);
        }
        else
        {
            FileTarget?.SetWritten();
        }
    }

    private static async ValueTask DisposeStreamAsync(Stream stream, bool async)
    {
        if (async)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            stream.Dispose();
        }
    }
}
