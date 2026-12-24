using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi;

/// <summary>
/// A file system in memory: files, directories, symbolic links and hard links that the module reads and writes, and that
/// the host prepares (<see cref="AddFile"/>, <see cref="AddDirectory"/>, <see cref="AddSymbolicLink"/>) and reads
/// (<see cref="ReadAllBytes"/>). It does not access the disk, so it works on every platform, including the browser.
/// </summary>
/// <remarks>
/// The paths of the methods of the host are relative to the root, with <c>/</c> or <c>\</c> separators. The file system is
/// not thread-safe. The module cannot make the file system use more memory than <see cref="MaxSize"/> and
/// <see cref="MaxEntryCount"/> allow.
/// </remarks>
public sealed class WasiInMemoryFileSystem : WasiFileSystem
{
    /// <summary>The default value of <see cref="MaxSize"/>: 256 MiB.</summary>
    internal const long DefaultMaxSize = 256L * 1024 * 1024;

    /// <summary>The default value of <see cref="MaxEntryCount"/>.</summary>
    internal const int DefaultMaxEntryCount = 100_000;

    /// <summary>The longest name of an entry that the module can create, in characters (as <see cref="WasiHostFileSystem"/>).</summary>
    internal const int MaxNameLength = 255;

    private readonly DirectoryNode _root;
    private readonly bool _isReadOnly;
    private ulong _lastInode;
    private long _size;
    private int _entryCount;

    /// <summary>Initializes a new instance of the <see cref="WasiInMemoryFileSystem"/> class, which is empty.</summary>
    /// <param name="isReadOnly">Whether the module can only read the file system. The host can still change it.</param>
    public WasiInMemoryFileSystem(bool isReadOnly = false)
    {
        _isReadOnly = isReadOnly;
        _root = new DirectoryNode(NextInode(), TimeProvider.System.GetUtcNow());
    }

    /// <inheritdoc/>
    public override bool IsReadOnly => _isReadOnly;

    /// <summary>Gets the clock of the times of the files. The default is <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Gets the maximum size of a file in bytes: a write or a truncation beyond fails with <see cref="WasiErrno.FileTooLarge"/>.
    /// The default and the upper limit is the maximum length of a .NET array.
    /// </summary>
    public long MaxFileSize { get; init; } = Array.MaxLength;

    /// <summary>
    /// Gets the maximum number of bytes that the files and the targets of the symbolic links hold in memory: a write, a
    /// truncation or a new link of the module beyond fails with <see cref="WasiErrno.NoSpace"/>. A file can hold more
    /// bytes than its size, to grow without copying its bytes at each write. The default is 256 MiB.
    /// </summary>
    /// <remarks>The files and the links that the host adds count, but the methods of the host do not fail.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxSize;

    /// <summary>
    /// Gets the maximum number of entries of the directories (the files, the directories, the symbolic links and the hard
    /// links): a new entry of the module beyond fails with <see cref="WasiErrno.NoSpace"/>. The default is 100,000.
    /// </summary>
    /// <remarks>The entries that the host adds count, but the methods of the host do not fail.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxEntryCount
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxEntryCount;

    /// <summary>The number of bytes that the files and the targets of the symbolic links hold (see <see cref="MaxSize"/>).</summary>
    internal long Size => _size;

    /// <summary>The number of entries of the directories, the root excluded (see <see cref="MaxEntryCount"/>).</summary>
    internal int EntryCount => _entryCount;

    private DateTimeOffset Now => TimeProvider.GetUtcNow();

    // The bytes of a file are an array: a file cannot be larger than the maximum length of an array
    private long EffectiveMaxFileSize => Math.Min(MaxFileSize, Array.MaxLength);

    private ulong NextInode() => ++_lastInode;

    /// <summary>Fails with <see cref="WasiErrno.NoSpace"/> when the module cannot add <paramref name="bytes"/> bytes (see <see cref="MaxSize"/>).</summary>
    private void ThrowIfNoSpace(long bytes)
    {
        if (bytes > 0 && bytes > MaxSize - _size)
            throw new WasiException(WasiErrno.NoSpace);
    }

    /// <summary>The number of bytes that the module can add (see <see cref="MaxSize"/>): the host can add more bytes than the limit.</summary>
    private long FreeSpace => Math.Max(0, MaxSize - _size);

