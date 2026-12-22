using System.Collections.Concurrent;
using System.IO.Enumeration;
using Meziantou.Framework.Globbing.Internals;

namespace Meziantou.Framework.Globbing;

/// <summary>
///     Determines which paths of a git working tree are ignored, as <c>git status</c> and <c>git check-ignore</c> do, and
///     enumerates the files that are not ignored.
/// </summary>
/// <remarks>
///     <para>
///         The patterns come from the <c>.gitignore</c> files of the working tree, the <c>info/exclude</c> file of the
///         repository and the global excludes file, with the precedence git gives them: the <c>.gitignore</c> file of a
///         directory takes precedence over the ones of its parent directories, which take precedence over
///         <c>info/exclude</c>, which takes precedence over the global excludes file.
///     </para>
///     <para>
///         A <c>.gitignore</c> file is read the first time a path of its directory is evaluated, then cached for the
///         lifetime of the instance. Create a new instance to read the files again. The instance can be used from
///         several threads.
///     </para>
///     <para>
///         A file that does not exist is skipped, but one that exists and cannot be read throws an <see cref="IOException"/>
///         or an <see cref="UnauthorizedAccessException"/>: skipping its rules would report ignored files, such as the ones
///         that hold secrets, as not ignored. The file is read again the next time.
///     </para>
///     <para>
///         Nothing is read outside the working tree and its git directory: a <c>.gitignore</c> file that is a symbolic link
///         is skipped, as git does, and so are the ones below a symbolic link to a directory.
///     </para>
///     <para>
///         Only the ignore rules are evaluated: a file that is ignored but already tracked by git is still reported as
///         ignored, and the <c>.git</c> entries are never returned by <see cref="EnumerateFiles(EnumerationOptions?)"/>.
///     </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globbing.Tests/GitIgnoreMatcherTests.cs" ref:region="GitIgnoreMatcher_EnumerateFiles" ref:dedent="true">
/// using var rootDirectory = TemporaryDirectory.Create();
/// rootDirectory.CreateTextFile(".gitignore", "*.log\n");
/// rootDirectory.CreateTextFile("src/.gitignore", "bin/\n!important.log\n");
/// rootDirectory.CreateEmptyFile("src/Program.cs");
/// rootDirectory.CreateEmptyFile("src/bin/App.dll");
/// rootDirectory.CreateEmptyFile("src/trace.log");
/// rootDirectory.CreateEmptyFile("src/important.log");
///
/// var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
///
/// // The .gitignore file of a directory applies to its content, and takes precedence over the parent ones
/// Assert.True(matcher.IsIgnored("src/trace.log"));
/// Assert.False(matcher.IsIgnored("src/important.log"));
///
/// // Enumerate the files that are not ignored. The enumeration does not go into src/bin.
/// var files = matcher.EnumerateFiles()
///     .Select(path =&gt; Path.GetRelativePath(rootDirectory.FullPath, path).Replace('\\', '/'))
///     .Order(StringComparer.Ordinal)
///     .ToList();
///
/// Assert.Equal([".gitignore", "src/.gitignore", "src/Program.cs", "src/important.log"], files);
/// </code>
/// </example>
public sealed class GitIgnoreMatcher
{
    private const string GitIgnoreFileName = ".gitignore";

    // The number of directories without a .gitignore file that are remembered
    internal const int MaxInheritedRulesCount = 4096;

    private static readonly char[] DirectorySeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
    private static readonly EnumerationOptions DefaultEnumerationOptions = new() { RecurseSubdirectories = true, AttributesToSkip = default(FileAttributes) };

    // The rules of the directories that hold a .gitignore file, and of the links, by path relative to the root directory
    // with '/' as the separator. A file is loaded once, so the rules never change once computed.
    private readonly ConcurrentDictionary<string, DirectoryRules> _rules = new(StringComparer.Ordinal);

    // The other directories, which use the rules of their parent. They may not even exist, so their number is limited.
    private readonly ConcurrentDictionary<string, DirectoryRules> _inheritedRules = new(StringComparer.Ordinal);
    private int _inheritedRulesCount;

