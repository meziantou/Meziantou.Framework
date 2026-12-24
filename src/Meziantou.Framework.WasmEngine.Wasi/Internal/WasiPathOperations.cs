namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>The operations on the resolved paths that WASI Preview 1 and the components share.</summary>
internal static class WasiPathOperations
{
    /// <summary>
    /// Checks a rename as POSIX, before the permissions of the descriptors. The result is false when there is nothing to do:
    /// the two paths designate the same entry with the same name, or two hard links to the same file.
    /// </summary>
    public static bool CheckRename(WasiFileSystem fileSystem, in WasiPathEntry source, in WasiPathEntry destination)
    {
        var sourceStat = source.GetRequiredStat();
        if (sourceStat.Type != WasiFileType.Directory && (source.TrailingSlash || destination.TrailingSlash))
            throw new WasiException(WasiErrno.NotDirectory);

        // The directory of a descriptor (".") and the root cannot be moved or replaced
        if (source.Name is null || destination.Name is null)
            throw new WasiException(WasiErrno.Busy);

        // The names are compared by the file system: 'Foo' is the directory 'foo' when the names ignore the case
        if (destination.Stat is { } destinationStat && IsSameFile(sourceStat, destinationStat))
            return !string.Equals(source.Name, destination.Name, StringComparison.Ordinal) && IsSameEntry(source, destination, sourceStat);

        if (!fileSystem.KeepsOpenDirectories)
        {
            var sourcePath = source.GetPath();
            var destinationPath = destination.GetPath();
            if (string.Equals(sourcePath, destinationPath, StringComparison.Ordinal))
                return false;

            if (WasiPaths.IsSameOrInside(destinationPath, sourcePath))
                throw new WasiException(WasiErrno.InvalidArgument);
        }

        return true;
    }

    /// <summary>Renames an entry that <see cref="CheckRename"/> accepted: a file replaces a file, and a directory replaces an empty directory.</summary>
    public static void Rename(WasiFileSystem fileSystem, in WasiPathEntry source, in WasiPathEntry destination, WasmStore? store)
    {
        var sourceStat = source.GetRequiredStat();
        if (destination.Stat is { } destinationStat && !IsSameFile(sourceStat, destinationStat))
        {
            if (sourceStat.Type == WasiFileType.Directory)
            {
                if (destinationStat.Type != WasiFileType.Directory)
                    throw new WasiException(IsInside(fileSystem, destination.Directory, sourceStat, store) ? WasiErrno.InvalidArgument : WasiErrno.NotDirectory);

                if (!destination.Directory.IsEmptyDirectory(destination.Name!))
                    throw new WasiException(IsInside(fileSystem, destination.Directory, sourceStat, store) ? WasiErrno.InvalidArgument : WasiErrno.NotEmpty);
            }
            else if (destinationStat.Type == WasiFileType.Directory)
            {
                throw new WasiException(WasiErrno.IsDirectory);
            }
        }

        source.Directory.Move(source.Name!, destination.Directory, destination.Name!, replace: destination.Stat is not null, store);
    }

    /// <summary>
    /// Whether a directory is the given one, or is inside it: the error of the move of a directory into itself comes before
    /// the errors of the destination. <see cref="CheckRename"/> compares the paths of the other file systems.
    /// </summary>
    private static bool IsInside(WasiFileSystem fileSystem, WasiOpenDirectory directory, WasiFileStat container, WasmStore? store)
    {
        if (!fileSystem.KeepsOpenDirectories || container.Inode == 0)
            return false;

        WasiOpenDirectory? current = null;
        try
        {
            while (true)
            {
                WasiSleep.CheckInterrupt(store);
                if ((current ?? directory).GetStat(name: null)?.Inode == container.Inode)
                    return true;

                var parent = (current ?? directory).OpenParent();
                current?.Dispose();
                current = parent;
                if (parent is null)
                    return false;
            }
        }
        finally
        {
            current?.Dispose();
        }
    }

    private static bool IsSameFile(WasiFileStat left, WasiFileStat right) => left.Inode != 0 && left.Inode == right.Inode && left.Type == right.Type;

    /// <summary>
    /// Whether two distinct names of the same file are the same entry, whose rename changes the case of the name, and not
    /// two hard links.
    /// </summary>
    private static bool IsSameEntry(in WasiPathEntry source, in WasiPathEntry destination, WasiFileStat stat)
    {
        if (stat.Type == WasiFileType.Directory || stat.LinkCount <= 1)
            return true;

        // The names differ only by their case in the same directory: a file system that ignores the case has one entry.
        // Else the directory has the two names
        if (!string.Equals(source.Name, destination.Name, StringComparison.OrdinalIgnoreCase) || source.Directory.GetStat(name: null)?.Inode != destination.Directory.GetStat(name: null)?.Inode)
            return false;

        var names = 0;
        foreach (var entry in source.Directory.EnumerateEntries())
        {
            if (string.Equals(entry.Name, source.Name, StringComparison.Ordinal) || string.Equals(entry.Name, destination.Name, StringComparison.Ordinal))
            {
                names++;
            }
        }

        return names < 2;
    }

    /// <summary>Removes an empty directory.</summary>
    /// <param name="entry">The entry to remove.</param>
    /// <param name="requireWrite">Checks the permissions, once the entry is known to be an empty directory.</param>
    public static void RemoveDirectory(in WasiPathEntry entry, Action requireWrite)
    {
        if (entry.GetRequiredStat().Type != WasiFileType.Directory)
            throw new WasiException(WasiErrno.NotDirectory);

        // The directory of the descriptor (".") or the root cannot be removed
        if (entry.Name is null)
            throw new WasiException(WasiErrno.Busy);

        if (!entry.Directory.IsEmptyDirectory(entry.Name))
            throw new WasiException(WasiErrno.NotEmpty);

        requireWrite();
        entry.Directory.DeleteDirectory(entry.Name);
    }

    /// <summary>Checks the target of a symbolic link to create: it is relative, and has at most <see cref="WasiImplementation.MaxPathLength"/> bytes.</summary>
    public static void CheckLinkTarget(string target)
    {
        if (target.Length == 0)
            throw new WasiException(WasiErrno.NoEntry);

        // An absolute link could designate a file outside of the file system
        if (target[0] == '/')
            throw new WasiException(WasiErrno.NotPermitted);

        WasiPathResolver.CheckPath(target);
    }
}
