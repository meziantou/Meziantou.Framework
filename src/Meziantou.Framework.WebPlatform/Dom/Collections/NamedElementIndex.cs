namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The elements of a list by name (their <c>id</c>, and their <c>name</c> attribute for some elements), for the objects whose
/// named properties are these names. It is built for a version of the elements and of their attributes, after a few lookups
/// of the same version: the code that changes the elements between two lookups scans the elements instead of building the
/// index each time.
/// </summary>
internal sealed class NamedElementIndex
{
    private const int LookupCountBeforeBuild = 3;

    private readonly Func<Element, bool> _filter;
    private readonly Func<Element, bool> _hasNameAttribute;
    private readonly Dictionary<string, (Element First, bool IsSingle)> _elements = new(StringComparer.Ordinal);
    private IReadOnlyList<Element>? _source;
    private int _version;
    private int _attributeVersion;
    private int _lookupCount;
    private bool _isBuilt;

    /// <param name="filter">Selects the elements of the list that are named.</param>
    /// <param name="hasNameAttribute">Whether the value of the <c>name</c> attribute of an element is one of its names.</param>
    public NamedElementIndex(Func<Element, bool> filter, Func<Element, bool> hasNameAttribute)
    {
        _filter = filter;
        _hasNameAttribute = hasNameAttribute;
    }

    /// <summary>Returns the first element that has a name, and whether it is the only one; the element is null when there is none.</summary>
    /// <param name="name">The name.</param>
    /// <param name="source">The elements, in tree order.</param>
    /// <param name="version">The version of <paramref name="source"/> and of the result of the filter.</param>
    /// <param name="attributeVersion">The version of the <c>id</c> and <c>name</c> attributes (see <see cref="Document.IdOrNameAttributeVersion"/>).</param>
    public (Element? First, bool IsSingle) Find(string name, IReadOnlyList<Element> source, int version, int attributeVersion)
    {
        if (name.Length == 0)
            return default;

        if (!ReferenceEquals(_source, source) || _version != version || _attributeVersion != attributeVersion)
        {
            _source = source;
            _version = version;
            _attributeVersion = attributeVersion;
            _lookupCount = 0;
            _isBuilt = false;
            _elements.Clear();
        }

        if (!_isBuilt && ++_lookupCount > LookupCountBeforeBuild)
        {
            Build(source);
        }

        if (_isBuilt)
            return _elements.TryGetValue(name, out var entry) ? entry : default;

        Element? first = null;
        foreach (var element in source)
        {
            if (!IsNamed(element, name))
                continue;

            if (first is not null)
                return (first, IsSingle: false);

            first = element;
        }

        return (first, first is not null);
    }

    /// <summary>Whether an element is selected by the filter and has a name.</summary>
    public bool IsNamed(Element element, string name)
        => _filter(element) && (element.IdValue == name || (_hasNameAttribute(element) && element.GetAttributeValue("name") == name));

    /// <summary>Returns the names of the elements in tree order, the id of an element before its name, without duplicates.</summary>
    public List<string> GetNames(IReadOnlyList<Element> source, out HashSet<string> uniqueNames)
    {
        var result = new List<string>();
        uniqueNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in source)
        {
            if (!_filter(element))
                continue;

            if (element.IdValue is { Length: > 0 } id && uniqueNames.Add(id))
            {
                result.Add(id);
            }

            if (_hasNameAttribute(element) && element.GetAttributeValue("name") is { Length: > 0 } name && uniqueNames.Add(name))
            {
                result.Add(name);
            }
        }

        return result;
    }

    private void Build(IReadOnlyList<Element> source)
    {
        foreach (var element in source)
        {
            if (!_filter(element))
                continue;

            var id = element.IdValue;
            if (!string.IsNullOrEmpty(id))
            {
                Add(id, element);
            }

            if (_hasNameAttribute(element) && element.GetAttributeValue("name") is { Length: > 0 } name && name != id)
            {
                Add(name, element);
            }
        }

        _isBuilt = true;
    }

    private void Add(string name, Element element)
    {
        if (!_elements.TryAdd(name, (element, IsSingle: true)))
        {
            _elements[name] = (_elements[name].First, IsSingle: false);
        }
    }
}
