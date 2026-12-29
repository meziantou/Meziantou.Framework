using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.XPath;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.XPath;

/// <summary>
/// A read-only <see cref="XPathNavigator"/> over the DOM, mapping the DOM to the XPath 1.0 data model
/// (https://www.w3.org/TR/xpath-10/#data-model): documents and fragments are root nodes, adjacent Text and CDATASection
/// nodes form a single text node, document types are not represented, and xmlns attributes are namespace nodes.
/// </summary>
internal sealed class DomXPathNavigator : XPathNavigator
{
    private static readonly XmlNameTable SharedNameTable = new NameTable();

    // The index of the attribute when the navigator is on the root of the tree of an attribute without owner element: the XPath
    // engine moves from an attribute to its parent without checking the result (the following axis loops on an attribute that
    // has no parent)
    private const int DetachedAttributeRootIndex = -2;

    // The current node; for attributes, the owner element and the index of the attribute
    private Node _node;
    private int _attributeIndex = -1;

    // Namespace nodes: the element and the list of the in-scope namespaces of the element, with the current index
    private List<(string Prefix, string Namespace)>? _namespaces;
    private int _namespaceIndex = -1;

    // Shared with the clones: the engine clones the navigator for each node that it sorts or keeps, so a navigator is small
    private readonly DomXPathNavigatorState _state;

    public DomXPathNavigator(Node node)
        : this(node, stripper: null)
    {
    }

    /// <summary>
    /// Creates a navigator over a tree whose whitespace text nodes are stripped by <paramref name="stripper"/> (https://www.w3.org/TR/xslt-10/#strip),
    /// and whose moves, and the moves of its clones, are counted by <paramref name="counter"/>.
    /// </summary>
    public DomXPathNavigator(Node node, IXPathWhitespaceStripper? stripper, XPathNavigationCounter? counter = null)
    {
        _state = new DomXPathNavigatorState(stripper, counter);
        if (node is Attr { OwnerElement: { } owner } attr)
        {
            _node = owner;
            _attributeIndex = owner.IndexOfAttributeNode(attr);
        }
        else if (node is Text text)
        {
            _node = GetFirstOfTextRun(text);
        }
        else
        {
            _node = node;
        }
    }

    /// <summary>Creates a navigator on a node that is the current node of a navigator with the given state (see <see cref="CurrentNode"/>).</summary>
    public DomXPathNavigator(Node node, DomXPathNavigatorState state)
    {
        _node = node;
        _state = state;
    }

    private DomXPathNavigator(DomXPathNavigator other)
    {
        _node = other._node;
        _attributeIndex = other._attributeIndex;
        _namespaces = other._namespaces;
        _namespaceIndex = other._namespaceIndex;
        _state = other._state;
    }

    private bool IsOnDetachedAttributeRoot => _attributeIndex == DetachedAttributeRootIndex;

    private IXPathWhitespaceStripper? Stripper => _state.Stripper;

    /// <summary>The counter of the moves of this navigator and of its clones, if any: the functions of the expressions check the limits with it.</summary>
    public XPathNavigationCounter? Counter => _state.Counter;

    /// <summary>What this navigator shares with its clones.</summary>
    public DomXPathNavigatorState State => _state;

    /// <summary>The DOM node of the current position (the Attr node for attributes, the first Text node of a text run), or null for namespace nodes.</summary>
    public Node? CurrentNode
    {
        get
        {
            if (_namespaceIndex >= 0 || IsOnDetachedAttributeRoot)
                return null;

            if (_attributeIndex >= 0)
                return ((Element)_node).GetAttributeNodeAt(_attributeIndex);

            return _node;
        }
    }

    public override object? UnderlyingObject => CurrentNode;

    public override XmlNameTable NameTable => SharedNameTable;

    public override XPathNavigator Clone() => new DomXPathNavigator(this);

