using System.Text;
using System.Xml.XPath;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.XPath;

namespace Meziantou.Framework.WebPlatform.Xslt;

/// <summary>
/// Builds a result tree, or a result tree fragment (https://www.w3.org/TR/xslt-10/#section-Creating-the-Result-Tree), in a
/// <see cref="DocumentFragment"/>. The errors of XSLT that can be recovered from are recovered from: an attribute added after
/// the children of an element, or to no element, is ignored.
/// </summary>
internal sealed class XsltResultBuilder
{
    private readonly XsltExecution _execution;
    private readonly Document _document;
    private readonly DocumentFragment _root;
    private readonly StringBuilder _pendingText = new();
    private Node _current;

    // Whether the current element has no child yet, so that attributes can be added to it
    private bool _elementOpen;

    // The namespaces in scope of the current element by prefix ("" for the default namespace), as Node.LookupNamespaceUri
    // returns them, with the element that binds them: the namespace nodes of an element copied under many namespace
    // declarations are looked up without walking the declarations of its ancestors, which would take a quadratic time for
    // each element
    private readonly Dictionary<string, NamespaceBinding> _namespacesInScope = new(StringComparer.Ordinal);

    // The bindings of _namespacesInScope that the open elements replaced, restored when they end, and for each open element,
    // the number of the bindings replaced before it
    private readonly List<(string Prefix, NamespaceBinding? Previous)> _replacedNamespaces = [];
    private readonly Stack<int> _namespaceScopes = new();

    public XsltResultBuilder(XsltExecution execution, DocumentFragment root)
    {
        _execution = execution;
        _document = root.NodeDocument;
        _root = root;
        _current = root;
    }

    public DocumentFragment Finish()
    {
        FlushText();
        return _root;
    }

    public void StartElement(string? ns, string? prefix, string localName)
    {
        FlushText();
        if (string.IsNullOrEmpty(ns) || ns == Namespaces.Xmlns)
        {
            ns = null;
            prefix = null;
        }
        else if (prefix is "xmlns" || (prefix is "xml" && ns != Namespaces.Xml) || (prefix is not "xml" && ns == Namespaces.Xml) || (prefix is not null && !XsltValues.IsNCName(prefix)))
        {
            prefix = ns == Namespaces.Xml ? "xml" : null;
        }

        _execution.CountOutputNode();
        var element = Html.ElementFactory.CreateElement(_document, localName, ns, prefix, isValue: null, synchronousCustomElements: false);
        _current.AppendNode(element);
        _current = element;
        _elementOpen = true;
        _namespaceScopes.Push(_replacedNamespaces.Count);
        if (element.NamespaceUri is { } elementNamespace)
        {
            BindNamespace(element.Prefix ?? "", elementNamespace, element);
        }
    }

    public void EndElement()
    {
        FlushText();
        _current = _current.ParentNode ?? _root;
        _elementOpen = false;
        if (_namespaceScopes.TryPop(out var count))
        {
            for (var i = _replacedNamespaces.Count - 1; i >= count; i--)
            {
                var (prefix, previous) = _replacedNamespaces[i];
                if (previous is { } binding)
                {
                    _namespacesInScope[prefix] = binding;
                }
                else
                {
                    _namespacesInScope.Remove(prefix);
                }
            }

            _replacedNamespaces.RemoveRange(count, _replacedNamespaces.Count - count);
        }
    }

    private void BindNamespace(string prefix, string ns, Element element)
    {
        _replacedNamespaces.Add((prefix, _namespacesInScope.TryGetValue(prefix, out var previous) ? previous : null));
        _namespacesInScope[prefix] = new NamespaceBinding(ns, element);
    }

    /// <summary>
    /// The namespace bound to a prefix (not "xml" or "xmlns") in the scope of the current element, like
    /// <see cref="Node.LookupNamespaceUri(string?)"/>.
    /// </summary>
    private string? LookupNamespace(string? prefix) => _namespacesInScope.TryGetValue(prefix ?? "", out var binding) ? binding.Namespace : null;

