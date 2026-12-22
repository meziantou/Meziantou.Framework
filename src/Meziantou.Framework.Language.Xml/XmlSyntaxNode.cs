using System.Xml;
using System.Xml.XPath;
using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Xml;

/// <summary>The base of every node in an XML tree.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs" ref:region="XmlSyntaxNode_DescendantNodes" ref:dedent="true">
/// var tree = XmlSyntaxTree.ParseText("&lt;root&gt;&lt;item /&gt;&lt;/root&gt;");
///
/// var kinds = new List&lt;SyntaxKind&gt;();
/// foreach (var node in tree.GetRoot().DescendantNodes())
/// {
///     kinds.Add(node.Kind());
/// }
///
/// Assert.Equal([SyntaxKind.XmlElement, SyntaxKind.XmlElementStartTag, SyntaxKind.XmlEmptyElement, SyntaxKind.XmlElementEndTag], kinds);
/// </code>
/// </example>
public abstract class XmlSyntaxNode : SyntaxNode
{
    private protected XmlSyntaxNode(GreenNode green, SyntaxNode? parent, int position)
        : base(green, parent, position)
    {
    }

    /// <summary>Gets what kind of node this is.</summary>
    public SyntaxKind Kind() => (SyntaxKind)RawKind;

    /// <summary>Gets the node this one is a child of, or <see langword="null"/> when it is the root of its tree.</summary>
    public new XmlSyntaxNode? Parent => (XmlSyntaxNode?)base.Parent;

    /// <summary>Returns an XPath view of the document this node belongs to, positioned on this node.</summary>
    /// <remarks>
    /// The view is of the topmost node above this one when it belongs to no document. A tag is seen as its element, and a node XPath
    /// has no view of, such as the XML declaration, as the closest node above it that has one.
    /// </remarks>
    public virtual XPathNavigator CreateNavigator() => new XmlSyntaxNavigator(this);

    /// <summary>Selects the nodes that match <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public IEnumerable<XPathNavigator> SelectNodes(string xpath) => SelectNodes(xpath, namespaceResolver: null);

    /// <summary>Selects the nodes that match <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public virtual IEnumerable<XPathNavigator> SelectNodes(string xpath, IXmlNamespaceResolver? namespaceResolver)
    {
        ArgumentNullException.ThrowIfNull(xpath);

        return Select(xpath, namespaceResolver);
    }

    /// <summary>Selects the first node that matches <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public XPathNavigator? SelectSingleNode(string xpath) => SelectSingleNode(xpath, namespaceResolver: null);

    /// <summary>Selects the first node that matches <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public XPathNavigator? SelectSingleNode(string xpath, IXmlNamespaceResolver? namespaceResolver) => SelectNodes(xpath, namespaceResolver).FirstOrDefault();

    /// <summary>Selects the syntax nodes behind the nodes that match <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <remarks>
    /// Text and CDATA sections next to each other are a single node to XPath, so each of them is returned. A namespace
    /// node gives the attribute that declares it, once.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public IEnumerable<XmlSyntaxNode> SelectSyntaxNodes(string xpath) => SelectSyntaxNodes(xpath, namespaceResolver: null);

    /// <summary>Selects the syntax nodes behind the nodes that match <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <remarks>
    /// Text and CDATA sections next to each other are a single node to XPath, so each of them is returned. A namespace
    /// node gives the attribute that declares it, once.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public IEnumerable<XmlSyntaxNode> SelectSyntaxNodes(string xpath, IXmlNamespaceResolver? namespaceResolver)
    {
        HashSet<XmlSyntaxNode>? declarations = null;
        foreach (var navigator in SelectNodes(xpath, namespaceResolver))
        {
            foreach (var node in ((XmlSyntaxNavigator)navigator).SyntaxNodes)
            {
                // Every element below a declaration has a namespace node for it
                if (navigator.NodeType == XPathNodeType.Namespace)
                {
                    declarations ??= new(ReferenceEqualityComparer.Instance);
                    if (!declarations.Add(node))
                        continue;
                }

                yield return node;
            }
        }
    }

    /// <summary>Selects the syntax node behind the first node that matches <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public XmlSyntaxNode? SelectSingleSyntaxNode(string xpath) => SelectSingleSyntaxNode(xpath, namespaceResolver: null);

    /// <summary>Selects the syntax node behind the first node that matches <paramref name="xpath"/>, evaluated from this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="xpath"/> is <see langword="null"/>.</exception>
    public XmlSyntaxNode? SelectSingleSyntaxNode(string xpath, IXmlNamespaceResolver? namespaceResolver) => SelectSyntaxNodes(xpath, namespaceResolver).FirstOrDefault();

    /// <summary>Calls the method of <paramref name="visitor"/> that matches this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="visitor"/> is <see langword="null"/>.</exception>
    public abstract void Accept(XmlSyntaxVisitor visitor);

    /// <summary>Calls the method of <paramref name="visitor"/> that matches this node.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="visitor"/> is <see langword="null"/>.</exception>
    public abstract TResult? Accept<TResult>(XmlSyntaxVisitor<TResult> visitor);

    private IEnumerable<XPathNavigator> Select(string xpath, IXmlNamespaceResolver? namespaceResolver)
    {
        var navigator = CreateNavigator();
        var expression = navigator.Compile(xpath);
        if (namespaceResolver is not null)
        {
            expression.SetContext(namespaceResolver);
        }

        var iterator = navigator.Select(expression);
        while (iterator.MoveNext())
        {
            if (iterator.Current is not null)
                yield return iterator.Current.Clone();
        }
    }
}
