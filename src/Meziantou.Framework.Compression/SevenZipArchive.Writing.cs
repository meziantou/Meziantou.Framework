using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.SevenZip;

namespace Meziantou.Framework.Compression;

public sealed partial class SevenZipArchive
{
    // An update appends to the archive when copying its packed streams costs more than the space the previous headers waste
    private const long MinAppendPackedLength = 1024 * 1024;
    private const int MaxAppendWasteDivisor = 16;

    private SevenZipFolderWriter? _writer;
    private FileStream? _stagingStream;
    private SevenZipEntryWriteStream? _openWriteStream;
    private bool _modified;
    private bool _aborted;
    private bool _closed;

    /// <summary>Whether entries of the archive to update are deleted.</summary>
    private bool _hasDeletedEntries;

    /// <summary>Whether the password of the archive to update changes, so that its encrypted folders are encrypted again.</summary>
    private bool _changesPassword;

    /// <summary>Gets the file to write the archive to when it is opened from a path, or <see langword="null"/> to write to the stream.</summary>
    internal SevenZipFileTarget? FileTarget { get; init; }

    /// <summary>Gets or sets a value indicating whether an update appends to the archive whatever its size (for the tests).</summary>
    internal bool AppendsToSmallArchives { get; set; }

    private void InitializeUpdate(string? password)
    {
        if (_database!.HasUnsupportedProperties)
            throw new NotSupportedException("The 7z archive cannot be updated: it has properties, such as comments, that would be lost.");

        _changesPassword = _writerSettings!.InheritEncryption(_database, password);

        // The archive is rewritten to change its encryption, even when its entries do not change
        _modified = _changesPassword || (_writerSettings.Options.EncryptHeaders && !_database.HasEncryptedHeaders);
    }

    private SevenZipFolderWriter CreateFolderWriter(Stream stream)
    {
        var output = new SevenZipOutputStream(stream);
        SevenZipArchiveFormat.WriteSignaturePlaceholder(output);
        return new SevenZipFolderWriter(output, _writerSettings!);
    }

    /// <summary>
    /// Creates an empty entry. A name that ends with <c>/</c> creates a directory. Write the content of a file with
    /// <see cref="SevenZipArchiveEntry.Open"/>; an entry that is not opened is an empty file.
    /// </summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The new entry, whose last write time is the current time, unless <see cref="SevenZipCompressionOptions.FixedLastWriteTime"/> is set.</returns>
    /// <exception cref="NotSupportedException">The archive is in <see cref="SevenZipArchiveMode.Read"/> mode.</exception>
    /// <exception cref="InvalidOperationException">The archive is aborted.</exception>
    /// <exception cref="IOException">A previous write failed.</exception>
    public SevenZipArchiveEntry CreateEntry(string entryName)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        EnsureCanAddEntries();
        if (entryName.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The name of an entry cannot contain a null character.", nameof(entryName));

        var isDirectory = entryName[^1] is '/';
        var name = isDirectory ? entryName.TrimEnd('/') : entryName;
        if (name.Length is 0)
            throw new ArgumentException("The name of the entry is empty.", nameof(entryName));

        var item = new SevenZipFileItem
        {
            Name = name,
            IsDirectory = isDirectory,
            LastWriteTime = GetLastWriteTime(DateTimeOffset.UtcNow),
            Attributes = isDirectory ? SevenZipConstants.DirectoryAttribute : null,
        };

        var entry = new SevenZipArchiveEntry(this, item, isNew: true);
        _entries.Add(entry);
        OnEntryAdded(entry);
        _modified = true;
        return entry;
    }

    private long? GetLastWriteTime(DateTimeOffset value)
    {
        var options = _writerSettings!.Options;
        return options.StoreLastWriteTime ? SevenZipArchiveFormat.ToFileTime(options.FixedLastWriteTime ?? value) : null;
    }

