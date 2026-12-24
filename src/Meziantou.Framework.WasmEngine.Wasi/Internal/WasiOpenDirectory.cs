namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// An open directory of a <see cref="WasiFileSystem"/>: its operations name an entry of the directory (a name without
/// separators, which is not <c>.</c> or <c>..</c>), so that a path is resolved from directory to directory, without
/// starting again from the root for each segment.
/// </summary>
/// <remarks>
/// No operation follows a symbolic link. When <see cref="WasiFileSystem.KeepsOpenDirectories"/> is true, the object
/// designates the same directory until it is disposed, even when the directory is moved or replaced. Else, it is valid
/// for one operation of the module: it can be a path whose entries were checked when it was opened.
/// </remarks>
internal abstract class WasiOpenDirectory : IDisposable
{
    /// <summary>Returns the status of an entry (of a symbolic link, not of its target), or of the directory itself for null. The result is null when the entry does not exist.</summary>
    public abstract WasiFileStat? GetStat(string? name);

    /// <summary>
    /// Opens a directory of the directory. The result is <see cref="WasiErrno.Success"/>, or the error: the entry does not
    /// exist (<see cref="WasiErrno.NoEntry"/>), is a symbolic link (<see cref="WasiErrno.NotCapable"/>), or is not a
    /// directory (<see cref="WasiErrno.NotDirectory"/>).
    /// </summary>
    public abstract WasiErrno TryOpenDirectory(string name, out WasiOpenDirectory? directory);

    /// <summary>Opens the directory again: the new object is disposed separately.</summary>
    public abstract WasiOpenDirectory OpenAgain();

    /// <summary>Returns the serial number of the parent of the directory, or of the directory itself when it is the root of the file system (0 when unknown).</summary>
    public abstract ulong GetParentInode();

    /// <summary>Returns the target of a symbolic link (see <see cref="WasiFileSystem.ReadSymbolicLink"/>).</summary>
    public abstract string ReadSymbolicLink(string name);

    /// <summary>Opens a regular file (see <see cref="WasiFileSystem.OpenFile"/>).</summary>
    public abstract Stream OpenFile(string name, FileMode mode, FileAccess access);

    /// <summary>Returns the entries of the directory, without <c>.</c> and <c>..</c>.</summary>
    public abstract IEnumerable<WasiDirectoryEntry> EnumerateEntries();

    /// <summary>Returns whether a directory of the directory has no entry, without listing all of them.</summary>
    public abstract bool IsEmptyDirectory(string name);

    public abstract void CreateDirectory(string name);

    /// <summary>Deletes an empty directory of the directory.</summary>
    public abstract void DeleteDirectory(string name);

    /// <summary>Deletes a file or a symbolic link.</summary>
    public abstract void DeleteFile(string name);

    /// <summary>
    /// Moves an entry to a directory of the same file system. With <paramref name="replace"/>, it replaces the existing
    /// destination: a file or a symbolic link replaces a file or a symbolic link, and a directory replaces an empty
    /// directory. The destination is not lost when the move fails.
    /// </summary>
    public abstract void Move(string name, WasiOpenDirectory destination, string destinationName, bool replace, WasmStore? store);

    /// <summary>Changes the times of an entry, or of the directory itself for null.</summary>
    public abstract void SetTimes(string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime);

    public abstract void CreateSymbolicLink(string name, string target, WasmStore? store);

    /// <summary>Creates a hard link in the directory to a file of an open directory of the same file system.</summary>
    public abstract void CreateHardLink(string name, WasiOpenDirectory existingDirectory, string existingName, WasmStore? store);

    /// <summary>
    /// Opens the parent of the directory to check the target of a symbolic link, or returns null when the directory is the
    /// root of the file system. Only the file systems that keep their directories open (<see cref="WasiFileSystem.KeepsOpenDirectories"/>) have it.
    /// </summary>
    public virtual WasiOpenDirectory? OpenParent() => throw new NotSupportedException();

    public virtual void Dispose()
    {
    }
}

