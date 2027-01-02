using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.XPath;
using Green = Meziantou.Framework.Language.Xml.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Xml;

/// <summary>
/// <see cref="XPathNavigator"/> implementation backed directly by <see cref="XmlSyntaxNode"/> instances.
/// </summary>
/// <remarks>
/// <para>
/// It follows the data model of XPath 1.0: a namespace declaration is a namespace node rather than an attribute, text and
/// CDATA sections next to each other are one text node, and neither the XML declaration, the document type declaration nor
/// the whitespace around the root element is a node.
/// </para>
/// <para>
/// The nodes are built once for each tree, on the first query, and never change after that, so moving is a matter of
/// following a link and every navigator of a tree shares them.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs" ref:region="XmlSyntaxNavigator_SelectSingleNode" ref:dedent="true">
/// var document = XmlSyntaxTree.ParseText("&lt;root&gt;&lt;item&gt;value&lt;/item&gt;&lt;/root&gt;").GetRoot();
/// var navigator = new XmlSyntaxNavigator(document);
/// var result = navigator.SelectSingleNode("/root/item");
/// Assert.Equal("value", result?.Value);
/// </code>
/// </example>
internal sealed class XmlSyntaxNavigator : XPathNavigator
{
    private const string XmlNamespaceUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespaceUri = "http://www.w3.org/2000/xmlns/";

    /// <summary>The nodes of each tree a navigator was asked for, by its topmost node.</summary>
    private static readonly ConditionalWeakTable<XmlSyntaxNode, NavigatorTree> Trees = [];

    private readonly NavigatorTree _tree;

    /// <summary>The current node, or the element that has the current namespace node.</summary>
    private NavigatorNode _current;

    /// <summary>The namespace nodes being enumerated, when the current node is one of them.</summary>
    private NavigatorNode[]? _namespaces;
    private XPathNamespaceScope _namespaceScope;
    private int _namespaceIndex;

    /// <summary>Creates a navigator positioned on <paramref name="node"/>, or on the closest ancestor that is a node to XPath.</summary>
    public XmlSyntaxNavigator(XmlSyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var topmost = node;
        while (topmost.Parent is { } parent)
        {
            topmost = parent;
        }

        _tree = Trees.GetValue(topmost, static topmost => new TreeBuilder().Build(topmost));
        _current = _tree.Root;
        if (!ReferenceEquals(node, topmost) || node is not XmlDocumentSyntax)
        {
            MoveToSyntaxNode(node);
        }
    }

    private XmlSyntaxNavigator(XmlSyntaxNavigator other)
    {
        _tree = other._tree;
        _current = other._current;
        _namespaces = other._namespaces;
        _namespaceScope = other._namespaceScope;
        _namespaceIndex = other._namespaceIndex;
    }

    /// <summary>Gets the current node, which can be a namespace node.</summary>
    private NavigatorNode Node => _namespaces is null ? _current : _namespaces[_namespaceIndex];

    public override string BaseURI => string.Empty;
    public override bool IsEmptyElement => Node.Syntax is XmlEmptyElementSyntax;
    public override string LocalName => Node.LocalName;
    public override string Name => Node.Name;
    public override string NamespaceURI => Node.NamespaceUri;
    public override XmlNameTable NameTable => _tree.NameTable;
    public override XPathNodeType NodeType => Node.NodeType;
    public override string Prefix => Node.Prefix;
    public override string Value => GetValue(Node);

    /// <summary>Gets the syntax node this is a view of, which is the first one for a text written in several parts, and the declaration for a namespace.</summary>
    public override object UnderlyingObject => Node.Syntax switch
    {
        XmlSyntaxNode node => node,
        XmlSyntaxNode[] nodes => nodes[0],
        _ => this,
    };

    /// <summary>Gets every syntax node the current node is a view of, in document order.</summary>
    internal XmlSyntaxNode[] SyntaxNodes => Node.Syntax switch
    {
        XmlSyntaxNode node => [node],
        XmlSyntaxNode[] nodes => nodes,
        _ => [],
    };

    public override XPathNavigator Clone() => new XmlSyntaxNavigator(this);