    public override bool IsSamePosition(XPathNavigator other) =>
        other is DomXPathNavigator navigator && ReferenceEquals(navigator.Stripper, Stripper) && ReferenceEquals(navigator._node, _node) && navigator._attributeIndex == _attributeIndex && navigator._namespaceIndex == _namespaceIndex;

    public override bool MoveTo(XPathNavigator other)
    {
        if (other is not DomXPathNavigator navigator || !ReferenceEquals(navigator.Stripper, Stripper))
            return false;

        _node = navigator._node;
        _attributeIndex = navigator._attributeIndex;
        _namespaces = navigator._namespaces;
        _namespaceIndex = navigator._namespaceIndex;
        return true;
    }

    /// <summary>Moves to a node that is the current node of a navigator with the given state (see <see cref="CurrentNode"/>), or returns false when this navigator has another state.</summary>
    public bool TryMoveToNode(Node node, DomXPathNavigatorState state)
    {
        if (!ReferenceEquals(_state, state))
            return false;

        _node = node;
        _attributeIndex = -1;
        _namespaces = null;
        _namespaceIndex = -1;
        return true;
    }

    private bool IsOnAttribute => _attributeIndex >= 0;

    private bool IsOnNamespace => _namespaceIndex >= 0;

    public override XPathNodeType NodeType
    {
        get
        {
            if (IsOnNamespace)
                return XPathNodeType.Namespace;

            if (IsOnAttribute)
                return XPathNodeType.Attribute;

            if (IsOnDetachedAttributeRoot)
                return XPathNodeType.Root;

            if (_node.IsElement)
                return XPathNodeType.Element;

            // (the DOM node type rather than type tests, which walk the class hierarchy of the elements)
            return _node.NodeType switch
            {
                Node.DocumentNode or Node.DocumentFragmentNode => XPathNodeType.Root,
                Node.TextNode or Node.CDataSectionNode => XPathNodeType.Text,
                Node.CommentNode => XPathNodeType.Comment,
                Node.ProcessingInstructionNode => XPathNodeType.ProcessingInstruction,
                Node.AttributeNode => XPathNodeType.Attribute, // An attribute without owner element
                _ => XPathNodeType.All,
            };
        }
    }

    public override string LocalName
    {
        get
        {
            if (IsOnNamespace)
                return _namespaces![_namespaceIndex].Prefix;

            if (IsOnAttribute)
                return ((Element)_node).GetAttributeLocalName(_attributeIndex);

            if (_node.AsElement is { } element)
                return element.LocalName;

            return _node switch
            {
                ProcessingInstruction pi => pi.Target,
                Attr attr when !IsOnDetachedAttributeRoot => attr.LocalName,
                _ => "",
            };
        }
    }

    public override string Name
    {
        get
        {
            if (IsOnNamespace)
                return _namespaces![_namespaceIndex].Prefix;

            if (IsOnAttribute)
            {
                var element = (Element)_node;
                var prefix = element.GetAttributePrefix(_attributeIndex);
                var localName = element.GetAttributeLocalName(_attributeIndex);
                return prefix is null ? localName : prefix + ":" + localName;
            }

            return _node switch
            {
                Element element => element.Prefix is null ? element.LocalName : element.Prefix + ":" + element.LocalName,
                ProcessingInstruction pi => pi.Target,
                Attr attr when !IsOnDetachedAttributeRoot => attr.Name,
                _ => "",
            };
        }
    }

    public override string NamespaceURI
    {
        get
        {
            if (IsOnNamespace)
                return "";

            if (IsOnAttribute)
                return ((Element)_node).GetAttributeNamespace(_attributeIndex) ?? "";

            if (_node.AsElement is { } element)
                return element.NamespaceUri ?? "";

            return _node switch
            {
                Attr attr when !IsOnDetachedAttributeRoot => attr.NamespaceUri ?? "",
                _ => "",
            };
        }
    }

    public override string Prefix
    {
        get
        {
            if (IsOnNamespace)
                return "";

            if (IsOnAttribute)
                return ((Element)_node).GetAttributePrefix(_attributeIndex) ?? "";

            return _node switch
            {
                Element element => element.Prefix ?? "",
                Attr attr when !IsOnDetachedAttributeRoot => attr.Prefix ?? "",
                _ => "",
            };
        }
    }

