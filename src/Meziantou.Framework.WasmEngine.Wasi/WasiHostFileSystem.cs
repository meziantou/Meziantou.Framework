using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi;

/// <summary>A file system whose files are the files of a directory of the disk, which the module cannot leave.</summary>
/// <remarks>
/// <para>
/// WASI resolves the paths of the module before calling the file system: it follows the symbolic links itself, and
/// rejects the paths and the links that leave the directory, the absolute paths and the absolute links. This file system
/// also rejects the names that are not portable on Windows (<c>\</c>, <c>:</c>, <c>*</c>, <c>?</c>, <c>"</c>,
/// <c>&lt;</c>, <c>&gt;</c>, <c>|</c>, the control characters, the reserved names such as <c>CON</c> or <c>NUL</c>, and the
/// names that end with a dot or a space) on Windows.
/// </para>
/// <para>
/// The operating system never follows a symbolic link. Each operation opens the directory, then each directory of the
/// path, without following the links, and acts on the last name relative to the last directory it opened: a path whose
/// entries before the last one are not all directories (a link, a junction) fails with <see cref="WasiErrno.NotCapable"/>,
/// as does opening or listing a link. On Windows, Linux and macOS (64-bit processes), a process of the host that replaces
/// a directory with a link during an operation cannot make the operation follow the link either. On the other platforms
/// (the browser, FreeBSD, the 32-bit processes), the operations use the full paths of the files: each directory of a path
/// is checked before the operation, so do not give the module a directory that untrusted processes can change.
/// </para>
/// <para>
/// The module cannot create a link whose target is absolute, or whose <c>..</c> climb above the directory, counted from
/// the location of the link, nor move a link to a place where its target would climb above the directory
/// (<see cref="WasiErrno.NotPermitted"/>). It can still move a directory that holds a link: the programs of the host that
/// follow the link could then leave the directory. Set <see cref="AllowSymbolicLinkCreation"/> to <see langword="false"/>
/// when the programs of the host follow the links of the directory.
/// </para>
/// <para>
/// The hard links are supported on Windows (NTFS, ReFS), Linux, macOS and FreeBSD: a hard link never follows a symbolic
/// link, so that the module cannot link a file outside of the directory. The serial numbers of the files (which tell the
/// hard links of a file) and their numbers of links come from the platform on Windows, Linux and macOS.
/// </para>
/// </remarks>
public sealed class WasiHostFileSystem : WasiFileSystem
{
    private readonly string _root;
    private readonly bool _isReadOnly;
    private readonly HostFileSystemBackend _backend;

    /// <summary>Initializes a new instance of the <see cref="WasiHostFileSystem"/> class.</summary>
    /// <param name="rootDirectory">The directory of the files. It must exist.</param>
    /// <param name="isReadOnly">Whether the module can only read the files.</param>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public WasiHostFileSystem(string rootDirectory, bool isReadOnly = false)
        : this(rootDirectory, isReadOnly, HostFileSystemBackend.Default)
    {
    }

    internal WasiHostFileSystem(string rootDirectory, bool isReadOnly, HostFileSystemBackend backend)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("The directory '" + rootDirectory + "' does not exist");

