using System.Diagnostics;
using System.IO.Enumeration;
using Meziantou.Framework.Globbing.Internals;

namespace Meziantou.Framework.Globbing;

/// <summary>Provides a base class for enumerating file system entries that match a glob pattern.</summary>
/// <typeparam name="T">The type of objects to enumerate.</typeparam>
/// <remarks>
///     The enumeration does not go into the directories that are symbolic links or junctions, unless
///     <see cref="GlobEnumerationOptions.FollowDirectoryLinks"/> is set.
/// </remarks>
public abstract class GlobFileSystemEnumerator<T> : FileSystemEnumerator<T>
{
    private readonly IGlobEvaluatable _glob;
    private readonly bool _includeDirectories;
    private readonly bool _followDirectoryLinks;

    // The path of the root directory relative to the directory the pattern is evaluated against, ending with a '/',
    // such as "src/". The pattern matches this prefix followed by the path of the entry relative to the root.
    private readonly string? _matchPrefix;
    private char[]? _matchBuffer;

    // A collection created from gitignore content matches every path below an excluded directory. Each directory is
    // resolved once, when deciding whether to recurse into it, and its entries reuse the result instead of
    // evaluating every ancestor again.
    private readonly GlobCollection? _gitIgnore;
    private Dictionary<string, bool>? _pendingDirectories;
    private string? _currentDirectory;
    private bool _currentDirectoryIgnored;

    // Whether the gitignore content excludes the root directory, which is only possible with a prefix
    private readonly bool _rootDirectoryIgnored;

    /// <summary>Initializes a new instance of the <see cref="GlobFileSystemEnumerator{T}"/> class.</summary>
    /// <param name="glob">The glob pattern to match against.</param>
    /// <param name="directory">The directory to enumerate.</param>
    /// <param name="options">Options for controlling enumeration behavior.</param>
    protected GlobFileSystemEnumerator(IGlobEvaluatable glob, string directory, EnumerationOptions? options = null)
        : this(glob, directory, options, includeDirectories: true, matchPrefix: null)
    {
    }

    private protected GlobFileSystemEnumerator(IGlobEvaluatable glob, string directory, EnumerationOptions? options, bool includeDirectories, string? matchPrefix)
        : base(directory, options)
    {
        _glob = glob;
        _includeDirectories = includeDirectories;
        _followDirectoryLinks = options is GlobEnumerationOptions { FollowDirectoryLinks: true };
        _matchPrefix = matchPrefix;
        _gitIgnore = glob is GlobCollection { IsGitIgnore: true } gitIgnore ? gitIgnore : null;
        _rootDirectoryIgnored = matchPrefix is not null && _gitIgnore is not null && _gitIgnore.IsMatch(matchPrefix, [], PathItemType.Directory);
    }

    protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry)
    {
        if (!base.ShouldRecurseIntoEntry(ref entry))
            return false;

        bool canContainMatch;
        if (_gitIgnore is not null)
        {
            canContainMatch = ShouldRecurseIntoGitIgnoreEntry(ref entry);
        }
        else if (_matchPrefix is null)
        {
            canContainMatch = _glob.IsPartialMatch(ref entry);
        }
        else
        {
            canContainMatch = _glob.IsPartialMatch(GetMatchPath(ref entry), []);
        }

        return canContainMatch && (_followDirectoryLinks || !IsLink(ref entry));

        static bool IsLink(ref FileSystemEntry entry)
        {
            var attributes = entry.Attributes;
            return attributes.HasFlag(FileAttributes.ReparsePoint) && FileSystemLink.IsLink(entry.ToFullPath(), attributes);
        }
    }

    protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
    {
        if (entry.IsDirectory && (!_includeDirectories || !_glob.CanMatchDirectories))
            return false;

        if (!entry.IsDirectory && !_glob.CanMatchFiles)
            return false;

        if (!base.ShouldIncludeEntry(ref entry))
            return false;

        if (_gitIgnore is not null)
        {
            return IsCurrentDirectoryIgnored(ref entry)
                || GetGitIgnoreMatch(ref entry, entry.IsDirectory ? PathItemType.Directory : PathItemType.File) is GlobMode.Include;
        }

        if (_matchPrefix is null)
            return _glob.IsMatch(ref entry);

        return _glob.IsMatch(GetMatchPath(ref entry), [], entry.IsDirectory ? PathItemType.Directory : PathItemType.File);
    }

    private ReadOnlySpan<char> GetMatchPath(ref FileSystemEntry entry)
    {
        var prefix = _matchPrefix.AsSpan();
        var directory = Glob.GetRelativeDirectory(ref entry);
        var fileName = entry.FileName;
        var length = prefix.Length + directory.Length + (directory.IsEmpty ? 0 : 1) + fileName.Length;
        if (_matchBuffer is null || _matchBuffer.Length < length)
        {
            _matchBuffer = new char[Math.Max(length, (_matchBuffer?.Length ?? 128) * 2)];
        }

        var buffer = _matchBuffer.AsSpan();
        prefix.CopyTo(buffer);
        var index = prefix.Length;
        if (!directory.IsEmpty)
        {
            // Some dialects only read a '/' as a separator, and the names cannot hold the one of the operating system
            directory.Replace(buffer[index..], Path.DirectorySeparatorChar, '/');
            index += directory.Length;
            buffer[index] = '/';
            index++;
        }

        fileName.CopyTo(buffer[index..]);
        return buffer[..length];
    }

    private bool ShouldRecurseIntoGitIgnoreEntry(ref FileSystemEntry entry)
    {
        Debug.Assert(_gitIgnore is not null);

        var ignored = IsCurrentDirectoryIgnored(ref entry) || GetGitIgnoreMatch(ref entry, PathItemType.Directory) is GlobMode.Include;
        var canContainMatch = _matchPrefix is null
            ? _gitIgnore.IsGitIgnorePartialMatch(Glob.GetRelativeDirectory(ref entry), entry.FileName, ignored)
            : _gitIgnore.IsGitIgnorePartialMatch(GetMatchPath(ref entry), [], ignored);
        if (!canContainMatch)
            return false;

        (_pendingDirectories ??= new(StringComparer.Ordinal))[entry.ToFullPath()] = ignored;
        return true;
    }

    private GlobMode? GetGitIgnoreMatch(ref FileSystemEntry entry, PathItemType itemType)
    {
        Debug.Assert(_gitIgnore is not null);

        return _matchPrefix is null
            ? _gitIgnore.GetLastMatch(Glob.GetRelativeDirectory(ref entry), entry.FileName, itemType)
            : _gitIgnore.GetLastMatch(GetMatchPath(ref entry), [], itemType);
    }

    // Whether the directory that holds the entry, or one of its ancestors, is excluded by the gitignore content
    private bool IsCurrentDirectoryIgnored(ref FileSystemEntry entry)
    {
        Debug.Assert(_gitIgnore is not null);

        var directory = entry.Directory;
        if (_currentDirectory is null || !directory.SequenceEqual(_currentDirectory))
        {
            _currentDirectory = directory.ToString();
            if (directory.Length == entry.RootDirectory.Length)
            {
                _currentDirectoryIgnored = _rootDirectoryIgnored;
            }
            else if (_pendingDirectories is not null && _pendingDirectories.Remove(_currentDirectory, out var ignored))
            {
                _currentDirectoryIgnored = ignored;
            }
            else
            {
                // A derived class decided to go into a directory on its own
                _currentDirectoryIgnored = _gitIgnore.IsMatch(string.Concat(_matchPrefix, Glob.GetRelativeDirectory(ref entry)), [], PathItemType.Directory);
            }
        }

        return _currentDirectoryIgnored;
    }
}

/// <summary>Enumerates file system entries that match a glob pattern, returning full paths as strings.</summary>
public sealed class GlobFileSystemEnumerator : GlobFileSystemEnumerator<string>
{
    /// <summary>Initializes a new instance of the <see cref="GlobFileSystemEnumerator"/> class.</summary>
    /// <param name="glob">The glob pattern to match against.</param>
    /// <param name="directory">The directory to enumerate.</param>
    /// <param name="options">Options for controlling enumeration behavior.</param>
    public GlobFileSystemEnumerator(IGlobEvaluatable glob, string directory, EnumerationOptions? options = null)
        : base(glob, directory, options)
    {
    }

    /// <summary>Transforms a file system entry into its full path string representation.</summary>
    /// <param name="entry">The file system entry to transform.</param>
    /// <returns>The full path of the file system entry.</returns>
    protected override string TransformEntry(ref FileSystemEntry entry)
    {
        return entry.ToFullPath();
    }
}