    public override string BaseURI => _node.BaseUri;

    public override bool IsEmptyElement => _node is Element && !IsOnAttribute && !IsOnNamespace && _node.FirstChild is null;

    /// <summary>The string-value of the node (https://www.w3.org/TR/xpath-10/#data-model).</summary>
    public override string Value
    {
        get
        {
            // Two node-sets are compared by the values of each pair of nodes, without a move when they are lists of nodes
            Counter?.Count();
            if (IsOnNamespace)
                return _namespaces![_namespaceIndex].Namespace;

            if (IsOnAttribute)
                return ((Element)_node).GetAttributeValue(_attributeIndex);

            switch (_node)
            {
                case Text text:
                {
                    // The string-value of a text node is the data of the whole run of adjacent text nodes
                    if (text.NextSibling is not Text)
                        return text.Data;

                    var builder = new System.Text.StringBuilder();
                    for (Node? node = text; node is Text current; node = node.NextSibling)
                    {
                        Counter?.Count();
                        builder.Append(current.Data);
                    }

                    return builder.ToString();
                }

                case CharacterData characterData:
                    // Comments and processing instructions
                    return characterData.Data;

                case Attr attr when !IsOnDetachedAttributeRoot:
                    // An attribute without owner element
                    return attr.Value;

                default:
                {
                    // The concatenation of the descendant text nodes, in document order
                    var builder = new System.Text.StringBuilder();
                    var isStripped = false;
                    for (var node = _node.FirstChild; node is not null; node = node.GetNextInTreeOrder(_node))
                    {
                        Counter?.Count();
                        if (node is not Text current)
                            continue;

                        // The whole run of adjacent text nodes is stripped, or none of them
                        if (Stripper is not null && current.PreviousSibling is not Text)
                        {
                            isStripped = Stripper.IsStripped(current);
                        }

                        if (!isStripped)
                        {
                            builder.Append(current.Data);
                        }
                    }

                    return builder.ToString();
                }
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Tree navigation
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Whether the current node is represented in the XPath data model: only the node given to the constructor can be out of it.</summary>
    public bool IsInDataModel => IsVisible(_node);

    /// <summary>
    /// Returns whether the node is represented in the XPath data model (doctypes and empty text runs are not). A text node must be
    /// the first of its run.
    /// </summary>
    private bool IsVisible(Node node) => node.IsElement || node is Comment or ProcessingInstruction || (node is Text text && !IsEmptyTextRun(text) && (Stripper is null || !Stripper.IsStripped(text)));

    // (a failed type test walks the class hierarchy of the element)
    private static bool IsText(Node? node) => node is { IsElement: false } and Text;

    private bool IsEmptyTextRun(Text firstOfRun)
    {
        for (Node? node = firstOfRun; node is Text current; node = node.NextSibling)
        {
            Counter?.Count();
            if (current.Length > 0)
                return false;
        }

        return true;
    }

    private static Node GetFirstOfTextRun(Text text)
    {
        Node node = text;
        while (IsText(node.PreviousSibling))
        {
            node = node.PreviousSibling!;
        }

        return node;
    }

    private Node? NextVisibleSibling(Node node) => FirstVisibleSiblingOrSelf(SkipNodeOrTextRun(node));

    /// <summary>Returns the first visible node from a node, which is the first of its run when it is a text node.</summary>
    private Node? FirstVisibleSiblingOrSelf(Node? node)
    {
        while (node is not null && !IsVisible(node))
        {
            node = SkipNodeOrTextRun(node);
        }

        return node;
    }

    /// <summary>Returns the sibling that follows a node, or that follows the whole run of a text node.</summary>
    private Node? SkipNodeOrTextRun(Node node)
    {
        var sibling = node.NextSibling;
        if (IsText(node))
        {
            while (IsText(sibling))
            {
                Counter?.Count();
                sibling = sibling!.NextSibling;
            }
        }

        return sibling;
    }

    private Node? PreviousVisibleSibling(Node node)
    {
        var sibling = node.PreviousSibling;
        while (sibling is not null)
        {
            if (IsText(sibling))
            {
                Counter?.Count();
                var first = (Text)GetFirstOfTextRun((Text)sibling);
                if (IsVisible(first))
                    return first;

                sibling = first.PreviousSibling;
                continue;
            }

            if (IsVisible(sibling))
                return sibling;

            sibling = sibling.PreviousSibling;
        }

        return null;
    }

    private Node? FirstVisibleChild(Node node) => FirstVisibleSiblingOrSelf(node.FirstChild);

    public override bool MoveToFirstChild()
    {
        Counter?.Count();
        if (IsOnAttribute || IsOnNamespace)
            return false;

        var child = FirstVisibleChild(_node);
        if (child is null)
            return false;

        _node = child;
        return true;
    }

    public override bool MoveToNext()
    {
        Counter?.Count();
        if (IsOnAttribute || IsOnNamespace || _node.ParentNode is null || _node is Document or DocumentFragment)
            return false;

        var sibling = NextVisibleSibling(_node);
        if (sibling is null)
            return false;

        _node = sibling;
        return true;
    }

    public override bool MoveToPrevious()
    {
        Counter?.Count();
        if (IsOnAttribute || IsOnNamespace || _node.ParentNode is null || _node is Document or DocumentFragment)
            return false;

        var sibling = PreviousVisibleSibling(_node);
        if (sibling is null)
            return false;

        _node = sibling;
        return true;
    }

    public override bool MoveToParent()
    {
        Counter?.Count();
        if (IsOnAttribute || IsOnNamespace)
        {
            _attributeIndex = -1;
            _namespaceIndex = -1;
            _namespaces = null;
            return true;
        }

        if (_node is Attr && !IsOnDetachedAttributeRoot)
        {
            _attributeIndex = DetachedAttributeRootIndex;
            return true;
        }

        var parent = _node.ParentNode;
        if (parent is null)
            return false;

        _node = parent;
        return true;
    }

    public override void MoveToRoot()
    {
        Counter?.Count();
        _namespaceIndex = -1;
        _namespaces = null;
        _node = _node.GetRoot();
        _attributeIndex = _node is Attr ? DetachedAttributeRootIndex : -1;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Attributes (xmlns attributes are namespace nodes, not attributes)
    // ----------------------------------------------------------------------------------------------------------------

    private static bool IsNamespaceDeclaration(Element element, int index) => ReferenceEquals(element.GetAttributeNamespace(index), Namespaces.Xmlns);

    public override bool MoveToFirstAttribute()
    {
        Counter?.Count();
        if (_node.AsElement is not { } element || IsOnAttribute || IsOnNamespace)
            return false;

        for (var i = 0; i < element.AttributeCount; i++)
        {
            if (!IsNamespaceDeclaration(element, i))
            {
                _attributeIndex = i;
                return true;
            }
        }

        return false;
    }

    public override bool MoveToNextAttribute()
    {
        Counter?.Count();
        if (!IsOnAttribute)
            return false;

        var element = (Element)_node;
        for (var i = _attributeIndex + 1; i < element.AttributeCount; i++)
        {
            if (!IsNamespaceDeclaration(element, i))
            {
                _attributeIndex = i;
                return true;
            }
        }

        return false;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Namespaces
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Returns the in-scope namespaces of an element (prefix "" is the default namespace), excluding "xml".</summary>
    private static List<(string Prefix, string Namespace)> GetInScopeNamespaces(Element element) => GetNamespaces(element, inherited: true);

    /// <summary>
    /// Returns the namespaces that an element binds itself, by its name, its namespace declarations and the prefixes of its
    /// attributes (excluding "xml"), in the order of <see cref="MoveToFirstNamespace"/>: the in-scope namespaces that the
    /// element does not inherit from its parent, and the ones it binds to the same namespace as its parent.
    /// </summary>
    internal static List<(string Prefix, string Namespace)> GetBoundNamespaces(Element element) => GetNamespaces(element, inherited: false);

    private static List<(string Prefix, string Namespace)> GetNamespaces(Element element, bool inherited)
    {
        var result = new List<(string Prefix, string Namespace)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = element; current is not null; current = inherited ? current.ParentElement : null)
        {
            Add(current.Prefix ?? "", current.NamespaceUri);
            for (var i = 0; i < current.AttributeCount; i++)
            {
                var ns = current.GetAttributeNamespace(i);
                if (ReferenceEquals(ns, Namespaces.Xmlns))
                {
                    var prefix = current.GetAttributePrefix(i) is null ? "" : current.GetAttributeLocalName(i);
                    Add(prefix, current.GetAttributeValue(i));
                }
                else if (ns is not null && current.GetAttributePrefix(i) is { } attributePrefix)
                {
                    Add(attributePrefix, ns);
                }
            }
        }

        return result;

        void Add(string prefix, string? ns)
        {
            if (!seen.Add(prefix) || prefix == "xml" || string.IsNullOrEmpty(ns))
                return;

            result.Add((prefix, ns));
        }
    }

    public override bool MoveToFirstNamespace(XPathNamespaceScope namespaceScope)
    {
        Counter?.Count();
        if (_node is not Element element || IsOnAttribute || IsOnNamespace)
            return false;

        var namespaces = GetInScopeNamespaces(element);
        if (namespaceScope == XPathNamespaceScope.All)
        {
            namespaces.Add(("xml", Namespaces.Xml));
        }
        else if (namespaceScope == XPathNamespaceScope.Local && element.ParentElement is { } parent)
        {
            // The namespaces declared by the element: the ones that are not in scope with the same value on the parent
            var inherited = new HashSet<(string Prefix, string Namespace)>(GetInScopeNamespaces(parent));
            namespaces.RemoveAll(inherited.Contains);
        }

        if (namespaces.Count == 0)
            return false;

        _namespaces = namespaces;
        _namespaceIndex = 0;
        return true;
    }

    public override bool MoveToNextNamespace(XPathNamespaceScope namespaceScope)
    {
        Counter?.Count();
        if (!IsOnNamespace || _namespaceIndex + 1 >= _namespaces!.Count)
            return false;

        _namespaceIndex++;
        return true;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Identity, ids and ordering
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The id() function (https://www.w3.org/TR/xpath-10/#function-id): the elements whose ID is the given value.</summary>
    public override bool MoveToId(string id)
    {
        // The elements of the tree scope of the node (its shadow root, or else its document, as in the browsers): the id()
        // of a node of a disconnected tree selects the elements of the document
        Node root = _node.GetRoot() as ShadowRoot ?? (Node)_node.NodeDocument;
        for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
        {
            Counter?.Count();
            if (node is Element element && element.IdValue == id)
            {
                _node = element;
                _attributeIndex = -1;
                _namespaceIndex = -1;
                _namespaces = null;
                return true;
            }
        }

        return false;
    }

    public override XmlNodeOrder ComparePosition(XPathNavigator? nav)
    {
        if (nav is not DomXPathNavigator other)
            return XmlNodeOrder.Unknown;

        if (IsSamePosition(other))
            return XmlNodeOrder.Same;

        if (!ReferenceEquals(_node, other._node))
        {
            // The trees are in an arbitrary but consistent order, so that the union of nodes of different trees keeps them all
            var root = _node.GetRoot();
            var otherRoot = other._node.GetRoot();
            if (!ReferenceEquals(root, otherRoot))
            {
                var hash = RuntimeHelpers.GetHashCode(root);
                var otherHash = RuntimeHelpers.GetHashCode(otherRoot);
                return hash == otherHash ? XmlNodeOrder.Unknown : hash < otherHash ? XmlNodeOrder.Before : XmlNodeOrder.After;
            }

            // An element precedes its attributes and namespaces, which precede its children
            return _state.Order.IsBefore(root, _node, other._node) ? XmlNodeOrder.Before : XmlNodeOrder.After;
        }

        // Same element: the element, then its namespace nodes, then its attributes
        static int Rank(DomXPathNavigator navigator) => navigator.IsOnDetachedAttributeRoot ? -1 : navigator.IsOnNamespace ? 1 + navigator._namespaceIndex : navigator.IsOnAttribute ? 100000 + navigator._attributeIndex : 0;
        return Rank(this) < Rank(other) ? XmlNodeOrder.Before : XmlNodeOrder.After;
    }
}

/// <summary>What the clones of a <see cref="DomXPathNavigator"/> share.</summary>
internal sealed class DomXPathNavigatorState(IXPathWhitespaceStripper? stripper, XPathNavigationCounter? counter)
{
    // The whitespace text nodes removed from the tree by the xsl:strip-space declarations of an XSLT stylesheet, if any
    public IXPathWhitespaceStripper? Stripper { get; } = stripper;

    // Counts the moves, so that the evaluation of a single expression can be stopped (e.g. by the timeout of an XSLT transformation)
    public XPathNavigationCounter? Counter { get; } = counter;

    public DocumentOrder Order { get; } = new();

    public XPathSiblingCounts SiblingCounts => field ??= new();
}

/// <summary>
/// The order of the nodes of a tree, for the <see cref="DomXPathNavigator"/> instances that share it. Comparing two nodes reads
/// their ancestors: the engine sorts the nodes of an expression, and compares each of them many times. In a deep tree, once the
/// comparisons read many more ancestors than the tree has nodes, the nodes are numbered and the next comparisons compare two
/// numbers. The comparisons of a shallow tree are cheaper than the numbering, whatever their number.
/// </summary>
internal sealed class DocumentOrder
{
    // The ancestors that a comparison reads at no cost: reading them is as fast as getting two numbers
    private const int UncountedAncestors = 32;

    // The siblings that are read before getting the position of two siblings
    private const int NextSiblingCount = 8;

    private const int MinVisitedNodes = 1024;

    // The time to number a node, in number of visited ancestors
    private const int NumberingCostPerNode = 8;

    private Dictionary<Node, int>? _indexes;
    private Node? _root;
    private Document? _document;
    private int _treeVersion;
    private long _visitedNodes;
    private long _nextNumbering = MinVisitedNodes;

    // The last ancestor of IsDescendant() when the nodes are numbered, and the first node that follows its descendants
    private Node? _ancestor;
    private Node? _firstAfterDescendants;

    /// <summary>Whether the nodes of the tree are numbered.</summary>
    public bool IsNumbered => _indexes is not null;

    /// <summary>Whether a node is before another node of the same tree (an ancestor is before its descendants).</summary>
    public bool IsBefore(Node root, Node node, Node other)
    {
        // The parent knows the order of its children, whatever its depth and their number
        if (node.ParentNode is { } parent && ReferenceEquals(parent, other.ParentNode))
        {
            // (the engine mostly compares a node with one of the next ones)
            var next = node.NextSibling;
            for (var i = 0; i < NextSiblingCount && next is not null; i++)
            {
                if (ReferenceEquals(next, other))
                    return true;

                next = next.NextSibling;
            }

            return parent.IsChildPreceding(node, other);
        }

        Prepare(root);
        if (_indexes is not null)
            return CompareIndexes(_indexes, node, other);

        _visitedNodes += Math.Max(0, node.GetDepth() + other.GetDepth() - UncountedAncestors);
        return node.IsPreceding(other);
    }

    /// <summary>Whether a node is a descendant of another node of the same tree.</summary>
    public bool IsDescendant(Node root, Node node, Node ancestor)
    {
        Prepare(root);
        if (_indexes is not null)
        {
            // The descendants are the nodes between the ancestor and the first node that follows them
            if (!ReferenceEquals(_ancestor, ancestor))
            {
                _ancestor = ancestor;
                _firstAfterDescendants = ancestor.GetNextInTreeOrderSkippingChildren(root);
            }

            return CompareIndexes(_indexes, ancestor, node) && (_firstAfterDescendants is null || CompareIndexes(_indexes, node, _firstAfterDescendants));
        }

        var visited = 0;
        var current = node.ParentNode;
        while (current is not null && !ReferenceEquals(current, ancestor))
        {
            visited++;
            current = current.ParentNode;
        }

        _visitedNodes += Math.Max(0, visited - UncountedAncestors);
        return current is not null;
    }

    /// <summary>Forgets the numbers when the tree changed, and numbers the nodes after enough comparisons.</summary>
    private void Prepare(Node root)
    {
        if (!ReferenceEquals(_root, root) || !ReferenceEquals(_document, root.NodeDocument) || _treeVersion != root.NodeDocument.TreeVersion)
        {
            _root = root;
            _document = root.NodeDocument;
            _treeVersion = _document.TreeVersion;
            _indexes = null;
            _ancestor = null;
            _firstAfterDescendants = null;
            _visitedNodes = 0;
            _nextNumbering = MinVisitedNodes;
        }

        if (_indexes is null && _visitedNodes >= _nextNumbering)
        {
            NumberNodes(root);
        }
    }

    // The shallow trees are the most common ones: the JIT would optimize the method that they use as if the nodes were never numbered
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CompareIndexes(Dictionary<Node, int> indexes, Node node, Node other) => indexes[node] < indexes[other];

    /// <summary>Numbers the nodes, unless the tree has too many nodes for what the comparisons visited: the numbering is tried again after twice as many.</summary>
    private void NumberNodes(Node root)
    {
        var maxCount = _visitedNodes / NumberingCostPerNode;
        var count = 0;
        for (Node? node = root; node is not null; node = node.GetNextInTreeOrder(root))
        {
            if (++count > maxCount)
            {
                _nextNumbering = _visitedNodes * 2;
                return;
            }
        }

        var indexes = new Dictionary<Node, int>(count, ReferenceEqualityComparer.Instance);
        for (Node? node = root; node is not null; node = node.GetNextInTreeOrder(root))
        {
            indexes.Add(node, indexes.Count);
        }

        _indexes = indexes;
    }
}

/// <summary>
/// Counts the moves of the <see cref="DomXPathNavigator"/> instances that share it, and calls a check every
/// <see cref="Interval"/> moves: the check throws to stop an evaluation that takes too long. The functions that process long
/// strings count their characters, and check the length of the strings that they create.
/// </summary>
/// <param name="check">Called periodically: throws to stop the evaluation.</param>
/// <param name="checkStringLength">Called before a function creates a string, with its length: throws when it is too long.</param>
internal sealed class XPathNavigationCounter(Action check, Action<long> checkStringLength)
{
    public const int Interval = 1024;

    // Processing a character of a string takes less time than a move
    private const int CharactersPerMove = 32;

    private int _remaining = Interval;

    public void Count()
    {
        if (--_remaining <= 0)
        {
            _remaining = Interval;
            check();
        }
    }

    /// <summary>Counts the nodes processed by a function.</summary>
    public void CountMoves(int count)
    {
        _remaining -= count;
        Count();
    }

    /// <summary>Counts the characters processed by a function.</summary>
    public void Count(int characterCount)
    {
        _remaining -= characterCount / CharactersPerMove;
        Count();
    }

    public void CheckStringLength(long length)
    {
        checkStringLength(length);
        Count((int)Math.Min(length, int.MaxValue));
    }
}

/// <summary>Removes whitespace text nodes from the tree of a <see cref="DomXPathNavigator"/> (https://www.w3.org/TR/xslt-10/#strip).</summary>
internal interface IXPathWhitespaceStripper
{
    /// <summary>Whether the run of adjacent text nodes that starts with <paramref name="firstOfRun"/> is removed from the tree.</summary>
    bool IsStripped(Text firstOfRun);
}
