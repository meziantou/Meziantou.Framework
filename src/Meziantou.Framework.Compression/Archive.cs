using Meziantou.Framework.Compression.Internals;

namespace Meziantou.Framework.Compression;

/// <summary>An archive opened for random access: its entries are known when it is opened, and can be read in any order.</summary>
public abstract class Archive : IDisposable, IAsyncDisposable
{
    private bool _disposed;

    // The first entry of each name, created by the first call to GetEntry
    private Dictionary<string, ArchiveEntry>? _entriesByName;
    private HashSet<string>? _duplicateNames;

    private protected Archive()
    {
    }

    /// <summary>Gets the format of the archive.</summary>
    public abstract ArchiveFormat Format { get; }

    /// <summary>Gets the entries of the archive, in the order of the archive.</summary>
    public IReadOnlyList<ArchiveEntry> Entries => GetEntries();

    private protected bool IsDisposed => _disposed;

    /// <summary>Gets the entry whose full name is <paramref name="entryName"/> (an ordinal comparison), or <see langword="null"/> when there is none.</summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The first entry whose <see cref="ArchiveEntry.FullName"/> is <paramref name="entryName"/>, or <see langword="null"/>.</returns>
    public ArchiveEntry? GetEntry(string entryName)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var entries = _entriesByName ?? IndexEntries();
        return entries.GetValueOrDefault(entryName);
    }

    /// <summary>
    /// Extracts the entries of the archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    public void ExtractToDirectory(string destinationDirectoryName, bool overwriteFiles = false)
    {
        ExtractToDirectory(destinationDirectoryName, new ArchiveExtractionOptions { OverwriteFiles = overwriteFiles });
    }

    /// <summary>
    /// Extracts the entries of the archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="options">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it exceeds a limit of the options.</exception>
    public void ExtractToDirectory(string destinationDirectoryName, ArchiveExtractionOptions options)
    {
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfIncomplete();
        var extractor = new ArchiveExtractor(destinationDirectoryName, options, Format);
        if (options.MaxDegreeOfParallelism <= 1 || !TryExtractInParallel(extractor, options, CancellationToken.None))
        {
            foreach (var entry in Entries)
            {
                extractor.Extract(entry);
            }
        }

        extractor.Complete();
    }

    /// <summary>
    /// Extracts the entries of the archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when every entry is extracted.</returns>
    public Task ExtractToDirectoryAsync(string destinationDirectoryName, bool overwriteFiles = false, CancellationToken cancellationToken = default)
    {
        return ExtractToDirectoryAsync(destinationDirectoryName, new ArchiveExtractionOptions { OverwriteFiles = overwriteFiles }, cancellationToken);
    }

    /// <summary>
    /// Extracts the entries of the archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="options">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when every entry is extracted.</returns>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it exceeds a limit of the options.</exception>
    public async Task ExtractToDirectoryAsync(string destinationDirectoryName, ArchiveExtractionOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfIncomplete();
        var extractor = new ArchiveExtractor(destinationDirectoryName, options, Format);
        if (options.MaxDegreeOfParallelism <= 1 || !await TryExtractInParallelAsync(extractor, options, cancellationToken).ConfigureAwait(false))
        {
            foreach (var entry in Entries)
            {
                await extractor.ExtractAsync(entry, cancellationToken).ConfigureAwait(false);
            }
        }

        extractor.Complete();
    }

    /// <summary>Releases the resources of the archive.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the resources of the archive.</summary>
    /// <returns>A task that completes when the archive is disposed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the resources of the archive.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>Releases the resources of the archive asynchronously.</summary>
    /// <returns>A task that completes when the resources are released.</returns>
    protected virtual ValueTask DisposeAsyncCore()
    {
        Dispose(disposing: true);
        return ValueTask.CompletedTask;
    }

    private protected abstract IReadOnlyList<ArchiveEntry> GetEntries();

    /// <summary>Throws an <see cref="InvalidDataException"/> when a part of the archive is missing, so that extracting it does not omit entries without an error.</summary>
    private protected virtual void ThrowIfIncomplete()
    {
    }

    /// <summary>
    /// Extracts every entry from several threads, as the remarks of <see cref="ArchiveExtractor"/> describe, or returns
    /// <see langword="false"/> without extracting any entry when the archive does not support it. The caller calls
    /// <see cref="ArchiveExtractor.Complete"/>.
    /// </summary>
    private protected virtual bool TryExtractInParallel(ArchiveExtractor extractor, ArchiveExtractionOptions options, CancellationToken cancellationToken) => false;

    /// <summary>The asynchronous version of <see cref="TryExtractInParallel"/>, which must not read the archive synchronously.</summary>
    private protected virtual Task<bool> TryExtractInParallelAsync(ArchiveExtractor extractor, ArchiveExtractionOptions options, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Updates the index of the names after an entry is added at the end of the archive.</summary>
    private protected void OnEntryAdded(ArchiveEntry entry)
    {
        if (_entriesByName is not null && !_entriesByName.TryAdd(entry.FullName, entry))
        {
            _duplicateNames ??= new(StringComparer.Ordinal);
            _duplicateNames.Add(entry.FullName);
        }
    }

    /// <summary>Updates the index of the names after an entry is removed from the archive.</summary>
    private protected void OnEntryRemoved(ArchiveEntry entry)
    {
        var name = entry.FullName;
        if (_entriesByName is null || !_entriesByName.TryGetValue(name, out var indexed) || indexed != entry)
            return;

        _entriesByName.Remove(name);
        if (_duplicateNames is not null && _duplicateNames.Contains(name) && GetEntries().FirstOrDefault(other => string.Equals(other.FullName, name, StringComparison.Ordinal)) is { } next)
        {
            _entriesByName.Add(name, next);
        }
    }

    private Dictionary<string, ArchiveEntry> IndexEntries()
    {
        var entries = GetEntries();
        var result = new Dictionary<string, ArchiveEntry>(entries.Count, StringComparer.Ordinal);
        HashSet<string>? duplicateNames = null;
        foreach (var entry in entries)
        {
            if (!result.TryAdd(entry.FullName, entry))
            {
                duplicateNames ??= new(StringComparer.Ordinal);
                duplicateNames.Add(entry.FullName);
            }
        }

        // Several threads can look for entries at the same time: the index is complete when it is published
        _duplicateNames = duplicateNames;
        Volatile.Write(ref _entriesByName, result);
        return result;
    }
}