    // Finds the directories without allocating their key
    private readonly ConcurrentDictionary<string, DirectoryRules>.AlternateLookup<ReadOnlySpan<char>> _rulesLookup;
    private readonly ConcurrentDictionary<string, DirectoryRules>.AlternateLookup<ReadOnlySpan<char>> _inheritedRulesLookup;

    // The patterns that apply to the whole working tree
    private readonly DirectoryRules _excludeFiles;

    private readonly GlobOptions _globOptions;

    /// <summary>Initializes a new instance of the <see cref="GitIgnoreMatcher"/> class.</summary>
    /// <param name="rootDirectory">The root directory of the git working tree.</param>
    /// <param name="options">The options, or <see langword="null"/> to use the default ones.</param>
    /// <exception cref="IOException">The configuration or an exclude file of the repository exists but cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The configuration or an exclude file of the repository exists but cannot be read.</exception>
    public GitIgnoreMatcher(string rootDirectory, GitIgnoreMatcherOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);

        RootDirectory = Path.GetFullPath(rootDirectory);
        options ??= new GitIgnoreMatcherOptions();

        var gitDirectory = options.UseRepositoryExcludeFile || options.IgnoreCase is null ? GetCommonGitDirectory(RootDirectory) : null;
        var ignoreCase = options.IgnoreCase ?? (gitDirectory is not null && GitConfigReader.ReadIgnoreCase(Path.Join(gitDirectory, "config")));
        _globOptions = ignoreCase ? GlobOptions.IgnoreCase : GlobOptions.None;

        var excludeFiles = new List<GlobCollection>();
        if (options.GlobalExcludesFile is not null && LoadGitIgnoreFile(options.GlobalExcludesFile, baseDirectory: "", followLink: true) is { } globalExcludes)
        {
            excludeFiles.Add(globalExcludes);
        }

        if (options.UseRepositoryExcludeFile && gitDirectory is not null && LoadGitIgnoreFile(Path.Join(gitDirectory, "info", "exclude"), baseDirectory: "", followLink: true) is { } repositoryExcludes)
        {
            excludeFiles.Add(repositoryExcludes);
        }

        _excludeFiles = new DirectoryRules([.. excludeFiles], isBehindLink: false);
        _rulesLookup = _rules.GetAlternateLookup<ReadOnlySpan<char>>();
        _inheritedRulesLookup = _inheritedRules.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>Gets the full path of the root directory of the git working tree.</summary>
    public string RootDirectory { get; }

    /// <summary>Determines whether a path of the working tree is ignored.</summary>
    /// <param name="path">
    ///     The path relative to <see cref="RootDirectory"/>. A path ending with a directory separator is a directory;
    ///     otherwise, the file system tells whether the path is a directory. As for git, a symbolic link is a file, even
    ///     when its target is a directory.
    /// </param>
    /// <returns><see langword="true"/> if git ignores the path; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is rooted, or leaves <see cref="RootDirectory"/>.</exception>
    /// <exception cref="IOException">A <c>.gitignore</c> file exists but cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A <c>.gitignore</c> file exists but cannot be read.</exception>
    public bool IsIgnored(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var normalizedPath = NormalizePath(path, nameof(path));
        return IsIgnoredCore(normalizedPath, path.Length > 0 && PathReader.IsPathSeparator(path[^1]) ? PathItemType.Directory : null);
    }

    /// <summary>Determines whether a path of the working tree is ignored.</summary>
    /// <param name="path">The path relative to <see cref="RootDirectory"/>.</param>
    /// <param name="itemType">The type of the item. A symbolic link is a file, even when its target is a directory.</param>
    /// <returns>
    ///     <see langword="true"/> if git ignores the path, or one of its parent directories; otherwise,
    ///     <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is rooted, or leaves <see cref="RootDirectory"/>.</exception>
    /// <exception cref="IOException">A <c>.gitignore</c> file exists but cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A <c>.gitignore</c> file exists but cannot be read.</exception>
    public bool IsIgnored(ReadOnlySpan<char> path, PathItemType itemType) => IsIgnoredCore(NormalizePath(path, nameof(path)), itemType);