    public void Attribute(string? ns, string? prefix, string localName, string value)
    {
        if (!_elementOpen || _current is not Element element || !XsltValues.IsNCName(localName))
            return;

        if (string.IsNullOrEmpty(ns))
        {
            ns = null;
            prefix = null;
            if (localName == "xmlns")
                return;
        }
        else if (ns == Namespaces.Xmlns)
        {
            return;
        }
        else if (ns == Namespaces.Xml)
        {
            prefix = "xml";
        }
        else if (prefix is null or "xml" or "xmlns" || !XsltValues.IsNCName(prefix) || (LookupNamespace(prefix) is { } bound && bound != ns))
        {
            prefix = element.LookupPrefix(ns) ?? CreatePrefix(ns);
        }

        _execution.CountOutputNode();
        _execution.CountCharacters(value.Length);
        try
        {
            element.SetAttributeNS(ns, prefix is null ? localName : prefix + ":" + localName, value);
        }
        catch (DomException)
        {
            // A name that the DOM does not allow: the attribute is ignored
        }
    }

    /// <summary>A prefix for a namespace that is not bound in the scope of the element.</summary>
    private string CreatePrefix(string ns)
    {
        for (var i = 0; ; i++)
        {
            var prefix = "ns" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var bound = LookupNamespace(prefix);
            if (bound is null || bound == ns)
                return prefix;
        }
    }

    /// <summary>
    /// Adds a namespace node to the element being created: a namespace declaration attribute, unless the namespace is already
    /// in scope with this prefix.
    /// </summary>
    public void NamespaceNode(string prefix, string uri)
    {
        if (!_elementOpen || _current is not Element element || uri.Length == 0 || prefix is "xml" or "xmlns" || uri == Namespaces.Xml || uri == Namespaces.Xmlns)
            return;

        if (prefix.Length > 0 && !XsltValues.IsNCName(prefix))
            return;

        if (LookupNamespace(prefix) == uri)
            return;

        // The name of the element has the prefix: its namespace wins
        if ((element.Prefix ?? "") == prefix)
            return;

        _execution.CountOutputNode();
        try
        {
            var qualifiedName = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
            if (_namespacesInScope.TryGetValue(prefix, out var binding) && binding.Element == element)
            {
                // The element already declares the prefix
                element.SetAttributeNS(Namespaces.Xmlns, qualifiedName, uri);
            }
            else
            {
                // The element does not declare the prefix: the declaration is appended without searching the attributes of the
                // element, which would take a quadratic time for an element with many namespace nodes
                var (_, attributePrefix, localName) = XmlNames.ValidateAndExtract(Namespaces.Xmlns, qualifiedName, isElement: false);
                element.AppendAttribute(localName, Namespaces.Xmlns, attributePrefix, uri);
            }

            BindNamespace(prefix, uri, element);
        }
        catch (DomException)
        {
            // A name that the DOM does not allow: the namespace node is ignored
        }
    }

    public void Text(string text)
    {
        if (text.Length == 0)
            return;

        _execution.CountCharacters(text.Length);
        _elementOpen = false;
        _pendingText.Append(text);
    }

    public void Comment(string text)
    {
        FlushText();
        _elementOpen = false;

        // A comment cannot contain "--" or end with "-" (https://www.w3.org/TR/xslt-10/#section-Creating-Comments)
        var data = text.Replace("--", "- -", StringComparison.Ordinal).Replace("--", "- -", StringComparison.Ordinal);
        if (data.Length > 0 && data[^1] == '-')
        {
            data += " ";
        }

        _execution.CountOutputNode();
        _execution.CountCharacters(data.Length);
        _current.AppendNode(new Comment(_document, data));
    }

    public void ProcessingInstruction(string target, string data)
    {
        FlushText();
        _elementOpen = false;

        // The data cannot contain "?>" (https://www.w3.org/TR/xslt-10/#section-Creating-Processing-Instructions)
        data = data.Replace("?>", "? >", StringComparison.Ordinal);
        _execution.CountOutputNode();
        _execution.CountCharacters(data.Length);
        _current.AppendNode(new ProcessingInstruction(_document, target, data, validate: false));
    }

