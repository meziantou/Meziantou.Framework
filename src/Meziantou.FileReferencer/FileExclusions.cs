using System.IO.Enumeration;
using System.Security;
using Meziantou.Framework.Globbing;

namespace Meziantou.FileReferencer;

/// <summary>
/// Lists the files to process, skipping the ones matching the <c>--exclude</c> patterns.
/// The patterns use the .gitignore syntax and are matched against the path relative to the current directory.
/// </summary>
internal sealed class FileExclusions
{
    private readonly GlobCollection? _globs;
    private readonly string _baseDirectory;

    public FileExclusions(IReadOnlyCollection<string> patterns, string? baseDirectory = null)
    {
        _baseDirectory = Path.GetFullPath(baseDirectory ?? Environment.CurrentDirectory);
        if (patterns.Count > 0)
        {
            _globs = GlobCollection.ParseGitIgnore(string.Join('\n', patterns));
        }
    }

    /// <summary>Lists the file, or the files of the folder.</summary>
    /// <param name="onError">Called with the path of each folder that cannot be listed. The other folders are still listed</param>
    public IEnumerable<string> GetFiles(string path, bool recurse, Action<string, Exception> onError)
    {
        if (!Directory.Exists(path))
        {
            if (!IsExcluded(path, PathItemType.File))
            {
                yield return path;
            }

            yield break;
        }

        if (IsExcluded(path, PathItemType.Directory))
            yield break;

        var folders = new Stack<string>();
        folders.Push(path);
        while (folders.TryPop(out var folder))
        {
            List<(string Path, bool IsDirectory)> entries;
            try
            {
                entries = ListEntries(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                onError(folder, ex);
                continue;
            }

            foreach (var entry in entries)
            {
                if (!entry.IsDirectory)
                {
                    yield return entry.Path;
                }
                else if (recurse)
                {
                    folders.Push(entry.Path);
                }
            }
        }
    }

    private List<(string Path, bool IsDirectory)> ListEntries(string folder)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
        };
        var entries = new FileSystemEnumerable<(string, bool)>(folder, (ref entry) => (entry.ToSpecifiedFullPath(), entry.IsDirectory), options)
        {
            ShouldIncludePredicate = (ref entry) =>
                !RootFolder.IsGitFolder(entry.FileName.ToString()) &&
                !IsExcluded(entry.ToFullPath(), entry.IsDirectory ? PathItemType.Directory : PathItemType.File) &&
                !IsLinkToFolder(ref entry),
        };

        return [.. entries];
    }

    /// <summary>A link to a folder can point to one of its parents, or outside the folder that the user chose.</summary>
    private static bool IsLinkToFolder(ref FileSystemEntry entry)
    {
        // Other kinds of reparse points, such as the files of a cloud storage, are not links
        return entry.IsDirectory && entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.ToFileSystemInfo().LinkTarget is not null;
    }

    public bool IsExcluded(string path, PathItemType itemType)
    {
        if (_globs is null)
            return false;

        var relativePath = Path.GetRelativePath(_baseDirectory, Path.GetFullPath(path));
        if (relativePath == ".")
            return false;

        // The excluded ancestors of the path are taken into account, so excluding a folder excludes all its content
        return _globs.IsMatch(relativePath.Replace('\\', '/'), [], itemType);
    }
}
