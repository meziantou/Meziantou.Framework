using System.Buffers;

namespace Meziantou.Framework;

#if PUBLIC_IO_UTILITIES
public
#else
internal
#endif
static partial class IOUtilities
{
    private static readonly string[] ReservedFileNames =
    [
        "con", "prn", "aux", "nul",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    ];

    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    /// <summary>Makes sure a directory exists for a given file path.</summary>
    /// <param name="filePath">The file path. Note this is not to be confused with the directory path. May not be null.</param>
    public static void PathCreateDirectory(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        if (!Path.IsPathRooted(filePath))
        {
            filePath = Path.GetFullPath(filePath);
        }

        var dir = Path.GetDirectoryName(filePath);
        if (dir is null)
            return;

        Directory.CreateDirectory(dir);
    }

    /// <summary>Unprotects the given file path.</summary>
    /// <param name="path">The file path. May not be null.</param>
    public static void PathUnprotect(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var fi = new FileInfo(path);
        if (fi.Exists)
        {
            if (fi.IsReadOnly)
            {
                fi.IsReadOnly = false;
            }
        }
    }

    /// <summary>Converts a text into a valid file name.</summary>
    /// <param name="fileName">The file name.</param>
    /// <param name="reservedNameFormat">The reserved format to use for reserved names. If null '_{0}_' will be used.</param>
    /// <param name="reservedCharFormat">The reserved format to use for reserved characters. If null '_x{0}_' will be used.</param>
    /// <returns>A valid file name.</returns>
    public static string ToValidFileName(string fileName, string reservedNameFormat = "_{0}_", string reservedCharFormat = "_x{0}_")
    {
        ArgumentNullException.ThrowIfNull(fileName);

        ArgumentNullException.ThrowIfNull(reservedNameFormat);

        ArgumentNullException.ThrowIfNull(reservedCharFormat);

        // Windows reserves a device name with any extension, so "con.txt" is as reserved as "con".
        // The device name is the part before the first period.
        var dotIndex = fileName.IndexOf('.', StringComparison.Ordinal);
        var deviceName = dotIndex < 0 ? fileName : fileName[..dotIndex];
        if (ReservedFileNames.ContainsIgnoreCase(deviceName) || IsAllDots(fileName))
        {
            // The rest of the name can contain invalid characters, such as the separators of "con./../file".
            // The trailing periods and spaces are kept, as the format wraps the name.
            var escapedName = EscapeInvalidChars(fileName, fileName.Length, reservedCharFormat);
            return string.Format(CultureInfo.InvariantCulture, reservedNameFormat, escapedName);
        }

        // Windows silently strips trailing periods and spaces, so a name keeping them would be
        // created under a different name than the caller was given. They are escaped like any other
        // character that cannot be used as-is.
        var trailingStart = fileName.Length;
        while (trailingStart > 0 && fileName[trailingStart - 1] is '.' or ' ')
        {
            trailingStart--;
        }

        return EscapeInvalidChars(fileName, trailingStart, reservedCharFormat);
    }

    // Escapes the invalid characters, and all the characters from trailingStart
    private static string EscapeInvalidChars(string fileName, int trailingStart, string reservedCharFormat)
    {
        var firstInvalid = fileName.AsSpan(0, trailingStart).IndexOfAny(InvalidFileNameChars);
        if (firstInvalid < 0)
        {
            if (trailingStart == fileName.Length)
                return fileName;

            firstInvalid = trailingStart;
        }

        var sb = new StringBuilder(fileName.Length + 8);
        sb.Append(fileName, 0, firstInvalid);
        for (var i = firstInvalid; i < fileName.Length; i++)
        {
            var c = fileName[i];
            if (i >= trailingStart || InvalidFileNameChars.Contains(c))
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, reservedCharFormat, (short)c);
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static bool IsAllDots(string fileName)
    {
        foreach (var c in fileName)
        {
            if (c != '.')
                return false;
        }

        return true;
    }

    /// <summary>Copies a directory and its content to a new location.</summary>
    /// <remarks>
    /// <para>
    /// Symbolic links to files and to directories are copied as links instead of being followed, as <c>cp -R</c> does, even when their target does not exist.
    /// On Windows, a junction is copied as a symbolic link. Creating a symbolic link on Windows requires the developer mode or an elevated process.
    /// </para>
    /// <para>On Unix, the directories that are created do not give more permissions than their source. The permissions of the directories that already exist are not changed.</para>
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">The source directory does not exist.</exception>
    /// <exception cref="IOException">The destination is the source directory or one of its subdirectories, or a file already exists in the destination.</exception>
    public static void CopyDirectory(string sourcePath, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);

        ArgumentNullException.ThrowIfNull(destinationPath);

        CopyDirectory(new DirectoryInfo(sourcePath), new DirectoryInfo(destinationPath));
    }

