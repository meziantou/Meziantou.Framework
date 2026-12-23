using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Html.Parsing;

/// <summary>
/// The markers (the marker and start processing instructions) of the trees in which the templates of a parser patch content,
/// by name: a document that streams its content has a template for each marker, and searching the tree for each of them is
/// quadratic. A tree is visited when a template searches it for the first time; then the processing instructions inserted,
/// moved or changed in its document are added. A marker that is no longer a candidate is found when it is searched.
/// </summary>
internal sealed class ContentPatchingMarkers
{
    private readonly Dictionary<Node, Tree> _trees = new(ReferenceEqualityComparer.Instance);
    private readonly WeakReference<ContentPatchingMarkers> _reference;

    // The processing instructions added to the documents since the last search: their tree is not known yet
    private readonly List<ProcessingInstruction> _added = [];

    public ContentPatchingMarkers() => _reference = new(this);

    /// <summary>The markers of a tree.</summary>
    private sealed class Tree(Document document)
    {
        /// <summary>The document that reports the processing instructions of the tree.</summary>
        public Document Document { get; } = document;

        public Dictionary<string, List> Lists { get; } = new(StringComparer.Ordinal);

        /// <summary>The processing instructions that are, or were, in a list.</summary>
        public HashSet<ProcessingInstruction> Known { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>The processing instructions that had a name when they were added.</summary>
    private sealed class List
    {
        public List<ProcessingInstruction> Items { get; } = [];

        /// <summary>The number of items at the start of the list that are in tree order.</summary>
        public int OrderedCount { get; set; }
    }

    /// <summary>Returns the first marker of the descendants of <paramref name="scope"/> with the name, in tree order.</summary>
    public ProcessingInstruction? Find(Node scope, string name)
    {
        var root = scope.GetRoot();
        foreach (var instruction in _added)
        {
            if (instruction.ParentNode is not null && _trees.TryGetValue(instruction.GetRoot(), out var instructionTree))
            {
                Add(instructionTree, instruction);
            }
        }

        _added.Clear();
        if (!_trees.TryGetValue(root, out var tree) || !ReferenceEquals(tree.Document, root.NodeDocument))
        {
            tree = new Tree(root.NodeDocument);
            _trees[root] = tree;
            var references = root.NodeDocument.ContentPatchingMarkers ??= [];
            if (!references.Contains(_reference))
            {
                references.Add(_reference);
            }

            for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
            {
                if (node is ProcessingInstruction instruction)
                {
                    Add(tree, instruction);
                }
            }
        }

        if (!tree.Lists.TryGetValue(name, out var list))
            return null;

        Order(list, root, name);
        foreach (var instruction in list.Items)
        {
            if (IsMarker(instruction, name) && (ReferenceEquals(scope, root) ? ReferenceEquals(instruction.GetRoot(), root) : scope.IsAncestorOf(instruction)))
                return instruction;
        }

        return null;
    }

    /// <summary>Stops the updates: the parser has finished.</summary>
    public void Close()
    {
        foreach (var tree in _trees.Values)
        {
            if (tree.Document.ContentPatchingMarkers is { } references)
            {
                references.Remove(_reference);
                if (references.Count == 0)
                {
                    tree.Document.ContentPatchingMarkers = null;
                }
            }
        }

        _trees.Clear();
        _added.Clear();
    }

    /// <summary>Called when a processing instruction, or one of its ancestors, is inserted or moved, or when its data changes.</summary>
    public static void OnChanged(ProcessingInstruction instruction)
    {
        if (instruction.NodeDocument.ContentPatchingMarkers is not { } references || instruction.Target is not ("marker" or "start"))
            return;

        for (var i = references.Count - 1; i >= 0; i--)
        {
            if (references[i].TryGetTarget(out var markers))
            {
                markers._added.Add(instruction);
            }
            else
            {
                references.RemoveAt(i);
            }
        }
    }

    private static bool IsMarker(ProcessingInstruction instruction, string name) => instruction.Target is "marker" or "start" && instruction.GetAttribute("name") == name;

    private static void Add(Tree tree, ProcessingInstruction instruction)
    {
        if (instruction.Target is not ("marker" or "start") || instruction.GetAttribute("name") is not { } name)
            return;

        ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(tree.Lists, name, out _);
        list ??= new List();
        list.Items.Add(instruction);
        if (!tree.Known.Add(instruction))
        {
            // The instruction can be in the list at its previous position
            list.OrderedCount = 0;
        }
    }

    /// <summary>Removes the first items that are no longer markers of the tree, and sorts the items in tree order when they are not added in this order.</summary>
    private static void Order(List list, Node root, string name)
    {
        var items = list.Items;
        var removedCount = 0;
        while (removedCount < items.Count && !IsCandidate(items[removedCount]))
        {
            removedCount++;
        }

        items.RemoveRange(0, removedCount);
        list.OrderedCount = Math.Clamp(list.OrderedCount - removedCount, 0, items.Count);
        if (list.OrderedCount == items.Count)
            return;

        // The parser adds most instructions after the previous ones
        for (var i = Math.Max(list.OrderedCount, 1); i < items.Count; i++)
        {
            if (list.OrderedCount == 0 || !IsCandidate(items[i - 1]) || !IsCandidate(items[i]) || !items[i - 1].IsPreceding(items[i]))
            {
                var candidates = new HashSet<ProcessingInstruction>(items, ReferenceEqualityComparer.Instance);
                items.Clear();
                items.AddRange(candidates.Where(IsCandidate));
                items.Sort((a, b) => ReferenceEquals(a, b) ? 0 : a.IsPreceding(b) ? -1 : 1);
                break;
            }
        }

        list.OrderedCount = items.Count;

        bool IsCandidate(ProcessingInstruction instruction) => instruction.ParentNode is not null && IsMarker(instruction, name) && ReferenceEquals(instruction.GetRoot(), root);
    }
}
