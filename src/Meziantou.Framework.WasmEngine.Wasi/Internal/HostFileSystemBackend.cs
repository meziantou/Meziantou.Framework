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

    /// <summary>Opens a directory of a directory, without following a link.</summary>
    /// <exception cref="WasiException">The entry does not exist (<see cref="WasiErrno.NoEntry"/>), is a symbolic link (<see cref="WasiErrno.NotCapable"/>), or is not a directory (<see cref="WasiErrno.NotDirectory"/>).</exception>
    public abstract HostDirectory OpenDirectory(HostDirectory parent, string name);

    /// <summary>Returns the status of an entry (of a symbolic link, not of its target), or null when it does not exist.</summary>
    public abstract WasiFileStat? GetStat(HostDirectory directory, string? name);

    /// <summary>Returns the target of a symbolic link, as the platform stores it.</summary>
    /// <exception cref="WasiException">The entry is not a symbolic link (<see cref="WasiErrno.InvalidArgument"/>).</exception>
    public abstract string ReadSymbolicLink(HostDirectory directory, string name);

    /// <summary>Opens a regular file, never the target of a symbolic link (<see cref="WasiErrno.NotCapable"/>) nor a directory (<see cref="WasiErrno.IsDirectory"/>).</summary>
    public abstract Stream OpenFile(HostDirectory directory, string name, FileMode mode, FileAccess access);

    /// <summary>Returns the entries of a directory, without <c>.</c> and <c>..</c>; a symbolic link is not listed (<see cref="WasiErrno.NotCapable"/>).</summary>
    public abstract List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name);

    /// <summary>Creates a directory (<see cref="WasiErrno.Exists"/> when the entry exists).</summary>
    public abstract void CreateDirectory(HostDirectory directory, string name);

    /// <summary>Deletes an empty directory.</summary>
    public abstract void DeleteDirectory(HostDirectory directory, string name);

    /// <summary>Deletes a file or a symbolic link (not its target), but not a directory (<see cref="WasiErrno.IsDirectory"/>).</summary>
    public abstract void DeleteFile(HostDirectory directory, string name);

    /// <summary>Moves an entry, a symbolic link and not its target. Without <paramref name="replace"/>, an existing destination fails with <see cref="WasiErrno.Exists"/>.</summary>
    public abstract void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName, bool replace);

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
