using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression;

/// <summary>
/// A ZPAQ archive (.zpaq), the format of incremental backups of the zpaq tool: the content of the files is deduplicated, and
/// each update adds a version, while the previous ones stay readable.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ZpaqArchiveTests.cs" ref:region="ZpaqArchive_Versions" ref:dedent="true">
/// // The entries are the ones of the latest version
/// using (var archive = ZpaqFile.OpenRead(archivePath))
/// {
///     Assert.HasCount(3, archive.Versions);
///     Assert.Null(archive.GetEntry("b.txt"));
/// }
///
/// // Read the archive as it was at its first version
/// using (var archive = ZpaqFile.OpenRead(archivePath, zpaqOptions: new ZpaqReaderOptions { Version = 1 }))
/// {
///     using var reader = new StreamReader(archive.GetEntry("b.txt")!.Open());
///     Assert.Equal("deleted later", reader.ReadToEnd());
/// }
/// </code>
/// </example>
public sealed partial class ZpaqArchive : Archive
{
    /// <summary>The name of the first file of a streaming archive, when neither the archive nor its path gives it.</summary>
    private const string DefaultEntryName = "data";

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "It is disposed unless leaveOpen is set")]
    private readonly Stream _stream;
    private readonly bool _leaveOpen;

    // A new archive has no content to read, and it has its own encryption
    private readonly ZpaqSource? _source;
    private readonly ZpaqContentReader? _reader;
    private readonly ZpaqCipher? _newCipher;
    private readonly ZpaqIndex _index;
    private readonly List<ZpaqArchiveEntry> _entries;

    /// <summary>Opens a ZPAQ archive from a seekable stream.</summary>
    /// <param name="stream">The archive, or its first part. It must be readable and seekable.</param>
    /// <param name="options">The options, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="zpaqOptions">The version to read, or <see langword="null"/> for the latest one.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable or not seekable, or the archive does not have the requested version.</exception>
    /// <exception cref="InvalidDataException">The stream is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    public ZpaqArchive(Stream stream, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null, bool leaveOpen = false)
        : this(ReadAsync(async: false, stream, options, zpaqOptions, leaveOpen, defaultEntryName: null, CancellationToken.None).GetCompletedResult())
    {
    }

    /// <summary>Opens a ZPAQ archive from a stream, to read it, create it or add a version to it.</summary>
    /// <param name="stream">The archive. It must be seekable.</param>
    /// <param name="mode">The mode.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <param name="readerOptions">The options to read the archive, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="compressionOptions">The options to write the archive, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException"><paramref name="stream"/> does not support the mode.</exception>
    /// <exception cref="InvalidDataException">The stream is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive cannot be updated: it is a streaming archive, an index or a part of a multi-part archive, or the options change its encryption.</exception>
    public ZpaqArchive(Stream stream, ZpaqArchiveMode mode, bool leaveOpen = false, ArchiveReaderOptions? readerOptions = null, ZpaqCompressionOptions? compressionOptions = null)
        : this(ReadAsync(async: false, stream, mode, leaveOpen, readerOptions, compressionOptions, CancellationToken.None).GetCompletedResult())
    {
    }

    private ZpaqArchive(Content content)
    {
        Mode = content.Mode;
        _stream = content.Stream;
        _leaveOpen = content.LeaveOpen;
        _source = content.Source;
        _newCipher = content.NewCipher;
        _index = content.Index;
        _reader = _source is null ? null : new ZpaqContentReader(_source, _index, content.MaxMemoryUsage);
        _entries = new List<ZpaqArchiveEntry>(_index.Files.Count);
        foreach (var file in _index.Files)
        {
            _entries.Add(new ZpaqArchiveEntry(this, file, isNew: false));
        }

        if (Mode is not ZpaqArchiveMode.Read)
        {
            _writer = new ZpaqArchiveWriter(_stream, content.Start, _index.EndPosition, _source?.Cipher ?? _newCipher, content.CompressionOptions, _index);
        }
    }

    /// <summary>Opens a ZPAQ archive from a seekable stream, and reads its index asynchronously: the synchronous methods of the stream that read it are not used.</summary>
    /// <param name="stream">The archive, or its first part. It must be readable and seekable.</param>
    /// <param name="options">The options, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="zpaqOptions">The version to read, or <see langword="null"/> for the latest one.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable or not seekable, or the archive does not have the requested version.</exception>
    /// <exception cref="InvalidDataException">The stream is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    public static Task<ZpaqArchive> CreateAsync(Stream stream, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        return CreateAsync(async: true, stream, options, zpaqOptions, leaveOpen, defaultEntryName: null, cancellationToken).AsTask();
    }

    /// <summary>Opens a ZPAQ archive from a stream, to read it, create it or add a version to it, and reads its index asynchronously.</summary>
    /// <param name="stream">The archive. It must be seekable.</param>
    /// <param name="mode">The mode.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <param name="readerOptions">The options to read the archive, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="compressionOptions">The options to write the archive, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="ArgumentException"><paramref name="stream"/> does not support the mode.</exception>
    /// <exception cref="InvalidDataException">The stream is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive cannot be updated: it is a streaming archive, an index or a part of a multi-part archive, or the options change its encryption.</exception>
    public static Task<ZpaqArchive> CreateAsync(Stream stream, ZpaqArchiveMode mode, bool leaveOpen = false, ArchiveReaderOptions? readerOptions = null, ZpaqCompressionOptions? compressionOptions = null, CancellationToken cancellationToken = default)
    {
        return CreateAsync(async: true, stream, mode, leaveOpen, readerOptions, compressionOptions, fileTarget: null, cancellationToken).AsTask();
    }

    internal static async ValueTask<ZpaqArchive> CreateAsync(bool async, Stream stream, ArchiveReaderOptions? options, ZpaqReaderOptions? zpaqOptions, bool leaveOpen, string? defaultEntryName, CancellationToken cancellationToken)
    {
        return new ZpaqArchive(await ReadAsync(async, stream, options, zpaqOptions, leaveOpen, defaultEntryName, cancellationToken).ConfigureAwait(false));
    }

    internal static async ValueTask<ZpaqArchive> CreateAsync(bool async, Stream stream, ZpaqArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, ZpaqCompressionOptions? compressionOptions, ArchiveFileTarget? fileTarget, CancellationToken cancellationToken)
    {
        return new ZpaqArchive(await ReadAsync(async, stream, mode, leaveOpen, readerOptions, compressionOptions, cancellationToken).ConfigureAwait(false)) { FileTarget = fileTarget };
    }

    private static async ValueTask<Content> ReadAsync(bool async, Stream stream, ArchiveReaderOptions? options, ZpaqReaderOptions? zpaqOptions, bool leaveOpen, string? defaultEntryName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
            throw new ArgumentException("The stream must be readable and seekable.", nameof(stream));

        zpaqOptions ??= new ZpaqReaderOptions();
        if (zpaqOptions.Version < 1)
            throw new ArgumentException("The number of the version must be at least 1.", nameof(zpaqOptions));

        cancellationToken.ThrowIfCancellationRequested();
        options ??= new ArchiveReaderOptions();
        if (options.VolumeResolver is { } resolver)
        {
            stream = new ConcatenatedStream(stream, resolver, leaveOpen);
            leaveOpen = false;
        }

        return await ReadContentAsync(async, stream, ZpaqArchiveMode.Read, options, zpaqOptions, new ZpaqCompressionOptions(), leaveOpen, defaultEntryName, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<Content> ReadAsync(bool async, Stream stream, ZpaqArchiveMode mode, bool leaveOpen, ArchiveReaderOptions? readerOptions, ZpaqCompressionOptions? compressionOptions, CancellationToken cancellationToken)
    {
        if (mode is ZpaqArchiveMode.Read)
            return await ReadAsync(async, stream, readerOptions, zpaqOptions: null, leaveOpen, defaultEntryName: null, cancellationToken).ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(stream);
        if (mode is not (ZpaqArchiveMode.Create or ZpaqArchiveMode.Update))
            throw new ArgumentOutOfRangeException(nameof(mode));

        if (!stream.CanWrite || !stream.CanSeek || (mode is ZpaqArchiveMode.Update && !stream.CanRead))
            throw new ArgumentException(mode is ZpaqArchiveMode.Create ? "The stream must be writable and seekable." : "The stream must be readable, writable and seekable.", nameof(stream));

        cancellationToken.ThrowIfCancellationRequested();
        readerOptions ??= new ArchiveReaderOptions();
        compressionOptions = compressionOptions?.Clone() ?? new ZpaqCompressionOptions();
        if (mode is ZpaqArchiveMode.Create || stream.Length <= stream.Position)
        {
            var password = compressionOptions.Password ?? (mode is ZpaqArchiveMode.Update ? readerOptions.Password : null);
            return new Content
            {
                Mode = mode,
                Stream = stream,
                Start = stream.Position,
                LeaveOpen = leaveOpen,
                CompressionOptions = compressionOptions,
                Index = new ZpaqIndex(),
                NewCipher = password is null ? null : ZpaqCipher.Create(password, ZpaqCipher.CreateSalt()),
            };
        }

        if (readerOptions.VolumeResolver is not null)
            throw new NotSupportedException("A multi-part ZPAQ archive cannot be updated.");

        if (compressionOptions.Password is { } newPassword)
        {
            if (readerOptions.Password is { } currentPassword && !string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
                throw new NotSupportedException("The password of a ZPAQ archive cannot be changed by an update.");

            readerOptions = readerOptions.Clone();
            readerOptions.Password = newPassword;
        }

        return await ReadContentAsync(async, stream, mode, readerOptions, new ZpaqReaderOptions(), compressionOptions, leaveOpen, defaultEntryName: null, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<Content> ReadContentAsync(bool async, Stream stream, ZpaqArchiveMode mode, ArchiveReaderOptions options, ZpaqReaderOptions zpaqOptions, ZpaqCompressionOptions compressionOptions, bool leaveOpen, string? defaultEntryName, CancellationToken cancellationToken)
    {
        var start = stream.Position;
        ZpaqSource? source = null;
        try
        {
            source = await ZpaqSource.CreateAsync(stream, options.Password, leaveOpen: true, async, cancellationToken).ConfigureAwait(false);
            var index = await ZpaqIndexReader.ReadAsync(source, options, zpaqOptions, defaultEntryName ?? DefaultEntryName, async, cancellationToken).ConfigureAwait(false);
            if (mode is ZpaqArchiveMode.Update)
            {
                if (index.IsStreaming)
                    throw new NotSupportedException("A streaming ZPAQ archive, which has no version, cannot be updated.");

                if (index.IsIndex)
                    throw new NotSupportedException("The index of a ZPAQ archive cannot be updated without the archive.");

                if (compressionOptions.Password is not null && source.Cipher is null)
                    throw new NotSupportedException("A ZPAQ archive that is not encrypted cannot be encrypted by an update.");
            }

            return new Content
            {
                Mode = mode,
                Stream = stream,
                Start = start,
                LeaveOpen = leaveOpen,
                CompressionOptions = compressionOptions,
                Source = source,
                Index = index,
                MaxMemoryUsage = options.MaxMemoryUsage,
            };
        }
        catch
        {
            source?.Dispose();
            if (!leaveOpen)
            {
                stream.Dispose();
            }

            throw;
        }
    }

    /// <inheritdoc/>
    public override ArchiveFormat Format => ArchiveFormat.Zpaq;

    /// <summary>Gets the mode of the archive.</summary>
    public ZpaqArchiveMode Mode { get; }

    /// <summary>
    /// Gets the entries of the version that is read, or of the version that is written. The directories come first, then the files in the order of their content,
    /// so that reading them in this order decodes each block once.
    /// </summary>
    public new IReadOnlyList<ZpaqArchiveEntry> Entries => _entries;

    /// <summary>
    /// Gets the versions of the archive, from the oldest one. The list includes the versions that follow <see cref="Version"/>.
    /// It is empty for a streaming archive, which has no version.
    /// </summary>
    public IReadOnlyList<ZpaqArchiveVersion> Versions => _index.Versions;

    /// <summary>Gets the version whose entries are read, or <see langword="null"/> when the archive has no version, or none at the date of <see cref="ZpaqReaderOptions.UntilDate"/>.</summary>
    public ZpaqArchiveVersion? Version => _index.Version;

    /// <summary>
    /// Gets a value indicating whether the archive is the index of another archive (the <c>-index</c> switch of zpaq): it
    /// lists the entries without their content.
    /// </summary>
    public bool IsIndex => _index.IsIndex;

    /// <summary>Gets a value indicating whether the archive is encrypted with AES-256.</summary>
    public bool IsEncrypted => (_source?.Cipher ?? _newCipher) is not null;

    /// <summary>Gets the entry whose full name is <paramref name="entryName"/> (an ordinal comparison), or <see langword="null"/> when there is none.</summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public new ZpaqArchiveEntry? GetEntry(string entryName) => (ZpaqArchiveEntry?)base.GetEntry(entryName);

    private protected override IReadOnlyList<ArchiveEntry> GetEntries() => _entries;

    private protected override void ThrowIfIncomplete()
    {
        if (IsIndex)
            throw CreateIndexException();

        if (_entries.Exists(entry => entry.IsNew))
            throw new InvalidOperationException("The new entries of the ZPAQ archive can be read once the archive is disposed.");
    }

    private protected override bool TryExtractInParallel(ArchiveExtractor extractor, ArchiveExtractionOptions options, CancellationToken cancellationToken)
    {
        return TryExtractInParallel(extractor, options.MaxDegreeOfParallelism, cancellationToken);
    }

    /// <summary>Extracts the entries in order, while other threads decode the blocks.</summary>
    internal bool TryExtractInParallel(ArchiveExtractor extractor, int maxDegreeOfParallelism, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var scope = _reader?.StartPrefetching(_entries.Select(entry => entry.Item), maxDegreeOfParallelism);
        if (scope is null)
            return false;

        foreach (var entry in _entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            extractor.Extract(entry);
        }

        return true;
    }

    private static InvalidDataException CreateIndexException() => new("The ZPAQ archive is the index of another archive: it does not have the content of the entries.");

    internal Stream OpenEntry(ZpaqArchiveEntry entry)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (IsIndex && entry.Item.Fragments.Length > 0)
            throw CreateIndexException();

        return _reader!.Open(entry.Item);
    }

    /// <summary>What the constructors need: the stream is read before them, synchronously or not.</summary>
    private sealed class Content
    {
        public required ZpaqArchiveMode Mode { get; init; }

        public required Stream Stream { get; init; }

        /// <summary>Gets the position of the archive in the stream.</summary>
        public required long Start { get; init; }

        public required bool LeaveOpen { get; init; }

        public required ZpaqIndex Index { get; init; }

        public required ZpaqCompressionOptions CompressionOptions { get; init; }

        /// <summary>Gets the data to read, or <see langword="null"/> for a new archive.</summary>
        public ZpaqSource? Source { get; init; }

        /// <summary>Gets the encryption of a new archive.</summary>
        public ZpaqCipher? NewCipher { get; init; }

        public long MaxMemoryUsage { get; init; }
    }
}