    public override bool IsSamePosition(XPathNavigator other)
    {
        return other is XmlSyntaxNavigator navigator &&
               ReferenceEquals(_current, navigator._current) &&
               ReferenceEquals(Node, navigator.Node);
    }

    public override XmlNodeOrder ComparePosition(XPathNavigator? nav)
    {
        if (nav is not XmlSyntaxNavigator other || !ReferenceEquals(_tree, other._tree))
            return XmlNodeOrder.Unknown;

        // The namespace nodes of an element come after it and before its attributes
        var order = _current.Order.CompareTo(other._current.Order);
        if (order == 0)
        {
            order = (_namespaces is null, other._namespaces is null) switch
            {
                (true, true) => 0,
                (true, false) => -1,
                (false, true) => 1,
                _ => Node.Order.CompareTo(other.Node.Order),
            };
        }

        return order switch
        {
            < 0 => XmlNodeOrder.Before,
            > 0 => XmlNodeOrder.After,
            _ => XmlNodeOrder.Same,
        };
    }

    public override bool MoveTo(XPathNavigator other)
    {
        if (other is not XmlSyntaxNavigator navigator || !ReferenceEquals(_tree, navigator._tree))
            return false;

        _current = navigator._current;
        _namespaces = navigator._namespaces;
        _namespaceScope = navigator._namespaceScope;
        _namespaceIndex = navigator._namespaceIndex;
        return true;
    }

    public override bool MoveToFirstAttribute() => _namespaces is null && MoveToNode(_current.FirstAttribute);

    public override bool MoveToNextAttribute() => _namespaces is null && _current.NodeType == XPathNodeType.Attribute && MoveToNode(_current.NextSibling);

    public override bool MoveToFirstChild() => _namespaces is null && MoveToNode(_current.FirstChild);

    public override bool MoveToFirst() => _namespaces is null && _current.NodeType != XPathNodeType.Attribute && MoveToNode(_current.Parent?.FirstChild);

    public override bool MoveToNext() => _namespaces is null && _current.NodeType != XPathNodeType.Attribute && MoveToNode(_current.NextSibling);

    public override bool MoveToPrevious() => _namespaces is null && MoveToNode(_current.PreviousSibling);

    public override bool MoveToId(string id) => false;

    public override bool MoveToFirstNamespace(XPathNamespaceScope namespaceScope)
    {
        if (_namespaces is not null || _current.NodeType != XPathNodeType.Element)
            return false;

        return MoveToNamespace(_current.GetNamespaces(namespaceScope, _tree.XmlNamespace), namespaceScope, index: 0);
    }

    public override bool MoveToNextNamespace(XPathNamespaceScope namespaceScope)
    {
        if (_namespaces is null)
            return false;

        if (namespaceScope == _namespaceScope)
            return MoveToNamespace(_namespaces, namespaceScope, _namespaceIndex + 1);

        var node = _namespaces[_namespaceIndex];
        var namespaces = _current.GetNamespaces(namespaceScope, _tree.XmlNamespace);
        var index = Array.IndexOf(namespaces, node);
        if (index >= 0)
            return MoveToNamespace(namespaces, namespaceScope, index + 1);

        // An inherited node is after the local ones, and the xml one after all of them
        if (_namespaceScope != XPathNamespaceScope.Local || ReferenceEquals(node, _tree.XmlNamespace))
            return false;

        // Only the local scope has the removed bindings (xmlns=""), after the other declarations: the inherited nodes follow
        return MoveToNamespace(namespaces, namespaceScope, Array.FindIndex(_namespaces, static declaration => declaration.Value.Length == 0));
    }

    public override bool MoveToNamespace(string name)
    {
        if (_namespaces is not null || _current.NodeType != XPathNodeType.Element)
            return false;

        // A binding the element removes (xmlns="") is only in the local scope
        return MoveToNamespace(name, XPathNamespaceScope.All) || MoveToNamespace(name, XPathNamespaceScope.Local);
    }

