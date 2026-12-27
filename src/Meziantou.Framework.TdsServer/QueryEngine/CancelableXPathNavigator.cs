using System.Xml;
using System.Xml.XPath;

namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>
/// Reads an XML document through another navigator, and stops when the query is canceled. The evaluation of an XPath
/// expression has no cancellation token, but it moves a navigator at each step.
/// </summary>
internal sealed class CancelableXPathNavigator(XPathNavigator navigator, CancellationToken cancellationToken) : XPathNavigator
{
    public override string BaseURI => navigator.BaseURI;

    public override bool HasAttributes => navigator.HasAttributes;

    public override bool HasChildren => navigator.HasChildren;

    public override bool IsEmptyElement => navigator.IsEmptyElement;

    public override string LocalName => navigator.LocalName;

    public override string Name => navigator.Name;

    public override XmlNameTable NameTable => navigator.NameTable;

    public override string NamespaceURI => navigator.NamespaceURI;

    public override XPathNodeType NodeType => navigator.NodeType;

    public override string Prefix => navigator.Prefix;

    public override object? UnderlyingObject => navigator.UnderlyingObject;

    public override string Value => navigator.Value;

    public override string XmlLang => navigator.XmlLang;

    public override XPathNavigator Clone()
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new CancelableXPathNavigator(navigator.Clone(), cancellationToken);
    }

    public override string GetAttribute(string localName, string namespaceURI) => navigator.GetAttribute(localName, namespaceURI);

    public override string GetNamespace(string name) => navigator.GetNamespace(name);

    public override string? LookupNamespace(string prefix) => navigator.LookupNamespace(prefix);

    public override string? LookupPrefix(string namespaceURI) => navigator.LookupPrefix(namespaceURI);

    public override bool IsSamePosition(XPathNavigator other) => navigator.IsSamePosition(Unwrap(other));

    public override bool MoveTo(XPathNavigator other)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return navigator.MoveTo(Unwrap(other));
    }

    public override bool MoveToAttribute(string localName, string namespaceURI) => navigator.MoveToAttribute(localName, namespaceURI);

    public override bool MoveToFirstAttribute() => navigator.MoveToFirstAttribute();

    public override bool MoveToFirstChild()
    {
        cancellationToken.ThrowIfCancellationRequested();
        return navigator.MoveToFirstChild();
    }

    public override bool MoveToFirstNamespace(XPathNamespaceScope namespaceScope) => navigator.MoveToFirstNamespace(namespaceScope);

    public override bool MoveToId(string id) => navigator.MoveToId(id);

    public override bool MoveToNext()
    {
        cancellationToken.ThrowIfCancellationRequested();
        return navigator.MoveToNext();
    }

    public override bool MoveToNextAttribute() => navigator.MoveToNextAttribute();

    public override bool MoveToNextNamespace(XPathNamespaceScope namespaceScope) => navigator.MoveToNextNamespace(namespaceScope);

    public override bool MoveToParent()
    {
        cancellationToken.ThrowIfCancellationRequested();
        return navigator.MoveToParent();
    }

    public override bool MoveToPrevious()
    {
        cancellationToken.ThrowIfCancellationRequested();
        return navigator.MoveToPrevious();
    }

    public override void WriteSubtree(XmlWriter writer) => navigator.WriteSubtree(writer);

    private static XPathNavigator Unwrap(XPathNavigator other) => other is CancelableXPathNavigator cancelable ? cancelable.InnerNavigator : other;

    private XPathNavigator InnerNavigator => navigator;
}
