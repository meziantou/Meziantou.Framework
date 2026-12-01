using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>Shares the directories of a scan between several tasks that enumerate them.</summary>
/// <remarks>
/// A task enumerates the subdirectories it discovers depth-first, and only gives one away when another task has nothing to
/// enumerate. Most directories are therefore enumerated without any synchronization, and few of them are in memory at once.
/// </remarks>
internal sealed class DirectoryWalker<T> : IDisposable
    where T : struct, IEnabledScannersArray
{
    // The file systems barely enumerate faster with more tasks, while the CPU time keeps increasing
    private const int MaxDegreeOfParallelism = 8;

    private readonly string _rootDirectory;
    private readonly ScannerOptions _options;
    private readonly ConcurrentStack<PendingDirectory> _sharedDirectories = new();
    private readonly SemaphoreSlim _sharedDirectoryCount = new(0);
    private readonly int _taskCount;

    // The directories that are shared, or that a task holds in its own stack or is enumerating
    private int _pendingDirectoryCount = 1;
    private int _idleTaskCount;

    public DirectoryWalker(string rootDirectory, ScannerOptions options, int taskCount)
    {
        _rootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _options = options;
        _taskCount = taskCount;
        _sharedDirectories.Push(new PendingDirectory(_rootDirectory, ParentRules: null));
        _sharedDirectoryCount.Release();
    }

    /// <summary>Gets the number of tasks to enumerate the directories with, which is 1 unless the code that filters the files is known to be thread-safe.</summary>
    /// <remarks>The predicates of the options and the custom scanners have always been called by one task at a time.</remarks>
    public static int GetTaskCount(ScannerOptions options, int degreeOfParallelism)
    {
        if (!options.UsesDefaultFileSystem || !options.RecurseSubdirectories || options.ShouldScanFilePredicate is not null || options.ShouldRecursePredicate is not null)
            return 1;

        foreach (var scanner in options.EnabledScanners)
        {
            if (scanner.GetType().Assembly != typeof(DependencyScanner).Assembly)
                return 1;
        }

        return Math.Min(Math.Min(degreeOfParallelism, Environment.ProcessorCount), MaxDegreeOfParallelism);
    }

    /// <summary>Enumerates directories until none is left. Must be called by exactly as many tasks as the walker was created for.</summary>
    public async Task WalkAsync(Func<FileToScan<T>, ValueTask> onFile, CancellationToken cancellationToken)
    {
        var directories = new Stack<PendingDirectory>();
        while (true)
        {
            if (!directories.TryPop(out var directory))
            {
                Interlocked.Increment(ref _idleTaskCount);
                await _sharedDirectoryCount.WaitAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Decrement(ref _idleTaskCount);

                // Nothing is shared only when every directory has been enumerated
                if (!_sharedDirectories.TryPop(out directory))
                    return;
            }

            using (var enumerator = CreateEnumerator(directory, directories))
            {
                while (enumerator is not null && enumerator.MoveNext())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await onFile(enumerator.Current).ConfigureAwait(false);
                }
            }

            if (Interlocked.Decrement(ref _pendingDirectoryCount) is 0)
            {
                _sharedDirectoryCount.Release(_taskCount);
            }
        }
    }

    private ScannerFileEnumerator<T>? CreateEnumerator(PendingDirectory directory, Stack<PendingDirectory> directories)
    {
        try
        {
            return new ScannerFileEnumerator<T>(directory.Path, _rootDirectory, _options, GetRules(directory), (path, rules) => Add(new PendingDirectory(path, rules), directories));
        }
        catch (DirectoryNotFoundException) when (!ReferenceEquals(directory.Path, _rootDirectory))
        {
            // The directory was deleted since its parent was enumerated, which a recursive enumeration ignores
            return null;
        }
    }

    private GitIgnoreDirectory? GetRules(PendingDirectory directory)
    {
        if (!_options.ExcludeGitIgnoredFiles)
            return null;

        return ReferenceEquals(directory.Path, _rootDirectory) ? GitIgnoreRules.GetRootDirectory(directory.Path) : GitIgnoreRules.GetSubdirectory(directory.Path, directory.ParentRules);
    }

    private void Add(PendingDirectory directory, Stack<PendingDirectory> directories)
    {
        Interlocked.Increment(ref _pendingDirectoryCount);
        if (Volatile.Read(ref _idleTaskCount) > 0 && _sharedDirectories.IsEmpty)
        {
            _sharedDirectories.Push(directory);
            _sharedDirectoryCount.Release();
        }
        else
        {
            directories.Push(directory);
        }
    }

    public void Dispose()
    {
        _sharedDirectoryCount.Dispose();
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PendingDirectory(string Path, GitIgnoreDirectory? ParentRules);
}