    private bool MoveToNamespace(string name, XPathNamespaceScope namespaceScope)
    {
        var namespaces = _current.GetNamespaces(namespaceScope, _tree.XmlNamespace);
        var index = Array.FindIndex(namespaces, node => node.LocalName == name);

        return index >= 0 && MoveToNamespace(namespaces, namespaceScope, index);
    }

    private bool MoveToNamespace(NavigatorNode[] namespaces, XPathNamespaceScope namespaceScope, int index)
    {
        if (index >= namespaces.Length)
            return false;

        _namespaces = namespaces;
        _namespaceScope = namespaceScope;
        _namespaceIndex = index;
        return true;
    }

    public override bool MoveToParent()
    {
        if (_namespaces is not null)
        {
            _namespaces = null;
            return true;
        }

        return MoveToNode(_current.Parent);
    }

    public override void MoveToRoot()
    {
        _namespaces = null;
        _current = _tree.Root;
    }

    private bool MoveToNode(NavigatorNode? node)
    {
        if (node is null)
            return false;

        _current = node;
        return true;
    }

    private void MoveToSyntaxNode(XmlSyntaxNode node)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (_tree.Find(current) is not { } found)
                continue;

            _current = found;
            break;
        }

        if (node is not XmlAttributeSyntax || ReferenceEquals(Node.Syntax, node) || !MoveToFirstNamespace(XPathNamespaceScope.Local))
            return;

        // The declaration of a namespace is not an attribute, but one of the namespaces of its element
        do
        {
            if (ReferenceEquals(Node.Syntax, node))
                return;
        }
        while (MoveToNextNamespace(XPathNamespaceScope.Local));

        _ = MoveToParent();
    }

    private static string GetValue(NavigatorNode node)
    {
        if (node.NodeType is not (XPathNodeType.Root or XPathNodeType.Element))
            return node.Value;

        // Elements nest to any depth, so the tree is followed with its links rather than by recursion
        string? single = null;
        StringBuilder? builder = null;
        var current = node;
        while (true)
        {
            if (current.NodeType == XPathNodeType.Text)
            {
                if (single is null)
                {
                    single = current.Value;
                }
                else
                {
                    builder ??= new StringBuilder(single);
                    builder.Append(current.Value);
                }
            }

            if (current.FirstChild is { } child)
            {
                current = child;
                continue;
            }

            while (!ReferenceEquals(current, node) && current.NextSibling is null)
            {
                current = current.Parent!;
            }

            if (ReferenceEquals(current, node))
                return builder?.ToString() ?? single ?? string.Empty;

            current = current.NextSibling!;
        }
    }

    /// <summary>The nodes of one tree, which do not change once they are built.</summary>
    private sealed class NavigatorTree(NavigatorNode root, NavigatorNode xmlNamespace, XmlNameTable nameTable)
    {
        private Dictionary<XmlSyntaxNode, NavigatorNode>? _nodes;

        public NavigatorNode Root { get; } = root;
        public NavigatorNode XmlNamespace { get; } = xmlNamespace;
        public XmlNameTable NameTable { get; } = nameTable;

        /// <summary>Finds the node that is a view of <paramref name="node"/>.</summary>
        public NavigatorNode? Find(XmlSyntaxNode node)
        {
            // Only the queries that start below the root need it. Two threads may build it at once, and get the same content.
            _nodes ??= IndexNodes(Root);

            return _nodes.GetValueOrDefault(node);
        }

        private static Dictionary<XmlSyntaxNode, NavigatorNode> IndexNodes(NavigatorNode root)
        {
            var result = new Dictionary<XmlSyntaxNode, NavigatorNode>(ReferenceEqualityComparer.Instance);
            var current = root;
            while (true)
            {
                Add(result, current);
                for (var attribute = current.FirstAttribute; attribute is not null; attribute = attribute.NextSibling)
                {
                    Add(result, attribute);
                }

                if (current.FirstChild is { } child)
                {
                    current = child;
                    continue;
                }

                while (current is not null && (current.NextSibling is null || current.NodeType == XPathNodeType.Attribute))
                {
                    current = current.Parent;
                }

                if (current is null)
                    return result;

                current = current.NextSibling!;
            }
        }

        private static void Add(Dictionary<XmlSyntaxNode, NavigatorNode> nodes, NavigatorNode node)
        {
            switch (node.Syntax)
            {
                case XmlSyntaxNode syntax:
                    nodes.Add(syntax, node);
                    break;

                case XmlSyntaxNode[] parts:
                    foreach (var part in parts)
                    {
                        nodes.Add(part, node);
                    }

                    break;
            }
        }
    }

    /// <summary>A node as XPath sees it, linked to those around it.</summary>
    private sealed class NavigatorNode
    {
        public required XPathNodeType NodeType { get; init; }
        public string LocalName { get; init; } = string.Empty;
        public string Prefix { get; init; } = string.Empty;
        public string NamespaceUri { get; init; } = string.Empty;
        public string Value { get; init; } = string.Empty;

        /// <summary>Gets the syntax node this is a view of, or an array of them, or <see langword="null"/>.</summary>
        public object? Syntax { get; init; }

        /// <summary>
        /// Gets the position of the node in document order. Those of namespace nodes only compare with each other: they give
        /// the order in which an element lists them, whichever of them it lists.
        /// </summary>
        public int Order { get; set; }

        public NavigatorNode? Parent { get; init; }

        /// <summary>Gets the namespaces in scope of an element, which it shares with its parent when it declares none.</summary>
        public NamespaceScope? Namespaces { get; init; }

        /// <summary>Gets a value indicating whether an element declares the xml namespace, which is in scope whether it is declared or not.</summary>
        public bool DeclaresXmlNamespace { get; init; }

        public NavigatorNode? FirstAttribute { get; set; }
        public NavigatorNode? FirstChild { get; set; }
        public NavigatorNode? NextSibling { get; set; }
        public NavigatorNode? PreviousSibling { get; set; }

        public string Name => Prefix.Length == 0 ? LocalName : Prefix + ":" + LocalName;

        /// <summary>Gets the namespace nodes of an element: those it declares, then those it inherits, then the xml one.</summary>
        public NavigatorNode[] GetNamespaces(XPathNamespaceScope scope, NavigatorNode xmlNamespace)
        {
            if (scope == XPathNamespaceScope.Local)
            {
                var declarations = Namespaces is null || ReferenceEquals(Namespaces, Parent?.Namespaces) ? [] : Namespaces.Declarations;

                return DeclaresXmlNamespace ? [.. declarations, xmlNamespace] : declarations;
            }

            var includesXml = scope == XPathNamespaceScope.All;
            if (Namespaces is null)
                return includesXml ? [xmlNamespace] : [];

            var result = Namespaces.GetInScope();

            return includesXml ? [.. result, xmlNamespace] : result;
        }
    }

    /// <summary>The namespaces an element declares, and through <paramref name="parent"/> those it inherits.</summary>
    private sealed class NamespaceScope(NamespaceScope? parent, NavigatorNode[] declarations)
    {
        /// <summary>Past this many levels the namespaces in scope are computed each time, as keeping them for every level would take quadratic space.</summary>
        private const int MaxCachedLevel = 16;

        private readonly NamespaceScope? _parent = parent;
        private readonly int _level = parent is null ? 0 : parent._level + 1;
        private NavigatorNode[]? _inScope;

        /// <summary>Gets the declarations of the element, those that remove a binding (<c>xmlns=""</c>) last.</summary>
        public NavigatorNode[] Declarations { get; } = declarations;

        /// <summary>Gets the namespaces in scope, without the xml one: the closest declaration of each prefix, unless it removes the binding.</summary>
        public NavigatorNode[] GetInScope()
        {
            if (_inScope is not null)
                return _inScope;

            var prefixes = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<NavigatorNode>();
            for (var scope = this; scope is not null; scope = scope._parent)
            {
                foreach (var declaration in scope.Declarations)
                {
                    if (prefixes.Add(declaration.LocalName) && declaration.Value.Length > 0)
                    {
                        result.Add(declaration);
                    }
                }
            }

            var inScope = result.ToArray();
            if (_level <= MaxCachedLevel)
            {
                _inScope = inScope;
            }

            return inScope;
        }
    }

    /// <summary>Builds the nodes of a tree.</summary>
    private sealed class TreeBuilder
    {
        private readonly SynchronizedNameTable _nameTable = new();

        /// <summary>The namespace each prefix is bound to where the builder is.</summary>
        private readonly Dictionary<string, string> _bindings = new(StringComparer.Ordinal)
        {
            ["xml"] = XmlNamespaceUri,
            ["xmlns"] = XmlnsNamespaceUri,
        };

        private int _order;

        /// <summary>The position of the first namespace node of the last scope. It decreases, as an element lists the closest declarations first.</summary>
        private int _namespaceOrder;

        public NavigatorTree Build(XmlSyntaxNode topmost)
        {
            var root = topmost is XmlAttributeSyntax attribute
                ? CreateAttribute(parent: null, attribute, attribute.Name)
                : BuildDocument(topmost);
            var xmlNamespace = new NavigatorNode { NodeType = XPathNodeType.Namespace, LocalName = AddName("xml"), Value = AddName(XmlNamespaceUri), Order = int.MaxValue };

            return new NavigatorTree(root, xmlNamespace, _nameTable);
        }

        private NavigatorNode BuildDocument(XmlSyntaxNode topmost)
        {
            var document = topmost as XmlDocumentSyntax;
            var root = new NavigatorNode { NodeType = XPathNodeType.Root, Syntax = document, Order = _order++ };
            var frame = new Frame(root, document?.Nodes ?? default, hiddenBindings: null);
            if (document is null)
            {
                switch (topmost)
                {
                    case XmlElementStartTagSyntax startTag:
                        _ = CreateElement(frame, startTag, startTag.Name, startTag.Attributes, content: default);
                        return root;

                    case XmlNodeSyntax node:
                        // The document this node would be the only child of
                        if (AddNode(frame, node) is not { } element)
                        {
                            AddText(frame);
                            return root;
                        }

                        frame = element;
                        break;

                    default:
                        return root;
                }
            }

            // The parser reads elements nested to any depth, so the tree is built with a stack of its own rather than by
            // recursion.
            var pending = new Stack<Frame>();
            while (true)
            {
                if (frame.Index < frame.Content.Count)
                {
                    var node = frame.Content[frame.Index];
                    frame.Index++;
                    if (AddNode(frame, node) is { } element)
                    {
                        pending.Push(frame);
                        frame = element;
                    }

                    continue;
                }

                AddText(frame);
                Unbind(frame);
                if (!pending.TryPop(out frame))
                    return root;
            }
        }

        /// <summary>Adds the view of a node, and returns the content still to read when it is an element.</summary>
        private Frame? AddNode(Frame frame, XmlNodeSyntax node)
        {
            switch (node)
            {
                case XmlElementSyntax element:
                    return CreateElement(frame, element, element.Name, element.Attributes, element.Content);

                case XmlEmptyElementSyntax emptyElement:
                    Unbind(CreateElement(frame, emptyElement, emptyElement.Name, emptyElement.Attributes, content: default));
                    break;

                case XmlTextSyntax text:
                    if (frame.Node.NodeType != XPathNodeType.Root || !IsLayout(text.Text))
                    {
                        AppendText(frame, text, text.Value);
                    }

                    break;

                case XmlCDataSectionSyntax cdataSection:
                    AppendText(frame, cdataSection, Green.CharacterData.NormalizeLineBreaks(cdataSection.Text));
                    break;

                case XmlSkippedTextSyntax skippedText:
                    AppendText(frame, skippedText, skippedText.Text);
                    break;

                case XmlCommentSyntax comment:
                    AddText(frame);
                    AddChild(frame, new NavigatorNode
                    {
                        NodeType = XPathNodeType.Comment,
                        Value = Green.CharacterData.NormalizeLineBreaks(comment.Text),
                        Syntax = comment,
                        Parent = frame.Node,
                        Order = _order++,
                    });
                    break;

                case XmlProcessingInstructionSyntax processingInstruction:
                    AddText(frame);
                    AddChild(frame, new NavigatorNode
                    {
                        NodeType = XPathNodeType.ProcessingInstruction,
                        LocalName = AddName(processingInstruction.Target),
                        Value = Green.CharacterData.NormalizeLineBreaks(processingInstruction.Data ?? string.Empty),
                        Syntax = processingInstruction,
                        Parent = frame.Node,
                        Order = _order++,
                    });
                    break;
            }

            return null;
        }

        /// <summary>Creates the view of an element and of its attributes, whichever kind of tag it is written with.</summary>
        private Frame CreateElement(Frame parent, XmlSyntaxNode element, string name, SyntaxList<XmlAttributeSyntax> attributes, SyntaxList<XmlNodeSyntax> content)
        {
            AddText(parent);

            // A name can use a prefix its own tag declares further on, so the declarations are read first
            List<KeyValuePair<string, string?>>? hiddenBindings = null;
            OrderedDictionary<string, NavigatorNode>? declarations = null;
            var declaresXmlNamespace = false;
            foreach (var attribute in attributes)
            {
                if (!TryGetDeclaredPrefix(attribute.Name, out var declaredPrefix))
                    continue;

                hiddenBindings ??= [];
                hiddenBindings.Add(new(declaredPrefix, _bindings.GetValueOrDefault(declaredPrefix)));
                _bindings[declaredPrefix] = attribute.Value;

                // XPath always has the xml namespace, whether it is declared or not: its node is shared by every element
                if (declaredPrefix is "xml" && attribute.Value is XmlNamespaceUri)
                {
                    declaresXmlNamespace = true;
                }

                if (declaredPrefix is "xml" or "xmlns")
                    continue;

                declarations ??= new(StringComparer.Ordinal);
                declarations[declaredPrefix] = new NavigatorNode { NodeType = XPathNodeType.Namespace, LocalName = AddName(declaredPrefix), Value = AddName(attribute.Value), Syntax = attribute };
            }

            var namespaces = parent.Node.Namespaces;
            if (declarations is not null)
            {
                // Last to first, as System.Xml does: the consumers that copy an element write its namespaces in the opposite order
                NavigatorNode[] scope = [.. declarations.Values.Reverse().OrderBy(declaration => declaration.Value.Length == 0)];
                _namespaceOrder -= scope.Length;
                for (var i = 0; i < scope.Length; i++)
                {
                    scope[i].Order = _namespaceOrder + i;
                }

                namespaces = new NamespaceScope(namespaces, scope);
            }

            var (prefix, localName) = SplitName(name);
            var node = new NavigatorNode
            {
                NodeType = XPathNodeType.Element,
                LocalName = AddName(localName),
                Prefix = AddName(prefix),
                NamespaceUri = AddName(_bindings.GetValueOrDefault(prefix, string.Empty)),
                Syntax = element,
                Parent = parent.Node,
                Namespaces = namespaces,
                DeclaresXmlNamespace = declaresXmlNamespace,
                Order = _order++,
            };
            AddChild(parent, node);

            NavigatorNode? previous = null;
            foreach (var attribute in attributes)
            {
                if (TryGetDeclaredPrefix(attribute.Name, out _))
                    continue;

                var attributeNode = CreateAttribute(node, attribute, attribute.Name);
                if (previous is null)
                {
                    node.FirstAttribute = attributeNode;
                }
                else
                {
                    previous.NextSibling = attributeNode;
                }

                previous = attributeNode;
            }

            return new Frame(node, content, hiddenBindings);
        }

        private NavigatorNode CreateAttribute(NavigatorNode? parent, XmlAttributeSyntax attribute, string name)
        {
            var (prefix, localName) = SplitName(name);

            // The default namespace does not apply to attributes
            var namespaceUri = prefix.Length > 0 ? _bindings.GetValueOrDefault(prefix, string.Empty) : name is "xmlns" ? XmlnsNamespaceUri : string.Empty;

            return new NavigatorNode
            {
                NodeType = XPathNodeType.Attribute,
                LocalName = AddName(localName),
                Prefix = AddName(prefix),
                NamespaceUri = AddName(namespaceUri),
                Value = attribute.Value,
                Syntax = attribute,
                Parent = parent,
                Order = _order++,
            };
        }

        private static void AppendText(Frame frame, XmlSyntaxNode node, string value)
        {
            frame.Text ??= [];
            frame.Text.Add((node, value));
        }

        /// <summary>Adds the text read since the last node: whatever it is written with, it is a single node, and there is none for an empty text.</summary>
        private void AddText(Frame frame)
        {
            var text = frame.Text;
            if (text is null)
                return;

            var value = text.Count == 1 ? text[0].Value : string.Concat(text.Select(part => part.Value));
            if (value.Length > 0)
            {
                AddChild(frame, new NavigatorNode
                {
                    NodeType = XPathNodeType.Text,
                    Value = value,
                    Syntax = text.Count == 1 ? text[0].Node : text.Select(part => part.Node).ToArray(),
                    Parent = frame.Node,
                    Order = _order++,
                });
            }

            frame.Text = null;
        }

        private static void AddChild(Frame frame, NavigatorNode child)
        {
            if (frame.LastChild is null)
            {
                frame.Node.FirstChild = child;
            }
            else
            {
                frame.LastChild.NextSibling = child;
                child.PreviousSibling = frame.LastChild;
            }

            frame.LastChild = child;
        }

        /// <summary>Restores the bindings an element hid, last to first as it can declare the same prefix twice.</summary>
        private void Unbind(Frame frame)
        {
            if (frame.HiddenBindings is not { } hiddenBindings)
                return;

            for (var i = hiddenBindings.Count - 1; i >= 0; i--)
            {
                var (prefix, namespaceUri) = hiddenBindings[i];
                if (namespaceUri is null)
                {
                    _bindings.Remove(prefix);
                }
                else
                {
                    _bindings[prefix] = namespaceUri;
                }
            }
        }

        /// <summary>Atomizes a name: the consumers of a navigator compare the names of its table by reference.</summary>
        private string AddName(string value) => value.Length == 0 ? string.Empty : _nameTable.Add(value);

        private static bool IsLayout(string text) => !text.AsSpan().ContainsAnyExcept(" \t\r\n\uFEFF");

        private static bool TryGetDeclaredPrefix(string name, out string prefix)
        {
            const string Prefix = "xmlns:";
            if (name is "xmlns")
            {
                prefix = string.Empty;
                return true;
            }

            if (name.Length > Prefix.Length && name.StartsWith(Prefix, StringComparison.Ordinal))
            {
                prefix = name[Prefix.Length..];
                return true;
            }

            prefix = string.Empty;
            return false;
        }

        private static (string Prefix, string LocalName) SplitName(string name)
        {
            var separator = name.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || separator >= name.Length - 1)
                return (string.Empty, name);

            return (name[..separator], name[(separator + 1)..]);
        }

        /// <summary>A node whose content is being read.</summary>
        private sealed class Frame(NavigatorNode node, SyntaxList<XmlNodeSyntax> content, List<KeyValuePair<string, string?>>? hiddenBindings)
        {
            public NavigatorNode Node { get; } = node;
            public SyntaxList<XmlNodeSyntax> Content { get; } = content;
            public List<KeyValuePair<string, string?>>? HiddenBindings { get; } = hiddenBindings;
            public int Index { get; set; }
            public NavigatorNode? LastChild { get; set; }

            /// <summary>Gets the text read since the last child.</summary>
            public List<(XmlSyntaxNode Node, string Value)>? Text { get; set; }
        }
    }

    /// <summary>A name table the navigators of a tree can share: anyone can add a name to it, from any thread.</summary>
    private sealed class SynchronizedNameTable : XmlNameTable
    {
        private readonly NameTable _nameTable = new();
        private readonly Lock _lock = new();

        public override string Add(char[] array, int offset, int length)
        {
            lock (_lock)
            {
                return _nameTable.Add(array, offset, length);
            }
        }

        public override string Add(string array)
        {
            lock (_lock)
            {
                return _nameTable.Add(array);
            }
        }

        public override string? Get(char[] array, int offset, int length)
        {
            lock (_lock)
            {
                return _nameTable.Get(array, offset, length);
            }
        }

        public override string? Get(string array)
        {
            lock (_lock)
            {
                return _nameTable.Get(array);
            }
        }
    }
}