    /// <param name="path">The normalized path.</param>
    /// <param name="itemType">The type of the item, or <see langword="null"/> to read it from the file system.</param>
    private bool IsIgnoredCore(ReadOnlySpan<char> path, PathItemType? itemType)
    {
        if (path.IsEmpty)
            return false;

        // Walk the ancestors from the root: an excluded directory excludes everything below it, and git does not even
        // read the .gitignore files it holds
        var rules = GetRootRules();
        var index = 0;
        while (true)
        {
            var separatorIndex = path[index..].IndexOf('/');
            if (separatorIndex < 0)
                break;

            var directory = path[..(index + separatorIndex)];
            if (rules.IsExcluded(directory, [], PathItemType.Directory))
                return true;

            rules = GetSubdirectoryRules(rules, directory);
            index += separatorIndex + 1;
        }

        return rules.IsExcluded(path, [], itemType ?? GetItemType(path, rules));
    }

    /// <param name="path">The normalized path.</param>
    /// <param name="parentRules">The rules of the parent directory of the path.</param>
    private PathItemType GetItemType(ReadOnlySpan<char> path, DirectoryRules parentRules)
    {
        // No file system has such a name, and the methods of DirectoryInfo throw when a path holds one
        if (path.Contains('\0'))
            return PathItemType.File;

        // The target of a link does not belong to the working tree, so do not look for the path there
        if (parentRules.IsBehindLink)
            return PathItemType.File;

        var directory = new DirectoryInfo(Path.Join(RootDirectory, path));
        return directory.Exists && !FileSystemLink.IsLink(directory.FullName, directory.Attributes) ? PathItemType.Directory : PathItemType.File;
    }

    /// <summary>Enumerates the files of the working tree that are not ignored.</summary>
    /// <param name="options">
    ///     Options for controlling the enumeration, or <see langword="null"/> to enumerate every subdirectory, including
    ///     the hidden entries.
    /// </param>
    /// <returns>The full paths of the files that git does not ignore.</returns>
    /// <remarks>
    ///     The enumeration does not go into the ignored directories, the <c>.git</c> directories, the directories that hold
    ///     another repository, such as a submodule, and the symbolic links to a directory, which are returned as files as
    ///     git does, whatever <see cref="GlobEnumerationOptions.FollowDirectoryLinks"/>. It returns the files that git lists
    ///     with <c>git ls-files --cached --others --exclude-standard</c>, except the ignored files that are tracked.
    /// </remarks>
    public IEnumerable<string> EnumerateFiles(EnumerationOptions? options = null)
    {
        using var enumerator = new NotIgnoredFileEnumerator(this, options ?? DefaultEnumerationOptions);
        while (enumerator.MoveNext())
            yield return enumerator.Current;
    }

    /// <summary>Gets the rules that apply to the entries of a directory of the working tree, to walk it.</summary>
    /// <param name="path">The path of the directory relative to <see cref="RootDirectory"/>, or an empty path for the root directory.</param>
    /// <returns>The rules of the directory. The directory and its parent directories are considered as not ignored.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is rooted, or leaves <see cref="RootDirectory"/>.</exception>
    /// <exception cref="IOException">A <c>.gitignore</c> file exists but cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A <c>.gitignore</c> file exists but cannot be read.</exception>
    public GitIgnoreDirectory GetDirectory(ReadOnlySpan<char> path)
    {
        var normalizedPath = NormalizePath(path, nameof(path));
        return new GitIgnoreDirectory(this, normalizedPath.ToString(), GetRules(normalizedPath));
    }

