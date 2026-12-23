using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>State of a slottable (https://dom.spec.whatwg.org/#light-tree-slotables).</summary>
internal sealed class SlottableData
{
    /// <summary>https://dom.spec.whatwg.org/#slotable-name</summary>
    public string Name { get; set; } = "";

    /// <summary>https://dom.spec.whatwg.org/#slotable-assigned-slot</summary>
    public HtmlSlotElement? AssignedSlot { get; set; }

    /// <summary>https://dom.spec.whatwg.org/#slottable-manual-slot-assignment</summary>
    public HtmlSlotElement? ManualSlotAssignment { get; set; }
}

/// <summary>
/// The slots of a shadow tree, by name: the first slot of each name, in tree order, is the one that gets the slottables of the
/// host that have this name (https://dom.spec.whatwg.org/#find-a-slot). It is updated when a subtree that contains slots is
/// inserted into the shadow tree or removed from it, and when the name of a slot changes, so the shadow tree is not visited
/// to find the slot of a node.
/// </summary>
internal sealed class SlotMap
{
    private readonly Dictionary<string, (HtmlSlotElement First, int Count)> _slots = new(StringComparer.Ordinal);

    public HtmlSlotElement? GetFirst(string name) => _slots.TryGetValue(name, out var entry) ? entry.First : null;

    /// <summary>Adds a slot, which is in the shadow tree. The slots whose assigned nodes may change are added to <paramref name="affectedSlots"/>.</summary>
    public void Add(HtmlSlotElement slot, HashSet<HtmlSlotElement> affectedSlots)
    {
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_slots, slot.SlotName, out var exists);
        if (!exists)
        {
            entry.First = slot;
            affectedSlots.Add(slot);
        }
        else if (slot.IsPreceding(entry.First))
        {
            affectedSlots.Add(slot);
            affectedSlots.Add(entry.First);
            entry.First = slot;
        }

        entry.Count++;
    }

    /// <summary>
    /// Removes slots, which are no longer in the shadow tree or changed their name. The slots that become the first ones of their
    /// name are added to <paramref name="affectedSlots"/>.
    /// </summary>
    /// <param name="slots">The removed slots, with the name they had.</param>
    /// <param name="next">The node that follows the removed slots in the shadow tree.</param>
    /// <param name="root">The shadow root.</param>
    /// <param name="affectedSlots">The slots whose assigned nodes may change.</param>
    public void Remove(IEnumerable<(HtmlSlotElement Slot, string Name)> slots, Node? next, ShadowRoot root, HashSet<HtmlSlotElement> affectedSlots)
    {
        // The names whose first slot is removed, when there are other slots with the same name: they follow the removed one
        HashSet<string>? names = null;
        foreach (var (slot, name) in slots)
        {
            ref var entry = ref CollectionsMarshal.GetValueRefOrNullRef(_slots, name);
            entry.Count--;
            if (entry.Count == 0)
            {
                names?.Remove(name);
                _slots.Remove(name);
            }
            else if (ReferenceEquals(entry.First, slot))
            {
                (names ??= new(StringComparer.Ordinal)).Add(name);
            }
        }

        for (var node = next; names is { Count: > 0 } && node is not null; node = node.GetNextInTreeOrder(root))
        {
            if (node is HtmlSlotElement slot && names.Remove(slot.SlotName))
            {
                CollectionsMarshal.GetValueRefOrNullRef(_slots, slot.SlotName).First = slot;
                affectedSlots.Add(slot);
            }
        }
    }
}

/// <summary>Slot algorithms (https://dom.spec.whatwg.org/#shadow-tree-slots).</summary>
/// <remarks>
/// The specification assigns the slottables of all the slots of a tree when it changes. Only the slots of a shadow tree have
/// assigned nodes, and an insertion or a removal changes the ones of few slots: the slot of the node when it is a child
/// of a shadow host, and the slots that have the names of the slots of its subtree. Only these slots are updated, in tree order.
/// </remarks>
internal static class Slots
{
    public static bool IsSlottable(Node node) => node is Element or Text;

