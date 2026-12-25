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

    // The processing instructions added to the documents since the last search (their tree is not known yet), with the processing
    // instruction that followed each of them at that time
    private readonly List<(ProcessingInstruction Instruction, ProcessingInstruction? Next)> _added = [];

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

        /// <summary>
        /// The markers that directly followed the items added since the last search when they were inserted, if they were not added too:
        /// their position in the list is the one of the item.
        /// </summary>
        public Dictionary<ProcessingInstruction, ProcessingInstruction>? NextMarkers { get; set; }
    }

    /// <summary>Returns the first marker of the descendants of <paramref name="scope"/> with the name, in tree order.</summary>
    public ProcessingInstruction? Find(Node scope, string name)
    {
        var root = scope.GetRoot();
        HashSet<ProcessingInstruction>? added = null;
        foreach (var (instruction, next) in _added)
        {
            if (instruction.ParentNode is not null && _trees.TryGetValue(instruction.GetRoot(), out var instructionTree))
            {
                // (the position of a marker that was inserted or moved too is not known)
                var isNextKnown = next is not null && !(added ??= CreateAddedSet()).Contains(next);
                Add(instructionTree, instruction, isNextKnown ? next : null);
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
                    Add(tree, instruction, next: null);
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

        HashSet<ProcessingInstruction> CreateAddedSet()
        {
            var result = new HashSet<ProcessingInstruction>(ReferenceEqualityComparer.Instance);
            foreach (var (instruction, _) in _added)
            {
                result.Add(instruction);
            }

            return result;
        }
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
                markers._added.Add((instruction, instruction.NextSibling as ProcessingInstruction));
            }
            else
            {
                references.RemoveAt(i);
            }
        }
    }

    private static bool IsMarker(ProcessingInstruction instruction, string name) => instruction.Target is "marker" or "start" && instruction.GetAttribute("name") == name;

    private static void Add(Tree tree, ProcessingInstruction instruction, ProcessingInstruction? next)
    {
        if (instruction.Target is not ("marker" or "start") || instruction.GetAttribute("name") is not { } name)
            return;

        ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(tree.Lists, name, out _);
        list ??= new List();
        if (!tree.Known.Add(instruction) && list.Items.IndexOf(instruction) is >= 0 and var previousIndex)
        {
            // (the instruction is in the list at its previous position)
            list.Items.RemoveAt(previousIndex);
            if (previousIndex < list.OrderedCount)
            {
                list.OrderedCount--;
            }
        }

        list.Items.Add(instruction);
        if (next is not null)
        {
            (list.NextMarkers ??= new(ReferenceEqualityComparer.Instance))[instruction] = next;
        }
        else
        {
            list.NextMarkers?.Remove(instruction);
        }
    }

    /// <summary>
    /// Removes the first items that are no longer markers of the tree, and moves the items added since the last search to their place in
    /// tree order. The items already in order are not sorted again: a template that patches content often adds a marker for the next
    /// template, before the other markers with this name.
    /// </summary>
    private static void Order(List list, Node root, string name)
    {
        var items = list.Items;
        var removedCount = 0;
        while (removedCount < list.OrderedCount && !IsCandidate(items[removedCount]))
        {
            removedCount++;
        }

        // A template replaces the first marker, so the markers of its content precede all the other ones. Comparing their positions
        // in the tree would visit the content of the previous templates each time.
        var nextMarkers = list.NextMarkers;
        list.NextMarkers = null;
        ProcessingInstruction? replacedMarker = null;
        List<ProcessingInstruction>? first = null;
        List<ProcessingInstruction>? others = null;
        for (var i = list.OrderedCount; i < items.Count; i++)
        {
            var instruction = items[i];
            if (!IsCandidate(instruction))
                continue;

            if (nextMarkers is not null && nextMarkers.TryGetValue(instruction, out var next) &&
                (replacedMarker is null ? items.IndexOf(next, 0, removedCount) >= 0 : ReferenceEquals(next, replacedMarker)))
            {
                // (each one is inserted just before the replaced marker: after the previous ones)
                replacedMarker = next;
                (first ??= []).Add(instruction);
            }
            else
            {
                (others ??= []).Add(instruction);
            }
        }

        items.RemoveRange(list.OrderedCount, items.Count - list.OrderedCount);
        items.RemoveRange(0, removedCount);
        if (first is not null)
        {
            items.InsertRange(0, first);
        }

        foreach (var instruction in others ?? [])
        {
            Insert(instruction);
        }

        list.OrderedCount = items.Count;

        void Insert(ProcessingInstruction instruction)
        {
            // The parser adds most instructions after the previous ones
            while (items.Count > 0 && !IsCandidate(items[^1]))
            {
                items.RemoveAt(items.Count - 1);
            }

            if (items.Count == 0 || items[^1].IsPreceding(instruction))
            {
                items.Add(instruction);
                return;
            }

            // The other ones are often near the start: the distance to the start doubles until an item after the instruction is found
            var low = 0;
            var high = items.Count - 1;
            var step = 1;
            while (low < high)
            {
                var index = Math.Min(low + step - 1, low + ((high - low) / 2));
                if (!IsCandidate(items[index]))
                {
                    // (its position is not known any more)
                    items.RemoveAt(index);
                    high--;
                }
                else if (items[index].IsPreceding(instruction))
                {
                    low = index + 1;
                    step *= 2;
                }
                else
                {
                    high = index;
                }
            }

            items.Insert(low, instruction);
        }

        bool IsCandidate(ProcessingInstruction instruction) => instruction.ParentNode is not null && IsMarker(instruction, name) && ReferenceEquals(instruction.GetRoot(), root);
    }
}
