using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// An entry that a path of the module designates: its name in an open directory, or the directory of the descriptor itself
/// when the name is null. The status is the one that the resolution read, or null when the entry does not exist.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct WasiPathEntry(WasiOpenDirectory directory, bool ownsDirectory, List<string> parents, string? name, WasiFileStat? stat, bool trailingSlash) : IDisposable
{
    /// <summary>The directory of the entry.</summary>
    public WasiOpenDirectory Directory { get; } = directory;

    public string? Name { get; } = name;

    public WasiFileStat? Stat { get; } = stat;

    /// <summary>Whether the path designates a directory: it ends with a slash, or with a segment <c>.</c> or <c>..</c>.</summary>
    public bool TrailingSlash { get; } = trailingSlash;

    /// <summary>The number of directories between the start of the resolution (see <see cref="GetPath"/>) and the entry.</summary>
    public int Depth => parents.Count + (Name is null ? 0 : 1);

    /// <summary>
    /// Returns the canonical path of the entry: from the root when the file system does not keep its directories open
    /// (<see cref="WasiFileSystem.KeepsOpenDirectories"/>), from the directory of the descriptor otherwise.
    /// </summary>
    public string GetPath()
    {
        var parent = string.Join('/', parents);
        return Name is null ? parent : WasiPaths.Combine(parent, Name);
    }

    public WasiFileStat GetRequiredStat() => Stat ?? throw new WasiException(WasiErrno.NoEntry);

    public void Dispose()
    {
        if (ownsDirectory)
        {
            Directory.Dispose();
        }
    }
}

/// <summary>
/// Resolves the paths of the module, from open directory to open directory: the symbolic links are read and followed here,
/// never by the file system.
/// </summary>
internal sealed class WasiPathResolver : IDisposable
{
    /// <summary>
    /// The largest number of directories from the root of the file system (or from the directory of the descriptor, for the
    /// part of the path that is before it) to an entry: deeper, a path fails with <see cref="WasiErrno.NameTooLong"/>.
    /// </summary>
    internal const int MaxDepth = 1024;

    /// <summary>
    /// The number of directories that stay open during a resolution: a <c>..</c> that goes back beyond them opens the
    /// directories of the path again, so that a deep path does not use a handle of the process for each of its directories.
    /// </summary>
    internal const int MaxOpenDirectories = 64;

    private readonly WasmStore? _store;
    private readonly List<string> _names = [];

    // The directory of each name, or null for the directories that were closed. The last one is opened again when it is needed
    private readonly List<WasiOpenDirectory?> _directories = [];
    private readonly int _baseDepth;

    // Whether '..' can leave the start of the resolution, up to the root of the file system
    private readonly bool _canLeaveStart;
    private WasiOpenDirectory _start;
    private bool _ownsStart;
    private int _floor;

    private WasiPathResolver(WasiOpenDirectory start, bool ownsStart, int baseDepth, bool canLeaveStart, WasmStore? store)
    {
        _start = start;
        _ownsStart = ownsStart;
        _baseDepth = baseDepth;
        _canLeaveStart = canLeaveStart;
        _store = store;
    }

    /// <summary>
    /// Resolves a path of the module relative to the directory of a descriptor: the result is an entry inside the
    /// directory. The entries before the last one are directories, or symbolic links that are followed; the last entry is
    /// followed when <paramref name="followFinalLink"/> is true or when the path ends with a slash. The absolute paths, the
    /// paths and the links that leave the directory, and the absolute links fail with <see cref="WasiErrno.NotCapable"/>.
    /// </summary>
    /// <remarks>The interruption of <paramref name="store"/> is checked at each segment: its exception is a <see cref="WasiSleep.InterruptedException"/>.</remarks>
    public static WasiPathEntry Resolve(WasiDirectoryFd directory, string path, bool followFinalLink, WasmStore? store)
    {
        CheckPath(path);
        if (path.Length == 0)
            throw new WasiException(WasiErrno.NoEntry);

        if (path[0] == '/')
            throw new WasiException(WasiErrno.NotCapable);

        using var resolver = Start(directory, store);
        return resolver.Resolve(path, followFinalLink);
    }

    /// <summary>Returns the directory of a descriptor itself, after checking that it is still the directory that the descriptor opened.</summary>
    public static WasiPathEntry ResolveSelf(WasiDirectoryFd directory, WasmStore? store)
    {
        using var resolver = Start(directory, store);
        return resolver.Complete(trailingSlash: true);
    }