    /// <summary>
    ///     Resolves the empty, <c>.</c> and <c>..</c> segments of a path and uses <c>/</c> as the separator, so that a path
    ///     has a single spelling and never leads outside the working tree.
    /// </summary>
    internal static ReadOnlySpan<char> NormalizePath(ReadOnlySpan<char> path, string parameterName)
    {
        if (Path.IsPathRooted(path))
            throw new ArgumentException("The path must be relative to the root directory of the working tree.", parameterName);

        path = path.TrimEnd(DirectorySeparators.AsSpan());
        if (IsNormalized(path))
            return path;

        var result = new List<string>();
        foreach (var range in path.SplitAny(DirectorySeparators.AsSpan()))
        {
            var name = path[range];
            if (name is "" or ".")
                continue;

            if (name is not "..")
            {
                result.Add(name.ToString());
            }
            else if (result.Count > 0)
            {
                result.RemoveAt(result.Count - 1);
            }
            else
            {
                throw new ArgumentException("The path is outside the root directory of the working tree.", parameterName);
            }
        }

        return string.Join('/', result);

        static bool IsNormalized(ReadOnlySpan<char> path)
        {
            if (path.IsEmpty)
                return true;

            if (Path.DirectorySeparatorChar != '/' && path.Contains(Path.DirectorySeparatorChar))
                return false;

            foreach (var range in path.Split('/'))
            {
                if (path[range] is "" or "." or "..")
                    return false;
            }

            return true;
        }
    }

    private DirectoryRules GetRootRules() => GetSubdirectoryRules(_excludeFiles, []);

    /// <summary>Gets the rules that apply to the entries of a directory.</summary>
    /// <param name="relativeDirectory">The normalized path of the directory.</param>
    private DirectoryRules GetRules(ReadOnlySpan<char> relativeDirectory)
    {
        if (TryGetCachedRules(relativeDirectory, out var result))
            return result;

        var rules = GetRootRules();
        var index = 0;
        while (index < relativeDirectory.Length)
        {
            var separatorIndex = relativeDirectory[index..].IndexOf('/');
            var end = separatorIndex < 0 ? relativeDirectory.Length : index + separatorIndex;
            rules = GetSubdirectoryRules(rules, relativeDirectory[..end]);
            index = end + 1;
        }

        return rules;
    }

    /// <summary>Gets the rules that apply to the entries of a directory, from the rules of its parent directory.</summary>
    /// <param name="parentRules">The rules of the parent directory.</param>
    /// <param name="relativeDirectory">The path of the directory, without any empty, <c>.</c> or <c>..</c> segment.</param>
    internal DirectoryRules GetSubdirectoryRules(DirectoryRules parentRules, ReadOnlySpan<char> relativeDirectory)
    {
        // The keys use '/' as the separator, so a directory written with another one cannot be found as is
        if ((Path.DirectorySeparatorChar == '/' || !relativeDirectory.Contains(Path.DirectorySeparatorChar)) && TryGetCachedRules(relativeDirectory, out var rules))
            return rules;

        var key = relativeDirectory.ToString();
        if (Path.DirectorySeparatorChar != '/')
        {
            key = key.Replace(Path.DirectorySeparatorChar, '/');
            if (TryGetCachedRules(key, out rules))
                return rules;
        }

        // An exception is not cached, so the file is read again the next time
        rules = LoadRules(parentRules, key);
        if (!ReferenceEquals(rules, parentRules))
            return _rules.GetOrAdd(key, rules);

        if (_inheritedRules.TryAdd(key, rules) && Interlocked.Increment(ref _inheritedRulesCount) >= MaxInheritedRulesCount)
        {
            _inheritedRules.Clear();
            Interlocked.Exchange(ref _inheritedRulesCount, 0);
        }

        return rules;
    }

    private bool TryGetCachedRules(ReadOnlySpan<char> relativeDirectory, [NotNullWhen(true)] out DirectoryRules? rules)
    {
        return _inheritedRulesLookup.TryGetValue(relativeDirectory, out rules) || _rulesLookup.TryGetValue(relativeDirectory, out rules);
    }

    /// <summary>The number of directories whose rules are cached.</summary>
    internal int CachedDirectoryCount => _rules.Count + _inheritedRules.Count;

