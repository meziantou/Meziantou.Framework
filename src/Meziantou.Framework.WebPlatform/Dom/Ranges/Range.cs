using System.Text;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#interface-abstractrange</summary>
/// <seealso href="https://dom.spec.whatwg.org/#abstractrange"/>
[IdlInterface("AbstractRange", "https://dom.spec.whatwg.org/#abstractrange")]
public abstract class AbstractRange
{
    private protected AbstractRange(Node startContainer, uint startOffset, Node endContainer, uint endOffset)
    {
        StartContainerInternal = startContainer;
        StartOffsetInternal = startOffset;
        EndContainerInternal = endContainer;
        EndOffsetInternal = endOffset;
    }

    internal Node StartContainerInternal { get; private protected set; }

    private protected uint StartOffsetInternal { get; set; }

    internal Node EndContainerInternal { get; private protected set; }

    private protected uint EndOffsetInternal { get; set; }

    /// <summary>Gets the offset of the start of the range within <c>startContainer</c>.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-startoffset"/>
    [IdlMember("startOffset", "https://dom.spec.whatwg.org/#dom-range-startoffset")]
    public uint StartOffset => StartOffsetInternal;

    /// <summary>Gets the offset of the end of the range within <c>endContainer</c>.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-endoffset"/>
    [IdlMember("endOffset", "https://dom.spec.whatwg.org/#dom-range-endoffset")]
    public uint EndOffset => EndOffsetInternal;

    /// <summary>Gets a value indicating whether the start and the end of the range are the same point.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-collapsed"/>
    [IdlMember("collapsed", "https://dom.spec.whatwg.org/#dom-range-collapsed")]
    public bool Collapsed => ReferenceEquals(StartContainerInternal, EndContainerInternal) && StartOffsetInternal == EndOffsetInternal;

    /// <summary>https://dom.spec.whatwg.org/#concept-node-length</summary>
    internal static uint GetNodeLength(Node node) => node switch
    {
        DocumentType => 0,
        CharacterData characterData => characterData.Length,
        _ => (uint)node.ChildCount,
    };

    internal enum BoundaryPointPosition
    {
        Before,
        Equal,
        After,
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-range-bp-position</summary>
    internal static BoundaryPointPosition ComparePoints(Node nodeA, uint offsetA, Node nodeB, uint offsetB)
    {
        if (ReferenceEquals(nodeA, nodeB))
        {
            return offsetA == offsetB ? BoundaryPointPosition.Equal : offsetA < offsetB ? BoundaryPointPosition.Before : BoundaryPointPosition.After;
        }

        if (nodeB.IsPreceding(nodeA))
        {
            var position = ComparePoints(nodeB, offsetB, nodeA, offsetA);
            return position switch
            {
                BoundaryPointPosition.Before => BoundaryPointPosition.After,
                BoundaryPointPosition.After => BoundaryPointPosition.Before,
                _ => position,
            };
        }

        if (nodeA.IsAncestorOf(nodeB))
        {
            var child = nodeB;
            while (!ReferenceEquals(child.ParentNode, nodeA))
            {
                child = child.ParentNode!;
            }

            if (child.GetIndex() < offsetA)
                return BoundaryPointPosition.After;
        }

        return BoundaryPointPosition.Before;
    }

    /// <summary>
    /// The position of a boundary point relative to another one of the same document in shadow-including tree order
    /// (https://dom.spec.whatwg.org/#concept-shadow-including-tree-order), for the rendering of the ranges whose boundary points
    /// are in different trees: a boundary point in a shadow tree is between the start of its shadow host and the first child of
    /// the host (the shadow root precedes the children of its host).
    /// </summary>
    internal static BoundaryPointPosition CompareComposedPoints(Node nodeA, uint offsetA, Node nodeB, uint offsetB)
    {
        var rootA = nodeA.GetRoot();
        var rootB = nodeB.GetRoot();
        if (ReferenceEquals(rootA, rootB))
            return ComparePoints(nodeA, offsetA, nodeB, offsetB);

        // The trees of the shadow-including inclusive ancestors of the first node, then the nearest one that contains a
        // shadow-including inclusive ancestor of the second node
        var roots = new List<Node> { rootA };
        while (roots[^1] is ShadowRoot shadowRoot)
        {
            roots.Add(shadowRoot.Host.GetRoot());
        }

        var commonRoot = rootB;
        while (!roots.Contains(commonRoot))
        {
            if (commonRoot is not ShadowRoot shadowRoot)
                return BoundaryPointPosition.Before;

            commonRoot = shadowRoot.Host.GetRoot();
        }

        var inShadowTreeA = Rescope(ref nodeA, ref offsetA, commonRoot);
        var inShadowTreeB = Rescope(ref nodeB, ref offsetB, commonRoot);
        var position = ComparePoints(nodeA, offsetA, nodeB, offsetB);
        if (position != BoundaryPointPosition.Equal || inShadowTreeA == inShadowTreeB)
            return position;

        return inShadowTreeA ? BoundaryPointPosition.Before : BoundaryPointPosition.After;

        // Moves a boundary point of a shadow tree to the start of the shadow-including ancestor host that is in the tree
        static bool Rescope(ref Node node, ref uint offset, Node root)
        {
            var rescoped = false;
            while (node.GetRoot() is var nodeRoot && !ReferenceEquals(nodeRoot, root))
            {
                node = ((ShadowRoot)nodeRoot).Host;
                offset = 0;
                rescoped = true;
            }

            return rescoped;
        }
    }
}

/// <summary>Represents the boundary points used to create a <c>StaticRange</c>.</summary>
/// <seealso href="https://dom.spec.whatwg.org/#dictdef-staticrangeinit"/>
[IdlInterface("StaticRangeInit", "https://dom.spec.whatwg.org/#dictdef-staticrangeinit")]
public sealed class StaticRangeInit
{
    /// <summary>Gets or sets the node in which the range starts.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-staticrangeinit-startcontainer"/>
    [IdlMember("startContainer", "https://dom.spec.whatwg.org/#dom-staticrangeinit-startcontainer")]
    public required Node StartContainer { get; init; }