    /// <summary>
    /// Copies a node (https://www.w3.org/TR/xslt-10/#copying): with <paramref name="deep"/>, the node with its attributes and
    /// its descendants (xsl:copy-of); otherwise the node and its namespace nodes, and an element is left open (xsl:copy).
    /// </summary>
    public void CopyNode(XPathNavigator node, bool deep)
    {
        switch (node.NodeType)
        {
            case XPathNodeType.Root:
                if (deep)
                {
                    CopyChildren(node);
                }

                break;

            case XPathNodeType.Element:
                StartCopiedElement(node);
                if (deep)
                {
                    CopyAttributes(node);
                    CopyChildren(node);
                    EndElement();
                }

                break;

            case XPathNodeType.Attribute:
                Attribute(node.NamespaceURI, node.Prefix.Length == 0 ? null : node.Prefix, node.LocalName, node.Value);
                break;

            case XPathNodeType.Text or XPathNodeType.Whitespace or XPathNodeType.SignificantWhitespace:
                Text(node.Value);
                break;

            case XPathNodeType.Comment:
                Comment(node.Value);
                break;

            case XPathNodeType.ProcessingInstruction:
                ProcessingInstruction(node.LocalName, node.Value);
                break;

            case XPathNodeType.Namespace:
                NamespaceNode(node.LocalName, node.Value);
                break;
        }
    }

    /// <param name="node">The element to copy.</param>
    /// <param name="parentCopied">
    /// Whether the parent of the element is an element that this deep copy copied with its namespace nodes, and the element
    /// is copied in this copy: the namespaces that the element inherits from its parent are then in scope with the same value
    /// in the result, or are not copied for the parent either, so only the namespaces that the element binds itself are added,
    /// as libxslt does. The namespaces in scope of an element under many namespace declarations are not all visited again.
    /// </param>
    private void StartCopiedElement(XPathNavigator node, bool parentCopied = false)
    {
        StartElement(node.NamespaceURI, node.Prefix.Length == 0 ? null : node.Prefix, node.LocalName);
        if (parentCopied && node is DomXPathNavigator { CurrentNode: Element element })
        {
            foreach (var (prefix, uri) in DomXPathNavigator.GetBoundNamespaces(element))
            {
                NamespaceNode(prefix, uri);
            }

            return;
        }

        var ns = node.Clone();
        if (ns.MoveToFirstNamespace(XPathNamespaceScope.ExcludeXml))
        {
            do
            {
                NamespaceNode(ns.LocalName, ns.Value);
            }
            while (ns.MoveToNextNamespace(XPathNamespaceScope.ExcludeXml));
        }
    }

    private void CopyAttributes(XPathNavigator node)
    {
        var attribute = node.Clone();
        if (attribute.MoveToFirstAttribute())
        {
            do
            {
                Attribute(attribute.NamespaceURI, attribute.Prefix.Length == 0 ? null : attribute.Prefix, attribute.LocalName, attribute.Value);
            }
            while (attribute.MoveToNextAttribute());
        }
    }

    /// <summary>Copies the descendants of a node, without recursion (the trees can be deep).</summary>
    private void CopyChildren(XPathNavigator parent)
    {
        var node = parent.Clone();
        if (!node.MoveToFirstChild())
            return;

        // The children of the root node are copied with all their namespaces in scope, and so are the children of an element
        // that CopyNode copied before, with its namespace nodes
        var parentIsElement = parent.NodeType == XPathNodeType.Element;
        var depth = 0;
        while (true)
        {
            _execution.CheckLimits();
            if (node.NodeType == XPathNodeType.Element)
            {
                StartCopiedElement(node, parentCopied: parentIsElement || depth > 0);
                CopyAttributes(node);
                if (node.MoveToFirstChild())
                {
                    depth++;
                    continue;
                }

                EndElement();
            }
            else
            {
                CopyNode(node, deep: true);
            }

            while (!node.MoveToNext())
            {
                if (!node.MoveToParent() || node.IsSamePosition(parent))
                    return;

                depth--;
                EndElement();
            }
        }
    }

    private void FlushText()
    {
        if (_pendingText.Length == 0)
            return;

        _execution.CountOutputNode();
        _current.AppendNode(new Text(_document, _pendingText.ToString()));
        _pendingText.Clear();
    }

    private readonly record struct NamespaceBinding(string Namespace, Element Element);
}