    private DirectoryRules LoadRules(DirectoryRules parentRules, string relativeDirectory)
    {
        if (parentRules.IsBehindLink || relativeDirectory.Contains('\0', StringComparison.Ordinal))
            return parentRules;

        var directory = Path.Join(RootDirectory, relativeDirectory);
        if (relativeDirectory.Length > 0)
        {
            // The operating system can read a name such as '.. ' as '..'
            directory = Path.GetFullPath(directory);
            if (!IsBelowRootDirectory(directory))
                return parentRules;

            // git does not follow the links, which can lead outside the working tree
            if (GetAttributes(directory) is { } attributes && FileSystemLink.IsLink(directory, attributes))
                return new DirectoryRules(parentRules.Patterns, isBehindLink: true);
        }

        var gitIgnore = LoadGitIgnoreFile(Path.Join(directory, GitIgnoreFileName), relativeDirectory, followLink: false);
        return gitIgnore is null ? parentRules : new DirectoryRules([.. parentRules.Patterns, gitIgnore], isBehindLink: false);
    }

    private bool IsBelowRootDirectory(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(RootDirectory);
        return path.StartsWith(root, StringComparison.Ordinal) && (Path.EndsInDirectorySeparator(root) || (path.Length > root.Length && PathReader.IsPathSeparator(path[root.Length])));
    }

    /// <summary>The rules that apply to the entries of a directory.</summary>
    internal sealed class DirectoryRules
    {
        public DirectoryRules(GlobCollection[] patterns, bool isBehindLink)
        {
            Patterns = patterns;
            IsBehindLink = isBehindLink;
        }

        /// <summary>The patterns, from the lowest precedence to the highest.</summary>
        public GlobCollection[] Patterns { get; }

        /// <summary>Whether the directory is a link, or is below one. Its content does not belong to the working tree.</summary>
        public bool IsBehindLink { get; }

        // The pattern with the highest precedence that matches the path decides
        public bool IsExcluded(ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType itemType)
        {
            for (var i = Patterns.Length - 1; i >= 0; i--)
            {
                var match = Patterns[i].GetLastMatch(directory, filename, itemType);
                if (match is not null)
                    return match is GlobMode.Include;
            }

            return false;
        }
    }

    /// <returns>The rules of the file, or <see langword="null"/> when there is no such file.</returns>
    private GlobCollection? LoadGitIgnoreFile(string path, string baseDirectory, bool followLink)
    {
        if (GetAttributes(path) is not { } attributes || attributes.HasFlag(FileAttributes.Directory))
            return null;

        if (!followLink && FileSystemLink.IsLink(path, attributes))
            return null;

        try
        {
            return GlobCollection.LoadGitIgnore(path, baseDirectory, _globOptions);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // The file was deleted in the meantime, or it is a link to a file that does not exist
            return null;
        }
    }

