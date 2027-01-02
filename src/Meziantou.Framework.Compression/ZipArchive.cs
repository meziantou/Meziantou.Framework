using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Zip;

namespace Meziantou.Framework.Compression;

/// <summary>
/// A zip archive, read, created or updated as <see cref="System.IO.Compression.ZipArchive"/>, with the compression methods
/// and the encryptions that it does not support. In <see cref="ZipArchiveMode.Read"/> mode, the entries are read from the
/// central directory when the archive is opened, and their content can be read in any order.
/// </summary>
/// <remarks>
/// <para>
/// Reading supports the compression methods of <see cref="ZipCompressionMethod"/> that are not marked as not supported, the
/// traditional PKWARE encryption (ZipCrypto) and the WinZip AES encryption, zip64 archives, archives with data prepended
/// (self-extracting archives), and split archives: the Info-ZIP <c>.z01</c>, <c>.z02</c>, ..., <c>.zip</c> volumes and the
/// <c>.zip.001</c>, <c>.zip.002</c>, ... parts of 7-Zip.
/// </para>
/// <para>
/// Writing supports the Stored, Deflate, BZip2, LZMA, PPMd, XZ and Zstandard (on .NET 11) methods, the WinZip AES (128, 192
/// and 256 bits) and ZipCrypto encryptions, and zip64. In <see cref="ZipArchiveMode.Create"/> mode, the stream does not need to
/// be seekable: each entry is written when its content is written, one entry at a time. On a seekable stream, the local
/// header of an entry is rewritten with its sizes once its content is written; otherwise, a data descriptor follows the
/// content. The central directory is written when the archive is disposed. In <see cref="ZipArchiveMode.Update"/> mode, the
/// archive is rewritten when it is disposed, if it is modified: the existing entries are copied without being decoded (their
/// password is not needed), and the new entries are written to a temporary file until then. An archive opened with
/// <see cref="ZipFile"/> is replaced at once by the new one; on a stream, the new archive is copied over the previous one.
/// </para>
/// <para>
/// When a write fails, the next ones throw the same exception, and the archive is not completed: it has no central
/// directory, and disposing it does not throw. In <see cref="ZipArchiveMode.Update"/> mode, the archive is not modified.
/// Call <see cref="Abort"/> to abandon the archive for another reason: otherwise, disposing it completes it.
/// </para>
/// <para>
/// An archive whose entries overlap in the file is rejected with an <see cref="InvalidDataException"/> when it is opened, or
/// when the content of an entry is opened or copied, if only its local header shows it.
/// </para>
/// <para>
/// The names that are not marked as UTF-8 (general purpose flag bit 11) nor have an Info-ZIP Unicode path extra field are
/// decoded with <see cref="ArchiveReaderOptions.EntryNameEncoding"/>, or with the code page 437 when it is <see langword="null"/>.
/// The backslashes of the names of the entries created on MS-DOS or Windows are replaced with <c>/</c>. The names and the
/// comments written are ASCII, or UTF-8 with the flag bit 11. A password is encoded in UTF-8.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs" ref:region="ZipArchive_Create" ref:dedent="true">
/// using var stream = new MemoryStream();
/// using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
/// {
///     // One entry is written at a time; the stream does not need to be seekable
///     var entry = archive.CreateEntry("docs/readme.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Lzma });
///     using var writer = new StreamWriter(entry.Open());
///     writer.Write("Hello from zip");
/// }
///
/// stream.Position = 0;
/// using (var archive = new ZipArchive(stream))
/// {
///     var entry = archive.GetEntry("docs/readme.txt")!;
///     Assert.Equal(ZipCompressionMethod.Lzma, entry.CompressionMethod);
///     using var reader = new StreamReader(entry.Open());
///     Assert.Equal("Hello from zip", reader.ReadToEnd());
/// }
/// </code>
/// </example>
public sealed class ZipArchive : Archive
{
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const uint Zip64EndOfCentralDirectorySignature = 0x06064B50;
    private const uint Zip64LocatorSignature = 0x07064B50;
    private const uint ArchiveExtraDataSignature = 0x08064B50;
    private const int EndOfCentralDirectoryLength = 22;
    private const int Zip64LocatorLength = 20;
    private const int Zip64EndOfCentralDirectoryLength = 56;

    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly ArchiveReaderOptions _options;
    private readonly ZipCompressionOptions _compressionOptions;
    private readonly ArchiveEntryList<ZipArchiveEntry> _entries = new();
    private readonly List<ZipArchiveEntry> _originalEntries = [];
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "It is _stream, which is disposed")]
    private readonly ConcatenatedStream? _volumes;
    private ZipWriter? _writer;
    private Stream? _stagingStream;
    private string? _comment = "";

    // The bytes of the comment of the archive, until it is changed
    private byte[]? _originalComment;

    private bool _modified;
    private bool _aborted;
    private bool _closed;

    /// <summary>Initializes a new instance of the <see cref="ZipArchive"/> class that reads an archive.</summary>
    /// <param name="stream">The archive. It must be readable and seekable.</param>
    /// <exception cref="ArgumentException">The stream is not readable or not seekable.</exception>
    /// <exception cref="InvalidDataException">The stream is not a zip archive, or the archive is corrupted.</exception>
    /// <exception cref="NotSupportedException">The central directory of the archive is encrypted.</exception>
    public ZipArchive(Stream stream)
        : this(stream, ZipArchiveMode.Read, leaveOpen: false, readerOptions: null, compressionOptions: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ZipArchive"/> class.</summary>
    /// <param name="stream">
    /// The archive: readable and seekable to read it, writable to create it, and readable, writable and seekable to update it.
    /// </param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <exception cref="ArgumentException">The stream does not support the operations of the mode.</exception>
    /// <exception cref="InvalidDataException">The stream is not a zip archive, or the archive is corrupted.</exception>
    /// <exception cref="NotSupportedException">The central directory of the archive is encrypted.</exception>
    public ZipArchive(Stream stream, ZipArchiveMode mode, bool leaveOpen = false)
        : this(stream, mode, leaveOpen, readerOptions: null, compressionOptions: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ZipArchive"/> class.</summary>
    /// <param name="stream">
    /// The archive: readable and seekable to read it, writable to create it, and readable, writable and seekable to update it.
    /// To read a split archive, it is the first volume (the <c>.z01</c> file of an Info-ZIP split archive, the <c>.zip.001</c>
    /// file of 7-Zip), and <see cref="ArchiveReaderOptions.VolumeResolver"/> returns the next ones (the <c>.zip</c> file is the
    /// last volume of an Info-ZIP split archive).
    /// </param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <param name="readerOptions">The options to read the archive, or <see langword="null"/> for the default options.</param>
    /// <param name="compressionOptions">The options of the new entries, or <see langword="null"/> for the default options.</param>
    /// <exception cref="ArgumentException">The stream does not support the operations of the mode.</exception>
    /// <exception cref="InvalidDataException">The stream is not a zip archive, or the archive is corrupted.</exception>
    /// <exception cref="NotSupportedException">The central directory of the archive is encrypted.</exception>
    public ZipArchive(Stream stream, ZipArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, ZipCompressionOptions? compressionOptions)
        : this(stream, mode, leaveOpen, readerOptions, compressionOptions, mode is ZipArchiveMode.Read ? readerOptions?.VolumeResolver : null, fileTarget: null)
    {
        InitializeAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Sets the fields of the archive, without reading it (<see cref="InitializeAsync"/>).</summary>
    private ZipArchive(Stream stream, ZipArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, ZipCompressionOptions? compressionOptions, Func<int, Stream?>? volumeResolver, ArchiveFileTarget? fileTarget)
    {
        ArgumentNullException.ThrowIfNull(stream);
        switch (mode)
        {
            case ZipArchiveMode.Read:
                if (!stream.CanRead || !stream.CanSeek)
                    throw new ArgumentException("The stream must be readable and seekable. Use a forward-only reader for a stream that is not seekable.", nameof(stream));

                break;

            case ZipArchiveMode.Create:
                if (!stream.CanWrite)
                    throw new ArgumentException("The stream must be writable.", nameof(stream));

                break;

            case ZipArchiveMode.Update:
                if (!stream.CanRead || !stream.CanWrite || !stream.CanSeek)
                    throw new ArgumentException("The stream must be readable, writable and seekable.", nameof(stream));

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (mode is not ZipArchiveMode.Read)
        {
            ZipCompressionOptions.Validate(compressionOptions);
        }

        Mode = mode;
        FileTarget = fileTarget;
        _options = readerOptions ?? new ArchiveReaderOptions();
        _compressionOptions = compressionOptions?.Clone() ?? new ZipCompressionOptions();
        if (volumeResolver is not null)
        {
            _volumes = new ConcatenatedStream(stream, volumeResolver, leaveFirstOpen: leaveOpen);
            _stream = _volumes;
            _ownsStream = true;
        }
        else
        {
            _stream = stream;
            _ownsStream = !leaveOpen;
        }
    }

    /// <summary>Opens an archive, and reads its central directory asynchronously: the synchronous methods of the stream that read it are not used.</summary>
    /// <param name="stream">
    /// The archive: readable and seekable to read it, writable to create it, and readable, writable and seekable to update it.
    /// See <see cref="ZipArchive(Stream, ZipArchiveMode, bool, ArchiveReaderOptions, ZipCompressionOptions)"/> for the split archives.
    /// </param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <param name="readerOptions">The options to read the archive, or <see langword="null"/> for the default options.</param>
    /// <param name="compressionOptions">The options of the new entries, or <see langword="null"/> for the default options.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive. Dispose it with <see cref="Archive.DisposeAsync"/> to write it asynchronously.</returns>
    /// <exception cref="ArgumentException">The stream does not support the operations of the mode, or the password of the new entries is empty.</exception>
    /// <exception cref="InvalidDataException">The stream is not a zip archive, or the archive is corrupted.</exception>
    /// <exception cref="NotSupportedException">The central directory of the archive is encrypted.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs" ref:region="ZipArchive_CreateAsync" ref:dedent="true">
    /// using var stream = new MemoryStream();
    /// await using (var archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: true, cancellationToken: cancellationToken))
    /// {
    ///     await using var content = await archive.CreateEntry("readme.txt").OpenAsync(cancellationToken);
    ///     await content.WriteAsync("Hello from zip"u8.ToArray(), cancellationToken);
    /// }
    ///
    /// await using (var archive = await ZipArchive.CreateAsync(stream, cancellationToken: cancellationToken))
    /// {
    ///     await using var content = await archive.GetEntry("readme.txt")!.OpenAsync(cancellationToken);
    ///     using var reader = new StreamReader(content);
    ///     Assert.Equal("Hello from zip", await reader.ReadToEndAsync(cancellationToken));
    /// }
    /// </code>
    /// </example>
    public static Task<ZipArchive> CreateAsync(Stream stream, ZipArchiveMode mode = ZipArchiveMode.Read, bool leaveOpen = false, ArchiveReaderOptions? readerOptions = null, ZipCompressionOptions? compressionOptions = null, CancellationToken cancellationToken = default)
    {
        return CreateAsync(async: true, stream, mode, leaveOpen, readerOptions, compressionOptions, mode is ZipArchiveMode.Read ? readerOptions?.VolumeResolver : null, fileTarget: null, cancellationToken).AsTask();
    }

    internal static async ValueTask<ZipArchive> CreateAsync(bool async, Stream stream, ZipArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, ZipCompressionOptions? compressionOptions, Func<int, Stream?>? volumeResolver, ArchiveFileTarget? fileTarget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var archive = new ZipArchive(stream, mode, leaveOpen, readerOptions, compressionOptions, volumeResolver, fileTarget);
        await archive.InitializeAsync(async, cancellationToken).ConfigureAwait(false);
        return archive;
    }

    private async ValueTask InitializeAsync(bool async, CancellationToken cancellationToken)
    {
        try
        {
            if (Mode is ZipArchiveMode.Create)
            {
                _writer = new ZipWriter(_stream, _compressionOptions.Zip64);
            }
            else if (Mode is ZipArchiveMode.Read || _stream.Length > 0)
            {
                await ReadCentralDirectoryAsync(async, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Update mode on an empty stream: a new archive
                _modified = true;
            }
        }
        catch
        {
            if (_ownsStream)
            {
                if (async)
                {
                    await _stream.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    _stream.Dispose();
                }
            }

            throw;
        }
    }

    /// <summary>Gets the file of an archive opened by <see cref="ZipFile"/> to be written: the new archive replaces it.</summary>
    internal ArchiveFileTarget? FileTarget { get; }

    /// <summary>Gets the mode of the archive.</summary>
    public ZipArchiveMode Mode { get; }

    /// <inheritdoc/>
    public override ArchiveFormat Format => ArchiveFormat.Zip;

    /// <summary>Gets the entries of the archive, in the order of the central directory (and of their creation for the new entries).</summary>
    public new IReadOnlyList<ZipArchiveEntry> Entries
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return _entries;
        }
    }

    /// <summary>
    /// Gets or sets the comment of the archive. It can be set in <see cref="ZipArchiveMode.Create"/> and
    /// <see cref="ZipArchiveMode.Update"/> modes, until the archive is disposed. The comment of the end of central directory
    /// record has no encoding flag: it is written in the code page 437, the encoding the readers assume, or in UTF-8 when it
    /// has a character that code page 437 does not have. A comment that is read is decoded with
    /// <see cref="ArchiveReaderOptions.EntryNameEncoding"/> when it is set; otherwise as UTF-8 when its bytes are valid UTF-8,
    /// and with the code page 437 when they are not.
    /// </summary>
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZipArchiveMode.Read"/> mode.</exception>
    /// <exception cref="ArgumentException">The comment is longer than 65535 bytes.</exception>
    public string? Comment
    {
        get => _comment;
        set
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (Mode is ZipArchiveMode.Read)
                throw new NotSupportedException("The comment of an archive opened in Read mode cannot be changed.");

            if (ZipWriter.EncodeArchiveComment(value).Length > ushort.MaxValue)
                throw new ArgumentException("The comment is longer than 65535 bytes.", nameof(value));

            _comment = value;
            _originalComment = null;
            _modified = true;
        }
    }

    /// <summary>Gets the entry whose full name is <paramref name="entryName"/> (an ordinal comparison), or <see langword="null"/> when there is none.</summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The first entry whose <see cref="ArchiveEntry.FullName"/> is <paramref name="entryName"/>, or <see langword="null"/>.</returns>
    public new ZipArchiveEntry? GetEntry(string entryName) => (ZipArchiveEntry?)base.GetEntry(entryName);

    /// <summary>
    /// Creates an entry. A name that ends with <c>/</c> creates a directory, whose header is written with the next data. Write the content of a file with
    /// <see cref="ZipArchiveEntry.Open"/>; an entry that is not opened is an empty file. The options of the entry are
    /// resolved when it is created: changing <paramref name="options"/> afterwards has no effect.
    /// </summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <param name="options">The options of the entry, which override the <see cref="ZipCompressionOptions"/> of the archive.</param>
    /// <returns>The new entry.</returns>
    /// <exception cref="NotSupportedException">
    /// The archive is in <see cref="ZipArchiveMode.Read"/> mode, or the compression method cannot be written (Deflate64, the
    /// legacy methods, and Zstandard before .NET 11).
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">The compression method is Zstandard and the code runs on the browser (WebAssembly).</exception>
    /// <exception cref="InvalidOperationException">The content of another entry is being written, or the archive is aborted.</exception>
    /// <exception cref="IOException">A previous write failed: the archive cannot be completed.</exception>
    public ZipArchiveEntry CreateEntry(string entryName, ZipEntryOptions? options = null)
    {
        return CreateEntryCore(entryName, options, knownLength: -1, isSymbolicLink: false);
    }

    /// <summary>
    /// Creates an entry that is a symbolic link: its Unix mode is a link (S_IFLNK, <c>rwxrwxrwx</c> unless
    /// <see cref="ZipEntryOptions.UnixFileMode"/> is set), and its content, stored, is the target in UTF-8, as Info-ZIP writes it.
    /// </summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <param name="target">The target of the link.</param>
    /// <param name="options">The options of the entry. The compression method is ignored.</param>
    /// <returns>The new entry.</returns>
    public ZipArchiveEntry CreateSymbolicLinkEntry(string entryName, string target, ZipEntryOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        var entry = CreateEntryCore(entryName, options, knownLength: -1, isSymbolicLink: true);
        using (var stream = entry.Open())
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(target));
        }

        entry.SetLinkTarget(target);
        return entry;
    }

    /// <summary>
    /// Creates an entry from a file: its content, its last write time and, on Unix, its permissions (on Windows, its
    /// attributes). A symbolic link is stored as a link (its target). The options override the metadata of the file. When the
    /// file cannot be read to its end, the entry is removed from the archive; on a stream that is not seekable, the bytes
    /// written already cannot be removed, and the archive cannot be completed.
    /// </summary>
    /// <param name="sourceFileName">The path of the file.</param>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <param name="options">The options of the entry.</param>
    /// <returns>The new entry, written.</returns>
    public ZipArchiveEntry CreateEntryFromFile(string sourceFileName, string entryName, ZipEntryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceFileName);
        var info = new FileInfo(sourceFileName);
        var entryOptions = GetFileOptions(info, options);
        if (info.LinkTarget is { } linkTarget)
            return CreateSymbolicLinkEntry(entryName, linkTarget, entryOptions);

        using var source = new FileStream(sourceFileName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
        var entry = CreateEntryCore(entryName, entryOptions, source.Length, isSymbolicLink: false);
        using var destination = OpenWriteCore(entry);
        try
        {
            source.CopyTo(destination);
        }
        catch (Exception ex)
        {
            RemoveFailedEntry(entry, destination, ex);
            throw;
        }

        return entry;
    }

    /// <summary>
    /// Creates an entry from a file: its content, its last write time and, on Unix, its permissions (on Windows, its
    /// attributes). A symbolic link is stored as a link (its target). The options override the metadata of the file. When the
    /// file cannot be read to its end, the entry is removed from the archive; on a stream that is not seekable, the bytes
    /// written already cannot be removed, and the archive cannot be completed.
    /// </summary>
    /// <param name="sourceFileName">The path of the file.</param>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <param name="options">The options of the entry.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The new entry, written.</returns>
    public async Task<ZipArchiveEntry> CreateEntryFromFileAsync(string sourceFileName, string entryName, ZipEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceFileName);
        var info = new FileInfo(sourceFileName);
        var entryOptions = GetFileOptions(info, options);
        if (info.LinkTarget is { } linkTarget)
        {
            var link = CreateEntryCore(entryName, entryOptions, knownLength: -1, isSymbolicLink: true);
            var linkStream = OpenWriteCore(link);
            await using (linkStream.ConfigureAwait(false))
            {
                try
                {
                    await linkStream.WriteAsync(Encoding.UTF8.GetBytes(linkTarget), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    RemoveFailedEntry(link, linkStream, ex);
                    throw;
                }
            }

            link.SetLinkTarget(linkTarget);
            return link;
        }

        var source = new FileStream(sourceFileName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, useAsync: true);
        await using (source.ConfigureAwait(false))
        {
            var entry = CreateEntryCore(entryName, entryOptions, source.Length, isSymbolicLink: false);
            var destination = OpenWriteCore(entry);
            await using (destination.ConfigureAwait(false))
            {
                try
                {
                    await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    RemoveFailedEntry(entry, destination, ex);
                    throw;
                }
            }

            return entry;
        }
    }

    /// <summary>
    /// Abandons the archive: disposing it does not complete it. An archive in <see cref="ZipArchiveMode.Create"/> mode is
    /// left without its central directory, so it cannot be opened, and an archive in <see cref="ZipArchiveMode.Update"/> mode
    /// is not changed. The file of an archive opened from a path is not created nor replaced.
    /// </summary>
    /// <remarks>Call it when an exception is thrown between two entries: disposing the archive would otherwise complete it with the entries it has.</remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs" ref:region="ZipArchive_Abort" ref:dedent="true">
    /// using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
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
    /// <exception cref="NotSupportedException">The archive is in <see cref="ZipArchiveMode.Read"/> mode.</exception>
    public void Abort()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Mode is ZipArchiveMode.Read)
            throw new NotSupportedException("An archive opened in Read mode cannot be aborted.");

        _aborted = true;
        _writer?.Abort();
    }

    private void ThrowIfAborted()
    {
        if (_aborted)
            throw new InvalidOperationException("The zip archive is aborted.");
    }

    /// <summary>Removes a new entry whose source cannot be read.</summary>
    private void RemoveFailedEntry(ZipArchiveEntry entry, ZipWriter.EntryWriteStream stream, Exception exception)
    {
        if (stream.Abort(exception))
        {
            _entries.Remove(entry);
            OnEntryRemoved(entry);
        }
    }

    /// <summary>Creates a reader that reads the local headers of a zip archive one after the other, from a stream that does not need to be seekable.</summary>
    internal static ArchiveReader CreateForwardReader(Stream stream, ArchiveReaderOptions? options, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new ZipForwardReader(stream, options, leaveOpen);
    }

    internal static ZipEntryOptions GetFileOptions(FileSystemInfo info, ZipEntryOptions? options)
    {
        var result = options?.Clone() ?? new ZipEntryOptions();
        result.LastWriteTime ??= new DateTimeOffset(info.LastWriteTimeUtc);
        if (OperatingSystem.IsWindows())
        {
            result.Attributes ??= info.Attributes & (FileAttributes)0x7FFF & ~FileAttributes.ReparsePoint;
        }
        else
        {
            result.UnixFileMode ??= info.UnixFileMode;
        }

        return result;
    }

    internal void MarkModified() => _modified = true;

    internal void Remove(ZipArchiveEntry entry)
    {
        _entries.Remove(entry);
        OnEntryRemoved(entry);
        _modified = true;
    }

    /// <summary>Opens the stream that writes the content of a new entry.</summary>
    internal ZipWriter.EntryWriteStream OpenWrite(ZipArchiveEntry entry)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return OpenWriteCore(entry);
    }

    private ZipWriter.EntryWriteStream OpenWriteCore(ZipArchiveEntry entry)
    {
        ThrowIfAborted();
        var writer = GetWriter();
        if (writer.OpenStream is not null)
            throw new InvalidOperationException("Another entry of the archive is being written: dispose its stream before opening another entry.");

        var stream = writer.OpenEntry(GetSettings(entry));
        stream.Completed = entry.MarkWritten;
        entry.State = ZipArchiveEntry.NewEntryState.Writing;
        return stream;
    }

    private ZipArchiveEntry CreateEntryCore(string entryName, ZipEntryOptions? options, long knownLength, bool isSymbolicLink)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Mode is ZipArchiveMode.Read)
            throw new NotSupportedException("Entries cannot be created in an archive opened in Read mode.");

        if (entryName.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The name of an entry cannot contain a null character.", nameof(entryName));

        ThrowIfAborted();
        _writer?.ThrowIfFailed();
        if (_writer?.OpenStream is not null)
            throw new InvalidOperationException("Another entry of the archive is being written: dispose its stream before creating another entry.");

        var isDirectory = entryName[^1] is '/';
        if (isDirectory && isSymbolicLink)
            throw new ArgumentException("The name of a symbolic link cannot end with '/'.", nameof(entryName));

        var defaults = _compressionOptions;
        var password = options?.Password ?? defaults.Password;
        var encryption = options?.Encryption ?? defaults.Encryption;
        if (string.IsNullOrEmpty(password) || encryption is ZipEncryption.None || isDirectory)
        {
            password = null;
            encryption = ZipEncryption.None;
        }

        var (externalAttributes, versionMadeBy) = ZipArchiveEntry.GetExternalAttributes(options?.UnixFileMode, options?.Attributes, isDirectory, isSymbolicLink);
        var settings = new ZipEntrySettings
        {
            FullName = entryName,
            IsDirectory = isDirectory,
            Method = isDirectory || isSymbolicLink ? ZipCompressionMethod.Stored : options?.CompressionMethod ?? defaults.CompressionMethod,
            Level = options?.CompressionLevel ?? defaults.CompressionLevel,
            Password = password,
            Encryption = encryption,
            LastWriteTime = options?.LastWriteTime ?? DateTimeOffset.UtcNow,
            ExternalAttributes = externalAttributes,
            VersionMadeBy = versionMadeBy,
            Comment = options?.Comment ?? "",
            KnownLength = knownLength,
            MaxDegreeOfParallelism = defaults.MaxDegreeOfParallelism,
        };

        ZipWriter.Validate(settings);
        if (System.Text.Encoding.UTF8.GetByteCount(entryName) > ushort.MaxValue)
            throw new ArgumentException("The name of the entry is longer than 65535 bytes.", nameof(entryName));

        if (System.Text.Encoding.UTF8.GetByteCount(settings.Comment) > ushort.MaxValue)
            throw new ArgumentException("The comment of the entry is longer than 65535 bytes.", nameof(options));

        var isAes = encryption is ZipEncryption.Aes128 or ZipEncryption.Aes192 or ZipEncryption.Aes256;
        var info = new ZipEntryInfo
        {
            FullName = entryName,
            Comment = settings.Comment,
            VersionMadeBy = versionMadeBy,
            ExternalAttributes = (int)externalAttributes,
            Flags = encryption is ZipEncryption.None ? (ushort)0 : ZipEntryInfo.FlagEncrypted,
            Method = (ushort)settings.Method,
            RawMethod = isAes ? ZipEntryInfo.AesMethod : (ushort)settings.Method,
            Encryption = encryption,
            HasAesExtra = isAes,
            LastWriteTime = settings.LastWriteTime,
            NameEncoding = System.Text.Encoding.UTF8,
        };

        var entry = new ZipArchiveEntry(this, info, settings);
        if (isDirectory)
        {
            entry.MarkWritten(GetWriter().AddDirectory(settings));
        }

        _entries.Add(entry);
        OnEntryAdded(entry);
        _modified = true;
        return entry;
    }

    private static ZipEntrySettings GetSettings(ZipArchiveEntry entry)
    {
        var settings = entry.Settings!;
        settings.ExternalAttributes = (uint)entry.Info.ExternalAttributes;
        settings.VersionMadeBy = entry.Info.VersionMadeBy;
        settings.Comment = entry.Info.Comment;
        return settings;
    }

    private ZipWriter GetWriter()
    {
        if (_writer is null)
        {
            // Update mode: the new entries are written to a temporary file, and copied when the archive is disposed
            _stagingStream = TemporaryFileStream.Create();
            _writer = new ZipWriter(_stagingStream, _compressionOptions.Zip64);
        }

        return _writer;
    }

    private protected override IReadOnlyList<ArchiveEntry> GetEntries() => Entries;

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed)
        {
            _closed = true;
            try
            {
                CompleteAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                _stagingStream?.Dispose();
                try
                {
                    if (_ownsStream)
                    {
                        _stream.Dispose();
                    }
                }
                finally
                {
                    FileTarget?.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    protected override async ValueTask DisposeAsyncCore()
    {
        _closed = true;
        try
        {
            await CompleteAsync(async: true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (_stagingStream is not null)
            {
                await _stagingStream.DisposeAsync().ConfigureAwait(false);
            }

            try
            {
                if (_ownsStream)
                {
                    await _stream.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                FileTarget?.Dispose();
            }

            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }

    private async ValueTask CompleteAsync(bool async, CancellationToken cancellationToken)
    {
        if (Mode is ZipArchiveMode.Read)
            return;

        // The entry being written, then the entries that are not opened: empty files
        if (_writer?.OpenStream is { } openStream)
        {
            if (async)
            {
                await openStream.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                openStream.Dispose();
            }
        }

        // The archive is aborted, or the exception of the failed write is already thrown: the data in the archive are
        // incomplete, and a central directory would make them look valid
        if (_aborted || _writer is { HasFailed: true })
            return;

        foreach (var entry in _entries)
        {
            if (entry.IsNew && entry.State is ZipArchiveEntry.NewEntryState.Created)
            {
                var stream = OpenWriteCore(entry);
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

        var comment = _originalComment ?? ZipWriter.EncodeArchiveComment(_comment);
        if (Mode is ZipArchiveMode.Create)
        {
            var records = _entries.ConvertAll(GetRecord);
            await _writer!.WriteCentralDirectoryAsync(async, records, comment, cancellationToken).ConfigureAwait(false);
            if (FileTarget is { TemporaryFileName: not null })
            {
                await FileTarget.CommitAsync((FileStream)_stream, async).ConfigureAwait(false);
            }
            else
            {
                FileTarget?.SetWritten();
            }

            return;
        }

        if (_modified)
        {
            if (_writer is not null)
            {
                await _writer.FlushAsync(async, cancellationToken).ConfigureAwait(false);
            }

            if (FileTarget?.TryCreateTemporary() is { } temporary)
            {
                await using (temporary.ConfigureAwait(false))
                {
                    await WriteUpdatedArchiveAsync(async, temporary, comment, cancellationToken).ConfigureAwait(false);
                    await FileTarget.CommitAsync(temporary, async).ConfigureAwait(false);
                }

                return;
            }

            await RewriteStreamAsync(async, comment, cancellationToken).ConfigureAwait(false);
            FileTarget?.SetWritten();
        }
    }

    /// <summary>Gets the record of a new entry, with the comment and the attributes set after its content.</summary>
    private static ZipWriterRecord GetRecord(ZipArchiveEntry entry)
    {
        var record = entry.Record!;
        var info = entry.Info;
        var flags = record.Flags;
        record.Comment = ZipWriter.EncodeComment(info.Comment, ref flags);
        record.Flags = flags;
        record.ExternalAttributes = (uint)info.ExternalAttributes;
        record.VersionMadeBy = info.VersionMadeBy;
        return record;
    }

    /// <summary>Gets the record of an entry of the archive, from its central directory record.</summary>
    private ZipWriterRecord GetExistingRecord(ZipArchiveEntry entry)
    {
        var info = entry.Info;
        var raw = info.RawCentralRecord;
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(28));
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(30));
        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(32));
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(8));
        var extra = raw.AsSpan(ZipEntryInfo.CentralHeaderLength + nameLength, extraLength);
        var rawComment = raw.AsSpan(ZipEntryInfo.CentralHeaderLength + nameLength + extraLength, commentLength);
        var commentChanged = !string.Equals(entry.Info.Comment, entry.OriginalComment, StringComparison.Ordinal);
        var originalFlags = flags;
        var comment = commentChanged ? ZipWriter.EncodeComment(info.Comment, ref flags) : rawComment.ToArray();
        var name = raw.AsSpan(ZipEntryInfo.CentralHeaderLength, nameLength).ToArray();

        // A comment that needs UTF-8 sets the UTF-8 flag, which applies to the name too, and makes the readers ignore the
        // Unicode path extra field: a name whose bytes are not its UTF-8 encoding (code page 437, another encoding, or a
        // name given by the extra field) is written again as UTF-8, in the local header too
        var rewriteLocalName = false;
        if ((flags & ZipEntryInfo.FlagUtf8) != 0 && (originalFlags & ZipEntryInfo.FlagUtf8) is 0)
        {
            var utf8Name = Encoding.UTF8.GetBytes(info.FullName);
            if (!utf8Name.AsSpan().SequenceEqual(name))
            {
                name = utf8Name;
                rewriteLocalName = true;
            }
        }

        return new ZipWriterRecord
        {
            RewriteLocalName = rewriteLocalName,
            Name = name,
            Comment = comment,
            VersionMadeBy = info.VersionMadeBy,
            VersionNeeded = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(6)),
            Flags = flags,
            RawMethod = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(10)),
            Method = info.Method,
            DosTime = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(12)),
            DosDate = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(14)),
            UnixTime = null,
            ExternalAttributes = (uint)info.ExternalAttributes,
            InternalAttributes = info.InternalAttributes,
            Encryption = ZipEncryption.None,
            LocalZip64 = false,
            AlwaysZip64 = _compressionOptions.Zip64 is Zip64Mode.Always,
            Crc = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(16)),
            CompressedSize = info.CompressedSize,
            UncompressedSize = info.UncompressedSize,
            PreservedCentralExtra = ZipWriter.RemoveZip64Extra(extra),
        };
    }

    /// <summary>
    /// Writes the updated archive to a temporary file, then copies it over the archive. The size of the archive is set first,
    /// so that a full disk is found before the archive is modified; when the copy fails, the temporary file, which is then
    /// the only valid archive, is kept.
    /// </summary>
    private async ValueTask RewriteStreamAsync(bool async, byte[] comment, CancellationToken cancellationToken)
    {
        var keepTemporary = false;
        var temporary = TemporaryFileStream.Create(deleteOnClose: false);
        var temporaryPath = temporary.Name;
        try
        {
            await using (temporary.ConfigureAwait(false))
            {
                await WriteUpdatedArchiveAsync(async, temporary, comment, cancellationToken).ConfigureAwait(false);
                temporary.Position = 0;
                Reserve(temporary.Length);
                keepTemporary = true;
                try
                {
                    _stream.Position = 0;
                    await ZipWriter.CopyAsync(async, temporary, _stream, temporary.Length, cancellationToken).ConfigureAwait(false);
                    if (_stream.Length != temporary.Length)
                    {
                        _stream.SetLength(temporary.Length);
                    }

                    if (async)
                    {
                        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        _stream.Flush();
                    }
                }
                catch (Exception ex)
                {
                    throw new IOException($"The updated zip archive cannot be copied over the archive, which may be damaged. The updated archive is in the file '{temporaryPath}'.", ex);
                }

                keepTemporary = false;
            }
        }
        finally
        {
            if (!keepTemporary)
            {
                File.Delete(temporaryPath);
            }
        }
    }

    /// <summary>Extends the archive to a length. The archive is not modified when it fails.</summary>
    private void Reserve(long length)
    {
        var originalLength = _stream.Length;
        if (length <= originalLength)
            return;

        try
        {
            _stream.SetLength(length);
        }
        catch
        {
            if (_stream.Length != originalLength)
            {
                _stream.SetLength(originalLength);
            }

            throw;
        }
    }

    private async ValueTask WriteUpdatedArchiveAsync(bool async, Stream destination, byte[] comment, CancellationToken cancellationToken)
    {
        // The data before the first entry (the stub of a self-extracting archive) are kept
        var prefix = long.MaxValue;
        foreach (var entry in _originalEntries)
        {
            prefix = Math.Min(prefix, entry.Info.LocalHeaderOffset);
        }

        if (prefix is > 0 and < long.MaxValue)
        {
            _stream.Position = 0;
            await ZipWriter.CopyAsync(async, _stream, destination, prefix, cancellationToken).ConfigureAwait(false);
        }

        var writer = new ZipWriter(destination, _compressionOptions.Zip64);
        var records = new List<ZipWriterRecord>(_entries.Count);
        foreach (var entry in _entries)
        {
            ZipWriterRecord record;
            if (entry.IsNew)
            {
                record = GetRecord(entry);
                await writer.CopyEntryAsync(async, _stagingStream!, record, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                record = GetExistingRecord(entry);
                await writer.CopyExistingEntryAsync(async, _stream, entry.Info, record, cancellationToken).ConfigureAwait(false);
            }

            records.Add(record);
        }

        await writer.WriteCentralDirectoryAsync(async, records, comment, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ReadCentralDirectoryAsync(bool async, CancellationToken cancellationToken)
    {
        var length = _stream.Length;
        if (length < EndOfCentralDirectoryLength)
            throw new InvalidDataException("The stream is not a zip archive: it is too short.");

        // The end of central directory record is followed by a comment of at most 65535 bytes
        var tailLength = (int)Math.Min(length, EndOfCentralDirectoryLength + ushort.MaxValue);
        var tailStart = length - tailLength;
        var tail = await ReadAtAsync(async, tailStart, tailLength, cancellationToken).ConfigureAwait(false);
        var eocdIndex = FindEndOfCentralDirectory(tail, tailStart, length);
        var eocd = tail.AsMemory(eocdIndex);
        var eocdPosition = tailStart + eocdIndex;

        // The central directory ends where the zip64 end of central directory record, or the end of central directory record, starts
        var endRecord = new EndRecord(
            BinaryPrimitives.ReadUInt16LittleEndian(eocd.Span[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(eocd.Span[6..]),
            BinaryPrimitives.ReadUInt16LittleEndian(eocd.Span[10..]),
            BinaryPrimitives.ReadUInt32LittleEndian(eocd.Span[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(eocd.Span[16..]),
            eocdPosition);
        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Span[20..]);
        var comment = eocd[EndOfCentralDirectoryLength..];
        _originalComment = comment[..Math.Min(commentLength, comment.Length)].ToArray();
        _comment = _options.EntryNameEncoding?.GetString(_originalComment) ?? ZipWriter.DecodeArchiveComment(_originalComment);

        if (eocdPosition >= Zip64LocatorLength)
        {
            var locator = await ReadAtAsync(async, eocdPosition - Zip64LocatorLength, Zip64LocatorLength, cancellationToken).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32LittleEndian(locator) == Zip64LocatorSignature)
            {
                var zip64Disk = BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(4));
                var zip64Offset = BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8));
                var needsZip64 = NeedsZip64EndOfCentralDirectory(eocd.Span);
                if (await FindZip64EndOfCentralDirectoryAsync(async, zip64Disk, zip64Offset, eocdPosition - Zip64LocatorLength, endRecord.DiskNumber, cancellationToken).ConfigureAwait(false) is var (record, recordPosition))
                {
                    if (needsZip64 || await UsesZip64EndOfCentralDirectoryAsync(async, endRecord, record, recordPosition, cancellationToken).ConfigureAwait(false))
                    {
                        endRecord = ParseZip64EndOfCentralDirectory(record, recordPosition);
                    }
                }
                else if (needsZip64)
                {
                    throw new InvalidDataException("The zip64 end of central directory record of the zip archive is not found.");
                }

                // Otherwise, the signature is in the last bytes of the central directory (a name, an extra field or a
                // comment), not in a locator: the end of central directory record has every value
            }
        }

        var multiVolume = CheckVolumes(endRecord.DiskNumber);
        var (_, _, entryCount, centralDirectorySize, _, centralDirectoryEnd) = endRecord;
        if (centralDirectorySize > centralDirectoryEnd)
            throw new InvalidDataException("The size of the central directory of the zip archive is invalid.");

        var (expectedPosition, delta) = await GetCentralDirectoryPositionAsync(async, endRecord, multiVolume, cancellationToken).ConfigureAwait(false);
        if (expectedPosition < 0 || expectedPosition > centralDirectoryEnd - centralDirectorySize)
            throw new InvalidDataException("The offset of the central directory of the zip archive is invalid.");

        if (centralDirectorySize > Array.MaxLength)
            throw new NotSupportedException("The central directory of the zip archive is too large.");

        // Each record has at least 46 bytes: a larger count is invalid, and must not size an allocation
        if (entryCount > centralDirectorySize / ZipEntryInfo.CentralHeaderLength)
            throw new InvalidDataException("The number of entries of the zip archive is larger than its central directory.");

        ThrowIfTooManyEntries(entryCount);
        var centralDirectory = await ReadAtAsync(async, expectedPosition, (int)centralDirectorySize, cancellationToken).ConfigureAwait(false);
        if (centralDirectory.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(centralDirectory) == ArchiveExtraDataSignature)
            throw new NotSupportedException("The central directory of the zip archive is encrypted, which is not supported.");

        ParseEntries(centralDirectory, (int)entryCount, multiVolume, delta, length);
        if (_entries.Count < entryCount)
            throw new InvalidDataException("The central directory of the zip archive has fewer entries than its end record says.");

        ThrowIfOverlappingEntries();
    }

    private void ParseEntries(ReadOnlySpan<byte> data, int entryCount, bool multiVolume, long delta, long length)
    {
        _entries.Capacity = entryCount;
        while (data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) == ZipEntryInfo.CentralHeaderSignature)
        {
            // The number of entries of the end record may be smaller
            ThrowIfTooManyEntries(_entries.Count + 1L);
            var info = ZipEntryInfo.ParseCentral(data, _options, out var recordLength);
            data = data[recordLength..];

            var offset = GetVolumeStart(info.DiskNumber, multiVolume) + info.LocalHeaderOffset + delta;
            if (offset < 0 || offset > length - ZipEntryInfo.LocalHeaderLength)
                throw new InvalidDataException($"The offset of the local header of the zip entry '{info.FullName}' is invalid.");

            info.LocalHeaderOffset = offset;
            var entry = new ZipArchiveEntry(this, info, OpenEntryAsync, fromCentralDirectory: true, sizesKnown: true);
            _entries.Add(entry);
            _originalEntries.Add(entry);
        }
    }

    private void ThrowIfTooManyEntries(long count)
    {
        if (count > _options.MaxEntryCount)
            throw new InvalidDataException($"The zip archive has more than {_options.MaxEntryCount} entries, the maximum number of entries.");
    }

    /// <summary>
    /// Rejects the archives whose entries share data: a small archive could have a very large content. An entry has at least
    /// a local header without a name and its compressed data. The entries can be in any order, and can have data between them.
    /// The lengths of the name and of the extra fields of a local header are checked when it is read, with the content.
    /// </summary>
    private void ThrowIfOverlappingEntries()
    {
        var entries = _originalEntries;
        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i].Info.LocalHeaderOffset < entries[i - 1].Info.LocalHeaderOffset)
            {
                entries = [.. entries];
                entries.Sort(static (x, y) => x.Info.LocalHeaderOffset.CompareTo(y.Info.LocalHeaderOffset));
                break;
            }
        }

        for (var i = 1; i < entries.Count; i++)
        {
            var previous = entries[i - 1].Info;
            var current = entries[i].Info;
            if (current.LocalHeaderOffset - previous.LocalHeaderOffset - ZipEntryInfo.LocalHeaderLength < previous.CompressedSize)
                throw new InvalidDataException($"The zip entries '{previous.FullName}' and '{current.FullName}' overlap: the archive is corrupted or malicious.");

            previous.MaxDataEnd = current.LocalHeaderOffset;
        }
    }

    private static int FindEndOfCentralDirectory(byte[] tail, long tailStart, long length)
    {
        // The record whose comment ends at the end of the stream; otherwise, the last one (trailing data, or a truncated comment)
        int? fallback = null;
        for (var i = tail.Length - EndOfCentralDirectoryLength; i >= 0; i--)
        {
            if (tail[i] != 'P' || BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != EndOfCentralDirectorySignature)
                continue;

            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20));
            if (tailStart + i + EndOfCentralDirectoryLength + commentLength == length)
                return i;

            fallback ??= i;
        }

        return fallback ?? throw new InvalidDataException("The stream is not a zip archive: the end of central directory record is not found.");
    }

    /// <summary>Gets a value indicating whether a value of the end of central directory record is in the zip64 record (APPNOTE 4.4.1.4).</summary>
    private static bool NeedsZip64EndOfCentralDirectory(ReadOnlySpan<byte> eocd)
    {
        for (var i = 4; i < 12; i += 2)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(eocd[i..]) is ushort.MaxValue)
                return true;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..]) is uint.MaxValue || BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]) is uint.MaxValue;
    }

    private static EndRecord ParseZip64EndOfCentralDirectory(ReadOnlySpan<byte> record, long position) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(record[16..]),
        BinaryPrimitives.ReadUInt32LittleEndian(record[20..]),
        ToInt64(BinaryPrimitives.ReadUInt64LittleEndian(record[32..])),
        ToInt64(BinaryPrimitives.ReadUInt64LittleEndian(record[40..])),
        ToInt64(BinaryPrimitives.ReadUInt64LittleEndian(record[48..])),
        position);

    /// <summary>
    /// Gets a value indicating whether the archive is read from its zip64 record, when no value of its end of central
    /// directory record needs it. The record and its locator can be bytes of the last entry of the central directory: the
    /// end of its comment or of its extra fields. The end record then describes another central directory than the zip64
    /// record, and this central directory is valid.
    /// </summary>
    /// <exception cref="InvalidDataException">The two records describe two central directories: the tools do not read the same entries.</exception>
    private async ValueTask<bool> UsesZip64EndOfCentralDirectoryAsync(bool async, EndRecord endRecord, byte[] zip64Record, long zip64RecordPosition, CancellationToken cancellationToken)
    {
        var volumeCount = _volumes?.VolumeCount ?? 1;
        var position = await FindAsync(endRecord).ConfigureAwait(false);
        EndRecord? zip64EndRecord = IsValidZip64EndOfCentralDirectory(zip64Record) ? ParseZip64EndOfCentralDirectory(zip64Record, zip64RecordPosition) : null;
        var zip64Position = zip64EndRecord is { } value ? await FindAsync(value).ConfigureAwait(false) : null;

        // The usual zip64 archive: both records have the same values
        if (zip64EndRecord is { } zip64 && zip64.EntryCount == endRecord.EntryCount && zip64.Size == endRecord.Size && (zip64.Size is 0 || zip64Position == position))
            return true;

        if (position is null || !await IsCentralDirectoryAsync(async, position.Value, endRecord.Size, endRecord.EntryCount, cancellationToken).ConfigureAwait(false))
            return true;

        if (zip64Position is not null && (zip64EndRecord!.Value.Size is 0 || await HasCentralHeaderAtAsync(async, zip64Position.Value, zip64EndRecord.Value.Size, zip64RecordPosition, cancellationToken).ConfigureAwait(false)))
            throw new InvalidDataException("The zip archive is ambiguous: its end of central directory record and its zip64 end of central directory record describe different entries.");

        return false;

        async ValueTask<long?> FindAsync(EndRecord record)
        {
            var multiVolume = record.DiskNumber is not 0;
            if (multiVolume && (volumeCount is 1 || record.DiskNumber + 1L != volumeCount || record.CentralDirectoryDisk >= volumeCount))
                return null;

            if (record.Size > record.End)
                return null;

            var (result, _) = await GetCentralDirectoryPositionAsync(async, record, multiVolume, cancellationToken).ConfigureAwait(false);
            return result >= 0 && result <= record.End - record.Size ? result : null;
        }
    }

    private static bool IsValidZip64EndOfCentralDirectory(ReadOnlySpan<byte> record)
    {
        for (var i = 32; i < Zip64EndOfCentralDirectoryLength; i += 8)
        {
            if (BinaryPrimitives.ReadUInt64LittleEndian(record[i..]) > long.MaxValue)
                return false;
        }

        return true;
    }

    /// <summary>Gets a value indicating whether a range of the archive is exactly a number of central directory records.</summary>
    private async ValueTask<bool> IsCentralDirectoryAsync(bool async, long position, long size, long entryCount, CancellationToken cancellationToken)
    {
        for (var i = 0L; i < entryCount; i++)
        {
            if (size < ZipEntryInfo.CentralHeaderLength)
                return false;

            var header = await ReadAtAsync(async, position, ZipEntryInfo.CentralHeaderLength, cancellationToken).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != ZipEntryInfo.CentralHeaderSignature)
                return false;

            var length = ZipEntryInfo.CentralHeaderLength + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32));
            position += length;
            size -= length;
        }

        return size is 0;
    }

    /// <summary>
    /// Gets the position of the central directory, and the shift of the offsets of the archive: the central directory may not
    /// be at its offset when data is prepended to the archive (a self-extracting archive), as Info-ZIP handles it. The
    /// position can be out of the archive.
    /// </summary>
    private async ValueTask<(long Position, long Delta)> GetCentralDirectoryPositionAsync(bool async, EndRecord record, bool multiVolume, CancellationToken cancellationToken)
    {
        var expectedPosition = GetVolumeStart(record.CentralDirectoryDisk, multiVolume) + record.Offset;
        var actualPosition = record.End - record.Size;
        if (expectedPosition != actualPosition && !multiVolume && !await HasCentralHeaderAtAsync(async, expectedPosition, record.Size, record.End, cancellationToken).ConfigureAwait(false))
            return (actualPosition, actualPosition - expectedPosition);

        return (expectedPosition, 0);
    }

    private async ValueTask<(byte[] Record, long Position)?> FindZip64EndOfCentralDirectoryAsync(bool async, uint disk, ulong offset, long locatorPosition, uint lastDisk, CancellationToken cancellationToken)
    {
        // At the offset of the locator; otherwise right before the locator (data prepended to the archive)
        var multiVolume = lastDisk > 0 && _volumes is not null;
        if (offset <= long.MaxValue && (!multiVolume || disk < _volumes!.VolumeCount))
        {
            var candidate = (multiVolume ? _volumes!.GetVolumeStart((int)disk) : 0) + (long)offset;
            if (candidate >= 0 && candidate <= locatorPosition - Zip64EndOfCentralDirectoryLength)
            {
                var record = await ReadAtAsync(async, candidate, Zip64EndOfCentralDirectoryLength, cancellationToken).ConfigureAwait(false);
                if (BinaryPrimitives.ReadUInt32LittleEndian(record) == Zip64EndOfCentralDirectorySignature)
                    return (record, candidate);
            }
        }

        if (locatorPosition >= Zip64EndOfCentralDirectoryLength)
        {
            var position = locatorPosition - Zip64EndOfCentralDirectoryLength;
            var record = await ReadAtAsync(async, position, Zip64EndOfCentralDirectoryLength, cancellationToken).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) == Zip64EndOfCentralDirectorySignature)
                return (record, position);
        }

        return null;
    }

    private bool CheckVolumes(uint lastDisk)
    {
        if (lastDisk is 0)
            return false; // A single volume, or the parts of an archive split by 7-Zip, whose offsets are global

        var volumeCount = _volumes?.VolumeCount ?? 1;
        if (volumeCount is 1)
            throw new InvalidDataException($"The zip archive is the last volume of a split archive of {(long)lastDisk + 1} volumes: open the first volume (.z01) with a volume resolver, or open the archive from its path.");

        if (lastDisk + 1 != volumeCount)
            throw new InvalidDataException($"The split zip archive has {(long)lastDisk + 1} volumes, but {volumeCount} volumes are found.");

        return true;
    }

    private long GetVolumeStart(uint disk, bool multiVolume)
    {
        if (!multiVolume)
            return 0;

        if (disk >= _volumes!.VolumeCount)
            throw new InvalidDataException("A disk number of the split zip archive is invalid.");

        return _volumes.GetVolumeStart((int)disk);
    }

    private async ValueTask<bool> HasCentralHeaderAtAsync(bool async, long position, long centralDirectorySize, long centralDirectoryEnd, CancellationToken cancellationToken)
    {
        if (centralDirectorySize is 0 || position < 0 || position > centralDirectoryEnd - 4)
            return false;

        return BinaryPrimitives.ReadUInt32LittleEndian(await ReadAtAsync(async, position, 4, cancellationToken).ConfigureAwait(false)) == ZipEntryInfo.CentralHeaderSignature;
    }

    private async ValueTask<byte[]> ReadAtAsync(bool async, long position, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        _stream.Position = position;
        if (async)
        {
            await _stream.ReadExactlyOrThrowAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _stream.ReadExactlyOrThrow(buffer);
        }

        return buffer;
    }

    private static long ToInt64(ulong value)
    {
        if (value > long.MaxValue)
            throw new InvalidDataException("A size or an offset of the zip64 end of central directory record is invalid.");

        return (long)value;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned stream owns the stream of the data")]
    private async ValueTask<Stream> OpenEntryAsync(ZipArchiveEntry entry, bool async, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var info = entry.Info;
        ZipEntryOpener.ThrowIfNotSupported(info);

        var header = await ReadAtAsync(async, info.LocalHeaderOffset, ZipEntryInfo.LocalHeaderLength, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != ZipEntryInfo.LocalHeaderSignature)
            throw new InvalidDataException($"The local header of the zip entry '{info.FullName}' is not found.");

        var dataStart = info.LocalHeaderOffset + ZipEntryInfo.LocalHeaderLength + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
        if (info.CompressedSize > _stream.Length - dataStart)
            throw new InvalidDataException($"The content of the zip entry '{info.FullName}' is truncated.");

        info.ThrowIfOverlapping(dataStart);
        var raw = new BoundedReadStream(_stream, dataStart, info.CompressedSize);
        return await ZipEntryOpener.OpenAsync(async, info, raw, info.UncompressedSize, _options, onEnd: null, isValid: null, createDecoder: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The values of an end of central directory record, and its position, where the central directory ends.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct EndRecord(uint DiskNumber, uint CentralDirectoryDisk, long EntryCount, long Size, long Offset, long End);
}
