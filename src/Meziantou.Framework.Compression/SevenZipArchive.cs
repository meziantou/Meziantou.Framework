using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.SevenZip;

namespace Meziantou.Framework.Compression;

/// <summary>
/// A 7z archive, read, created or updated as <see cref="System.IO.Compression.ZipArchive"/>. Reading supports every method
/// of 7-Zip but the RAR ones (LZMA, LZMA2, PPMd, BZip2, Deflate, Deflate64, the branch filters, BCJ2, Delta, Swap2, Swap4,
/// AES-256), solid archives, encrypted headers, multi-volume archives and self-extracting archives. Writing supports
/// LZMA2, LZMA, PPMd, BZip2, Deflate, Deflate64 and Copy, the branch filters, BCJ2, Delta, solid folders and AES-256.
/// </summary>
/// <remarks>
/// <para>
/// An archive in <see cref="SevenZipArchiveMode.Create"/> mode streams the content of each entry, as it is written, into the
/// current solid folder: one entry can be written at a time. The headers are written when the archive is disposed. An archive
/// in <see cref="SevenZipArchiveMode.Update"/> mode is updated when it is disposed: the folders whose entries are all kept are
/// not decoded, the kept entries of the other folders are recompressed.
/// </para>
/// <para>
/// When a write fails, the archive cannot be completed: disposing it throws the exception of the write again, and an archive
/// in <see cref="SevenZipArchiveMode.Create"/> mode has no headers. Call <see cref="Abort"/> to not complete an archive after
/// another error, such as a failure of the source of an entry.
/// </para>
/// <para>
/// Reading the entries of a solid folder in order decodes the folder once. Opening an entry before the last one opened in
/// the same folder decodes the folder again from its start.
/// </para>
/// <para>
/// The archive is read from the start of the stream. In <see cref="SevenZipArchiveMode.Read"/> mode, an archive after the
/// executable of a self-extracting archive is found when it starts in the first 8 MiB, as 7-Zip does. A new archive is
/// written from the current position of the stream.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs" ref:region="SevenZipArchive_Create" ref:dedent="true">
/// using var stream = new MemoryStream();
/// using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true))
/// {
///     // Each entry is compressed as it is written, into the current solid folder
///     var entry = archive.CreateEntry("docs/readme.txt");
///     using var writer = new StreamWriter(entry.Open());
///     writer.Write("Hello from 7z");
/// }
///
/// stream.Position = 0;
/// using (var archive = new SevenZipArchive(stream))
/// {
///     Assert.Equal("docs/readme.txt", archive.Entries[0].FullName);
/// }
/// </code>
/// </example>
public sealed partial class SevenZipArchive : Archive
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private long _baseOffset;
    private readonly ArchiveEntryList<SevenZipArchiveEntry> _entries = new();
    private readonly SevenZipDecoderContext _decoderContext;
    private readonly SevenZipWriterSettings? _writerSettings;
    private SevenZipDatabase? _database;
    private readonly SevenZipCursorSlot _cursorSlot = new();
    private SevenZipParallelExtractor? _parallelExtractor;

    /// <summary>Initializes a new instance of the <see cref="SevenZipArchive"/> class that reads an archive.</summary>
    /// <param name="stream">The archive. It must be readable and seekable.</param>
    /// <exception cref="InvalidDataException">The archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    public SevenZipArchive(Stream stream)
        : this(stream, SevenZipArchiveMode.Read, leaveOpen: false, readerOptions: null, compressionOptions: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="SevenZipArchive"/> class.</summary>
    /// <param name="stream">The archive. It must be seekable, readable to read or update an archive, and writable to create or update one.</param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <exception cref="InvalidDataException">The archive is corrupted.</exception>
    public SevenZipArchive(Stream stream, SevenZipArchiveMode mode, bool leaveOpen = false)
        : this(stream, mode, leaveOpen, readerOptions: null, compressionOptions: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="SevenZipArchive"/> class.</summary>
    /// <param name="stream">The archive. It must be seekable, readable to read or update an archive, and writable to create or update one.</param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <param name="readerOptions">
    /// The options to read the archive: its password, the volumes of a multi-volume archive (<see cref="ArchiveReaderOptions.VolumeResolver"/>),
    /// and the memory the decoders may allocate.
    /// </param>
    /// <param name="compressionOptions">
    /// The options to write the archive: the method, the level, the password, ... In <see cref="SevenZipArchiveMode.Update"/>
    /// mode, they apply to the new entries, to the recompressed folders, and to the headers. An encrypted archive stays
    /// encrypted when they have no password (see <see cref="SevenZipCompressionOptions.Password"/>).
    /// </param>
    /// <exception cref="InvalidDataException">The archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">
    /// The archive uses a feature that is not supported, or it is opened in <see cref="SevenZipArchiveMode.Update"/> mode and it
    /// is a self-extracting archive, or has data that an update would lose, such as comments. The compression options use
    /// <see cref="SevenZipCompressionMethod.Zstandard"/>, which this version of .NET, or this platform, cannot write.
    /// </exception>
    /// <exception cref="ArgumentException">The compression options are not valid.</exception>
    public SevenZipArchive(Stream stream, SevenZipArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, SevenZipCompressionOptions? compressionOptions)
        : this(stream, mode, leaveOpen, readerOptions, compressionOptions, fileTarget: null)
    {
        InitializeAsync(readerOptions?.Password, async: false, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Sets the fields of the archive, without reading or writing it (<see cref="InitializeAsync"/>).</summary>
    private SevenZipArchive(Stream stream, SevenZipArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, SevenZipCompressionOptions? compressionOptions, ArchiveFileTarget? fileTarget)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (mode is not (SevenZipArchiveMode.Read or SevenZipArchiveMode.Create or SevenZipArchiveMode.Update))
            throw new ArgumentOutOfRangeException(nameof(mode));

        if (!stream.CanSeek)
            throw new ArgumentException("The stream must be seekable.", nameof(stream));

        if (mode is not SevenZipArchiveMode.Create && !stream.CanRead)
            throw new ArgumentException("The stream must be readable.", nameof(stream));

        if (mode is not SevenZipArchiveMode.Read && !stream.CanWrite)
            throw new ArgumentException("The stream must be writable.", nameof(stream));

        Mode = mode;
        FileTarget = fileTarget;
        _leaveOpen = leaveOpen;
        _decoderContext = new SevenZipDecoderContext(readerOptions ?? new ArchiveReaderOptions());
        if (mode is SevenZipArchiveMode.Read && readerOptions?.VolumeResolver is { } resolver)
        {
            stream = new ConcatenatedStream(stream, resolver, leaveFirstOpen: leaveOpen);
            _leaveOpen = false;
        }

        _stream = stream;
        try
        {
            if (mode is not SevenZipArchiveMode.Read)
            {
                _writerSettings = new SevenZipWriterSettings(compressionOptions ?? new SevenZipCompressionOptions());
            }
        }
        catch
        {
            if (!_leaveOpen)
            {
                stream.Dispose();
            }

            throw;
        }
    }

    /// <summary>Opens an archive, and reads its headers asynchronously: the synchronous methods of the stream that read it are not used.</summary>
    /// <param name="stream">The archive. It must be seekable, readable to read or update an archive, and writable to create or update one.</param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <param name="readerOptions">The options to read the archive, or <see langword="null"/> for the default options.</param>
    /// <param name="compressionOptions">The options to write the archive, or <see langword="null"/> for the default options.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive. Dispose it with <see cref="Archive.DisposeAsync"/> to write it asynchronously.</returns>
    /// <exception cref="InvalidDataException">The archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">
    /// The archive uses a feature that is not supported, or it is opened in <see cref="SevenZipArchiveMode.Update"/> mode and it
    /// is a self-extracting archive, or has data that an update would lose, such as comments. The compression options use
    /// <see cref="SevenZipCompressionMethod.Zstandard"/>, which this version of .NET, or this platform, cannot write.
    /// </exception>
    /// <exception cref="ArgumentException">The stream does not support the operations of the mode, or the compression options are not valid.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs" ref:region="SevenZipArchive_CreateAsync" ref:dedent="true">
    /// // The stream may refuse synchronous reads and writes
    /// await using (var archive = await SevenZipArchive.CreateAsync(stream, SevenZipArchiveMode.Create, leaveOpen: true, cancellationToken: cancellationToken))
    /// {
    ///     await using var content = archive.CreateEntry("hello.txt").Open();
    ///     await content.WriteAsync("Hello from 7z"u8.ToArray(), cancellationToken);
    /// }
    ///
    /// await using (var archive = await SevenZipArchive.CreateAsync(stream, leaveOpen: true, cancellationToken: cancellationToken))
    /// {
    ///     using var reader = new StreamReader(await archive.GetEntry("hello.txt")!.OpenAsync(cancellationToken));
    ///     Assert.Equal("Hello from 7z", await reader.ReadToEndAsync(cancellationToken));
    /// }
    /// </code>
    /// </example>
    public static Task<SevenZipArchive> CreateAsync(Stream stream, SevenZipArchiveMode mode = SevenZipArchiveMode.Read, bool leaveOpen = false, ArchiveReaderOptions? readerOptions = null, SevenZipCompressionOptions? compressionOptions = null, CancellationToken cancellationToken = default)
    {
        return CreateAsync(async: true, stream, mode, leaveOpen, readerOptions, compressionOptions, fileTarget: null, cancellationToken).AsTask();
    }

    internal static async ValueTask<SevenZipArchive> CreateAsync(bool async, Stream stream, SevenZipArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, SevenZipCompressionOptions? compressionOptions, ArchiveFileTarget? fileTarget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var archive = new SevenZipArchive(stream, mode, leaveOpen, readerOptions, compressionOptions, fileTarget);
        await archive.InitializeAsync(readerOptions?.Password, async, cancellationToken).ConfigureAwait(false);
        return archive;
    }

    private async ValueTask InitializeAsync(string? password, bool async, CancellationToken cancellationToken)
    {
        try
        {
            if (Mode is SevenZipArchiveMode.Create)
            {
                _baseOffset = _stream.Position;
                _writer = CreateFolderWriter(_stream);
                return;
            }

            _database = await SevenZipArchiveFormat.ReadDatabaseAsync(_stream, _decoderContext, allowStub: Mode is SevenZipArchiveMode.Read, async, cancellationToken).ConfigureAwait(false);
            foreach (var item in _database.Files)
            {
                if (item.IsAnti)
                    continue;

                if (item.HasStream)
                {
                    item.Folder = _database.Folders[item.FolderIndex];
                }

                _entries.Add(new SevenZipArchiveEntry(this, item, isNew: false));
            }

            if (Mode is SevenZipArchiveMode.Update)
            {
                InitializeUpdate(password);
            }
            else
            {
                // Only an update needs them
                _database.Header = [];
            }
        }
        catch
        {
            if (!_leaveOpen)
            {
                await _stream.DisposeAsync(async).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>Gets the mode of the archive.</summary>
    public SevenZipArchiveMode Mode { get; }

    /// <inheritdoc/>
    public override ArchiveFormat Format => ArchiveFormat.SevenZip;

    /// <summary>Gets the entries of the archive, in the order of the archive. The anti-items of 7-Zip (deletion markers) are not listed.</summary>
    public new IReadOnlyList<SevenZipArchiveEntry> Entries
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return _entries;
        }
    }

    internal SevenZipWriterSettings? WriterSettings => _writerSettings;

    /// <summary>Gets the entry whose full name is <paramref name="entryName"/> (an ordinal comparison), or <see langword="null"/> when there is none.</summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators. The name of a directory ends with <c>/</c>.</param>
    /// <returns>The first entry whose <see cref="SevenZipArchiveEntry.FullName"/> is <paramref name="entryName"/>, or <see langword="null"/>.</returns>
    public new SevenZipArchiveEntry? GetEntry(string entryName) => (SevenZipArchiveEntry?)base.GetEntry(entryName);

    /// <summary>Opens the content of an entry of the archive (not a new one).</summary>
    internal Stream OpenRead(SevenZipArchiveEntry entry)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var item = entry.Item;
        if (!item.HasStream)
            return new MemoryStream([], writable: false);

        var slot = GetSlot(item);
        return OpenKeptContent(slot, item) ?? OpenContent(_stream, item, slot);
    }

    /// <summary>Opens the content of an entry of the archive (not a new one). The entries before it in its folder are decoded asynchronously.</summary>
    internal async Task<Stream> OpenReadAsync(SevenZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var item = entry.Item;
        if (!item.HasStream)
            return new MemoryStream([], writable: false);

        return OpenKeptContent(_cursorSlot, item) ?? await OpenContentAsync(_stream, item, cancellationToken).ConfigureAwait(false);
    }

    private SevenZipCursorSlot GetSlot(SevenZipFileItem item) => _parallelExtractor?.GetSlot(item.Folder!) ?? _cursorSlot;

    /// <summary>Keeps the content of an item that was read, until another one is kept, so that opening the item does not decode its folder again.</summary>
    internal void KeepContent(SevenZipFileItem item, byte[] content)
    {
        var slot = GetSlot(item);
        slot.ContentItem = item;
        slot.Content = content;
    }

    /// <summary>Opens the content kept by <see cref="KeepContent"/>. Its checksum is verified, as the one of the content that is decoded.</summary>
    private static ChecksumVerifyingStream? OpenKeptContent(SevenZipCursorSlot slot, SevenZipFileItem item)
    {
        if (slot.ContentItem != item)
            return null;

        return new ChecksumVerifyingStream(new MemoryStream(slot.Content!, writable: false), item.Size, item.Crc, item.Folder!.IsEncrypted);
    }

    private async Task<ChecksumVerifyingStream> OpenContentAsync(Stream source, SevenZipFileItem item, CancellationToken cancellationToken)
    {
        var cursor = GetCursor(_cursorSlot, source, item, out var ownsCursor);
        try
        {
            await cursor.SkipToAsync(item.OffsetInFolder, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DisposeFailedCursor(_cursorSlot, cursor, item.Folder!, ex);
            throw;
        }

        return CreateContentStream(cursor, item, ownsCursor);
    }

    /// <summary>
    /// Gets the decoder of the folder of an item, at the offset of the item or before it: the one of the slot when it can be
    /// used, or a new one. The properties of the coders are not encrypted, so an error does not come from the password.
    /// </summary>
    private SevenZipFolderCursor GetCursor(SevenZipCursorSlot slot, Stream source, SevenZipFileItem item, out bool ownsCursor)
    {
        var folder = item.Folder!;
        if (slot.Cursor is { InUse: true })
        {
            // Another entry of the archive is being read: this one gets its own decoder
            ownsCursor = true;
            return new SevenZipFolderCursor(source, folder, _decoderContext, slot.SourceLock, memoryPool: null, slot.MaxDictionaryMemory, slot.CancellationToken);
        }

        ownsCursor = false;
        if (slot.Cursor is not { } cursor || cursor.Folder != folder || cursor.Source != source || cursor.Position > item.OffsetInFolder)
        {
            slot.Dispose();
            cursor = new SevenZipFolderCursor(source, folder, _decoderContext, slot.SourceLock, slot.PpmdMemoryPool, slot.MaxDictionaryMemory, slot.CancellationToken);
            slot.Cursor = cursor;
        }

        cursor.InUse = true;
        return cursor;
    }

    private static void DisposeFailedCursor(SevenZipCursorSlot slot, SevenZipFolderCursor cursor, SevenZipFolder folder, Exception exception)
    {
        cursor.Dispose();
        if (slot.Cursor == cursor)
        {
            slot.Cursor = null;
        }

        if (exception is InvalidDataException invalidDataException && folder.IsEncrypted)
            throw SevenZipEntryReadStream.CreateInvalidContentException(invalidDataException);
    }

    private protected override bool TryExtractInParallel(ArchiveExtractor extractor, ArchiveExtractionOptions options, CancellationToken cancellationToken)
    {
        // The names that EntryPathSelector returns are not known before the extraction: two entries could write the same file
        if (Mode is not SevenZipArchiveMode.Read || options.EntryPathSelector is not null)
            return false;

        return TryExtractInParallel(extractor, options.MaxDegreeOfParallelism, cancellationToken);
    }

    internal bool TryExtractInParallel(ArchiveExtractor extractor, int maxDegreeOfParallelism, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!SevenZipParallelExtractor.TryCreate(_entries, maxDegreeOfParallelism, _decoderContext.MaxMemoryUsage, out var parallelExtractor))
            return false;

        // The memory of the decoder of the last entry opened would be added to the one of the threads
        if (_cursorSlot.Cursor is { InUse: false })
        {
            _cursorSlot.Dispose();
            _cursorSlot.PpmdMemoryPool.Clear();
        }

        _parallelExtractor = parallelExtractor;
        try
        {
            parallelExtractor.Extract(extractor, cancellationToken);
            return true;
        }
        finally
        {
            _parallelExtractor = null;
        }
    }

    private ChecksumVerifyingStream OpenContent(Stream source, SevenZipFileItem item, SevenZipCursorSlot slot)
    {
        var cursor = GetCursor(slot, source, item, out var ownsCursor);
        try
        {
            cursor.SkipTo(item.OffsetInFolder);
        }
        catch (Exception ex)
        {
            DisposeFailedCursor(slot, cursor, item.Folder!, ex);
            throw;
        }

        return CreateContentStream(cursor, item, ownsCursor);
    }

    private static ChecksumVerifyingStream CreateContentStream(SevenZipFolderCursor cursor, SevenZipFileItem item, bool ownsCursor)
    {
        var encrypted = item.Folder!.IsEncrypted;
        return new ChecksumVerifyingStream(new SevenZipEntryReadStream(cursor, item.Size, ownsCursor, encrypted), item.Size, item.Crc, encrypted);
    }

    private protected override IReadOnlyList<ArchiveEntry> GetEntries() => Entries;
}
