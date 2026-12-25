using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Css.Om;

/// <summary>
/// The elements whose styles were discarded by a <see cref="StyleEngine"/> (or that have no style yet, e.g. the inserted elements)
/// since the images of the computed values of its document were last fetched (see <see cref="CssImageFetching.FetchUsedImages"/>):
/// the computed values of the other elements are the same, and their images are already fetched. All the elements are examined when
/// the changes are not known element by element (<see cref="IsFull"/>).
/// </summary>
internal sealed class StyleResourceChanges
{
    /// <summary>The number of changed elements from which all the elements are examined.</summary>
    private const int MaxElements = 1000;

    private Dictionary<Element, bool> _elements = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether all the elements must be examined: they were not examined yet, or all the styles were discarded.</summary>
    public bool IsFull { get; private set; } = true;

    /// <summary>Whether a rule, a style attribute or a presentational hint may reference an image, when the elements were last examined.</summary>
    public bool MayReferenceImages { get; set; }

    /// <summary>Whether a rule, a style attribute or a presentation attribute may reference an element of another document, when the elements were last examined.</summary>
    public bool MayReferenceExternalResources { get; set; }

    /// <summary>The base URL that the URLs of the values were resolved with when the elements were last examined.</summary>
    public UrlRecord? BaseUrl { get; set; }

    /// <summary>The images that the computed values use (see <see cref="CssImageUsage"/>).</summary>
    public CssImageUsage Images { get; } = new();

    /// <summary>The number of elements examined so far (for the tests).</summary>
    public int ExaminedElementCount { get; set; }

    /// <summary>Records that the styles of an element or of its pseudo-elements were discarded.</summary>
    /// <param name="element">The element.</param>
    /// <param name="subtree">Whether the styles of its descendants were discarded too.</param>
    public void Add(Element element, bool subtree)
    {
        if (IsFull)
            return;

        if (subtree || !_elements.ContainsKey(element))
        {
            _elements[element] = subtree;
        }

        if (_elements.Count > MaxElements)
        {
            SetFull();
        }
    }

    public void SetFull()
    {
        IsFull = true;
        _elements.Clear();
    }

    /// <summary>Returns the changed elements, and whether their descendants changed too, and starts recording the next changes.</summary>
    public Dictionary<Element, bool> Take()
    {
        var elements = _elements;
        _elements = new(ReferenceEqualityComparer.Instance);
        IsFull = false;
        return elements;
    }
}
