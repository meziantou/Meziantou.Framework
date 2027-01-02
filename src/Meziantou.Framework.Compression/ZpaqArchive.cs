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
public sealed class ZpaqArchive : Archive
{
    /// <summary>The name of the first file of a streaming archive, when neither the archive nor its path gives it.</summary>
    private const string DefaultEntryName = "data";

    private readonly ZpaqSource _source;
    private readonly ZpaqIndex _index;
    private readonly ZpaqContentReader _reader;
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

    private ZpaqArchive((ZpaqSource Source, ZpaqIndex Index, long MaxMemoryUsage) content)
    {
        _source = content.Source;
        _index = content.Index;
        _reader = new ZpaqContentReader(_source, _index, content.MaxMemoryUsage);
        _entries = new List<ZpaqArchiveEntry>(_index.Files.Count);
        foreach (var file in _index.Files)
        {
            _entries.Add(new ZpaqArchiveEntry(this, file));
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

    internal static async ValueTask<ZpaqArchive> CreateAsync(bool async, Stream stream, ArchiveReaderOptions? options, ZpaqReaderOptions? zpaqOptions, bool leaveOpen, string? defaultEntryName, CancellationToken cancellationToken)
    {
        return new ZpaqArchive(await ReadAsync(async, stream, options, zpaqOptions, leaveOpen, defaultEntryName, cancellationToken).ConfigureAwait(false));
    }

    private static async ValueTask<(ZpaqSource Source, ZpaqIndex Index, long MaxMemoryUsage)> ReadAsync(bool async, Stream stream, ArchiveReaderOptions? options, ZpaqReaderOptions? zpaqOptions, bool leaveOpen, string? defaultEntryName, CancellationToken cancellationToken)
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

        var source = await ZpaqSource.CreateAsync(stream, options.Password, leaveOpen, async, cancellationToken).ConfigureAwait(false);
        try
        {
            var index = await ZpaqIndexReader.ReadAsync(source, options, zpaqOptions, defaultEntryName ?? DefaultEntryName, async, cancellationToken).ConfigureAwait(false);
            return (source, index, options.MaxMemoryUsage);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override ArchiveFormat Format => ArchiveFormat.Zpaq;

    /// <summary>
    /// Gets the entries of the version that is read. The directories come first, then the files in the order of their content,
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
    public bool IsEncrypted => _source.Cipher is not null;

    /// <summary>Gets the entry whose full name is <paramref name="entryName"/> (an ordinal comparison), or <see langword="null"/> when there is none.</summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public new ZpaqArchiveEntry? GetEntry(string entryName) => (ZpaqArchiveEntry?)base.GetEntry(entryName);

    private protected override IReadOnlyList<ArchiveEntry> GetEntries() => _entries;

    private protected override void ThrowIfIncomplete()
    {
        if (IsIndex)
            throw CreateIndexException();
    }

    private protected override bool TryExtractInParallel(ArchiveExtractor extractor, ArchiveExtractionOptions options, CancellationToken cancellationToken)
    {
        return TryExtractInParallel(extractor, options.MaxDegreeOfParallelism, cancellationToken);
    }

    /// <summary>Extracts the entries in order, while other threads decode the blocks.</summary>
    internal bool TryExtractInParallel(ArchiveExtractor extractor, int maxDegreeOfParallelism, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var scope = _reader.StartPrefetching(_index.Files, maxDegreeOfParallelism);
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

        return _reader.Open(entry.Item);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reader.Dispose();
            _source.Dispose();
        }

        base.Dispose(disposing);
    }
}
