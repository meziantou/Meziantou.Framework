using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>Finds the font files of directories and of their subdirectories, each file once.</summary>
/// <remarks>
/// <para>
/// The links to directories (symbolic links, and the junctions of Windows) and to files are followed. A link can lead to a
/// directory that is found by another path, or to one that contains the link: a directory is identified by its path
/// without links, and its files are found once.
/// </para>
/// <para>
/// The links are followed after everything else, in the order of their paths: a file that is in a directory and behind a
/// link has its path in the directory, whatever the order of the file system.
/// </para>
/// </remarks>
internal sealed class FontFileFinder
{
    private const int MaxRecursionDepth = 16;

    // The links that lead to other links: the limit of Linux
    private const int MaxLinkDepth = 40;

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.None,
    };

    private readonly List<string> _files = [];

    // The paths without links of the files and of the directories that were found, with the depth of the directories. A
    // directory found again at a smaller depth (it is one of the paths, or a link leads to it) is listed again: what it has
    // too deep below the first place is found from the second one.
    private readonly HashSet<string> _realFiles = new(SystemFontScanner.PathComparer);
    private readonly Dictionary<string, int> _realDirectories = new(SystemFontScanner.PathComparer);

    // The path without links of each path that was resolved, with the comparer of the operating system for the names
    private readonly Dictionary<string, string> _realPaths = new(StringComparer.Ordinal);

    private readonly List<string> _fileLinks = [];
    private List<(string Path, int Depth)> _directoryLinks = [];

    private FontFileFinder()
    {
    }

    /// <summary>Finds the font files of directories, and the files among the paths. A path that does not exist is ignored.</summary>
    public static List<string> Find(IEnumerable<string> paths)
    {
        var finder = new FontFileFinder();
        foreach (var path in paths)
        {
            finder.AddPath(path);
        }

        finder.FollowLinks();
        return finder._files;
    }

    private void AddPath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return;

        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return;
        }

        if (File.Exists(fullPath))
        {
            if (GetLinkTarget(fullPath) is not null)
            {
                _fileLinks.Add(fullPath);
            }
            else
            {
                AddFile(fullPath, GetRealPath(fullPath));
            }
        }
        else if (Directory.Exists(fullPath))
        {
            AddDirectory(fullPath, depth: 0);
        }
    }

    private void AddFile(string path, string realPath)
    {
        if (_realFiles.Add(realPath))
        {
            _files.Add(path);
        }
    }

    private void FollowLinks()
    {
        while (_directoryLinks.Count > 0)
        {
            // The directories behind the links can have links too, which are followed next
            var links = _directoryLinks;
            _directoryLinks = [];
            links.Sort((x, y) => StringComparer.Ordinal.Compare(x.Path, y.Path));
            foreach (var (path, depth) in links)
            {
                AddDirectory(path, depth);
            }
        }

        _fileLinks.Sort(StringComparer.Ordinal);
        foreach (var path in _fileLinks)
        {
            AddFile(path, GetRealPath(path));
        }
    }

    /// <summary>Adds the files of a directory and of its subdirectories, and keeps its links for later.</summary>
    private void AddDirectory(string path, int depth)
    {
        var pending = new Stack<(string Path, string RealPath, int Depth)>();
        pending.Push((path, GetRealPath(path), depth));
        while (pending.TryPop(out var directory))
        {
            if (_realDirectories.TryGetValue(directory.RealPath, out var knownDepth) && knownDepth <= directory.Depth)
                continue;

            _realDirectories[directory.RealPath] = directory.Depth;

            try
            {
                foreach (var entry in EnumerateEntries(directory.Path))
                {
                    var entryPath = Path.Join(directory.Path, entry.Name);
                    if (!entry.IsDirectory)
                    {
                        if (entry.IsLink)
                        {
                            _fileLinks.Add(entryPath);
                        }
                        else
                        {
                            AddFile(entryPath, Path.Join(directory.RealPath, entry.Name));
                        }
                    }
                    else if (directory.Depth < MaxRecursionDepth)
                    {
                        if (entry.IsLink)
                        {
                            _directoryLinks.Add((entryPath, directory.Depth + 1));
                        }
                        else
                        {
                            pending.Push((entryPath, Path.Join(directory.RealPath, entry.Name), directory.Depth + 1));
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A directory that cannot be listed (removed while it is scanned, a network volume that is gone) has no font
            }
        }
    }

    /// <summary>Lists the subdirectories and the font files of a directory.</summary>
    private static FileSystemEnumerable<Entry> EnumerateEntries(string directory)
        => new(directory, static (ref FileSystemEntry entry) => new Entry(entry.FileName.ToString(), entry.IsDirectory, IsLink(ref entry)), EnumerationOptions)
        {
            ShouldIncludePredicate = static (ref FileSystemEntry entry) => entry.IsDirectory || SystemFontScanner.IsFontFileName(entry.FileName),
        };

    /// <summary>
    /// Whether an entry is a link. On Unix, the attributes are slow to read (the owner and the groups of the file decide
    /// whether it is read-only), and the target of the entry tells the same.
    /// </summary>
    private static bool IsLink(ref FileSystemEntry entry)
        => OperatingSystem.IsWindows() ? entry.Attributes.HasFlag(FileAttributes.ReparsePoint) : GetLinkTarget(entry.ToFullPath()) is not null;

    /// <summary>Gets a path whose directories and last component are not links. The components that cannot be read are kept as they are.</summary>
    private string GetRealPath(string path, int linkDepth = 0)
    {
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
            return path;

        if (_realPaths.TryGetValue(path, out var result))
            return result;

        var realParent = GetRealPath(parent, linkDepth);
        result = Path.Join(realParent, Path.GetFileName(path));
        if (linkDepth < MaxLinkDepth && GetLinkTarget(result) is { } target)
        {
            result = GetRealPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target, realParent)), linkDepth + 1);
        }

        _realPaths[path] = result;
        return result;
    }

    /// <summary>Gets the target of a link, or <see langword="null"/> for a path that is not a link (such as the files a cloud storage downloads on demand) or cannot be read.</summary>
    private static string? GetLinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Entry(string Name, bool IsDirectory, bool IsLink);
}