    /// <summary>Whether the module can add <paramref name="bytes"/> bytes (see <see cref="MaxSize"/>).</summary>
    private bool HasSpace(long bytes) => bytes <= 0 || bytes <= MaxSize - _size;

    /// <summary>
    /// Adds an entry that the module creates: its name is checked, and the limits are applied. The bytes of a node are
    /// charged once: a hard link to an existing node (<paramref name="isNewNode"/> false) only counts as an entry.
    /// </summary>
    private void AddEntry(DirectoryNode parent, string name, Node node, bool isNewNode = true)
    {
        if (name.Length > MaxNameLength)
            throw new WasiException(WasiErrno.NameTooLong);

        // A deleted directory that a descriptor still holds
        if (parent.IsDeleted)
            throw new WasiException(WasiErrno.NoEntry);

        if (parent.Children.ContainsKey(name))
            throw new WasiException(WasiErrno.Exists);

        if (_entryCount >= MaxEntryCount)
            throw new WasiException(WasiErrno.NoSpace);

        var bytes = isNewNode && node is SymbolicLinkNode link ? link.Size : 0;
        ThrowIfNoSpace(bytes);
        AddChild(parent, name, node);
        _size += bytes;
    }

    private void AddChild(DirectoryNode parent, string name, Node node)
    {
        parent.Children.Add(name, node);
        _entryCount++;
        if (node is DirectoryNode directory)
        {
            directory.Parent = parent;
        }
    }

    /// <summary>Adds an entry that the host creates: the limits are not applied, but the entry counts.</summary>
    private void AddHostEntry(DirectoryNode parent, string name, Node node)
    {
        AddChild(parent, name, node);
        if (node is SymbolicLinkNode link)
        {
            _size += link.Size;
        }
    }

    /// <summary>Removes an entry, and releases the bytes of its node once no entry and no stream use it.</summary>
    private void RemoveEntry(DirectoryNode parent, string name, Node node)
    {
        parent.Children.Remove(name);
        _entryCount--;
        node.LinkCount--;
        if (node is DirectoryNode)
            return;

        ReleaseIfUnused(node);
    }

    private void ReleaseIfUnused(Node node)
    {
        if (node.LinkCount > 0)
            return;

        switch (node)
        {
            case FileNode { OpenStreamCount: 0 } file:
                file.Data.Release();
                break;

            case SymbolicLinkNode link:
                _size -= link.Size;
                break;
        }
    }

    /// <summary>Adds a file, or replaces the content of a file, and creates its parent directories.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The content of the file.</param>
    /// <exception cref="ArgumentException">The path is not valid, or an entry of the path is not a directory.</exception>
    public void AddFile(string path, ReadOnlySpan<byte> content)
    {
        var normalized = WasiPaths.Normalize(path, nameof(path));
        if (normalized.Length == 0)
            throw new ArgumentException("The path of a file cannot be the root", nameof(path));

        var parent = EnsureDirectory(WasiPaths.GetParent(normalized), nameof(path));
        var name = WasiPaths.GetName(normalized);
        if (parent.Children.TryGetValue(name, out var existing))
        {
            if (existing is not FileNode file)
                throw new ArgumentException("The path '" + path + "' is not a file", nameof(path));

            file.Data.SetContent(content);
            file.SetWriteTime(Now);
            return;
        }

        var node = new FileNode(this, NextInode(), Now);
        node.Data.SetContent(content);
        AddHostEntry(parent, name, node);
    }

    /// <summary>Adds a directory and its parents.</summary>
    /// <param name="path">The path of the directory.</param>
    /// <exception cref="ArgumentException">The path is not valid, or an entry of the path is not a directory.</exception>
    public void AddDirectory(string path) => EnsureDirectory(WasiPaths.Normalize(path, nameof(path)), nameof(path));

    /// <summary>Adds a symbolic link, and creates its parent directories.</summary>
    /// <param name="path">The path of the link.</param>
    /// <param name="target">The target of the link, relative to the directory of the link, with <c>/</c> separators.</param>
    /// <exception cref="ArgumentException">The path is not valid or exists, or an entry of the path is not a directory.</exception>
    public void AddSymbolicLink(string path, string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var normalized = WasiPaths.Normalize(path, nameof(path));
        if (normalized.Length == 0)
            throw new ArgumentException("The path of a link cannot be the root", nameof(path));

        var parent = EnsureDirectory(WasiPaths.GetParent(normalized), nameof(path));
        var name = WasiPaths.GetName(normalized);
        if (parent.Children.ContainsKey(name))
            throw new ArgumentException("The path '" + path + "' exists", nameof(path));

        AddHostEntry(parent, name, new SymbolicLinkNode(NextInode(), Now, target));
    }

