namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>Represents the options of <c>assignedNodes()</c> and <c>assignedElements()</c>.</summary>
/// <seealso href="https://html.spec.whatwg.org/multipage/scripting.html#assignednodesoptions"/>
[IdlInterface("AssignedNodesOptions", "https://html.spec.whatwg.org/multipage/scripting.html#assignednodesoptions")]
public sealed class AssignedNodesOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether the nodes assigned to nested slots are returned instead of the slots.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/scripting.html#dom-assignednodesoptions-flatten"/>
    [IdlMember("flatten", "https://html.spec.whatwg.org/multipage/scripting.html#dom-assignednodesoptions-flatten")]
    public bool Flatten { get; init; }
}

// https://html.spec.whatwg.org/multipage/scripting.html#the-slot-element
public partial class HtmlSlotElement
{
    partial void OnCreated()
    {
        NodeDocument.HasSlots = true;
    }

    /// <summary>The slot's name (https://dom.spec.whatwg.org/#slot-name).</summary>
    internal string SlotName { get; private set; } = "";

    /// <summary>https://dom.spec.whatwg.org/#slot-assigned-nodes</summary>
    internal List<Node> AssignedNodesList { get; set; } = [];

    /// <summary>https://html.spec.whatwg.org/multipage/scripting.html#manually-assigned-nodes</summary>
    internal List<Node> ManuallyAssignedNodes { get; private set; } = [];

    /// <summary>https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assignednodes</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assignednodes"/>
    [IdlMember("assignedNodes", "https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assignednodes")]
    public IReadOnlyList<Node> AssignedNodes(AssignedNodesOptions? options = null)
    {
        if (options?.Flatten != true)
            return [.. AssignedNodesList];

        return Slots.FindFlattenedSlottables(this);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assignedelements</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assignedelements"/>
    [IdlMember("assignedElements", "https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assignedelements")]
    public IReadOnlyList<Element> AssignedElements(AssignedNodesOptions? options = null)
    {
        var nodes = options?.Flatten == true ? Slots.FindFlattenedSlottables(this) : AssignedNodesList;
        return nodes.OfType<Element>().ToArray();
    }

    /// <summary>https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assign</summary>
    /// <remarks>
    /// As in the browsers, the slottables are also assigned for the trees of the slots of the other trees that lose a node:
    /// their assigned nodes change, and they are signaled a slot change (the specification only runs "assign slottables for a
    /// tree" for the root of this slot, which leaves the assigned nodes of the previous slot of a node out of date).
    /// </remarks>
    /// <seealso href="https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assign"/>
    [IdlMember("assign", "https://html.spec.whatwg.org/multipage/scripting.html#dom-slot-assign")]
    public void Assign(params IReadOnlyList<Node> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        foreach (var node in nodes)
        {
            if (!Slots.IsSlottable(node))
                throw new TypeErrorException("Only elements and text nodes can be assigned to a slot");
        }

        foreach (var node in ManuallyAssignedNodes)
        {
            node.GetOrCreateSlottable().ManualSlotAssignment = null;
        }

        // The slots that lose a node, by tree
        var root = GetRoot();
        var changedSlots = new Dictionary<Node, HashSet<HtmlSlotElement>>(ReferenceEqualityComparer.Instance);
        var changedRoots = new List<Node>();
        AddChangedSlot(root, this);

        var gainsNodeOfOtherTree = false;
        var previouslyAssignedNodes = AssignedNodesList;
        var assignedNodes = new List<Node>(nodes.Count);
        HtmlSlotElement? lastPreviousSlot = null;
        foreach (var node in nodes)
        {
            var data = node.GetOrCreateSlottable();
            if (ReferenceEquals(data.ManualSlotAssignment, this))
                continue;

            if (data.ManualSlotAssignment is { } previousSlot && !ReferenceEquals(previousSlot, lastPreviousSlot))
            {
                lastPreviousSlot = previousSlot;
                var previousRoot = previousSlot.GetRoot();
                gainsNodeOfOtherTree |= !ReferenceEquals(previousRoot, root);
                AddChangedSlot(previousRoot, previousSlot);
            }

            data.ManualSlotAssignment = this;
            assignedNodes.Add(node);
        }

        ManuallyAssignedNodes = assignedNodes;
        foreach (var changedRoot in changedRoots)
        {
            var slots = changedSlots[changedRoot];
            foreach (var slot in slots)
            {
                slot.ManuallyAssignedNodes.RemoveAll(node => !ReferenceEquals(node.Slottable?.ManualSlotAssignment, slot));
            }

            Slots.AssignSlottables(slots);
        }

        // As in the browsers, a slot that takes a node from a slot of another tree is signaled a slot change, also when the node
        // is not a child of its host (its assigned nodes do not change)
        if (gainsNodeOfOtherTree && previouslyAssignedNodes.SequenceEqual(AssignedNodesList))
        {
            Slots.SignalSlotChange(this);
        }

        // The flat tree changed without a mutation of the tree (::slotted(), :has-slotted, inheritance)
        NodeDocument.IncrementElementStateVersion();

        void AddChangedSlot(Node slotRoot, HtmlSlotElement slot)
        {
            if (!changedSlots.TryGetValue(slotRoot, out var slots))
            {
                slots = new(ReferenceEqualityComparer.Instance);
                changedSlots.Add(slotRoot, slots);
                changedRoots.Add(slotRoot);
            }

            slots.Add(slot);
        }
    }

    internal override void AttributeChangeSteps(string localName, string? oldValue, string? value, string? @namespace)
    {
        base.AttributeChangeSteps(localName, oldValue, value, @namespace);
        if (localName == "name" && @namespace is null && Slots.ShouldUpdateName(oldValue, value))
        {
            var oldName = SlotName;
            SlotName = value ?? "";
            Slots.OnSlotNameChanged(this, oldName);
        }
    }

    internal override void AdoptingSteps(Document oldDocument)
    {
        base.AdoptingSteps(oldDocument);
        NodeDocument.HasSlots = true;
    }
}
