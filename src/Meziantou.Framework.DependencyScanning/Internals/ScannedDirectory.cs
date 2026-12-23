using System.IO.Enumeration;
using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>Lists the files a scanner reads in addition to the scanned file, such as the project files next to <c>packages.config</c>.</summary>
internal static class ScannedDirectory
{
    /// <summary>Gets the files of a directory that the scan could read by itself.</summary>
    /// <remarks>
    /// As for the enumeration of the scan, a symbolic link is only returned when its target is inside the root, because
    /// updating a dependency writes to the target. The files excluded by the options of a directory scan are not returned.
    /// </remarks>
    [SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "FileAttributes doesn't have a named value for 0")]
    public static IEnumerable<string> GetFiles(ScanFileContext context, string directory, string searchPattern)
    {
        var options = context.Options;
        if (!options.UsesDefaultFileSystem)
            return context.FileSystem.GetFiles(directory, searchPattern, SearchOption.TopDirectoryOnly);

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.RootDirectory));
        var predicate = context.IsDirectoryScan ? options.ShouldScanFilePredicate : null;
        var rules = context.IsDirectoryScan && options.ExcludeGitIgnoredFiles ? GitIgnoreRules.GetRootDirectory(directory) : null;

        // The predicate can read the root of the enumeration, so it gets the same entry as when the scan enumerated the directory
        var enumerateFromRoot = predicate is not null && ScanPathUtilities.IsUnderDirectory(directory, root);
        string? realRoot = null;
        return new FileSystemEnumerable<string>(
            enumerateFromRoot ? context.RootDirectory : directory,
            (ref FileSystemEntry entry) => entry.ToFullPath(),
            new EnumerationOptions
            {
                RecurseSubdirectories = enumerateFromRoot,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = 0,
            })
        {
            ShouldRecursePredicate = (ref FileSystemEntry entry) => IsDirectoryOrParent(entry.ToFullPath()),
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                if (entry.IsDirectory || !FileSystemName.MatchesSimpleExpression(searchPattern, entry.FileName))
                    return false;

                if (enumerateFromRoot && !entry.Directory.Equals(directory, ScanPathUtilities.PathComparison))
                    return false;

                if (predicate is not null && !predicate(ref entry))
                    return false;

                if (rules is not null && rules.IsIgnored(entry.FileName, PathItemType.File))
                    return false;

                return !entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || IsTargetInRoot(entry.ToFullPath());
            },
        };

        bool IsDirectoryOrParent(string path)
        {
            return string.Equals(path, directory, ScanPathUtilities.PathComparison) || ScanPathUtilities.IsUnderDirectory(directory, path);
        }

        bool IsTargetInRoot(string path)
        {
            // The root can itself be reached through a link, such as /tmp on macOS, so both sides are resolved
            realRoot ??= ScanPathUtilities.GetRealPath(root) ?? root;
            return ScanPathUtilities.GetRealPath(path) is { } target && ScanPathUtilities.IsUnderDirectory(target, realRoot);
        }
    }
}