    /// <inheritdoc cref="CopyDirectory(string, string)"/>
    public static void CopyDirectory(DirectoryInfo source, DirectoryInfo destination)
    {
        ArgumentNullException.ThrowIfNull(source);

        ArgumentNullException.ThrowIfNull(destination);

        if (!source.Exists)
            throw new DirectoryNotFoundException("Source directory does not exist or could not be found: " + source);

        if (IsSameOrSubdirectory(source.FullName, destination.FullName))
            throw new IOException($"Cannot copy the directory '{source.FullName}' to itself or to one of its subdirectories: '{destination.FullName}'");

        // List the directories before creating anything. The check above compares paths, so it cannot detect all the
        // aliases of a directory (mount points, 8.3 names...): the copy must end even if it creates directories in the source.
        var directories = new List<(DirectoryInfo Source, string Destination)> { (source, destination.FullName) };
        var links = new List<(string Destination, string LinkTarget)>();
        for (var i = 0; i < directories.Count; i++)
        {
            var (directory, directoryDestination) = directories[i];
            foreach (var subdirectory in directory.GetDirectories())
            {
                var destinationPath = Path.Combine(directoryDestination, subdirectory.Name);

                // Following a link would copy its target, and a link to an ancestor would recurse until the path is too long
                if (subdirectory.LinkTarget is { } linkTarget)
                {
                    links.Add((destinationPath, linkTarget));
                }
                else
                {
                    directories.Add((subdirectory, destinationPath));
                }
            }
        }

        // The parents of the destination are not copies of a directory, so they have the default permissions
        if (destination.Parent is { } destinationParent)
        {
            destinationParent.Create();
        }

        var temporaryModes = new List<(string Path, UnixFileMode Mode)>();
        try
        {
            foreach (var (directory, directoryDestination) in directories)
            {
                CreateDirectoryCopy(directory, directoryDestination, temporaryModes);
                foreach (var file in directory.GetFiles())
                {
                    var destinationPath = Path.Combine(directoryDestination, file.Name);
                    if (file.LinkTarget is { } linkTarget)
                    {
                        File.CreateSymbolicLink(destinationPath, linkTarget);
                    }
                    else
                    {
                        file.CopyTo(destinationPath, overwrite: false);
                    }
                }
            }

            foreach (var (linkPath, linkTarget) in links)
            {
                Directory.CreateSymbolicLink(linkPath, linkTarget);
            }
        }
        finally
        {
            // From the deepest directory, as a directory must be accessible to change the ones it contains
            if (!OperatingSystem.IsWindows())
            {
                for (var i = temporaryModes.Count - 1; i >= 0; i--)
                {
                    File.SetUnixFileMode(temporaryModes[i].Path, temporaryModes[i].Mode);
                }
            }
        }
    }

    private static void CreateDirectoryCopy(DirectoryInfo source, string destinationPath, List<(string Path, UnixFileMode Mode)> temporaryModes)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(destinationPath);
            return;
        }

        if (Directory.Exists(destinationPath))
            return;

        // The user needs these permissions to copy the content of the directory. The ones the source does not have are removed at the end.
        const UnixFileMode RequiredMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var sourceMode = File.GetUnixFileMode(source.FullName);
        Directory.CreateDirectory(destinationPath, sourceMode | RequiredMode);

        var addedMode = RequiredMode & ~sourceMode;
        if (addedMode is not UnixFileMode.None)
        {
            // The umask of the process can have removed some of the permissions of the source
            temporaryModes.Add((destinationPath, File.GetUnixFileMode(destinationPath) & ~addedMode));
        }
    }

    private static bool IsSameOrSubdirectory(string directory, string path)
    {
        directory = ResolveLinks(directory);
        path = ResolveLinks(path);

        if (!path.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
            return false;

        if (path.Length != directory.Length && !Path.EndsInDirectorySeparator(directory) && path[directory.Length] != Path.DirectorySeparatorChar)
            return false;

        // The case sensitivity depends on the file system, and on the directory on Windows: when the names differ only by
        // their case, they are 2 directories when the parent directory contains both.
        var end = 0;
        while (end < directory.Length)
        {
            var start = end;
            end = directory.IndexOf(Path.DirectorySeparatorChar, start, StringComparison.Ordinal) + 1;
            if (end is 0)
            {
                end = directory.Length;
            }

            if (directory.AsSpan(start, end - start).SequenceEqual(path.AsSpan(start, end - start)))
                continue;

            var alternativePath = path[..end];
            if (!Directory.Exists(alternativePath))
                return false;

            // The root has no parent, and its case does not matter: a drive letter or the name of a server
            var name = Path.TrimEndingDirectorySeparator(directory.AsSpan(start, end - start)).ToString();
            var alternativeName = Path.TrimEndingDirectorySeparator(path.AsSpan(start, end - start)).ToString();
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(alternativePath));
            if (parent is not null && ContainsEntries(parent, name, alternativeName))
                return false;
        }

        return true;

        static bool ContainsEntries(string parent, string name1, string name2)
        {
            var found1 = false;
            var found2 = false;
            try
            {
                foreach (var entry in Directory.EnumerateDirectories(parent))
                {
                    var name = Path.GetFileName(entry.AsSpan());
                    found1 |= name.SequenceEqual(name1);
                    found2 |= name.SequenceEqual(name2);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Both names exist, and nothing tells whether they are the same directory
                return true;
            }

            return found1 && found2;
        }
    }

    // Returns the full path with all its links replaced by their targets. The last parts of the path may not exist.
    private static string ResolveLinks(string path)
    {
        const int MaxLinks = 40;

        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (var i = 0; i < MaxLinks; i++)
        {
            var resolvedPath = ResolveFirstLink(path);
            if (resolvedPath is null)
                break;

            path = resolvedPath;
        }

        return path;

        static string? ResolveFirstLink(string path)
        {
            var end = Path.GetPathRoot(path)!.Length;
            while (end < path.Length)
            {
                var separatorIndex = path.IndexOf(Path.DirectorySeparatorChar, end, StringComparison.Ordinal);
                var directoryEnd = separatorIndex < 0 ? path.Length : separatorIndex;
                try
                {
                    var target = Directory.ResolveLinkTarget(path[..directoryEnd], returnFinalTarget: false);
                    if (target is not null)
                        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Join(target.FullName, path.AsSpan(directoryEnd))));
                }
                catch (IOException)
                {
                    // The directory does not exist, so neither do the next ones
                    return null;
                }
                catch (UnauthorizedAccessException)
                {
                    // The directory cannot be read: use its path as it is
                }

                end = directoryEnd + 1;
            }

            return null;
        }
    }
}