    // The attributes of an entry, or null when it does not exist. An entry that exists but cannot be accessed throws.
    private static FileAttributes? GetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or ArgumentException)
        {
            return null;
        }
        catch (IOException) when (!Path.Exists(path))
        {
            // The path is not valid for the file system, so nothing can have it
            return null;
        }
    }

    // info/exclude belongs to the repository, which is shared by the worktrees: '.git' is then a file that points to
    // the git directory of the worktree, whose 'commondir' file points to the git directory of the repository
    private static string? GetCommonGitDirectory(string rootDirectory)
    {
        try
        {
            var gitDirectory = Path.Join(rootDirectory, ".git");
            if (!Directory.Exists(gitDirectory))
            {
                if (!File.Exists(gitDirectory))
                    return null;

                const string Prefix = "gitdir:";
                var content = File.ReadAllText(gitDirectory).AsSpan().Trim();
                if (!content.StartsWith(Prefix, StringComparison.Ordinal))
                    return null;

                gitDirectory = Path.GetFullPath(content[Prefix.Length..].Trim().ToString(), rootDirectory);
                if (IsOnOtherNetworkShare(gitDirectory, rootDirectory))
                    return null;
            }

            var commonDirectoryFile = Path.Join(gitDirectory, "commondir");
            if (File.Exists(commonDirectoryFile))
            {
                gitDirectory = Path.GetFullPath(File.ReadAllText(commonDirectoryFile).Trim(), gitDirectory);
                if (IsOnOtherNetworkShare(gitDirectory, rootDirectory))
                    return null;
            }

            return gitDirectory;
        }
        catch (ArgumentException)
        {
            return null;
        }

        // The files of the working tree are not trusted, and accessing a share sends the credentials of the user to its
        // server. So a path of these files must not lead to another share than the one of the working tree.
        static bool IsOnOtherNetworkShare(string path, string rootDirectory)
        {
            if (!OperatingSystem.IsWindows())
                return false;

            var root = Path.GetPathRoot(path.AsSpan());
            var isLocalDrive = root.Length >= 2 && char.IsAsciiLetter(root[0]) && root[1] == ':';
            return !isLocalDrive && !root.Equals(Path.GetPathRoot(rootDirectory.AsSpan()), StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class NotIgnoredFileEnumerator : FileSystemEnumerator<string>
    {
        private readonly GitIgnoreMatcher _matcher;

        // The rules of the parent of each directory that is waiting to be enumerated, so a directory does not walk
        // its ancestors again
        private readonly Dictionary<string, DirectoryRules> _pendingDirectories = new(StringComparer.Ordinal);
        private string? _currentDirectory;
        private DirectoryRules? _currentRules;

        public NotIgnoredFileEnumerator(GitIgnoreMatcher matcher, EnumerationOptions options)
            : base(matcher.RootDirectory, options)
        {
            _matcher = matcher;
        }

        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry)
        {
            // git does not follow symbolic links
            if (IsGitDirectory(ref entry) || IsSymbolicLink(ref entry))
                return false;

            var rules = GetCurrentRules(ref entry);
            if (rules.IsExcluded(Glob.GetRelativeDirectory(ref entry), entry.FileName, PathItemType.Directory))
                return false;

            var fullPath = entry.ToFullPath();
            if (IsRepository(fullPath))
                return false;

            _pendingDirectories[fullPath] = rules;
            return true;
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            if (IsGitDirectory(ref entry))
                return false;

            if (entry.IsDirectory && !IsSymbolicLink(ref entry))
                return false;

            return !GetCurrentRules(ref entry).IsExcluded(Glob.GetRelativeDirectory(ref entry), entry.FileName, PathItemType.File);
        }

        protected override string TransformEntry(ref FileSystemEntry entry) => entry.ToFullPath();

        private DirectoryRules GetCurrentRules(ref FileSystemEntry entry)
        {
            var directory = entry.Directory;
            if (_currentRules is null || _currentDirectory is null || !directory.SequenceEqual(_currentDirectory))
            {
                var fullPath = directory.ToString();
                var relativeDirectory = Glob.GetRelativeDirectory(ref entry);
                if (relativeDirectory.IsEmpty)
                {
                    _currentRules = _matcher.GetRootRules();
                }
                else if (_pendingDirectories.Remove(fullPath, out var parentRules))
                {
                    _currentRules = _matcher.GetSubdirectoryRules(parentRules, relativeDirectory);
                }
                else
                {
                    _currentRules = _matcher.GetRules(NormalizePath(relativeDirectory, nameof(entry)));
                }

                _currentDirectory = fullPath;
            }

            return _currentRules;
        }

        // Whether the directory is the working tree of another repository: a submodule, a worktree or a nested clone
        private static bool IsRepository(string directory)
        {
            var path = Path.Join(directory, ".git");
            return GetAttributes(path) switch
            {
                null => false,
                { } attributes when attributes.HasFlag(FileAttributes.Directory) => File.Exists(Path.Join(path, "HEAD")),
                _ => true,
            };
        }

        private static bool IsGitDirectory(ref FileSystemEntry entry) => entry.FileName is ".git";

        private static bool IsSymbolicLink(ref FileSystemEntry entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && FileSystemLink.IsLink(entry.ToFullPath(), entry.Attributes);
    }
}