    /// <summary>Gets or sets the offset of the start of the range within the start container.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-staticrangeinit-startoffset"/>
    [IdlMember("startOffset", "https://dom.spec.whatwg.org/#dom-staticrangeinit-startoffset")]
    public required uint StartOffset { get; init; }

    /// <summary>Gets or sets the node in which the range ends.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-staticrangeinit-endcontainer"/>
    [IdlMember("endContainer", "https://dom.spec.whatwg.org/#dom-staticrangeinit-endcontainer")]
    public required Node EndContainer { get; init; }

    /// <summary>Gets or sets the offset of the end of the range within the end container.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-staticrangeinit-endoffset"/>
    [IdlMember("endOffset", "https://dom.spec.whatwg.org/#dom-staticrangeinit-endoffset")]
    public required uint EndOffset { get; init; }
}

/// <summary>A range whose boundary points are in nodes of a tree: the base class of <see cref="StaticRange"/> and <see cref="Range"/>.</summary>
/// <seealso href="https://dom.spec.whatwg.org/#noderange"/>
[IdlInterface("NodeRange", "https://dom.spec.whatwg.org/#noderange")]
public abstract class NodeRange : AbstractRange
{
    private protected NodeRange(Node startContainer, uint startOffset, Node endContainer, uint endOffset)
        : base(startContainer, startOffset, endContainer, endOffset)
    {
    }

    /// <summary>Gets the node in which the range starts.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-startcontainer"/>
    [IdlMember("startContainer", "https://dom.spec.whatwg.org/#dom-range-startcontainer")]
    public Node StartContainer => StartContainerInternal;

    /// <summary>Gets the node in which the range ends.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-endcontainer"/>
    [IdlMember("endContainer", "https://dom.spec.whatwg.org/#dom-range-endcontainer")]
    public Node EndContainer => EndContainerInternal;
}

/// <summary>https://dom.spec.whatwg.org/#interface-staticrange</summary>
/// <seealso href="https://dom.spec.whatwg.org/#staticrange"/>
[IdlInterface("StaticRange", "https://dom.spec.whatwg.org/#staticrange")]
public sealed class StaticRange : NodeRange
{
    /// <summary>Creates a static range with the boundary points of the given initializer.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-staticrange-staticrange"/>
    [IdlMember("constructor", "https://dom.spec.whatwg.org/#dom-staticrange-staticrange")]
    public StaticRange(StaticRangeInit init)
        : base(Validate(init).StartContainer, init.StartOffset, init.EndContainer, init.EndOffset)
    {
    }

    /// <summary>
    /// Whether the static range is valid (https://dom.spec.whatwg.org/#staticrange-valid): its offsets are not greater than the
    /// lengths of their nodes, its nodes are in the same tree, and its start is not after its end. The boundary points of a
    /// static range are not updated by the mutations of the tree.
    /// </summary>
    internal bool IsValid => StartOffset <= GetNodeLength(StartContainer) && EndOffset <= GetNodeLength(EndContainer)
        && ReferenceEquals(StartContainer.GetRoot(), EndContainer.GetRoot())
        && Range.ComparePoints(StartContainer, StartOffset, EndContainer, EndOffset) != BoundaryPointPosition.After;

    private static StaticRangeInit Validate(StaticRangeInit init)
    {
        ArgumentNullException.ThrowIfNull(init);
        if (init.StartContainer is DocumentType or Attr || init.EndContainer is DocumentType or Attr)
            throw new DomException("The container cannot be a doctype or an attribute", "InvalidNodeTypeError");

        return init;
    }
}

/// <summary>https://dom.spec.whatwg.org/#interface-range</summary>
/// <seealso href="https://dom.spec.whatwg.org/#range"/>
[IdlInterface("Range", "https://dom.spec.whatwg.org/#range")]
public sealed partial class Range : NodeRange
{
    /// <summary>Compares the start of the given range to the start of this range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-start_to_start"/>
    [IdlMember("START_TO_START", "https://dom.spec.whatwg.org/#dom-range-start_to_start")]
    public const ushort StartToStart = 0;

    /// <summary>Compares the end of the given range to the start of this range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-start_to_end"/>
    [IdlMember("START_TO_END", "https://dom.spec.whatwg.org/#dom-range-start_to_end")]
    public const ushort StartToEnd = 1;

    /// <summary>Compares the end of the given range to the end of this range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-end_to_end"/>
    [IdlMember("END_TO_END", "https://dom.spec.whatwg.org/#dom-range-end_to_end")]
    public const ushort EndToEnd = 2;

    /// <summary>Compares the start of the given range to the end of this range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-end_to_start"/>
    [IdlMember("END_TO_START", "https://dom.spec.whatwg.org/#dom-range-end_to_start")]
    public const ushort EndToStart = 3;

