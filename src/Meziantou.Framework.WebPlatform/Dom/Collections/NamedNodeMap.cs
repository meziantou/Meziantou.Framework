using System.Collections;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#interface-namednodemap</summary>
/// <seealso href="https://dom.spec.whatwg.org/#namednodemap"/>
[IdlInterface("NamedNodeMap", "https://dom.spec.whatwg.org/#namednodemap")]
public sealed class NamedNodeMap : IReadOnlyList<Attr>, ISupportedPropertyNames
{
    // The names of the attributes of an element that has more attributes are in a set after a few lookups
    private const int MaxScannedAttributeCount = 8;
    private const int LookupCountBeforeNameSet = 3;

    private readonly Element _element;

    // The names of the attributes for a version of the document (see IsSupportedPropertyName)
    private HashSet<string>? _names;
    private Document? _namesDocument;
    private int _namesVersion;
    private int _namesLookupCount;

    internal NamedNodeMap(Element element)
    {
        _element = element;
    }

    /// <summary>Gets the number of attributes in the map.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-length"/>
    [IdlMember("length", "https://dom.spec.whatwg.org/#dom-namednodemap-length")]
    public uint Length => (uint)_element.AttributeCount;

    /// <summary>Gets the number of attributes in the map.</summary>
    [NotInIdl]
    public int Count => _element.AttributeCount;

    /// <summary>Returns the attribute at the given index, or null when the index is out of range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-item"/>
    [IdlMember("item", "https://dom.spec.whatwg.org/#dom-namednodemap-item")]
    public Attr? Item(uint index) => index < (uint)_element.AttributeCount ? _element.GetAttributeNodeAt((int)index) : null;

    /// <summary>Gets the attribute at the given index, or null when the index is out of range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-item"/>
    [IdlMember("item", "https://dom.spec.whatwg.org/#dom-namednodemap-item")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public Attr? this[uint index] => Item(index);

    /// <summary>Gets the attribute at the given index, and throws when the index is out of range.</summary>
    [NotInIdl]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public Attr this[int index] => Item((uint)index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Gets the attribute with the given qualified name, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-getnameditem"/>
    [IdlMember("getNamedItem", "https://dom.spec.whatwg.org/#dom-namednodemap-getnameditem")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public Attr? this[string qualifiedName] => GetNamedItem(qualifiedName);

    /// <summary>Returns the attribute with the given qualified name, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-getnameditem"/>
    [IdlMember("getNamedItem", "https://dom.spec.whatwg.org/#dom-namednodemap-getnameditem")]
    public Attr? GetNamedItem(string qualifiedName) => _element.GetAttributeNode(qualifiedName);

    /// <summary>Returns the attribute with the given namespace and local name, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-getnameditemns"/>
    [IdlMember("getNamedItemNS", "https://dom.spec.whatwg.org/#dom-namednodemap-getnameditemns")]
    public Attr? GetNamedItemNS(string? @namespace, string localName) => _element.GetAttributeNodeNS(@namespace, localName);

    /// <summary>Adds the attribute to the element and returns the attribute it replaced, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-setnameditem"/>
    [IdlMember("setNamedItem", "https://dom.spec.whatwg.org/#dom-namednodemap-setnameditem")]
    public Attr? SetNamedItem(Attr attr) => _element.SetAttributeNodeCore(attr);

    /// <summary>Adds the attribute to the element and returns the attribute it replaced, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-setnameditemns"/>
    [IdlMember("setNamedItemNS", "https://dom.spec.whatwg.org/#dom-namednodemap-setnameditemns")]
    public Attr? SetNamedItemNS(Attr attr) => _element.SetAttributeNodeCore(attr);

    /// <summary>https://dom.spec.whatwg.org/#dom-namednodemap-removenameditem</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-removenameditem"/>
    [IdlMember("removeNamedItem", "https://dom.spec.whatwg.org/#dom-namednodemap-removenameditem")]
    public Attr RemoveNamedItem(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var index = _element.FindAttributeByQualifiedName(qualifiedName);
        if (index < 0)
            throw DomException.NotFound($"There is no attribute named '{qualifiedName}'");

        return _element.RemoveAttributeAt(index, createNode: true)!;
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-namednodemap-removenameditemns</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-namednodemap-removenameditemns"/>
    [IdlMember("removeNamedItemNS", "https://dom.spec.whatwg.org/#dom-namednodemap-removenameditemns")]
    public Attr RemoveNamedItemNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        var index = _element.FindAttribute(@namespace, localName);
        if (index < 0)
            throw DomException.NotFound($"There is no attribute named '{localName}'");

        return _element.RemoveAttributeAt(index, createNode: true)!;
    }

    /// <summary>https://dom.spec.whatwg.org/#ref-for-dfn-supported-property-names%E2%91%A0</summary>
    internal IReadOnlyList<string> GetSupportedPropertyNames()
    {
        var names = new List<string>();
        var uniqueNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < _element.AttributeCount; i++)
        {
            var name = _element.GetAttributeQualifiedName(i);
            if (IsPropertyName(name) && uniqueNames.Add(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// Whether the qualified name of an attribute is a supported property name: the names that contain an uppercase ASCII letter
    /// are not for an HTML element of an HTML document, as <c>getNamedItem()</c> converts its argument to lowercase.
    /// </summary>
    private bool IsPropertyName(string name) => !(_element.IsHtmlNamespace && _element.NodeDocument.IsHtmlDocument && name.AsSpan().ContainsAnyInRange('A', 'Z'));

    bool ISupportedPropertyNames.IsSupportedPropertyName(string name)
    {
        // Each property of the map that is not an index is looked up (e.g. its length, in a loop)
        if (_element.AttributeCount > MaxScannedAttributeCount && GetNames() is { } names)
            return names.Contains(name) && IsPropertyName(name);

        for (var i = 0; i < _element.AttributeCount; i++)
        {
            if (_element.GetAttributeQualifiedName(i) == name)
                return IsPropertyName(name);
        }

        return false;
    }

    /// <summary>Returns the qualified names of the attributes, or null for the first lookups of a version of the document.</summary>
    private HashSet<string>? GetNames()
    {
        var document = _element.NodeDocument;
        if (!ReferenceEquals(document, _namesDocument) || document.DomVersion != _namesVersion)
        {
            _namesDocument = document;
            _namesVersion = document.DomVersion;
            _namesLookupCount = 0;
            _names = null;
        }

        if (_names is null && ++_namesLookupCount > LookupCountBeforeNameSet)
        {
            _names = new HashSet<string>(_element.AttributeCount, StringComparer.Ordinal);
            for (var i = 0; i < _element.AttributeCount; i++)
            {
                _names.Add(_element.GetAttributeQualifiedName(i));
            }
        }

        return _names;
    }

    /// <inheritdoc/>
    [NotInIdl]
    public IEnumerator<Attr> GetEnumerator()
    {
        for (var i = 0; i < _element.AttributeCount; i++)
        {
            yield return _element.GetAttributeNodeAt(i);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
