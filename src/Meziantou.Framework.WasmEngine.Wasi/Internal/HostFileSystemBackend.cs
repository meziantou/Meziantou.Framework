using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>A directory of the disk opened by a <see cref="HostFileSystemBackend"/>: the operations name its entries.</summary>
internal abstract class HostDirectory : IDisposable
{
    public abstract void Dispose();
}

/// <summary>
/// The operations of <see cref="WasiHostFileSystem"/> on the disk. An operation names an entry of an open directory
/// (<see cref="HostDirectory"/>), or the directory itself when the name is null: <see cref="WasiHostFileSystem"/> opens the
/// root, then each directory of a path without following the links, so that a link put in place of a directory, even by
/// another process during the operation, is never followed.
/// </summary>
/// <remarks>
/// The names are the names that <see cref="WasiHostFileSystem"/> validated: not empty, without separators, <c>.</c> or
/// <c>..</c>. The methods throw a <see cref="WasiException"/> for the errors: <see cref="WasiErrno.NoEntry"/> when the
/// entry does not exist, <see cref="WasiErrno.NotCapable"/> when an operation would follow a symbolic link.
/// </remarks>
internal abstract class HostFileSystemBackend
{
    private const ulong Mix = 0x9E3779B97F4A7C15;

    /// <summary>Gets the backend of the platform: the operations relative to the open directories on Windows, Linux and macOS (64-bit processes), the operations on the full paths elsewhere.</summary>
    public static HostFileSystemBackend Default { get; } = CreateDefault();

    /// <summary>Gets whether the operations are relative to open directories: a process that changes the directories during an operation cannot make it follow a link.</summary>
    public abstract bool IsRelativeToOpenDirectories { get; }

    /// <summary>
    /// Gets whether an open directory stays open for the descriptors of the module: it designates the same directory after it
    /// is moved, and <see cref="OpenParent"/>, <see cref="GetStat(FileStream)"/> and <see cref="TrySetTimes"/> are supported.
    /// On Windows, a directory cannot be moved while one of its files or directories is open: the module holds only the root.
    /// </summary>
    public virtual bool KeepsOpenDirectories => false;

    /// <summary>Gets whether the status of a file has its number of hard links.</summary>
    public virtual bool ReportsLinks => true;

    private static HostFileSystemBackend CreateDefault()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsHostFileSystemBackend();

        if (Environment.Is64BitProcess && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
            return new UnixHostFileSystemBackend();

        return new PathHostFileSystemBackend();
    }

    /// <summary>Opens the root of a file system, following the links of its path (the path is given by the host).</summary>
    public abstract HostDirectory OpenRoot(string fullPath);

    /// <summary>
    /// Opens a directory of a directory, without following a link. The result is null when the entry does not exist
    /// (<see cref="WasiErrno.NoEntry"/>), is a symbolic link (<see cref="WasiErrno.NotCapable"/>), or is not a directory
    /// (<see cref="WasiErrno.NotDirectory"/>).
    /// </summary>
    public abstract HostDirectory? TryOpenDirectory(HostDirectory parent, string name, out WasiErrno errno);

    /// <summary>Opens a directory of a directory, without following a link.</summary>
    /// <exception cref="WasiException">The error of <see cref="TryOpenDirectory"/>.</exception>
    public HostDirectory OpenDirectory(HostDirectory parent, string name) => TryOpenDirectory(parent, name, out var errno) ?? throw new WasiException(errno);

    /// <summary>Opens a directory again: the result is disposed separately.</summary>
    public virtual HostDirectory OpenAgain(HostDirectory directory) => throw new NotSupportedException();

    /// <summary>Opens the parent of a directory, or returns null for the root that <see cref="OpenRoot"/> opened (see <see cref="KeepsOpenDirectories"/>).</summary>
    public virtual HostDirectory? OpenParent(HostDirectory directory) => throw new NotSupportedException();

    /// <summary>Returns the status of an open file, or null when the backend needs its path.</summary>
    public virtual WasiFileStat? GetStat(FileStream stream) => null;