    /// <summary>The selection whose range is this range (https://w3c.github.io/selection-api/#dfn-range), if any.</summary>
    internal Selection? Selection { get; set; }

    /// <summary>Creates a collapsed range at the start of the current global document.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-range"/>
    [IdlMember("constructor", "https://dom.spec.whatwg.org/#dom-range-range")]
    public Range()
        : this(Document.CurrentGlobalDocument)
    {
    }

    internal Range(Document document)
        : this(document, 0, document, 0)
    {
    }

    internal Range(Node startContainer, uint startOffset, Node endContainer, uint endOffset)
        : base(startContainer, startOffset, endContainer, endOffset)
    {
        startContainer.NodeDocument.RegisterLiveRange(this);
    }

    /// <summary>
    /// The entry of the range in the live ranges of the document of its boundary points, whose mutation algorithms update it
    /// (see <see cref="Document.RegisterLiveRange"/>).
    /// </summary>
    internal WeakReference<Range>? Registration { get; set; }

    /// <summary>The document that has the range in its live ranges.</summary>
    internal Document? RegisteredDocument { get; set; }

    private void SetStartCore(Node node, uint offset)
    {
        StartContainerInternal = node;
        StartOffsetInternal = offset;
        var document = node.NodeDocument;
        if (!ReferenceEquals(document, RegisteredDocument))
        {
            document.RegisterLiveRange(this);
        }

        Selection?.OnChanged();
    }

    private void SetEndCore(Node node, uint offset)
    {
        EndContainerInternal = node;
        EndOffsetInternal = offset;
        Selection?.OnChanged();
    }

    private Node Root => StartContainerInternal.GetRoot();

    /// <summary>https://dom.spec.whatwg.org/#dom-range-commonancestorcontainer</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-commonancestorcontainer"/>
    [IdlMember("commonAncestorContainer", "https://dom.spec.whatwg.org/#dom-range-commonancestorcontainer")]
    public Node CommonAncestorContainer
    {
        get
        {
            // The containers are walked up to the same depth, then together until they meet: the time is linear in the depth of
            // the tree (the extraction of a range between deeply nested nodes computes it once per level)
            var start = StartContainerInternal;
            var end = EndContainerInternal;
            var startDepth = GetDepth(start);
            var endDepth = GetDepth(end);
            for (; startDepth > endDepth; startDepth--)
            {
                start = start.ParentNode!;
            }

            for (; endDepth > startDepth; endDepth--)
            {
                end = end.ParentNode!;
            }

            while (!ReferenceEquals(start, end))
            {
                start = start.ParentNode!;
                end = end.ParentNode!;
            }

            return start;

            static int GetDepth(Node node)
            {
                var depth = 0;
                for (var parent = node.ParentNode; parent is not null; parent = parent.ParentNode)
                {
                    depth++;
                }

                return depth;
            }
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-range-bp-set</summary>
    private void SetBoundary(Node node, uint offset, bool isStart)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is DocumentType)
            throw new DomException("The node cannot be a doctype", "InvalidNodeTypeError");

        if (offset > GetNodeLength(node))
            throw DomException.IndexSize("The offset is greater than the length of the node");

        if (isStart)
        {
            if (!ReferenceEquals(Root, node.GetRoot()) || ComparePoints(node, offset, EndContainerInternal, EndOffsetInternal) == BoundaryPointPosition.After)
            {
                SetEndCore(node, offset);
            }

            SetStartCore(node, offset);
        }
        else
        {
            if (!ReferenceEquals(Root, node.GetRoot()) || ComparePoints(node, offset, StartContainerInternal, StartOffsetInternal) == BoundaryPointPosition.Before)
            {
                SetStartCore(node, offset);
            }

            SetEndCore(node, offset);
        }
    }

    /// <summary>Sets the start of the range to the given node and offset.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-setstart"/>
    [IdlMember("setStart", "https://dom.spec.whatwg.org/#dom-range-setstart")]
    public void SetStart(Node node, uint offset) => SetBoundary(node, offset, isStart: true);

    /// <summary>Sets the end of the range to the given node and offset.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-setend"/>
    [IdlMember("setEnd", "https://dom.spec.whatwg.org/#dom-range-setend")]
    public void SetEnd(Node node, uint offset) => SetBoundary(node, offset, isStart: false);

    /// <summary>Sets the start of the range to the position just before the given node.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-setstartbefore"/>
    [IdlMember("setStartBefore", "https://dom.spec.whatwg.org/#dom-range-setstartbefore")]
    public void SetStartBefore(Node node) => SetBoundary(GetParentOrThrow(node), (uint)node.GetIndex(), isStart: true);

    /// <summary>Sets the start of the range to the position just after the given node.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-setstartafter"/>
    [IdlMember("setStartAfter", "https://dom.spec.whatwg.org/#dom-range-setstartafter")]
    public void SetStartAfter(Node node) => SetBoundary(GetParentOrThrow(node), (uint)node.GetIndex() + 1, isStart: true);

    /// <summary>Sets the end of the range to the position just before the given node.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-setendbefore"/>
    [IdlMember("setEndBefore", "https://dom.spec.whatwg.org/#dom-range-setendbefore")]
    public void SetEndBefore(Node node) => SetBoundary(GetParentOrThrow(node), (uint)node.GetIndex(), isStart: false);