        _root = root;
        _isReadOnly = isReadOnly;
        _backend = backend;
    }

    /// <summary>Gets the full path of the directory of the files.</summary>
    public string RootDirectory => _root;

    /// <inheritdoc/>
    public override bool IsReadOnly => _isReadOnly;

    /// <summary>
    /// Gets a value indicating whether the module can create symbolic links. When <see langword="false"/>, creating a link
    /// fails with <see cref="WasiErrno.NotSupported"/>; WASI still follows the links that the directory holds. The default
    /// value is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// WASI never lets the module leave the directory through a link, but the programs of the host follow the links
    /// themselves. The module cannot create a link that leaves the directory, but it can move a directory that holds a link
    /// to a place where the target of the link is outside of the directory. Disable the creation of the links when the
    /// programs of the host read the directory and follow its links.
    /// </remarks>
    public bool AllowSymbolicLinkCreation { get; init; } = true;

    private void ThrowIfReadOnly()
    {
        if (_isReadOnly)
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);
    }

    /// <summary>
    /// Opens the directory of the last entry of a canonical path, after checking its names: the root, then each directory
    /// of the path without following the links. The name is null for the root.
    /// </summary>
    /// <exception cref="WasiException">An entry before the last one does not exist (<see cref="WasiErrno.NoEntry"/>), is not a directory (<see cref="WasiErrno.NotDirectory"/>), or is a link (<see cref="WasiErrno.NotCapable"/>).</exception>
    private Entry Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
            return new Entry(_backend.OpenRoot(_root), Name: null);

        var segments = path.Split('/');
        foreach (var segment in segments)
        {
            ValidateName(segment);
        }

        var directory = _backend.OpenRoot(_root);
        try
        {
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var child = _backend.OpenDirectory(directory, segments[i]);
                directory.Dispose();
                directory = child;
            }
        }
        catch
        {
            directory.Dispose();
            throw;
        }

        return new Entry(directory, segments[^1]);
    }

    /// <summary>Opens the directory of the last entry of a path as <see cref="Open"/>, or returns null when an entry before the last one does not exist or is not a directory.</summary>
    private Entry? TryOpen(string path)
    {
        try
        {
            return Open(path);
        }
        catch (WasiException ex) when (ex.Errno is WasiErrno.NoEntry or WasiErrno.NotDirectory)
        {
            return null;
        }
    }

    private static void ValidateName(string name)
    {
        if (name.Length is 0 or > 255 || name is "." or "..")
            throw new WasiException(name.Length > 255 ? WasiErrno.NameTooLong : WasiErrno.InvalidArgument);

        if (name.Contains('\0', StringComparison.Ordinal))
            throw new WasiException(WasiErrno.InvalidArgument);

        if (!OperatingSystem.IsWindows())
            return;

        foreach (var c in name)
        {
            if (c < 32 || c is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                throw new WasiException(WasiErrno.InvalidArgument);
        }

        // Windows removes the trailing dots and spaces, and gives the reserved names (with any extension) to devices
        if (name[^1] is '.' or ' ')
            throw new WasiException(WasiErrno.InvalidArgument);

        var stem = name.AsSpan();
        var dot = stem.IndexOf('.');
        if (dot >= 0)
        {
            stem = stem[..dot];
        }

        stem = stem.TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && (char.IsAsciiDigit(stem[3]) || stem[3] is '\u00B9' or '\u00B2' or '\u00B3')))
        {
            throw new WasiException(WasiErrno.InvalidArgument);
        }
    }

    private static char[] HostSeparators { get; } = OperatingSystem.IsWindows() ? ['\\', '/'] : ['/'];

    /// <summary>Throws when the <c>..</c> of the target of a link climb above the root, counted from the directory of the link.</summary>
    /// <param name="path">The canonical path of the link.</param>
    /// <param name="hostTarget">The target of the link, with the separators of the platform.</param>
    private static void ThrowIfLinkLeavesRoot(string path, string hostTarget)
    {
        var depth = path.AsSpan().Count('/');
        foreach (var segment in hostTarget.Split(HostSeparators))
        {
            if (segment is "" or ".")
                continue;

            depth += segment == ".." ? -1 : 1;
            if (depth < 0)
                throw new WasiException(WasiErrno.NotPermitted);
        }
    }

    /// <summary>Returns whether the target of a link to create is a directory, without following the links: Windows has distinct links for the files and the directories.</summary>
    private bool IsDirectoryTarget(string path, string target)
    {
        var segments = new List<string>(path.Split('/'));
        segments.RemoveAt(segments.Count - 1);
        foreach (var segment in target.Split('/'))
        {
            if (segment is "" or ".")
                continue;

            if (segment == "..")
            {
                if (segments.Count == 0)
                    return false;

                segments.RemoveAt(segments.Count - 1);
            }
            else
            {
                segments.Add(segment);
            }
        }

        try
        {
            return GetStat(string.Join('/', segments)) is { Type: WasiFileType.Directory };
        }
        catch (WasiException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public override WasiFileStat? GetStat(string path)
    {
        if (TryOpen(path) is not { } entry)
            return null;

        using (entry)
        {
            return _backend.GetStat(entry.Directory, entry.Name);
        }
    }

    /// <inheritdoc/>
    public override string ReadSymbolicLink(string path)
    {
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.InvalidArgument);

        var target = _backend.ReadSymbolicLink(entry.Directory, entry.Name);

        // An absolute target (C:\, \\server\share, /) starts with '/': WASI does not follow it
        var rooted = Path.IsPathRooted(target);
        if (OperatingSystem.IsWindows())
        {
            target = target.Replace('\\', '/');
        }

        return rooted && target is not ['/', ..] ? "/" + target : target;
    }

    /// <inheritdoc/>
    public override Stream OpenFile(string path, FileMode mode, FileAccess access)
    {
        using var entry = Open(path);
        if (_isReadOnly && (access.HasFlag(FileAccess.Write) || mode is FileMode.Create or FileMode.CreateNew or FileMode.Truncate or FileMode.Append || (mode is FileMode.OpenOrCreate && (entry.Name is null || _backend.GetStat(entry.Directory, entry.Name) is null))))
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);

        if (entry.Name is null)
            throw new WasiException(WasiErrno.IsDirectory);

        return _backend.OpenFile(entry.Directory, entry.Name, mode, access);
    }

    /// <inheritdoc/>
    public override IEnumerable<WasiDirectoryEntry> EnumerateDirectory(string path)
    {
        using var entry = Open(path);
        return _backend.EnumerateDirectory(entry.Directory, entry.Name);
    }

    /// <inheritdoc/>
    public override void CreateDirectory(string path)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.Exists);

        _backend.CreateDirectory(entry.Directory, entry.Name);
    }

    /// <inheritdoc/>
    public override void DeleteDirectory(string path)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.Busy);

        _backend.DeleteDirectory(entry.Directory, entry.Name);
    }

    /// <inheritdoc/>
    public override void DeleteFile(string path)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.IsDirectory);

        _backend.DeleteFile(entry.Directory, entry.Name);
    }

    /// <inheritdoc/>
    public override void Move(string sourcePath, string destinationPath) => Move(sourcePath, destinationPath, replace: false);

    /// <inheritdoc/>
    public override void Replace(string sourcePath, string destinationPath) => Move(sourcePath, destinationPath, replace: true);

    private void Move(string sourcePath, string destinationPath, bool replace)
    {
        ThrowIfReadOnly();
        using var source = Open(sourcePath);
        using var destination = Open(destinationPath);
        if (source.Name is null)
            throw new WasiException(WasiErrno.Busy);

        var stat = _backend.GetStat(source.Directory, source.Name) ?? throw new WasiException(WasiErrno.NoEntry);
        if (destination.Name is null)
            throw new WasiException(replace ? WasiErrno.IsDirectory : WasiErrno.Exists);

        if (replace && (stat.Type == WasiFileType.Directory || _backend.GetStat(destination.Directory, destination.Name) is { Type: WasiFileType.Directory }))
            throw new WasiException(WasiErrno.IsDirectory);

        // A relative link means another file at another depth: its target must not climb above the root from there
        if (stat.Type == WasiFileType.SymbolicLink && _backend.ReadSymbolicLink(source.Directory, source.Name) is var target && !Path.IsPathRooted(target))
        {
            ThrowIfLinkLeavesRoot(destinationPath, target);
        }

        _backend.Move(source.Directory, source.Name, destination.Directory, destination.Name, replace);
    }

    /// <inheritdoc/>
    public override void SetTimes(string path, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        _backend.SetTimes(entry.Directory, entry.Name, lastAccessTime, lastWriteTime);
    }

    /// <inheritdoc/>
    public override void CreateSymbolicLink(string path, string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfReadOnly();
        if (!AllowSymbolicLinkCreation)
            throw new WasiException(WasiErrno.NotSupported);

        using var entry = Open(path);
        if (entry.Name is null || _backend.GetStat(entry.Directory, entry.Name) is not null)
            throw new WasiException(WasiErrno.Exists);

        var hostTarget = OperatingSystem.IsWindows() ? target.Replace('/', '\\') : target;

        // The links are relative: an absolute target (a drive, a share, a path from the root) designates a file outside
        // of the directory for the programs of the host that follow the link. Nor can the '..' of the target climb above
        // the root, counted from the directory of the link
        if (Path.IsPathRooted(hostTarget) || (OperatingSystem.IsWindows() && hostTarget.Contains(':', StringComparison.Ordinal)))
            throw new WasiException(WasiErrno.NotPermitted);

        ThrowIfLinkLeavesRoot(path, hostTarget);
        _backend.CreateSymbolicLink(entry.Directory, entry.Name, hostTarget, isDirectory: OperatingSystem.IsWindows() && IsDirectoryTarget(path, target));
    }

    /// <inheritdoc/>
    public override void CreateHardLink(string path, string existingPath)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        using var existing = Open(existingPath);
        if (existing.Name is null)
            throw new WasiException(WasiErrno.NotPermitted);

        var existingStat = _backend.GetStat(existing.Directory, existing.Name) ?? throw new WasiException(WasiErrno.NoEntry);
        if (existingStat.Type == WasiFileType.Directory)
            throw new WasiException(WasiErrno.NotPermitted);

        if (entry.Name is null || _backend.GetStat(entry.Directory, entry.Name) is not null)
            throw new WasiException(WasiErrno.Exists);

        _backend.CreateHardLink(entry.Directory, entry.Name, existing.Directory, existing.Name);
    }

    /// <summary>An open directory and the name of an entry of it, or null for the directory itself.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Entry(HostDirectory Directory, string? Name) : IDisposable
    {
        public void Dispose() => Directory.Dispose();
    }
}