    /// <summary>Returns the entry of a canonical path of the file system, from its root, without following any link.</summary>
    /// <exception cref="WasiException">An entry before the last one does not exist (<see cref="WasiErrno.NoEntry"/>), is a symbolic link (<see cref="WasiErrno.NotCapable"/>), or is not a directory (<see cref="WasiErrno.NotDirectory"/>).</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The resolver owns the directory")]
    public static WasiPathEntry OpenCanonicalPath(WasiFileSystem fileSystem, string path, WasmStore? store)
    {
        using var resolver = new WasiPathResolver(fileSystem.OpenRootDirectory(), ownsStart: true, baseDepth: 0, canLeaveStart: false, store);
        if (path.Length == 0)
            return resolver.Complete(trailingSlash: true);

        resolver.PushDirectories(WasiPaths.GetParent(path));
        var name = WasiPaths.GetName(path);
        var stat = resolver.GetCurrent().GetStat(name);
        return resolver.CreateEntry(name, stat, trailingSlash: false);
    }

    /// <summary>
    /// Follows the segments of the target of a symbolic link that end with <c>..</c>, from the directory of the link, as a
    /// program of the host does, to check that they stay inside the file system.
    /// </summary>
    /// <param name="directory">The directory of the link, or the root when <paramref name="directoryPath"/> is given. It is not disposed.</param>
    /// <param name="directoryPath">The canonical path of the directory of the link, for the file systems that cannot open the parent of a directory; else null.</param>
    /// <param name="segments">The segments of the target.</param>
    /// <param name="store">The store whose interruption is checked.</param>
    /// <exception cref="WasiException">A <c>..</c> leaves the root (<see cref="WasiErrno.NotCapable"/>), or a segment before a <c>..</c> is not a directory, does not exist, or is a link that cannot be followed.</exception>
    public static void FollowParents(WasiOpenDirectory directory, string? directoryPath, ReadOnlySpan<string> segments, WasmStore? store)
    {
        using var resolver = new WasiPathResolver(directory, ownsStart: false, baseDepth: 0, canLeaveStart: directoryPath is null, store);
        if (directoryPath is not null)
        {
            resolver.PushDirectories(directoryPath);
            resolver._floor = 0;
        }

        var pending = new List<string>(segments.Length);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            pending.Add(segments[i]);
        }

        using var entry = resolver.Resolve(pending, followFinalLink: true, trailingSlash: true);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The caller disposes the resolver")]
    private static WasiPathResolver Start(WasiDirectoryFd directory, WasmStore? store)
    {
        var start = directory.GetStart(store);
        if (directory.FileSystem.KeepsOpenDirectories)
            return new WasiPathResolver(start, ownsStart: false, directory.Depth, canLeaveStart: false, store);

        // The path of the directory is checked again: the module can remove or rename the directory while it is open, and put
        // a symbolic link, or another directory, at its path
        var resolver = new WasiPathResolver(start, ownsStart: false, baseDepth: 0, canLeaveStart: false, store);
        try
        {
            resolver.PushDirectories(directory.Path);
            if (directory.Inode != 0 && resolver.GetCurrent().GetStat(name: null) is { Inode: not 0 and var inode } && inode != directory.Inode)
                throw new WasiException(WasiErrno.NoEntry);
        }
        catch
        {
            resolver.Dispose();
            throw;
        }

        return resolver;
    }

    /// <summary>Rejects the paths and the targets of the links that are too long, or that have a null character, which the file systems never receive.</summary>
    internal static void CheckPath(string path)
    {
        if (path.Length > WasiImplementation.MaxPathLength || Encoding.UTF8.GetByteCount(path) > WasiImplementation.MaxPathLength)
            throw new WasiException(WasiErrno.NameTooLong);

        if (path.Contains('\0', StringComparison.Ordinal))
            throw new WasiException(WasiErrno.InvalidArgument);
    }

    private WasiPathEntry Resolve(string path, bool followFinalLink)
    {
        var pending = new List<string>();
        var trailingSlash = PushSegments(pending, path);
        return Resolve(pending, followFinalLink, trailingSlash);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The resolver owns the directories that it opened")]
    private WasiPathEntry Resolve(List<string> pending, bool followFinalLink, bool trailingSlash)
    {
        // The links are at most MaxSymbolicLinks, and a target at most MaxPathLength bytes: the number of segments is bounded
        var links = 0;
        while (pending.Count > 0)
        {
            WasiSleep.CheckInterrupt(_store);
            var segment = pending[^1];
            pending.RemoveAt(pending.Count - 1);
            if (segment == ".")
                continue;

            if (segment == "..")
            {
                Pop();
                continue;
            }

            var isLast = pending.Count == 0;
            var current = GetCurrent();
            if (isLast)
            {
                var stat = current.GetStat(segment);
                if (stat is not { Type: WasiFileType.SymbolicLink } || (!followFinalLink && !trailingSlash))
                    return CreateEntry(segment, stat, trailingSlash);
            }
            else
            {
                var errno = current.TryOpenDirectory(segment, out var child);
                if (errno == WasiErrno.Success)
                {
                    Push(segment, child!);
                    continue;
                }

                if (errno != WasiErrno.NotCapable)
                    throw new WasiException(errno);
            }

            if (++links > WasiImplementation.MaxSymbolicLinks)
                throw new WasiException(WasiErrno.Loop);

            var target = current.ReadSymbolicLink(segment);
            CheckPath(target);
            if (target.Length == 0)
                throw new WasiException(WasiErrno.NoEntry);

            if (target[0] == '/')
                throw new WasiException(WasiErrno.NotCapable);

            // The target is relative to the directory of the link: its segments replace the link
            var targetTrailingSlash = PushSegments(pending, target);
            if (isLast)
            {
                trailingSlash |= targetTrailingSlash;
            }
        }

        return Complete(trailingSlash);
    }

    /// <summary>Pushes the segments of a path in reverse order (the first segment is the last item), and returns whether the path designates a directory (a trailing slash, or a last segment <c>.</c> or <c>..</c>).</summary>
    private static bool PushSegments(List<string> pending, string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            pending.Add(segments[i]);
        }

        return path.EndsWith('/', StringComparison.Ordinal) || segments is [.., "." or ".."];
    }

