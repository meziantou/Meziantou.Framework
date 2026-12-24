using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The nodes of the field hierarchy of a form by their fully qualified names (ISO 32000-2, 12.7.4.2). It is built once, and
/// used until the hierarchy changes: the values of the fields are not part of it.
/// </summary>
/// <remarks>
/// The names are not stored: a file can give a long name to a node that has many children, whose full names would take
/// their product. The index has their hashes, and compares the partial names of the node and its ancestors.
/// </remarks>
internal sealed class PdfFormFieldIndex
{
    private readonly PdfInteractiveForm _form;
    private readonly PdfArray? _fields;
    private readonly long _version;
    private readonly List<Node> _nodes = [];
    private readonly Dictionary<int, (int First, int Last)> _nodesByHash = [];
    private readonly Dictionary<PdfDictionary, int> _nodesByDictionary = new(ReferenceEqualityComparer.Instance);

    // Whether each /Kids array read has a kid that is a field. An array that several nodes share is read once
    private readonly Dictionary<PdfArray, bool> _kids = new(ReferenceEqualityComparer.Instance);

    public PdfFormFieldIndex(PdfInteractiveForm form, PdfArray? fields)
    {
        // The version is read first: a change made while the index is built makes it obsolete
        _version = form.Document.Objects.TrackedVersion;
        _form = form;
        _fields = fields;
        if (fields is null)
            return;

        fields.Track(form.Document.Objects.ChangeScope);
        foreach (var item in fields)
        {
            if (PdfReference.ResolveIfReference(item) is PdfDictionary dictionary)
            {
                Add(dictionary, item as PdfReference, parent: -1, new HashCode(), hasName: false, depth: 0);
            }
        }
    }

    public bool IsValid(PdfArray? fields) => ReferenceEquals(fields, _fields) && _version == _form.Document.Objects.TrackedVersion;

    /// <summary>Finds the fields of a full name, terminal or not, in the order of the hierarchy.</summary>
    public IEnumerable<PdfFormField> Find(string fullName)
    {
        var hash = new HashCode();
        AddName(ref hash, fullName);
        if (!_nodesByHash.TryGetValue(hash.ToHashCode(), out var chain))
            yield break;

        for (var index = chain.First; index >= 0; index = _nodes[index].Next)
        {
            if (HasName(index, fullName))
                yield return GetField(index);
        }
    }

    /// <summary>Finds the field of a dictionary.</summary>
    public PdfFormField? Find(PdfDictionary dictionary) => _nodesByDictionary.TryGetValue(dictionary, out var index) ? GetField(index) : null;

    private void Add(PdfDictionary dictionary, PdfReference? reference, int parent, HashCode hash, bool hasName, int depth)
    {
        if (!_nodesByDictionary.TryAdd(dictionary, _nodes.Count))
            return;

        // A node without partial name adds nothing to the full names, as in PdfFormField.FullName
        dictionary.TrackField(_form.Document.Objects.ChangeScope);
        if (dictionary.GetText(PdfFormField.TName) is { } name)
        {
            if (hasName)
            {
                hash.Add('.');
            }

            AddName(ref hash, name);
            hasName = true;
        }

        var index = _nodes.Count;
        _nodes.Add(new Node { Dictionary = dictionary, Reference = reference, Parent = parent, Next = -1, IsTerminal = true });
        ref var chain = ref CollectionsMarshal.GetValueRefOrAddDefault(_nodesByHash, hash.ToHashCode(), out var exists);
        if (exists)
        {
            CollectionsMarshal.AsSpan(_nodes)[chain.Last].Next = index;
            chain.Last = index;
        }
        else
        {
            chain = (index, index);
        }

        if (depth >= PdfFormField.MaxDepth || dictionary.Get<PdfArray>(PdfNames.Kids) is not { } kids)
            return;

        if (_kids.TryGetValue(kids, out var hasFields))
        {
            CollectionsMarshal.AsSpan(_nodes)[index].IsTerminal = !hasFields;
            return;
        }

        kids.Track(_form.Document.Objects.ChangeScope);
        var children = new List<(PdfDictionary Dictionary, PdfReference? Reference)>();
        foreach (var item in kids)
        {
            if (PdfReference.ResolveIfReference(item) is not PdfDictionary kid)
                continue;

            // A widget becomes a field when it gets a partial name
            kid.TrackField(_form.Document.Objects.ChangeScope);
            if (!PdfFormField.IsWidgetOnly(kid))
            {
                children.Add((kid, item as PdfReference));
            }
        }

        _kids.Add(kids, children.Count > 0);
        CollectionsMarshal.AsSpan(_nodes)[index].IsTerminal = children.Count == 0;
        foreach (var (child, childReference) in children)
        {
            Add(child, childReference, index, hash, hasName, depth + 1);
        }
    }

    /// <summary>Creates the field of a node. The fields that are not terminal are kept: each one is the parent of many fields.</summary>
    private PdfFormField GetField(int index)
    {
        var node = _nodes[index];
        if (node.Field is not null)
            return node.Field;

        var field = _form.CreateField(node.Dictionary, node.Reference, node.Parent < 0 ? null : GetField(node.Parent));
        if (!node.IsTerminal)
        {
            CollectionsMarshal.AsSpan(_nodes)[index].Field = field;
        }

        return field;
    }

    /// <summary>Indicates whether a name is the full name of a node: the partial names of the node and its ancestors, from the last one.</summary>
    private bool HasName(int index, ReadOnlySpan<char> fullName)
    {
        var isLast = true;
        for (; index >= 0; index = _nodes[index].Parent)
        {
            if (_nodes[index].Dictionary.GetText(PdfFormField.TName) is not { } name)
                continue;

            if (!isLast)
            {
                if (fullName is not [.., '.'])
                    return false;

                fullName = fullName[..^1];
            }

            if (!fullName.EndsWith(name, StringComparison.Ordinal))
                return false;

            fullName = fullName[..^name.Length];
            isLast = false;
        }

        return fullName.IsEmpty;
    }

    // Character by character: the hash of a full name does not depend on where its partial names end
    private static void AddName(ref HashCode hash, string name)
    {
        foreach (var c in name)
        {
            hash.Add(c);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Node
    {
        public PdfDictionary Dictionary;
        public PdfReference? Reference;
        public PdfFormField? Field;
        public int Parent;

        // The next node whose full name has the same hash, or -1
        public int Next;
        public bool IsTerminal;
    }
}
