namespace Meziantou.Framework.Compression.Internals;

/// <summary>
/// The directories under the root of an extraction that exist and are not links, as a tree, so that finding the ones of a path
/// takes a time proportional to its length. The extraction never replaces a directory by a link, so a directory stays valid.
/// </summary>
/// <remarks>The members can be called from several threads.</remarks>
/// <param name="rootLength">The length of the path of the root, with its separator.</param>
internal sealed class ExtractedDirectories(int rootLength)
{
    private readonly Lock _lock = new();
    private readonly Node _root = new(parent: null, name: "");

    /// <summary>Gets the length of the start of a path that is made of known directories, with the last separator.</summary>
    public int GetKnownLength(string path)
    {
        lock (_lock)
        {
            _ = FindParent(path, out var length);
            return length;
        }
    }

    /// <summary>Adds the directories between the root and a file or a directory.</summary>
    public void AddParents(string path) => GetParent(path);

    /// <summary>Gets the directory that contains a path, which must be a real directory. It is added when it is not known.</summary>
    public Node GetParent(string path)
    {
        lock (_lock)
        {
            var node = FindParent(path, out var position);
            while (path.AsSpan(position).IndexOf(Path.DirectorySeparatorChar) is >= 0 and var length)
            {
                node = node.GetOrAddChild(path.Substring(position, length));
                position += length + 1;
            }

            return node;
        }
    }

    /// <summary>Gets a known directory of a directory, or <see langword="null"/>.</summary>
    public Node? GetChild(Node directory, string name)
    {
        lock (_lock)
        {
            return directory.FindChild(name);
        }
    }

    public Node AddChild(Node directory, string name)
    {
        lock (_lock)
        {
            return directory.GetOrAddChild(name);
        }
    }

    private Node FindParent(string path, out int position)
    {
        var node = _root;
        position = rootLength;
        while (true)
        {
            var length = path.AsSpan(position).IndexOf(Path.DirectorySeparatorChar);
            if (length < 0 || node.FindChild(path.AsSpan(position, length)) is not { } child)
                return node;

            node = child;
            position += length + 1;
        }
    }

    /// <summary>A directory. The names are compared ordinally: a name written in another way is another directory, checked by itself.</summary>
    public sealed class Node(Node? parent, string name)
    {
        private Dictionary<string, Node>? _children;

        /// <summary>Gets the directory that contains this one, or <see langword="null"/> for the root.</summary>
        public Node? Parent { get; } = parent;

        public string Name { get; } = name;

        internal Node? FindChild(ReadOnlySpan<char> name)
        {
            return _children is not null && _children.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var child) ? child : null;
        }

        internal Node GetOrAddChild(string name)
        {
            _children ??= new(StringComparer.Ordinal);
            if (!_children.TryGetValue(name, out var child))
            {
                child = new Node(this, name);
                _children.Add(name, child);
            }

            return child;
        }
    }
}