    /// <summary>Opens the directories of a canonical path, whose links are not followed: they become the start of the resolution.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The resolver owns the directories that it opened")]
    private void PushDirectories(string path)
    {
        if (path.Length == 0)
            return;

        foreach (var segment in path.Split('/'))
        {
            WasiSleep.CheckInterrupt(_store);
            Push(segment, OpenDirectory(GetCurrent(), segment));
        }

        _floor = _names.Count;
    }

    private static WasiOpenDirectory OpenDirectory(WasiOpenDirectory parent, string name)
    {
        var errno = parent.TryOpenDirectory(name, out var directory);
        return errno == WasiErrno.Success ? directory! : throw new WasiException(errno);
    }

    /// <summary>Returns the entry of the last directory: its parent and its name, or the directory of the descriptor itself.</summary>
    private WasiPathEntry Complete(bool trailingSlash)
    {
        if (_names.Count == _floor)
            return CreateEntry(name: null, GetCurrent().GetStat(name: null), trailingSlash);

        var name = _names[^1];
        Pop();
        return CreateEntry(name, GetCurrent().GetStat(name), trailingSlash);
    }

    private WasiPathEntry CreateEntry(string? name, WasiFileStat? stat, bool trailingSlash)
    {
        var directory = GetCurrent();
        if (_directories.Count > 0)
        {
            _directories[^1] = null;
            return new WasiPathEntry(directory, ownsDirectory: true, _names, name, stat, trailingSlash);
        }

        var ownsDirectory = _ownsStart;
        _ownsStart = false;
        return new WasiPathEntry(directory, ownsDirectory, _names, name, stat, trailingSlash);
    }

    private void Push(string name, WasiOpenDirectory directory)
    {
        _names.Add(name);
        _directories.Add(directory);
        if (_baseDepth + _names.Count > MaxDepth)
            throw new WasiException(WasiErrno.NameTooLong);

        var closed = _directories.Count - 1 - MaxOpenDirectories;
        if (closed >= 0)
        {
            _directories[closed]?.Dispose();
            _directories[closed] = null;
        }
    }

    private void Pop()
    {
        if (_names.Count > _floor)
        {
            _directories[^1]?.Dispose();
            _directories.RemoveAt(_directories.Count - 1);
            _names.RemoveAt(_names.Count - 1);
            return;
        }

        if (!_canLeaveStart)
            throw new WasiException(WasiErrno.NotCapable);

        var parent = _start.OpenParent() ?? throw new WasiException(WasiErrno.NotCapable);
        if (_ownsStart)
        {
            _start.Dispose();
        }

        _start = parent;
        _ownsStart = true;
    }

    private WasiOpenDirectory GetCurrent()
    {
        if (_directories.Count == 0)
            return _start;

        if (_directories[^1] is { } current)
            return current;

        // Opens the closed directories again, from the last one that is open. No link is followed: a directory that another
        // process replaced makes the resolution fail, or is another directory of the file system
        var index = _directories.FindLastIndex(directory => directory is not null);
        for (var i = index + 1; i < _directories.Count; i++)
        {
            WasiSleep.CheckInterrupt(_store);
            _directories[i] = OpenDirectory(i == 0 ? _start : _directories[i - 1]!, _names[i]);
            var closed = i - MaxOpenDirectories;
            if (closed >= 0)
            {
                _directories[closed]?.Dispose();
                _directories[closed] = null;
            }
        }

        return _directories[^1]!;
    }

    public void Dispose()
    {
        foreach (var directory in _directories)
        {
            directory?.Dispose();
        }

        _directories.Clear();
        if (_ownsStart)
        {
            _start.Dispose();
            _ownsStart = false;
        }
    }
}
