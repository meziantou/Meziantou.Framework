using System.Diagnostics;
using System.IO.Enumeration;
using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>Enumerates the files of a directory on the physical disk, with the scanners that apply to each of them.</summary>
/// <remarks>
/// Symbolic links and other reparse points to directories are never followed, so a link cannot make the scan loop or
/// leave the root. A symbolic link to a file is only scanned when its target is inside the root, because updating its
/// dependencies writes to the target.
/// </remarks>
internal sealed class ScannerFileEnumerator<T> : FileSystemEnumerator<FileToScan<T>>
    where T : struct, IEnabledScannersArray
{
    private static readonly FileSystemEntryPredicate TruePredicate = (ref FileSystemEntry entry) => true;

    private T _scanners;
    private readonly string _rootDirectory;
    private readonly ScannerOptions _options;
    private readonly FileSystemEntryPredicate _shouldScan;
    private readonly FileSystemEntryPredicate _shouldRecurse;
    private readonly Action<string, GitIgnoreDirectory?>? _onSubdirectory;

    // The rules of the parent of each directory that is waiting to be enumerated, when the git-ignored files are excluded
    private readonly Dictionary<string, GitIgnoreDirectory?>? _pendingDirectories;
    private string? _currentDirectory;
    private GitIgnoreDirectory? _currentRules;
    private string? _realRootDirectory;

    [SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "FileAttributes doesn't have a named value for 0")]
    private static EnumerationOptions GetEnumerationOptions(ScannerOptions options)
    {
        return new EnumerationOptions
        {
            RecurseSubdirectories = options.RecurseSubdirectories,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = 0,
        };
    }

    public ScannerFileEnumerator(string directory, ScannerOptions options)
        : this(directory, options, options.ExcludeGitIgnoredFiles ? GitIgnoreRules.GetRootDirectory(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))) : null)
    {
    }

    private ScannerFileEnumerator(string directory, ScannerOptions options, GitIgnoreDirectory? rules)
        : base(directory, GetEnumerationOptions(options))
    {
        _rootDirectory = Path.GetFullPath(directory);
        _options = options;
        _shouldScan = options.ShouldScanFilePredicate ?? TruePredicate;
        _shouldRecurse = options.ShouldRecursePredicate ?? TruePredicate;
        if (options.ExcludeGitIgnoredFiles)
        {
            _pendingDirectories = new Dictionary<string, GitIgnoreDirectory?>(StringComparer.Ordinal);
            _currentRules = rules;
        }
    }

    /// <summary>Enumerates one directory of a scan, giving the subdirectories to recurse into to <paramref name="onSubdirectory"/> instead of enumerating them.</summary>
    public ScannerFileEnumerator(string directory, string rootDirectory, ScannerOptions options, GitIgnoreDirectory? rules, Action<string, GitIgnoreDirectory?> onSubdirectory)
        : this(directory, options, rules)
    {
        _rootDirectory = rootDirectory;
        _onSubdirectory = onSubdirectory;
    }

    protected override FileToScan<T> TransformEntry(ref FileSystemEntry entry)
    {
        Debug.Assert(!_scanners.IsEmpty, "Scanners is empty");
        return new FileToScan<T>(_scanners, entry.ToFullPath());
    }

    protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
    {
        if (entry.IsDirectory)
            return false;

        if (!_shouldScan(ref entry))
            return false;

        // When the directories are enumerated separately, the root of the entry is not the root of the scan
        var rootDirectory = _onSubdirectory is null ? entry.RootDirectory : _rootDirectory;
        var scanners = new T();
        for (var i = 0; i < _options.EnabledScanners.Length; i++)
        {
            bool shouldScan;
            try
            {
                shouldScan = _options.EnabledScanners[i].ShouldScanFile(new CandidateFileContext(rootDirectory, entry.Directory, entry.FileName));
            }
            catch (Exception ex)
            {
                if (!IsGitIgnored(ref entry, PathItemType.File))
                {
                    _options.OnFileScanFailed?.Invoke(entry.ToFullPath(), ex);
                }

                return false;
            }

            if (shouldScan)
            {
                scanners.Set(i);
            }
        }

        if (scanners.IsEmpty)
            return false;

        // Most files have no scanner, so the rules are evaluated last
        if (IsGitIgnored(ref entry, PathItemType.File))
            return false;

        if (IsReparsePoint(ref entry) && !IsLinkTargetInRootDirectory(entry.ToFullPath()))
            return false;

        _scanners = scanners;
        return true;
    }

    protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry)
    {
        if (IsReparsePoint(ref entry))
            return false;

        if (!_shouldRecurse(ref entry))
            return false;

        if (IsGitIgnored(ref entry, PathItemType.Directory))
            return false;

        if (_onSubdirectory is null && _pendingDirectories is null)
            return true;

        var path = entry.ToFullPath();
        var rules = _currentRules;
        if (_onSubdirectory is null)
        {
            _pendingDirectories![path] = rules;
            return true;
        }

        // A name that Windows normalizes, such as one that ends with a dot, can only be enumerated from its parent
        if (OperatingSystem.IsWindows() && !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal))
        {
            _pendingDirectories?[path] = rules;
            return true;
        }

        _onSubdirectory(path, rules);
        return false;
    }

    private bool IsGitIgnored(ref FileSystemEntry entry, PathItemType itemType)
    {
        if (_pendingDirectories is null)
            return false;

        // git never lists its own directory, or the file that replaces it in a worktree
        if (entry.FileName is ".git")
            return true;

        // The entries of a directory are enumerated together
        if (_currentDirectory is null || !entry.Directory.SequenceEqual(_currentDirectory))
        {
            _currentDirectory = entry.Directory.ToString();

            // The first directory is not pending: its rules are known
            if (_pendingDirectories.Remove(_currentDirectory, out var parentRules))
            {
                _currentRules = GitIgnoreRules.GetSubdirectory(_currentDirectory, parentRules);
            }
        }

        return _currentRules?.IsIgnored(entry.FileName, itemType) is true;
    }

    private static bool IsReparsePoint(ref FileSystemEntry entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private bool IsLinkTargetInRootDirectory(string path)
    {
        // The root can itself be reached through a link, such as /tmp on macOS, so both sides are resolved
        _realRootDirectory ??= ScanPathUtilities.GetRealPath(_rootDirectory) ?? _rootDirectory;
        var target = ScanPathUtilities.GetRealPath(path);
        return target is not null && ScanPathUtilities.IsUnderDirectory(target, _realRootDirectory);
    }
}
