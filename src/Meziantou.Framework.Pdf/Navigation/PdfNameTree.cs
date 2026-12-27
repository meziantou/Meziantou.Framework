using System.Runtime.CompilerServices;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf;

/// <summary>Reads and writes name trees (ISO 32000-2, 7.9.6).</summary>
internal static class PdfNameTree
{
    private const int MaxDepth = 32;

    // The number of nodes a search reads before the whole tree is indexed: a balanced tree has a few of them per level
    private const int MaxSearchedNodes = 256;

    // What the searches of a tree learned about it, kept as long as the tree
    private static readonly ConditionalWeakTable<PdfDictionary, Cache> Caches = [];

    /// <summary>
    /// Finds the value of a text key. The keys are byte strings (7.9.6): the text is looked up in each of its encodings as
    /// a text string (7.9.2.2), PDFDocEncoding, UTF-16BE and UTF-8, since the tree is sorted by the bytes of its keys.
    /// </summary>
    public static PdfObject? Find(PdfDocument document, PdfDictionary root, string key)
    {
        foreach (var candidate in GetEncodings(key))
        {
            if (Find(document, root, candidate) is { } found)
                return found;
        }

        return null;
    }

    /// <summary>Finds the value of a string key: the key with the same bytes, or, when there is none, the key with the same text in another encoding.</summary>
    public static PdfObject? Find(PdfDocument document, PdfDictionary root, PdfString key) => Find(document, root, key.Span) ?? Find(document, root, key.ToText());

    /// <summary>Finds the value of the key that has these bytes. The limits of the nodes and the keys of the leaves are compared as bytes (7.9.6).</summary>
    /// <remarks>
    /// The binary search finds the keys of a sorted tree. The keys of a tree that is not sorted, or that has many nodes to
    /// search, are indexed once: the links of a document, whose names can be missing, do not read the tree for each of them.
    /// </remarks>
    public static PdfObject? Find(PdfDocument document, PdfDictionary root, ReadOnlySpan<byte> key)
    {
        // Two documents can have the same tree: the counts of their changes are not comparable
        var version = document.Objects.TrackedVersion;
        var scope = document.Objects.ChangeScope;
        if (!Caches.TryGetValue(root, out var cache) || cache.Scope != scope || cache.Version != version)
        {
            cache = new Cache(scope, version);
            Caches.AddOrUpdate(root, cache);
        }

        if (cache.Index is null)
        {
            var search = new Search(cache);
            if (Find(root, key, search, depth: 0) is { } found)
                return found;

            if (!search.NeedsIndex)
                return null;

            cache.Index = CreateIndex(document, root);
        }

        return cache.Index.TryGetValue(PdfString.FromBytes(key), out var value) ? PdfReference.ResolveIfReference(value) : null;
    }

    /// <summary>Indexes the entries of a tree by their keys, the first entry of each key.</summary>
    private static Dictionary<PdfString, PdfObject> CreateIndex(PdfDocument document, PdfDictionary root)
    {
        var result = new Dictionary<PdfString, PdfObject>();
        foreach (var (key, value) in GetEntries(root, trackedBy: document))
        {
            result.TryAdd(key, value);
        }

        return result;
    }

    /// <summary>Gets the entries of a name tree, in the order of the tree.</summary>
    /// <param name="root">The root node.</param>
    /// <param name="trackedBy">The document the changes of the nodes are reported to (<see cref="PdfObjectChangeTracker"/>), for a caller that keeps the entries.</param>
    public static List<(PdfString Key, PdfObject Value)> GetEntries(PdfDictionary root, PdfDocument? trackedBy = null)
    {
        var result = new List<(PdfString Key, PdfObject Value)>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        AddEntries(root, result, visited, trackedBy?.Objects.ChangeScope, depth: 0);
        return result;
    }

    /// <summary>Compares two keys in the order of the tree: as bytes (7.9.6).</summary>
    public static int CompareKeys(PdfString x, PdfString y) => x.Span.SequenceCompareTo(y.Span);

    /// <summary>Indicates whether a tree is one node whose <c>/Names</c> array has the keys in their order, as <see cref="SetEntries"/> writes it.</summary>
    public static bool IsSortedNode(PdfDictionary root) => !root.ContainsKey(PdfNames.Kids) && !root.ContainsKey(PdfNames.Limits) && root.Get<PdfArray>(PdfNames.Names) is { } names && int.IsEvenInteger(names.Count) && IsSorted(names);

    private static bool IsSorted(PdfArray names)
    {
        PdfString? previous = null;
        for (var i = 0; i + 1 < names.Count; i += 2)
        {
            if (!names.TryGetResolved<PdfString>(i, out var key) || (previous is not null && CompareKeys(previous, key) > 0))
                return false;

            previous = key;
        }

        return true;
    }

    /// <summary>
    /// Replaces the content of a name tree by one root node: the <c>/Names</c> array of the entries, sorted by the bytes
    /// of their keys (7.9.6: the keys are sorted lexically, as bytes).
    /// </summary>
    public static void SetEntries(PdfDictionary root, IEnumerable<(PdfString Key, PdfObject Value)> entries)
    {
        var names = new PdfArray();
        foreach (var (key, value) in entries.OrderBy(entry => entry.Key.Bytes, ByteOrderComparer.Instance))
        {
            names.Add(key);
            names.Add(value);
        }

        root.Remove(PdfNames.Kids);
        root.Remove(PdfNames.Limits);
        root[PdfNames.Names] = names;
    }

