using System.Collections;

namespace Meziantou.Framework.Collections;

public sealed class Trie<TValue> : IEnumerable<KeyValuePair<string, TValue>>
{
    private readonly bool _ignoreCase;
    private readonly TrieNode _root = new('\0');

    public Trie()
        : this(ignoreCase: false)
    {
    }

    public Trie(bool ignoreCase)
    {
        _ignoreCase = ignoreCase;
    }

    public int Count { get; private set; }
    public bool IgnoreCase => _ignoreCase;

    public void Add(string key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);

        var node = GetOrCreateNode(key);
        if (node.HasValue)
            throw new ArgumentException("An item with the same key has already been added.", nameof(key));

        node.SetValue(key, value);
        Count++;
    }

    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        var nodes = new TrieNode[key.Length + 1];
        var edges = key.Length is 0 ? [] : new char[key.Length];
        nodes[0] = _root;

        var node = _root;
        for (var i = 0; i < key.Length; i++)
        {
            var normalized = NormalizeChar(key[i]);
            if (!node.TryGetChild(normalized, out var child))
                return false;

            edges[i] = normalized;
            node = child;
            nodes[i + 1] = node;
        }

        if (!node.HasValue)
            return false;

        node.ClearValue();
        Count--;

        for (var i = key.Length - 1; i >= 0; i--)
        {
            var child = nodes[i + 1];
            if (child.HasValue || child.HasChildren)
                break;

            nodes[i].RemoveChild(edges[i]);
        }

        return true;
    }

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (TryGetNode(key, out var node) && node.HasValue)
        {
            value = node.Value;
            return true;
        }

        value = default;
        return false;
    }

    public bool ContainsKey(string key)
    {
        return TryGetValue(key, out _);
    }

    public IEnumerable<KeyValuePair<string, TValue>> StartsWith(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);

        if (!TryGetNode(prefix, out var node))
            return [];

        return new NodeEnumerable(node);
    }

    public Enumerator GetEnumerator() => new(_root);
    IEnumerator<KeyValuePair<string, TValue>> IEnumerable<KeyValuePair<string, TValue>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private TrieNode GetOrCreateNode(string key)
    {
        var node = _root;
        foreach (var c in key)
        {
            node = node.GetOrAddChild(NormalizeChar(c));
        }

        return node;
    }

    private bool TryGetNode(string key, out TrieNode node)
    {
        node = _root;
        foreach (var c in key)
        {
            if (!node.TryGetChild(NormalizeChar(c), out var child))
                return false;

            node = child;
        }

        return true;
    }

    private char NormalizeChar(char c)
    {
        return _ignoreCase ? char.ToUpperInvariant(c) : c;
    }

    /// <summary>Enumerates the key-value pairs of a trie, in depth-first order, using an explicit stack instead of recursive iterators.</summary>
    public struct Enumerator : IEnumerator<KeyValuePair<string, TValue>>
    {
        private readonly TrieNode? _start;
        private Frame[]? _stack;
        private int _depth;
        private bool _started;

        internal Enumerator(TrieNode? start)
        {
            _start = start;
        }

        public KeyValuePair<string, TValue> Current { readonly get => field; private set; }

        readonly object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            if (!_started)
            {
                _started = true;
                if (_start is null)
                    return false;

                Push(_start);
                if (_start.HasValue)
                {
                    Current = new(_start.Key, _start.Value);
                    return true;
                }
            }

            while (_depth > 0)
            {
                if (_stack![_depth - 1].TryGetNextChild(out var child))
                {
                    Push(child);
                    if (child.HasValue)
                    {
                        Current = new(child.Key, child.Value);
                        return true;
                    }
                }
                else
                {
                    _depth--;
                    _stack[_depth] = default;
                }
            }

            Current = default;
            return false;
        }

        private void Push(TrieNode node)
        {
            if (!node.HasChildren)
                return;

            _stack ??= new Frame[4];
            if (_depth == _stack.Length)
            {
                Array.Resize(ref _stack, _stack.Length * 2);
            }

            _stack[_depth] = new Frame(node);
            _depth++;
        }

        void IEnumerator.Reset()
        {
            if (_stack is not null)
            {
                Array.Clear(_stack, 0, _depth);
            }

            _depth = 0;
            _started = false;
            Current = default;
        }

        public readonly void Dispose()
        {
        }

        /// <summary>Enumerates the children of a node. As for a dictionary, removing children during the enumeration is supported, but adding children is not.</summary>
        private struct Frame
        {
            private readonly TrieNode _node;

            // The children of the node, or a DictionaryEnumerator when they are in a dictionary
            private readonly object _children;
            private readonly ushort _version;
            private int _index;

            public Frame(TrieNode node)
            {
                _node = node;
                _children = node.Children is Dictionary<char, TrieNode> dictionary ? new DictionaryEnumerator(dictionary) : node.Children!;
                _version = node.Version;
            }

            public bool TryGetNextChild([NotNullWhen(true)] out TrieNode? child)
            {
                if (_version != _node.Version)
                    throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");

                if (_children is TrieNode singleChild)
                {
                    if (_index is 0)
                    {
                        _index++;
                        child = singleChild;
                        return IsStillChild(child);
                    }
                }
                else if (_children is ChildList list)
                {
                    while (_index < list.Nodes.Length)
                    {
                        child = list.Nodes[_index];
                        _index++;
                        if (IsStillChild(child))
                            return true;
                    }
                }
                else
                {
                    return ((DictionaryEnumerator)_children).TryGetNext(out child);
                }

                child = null;
                return false;
            }

            // The list is not modified in place, so it still contains the children that were removed
            private readonly bool IsStillChild(TrieNode child)
            {
                return ReferenceEquals(_children, _node.Children) || (_node.TryGetChild(child.Character, out var current) && ReferenceEquals(child, current));
            }
        }

        // Not a field of the frames: few nodes have a dictionary, and its enumerator is larger than the rest of the frame
        private sealed class DictionaryEnumerator(Dictionary<char, TrieNode> dictionary)
        {
            private Dictionary<char, TrieNode>.Enumerator _enumerator = dictionary.GetEnumerator();

            public bool TryGetNext([NotNullWhen(true)] out TrieNode? child)
            {
                if (_enumerator.MoveNext())
                {
                    child = _enumerator.Current.Value;
                    return true;
                }

                child = null;
                return false;
            }
        }
    }

    private sealed class NodeEnumerable(TrieNode node) : IEnumerable<KeyValuePair<string, TValue>>
    {
        public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() => new Enumerator(node);
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>The children of a node that has a few children. The arrays are replaced when a child is added or removed, and never modified.</summary>
    internal sealed class ChildList(char[] characters, TrieNode[] nodes)
    {
        // Above this number of children, a dictionary is faster
        public const int MaxLength = 16;

        public char[] Characters { get; } = characters;
        public TrieNode[] Nodes { get; } = nodes;
    }

    // There is one node per character of the keys, and most of them have a single child, so the size of this class matters.
    internal sealed class TrieNode(char character)
    {
        // null, the only child (TrieNode), a few children (ChildList), or many children (Dictionary<char, TrieNode>)
        private object? _children;

        /// <summary>The character that leads to this node from its parent.</summary>
        public char Character { get; } = character;

        /// <summary>Changes when a child is added.</summary>
        public ushort Version { get; private set; }

        [MemberNotNullWhen(true, nameof(Key))]
        public bool HasValue => Key is not null;
        public TValue Value { get; private set; } = default!;
        public string? Key { get; private set; }
        public bool HasChildren => _children is not null;
        public object? Children => _children;

        public TrieNode GetOrAddChild(char c)
        {
            if (TryGetChild(c, out var child))
                return child;

            child = new TrieNode(c);
            AddChild(child);
            Version++;
            return child;
        }

        private void AddChild(TrieNode child)
        {
            if (_children is null)
            {
                _children = child;
            }
            else if (_children is TrieNode firstChild)
            {
                _children = new ChildList([firstChild.Character, child.Character], [firstChild, child]);
            }
            else if (_children is ChildList list)
            {
                if (list.Nodes.Length < ChildList.MaxLength)
                {
                    _children = new ChildList([.. list.Characters, child.Character], [.. list.Nodes, child]);
                }
                else
                {
                    var dictionary = new Dictionary<char, TrieNode>(ChildList.MaxLength + 1);
                    foreach (var node in list.Nodes)
                    {
                        dictionary.Add(node.Character, node);
                    }

                    dictionary.Add(child.Character, child);
                    _children = dictionary;
                }
            }
            else
            {
                ((Dictionary<char, TrieNode>)_children).Add(child.Character, child);
            }
        }

        public bool TryGetChild(char c, [NotNullWhen(true)] out TrieNode? child)
        {
            var children = _children;
            if (children is TrieNode node)
            {
                child = node.Character == c ? node : null;
                return child is not null;
            }

            if (children is ChildList list)
            {
                var index = list.Characters.AsSpan().IndexOf(c);
                child = index >= 0 ? list.Nodes[index] : null;
                return child is not null;
            }

            if (children is not null)
                return ((Dictionary<char, TrieNode>)children).TryGetValue(c, out child);

            child = null;
            return false;
        }

        public void RemoveChild(char c)
        {
            if (_children is TrieNode node)
            {
                if (node.Character == c)
                {
                    _children = null;
                }
            }
            else if (_children is ChildList list)
            {
                var index = list.Characters.AsSpan().IndexOf(c);
                if (index < 0)
                    return;

                _children = list.Nodes.Length is 2
                    ? list.Nodes[1 - index]
                    : new ChildList(
                        [.. list.Characters.AsSpan(0, index), .. list.Characters.AsSpan(index + 1)],
                        [.. list.Nodes.AsSpan(0, index), .. list.Nodes.AsSpan(index + 1)]);
            }
            else if (_children is Dictionary<char, TrieNode> dictionary)
            {
                dictionary.Remove(c);
                if (dictionary.Count is 0)
                {
                    _children = null;
                }
            }
        }

        public void SetValue(string key, TValue value)
        {
            Key = key;
            Value = value;
        }

        public void ClearValue()
        {
            Key = null;
            Value = default!;
        }
    }
}