    /// <summary>Sets the end of the range to the position just after the given node.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-setendafter"/>
    [IdlMember("setEndAfter", "https://dom.spec.whatwg.org/#dom-range-setendafter")]
    public void SetEndAfter(Node node) => SetBoundary(GetParentOrThrow(node), (uint)node.GetIndex() + 1, isStart: false);

    private static Node GetParentOrThrow(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ParentNode ?? throw new DomException("The node has no parent", "InvalidNodeTypeError");
    }

    /// <summary>Collapses the range to its start when <c>toStart</c> is true, or to its end otherwise.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-collapse"/>
    [IdlMember("collapse", "https://dom.spec.whatwg.org/#dom-range-collapse")]
    public void Collapse(bool toStart = false)
    {
        if (toStart)
        {
            SetEndCore(StartContainerInternal, StartOffsetInternal);
        }
        else
        {
            SetStartCore(EndContainerInternal, EndOffsetInternal);
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-range-select</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-selectnode"/>
    [IdlMember("selectNode", "https://dom.spec.whatwg.org/#dom-range-selectnode")]
    public void SelectNode(Node node)
    {
        var parent = GetParentOrThrow(node);
        var index = (uint)node.GetIndex();
        SetStartCore(parent, index);
        SetEndCore(parent, index + 1);
    }

    /// <summary>Sets the range to contain all the children of the given node.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-selectnodecontents"/>
    [IdlMember("selectNodeContents", "https://dom.spec.whatwg.org/#dom-range-selectnodecontents")]
    public void SelectNodeContents(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is DocumentType)
            throw new DomException("The node cannot be a doctype", "InvalidNodeTypeError");

        var length = GetNodeLength(node);
        SetStartCore(node, 0);
        SetEndCore(node, length);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-range-compareboundarypoints</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-compareboundarypoints"/>
    [IdlMember("compareBoundaryPoints", "https://dom.spec.whatwg.org/#dom-range-compareboundarypoints")]
    public short CompareBoundaryPoints(ushort how, Range sourceRange)
    {
        ArgumentNullException.ThrowIfNull(sourceRange);
        if (how > EndToStart)
            throw DomException.NotSupported("Invalid comparison type");

        if (!ReferenceEquals(Root, sourceRange.Root))
            throw new DomException("The ranges are not in the same tree", "WrongDocumentError");

        var (thisNode, thisOffset, sourceNode, sourceOffset) = how switch
        {
            StartToStart => (StartContainerInternal, StartOffsetInternal, sourceRange.StartContainerInternal, sourceRange.StartOffsetInternal),
            StartToEnd => (EndContainerInternal, EndOffsetInternal, sourceRange.StartContainerInternal, sourceRange.StartOffsetInternal),
            EndToEnd => (EndContainerInternal, EndOffsetInternal, sourceRange.EndContainerInternal, sourceRange.EndOffsetInternal),
            _ => (StartContainerInternal, StartOffsetInternal, sourceRange.EndContainerInternal, sourceRange.EndOffsetInternal),
        };

        return ComparePoints(thisNode, thisOffset, sourceNode, sourceOffset) switch
        {
            BoundaryPointPosition.Before => -1,
            BoundaryPointPosition.Equal => 0,
            _ => 1,
        };
    }

    /// <summary>Returns the child of <paramref name="ancestor"/> that is an inclusive ancestor of <paramref name="descendant"/>.</summary>
    private static Node GetChildContaining(Node ancestor, Node descendant)
    {
        var child = descendant;
        while (!ReferenceEquals(child.ParentNode, ancestor))
        {
            child = child.ParentNode!;
        }

        return child;
    }

    /// <summary>
    /// Enumerates the nodes contained in the range (https://dom.spec.whatwg.org/#contained) in tree order. The tree must not be
    /// changed during the enumeration.
    /// </summary>
    private ContainedNodeEnumerator EnumerateContainedNodes() => new(this);

    /// <summary>
    /// The contained nodes are the nodes that start after the start of the range and end before its end: in tree order, the
    /// nodes from the start of the range to its end, without the ancestors of its end. They are found without comparing
    /// the position of each node with the boundary points.
    /// </summary>
    private struct ContainedNodeEnumerator
    {
        private readonly Node _root;
        private readonly Node? _stop;

        // The inclusive ancestors of the end container below the common ancestor, which are visited from the outermost one
        private readonly Stack<Node>? _endAncestors;
        private Node? _next;

        public ContainedNodeEnumerator(Range range)
        {
            _root = range.CommonAncestorContainer;
            _next = GetNodeAt(_root, range.StartContainerInternal, range.StartOffsetInternal);
            _stop = GetNodeAt(_root, range.EndContainerInternal, range.EndOffsetInternal);
            Current = _root;
            for (var node = range.EndContainerInternal; !ReferenceEquals(node, _root); node = node.ParentNode!)
            {
                _endAncestors ??= new Stack<Node>();
                _endAncestors.Push(node);
            }
        }

        public Node Current { get; private set; }

        public bool MoveNext()
        {
            while (_next is { } node && !ReferenceEquals(node, _stop))
            {
                _next = node.GetNextInTreeOrder(_root);
                if (_endAncestors is not null && _endAncestors.TryPeek(out var endAncestor) && ReferenceEquals(endAncestor, node))
                {
                    _endAncestors.Pop();
                    continue;
                }

                Current = node;
                return true;
            }

            return false;
        }

        /// <summary>Skips the descendants of the current node.</summary>
        public void SkipChildren() => _next = Current.GetNextInTreeOrderSkippingChildren(_root);

        /// <summary>The first node that starts after a boundary point, in tree order.</summary>
        private static Node? GetNodeAt(Node root, Node container, uint offset)
            => container.GetChildAt(offset) ?? container.GetNextInTreeOrderSkippingChildren(root);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-range-deletecontents</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-deletecontents"/>
    [IdlMember("deleteContents", "https://dom.spec.whatwg.org/#dom-range-deletecontents")]
    public void DeleteContents()
    {
        using var ceReactions = Html.CEReactionsScope.Enter();
        if (Collapsed)
            return;

        var originalStartNode = StartContainerInternal;
        var originalStartOffset = StartOffsetInternal;
        var originalEndNode = EndContainerInternal;
        var originalEndOffset = EndOffsetInternal;
        if (ReferenceEquals(originalStartNode, originalEndNode) && originalStartNode is CharacterData characterData)
        {
            characterData.ReplaceData(originalStartOffset, originalEndOffset - originalStartOffset, "");
            return;
        }

        var nodesToRemove = new List<Node>();
        var containedNodes = EnumerateContainedNodes();
        while (containedNodes.MoveNext())
        {
            nodesToRemove.Add(containedNodes.Current);
            containedNodes.SkipChildren();
        }

        var (newNode, newOffset) = ComputeNewPosition(originalStartNode, originalStartOffset);
        SetStartCore(newNode, newOffset);
        SetEndCore(newNode, newOffset);

        if (originalStartNode is CharacterData startData)
        {
            startData.ReplaceData(originalStartOffset, startData.Length - originalStartOffset, "");
        }

        foreach (var node in nodesToRemove)
        {
            node.RemoveFromParent();
        }

        if (originalEndNode is CharacterData endData)
        {
            endData.ReplaceData(0, originalEndOffset, "");
        }
    }

    private (Node Node, uint Offset) ComputeNewPosition(Node originalStartNode, uint originalStartOffset)
    {
        var commonAncestor = CommonAncestorContainer;
        if (ReferenceEquals(originalStartNode, commonAncestor))
            return (originalStartNode, originalStartOffset);

        return (commonAncestor, (uint)GetChildContaining(commonAncestor, originalStartNode).GetIndex() + 1);
    }

    /// <summary>Removes the contents of the range from the tree and returns them in a document fragment.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-extractcontents"/>
    [IdlMember("extractContents", "https://dom.spec.whatwg.org/#dom-range-extractcontents")]
    public DocumentFragment ExtractContents()
    {
        using var ceReactions = Html.CEReactionsScope.Enter();
        return Extract();
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-range-extract</summary>
    private DocumentFragment Extract() => ProcessContents(extract: true);

    /// <summary>
    /// Extracts (https://dom.spec.whatwg.org/#concept-range-extract) or clones (https://dom.spec.whatwg.org/#concept-range-clone)
    /// the contents of the range. The specification extracts or clones the subrange of a partially contained child recursively,
    /// once per level of the tree between the common ancestor and the boundary point: the subranges are processed in the same
    /// order with an explicit stack instead, so that deeply nested trees do not overflow the stack of the thread. The
    /// contents of a subrange are appended directly to the clone of its partially contained child, and the ancestors of
    /// the boundary points are computed once, so that the time is linear in the depth.
    /// </summary>
    private DocumentFragment ProcessContents(bool extract)
    {
        var fragment = new DocumentFragment(StartContainerInternal.NodeDocument);
        if (Collapsed)
            return fragment;

        var startNode = StartContainerInternal;
        var startOffset = StartOffsetInternal;
        var endNode = EndContainerInternal;
        var endOffset = EndOffsetInternal;
        if (ReferenceEquals(startNode, endNode) && startNode is CharacterData characterData)
        {
            ProcessCharacterData(characterData, startOffset, endOffset - startOffset, fragment, extract);
            return fragment;
        }

        // The inclusive ancestors of the boundary points below the common ancestor, from the innermost one: the partially
        // contained nodes
        var commonAncestor = CommonAncestorContainer;
        var startPath = GetPath(startNode, commonAncestor);
        var endPath = GetPath(endNode, commonAncestor);
        var subranges = new Stack<ContentsSubrange>();
        subranges.Push(new ContentsSubrange(
            fragment,
            firstIndex: startPath.Count - 1,
            lastIndex: endPath.Count - 1,
            startPath.Count > 0 ? startPath[^1].NextSibling : commonAncestor.GetChildAt(startOffset),
            endPath.Count > 0 ? endPath[^1] : commonAncestor.GetChildAt(endOffset)));
        foreach (var child in subranges.Peek().ContainedChildren)
        {
            if (child is DocumentType)
                throw DomException.HierarchyRequest("A doctype cannot be extracted");
        }

        if (extract)
        {
            var (newNode, newOffset) = ComputeNewPosition(startNode, startOffset);
            SetStartCore(newNode, newOffset);
            SetEndCore(newNode, newOffset);
        }

        while (subranges.TryPeek(out var subrange))
        {
            if (!subrange.IsStartProcessed)
            {
                subrange.IsStartProcessed = true;
                if (subrange.FirstPartiallyContainedChildIndex >= 0)
                {
                    var index = subrange.FirstPartiallyContainedChildIndex;
                    var child = startPath[index];
                    if (child is CharacterData startData)
                    {
                        ProcessCharacterData(startData, startOffset, startData.Length - startOffset, subrange.Target, extract);
                    }
                    else
                    {
                        // The subrange from the start of the range to the end of the child
                        subranges.Push(new ContentsSubrange(
                            CloneInto(child, subrange.Target),
                            firstIndex: index - 1,
                            lastIndex: -1,
                            index > 0 ? startPath[index - 1].NextSibling : child.GetChildAt(startOffset),
                            stop: null));
                        continue;
                    }
                }
            }

            subranges.Pop();
            foreach (var containedChild in subrange.ContainedChildren)
            {
                subrange.Target.AppendChildCore(extract ? containedChild : containedChild.Clone(document: null, subtree: true, parent: null, fallbackRegistry: null));
            }

            if (subrange.LastPartiallyContainedChildIndex >= 0)
            {
                var index = subrange.LastPartiallyContainedChildIndex;
                var child = endPath[index];
                if (child is CharacterData endData)
                {
                    ProcessCharacterData(endData, 0, endOffset, subrange.Target, extract);
                }
                else
                {
                    // The subrange from the start of the child to the end of the range
                    subranges.Push(new ContentsSubrange(
                        CloneInto(child, subrange.Target),
                        firstIndex: -1,
                        lastIndex: index - 1,
                        child.FirstChild,
                        index > 0 ? endPath[index - 1] : child.GetChildAt(endOffset)));
                }
            }
        }

        return fragment;

        static List<Node> GetPath(Node node, Node ancestor)
        {
            var path = new List<Node>();
            for (; !ReferenceEquals(node, ancestor); node = node.ParentNode!)
            {
                path.Add(node);
            }

            return path;
        }

        static Node CloneInto(Node node, Node target)
        {
            var clone = node.Clone(document: null, subtree: false, parent: null, fallbackRegistry: null);
            target.AppendChildCore(clone);
            return clone;
        }

        static void ProcessCharacterData(CharacterData data, uint offset, uint count, Node target, bool extract)
        {
            target.AppendChildCore(ClonePartOfCharacterData(data, offset, count));
            if (extract)
            {
                data.ReplaceData(offset, count, "");
            }
        }
    }

    /// <summary>The part of the contents of a range in a node: the range itself, or the subrange of a partially contained child.</summary>
    private sealed class ContentsSubrange
    {
        public ContentsSubrange(Node target, int firstIndex, int lastIndex, Node? first, Node? stop)
        {
            Target = target;
            FirstPartiallyContainedChildIndex = firstIndex;
            LastPartiallyContainedChildIndex = lastIndex;
            for (var child = first; child is not null && !ReferenceEquals(child, stop); child = child.NextSibling)
            {
                ContainedChildren.Add(child);
            }
        }

        /// <summary>The fragment, or the clone of the partially contained child, that receives the contents.</summary>
        public Node Target { get; }

        /// <summary>The index of the child that contains the start of the range in the ancestors of the start, or -1.</summary>
        public int FirstPartiallyContainedChildIndex { get; }

        /// <summary>The index of the child that contains the end of the range in the ancestors of the end, or -1.</summary>
        public int LastPartiallyContainedChildIndex { get; }

        /// <summary>The children between the boundary points.</summary>
        public List<Node> ContainedChildren { get; } = [];

        /// <summary>Whether the first partially contained child was processed, or is being processed.</summary>
        public bool IsStartProcessed { get; set; }
    }

    /// <summary>Returns a document fragment containing a copy of the contents of the range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-clonecontents"/>
    [IdlMember("cloneContents", "https://dom.spec.whatwg.org/#dom-range-clonecontents")]
    public DocumentFragment CloneContents()
    {
        using var ceReactions = Html.CEReactionsScope.Enter();
        return CloneTheContents();
    }

    /// <summary>https://dom.spec.whatwg.org/#clone-part-of-a-characterdata-node</summary>
    private static CharacterData ClonePartOfCharacterData(CharacterData node, uint offset, uint count)
    {
        var clone = (CharacterData)node.Clone(document: null, subtree: false, parent: null, fallbackRegistry: null);
        clone.SetDataCore(node.SubstringData(offset, count));
        if (clone is ProcessingInstruction processingInstruction)
        {
            processingInstruction.UpdateAttributesFromData();
        }

        return clone;
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-range-clone</summary>
    private DocumentFragment CloneTheContents() => ProcessContents(extract: false);

    /// <summary>Inserts the given node into the tree at the start of the range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-insertnode"/>
    [IdlMember("insertNode", "https://dom.spec.whatwg.org/#dom-range-insertnode")]
    public void InsertNode(Node node)
    {
        using var ceReactions = Html.CEReactionsScope.Enter();
        ArgumentNullException.ThrowIfNull(node);
        InsertNodeCore(node);
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-range-insert</summary>
    private void InsertNodeCore(Node node)
    {
        var startNode = StartContainerInternal;
        if (startNode is ProcessingInstruction or Comment || (startNode is Text && startNode.ParentNode is null) || ReferenceEquals(startNode, node))
            throw DomException.HierarchyRequest("Cannot insert a node at this position");

        Node? referenceNode;
        if (startNode is Text)
        {
            referenceNode = startNode;
        }
        else
        {
            referenceNode = startNode.GetChildAt(StartOffsetInternal);
        }

        var parent = referenceNode is null ? startNode : referenceNode.ParentNode!;
        parent.EnsurePreInsertValidity(node, referenceNode);
        if (startNode is Text text)
        {
            referenceNode = text.SplitText(StartOffsetInternal);
        }

        if (ReferenceEquals(node, referenceNode))
        {
            referenceNode = referenceNode.NextSibling;
        }

        node.RemoveFromParent();
        var newOffset = referenceNode is null ? GetNodeLength(parent) : (uint)referenceNode.GetIndex();
        newOffset += node is DocumentFragment ? GetNodeLength(node) : 1;
        parent.PreInsert(node, referenceNode);
        if (Collapsed)
        {
            SetEndCore(parent, newOffset);
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-range-surroundcontents</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-surroundcontents"/>
    [IdlMember("surroundContents", "https://dom.spec.whatwg.org/#dom-range-surroundcontents")]
    public void SurroundContents(Node newParent)
    {
        using var ceReactions = Html.CEReactionsScope.Enter();
        ArgumentNullException.ThrowIfNull(newParent);

        // The partially contained nodes are the ancestors of only one of the boundary points
        var root = CommonAncestorContainer;
        if (HasNonTextInclusiveAncestor(StartContainerInternal, root) || HasNonTextInclusiveAncestor(EndContainerInternal, root))
            throw DomException.InvalidState("A non-Text node is partially contained in the range");

        if (newParent is Document or DocumentType or DocumentFragment)
            throw new DomException("Invalid new parent", "InvalidNodeTypeError");

        var fragment = Extract();
        if (newParent.HasChildNodes())
        {
            newParent.ReplaceAll(null);
        }

        InsertNodeCore(newParent);
        newParent.AppendNode(fragment);
        SelectNode(newParent);

        static bool HasNonTextInclusiveAncestor(Node node, Node root)
            => !ReferenceEquals(node, root) && (node is not Text || !ReferenceEquals(node.ParentNode, root));
    }

    /// <summary>Returns a new range with the same boundary points as this range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-clonerange"/>
    [IdlMember("cloneRange", "https://dom.spec.whatwg.org/#dom-range-clonerange")]
    public Range CloneRange() => new(StartContainerInternal, StartOffsetInternal, EndContainerInternal, EndOffsetInternal);

    /// <summary>Does nothing (https://dom.spec.whatwg.org/#dom-range-detach).</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-detach"/>
    [IdlMember("detach", "https://dom.spec.whatwg.org/#dom-range-detach")]
    public void Detach()
    {
        // The method does nothing per the specification. Internally it stops tracking temporary ranges.
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-range-ispointinrange</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-ispointinrange"/>
    [IdlMember("isPointInRange", "https://dom.spec.whatwg.org/#dom-range-ispointinrange")]
    public bool IsPointInRange(Node node, uint offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRoot(), Root))
            return false;

        if (node is DocumentType)
            throw new DomException("The node cannot be a doctype", "InvalidNodeTypeError");

        if (offset > GetNodeLength(node))
            throw DomException.IndexSize("The offset is greater than the length of the node");

        return ComparePoints(node, offset, StartContainerInternal, StartOffsetInternal) != BoundaryPointPosition.Before &&
            ComparePoints(node, offset, EndContainerInternal, EndOffsetInternal) != BoundaryPointPosition.After;
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-range-comparepoint</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-comparepoint"/>
    [IdlMember("comparePoint", "https://dom.spec.whatwg.org/#dom-range-comparepoint")]
    public short ComparePoint(Node node, uint offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRoot(), Root))
            throw new DomException("The node is not in the same tree as the range", "WrongDocumentError");

        if (node is DocumentType)
            throw new DomException("The node cannot be a doctype", "InvalidNodeTypeError");

        if (offset > GetNodeLength(node))
            throw DomException.IndexSize("The offset is greater than the length of the node");

        if (ComparePoints(node, offset, StartContainerInternal, StartOffsetInternal) == BoundaryPointPosition.Before)
            return -1;

        if (ComparePoints(node, offset, EndContainerInternal, EndOffsetInternal) == BoundaryPointPosition.After)
            return 1;

        return 0;
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-range-intersectsnode</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-range-intersectsnode"/>
    [IdlMember("intersectsNode", "https://dom.spec.whatwg.org/#dom-range-intersectsnode")]
    public bool IntersectsNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRoot(), Root))
            return false;

        var parent = node.ParentNode;
        if (parent is null)
            return true;

        var offset = (uint)node.GetIndex();
        return ComparePoints(parent, offset, EndContainerInternal, EndOffsetInternal) == BoundaryPointPosition.Before &&
            ComparePoints(parent, offset + 1, StartContainerInternal, StartOffsetInternal) == BoundaryPointPosition.After;
    }

    /// <summary>The stringification behavior (https://dom.spec.whatwg.org/#dom-range-stringifier).</summary>
    public override string ToString()
    {
        if (ReferenceEquals(StartContainerInternal, EndContainerInternal) && StartContainerInternal is Text text)
            return text.Data.Substring((int)StartOffsetInternal, (int)(EndOffsetInternal - StartOffsetInternal));

        var builder = new StringBuilder();
        if (StartContainerInternal is Text startText)
        {
            builder.Append(startText.Data.AsSpan((int)StartOffsetInternal));
        }

        var containedNodes = EnumerateContainedNodes();
        while (containedNodes.MoveNext())
        {
            if (containedNodes.Current is Text containedText)
            {
                builder.Append(containedText.Data);
            }
        }

        if (EndContainerInternal is Text endText)
        {
            builder.Append(endText.Data.AsSpan(0, (int)EndOffsetInternal));
        }

        return builder.ToString();
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Live range updates
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Whether <see cref="OnInsertion"/> can change the range: a boundary point is in <paramref name="parent"/>.</summary>
    internal bool IsAffectedByInsertion(Node parent)
        => ReferenceEquals(StartContainerInternal, parent) || ReferenceEquals(EndContainerInternal, parent);

    /// <summary>
    /// Whether <see cref="OnPreRemove"/> can change the range: a boundary point is in <paramref name="parent"/>, or in the
    /// subtree of the removed <paramref name="node"/>.
    /// </summary>
    internal bool IsAffectedByRemoval(Node node, Node parent)
        => IsAffectedByInsertion(parent) || node.IsInclusiveAncestorOf(StartContainerInternal) || node.IsInclusiveAncestorOf(EndContainerInternal);

    /// <summary>The live range steps of the insert algorithm.</summary>
    internal void OnInsertion(Node parent, int childIndex, int count)
    {
        if (ReferenceEquals(StartContainerInternal, parent) && StartOffsetInternal > childIndex)
        {
            StartOffsetInternal += (uint)count;
        }

        if (ReferenceEquals(EndContainerInternal, parent) && EndOffsetInternal > childIndex)
        {
            EndOffsetInternal += (uint)count;
        }

        Selection?.OnChanged(byMutation: true);
    }

    /// <summary>https://dom.spec.whatwg.org/#live-range-pre-remove-steps</summary>
    internal void OnPreRemove(Node node, Node parent, int index)
    {
        if (node.IsInclusiveAncestorOf(StartContainerInternal))
        {
            StartContainerInternal = parent;
            StartOffsetInternal = (uint)index;
        }

        if (node.IsInclusiveAncestorOf(EndContainerInternal))
        {
            EndContainerInternal = parent;
            EndOffsetInternal = (uint)index;
        }

        if (ReferenceEquals(StartContainerInternal, parent) && StartOffsetInternal > index)
        {
            StartOffsetInternal--;
        }

        if (ReferenceEquals(EndContainerInternal, parent) && EndOffsetInternal > index)
        {
            EndOffsetInternal--;
        }

        Selection?.OnChanged(byMutation: true);
    }

    /// <summary>The live range steps of the "replace data" algorithm (https://dom.spec.whatwg.org/#concept-cd-replace).</summary>
    internal void OnReplaceData(Node node, uint offset, uint count, uint dataLength)
    {
        if (ReferenceEquals(StartContainerInternal, node) && StartOffsetInternal > offset && StartOffsetInternal <= offset + count)
        {
            StartOffsetInternal = offset;
        }

        if (ReferenceEquals(EndContainerInternal, node) && EndOffsetInternal > offset && EndOffsetInternal <= offset + count)
        {
            EndOffsetInternal = offset;
        }

        if (ReferenceEquals(StartContainerInternal, node) && StartOffsetInternal > offset + count)
        {
            StartOffsetInternal = StartOffsetInternal + dataLength - count;
        }

        if (ReferenceEquals(EndContainerInternal, node) && EndOffsetInternal > offset + count)
        {
            EndOffsetInternal = EndOffsetInternal + dataLength - count;
        }

        Selection?.OnChanged(byMutation: true);
    }

    /// <summary>The live range steps of the "split a Text node" algorithm.</summary>
    internal void OnSplitText(Text node, Text newNode, uint offset, Node parent, int nodeIndex)
    {
        if (ReferenceEquals(StartContainerInternal, node) && StartOffsetInternal > offset)
        {
            StartContainerInternal = newNode;
            StartOffsetInternal -= offset;
        }

        if (ReferenceEquals(EndContainerInternal, node) && EndOffsetInternal > offset)
        {
            EndContainerInternal = newNode;
            EndOffsetInternal -= offset;
        }

        if (ReferenceEquals(StartContainerInternal, parent) && StartOffsetInternal == nodeIndex + 1)
        {
            StartOffsetInternal++;
        }

        if (ReferenceEquals(EndContainerInternal, parent) && EndOffsetInternal == nodeIndex + 1)
        {
            EndOffsetInternal++;
        }

        Selection?.OnChanged(byMutation: true);
    }

    /// <summary>The live range steps of the normalize algorithm for a merged Text node.</summary>
    internal void OnNormalize(Text node, Text currentNode, Node currentNodeParent, int currentNodeIndex, uint length)
    {
        if (ReferenceEquals(StartContainerInternal, currentNode))
        {
            StartOffsetInternal += length;
            StartContainerInternal = node;
        }

        if (ReferenceEquals(EndContainerInternal, currentNode))
        {
            EndOffsetInternal += length;
            EndContainerInternal = node;
        }

        if (ReferenceEquals(StartContainerInternal, currentNodeParent) && StartOffsetInternal == currentNodeIndex)
        {
            StartContainerInternal = node;
            StartOffsetInternal = length;
        }

        if (ReferenceEquals(EndContainerInternal, currentNodeParent) && EndOffsetInternal == currentNodeIndex)
        {
            EndContainerInternal = node;
            EndOffsetInternal = length;
        }

        Selection?.OnChanged(byMutation: true);
    }
}
