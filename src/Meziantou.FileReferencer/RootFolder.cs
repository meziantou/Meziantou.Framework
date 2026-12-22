using System.Collections.Concurrent;
using System.ComponentModel;
using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>
/// The folder that contains the files the tool can read and write. The references come from the files, which are not always
/// trusted, so they must not give access to the other files of the computer.
/// </summary>
internal sealed class RootFolder
{
    private const string GitFolderName = ".git";
    private const string RootOptionHint = "Use the --root option to change this folder.";

    // Many references read the same files
    private readonly ConcurrentDictionary<string, FullPath> _readablePaths = new(StringComparer.Ordinal);

    private RootFolder(FullPath path, bool limitsReads)
    {
        Path = path;
        LimitsReads = limitsReads;
    }

    public FullPath Path { get; }

    /// <summary>Indicates whether the references can only read the files of the folder.</summary>
    public bool LimitsReads { get; }

    /// <summary>Gets the root of the files of a folder.</summary>
    /// <param name="folder">The folder that contains the files</param>
    /// <param name="inputFolder">The folder given on the command line, or the one of the file given on the command line</param>
    /// <param name="root">The folder given by the user, if any</param>
    public static RootFolder Create(FullPath folder, FullPath inputFolder, FullPath? root)
    {
        if (root is not null)
            return new RootFolder(Resolve(root.Value), limitsReads: true);

        if (Resolve(folder).TryFindGitRepositoryRoot(out var repository))
            return new RootFolder(repository, limitsReads: true);

        return new RootFolder(Resolve(inputFolder), limitsReads: false);
    }

    /// <summary>Gets the path of the file to read, after following the links.</summary>
    /// <exception cref="ReferenceException">The file must not be read</exception>
    public FullPath GetReadablePath(string path) => _readablePaths.GetOrAdd(path, path => GetAllowedPath(path, LimitsReads, "read"));

    /// <summary>Gets the path of the file to write, after following the links.</summary>
    /// <exception cref="ReferenceException">The file must not be written</exception>
    public FullPath GetWritablePath(string path) => GetAllowedPath(path, isLimited: true, "write");

    /// <summary>Follows the links of the path. The end of the path may not exist.</summary>
    public static FullPath Resolve(FullPath path) => Resolve(path, canFollow: null);

    private FullPath GetAllowedPath(string path, bool isLimited, string action)
    {
        FullPath resolvedPath;
        try
        {
            resolvedPath = Resolve(FullPath.FromPath(path), isLimited ? IsNotOnAnotherServer : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception)
        {
            throw new ReferenceException($"Cannot {action} the file '{path}': {ex.Message}", ex);
        }

        var isInRoot = resolvedPath.IsChildOf(Path);
        if (isLimited && !isInRoot)
            throw new ReferenceException($"Cannot {action} the file '{resolvedPath}': it is outside the folder '{Path}'. {RootOptionHint}");

        // The hooks and the configuration of Git run commands, and the configuration can contain credentials
        var segments = (isInRoot ? resolvedPath.MakePathRelativeTo(Path) : resolvedPath.Value).Split(System.IO.Path.DirectorySeparatorChar);
        if (Array.Exists(segments, IsGitFolder))
            throw new ReferenceException($"Cannot {action} the file '{resolvedPath}': it is in a {GitFolderName} folder.");

        return resolvedPath;
    }

    public static bool IsGitFolder(string name)
    {
        // Windows ignores the dots and the spaces at the end of a name, and ".git::$INDEX_ALLOCATION" is the folder too
        var streamIndex = OperatingSystem.IsWindows() ? name.IndexOf(':', StringComparison.Ordinal) : -1;
        var nameWithoutStream = streamIndex < 0 ? name.AsSpan() : name.AsSpan(0, streamIndex);
        return nameWithoutStream.TrimEnd(". ").Equals(GitFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Opening a file of another computer sends the credentials of the user to this computer, so the path must be refused before it is opened.</summary>
    private bool IsNotOnAnotherServer(FullPath path)
    {
        if (!OperatingSystem.IsWindows() || !path.Value.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        return string.Equals(System.IO.Path.GetPathRoot(path.Value), System.IO.Path.GetPathRoot(Path.Value), StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="canFollow">When it returns <see langword="false"/>, the path is returned without accessing the file system</param>
    private static FullPath Resolve(FullPath path, Func<FullPath, bool>? canFollow)
    {
        // The links are followed one by one, because a link whose target does not exist has no canonical path, but writing to it creates its target
        const int MaxLinkCount = 40;
        for (var i = 0; ; i++)
        {
            if (canFollow is not null && !canFollow(path))
                return path;

            if (!TryFollowFirstLink(path, out var target))
                break;

            if (i == MaxLinkCount)
                throw new IOException("Too many levels of symbolic links.");

            path = target;
        }

        // Use the actual name of the folders (short names on Windows, etc.)
        var missingNames = new Stack<string>();
        var current = path;
        while (!current.IsEmpty)
        {
            if (current.TryGetCanonicalPath(out var canonicalPath))
                return missingNames.Aggregate(canonicalPath.Value, (parent, name) => parent / name);

            missingNames.Push(current.Name);
            current = current.Parent;
        }

        return path;
    }

    private static bool TryFollowFirstLink(FullPath path, out FullPath result)
    {
        var folders = new Stack<FullPath>();
        for (var current = path; !current.IsEmpty; current = current.Parent)
        {
            folders.Push(current);
        }

        foreach (var folder in folders)
        {
            if (folder.TryGetSymbolicLinkTarget(out var target))
            {
                result = folder == path ? target.Value : target.Value / path.MakePathRelativeTo(folder);
                return true;
            }
        }

        result = default;
        return false;
    }
}