    /// <summary>Returns the content of a file.</summary>
    /// <param name="path">The path of the file. The symbolic links are not followed.</param>
    /// <exception cref="FileNotFoundException">The file does not exist, or is not a regular file.</exception>
    public byte[] ReadAllBytes(string path)
    {
        var normalized = WasiPaths.Normalize(path, nameof(path));
        if (Find(normalized) is FileNode file)
            return file.Data.ToArray();

        throw new FileNotFoundException("The file '" + path + "' does not exist", path);
    }

    /// <summary>Returns whether a file, a directory or a symbolic link exists.</summary>
    /// <param name="path">The path of the entry. The symbolic links are not followed.</param>
    public bool Exists(string path) => Find(WasiPaths.Normalize(path, nameof(path))) is not null;

    private DirectoryNode EnsureDirectory(string path, string parameterName)
    {
        var current = _root;
        if (path.Length == 0)
            return current;

        foreach (var segment in path.Split('/'))
        {
            if (!current.Children.TryGetValue(segment, out var child))
            {
                child = new DirectoryNode(NextInode(), Now);
                AddHostEntry(current, segment, child);
            }

            current = child as DirectoryNode ?? throw new ArgumentException("The path '" + path + "' has an entry that is not a directory", parameterName);
        }

        return current;
    }

    private Node? Find(string path)
    {
        Node current = _root;
        if (path.Length == 0)
            return current;

        foreach (var segment in path.Split('/'))
        {
            if (current is not DirectoryNode directory || !directory.Children.TryGetValue(segment, out var child))
                return null;

            current = child;
        }

        return current;
    }

    private Node Get(string path) => Find(path) ?? throw new WasiException(WasiErrno.NoEntry);

    private DirectoryNode GetDirectory(string path) => Get(path) as DirectoryNode ?? throw new WasiException(WasiErrno.NotDirectory);

    private (DirectoryNode Parent, string Name) GetParent(string path)
    {
        if (path.Length == 0)
            throw new WasiException(WasiErrno.Busy);

        return (GetDirectory(WasiPaths.GetParent(path)), WasiPaths.GetName(path));
    }