    private void EnsureCanAddEntries()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Mode is SevenZipArchiveMode.Read)
            throw new NotSupportedException("Entries cannot be created in an archive opened in Read mode.");

        ThrowIfAborted();
        _writer?.ThrowIfUnusable();
    }

    private void ThrowIfAborted()
    {
        if (_aborted)
            throw new InvalidOperationException("The 7z archive is aborted.");
    }

    private void ThrowIfEntryIsOpen()
    {
        if (_openWriteStream is not null)
            throw new InvalidOperationException("Another entry of the archive is being written: dispose its stream before opening another entry.");
    }

    /// <summary>
    /// Creates an entry from a file: its content, its last write time, its attributes and, on Unix, its permissions. The other
    /// times are stored with <see cref="SevenZipCompressionOptions.StoreCreationTime"/> and
    /// <see cref="SevenZipCompressionOptions.StoreLastAccessTime"/>. A symbolic link is stored as a link (its target), as the
    /// <c>-snl</c> switch of 7-Zip.
    /// </summary>
    /// <param name="sourceFileName">The path of the file.</param>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The new entry.</returns>
    /// <remarks>
    /// No entry is added when the file cannot be opened. When the file cannot be read to its end, an archive in
    /// <see cref="SevenZipArchiveMode.Create"/> mode cannot be completed, because it already has a part of the content.
    /// </remarks>
    public SevenZipArchiveEntry CreateEntryFromFile(string sourceFileName, string entryName)
    {
        return GetCompletedResult(CreateEntryFromFileCoreAsync(sourceFileName, entryName, async: false, CancellationToken.None));
    }

    /// <summary>
    /// Creates an entry from a file: its content, its last write time, its attributes and, on Unix, its permissions. The other
    /// times are stored with <see cref="SevenZipCompressionOptions.StoreCreationTime"/> and
    /// <see cref="SevenZipCompressionOptions.StoreLastAccessTime"/>. A symbolic link is stored as a link (its target), as the
    /// <c>-snl</c> switch of 7-Zip.
    /// </summary>
    /// <param name="sourceFileName">The path of the file.</param>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The new entry.</returns>
    /// <remarks>
    /// No entry is added when the file cannot be opened. When the file cannot be read to its end, or when the operation is
    /// canceled, an archive in <see cref="SevenZipArchiveMode.Create"/> mode cannot be completed, because it already has a part
    /// of the content.
    /// </remarks>
    public Task<SevenZipArchiveEntry> CreateEntryFromFileAsync(string sourceFileName, string entryName, CancellationToken cancellationToken = default)
    {
        return CreateEntryFromFileCoreAsync(sourceFileName, entryName, async: true, cancellationToken);
    }

    private async Task<SevenZipArchiveEntry> CreateEntryFromFileCoreAsync(string sourceFileName, string entryName, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceFileName);
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        if (entryName[^1] is '/')
            throw new ArgumentException("The name of the entry of a file cannot end with '/'.", nameof(entryName));

        EnsureCanAddEntries();
        ThrowIfEntryIsOpen();
        cancellationToken.ThrowIfCancellationRequested();

        // The file is opened before the entry is created, so that a missing or a locked file does not add an entry
        var info = new FileInfo(sourceFileName);
        var linkTarget = info.LinkTarget;
        Stream source = linkTarget is not null
            ? new MemoryStream(SevenZipArchiveEntry.EncodeLinkTarget(linkTarget), writable: false)
            : new FileStream(sourceFileName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, useAsync: async);
        try
        {
            var entry = CreateEntry(entryName);
            SevenZipEntryWriteStream? destination = null;
            try
            {
                SetMetadataFromFile(entry, info);
                if (linkTarget is not null)
                {
                    entry.SetLinkTarget(linkTarget);
                }

                destination = entry.OpenForWrite(source.CanSeek ? source.Length : null);
                await CopyAsync(source, destination, async, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiscardEntry(entry, destination, ex);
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

    /// <summary>Removes an entry whose content is not complete.</summary>
    private void DiscardEntry(SevenZipArchiveEntry entry, SevenZipEntryWriteStream? stream, Exception exception)
    {
        if (stream is not { HasContent: true })
        {
            stream?.Discard();
            _entries.Remove(entry);
            OnEntryRemoved(entry);
            return;
        }

        if (Mode is SevenZipArchiveMode.Update && _writer!.IsUsable)
        {
            try
            {
                // The entry is in the temporary file of the new entries: the update does not copy it
                stream.Dispose();
                entry.Delete();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The writer has recorded the failure
                return;
            }
        }

        // The current folder has a part of the content, which cannot be removed
        _writer!.Fail(exception);
        stream.Dispose();
    }

    internal void SetMetadataFromFile(SevenZipArchiveEntry entry, FileSystemInfo info)
    {
        var options = _writerSettings!.Options;
        entry.Item.LastWriteTime = GetLastWriteTime(new DateTimeOffset(info.LastWriteTimeUtc));
        if (options.StoreCreationTime)
        {
            entry.SetCreationTime(new DateTimeOffset(info.CreationTimeUtc));
        }

        if (options.StoreLastAccessTime)
        {
            entry.SetLastAccessTime(new DateTimeOffset(info.LastAccessTimeUtc));
        }

        entry.SetAttributes(info.Attributes & (FileAttributes)0x7FFF & ~FileAttributes.ReparsePoint);
        if (!OperatingSystem.IsWindows())
        {
            entry.SetUnixFileMode(info.UnixFileMode);
        }
    }

    internal void MarkModified()
    {
        _modified = true;
    }

    internal void Remove(SevenZipArchiveEntry entry)
    {
        _entries.Remove(entry);
        OnEntryRemoved(entry);
        _modified = true;
        _hasDeletedEntries |= !entry.IsNew;
    }

    /// <summary>
    /// Abandons the archive: disposing it does not complete it. An archive in <see cref="SevenZipArchiveMode.Create"/> mode is
    /// left without its headers, so it cannot be opened, and an archive in <see cref="SevenZipArchiveMode.Update"/> mode is not
    /// changed. The file of an archive opened from a path is not created nor replaced.
    /// </summary>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/SevenZipFileTests.cs" ref:region="SevenZipArchive_Abort" ref:dedent="true">
    /// using var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Create);
    /// try
    /// {
    ///     archive.CreateEntryFromFile(sourcePath, "file.txt");
    /// }
    /// catch
    /// {
    ///     // Do not replace the previous archive by an incomplete one
    ///     archive.Abort();
    ///     throw;
    /// }
    /// </code>
    /// </example>
    /// <exception cref="NotSupportedException">The archive is in <see cref="SevenZipArchiveMode.Read"/> mode.</exception>
    public void Abort()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Mode is SevenZipArchiveMode.Read)
            throw new NotSupportedException("An archive opened in Read mode cannot be aborted.");

        _aborted = true;
        _writer?.Abort();
    }

    /// <summary>Opens the stream that writes the content of a new entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="expectedLength">The length of the content when it is known.</param>
    internal SevenZipEntryWriteStream OpenWrite(SevenZipArchiveEntry entry, long? expectedLength)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ThrowIfAborted();
        ThrowIfEntryIsOpen();
        if (_writer is null)
        {
            // Update mode: the new entries are compressed to a temporary file, whose folders are copied when the archive is disposed
            _stagingStream = TemporaryFileStream.Create();
            _writer = new SevenZipFolderWriter(new SevenZipOutputStream(_stagingStream), _writerSettings!);
        }

        _writer.ThrowIfUnusable();
        var stream = _writer.OpenEntry(entry.Item, expectedLength);
        stream.Completed = () => _openWriteStream = null;
        _openWriteStream = stream;
        return stream;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            GetCompletedResult(CloseAsync(async: false));
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    protected override async ValueTask DisposeAsyncCore()
    {
        await CloseAsync(async: true).ConfigureAwait(false);
        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    /// <returns>Whether the archive was open.</returns>
    private async Task<bool> CloseAsync(bool async)
    {
        if (_closed)
            return false;

        _closed = true;
        try
        {
            if (Mode is not SevenZipArchiveMode.Read && !_aborted)
            {
                await CompleteAsync(async).ConfigureAwait(false);
            }
        }
        finally
        {
            _writer?.Abandon();
            _cursorSlot.Dispose();
            if (_stagingStream is not null)
            {
                await DisposeStreamAsync(_stagingStream, async).ConfigureAwait(false);
            }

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

        return true;
    }

    private async Task CompleteAsync(bool async)
    {
        _writer?.ThrowFailure();
        if (_openWriteStream is not null)
        {
            await DisposeStreamAsync(_openWriteStream, async).ConfigureAwait(false);
        }

        if (_writer is not null)
        {
            await _writer.CloseFolderAsync(async).ConfigureAwait(false);
        }

        if (Mode is SevenZipArchiveMode.Update)
        {
            if (_modified)
            {
                await UpdateAsync(async).ConfigureAwait(false);
            }

            return;
        }

        PrepareNewItems();
        var files = SevenZipArchiveFormat.OrderFiles(_entries.Select(entry => entry.Item), _writer!.StreamFiles);
        var header = SevenZipArchiveFormat.CreateHeader(_baseOffset, _writer.Folders, files, archiveProperties: []);
        var signatureHeader = await WriteHeaderAsync(_writer.Output, _baseOffset, header, async).ConfigureAwait(false);
        await _writer.Output.OverwriteAsync(_baseOffset, signatureHeader, async).ConfigureAwait(false);
        TruncateAfterArchive(_writer.Output.Position);
        await FlushAsync(_stream, async, flushToDisk: false).ConfigureAwait(false);
        if (FileTarget is { TemporaryFileName: not null })
        {
            await FileTarget.CommitAsync((FileStream)_stream, async).ConfigureAwait(false);
        }
    }

    /// <summary>Removes the rest of the previous content of the stream.</summary>
    private void TruncateAfterArchive(long end)
    {
        if (_stream.Length <= end)
            return;

        try
        {
            _stream.SetLength(end);
        }
        catch (NotSupportedException)
        {
            // The data after the archive is ignored when it is read
        }
    }

    /// <summary>Sets the length of the content of all the entries that will be added to a new archive.</summary>
    internal void SetTotalLength(long value)
    {
        _writer!.TotalLength = value;
    }

    private void PrepareNewItems()
    {
        foreach (var entry in _entries)
        {
            if (entry.IsNew && entry.Item.IsDirectory)
            {
                entry.Item.Attributes = (entry.Item.Attributes ?? 0) | SevenZipConstants.DirectoryAttribute;
            }
        }
    }

    /// <summary>Writes the headers of the archive, and returns the signature header, which locates them.</summary>
    private async ValueTask<byte[]> WriteHeaderAsync(SevenZipOutputStream output, long baseOffset, byte[] header, bool async)
    {
        output.IsDeferred = async;
        var signatureHeader = SevenZipArchiveFormat.WriteHeader(output, baseOffset, _writerSettings!, header);
        output.IsDeferred = false;
        await output.CopyPendingAsync(async, CancellationToken.None).ConfigureAwait(false);
        return signatureHeader;
    }

    private async Task UpdateAsync(bool async)
    {
        PrepareNewItems();
        if (CanAppend())
        {
            await AppendAsync(async).ConfigureAwait(false);
            FileTarget?.SetWritten();
            return;
        }

        if (FileTarget is not null && TryCreateTemporary(FileTarget) is { } temporary)
        {
            await using (new AsyncDisposableStream(temporary, async).ConfigureAwait(false))
            {
                await RewriteAsync(temporary, async).ConfigureAwait(false);
                await FileTarget.CommitAsync(temporary, async).ConfigureAwait(false);
            }

            return;
        }

        await RewriteInPlaceAsync(FileTarget?.File ?? _stream, async).ConfigureAwait(false);
        FileTarget?.SetWritten();
    }

    private static FileStream? TryCreateTemporary(SevenZipFileTarget target)
    {
        try
        {
            return target.CreateTemporary();
        }
        catch (UnauthorizedAccessException)
        {
            // The file can be written, but not its directory
            return null;
        }
    }

    /// <summary>Gets a value indicating whether a folder of the archive can be copied when its entries are all kept.</summary>
    private bool CanCopy(SevenZipFolder folder) => !_changesPassword || !folder.IsEncrypted;

    /// <summary>
    /// Gets a value indicating whether the archive can be updated by adding the new folders and the new headers after its
    /// packed streams: they are all kept, and the previous headers, which stay in the archive, are small and do not disclose
    /// anything that the update removes or encrypts.
    /// </summary>
    private bool CanAppend()
    {
        if (_hasDeletedEntries || (_writerSettings!.Options.EncryptHeaders && !_database!.HasEncryptedHeaders) || !_database!.Folders.TrueForAll(CanCopy))
            return false;

        long packedLength = 0;
        foreach (var folder in _database.Folders)
        {
            packedLength += folder.TotalPackSize;
        }

        var waste = _stream.Length - _baseOffset - packedLength;
        if (_database.Folders.Count is 0 || (!AppendsToSmallArchives && (packedLength < MinAppendPackedLength || waste > packedLength / MaxAppendWasteDivisor)))
            return false;

        // The new folders are only copied: a folder that has a deleted entry is not
        var newItemCount = _entries.Count(entry => entry.IsNew && entry.Item.HasStream);
        return newItemCount == (_writer?.StreamFiles.Count ?? 0);
    }

    /// <summary>
    /// Adds the new folders and the new headers to the archive. The signature header, which is short enough to be written at
    /// once, is only written when the headers it locates and their packed streams are complete and on the disk: a failure
    /// leaves the previous archive. The packed streams of an archive are contiguous, so the new ones replace the previous
    /// headers, which are first written again after them.
    /// </summary>
    private async Task AppendAsync(bool async)
    {
        _cursorSlot.Dispose();
        var length = _stream.Length;
        var newFolders = _writer?.Folders ?? [];
        if (newFolders.Count is 0)
        {
            await AppendHeadersAsync(length, GetHeader(_database!.Folders, [], []), length, async).ConfigureAwait(false);
            return;
        }

        var last = _database!.Folders[^1];
        var packedEnd = last.PackOffsets[^1] + last.PackSizes[^1];
        var newPackedEnd = packedEnd + newFolders.Sum(folder => folder.TotalPackSize);
        var headersEnd = await AppendHeadersAsync(Math.Max(length, newPackedEnd), _database.Header, length, async).ConfigureAwait(false);

        _stream.Position = packedEnd;
        var outputItems = new Dictionary<SevenZipFileItem, SevenZipFileItem>();
        var writer = new SevenZipFolderWriter(new SevenZipOutputStream(_stream), _writerSettings!);
        try
        {
            await WriteFoldersAsync(writer, originalFolders: [], outputItems, async).ConfigureAwait(false);
        }
        finally
        {
            writer.Abandon();
        }

        await AppendHeadersAsync(headersEnd, GetHeader([.. _database.Folders, .. writer.Folders], writer.StreamFiles, outputItems), headersEnd, async).ConfigureAwait(false);

        byte[] GetHeader(List<SevenZipFolder> folders, List<SevenZipFileItem> newStreamFiles, Dictionary<SevenZipFileItem, SevenZipFileItem> items)
        {
            List<SevenZipFileItem> streamFiles = [.. _database!.Files.Where(file => file.HasStream), .. newStreamFiles];
            return SevenZipArchiveFormat.CreateHeader(_baseOffset, folders, SevenZipArchiveFormat.OrderFiles(GetOutputFiles(items), streamFiles), _database.ArchiveProperties);
        }
    }

    /// <summary>Writes headers in an unused part of the stream, then makes them the headers of the archive.</summary>
    /// <param name="position">The position of the headers.</param>
    /// <param name="header">The headers, not encoded.</param>
    /// <param name="previousLength">The length of the stream to restore after a failure.</param>
    /// <param name="async">Whether to use asynchronous I/O.</param>
    /// <returns>The position of the end of the headers.</returns>
    private async Task<long> AppendHeadersAsync(long position, byte[] header, long previousLength, bool async)
    {
        var previousSignatureHeader = new byte[SevenZipConstants.SignatureHeaderSize];
        _stream.Position = _baseOffset;
        if (async)
        {
            await _stream.ReadExactlyAsync(previousSignatureHeader).ConfigureAwait(false);
        }
        else
        {
            _stream.ReadExactly(previousSignatureHeader);
        }

        var isSignatureHeaderWritten = false;
        try
        {
            _stream.Position = position;
            using var output = new SevenZipOutputStream(_stream);
            var signatureHeader = await WriteHeaderAsync(output, _baseOffset, header, async).ConfigureAwait(false);
            await FlushAsync(_stream, async, flushToDisk: true).ConfigureAwait(false);

            isSignatureHeaderWritten = true;
            await output.OverwriteAsync(_baseOffset, signatureHeader, async).ConfigureAwait(false);
            await FlushAsync(_stream, async, flushToDisk: true).ConfigureAwait(false);
            return output.Position;
        }
        catch
        {
            TryRestore(previousLength, isSignatureHeaderWritten ? previousSignatureHeader : null);
            throw;
        }
    }

    /// <summary>Removes the appended headers after a failure. The previous archive can be read even when this fails too.</summary>
    private void TryRestore(long length, byte[]? signatureHeader)
    {
        try
        {
            if (signatureHeader is not null)
            {
                _stream.Position = _baseOffset;
                _stream.Write(signatureHeader);
            }

            _stream.SetLength(length);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The exception of the update is thrown
        }
    }

    /// <summary>Writes the updated archive to a temporary file, then copies it over the archive.</summary>
    private async Task RewriteInPlaceAsync(Stream destination, bool async)
    {
        var temporary = TemporaryFileStream.Create(deleteOnClose: false);
        var keepTemporary = false;
        try
        {
            await RewriteAsync(temporary, async).ConfigureAwait(false);
            await FlushAsync(temporary, async, flushToDisk: false).ConfigureAwait(false);
            ReserveSpace(destination, temporary.Length);
            try
            {
                temporary.Position = 0;
                destination.Position = 0;
                await CopyAsync(temporary, destination, async, CancellationToken.None).ConfigureAwait(false);
                destination.SetLength(temporary.Length);
                await FlushAsync(destination, async, flushToDisk: false).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The archive has a part of the new content: the temporary file is the only complete copy
                keepTemporary = true;
                throw new IOException($"The 7z archive is damaged, because its new content could not be written entirely. The complete updated archive is in the temporary file '{temporary.Name}'.", ex);
            }
        }
        finally
        {
            await DisposeStreamAsync(temporary, async).ConfigureAwait(false);
            if (!keepTemporary)
            {
                File.Delete(temporary.Name);
            }
        }
    }

    /// <summary>Extends a stream before its content is overwritten, so that a full disk is found while the content is intact.</summary>
    private static void ReserveSpace(Stream stream, long length)
    {
        var previousLength = stream.Length;
        if (length <= previousLength)
            return;

        try
        {
            stream.SetLength(length);
        }
        catch (IOException)
        {
            stream.SetLength(previousLength);
            throw;
        }
    }

    /// <summary>Writes the updated archive to an empty file.</summary>
    private async Task RewriteAsync(FileStream temporary, bool async)
    {
        if (_baseOffset > 0)
        {
            // The data before the archive, such as a self-extracting module
            _stream.Position = 0;
            using var prefix = new BoundedReadStream(_stream, 0, _baseOffset);
            await CopyAsync(prefix, temporary, async, CancellationToken.None).ConfigureAwait(false);
        }

        var writer = CreateFolderWriter(temporary);
        try
        {
            var outputItems = new Dictionary<SevenZipFileItem, SevenZipFileItem>();
            await WriteFoldersAsync(writer, _database!.Folders, outputItems, async).ConfigureAwait(false);
            var files = SevenZipArchiveFormat.OrderFiles(GetOutputFiles(outputItems), writer.StreamFiles);
            var header = SevenZipArchiveFormat.CreateHeader(_baseOffset, writer.Folders, files, _database.ArchiveProperties);
            var signatureHeader = await WriteHeaderAsync(writer.Output, _baseOffset, header, async).ConfigureAwait(false);
            await writer.Output.OverwriteAsync(_baseOffset, signatureHeader, async).ConfigureAwait(false);
        }
        finally
        {
            writer.Abandon();
            _cursorSlot.Dispose();
        }
    }

    /// <summary>Copies or recompresses the entries of folders of the archive, then the ones of the folders of the new entries.</summary>
    private async Task WriteFoldersAsync(SevenZipFolderWriter writer, List<SevenZipFolder> originalFolders, Dictionary<SevenZipFileItem, SevenZipFileItem> outputItems, bool async)
    {
        var itemsByFolder = _entries.Where(entry => entry.Item.HasStream).ToLookup(entry => entry.Item.Folder!, entry => entry.Item);
        var sources = new List<(Stream Source, SevenZipFolder Folder, List<SevenZipFileItem> Items, bool IsCopied)>();
        foreach (var folder in originalFolders)
        {
            AddSource(_stream, folder, CanCopy(folder));
        }

        if (_stagingStream is not null)
        {
            foreach (var folder in _writer!.Folders)
            {
                AddSource(_stagingStream, folder, canCopy: true);
            }
        }

        writer.TotalLength = sources.Where(source => !source.IsCopied).Sum(source => source.Items.Sum(item => item.Size));
        foreach (var (source, folder, items, isCopied) in sources)
        {
            if (isCopied)
            {
                await writer.CopyFolderAsync(source, folder, items.ConvertAll(CloneItem), async).ConfigureAwait(false);
                continue;
            }

            foreach (var item in items)
            {
                var content = async
                    ? await OpenContentAsync(source, item, CancellationToken.None).ConfigureAwait(false)
                    : OpenContent(source, item, _cursorSlot);
                await using (new AsyncDisposableStream(content, async).ConfigureAwait(false))
                {
                    var destination = writer.OpenEntry(CloneItem(item), item.Size);
                    await CopyAsync(content, destination, async, CancellationToken.None).ConfigureAwait(false);
                    await DisposeStreamAsync(destination, async).ConfigureAwait(false);
                }
            }
        }

        await writer.CloseFolderAsync(async).ConfigureAwait(false);

        void AddSource(Stream source, SevenZipFolder folder, bool canCopy)
        {
            var items = itemsByFolder[folder].OrderBy(item => item.OffsetInFolder).ToList();
            if (items.Count > 0)
            {
                sources.Add((source, folder, items, canCopy && items.Count == folder.UnpackStreamCount));
            }
        }

        SevenZipFileItem CloneItem(SevenZipFileItem item) => outputItems[item] = item.Clone();
    }

    /// <summary>
    /// Gets the files of the updated archive: the kept files of the archive, with the anti-items that no new entry replaces,
    /// then the new ones.
    /// </summary>
    private IEnumerable<SevenZipFileItem> GetOutputFiles(Dictionary<SevenZipFileItem, SevenZipFileItem> outputItems)
    {
        var kept = _entries.Select(entry => entry.Item).ToHashSet();
        var newNames = _entries.Where(entry => entry.IsNew).Select(entry => entry.Item.Name).ToHashSet(StringComparer.Ordinal);
        return _database!.Files
            .Where(file => file.IsAnti ? !newNames.Contains(file.Name) : kept.Contains(file))
            .Concat(_entries.Where(entry => entry.IsNew).Select(entry => entry.Item))
            .Select(file => outputItems.GetValueOrDefault(file, file));
    }

    private static async ValueTask CopyAsync(Stream source, Stream destination, bool async, CancellationToken cancellationToken)
    {
        if (async)
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            source.CopyTo(destination);
        }
    }

    /// <summary>Flushes a stream. With <paramref name="flushToDisk"/>, what is written next to a file cannot reach the disk before it.</summary>
    private static async ValueTask FlushAsync(Stream stream, bool async, bool flushToDisk)
    {
        if (async)
        {
            await stream.FlushAsync().ConfigureAwait(false);
        }
        else
        {
            stream.Flush();
        }

        if (flushToDisk && stream is FileStream file)
        {
            file.Flush(flushToDisk: true);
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

    /// <summary>Gets the result of a method called with <c>async: false</c>, which completes synchronously.</summary>
    private static T GetCompletedResult<T>(Task<T> task)
    {
        System.Diagnostics.Debug.Assert(task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Disposes a stream synchronously or asynchronously.</summary>
    private readonly struct AsyncDisposableStream(Stream stream, bool async) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => DisposeStreamAsync(stream, async);
    }
}