    /// <summary>Changes the times of an open file, or returns false when the backend needs its path.</summary>
    public virtual bool TrySetTimes(FileStream stream, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => false;

    /// <summary>Returns the status of an entry (of a symbolic link, not of its target), or null when it does not exist.</summary>
    public abstract WasiFileStat? GetStat(HostDirectory directory, string? name);

    /// <summary>Returns the target of a symbolic link, as the platform stores it.</summary>
    /// <exception cref="WasiException">The entry is not a symbolic link (<see cref="WasiErrno.InvalidArgument"/>).</exception>
    public abstract string ReadSymbolicLink(HostDirectory directory, string name);

    /// <summary>Opens a regular file, never the target of a symbolic link (<see cref="WasiErrno.NotCapable"/>) nor a directory (<see cref="WasiErrno.IsDirectory"/>).</summary>
    public abstract Stream OpenFile(HostDirectory directory, string name, FileMode mode, FileAccess access);

    /// <summary>Returns the entries of a directory, without <c>.</c> and <c>..</c>; a symbolic link is not listed (<see cref="WasiErrno.NotCapable"/>).</summary>
    public abstract List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name);

    /// <summary>Returns whether a directory has no entry.</summary>
    public abstract bool IsEmptyDirectory(HostDirectory directory, string name);

    /// <summary>Creates a directory (<see cref="WasiErrno.Exists"/> when the entry exists).</summary>
    public abstract void CreateDirectory(HostDirectory directory, string name);

    /// <summary>Deletes an empty directory.</summary>
    public abstract void DeleteDirectory(HostDirectory directory, string name);

    /// <summary>Deletes a file or a symbolic link (not its target), but not a directory (<see cref="WasiErrno.IsDirectory"/>).</summary>
    public abstract void DeleteFile(HostDirectory directory, string name);

    /// <summary>
    /// Moves an entry, a symbolic link and not its target. Without <paramref name="replace"/>, an existing destination fails
    /// with <see cref="WasiErrno.Exists"/>. The destination of a directory does not exist, or is the source with another
    /// case (see <see cref="ReplaceDirectory"/>).
    /// </summary>
    public abstract void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName, bool replace);

    /// <summary>
    /// Moves a directory over another directory, which is empty (<see cref="WasiErrno.NotEmpty"/>). The default
    /// implementation is for the platforms without such a rename: it moves the destination aside, so that the two directories
    /// come back when the move, or the deletion of the destination, fails.
    /// </summary>
    public virtual void ReplaceDirectory(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName)
    {
        if (!IsEmptyDirectory(destinationDirectory, destinationName))
            throw new WasiException(WasiErrno.NotEmpty);

        var asideName = ".wasi-" + Guid.NewGuid().ToString("N");
        Move(destinationDirectory, destinationName, destinationDirectory, asideName, replace: false);
        var isMoved = false;
        try
        {
            Move(sourceDirectory, sourceName, destinationDirectory, destinationName, replace: false);
            isMoved = true;

            // Another process can have added a file to the directory since the check, or can use it
            DeleteDirectory(destinationDirectory, asideName);
        }
        catch
        {
            if (isMoved)
            {
                Move(destinationDirectory, destinationName, sourceDirectory, sourceName, replace: false);
            }

            Move(destinationDirectory, asideName, destinationDirectory, destinationName, replace: false);
            throw;
        }
    }

    /// <summary>Changes the times of an entry (of a symbolic link, not of its target).</summary>
    public abstract void SetTimes(HostDirectory directory, string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime);

    /// <summary>Creates a symbolic link whose target is relative, with the separators of the platform.</summary>
    /// <param name="directory">The directory of the link.</param>
    /// <param name="name">The name of the link.</param>
    /// <param name="target">The target.</param>
    /// <param name="isDirectory">Whether the target is a directory (Windows has distinct links for the files and the directories).</param>
    public abstract void CreateSymbolicLink(HostDirectory directory, string name, string target, bool isDirectory);

    /// <summary>Creates a hard link to a file or to a symbolic link (never to its target).</summary>
    public abstract void CreateHardLink(HostDirectory directory, string name, HostDirectory existingDirectory, string existingName);

    /// <summary>Combines the serial number of a file with its volume: the files of distinct volumes have distinct serial numbers.</summary>
    public static ulong GetInode(ulong index, ulong volume)
    {
        var inode = index ^ (volume * Mix);
        return inode == 0 ? 1 : inode;
    }
}
