using System.Collections;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#interface-htmlcollection</summary>
/// <seealso href="https://dom.spec.whatwg.org/#htmlcollection"/>
[IdlInterface("HTMLCollection", "https://dom.spec.whatwg.org/#htmlcollection")]
public class HtmlCollection : IReadOnlyList<Element>, ISupportedPropertyNames
{
    private readonly Node _root;
    private readonly Func<Element, bool> _filter;
    private readonly bool _childrenOnly;
    private readonly bool _structural;
    private List<Element>? _cache;
    private Document? _cacheDocument;
    private int _cacheVersion = -1;
    private DocumentMode _cacheMode;

    // The first element of each supported property name, for a version of the elements and of their id and name attributes
    // (see GetNamedItems)
    private Dictionary<string, Element>? _namedItems;
    private Document? _namedItemsDocument;
    private int _namedItemsVersion = -1;
    private int _namedItemsAttributeVersion = -1;
    private Document? _namedLookupDocument;
    private int _namedLookupVersion = -1;
    private int _namedLookupAttributeVersion = -1;
    private int _namedLookupCount;

    private readonly Action<List<Element>>? _populate;

    /// <param name="root">The root of the collection.</param>
    /// <param name="filter">Selects the elements of the collection.</param>
    /// <param name="childrenOnly">Whether the elements are the children of the root, else its descendants.</param>
    /// <param name="structural">
    /// Whether the filter only depends on the names of the elements, which never change: the collection is then only
    /// recomputed when nodes are inserted or removed, not when an attribute or a text changes.
    /// </param>
    internal HtmlCollection(Node root, Func<Element, bool> filter, bool childrenOnly = false, bool structural = false)
    {
        _root = root;
        _filter = filter;
        _childrenOnly = childrenOnly;
        _structural = structural;
    }

    /// <summary>Creates a collection whose elements are computed by <paramref name="populate"/> (e.g. the rows of a table).</summary>
    internal HtmlCollection(Node root, Action<List<Element>> populate)
    {
        _root = root;
        _filter = static _ => true;
        _populate = populate;
    }

    /// <summary>The elements of the collection, recomputed when the tree changed.</summary>
    private protected List<Element> Elements
    {
        get
        {
            var document = _root.NodeDocument;
            var version = !_structural || _populate is not null ? document.DomVersion : _childrenOnly ? _root.ChildrenVersion : document.TreeVersion;
            if (_cache is not null && _cacheVersion == version && ReferenceEquals(_cacheDocument, document) && _cacheMode == document.Mode)
                return _cache;

            var result = _cache ?? [];
            result.Clear();
            if (_populate is not null)
            {
                _populate(result);
            }
            else if (_childrenOnly)
            {
                for (var node = _root.FirstChild; node is not null; node = node.NextSibling)
                {
                    if (node.AsElement is { } element && _filter(element))
                    {
                        result.Add(element);
                    }
                }
            }
            else
            {
                for (var node = _root.FirstChild; node is not null; node = node.GetNextInTreeOrder(_root))
                {
                    if (node.AsElement is { } element && _filter(element))
                    {
                        result.Add(element);
                    }
                }
            }

            _cache = result;
            _cacheDocument = document;
            _cacheVersion = version;
            _cacheMode = document.Mode;
            return result;
        }
    }

    /// <summary>Returns the list of the current elements of the collection. The list is reused when the tree changes.</summary>
    internal IReadOnlyList<Element> GetCurrentElements() => Elements;

    /// <summary>Gets the number of elements in the collection.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-htmlcollection-length"/>
    [IdlMember("length", "https://dom.spec.whatwg.org/#dom-htmlcollection-length")]
    public uint Length => (uint)Elements.Count;

    /// <summary>Gets the number of elements in the collection.</summary>
    [NotInIdl]
    public int Count => Elements.Count;

    /// <summary>Returns the element at the given index, or null when the index is out of range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-htmlcollection-item"/>
    [IdlMember("item", "https://dom.spec.whatwg.org/#dom-htmlcollection-item")]
    public Element? Item(uint index)
    {
        var elements = Elements;
        return index < (uint)elements.Count ? elements[(int)index] : null;
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-htmlcollection-nameditem-key</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-htmlcollection-nameditem"/>
    [IdlMember("namedItem", "https://dom.spec.whatwg.org/#dom-htmlcollection-nameditem")]
    public virtual Element? NamedItem(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length == 0)
            return null;

        if (GetNamedItems() is { } namedItems)
            return namedItems.GetValueOrDefault(key);

        foreach (var element in Elements)
        {
            if (element.IdValue == key || (element.IsHtmlNamespace && element.GetAttributeValue("name") == key))
                return element;
        }

        return null;
    }

