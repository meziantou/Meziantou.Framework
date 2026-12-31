using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Text;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// Extracts the folders of an archive on several threads: they are independent. The entries of a folder are extracted in
/// order by one thread. The directories and the links are created on the calling thread, before and after the files: no link
/// is created while files are written.
/// </summary>
[SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "TryCreate returns false on the platforms without threads")]
internal sealed class SevenZipParallelExtractor
{
    private readonly int _maxWorkers;
    private readonly long _maxMemoryUsage;
    private readonly List<SevenZipArchiveEntry> _entriesWithoutContent = [];
    private readonly List<Group> _groups = [];
    private readonly Dictionary<SevenZipFolder, Group> _groupsByFolder = [];
    private readonly Lock _sourceLock = new();

    // Protected by the monitor of _scheduler
    private readonly object _scheduler = new();
    private int _nextGroup;
    private int _runningGroups;
    private long _memoryUsage;
    private int _failedGroup = int.MaxValue;
    private ExceptionDispatchInfo? _exception;

    private SevenZipParallelExtractor(int maxWorkers, long maxMemoryUsage)
    {
        _maxWorkers = maxWorkers;
        _maxMemoryUsage = maxMemoryUsage;
    }

    /// <summary>Prepares the extraction of entries, when several folders can be extracted at the same time.</summary>
    /// <param name="entries">The entries of the archive.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads.</param>
    /// <param name="maxMemoryUsage">The memory that the decoders of all the threads can use.</param>
    /// <param name="extractor">The extractor, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the entries must be extracted one after the other.</returns>
    public static bool TryCreate(IReadOnlyList<SevenZipArchiveEntry> entries, int maxDegreeOfParallelism, long maxMemoryUsage, [NotNullWhen(true)] out SevenZipParallelExtractor? extractor)
    {
        extractor = null;
        if (maxDegreeOfParallelism <= 1 || OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
            return false;

        var result = new SevenZipParallelExtractor(maxDegreeOfParallelism, maxMemoryUsage);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            // The last of the entries that have the same path must be the one that stays
            if (!IsSimplePath(entry.FullName) || GetComparisonKey(entry.FullName.TrimEnd('/')) is not { } key || !paths.Add(key))
                return false;

            if (entry.Item.Folder is not { } folder)
            {
                result._entriesWithoutContent.Add(entry);
                continue;
            }

            if (!result._groupsByFolder.TryGetValue(folder, out var group))
            {
                group = new Group(result._groups.Count, SevenZipFolderDecoder.GetMemoryUsage(folder));
                result._groups.Add(group);
                result._groupsByFolder.Add(folder, group);
            }

            group.Entries.Add(entry);
        }

        if (result._groups.Count < 2)
            return false;

        extractor = result;
        return true;
    }

    /// <summary>Gets whether a path cannot be written in another way, so that comparing the text of two paths compares the files.</summary>
    private static bool IsSimplePath(string path)
    {
        foreach (var range in path.AsSpan().TrimEnd('/').Split('/'))
        {
            // Windows ignores the dots and the spaces at the end of a name
            var name = path.AsSpan()[range];
            if (name.IsEmpty || name[^1] is '.' or ' ' || name.ContainsAny('\\', '\0'))
                return false;

            // The names that contain these characters, or the control characters, are changed on Windows
            if (OperatingSystem.IsWindows() && (name.ContainsAny(":*?\"<>|") || name.ContainsAnyInRange('\0', '\u001F')))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Gets a text that is the same, ignoring the case, for two paths of the same file, or <see langword="null"/> when it cannot be
    /// computed. The file systems of Apple ignore the way the characters are composed (<c>&#xE9;</c>, or <c>e</c> and an accent)
    /// and fold the case of whole strings (<c>&#xDF;</c> is <c>ss</c>). A few different files have the same text too, such as
    /// <c>x&#xB2;</c> and <c>x2</c>: the entries are then extracted by a single thread.
    /// </summary>
    [SuppressMessage("Globalization", "MFGS0001:Do not depend on ICU", Justification = "The method returns null when the normalization is not available")]
    private static string? GetComparisonKey(string path)
    {
        if (Ascii.IsValid(path) || !(OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS()))
            return path;

        // In the invariant globalization mode, every string is reported as normalized
        if ("e\u0301".IsNormalized(NormalizationForm.FormC))
            return null;

        try
        {
            return path.Normalize(NormalizationForm.FormKD).ToUpperInvariant().Replace("\u00DF", "SS", StringComparison.Ordinal).Replace("\u1E9E", "SS", StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            // The name has a lone surrogate
            return null;
        }
    }

    /// <summary>Gets the decoder of the thread that extracts a folder.</summary>
    public SevenZipCursorSlot? GetSlot(SevenZipFolder folder) => _groupsByFolder.TryGetValue(folder, out var group) ? group.Slot : null;

    public void Extract(ArchiveExtractor extractor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var entry in _entriesWithoutContent)
        {
            extractor.Extract(entry);
        }

        using (var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            var workers = Math.Min(_maxWorkers, _groups.Count);
            Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ => ExtractGroups(extractor, cancellationTokenSource));
        }

        _exception?.Throw();
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var group in _groups)
        {
            foreach (var link in group.Links)
            {
                extractor.Extract(link);
            }
        }
    }