    /// <summary>Adds the entries of a node. Several nodes can refer to the same array: it is read once, since its entries are the same for all of them.</summary>
    private static void AddEntries(PdfDictionary node, List<(PdfString Key, PdfObject Value)> result, HashSet<PdfObject> visited, byte? changeScope, int depth)
    {
        if (depth > MaxDepth || !visited.Add(node))
            return;

        if (changeScope is { } scope)
        {
            node.Track(scope);
            node.Get<PdfArray>(PdfNames.Names)?.Track(scope);
            node.Get<PdfArray>(PdfNames.Kids)?.Track(scope);
        }

        if (node.Get<PdfArray>(PdfNames.Names) is { } names && visited.Add(names))
        {
            for (var i = 0; i + 1 < names.Count; i += 2)
            {
                if (names.TryGetResolved<PdfString>(i, out var name))
                {
                    result.Add((name, names[i + 1]));
                }
            }
        }

        if (node.Get<PdfArray>(PdfNames.Kids) is { } kids && visited.Add(kids))
        {
            foreach (var kid in kids)
            {
                if (PdfReference.ResolveIfReference(kid) is PdfDictionary child)
                {
                    AddEntries(child, result, visited, changeScope, depth + 1);
                }
            }
        }
    }

    private static PdfObject? Find(PdfDictionary node, ReadOnlySpan<byte> key, Search search, int depth)
    {
        if (depth > MaxDepth || !search.Visit(node))
            return null;

        if (node.Get<PdfArray>(PdfNames.Names) is { } names)
        {
            // The keys are sorted (7.9.6): a binary search finds them
            var low = 0;
            var high = (names.Count / 2) - 1;
            while (low <= high)
            {
                var middle = low + ((high - low) / 2);
                if (!names.TryGetResolved<PdfString>(middle * 2, out var name))
                    break;

                var comparison = name.Span.SequenceCompareTo(key);
                if (comparison == 0)
                    return names.GetResolved((middle * 2) + 1);

                if (comparison < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            search.CheckOrder(names);
        }

        if (node.Get<PdfArray>(PdfNames.Kids) is { } kids)
        {
            foreach (var kid in kids)
            {
                if (search.NeedsIndex)
                    return null;

                search.NodeCount++;
                if (PdfReference.ResolveIfReference(kid) is PdfDictionary child)
                {
                    // The limits of a node bound its keys, as bytes; a node without limits is searched
                    if (child.Get<PdfArray>(PdfNames.Limits) is { Count: 2 } limits && limits.TryGetResolved<PdfString>(0, out var lowest) && limits.TryGetResolved<PdfString>(1, out var highest)
                        && (key.SequenceCompareTo(lowest.Span) < 0 || key.SequenceCompareTo(highest.Span) > 0))
                    {
                        continue;
                    }

                    if (Find(child, key, search, depth + 1) is { } found)
                        return found;
                }
            }
        }

        return null;
    }

    /// <summary>Gets the encodings of a text string (7.9.2.2): PDFDocEncoding when the text can be, UTF-16BE and UTF-8 with their byte order marks.</summary>
    private static IEnumerable<byte[]> GetEncodings(string text)
    {
        var pdfDoc = new byte[text.Length];
        var encodable = true;
        for (var i = 0; i < text.Length; i++)
        {
            if (!PdfTextStringEncoding.TryEncodePdfDocEncoding(text[i], out pdfDoc[i]))
            {
                encodable = false;
                break;
            }
        }

        if (encodable)
            yield return pdfDoc;

        var utf16 = new byte[2 + (text.Length * 2)];
        utf16[0] = 0xFE;
        utf16[1] = 0xFF;
        System.Text.Encoding.BigEndianUnicode.GetBytes(text, utf16.AsSpan(2));
        yield return utf16;

        byte[] utf8 = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(text)];
        yield return utf8;
    }

    /// <summary>What the searches of a tree learned about it, valid while no object of a cache changes.</summary>
    private sealed class Cache(byte scope, long version)
    {
        public byte Scope { get; } = scope;

        public long Version { get; } = version;

        /// <summary>Gets the /Names arrays whose keys were found to be sorted, or not.</summary>
        public Dictionary<PdfArray, bool> SortedNames { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<PdfString, PdfObject>? Index { get; set; }
    }

    /// <summary>The state of the search of a key.</summary>
    private sealed class Search(Cache cache)
    {
        private readonly HashSet<PdfDictionary> _visited = new(ReferenceEqualityComparer.Instance);
        private bool _isUnsorted;

        public int NodeCount { get; set; }

        /// <summary>Gets a value indicating whether the binary searches do not tell that the tree does not have the key, or tell it slowly.</summary>
        public bool NeedsIndex => _isUnsorted || NodeCount > MaxSearchedNodes;

        public bool Visit(PdfDictionary node) => _visited.Add(node);

        /// <summary>Checks, once for each node, that the keys of a node are sorted: a binary search does not find all the keys of a node that is not.</summary>
        public void CheckOrder(PdfArray names)
        {
            bool isSorted;
            lock (cache.SortedNames)
            {
                if (!cache.SortedNames.TryGetValue(names, out isSorted))
                {
                    names.Track(cache.Scope);
                    isSorted = IsSorted(names);
                    cache.SortedNames.Add(names, isSorted);
                }
            }

            _isUnsorted |= !isSorted;
        }
    }

    private sealed class ByteOrderComparer : IComparer<ReadOnlyMemory<byte>>
    {
        public static ByteOrderComparer Instance { get; } = new();

        public int Compare(ReadOnlyMemory<byte> x, ReadOnlyMemory<byte> y) => x.Span.SequenceCompareTo(y.Span);
    }
}