    private void ThrowIfReadOnly()
    {
        if (_isReadOnly)
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);
    }

    internal override bool KeepsOpenDirectories => true;

    internal override WasiOpenDirectory OpenRootDirectory() => _root.GetOpenDirectory(this);

    internal override WasiFileStat? GetOpenFileStat(Stream stream) => ((InMemoryFileStream)stream).File.GetStat();

    internal override bool TrySetOpenFileTimes(Stream stream, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        SetTimes(((InMemoryFileStream)stream).File, lastAccessTime, lastWriteTime);
        return true;
    }

    /// <inheritdoc/>
    public override WasiFileStat? GetStat(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Find(path)?.GetStat();
    }

    /// <inheritdoc/>
    public override string ReadSymbolicLink(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return ReadSymbolicLink(Get(path));
    }

    private static string ReadSymbolicLink(Node node) => node is SymbolicLinkNode link ? link.Target : throw new WasiException(WasiErrno.InvalidArgument);

    /// <inheritdoc/>
    public override Stream OpenFile(string path, FileMode mode, FileAccess access)
    {
        ArgumentNullException.ThrowIfNull(path);
        var (parent, name) = GetParent(path);
        return OpenFile(parent, name, mode, access);
    }

    private InMemoryFileStream OpenFile(DirectoryNode parent, string name, FileMode mode, FileAccess access)
    {
        var writes = access.HasFlag(FileAccess.Write) || mode is FileMode.Create or FileMode.CreateNew or FileMode.Truncate or FileMode.Append;
        if (writes)
        {
            ThrowIfReadOnly();
        }

        parent.Children.TryGetValue(name, out var existing);
        FileNode file;
        switch (existing)
        {
            case null when mode is FileMode.Open or FileMode.Truncate:
                throw new WasiException(WasiErrno.NoEntry);

            case null:
                ThrowIfReadOnly();
                file = new FileNode(this, NextInode(), Now);
                AddEntry(parent, name, file);
                parent.SetWriteTime(Now);
                break;

            case FileNode when mode is FileMode.CreateNew:
                throw new WasiException(WasiErrno.Exists);

            case FileNode existingFile:
                file = existingFile;
                if (mode is FileMode.Create or FileMode.Truncate)
                {
                    file.Data.SetLength(0);
                    file.SetWriteTime(Now);
                }

                break;

            case DirectoryNode:
                throw new WasiException(WasiErrno.IsDirectory);

            default:
                throw new WasiException(WasiErrno.Loop);
        }

        var stream = new InMemoryFileStream(this, file, access.HasFlag(FileAccess.Read), access.HasFlag(FileAccess.Write));
        if (mode is FileMode.Append)
        {
            stream.Seek(0, SeekOrigin.End);
        }

        return stream;
    }

    /// <inheritdoc/>
    public override IEnumerable<WasiDirectoryEntry> EnumerateDirectory(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return EnumerateDirectory(GetDirectory(path));
    }

    private static List<WasiDirectoryEntry> EnumerateDirectory(DirectoryNode directory)
    {
        var entries = new List<WasiDirectoryEntry>(directory.Children.Count);
        foreach (var (name, node) in directory.Children)
        {
            entries.Add(new WasiDirectoryEntry(name, node.Type, node.Inode));
        }

        return entries;
    }

    /// <inheritdoc/>
    public override void CreateDirectory(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ThrowIfReadOnly();
        var (parent, name) = GetParent(path);
        CreateDirectory(parent, name);
    }

    private void CreateDirectory(DirectoryNode parent, string name)
    {
        ThrowIfReadOnly();
        AddEntry(parent, name, new DirectoryNode(NextInode(), Now));
        parent.SetWriteTime(Now);
    }

    /// <inheritdoc/>
    public override void DeleteDirectory(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ThrowIfReadOnly();
        var (parent, name) = GetParent(path);
        DeleteDirectory(parent, name);
    }

    private void DeleteDirectory(DirectoryNode parent, string name)
    {
        ThrowIfReadOnly();
        var directory = GetChildDirectory(parent, name);
        if (directory.Children.Count > 0)
            throw new WasiException(WasiErrno.NotEmpty);

        RemoveEntry(parent, name, directory);
        parent.SetWriteTime(Now);
    }

    private static Node GetChild(DirectoryNode parent, string name) => parent.Children.TryGetValue(name, out var node) ? node : throw new WasiException(WasiErrno.NoEntry);

    private static DirectoryNode GetChildDirectory(DirectoryNode parent, string name) => GetChild(parent, name) as DirectoryNode ?? throw new WasiException(WasiErrno.NotDirectory);

    /// <inheritdoc/>
    public override void DeleteFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ThrowIfReadOnly();
        var (parent, name) = GetParent(path);
        DeleteFile(parent, name);
    }

    private void DeleteFile(DirectoryNode parent, string name)
    {
        ThrowIfReadOnly();
        var node = GetChild(parent, name);
        if (node is DirectoryNode)
            throw new WasiException(WasiErrno.IsDirectory);

        RemoveEntry(parent, name, node);
        node.ChangeTime = Now;
        parent.SetWriteTime(Now);
    }

    /// <inheritdoc/>
    public override void Move(string sourcePath, string destinationPath) => Move(sourcePath, destinationPath, replace: false);

    /// <inheritdoc/>
    public override void Replace(string sourcePath, string destinationPath) => Move(sourcePath, destinationPath, replace: true);

    private void Move(string sourcePath, string destinationPath, bool replace)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        ThrowIfReadOnly();
        var (sourceParent, sourceName) = GetParent(sourcePath);
        var (destinationParent, destinationName) = GetParent(destinationPath);
        Move(sourceParent, sourceName, destinationParent, destinationName, replace);
    }

    private void Move(DirectoryNode sourceParent, string sourceName, DirectoryNode destinationParent, string destinationName, bool replace)
    {
        ThrowIfReadOnly();
        var node = GetChild(sourceParent, sourceName);
        if (destinationName.Length > MaxNameLength)
            throw new WasiException(WasiErrno.NameTooLong);

        if (destinationParent.IsDeleted)
            throw new WasiException(WasiErrno.NoEntry);

        // A directory cannot be moved inside itself
        for (var ancestor = node is DirectoryNode ? destinationParent : null; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor == node)
                throw new WasiException(WasiErrno.InvalidArgument);
        }

        var now = Now;
        if (destinationParent.Children.TryGetValue(destinationName, out var existing))
        {
            if (!replace)
                throw new WasiException(WasiErrno.Exists);

            // Two names of the same file: a rename does nothing
            if (existing == node)
                return;

            switch (node, existing)
            {
                case (DirectoryNode, DirectoryNode { Children.Count: > 0 }):
                    throw new WasiException(WasiErrno.NotEmpty);

                case (DirectoryNode, not DirectoryNode):
                    throw new WasiException(WasiErrno.NotDirectory);

                case (not DirectoryNode, DirectoryNode):
                    throw new WasiException(WasiErrno.IsDirectory);
            }

            RemoveEntry(destinationParent, destinationName, existing);
            existing.ChangeTime = now;
        }

        // The entry moves: the number of entries does not change
        destinationParent.Children.Add(destinationName, node);
        sourceParent.Children.Remove(sourceName);
        if (node is DirectoryNode directory)
        {
            directory.Parent = destinationParent;
        }

        node.ChangeTime = now;
        sourceParent.SetWriteTime(now);
        destinationParent.SetWriteTime(now);
    }

    /// <inheritdoc/>
    public override void SetTimes(string path, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        ArgumentNullException.ThrowIfNull(path);
        SetTimes(Get(path), lastAccessTime, lastWriteTime);
    }

    private void SetTimes(Node node, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        ThrowIfReadOnly();
        if (lastAccessTime is { } access)
        {
            node.LastAccessTime = access;
        }

        if (lastWriteTime is { } write)
        {
            node.LastWriteTime = write;
        }

        node.ChangeTime = Now;
    }

    /// <inheritdoc/>
    public override void CreateSymbolicLink(string path, string target)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfReadOnly();
        var (parent, name) = GetParent(path);
        CreateSymbolicLink(parent, name, target);
    }

    private void CreateSymbolicLink(DirectoryNode parent, string name, string target)
    {
        ThrowIfReadOnly();
        AddEntry(parent, name, new SymbolicLinkNode(NextInode(), Now, target));
        parent.SetWriteTime(Now);
    }

    /// <inheritdoc/>
    public override void CreateHardLink(string path, string existingPath)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(existingPath);
        ThrowIfReadOnly();
        var node = Get(existingPath);
        var (parent, name) = GetParent(path);
        CreateHardLink(parent, name, node);
    }

    private void CreateHardLink(DirectoryNode parent, string name, Node node)
    {
        ThrowIfReadOnly();
        if (node is DirectoryNode)
            throw new WasiException(WasiErrno.NotPermitted);

        AddEntry(parent, name, node, isNewNode: false);
        node.LinkCount++;
        node.ChangeTime = Now;
        parent.SetWriteTime(Now);
    }

    /// <summary>A directory of the file system: it designates the same directory after it is moved, and has no entry after it is deleted.</summary>
    private sealed class OpenDirectory(WasiInMemoryFileSystem fileSystem, DirectoryNode node) : WasiOpenDirectory
    {
        private static DirectoryNode GetNode(WasiOpenDirectory directory) => ((OpenDirectory)directory).Node;

        private DirectoryNode Node { get; } = node;

        public override WasiFileStat? GetStat(string? name) => name is null ? Node.GetStat() : Node.Children.GetValueOrDefault(name)?.GetStat();

        public override WasiErrno TryOpenDirectory(string name, out WasiOpenDirectory? directory)
        {
            directory = null;
            switch (Node.Children.GetValueOrDefault(name))
            {
                case null:
                    return WasiErrno.NoEntry;

                case DirectoryNode child:
                    directory = child.GetOpenDirectory(fileSystem);
                    return WasiErrno.Success;

                case SymbolicLinkNode:
                    return WasiErrno.NotCapable;

                default:
                    return WasiErrno.NotDirectory;
            }
        }

        public override WasiOpenDirectory OpenAgain() => this;

        public override WasiOpenDirectory? OpenParent() => Node.Parent?.GetOpenDirectory(fileSystem);

        public override ulong GetParentInode() => (Node.Parent ?? Node).Inode;

        public override string ReadSymbolicLink(string name) => WasiInMemoryFileSystem.ReadSymbolicLink(GetChild(Node, name));

        public override Stream OpenFile(string name, FileMode mode, FileAccess access) => fileSystem.OpenFile(Node, name, mode, access);

        public override IEnumerable<WasiDirectoryEntry> EnumerateEntries() => EnumerateDirectory(Node);

        public override bool IsEmptyDirectory(string name) => GetChildDirectory(Node, name).Children.Count == 0;

        public override void CreateDirectory(string name) => fileSystem.CreateDirectory(Node, name);

        public override void DeleteDirectory(string name) => fileSystem.DeleteDirectory(Node, name);

        public override void DeleteFile(string name) => fileSystem.DeleteFile(Node, name);

        public override void Move(string name, WasiOpenDirectory destination, string destinationName, bool replace, WasmStore? store) => fileSystem.Move(Node, name, GetNode(destination), destinationName, replace);

        public override void SetTimes(string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => fileSystem.SetTimes(name is null ? Node : GetChild(Node, name), lastAccessTime, lastWriteTime);

        public override void CreateSymbolicLink(string name, string target, WasmStore? store) => fileSystem.CreateSymbolicLink(Node, name, target);

        public override void CreateHardLink(string name, WasiOpenDirectory existingDirectory, string existingName, WasmStore? store) => fileSystem.CreateHardLink(Node, name, GetChild(GetNode(existingDirectory), existingName));
    }

    private abstract class Node(ulong inode, DateTimeOffset now)
    {
        public ulong Inode { get; } = inode;

        public ulong LinkCount { get; set; } = 1;

        public DateTimeOffset LastAccessTime { get; set; } = now;

        public DateTimeOffset LastWriteTime { get; set; } = now;

        public DateTimeOffset ChangeTime { get; set; } = now;

        public abstract WasiFileType Type { get; }

        public void SetWriteTime(DateTimeOffset now)
        {
            LastWriteTime = now;
            ChangeTime = now;
        }

        /// <summary>The size of the file in its status.</summary>
        protected virtual ulong StatSize => 0;

        public WasiFileStat GetStat() => new(Type, StatSize, LastAccessTime, LastWriteTime, ChangeTime) { Inode = Inode, LinkCount = LinkCount };
    }

    private sealed class DirectoryNode(ulong inode, DateTimeOffset now) : Node(inode, now)
    {
        private OpenDirectory? _openDirectory;

        public Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);

        /// <summary>The directory that holds the directory, or null for the root.</summary>
        public DirectoryNode? Parent { get; set; }

        /// <summary>Whether the directory has no entry: a descriptor can still hold it.</summary>
        public bool IsDeleted => LinkCount == 0;

        public OpenDirectory GetOpenDirectory(WasiInMemoryFileSystem fileSystem) => _openDirectory ??= new OpenDirectory(fileSystem, this);

        public override WasiFileType Type => WasiFileType.Directory;
    }

    private sealed class FileNode(WasiInMemoryFileSystem fileSystem, ulong inode, DateTimeOffset now) : Node(inode, now)
    {
        public FileData Data { get; } = new(fileSystem);

        /// <summary>The number of streams of the file that are not disposed: the bytes of a deleted file are released once they are closed.</summary>
        public int OpenStreamCount { get; set; }

        protected override ulong StatSize => (ulong)Data.Length;

        public override WasiFileType Type => WasiFileType.RegularFile;
    }

    private sealed class SymbolicLinkNode(ulong inode, DateTimeOffset now, string target) : Node(inode, now)
    {
        public string Target { get; } = target;

        /// <summary>The number of bytes of the target, which count towards <see cref="MaxSize"/>.</summary>
        public long Size { get; } = System.Text.Encoding.UTF8.GetByteCount(target);

        protected override ulong StatSize => (ulong)Size;

        public override WasiFileType Type => WasiFileType.SymbolicLink;
    }

    /// <summary>The bytes of a file, shared by the streams of the file: the length of the array counts towards <see cref="MaxSize"/>.</summary>
    private sealed class FileData(WasiInMemoryFileSystem fileSystem)
    {
        private byte[] _bytes = [];

        public long Length { get; private set; }

        /// <summary>Replaces the bytes (the host adds the file): the limits are not applied.</summary>
        public void SetContent(ReadOnlySpan<byte> content)
        {
            fileSystem._size += content.Length - _bytes.Length;
            _bytes = content.ToArray();
            Length = content.Length;
        }

        /// <summary>Releases the bytes of a file that no entry and no stream use.</summary>
        public void Release()
        {
            fileSystem._size -= _bytes.Length;
            _bytes = [];
            Length = 0;
        }

        public byte[] ToArray() => _bytes.AsSpan(0, (int)Length).ToArray();

        public void SetLength(long length)
        {
            EnsureCapacity(length);
            if (length > Length)
            {
                _bytes.AsSpan((int)Length, (int)(length - Length)).Clear();
            }
            else if (length < _bytes.Length / 2)
            {
                // A file that shrinks releases its bytes, so that the module cannot keep them without counting them
                fileSystem._size -= _bytes.Length - length;
                Array.Resize(ref _bytes, (int)length);
            }

            Length = length;
        }

        public int Read(long position, Span<byte> buffer)
        {
            if (position >= Length)
                return 0;

            var count = (int)Math.Min(buffer.Length, Length - position);
            _bytes.AsSpan((int)position, count).CopyTo(buffer);
            return count;
        }

        public void Write(long position, ReadOnlySpan<byte> buffer)
        {
            var end = position + buffer.Length;
            if (end > Length)
            {
                SetLength(end);
            }

            buffer.CopyTo(_bytes.AsSpan((int)position));
        }

        private void EnsureCapacity(long length)
        {
            if (length <= _bytes.Length)
                return;

            // The array doubles, so that the writes at the end of the file do not copy its bytes each time. When the file
            // system has no space for that, it takes half of the space left: the number of copies stays small until the file
            // system is full, and the other files keep some space
            fileSystem.ThrowIfNoSpace(length - _bytes.Length);
            var doubled = Math.Min((long)_bytes.Length * 2, Array.MaxLength);
            var capacity = Math.Max(length, Math.Min(doubled, _bytes.Length + (fileSystem.FreeSpace / 2)));
            if (fileSystem.HasSpace(doubled - _bytes.Length))
            {
                capacity = Math.Max(length, doubled);
            }

            var previous = _bytes.Length;
            Array.Resize(ref _bytes, (int)capacity);
            fileSystem._size += capacity - previous;
        }
    }

    private sealed class InMemoryFileStream : Stream
    {
        private readonly WasiInMemoryFileSystem _fileSystem;
        private readonly FileNode _file;
        private readonly bool _canRead;
        private readonly bool _canWrite;
        private long _position;
        private bool _disposed;

        public InMemoryFileStream(WasiInMemoryFileSystem fileSystem, FileNode file, bool canRead, bool canWrite)
        {
            _fileSystem = fileSystem;
            _file = file;
            _canRead = canRead;
            _canWrite = canWrite;
            file.OpenStreamCount++;
        }

        public FileNode File => _file;

        public override bool CanRead => !_disposed && _canRead;

        public override bool CanSeek => !_disposed;

        public override bool CanWrite => !_disposed && _canWrite;

        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _file.Data.Length;
            }
        }

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _position;
            }
            set => Seek(value, SeekOrigin.Begin);
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_canRead)
                throw new NotSupportedException("The stream cannot be read");

            var count = _file.Data.Read(_position, buffer);
            _position += count;
            _file.LastAccessTime = _fileSystem.Now;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _file.Data.Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };

            if (position < 0)
                throw new IOException("The position is before the beginning of the file");

            _position = position;
            return position;
        }

        public override void SetLength(long value)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_canWrite)
                throw new NotSupportedException("The stream cannot be written");

            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (value > _fileSystem.EffectiveMaxFileSize)
                throw new WasiException(WasiErrno.FileTooLarge);

            _file.Data.SetLength(value);
            _file.SetWriteTime(_fileSystem.Now);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_canWrite)
                throw new NotSupportedException("The stream cannot be written");

            if (buffer.IsEmpty)
                return;

            if (_position > _fileSystem.EffectiveMaxFileSize - buffer.Length)
                throw new WasiException(WasiErrno.FileTooLarge);

            _file.Data.Write(_position, buffer);
            _position += buffer.Length;
            _file.SetWriteTime(_fileSystem.Now);
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                _file.OpenStreamCount--;
                _fileSystem.ReleaseIfUnused(_file);
            }

            base.Dispose(disposing);
        }
    }
}