    /// <summary>https://dom.spec.whatwg.org/#find-a-slot</summary>
    public static HtmlSlotElement? FindASlot(Node slottable, bool open = false)
    {
        if (slottable.ParentNode is not Element { AttachedShadowRoot: { } shadow })
            return null;

        if (open && shadow.Mode != ShadowRootMode.Open)
            return null;

        if (shadow.SlotAssignment == SlotAssignmentMode.Manual)
            return slottable.Slottable?.ManualSlotAssignment is { } slot && ReferenceEquals(slot.GetRoot(), shadow) ? slot : null;

        return shadow.SlotMapOrNull?.GetFirst(slottable.Slottable?.Name ?? "");
    }

    /// <summary>https://dom.spec.whatwg.org/#find-slotables</summary>
    public static List<Node> FindSlottables(HtmlSlotElement slot)
    {
        var result = new List<Node>();
        if (slot.GetRoot() is not ShadowRoot root)
            return result;

        var host = root.Host;
        if (root.SlotAssignment == SlotAssignmentMode.Manual)
        {
            foreach (var slottable in slot.ManuallyAssignedNodes)
            {
                if (ReferenceEquals(slottable.ParentNode, host))
                {
                    result.Add(slottable);
                }
            }

            return result;
        }

        if (!ReferenceEquals(root.SlotMapOrNull?.GetFirst(slot.SlotName), slot))
            return result;

        for (var child = host.FirstChild; child is not null; child = child.NextSibling)
        {
            if (IsSlottable(child) && (child.Slottable?.Name ?? "") == slot.SlotName)
            {
                result.Add(child);
            }
        }

        return result;
    }