/// <summary>A directory of a file system that only has the operations on the paths (<see cref="WasiFileSystem"/>): the entries of its path were checked when it was opened.</summary>
internal sealed class WasiPathDirectory(WasiFileSystem fileSystem, string path) : WasiOpenDirectory
{
    /// <summary>The longest path given to a file system, in characters: the path of each directory of a path is a new string.</summary>
    private const int MaxLength = 32 * 1024;

    private string Combine(string? name)
    {
        if (name is null)
            return path;

        if (path.Length + name.Length >= MaxLength)
            throw new WasiException(WasiErrno.NameTooLong);

        return WasiPaths.Combine(path, name);
    }

    private static string Combine(WasiOpenDirectory directory, string name) => ((WasiPathDirectory)directory).Combine(name);

    public override WasiFileStat? GetStat(string? name) => fileSystem.GetStat(Combine(name));

    public override WasiErrno TryOpenDirectory(string name, out WasiOpenDirectory? directory)
    {
        directory = null;
        var childPath = Combine(name);
        switch (fileSystem.GetStat(childPath))
        {
            case null:
                return WasiErrno.NoEntry;

            case { Type: WasiFileType.SymbolicLink }:
                return WasiErrno.NotCapable;

            case { Type: not WasiFileType.Directory }:
                return WasiErrno.NotDirectory;

            default:
                directory = new WasiPathDirectory(fileSystem, childPath);
                return WasiErrno.Success;
        }
    }

    public override WasiOpenDirectory OpenAgain() => new WasiPathDirectory(fileSystem, path);

    public override ulong GetParentInode() => fileSystem.GetStat(path.Length == 0 ? path : WasiPaths.GetParent(path))?.Inode ?? 0;

    public override string ReadSymbolicLink(string name) => fileSystem.ReadSymbolicLink(Combine(name));

    public override Stream OpenFile(string name, FileMode mode, FileAccess access) => fileSystem.OpenFile(Combine(name), mode, access);

    public override IEnumerable<WasiDirectoryEntry> EnumerateEntries() => fileSystem.EnumerateDirectory(path);

    public override bool IsEmptyDirectory(string name) => !fileSystem.EnumerateDirectory(Combine(name)).Any();

    public override void CreateDirectory(string name) => fileSystem.CreateDirectory(Combine(name));

    public override void DeleteDirectory(string name) => fileSystem.DeleteDirectory(Combine(name));

    public override void DeleteFile(string name) => fileSystem.DeleteFile(Combine(name));

    public override void Move(string name, WasiOpenDirectory destination, string destinationName, bool replace, WasmStore? store)
    {
        var sourcePath = Combine(name);
        var destinationPath = Combine(destination, destinationName);
        if (!replace)
        {
            fileSystem.Move(sourcePath, destinationPath);
            return;
        }

        var stat = fileSystem.GetStat(sourcePath) ?? throw new WasiException(WasiErrno.NoEntry);
        if (stat.Inode != 0 && fileSystem.GetStat(destinationPath) is { } existing && existing.Inode == stat.Inode)
        {
            // The rename changes the case of the name: the destination is the source, so it cannot be deleted first
            fileSystem.Move(sourcePath, destinationPath);
            return;
        }

        if (stat.Type != WasiFileType.Directory)
        {
            fileSystem.Replace(sourcePath, destinationPath);
            return;
        }

        // The public operations have no replacement of a directory: the destination, which is empty, is created again when
        // the move fails
        fileSystem.DeleteDirectory(destinationPath);
        try
        {
            fileSystem.Move(sourcePath, destinationPath);
        }
        catch
        {
            if (fileSystem.GetStat(destinationPath) is null)
            {
                fileSystem.CreateDirectory(destinationPath);
            }

            throw;
        }
    }

    public override void SetTimes(string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => fileSystem.SetTimes(Combine(name), lastAccessTime, lastWriteTime);

    public override void CreateSymbolicLink(string name, string target, WasmStore? store) => fileSystem.CreateSymbolicLink(Combine(name), target);

    public override void CreateHardLink(string name, WasiOpenDirectory existingDirectory, string existingName, WasmStore? store) => fileSystem.CreateHardLink(Combine(name), Combine(existingDirectory, existingName));
}