    private void ExtractGroups(ArchiveExtractor extractor, CancellationTokenSource cancellationTokenSource)
    {
        var memoryPool = new PpmdMemoryPool();
        while (TryStartGroup(memoryPool, cancellationTokenSource.Token) is { } group)
        {
            try
            {
                using var slot = new SevenZipCursorSlot { SourceLock = _sourceLock, PpmdMemoryPool = memoryPool, MaxDictionaryMemory = group.MaxDictionaryMemory, CancellationToken = cancellationTokenSource.Token };
                group.Slot = slot;
                foreach (var entry in group.Entries)
                {
                    cancellationTokenSource.Token.ThrowIfCancellationRequested();

                    // Reading the target keeps it in the entry: the content is not decoded again when the link is created
                    if (entry.LinkTarget is not null)
                    {
                        group.Links.Add(entry);
                    }
                    else
                    {
                        extractor.ExtractFile(entry, entry.Open, cancellationTokenSource.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
            {
                // Another folder failed, or the caller canceled the extraction
            }
            catch (Exception ex)
            {
                SetFailure(group, ex);
                cancellationTokenSource.Cancel();
            }
            finally
            {
                group.Slot = null;
                EndGroup(group);
            }
        }
    }

    /// <summary>Gets the next folder to extract, once its decoders fit in the memory that the other ones leave.</summary>
    private Group? TryStartGroup(PpmdMemoryPool memoryPool, CancellationToken cancellationToken)
    {
        lock (_scheduler)
        {
            while (true)
            {
                if (_nextGroup == _groups.Count || cancellationToken.IsCancellationRequested)
                    return null;

                var group = _groups[_nextGroup];

                // The dictionaries grow in arrays of the pool when there is enough memory; otherwise, they are allocated at once.
                // A folder with a dictionary of unknown size is extracted alone, with all the memory: with less memory, its
                // extraction could fail when several threads are used only
                var usage = group.MemoryUsage;
                var minMemory = usage.Dictionaries + usage.Buffers;
                if (usage.HasUnknownDictionary)
                {
                    minMemory = Math.Max(minMemory, Math.Min(_maxMemoryUsage, long.MaxValue - usage.Buffers) + usage.Buffers);
                }

                var availableMemory = _runningGroups is 0 ? Math.Max(minMemory, _maxMemoryUsage) : _maxMemoryUsage - _memoryUsage;
                if (availableMemory >= minMemory)
                {
                    _nextGroup++;
                    _runningGroups++;
                    group.ReservedMemory = Math.Min(availableMemory, Math.Max(minMemory, usage.PeakDictionaries + usage.Buffers));
                    _memoryUsage += group.ReservedMemory;
                    return group;
                }

                memoryPool.Clear();
                Monitor.Wait(_scheduler);
            }
        }
    }

    private void EndGroup(Group group)
    {
        lock (_scheduler)
        {
            _runningGroups--;
            _memoryUsage -= group.ReservedMemory;
            Monitor.PulseAll(_scheduler);
        }
    }

    /// <summary>Keeps the error of the first folder, the one that an extraction in order is the most likely to report.</summary>
    private void SetFailure(Group group, Exception exception)
    {
        lock (_scheduler)
        {
            if (group.Index < _failedGroup)
            {
                _failedGroup = group.Index;
                _exception = ExceptionDispatchInfo.Capture(exception);
            }
        }
    }

    /// <summary>The entries of a folder.</summary>
    private sealed class Group(int index, SevenZipMemoryUsage memoryUsage)
    {
        public int Index { get; } = index;

        public SevenZipMemoryUsage MemoryUsage { get; } = memoryUsage;

        /// <summary>Gets or sets the memory that the decoders of the folder can use, while it is extracted.</summary>
        public long ReservedMemory { get; set; }

        public long MaxDictionaryMemory => ReservedMemory - MemoryUsage.Buffers;

        public List<SevenZipArchiveEntry> Entries { get; } = [];

        public List<SevenZipArchiveEntry> Links { get; } = [];

        /// <summary>Gets or sets the decoder of the thread that extracts the folder.</summary>
        public SevenZipCursorSlot? Slot { get; set; }
    }
}