    /// <summary>https://dom.spec.whatwg.org/#find-flattened-slotables</summary>
    /// <remarks>
    /// The nested slots are expanded with an explicit stack instead of recursion, so that long chains of slots (nested shadow
    /// hosts, or nested fallback slots) do not overflow the stack. The nodes are in the same order as with the recursive
    /// algorithm of the specification.
    /// </remarks>
    public static List<Node> FindFlattenedSlottables(HtmlSlotElement slot)
    {
        var result = new List<Node>();
        if (slot.GetRoot() is not ShadowRoot)
            return result;

        var stack = new Stack<Node>();
        PushSlottables(stack, slot);
        while (stack.TryPop(out var node))
        {
            if (node is HtmlSlotElement nestedSlot && nestedSlot.GetRoot() is ShadowRoot)
            {
                PushSlottables(stack, nestedSlot);
            }
            else
            {
                result.Add(node);
            }
        }

        return result;

        // Pushes the slottables of the slot, or its slottable children when it has none, in reverse order so that they are
        // popped in tree order
        static void PushSlottables(Stack<Node> stack, HtmlSlotElement slot)
        {
            var slottables = FindSlottables(slot);
            if (slottables.Count > 0)
            {
                for (var i = slottables.Count - 1; i >= 0; i--)
                {
                    stack.Push(slottables[i]);
                }

                return;
            }

            for (var child = slot.LastChild; child is not null; child = child.PreviousSibling)
            {
                if (IsSlottable(child))
                {
                    stack.Push(child);
                }
            }
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#assign-slotables</summary>
    public static void AssignSlottables(HtmlSlotElement slot)
    {
        var slottables = FindSlottables(slot);
        if (!slottables.SequenceEqual(slot.AssignedNodesList))
        {
            SignalSlotChange(slot);
        }

        // Nodes that are no longer assigned to the slot
        foreach (var previous in slot.AssignedNodesList)
        {
            if (previous.Slottable is { } data && ReferenceEquals(data.AssignedSlot, slot))
            {
                data.AssignedSlot = null;
            }
        }

        slot.AssignedNodesList = slottables;
        foreach (var slottable in slottables)
        {
            slottable.GetOrCreateSlottable().AssignedSlot = slot;
        }
    }

    /// <summary>Assigns the slottables of slots of the same tree, in tree order (https://dom.spec.whatwg.org/#assign-slotables-for-a-tree).</summary>
    public static void AssignSlottables(IReadOnlyCollection<HtmlSlotElement> slots)
    {
        if (slots.Count == 0)
            return;

        var sortedSlots = slots.ToArray();
        if (sortedSlots.Length > 1)
        {
            Array.Sort(sortedSlots, static (a, b) => ReferenceEquals(a, b) ? 0 : a.IsPreceding(b) ? -1 : 1);
        }

        foreach (var slot in sortedSlots)
        {
            AssignSlottables(slot);
        }
    }

    /// <summary>
    /// Assigns a slot to a node (https://dom.spec.whatwg.org/#assign-a-slot) that was inserted into its host, or whose name
    /// changed: the node is added to the assigned nodes of its slot.
    /// </summary>
    private static void AssignASlot(Node slottable)
    {
        if (FindASlot(slottable) is not { } slot)
            return;

        var data = slottable.GetOrCreateSlottable();
        if (ReferenceEquals(data.AssignedSlot, slot))
            return;

        var assignedNodes = slot.AssignedNodesList;
        int index;
        if (((ShadowRoot)slot.GetRoot()).SlotAssignment == SlotAssignmentMode.Manual)
        {
            // The assigned nodes are in the order of the manually assigned nodes: the node follows them when they are the
            // first ones of this list, i.e. when the last one has the same position in the two lists
            var manuallyAssignedNodes = slot.ManuallyAssignedNodes;
            index = assignedNodes.Count;
            if (index >= manuallyAssignedNodes.Count
                || !ReferenceEquals(manuallyAssignedNodes[index], slottable)
                || (index > 0 && !ReferenceEquals(manuallyAssignedNodes[index - 1], assignedNodes[index - 1])))
            {
                AssignSlottables(slot);
                return;
            }
        }
        else
        {
            index = FindIndexInAssignedNodes(slottable, slot);
        }

        SignalSlotChange(slot);
        assignedNodes.Insert(index, slottable);
        data.AssignedSlot = slot;
    }

    /// <summary>Returns the position of a new node in the assigned nodes of its slot, which are in tree order.</summary>
    private static int FindIndexInAssignedNodes(Node slottable, HtmlSlotElement slot)
    {
        var assignedNodes = slot.AssignedNodesList;
        var previous = slottable.PreviousSibling;
        var next = slottable.NextSibling;
        while (true)
        {
            if (next is null)
                return assignedNodes.Count;

            if (previous is null)
                return 0;

            if (ReferenceEquals(next.Slottable?.AssignedSlot, slot))
                return IndexOf(assignedNodes, next);

            if (ReferenceEquals(previous.Slottable?.AssignedSlot, slot))
                return IndexOf(assignedNodes, previous) + 1;

            next = next.NextSibling;
            previous = previous.PreviousSibling;
        }
    }

    /// <summary>Removes a node, which is no longer a child of the host or whose name changed, from the assigned nodes of its slot.</summary>
    private static void UnassignSlot(Node slottable)
    {
        if (slottable.Slottable is not { AssignedSlot: { } slot } data)
            return;

        SignalSlotChange(slot);
        slot.AssignedNodesList.RemoveAt(IndexOf(slot.AssignedNodesList, slottable));
        data.AssignedSlot = null;
    }

    /// <summary>Returns the index of a node of the list: the nodes at the ends of the list are found first.</summary>
    private static int IndexOf(List<Node> nodes, Node node)
    {
        var last = nodes.Count - 1;
        for (var i = 0; i <= last - i; i++)
        {
            if (ReferenceEquals(nodes[i], node))
                return i;

            if (ReferenceEquals(nodes[last - i], node))
                return last - i;
        }

        throw new UnreachableException();
    }

    /// <summary>https://dom.spec.whatwg.org/#signal-a-slot-change</summary>
    public static void SignalSlotChange(HtmlSlotElement slot)
    {
        // The slotchange events of the documents without a browsing context are not fired
        if (slot.NodeDocument.EventLoop is not { } eventLoop)
            return;

        eventLoop.SignalSlot(slot);
        MutationObserver.QueueMutationObserverMicrotask(eventLoop);
    }

    /// <summary>The slot-related steps of the insert and move algorithms, for a node inserted into <paramref name="parent"/>.</summary>
    public static void OnInserted(Node parent, Node node)
    {
        // "If parent is a shadow host whose shadow root's slot assignment is "named" and node is a slottable, then assign a slot
        // for node." As in the browsers, a node that was manually assigned to a slot before its insertion into the host is
        // assigned too (https://dom.spec.whatwg.org/#find-a-slot handles the manual assignment; WPT
        // shadow-dom/slot-fallback-content-006.html)
        if (parent is Element { AttachedShadowRoot: not null } && IsSlottable(node))
        {
            AssignASlot(node);
        }

        if (parent is HtmlSlotElement { AssignedNodesList.Count: 0 } slot && slot.GetRoot() is ShadowRoot)
        {
            SignalSlotChange(slot);
        }

        if (!MayContainSlots(node) || parent.GetRoot() is not ShadowRoot root || GetSlots(node) is not { } slots)
            return;

        // The assigned nodes of the slots depend on their names, unless they are assigned manually: the other slots do not change
        var affectedSlots = new HashSet<HtmlSlotElement>(ReferenceEqualityComparer.Instance);
        foreach (var insertedSlot in slots)
        {
            root.SlotMap.Add(insertedSlot, affectedSlots);
        }

        IReadOnlyCollection<HtmlSlotElement> changedSlots = root.SlotAssignment == SlotAssignmentMode.Manual ? slots : affectedSlots;
        AssignSlottables(changedSlots);
    }

    /// <summary>The slot-related steps of the remove algorithm.</summary>
    /// <param name="parent">The old parent of the node.</param>
    /// <param name="node">The removed node.</param>
    /// <param name="nextSibling">The old next sibling of the node.</param>
    public static void OnRemoved(Node parent, Node node, Node? nextSibling)
    {
        UnassignSlot(node);
        if (parent is HtmlSlotElement { AssignedNodesList.Count: 0 } slot && slot.GetRoot() is ShadowRoot)
        {
            SignalSlotChange(slot);
        }

        if (!MayContainSlots(node) || parent.GetRoot() is not ShadowRoot root || GetSlots(node) is not { } slots)
            return;

        var affectedSlots = new HashSet<HtmlSlotElement>(ReferenceEqualityComparer.Instance);
        root.SlotMap.Remove(slots.Select(slot => (slot, slot.SlotName)), nextSibling ?? parent.GetNextInTreeOrderSkippingChildren(root), root, affectedSlots);
        if (root.SlotAssignment != SlotAssignmentMode.Manual)
        {
            AssignSlottables(affectedSlots);
        }

        // The removed slots have no assigned nodes anymore
        foreach (var removedSlot in slots)
        {
            AssignSlottables(removedSlot);
        }
    }

    /// <summary>Called when the name of a slot changed.</summary>
    public static void OnSlotNameChanged(HtmlSlotElement slot, string oldName)
    {
        if (slot.GetRoot() is not ShadowRoot root)
            return;

        var affectedSlots = new HashSet<HtmlSlotElement>(ReferenceEqualityComparer.Instance) { slot };
        root.SlotMap.Remove([(slot, oldName)], slot.GetNextInTreeOrder(root), root, affectedSlots);
        root.SlotMap.Add(slot, affectedSlots);
        if (root.SlotAssignment != SlotAssignmentMode.Manual)
        {
            AssignSlottables(affectedSlots);
        }
    }

    /// <summary>Called when the name of a slottable changed (https://dom.spec.whatwg.org/#slotable-name).</summary>
    public static void OnSlottableNameChanged(Node slottable)
    {
        if (slottable.Slottable?.AssignedSlot is { } assignedSlot && !ReferenceEquals(FindASlot(slottable), assignedSlot))
        {
            UnassignSlot(slottable);
        }

        AssignASlot(slottable);
    }

    /// <summary>Whether a subtree may contain slots. Most inserted nodes have no children: their root is not computed.</summary>
    private static bool MayContainSlots(Node node) => node.HasChildNodes() || node is HtmlSlotElement;

    /// <summary>Returns the slots of a subtree in tree order, or null.</summary>
    private static List<HtmlSlotElement>? GetSlots(Node node)
    {
        List<HtmlSlotElement>? slots = null;
        for (Node? current = node; current is not null; current = current.GetNextInTreeOrder(node))
        {
            if (current is HtmlSlotElement slot)
            {
                (slots ??= []).Add(slot);
            }
        }

        return slots;
    }

    /// <summary>The attribute change steps updating the name of a slot or a slottable (https://dom.spec.whatwg.org/#slot-name).</summary>
    public static bool ShouldUpdateName(string? oldValue, string? value)
    {
        if (value == oldValue)
            return false;

        if (value is null && oldValue is { Length: 0 })
            return false;

        if (value is { Length: 0 } && oldValue is null)
            return false;

        return true;
    }
}