    /// <summary>Gets the element at the given index, or null when the index is out of range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-htmlcollection-item"/>
    [IdlMember("item", "https://dom.spec.whatwg.org/#dom-htmlcollection-item")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public Element? this[uint index] => Item(index);

    /// <summary>Gets the element at the given index.</summary>
    [NotInIdl]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public Element this[int index] => Elements[index];

    /// <summary>Gets the first element with the given <c>id</c> or <c>name</c>, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-htmlcollection-nameditem"/>
    [IdlMember("namedItem", "https://dom.spec.whatwg.org/#dom-htmlcollection-nameditem")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public Element? this[string name] => NamedItem(name);

    /// <summary>https://dom.spec.whatwg.org/#ref-for-dfn-supported-property-names</summary>
    internal IReadOnlyList<string> GetSupportedPropertyNames()
    {
        var result = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in Elements)
        {
            if (element.IdValue is { } id && names.Add(id))
            {
                result.Add(id);
            }

            if (element.IsHtmlNamespace && element.GetAttributeValue("name") is { Length: > 0 } name && names.Add(name))
            {
                result.Add(name);
            }
        }

        return result;
    }

    bool ISupportedPropertyNames.IsSupportedPropertyName(string name)
    {
        if (GetNamedItems() is { } namedItems)
            return namedItems.ContainsKey(name);

        foreach (var element in Elements)
        {
            if (element.IdValue == name || (name.Length > 0 && element.IsHtmlNamespace && element.GetAttributeValue("name") == name))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the first element of each supported property name (its id, or its name for an HTML element), or null for the
    /// first lookups of a version of the elements and of their id and name attributes: a named property lookup scans the
    /// elements, and each property of the collection that is not an index is one (e.g. its length, in a loop). The map is
    /// built by a later lookup of the same version, so the code that changes the elements or their names between a few
    /// lookups (a named property read is two: whether the name is supported, then the element) keeps scanning instead of
    /// building the map each time. The other changes of the document (e.g. the other attributes) keep the map.
    /// </summary>
    private Dictionary<string, Element>? GetNamedItems()
    {
        var elements = Elements;
        var document = _root.NodeDocument;
        var version = _cacheVersion;
        var attributeVersion = document.IdOrNameAttributeVersion;
        if (_namedItems is not null && _namedItemsVersion == version && _namedItemsAttributeVersion == attributeVersion && ReferenceEquals(_namedItemsDocument, document))
            return _namedItems;

        if (_namedLookupVersion != version || _namedLookupAttributeVersion != attributeVersion || !ReferenceEquals(_namedLookupDocument, document))
        {
            _namedLookupVersion = version;
            _namedLookupAttributeVersion = attributeVersion;
            _namedLookupDocument = document;
            _namedLookupCount = 0;
        }

        if (++_namedLookupCount <= 3)
            return null;

        var namedItems = _namedItems ?? new Dictionary<string, Element>(StringComparer.Ordinal);
        namedItems.Clear();
        foreach (var element in elements)
        {
            if (element.IdValue is { } id)
            {
                namedItems.TryAdd(id, element);
            }

            if (element.IsHtmlNamespace && element.GetAttributeValue("name") is { Length: > 0 } name)
            {
                namedItems.TryAdd(name, element);
            }
        }

        _namedItems = namedItems;
        _namedItemsDocument = document;
        _namedItemsVersion = version;
        _namedItemsAttributeVersion = attributeVersion;
        return namedItems;
    }

    /// <inheritdoc/>
    [NotInIdl]
    public IEnumerator<Element> GetEnumerator() => ((IEnumerable<Element>)Elements.ToArray()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>https://dom.spec.whatwg.org/#concept-getelementsbytagname</summary>
    internal static HtmlCollection ByQualifiedName(Node root, string qualifiedName)
    {
        if (qualifiedName == "*")
            return new HtmlCollection(root, static _ => true, structural: true);

        if (root.NodeDocument.IsHtmlDocument)
        {
            var lowercase = InfraAscii.ToAsciiLowercase(qualifiedName);
            return new HtmlCollection(root, element => element.IsHtmlNamespace ? element.QualifiedName == lowercase : element.QualifiedName == qualifiedName, structural: true);
        }

        return new HtmlCollection(root, element => element.QualifiedName == qualifiedName, structural: true);
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-getelementsbytagnamens</summary>
    internal static HtmlCollection ByNamespaceAndLocalName(Node root, string? @namespace, string localName)
    {
        if (@namespace is { Length: 0 })
        {
            @namespace = null;
        }

        return (@namespace, localName) switch
        {
            ("*", "*") => new HtmlCollection(root, static _ => true, structural: true),
            ("*", _) => new HtmlCollection(root, element => element.LocalName == localName, structural: true),
            (_, "*") => new HtmlCollection(root, element => element.NamespaceUri == @namespace, structural: true),
            _ => new HtmlCollection(root, element => element.LocalName == localName && element.NamespaceUri == @namespace, structural: true),
        };
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-getelementsbyclassname</summary>
    internal static HtmlCollection ByClassNames(Node root, string classNames)
    {
        var classes = OrderedSets.Parse(classNames);
        if (classes.Count == 0)
            return new HtmlCollection(root, static _ => false);

        return new HtmlCollection(root, element =>
        {
            // The mode of the current node document of the root, which changes when the root is adopted
            var quirks = root.NodeDocument.Mode == DocumentMode.Quirks;
            var elementClasses = element.GetClassNames();
            foreach (var className in classes)
            {
                var found = false;
                foreach (var elementClass in elementClasses)
                {
                    if (quirks ? InfraAscii.EqualsIgnoreAsciiCase(elementClass, className) : elementClass == className)
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                    return false;
            }

            return true;
        });
    }
}
