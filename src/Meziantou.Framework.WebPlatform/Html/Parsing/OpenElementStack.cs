using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Html.Parsing;

/// <summary>
/// The stack of open elements (https://html.spec.whatwg.org/multipage/parsing.html#the-stack-of-open-elements). The depth of
/// the elements is not limited, and most tokens search an element from the top of the stack: the stack keeps, for each
/// element, the position of the nearest elements that end these searches, so they do not depend on its depth.
/// </summary>
internal sealed class OpenElementStack
{
    [Flags]
    private enum Categories : byte
    {
        None = 0,

        /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#special</summary>
        Special = 1,

        /// <summary>The special elements, except the ones that the start tag of an li, dd or dt element ignores (address, div and p).</summary>
        ListItemBoundary = 2,

        /// <summary>The elements that end the search of https://html.spec.whatwg.org/multipage/parsing.html#has-an-element-in-scope.</summary>
        ScopeBoundary = 4,

        /// <summary>The elements that determine the insertion mode (https://html.spec.whatwg.org/multipage/parsing.html#reset-the-insertion-mode-appropriately).</summary>
        InsertionMode = 8,
    }

    /// <summary>The positions, among an element and the elements below it, of the nearest elements of each category, or -1.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Links
    {
        /// <summary>The nearest HTML element below the element with the same tag.</summary>
        public int PreviousSameTag;
        public int LastSpecial;
        public int LastListItemBoundary;
        public int LastScopeBoundary;
        public int LastInsertionMode;
        public int LastHtml;
    }

    // The debug builds check the searches of the small stacks
    private const int MaxCheckedElements = 256;

    // Enum.GetValues allocates an array at each call
    private static readonly int TagIdCount = Enum.GetValues<TagId>().Length;
    private static readonly Categories[] HtmlCategories = CreateHtmlCategories();

    private readonly List<Element> _elements = new(32);

    // The links of the first elements of the stack. The elements above _linkedCount are linked by the next search, so that
    // the removal of many elements under the top of the stack does not link the elements above them each time.
    private Links[] _links = new Links[32];
    private int _linkedCount;

    // The position of the last linked HTML element of each tag, plus one
    private readonly int[] _lastOfTag = new int[TagIdCount];

    // The names of the elements that a tag identifier does not identify: the unknown HTML elements, and the foreign elements
    // (by lowercase name). They are only searched when the end tag of such an element does not match the current node.
    private Dictionary<(bool IsHtml, string Name), int>? _lastOfName;
    private readonly List<int> _previousSameName = [];

    public int Count => _elements.Count;

    public Element this[int index] => _elements[index];

    public ReadOnlySpan<Element> AsSpan() => CollectionsMarshal.AsSpan(_elements);

    public ReadOnlySpan<Element>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();

    public void Push(Element element)
    {
        _elements.Add(element);
        element.IsOnParserStack = true;
    }

    public Element Pop()
    {
        var index = _elements.Count - 1;
        var element = _elements[index];
        Unlink(index);
        _elements.RemoveAt(index);
        element.IsOnParserStack = false;
        return element;
    }

    public Element RemoveAt(int index)
    {
        var element = _elements[index];
        Unlink(index);
        _elements.RemoveAt(index);
        element.IsOnParserStack = false;
        return element;
    }

    public void Insert(int index, Element element)
    {
        Unlink(index);
        _elements.Insert(index, element);
        element.IsOnParserStack = true;
    }

    /// <summary>Replaces an element with another element of the same name.</summary>
    public void Replace(int index, Element element)
    {
        _elements[index].IsOnParserStack = false;
        _elements[index] = element;
        element.IsOnParserStack = true;
    }

    /// <summary>The position of the element, or -1. The elements that are not on the stack are not searched.</summary>
    public int IndexOf(Element element)
    {
        if (!element.IsOnParserStack)
        {
            Debug.Assert(_elements.Count > MaxCheckedElements || !_elements.Contains(element));
            return -1;
        }

        return _elements.LastIndexOf(element);
    }

    /// <summary>The position of the last HTML element with the tag, or -1.</summary>
    public int GetLast(TagId tagId)
    {
        EnsureLinked();
        return _lastOfTag[(int)tagId] - 1;
    }

    /// <summary>The position of the last HTML element with one of the tags, or -1.</summary>
    public int GetLast(params ReadOnlySpan<TagId> tagIds)
    {
        EnsureLinked();
        var result = 0;
        foreach (var tagId in tagIds)
        {
            result = Math.Max(result, _lastOfTag[(int)tagId]);
        }

        return result - 1;
    }

    /// <summary>The position of the last HTML element with the name of the tag, or -1.</summary>
    public int GetLast(HtmlTagToken tag) => tag.TagId != TagId.Unknown ? GetLast(tag.TagId) : GetLastOfName(isHtml: true, tag.Name);

    /// <summary>The position of the last element of the SVG and MathML namespaces with the name, compared ASCII case-insensitively, or -1.</summary>
    public int GetLastForeign(string lowercaseName) => GetLastOfName(isHtml: false, lowercaseName);

    /// <summary>The position of the last element of the HTML namespace, or -1.</summary>
    public int GetLastHtml() => GetTopLinks().LastHtml;

    /// <summary>The position of the last special element, or -1.</summary>
    public int GetLastSpecial() => GetTopLinks().LastSpecial;

    /// <summary>The position of the last special element that is not an address, div or p element, or -1.</summary>
    public int GetLastListItemBoundary() => GetTopLinks().LastListItemBoundary;

    /// <summary>The position of the last element that ends the search of an element in the default scope, or -1.</summary>
    public int GetLastScopeBoundary() => GetTopLinks().LastScopeBoundary;

    /// <summary>The position of the last element that determines the insertion mode, or -1.</summary>
    public int GetLastInsertionMode() => GetTopLinks().LastInsertionMode;

    private ref readonly Links GetTopLinks()
    {
        EnsureLinked();
        return ref _links[_linkedCount - 1];
    }

    private void EnsureLinked()
    {
        if (_linkedCount != _elements.Count)
        {
            Link();
        }
    }

    private void Link()
    {
        if (_links.Length < _elements.Count)
        {
            Array.Resize(ref _links, Math.Max(_elements.Count, _links.Length * 2));
        }

        var links = _linkedCount == 0 ? new Links { LastSpecial = -1, LastListItemBoundary = -1, LastScopeBoundary = -1, LastInsertionMode = -1, LastHtml = -1 } : _links[_linkedCount - 1];
        for (var i = _linkedCount; i < _elements.Count; i++)
        {
            var element = _elements[i];
            Categories categories;
            links.PreviousSameTag = -1;
            if (element.IsHtmlNamespace)
            {
                ref var last = ref _lastOfTag[(int)element.TagId];
                links.PreviousSameTag = last - 1;
                last = i + 1;
                links.LastHtml = i;
                categories = HtmlCategories[(int)element.TagId];
            }
            else
            {
                categories = IsForeignScopeBoundary(element) ? Categories.Special | Categories.ListItemBoundary | Categories.ScopeBoundary : Categories.None;
            }

            if (categories != Categories.None)
            {
                if ((categories & Categories.Special) != Categories.None)
                {
                    links.LastSpecial = i;
                }

                if ((categories & Categories.ListItemBoundary) != Categories.None)
                {
                    links.LastListItemBoundary = i;
                }

                if ((categories & Categories.ScopeBoundary) != Categories.None)
                {
                    links.LastScopeBoundary = i;
                }

                if ((categories & Categories.InsertionMode) != Categories.None)
                {
                    links.LastInsertionMode = i;
                }
            }

            _links[i] = links;
        }

        _linkedCount = _elements.Count;
    }

    /// <summary>Removes the links of the element at the index and of the elements above it, before the elements change.</summary>
    private void Unlink(int index)
    {
        for (var i = _linkedCount - 1; i >= index; i--)
        {
            var element = _elements[i];
            if (element.IsHtmlNamespace)
            {
                _lastOfTag[(int)element.TagId] = _links[i].PreviousSameTag + 1;
            }

            _linkedCount = i;
        }

        for (var i = _previousSameName.Count - 1; i >= index; i--)
        {
            if (TryGetNameKey(_elements[i], out var key))
            {
                _lastOfName![key] = _previousSameName[i];
            }

            _previousSameName.RemoveAt(i);
        }
    }

    private int GetLastOfName(bool isHtml, string name)
    {
        _lastOfName ??= [];
        for (var i = _previousSameName.Count; i < _elements.Count; i++)
        {
            var previous = -1;
            if (TryGetNameKey(_elements[i], out var key))
            {
                ref var last = ref CollectionsMarshal.GetValueRefOrAddDefault(_lastOfName, key, out var exists);
                previous = exists ? last : -1;
                last = i;
            }

            _previousSameName.Add(previous);
        }

        return _lastOfName.TryGetValue((isHtml, name), out var index) ? index : -1;
    }

    private static bool TryGetNameKey(Element element, out (bool IsHtml, string Name) key)
    {
        var isHtml = element.IsHtmlNamespace;
        if (isHtml && element.TagId != TagId.Unknown)
        {
            key = default;
            return false;
        }

        key = (isHtml, isHtml ? element.LocalName : InfraAscii.ToAsciiLowercase(element.LocalName));
        return true;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#special</summary>
    public static bool IsSpecial(Element element) => element.IsHtmlNamespace ? (HtmlCategories[(int)element.TagId] & Categories.Special) != Categories.None : IsForeignScopeBoundary(element);

    /// <summary>Whether an element that is not an HTML element is special, and ends the search of an element in scope.</summary>
    private static bool IsForeignScopeBoundary(Element element)
    {
        if (ReferenceEquals(element.NamespaceUri, Namespaces.MathML))
            return element.TagId is TagId.Mi or TagId.Mo or TagId.Mn or TagId.Ms or TagId.Mtext or TagId.AnnotationXml;

        if (ReferenceEquals(element.NamespaceUri, Namespaces.Svg))
            return element.LocalName is "foreignObject" or "desc" or "title";

        return false;
    }

    private static Categories[] CreateHtmlCategories()
    {
        var result = new Categories[TagIdCount];
        ReadOnlySpan<TagId> special =
        [
            TagId.Address, TagId.Applet, TagId.Area, TagId.Article, TagId.Aside, TagId.Base, TagId.Basefont, TagId.Bgsound,
            TagId.Blockquote, TagId.Body, TagId.Br, TagId.Button, TagId.Caption, TagId.Center, TagId.Col, TagId.Colgroup,
            TagId.Dd, TagId.Details, TagId.Dir, TagId.Div, TagId.Dl, TagId.Dt, TagId.Embed, TagId.Fieldset, TagId.Figcaption,
            TagId.Figure, TagId.Footer, TagId.Form, TagId.Frame, TagId.Frameset, TagId.H1, TagId.H2, TagId.H3, TagId.H4,
            TagId.H5, TagId.H6, TagId.Head, TagId.Header, TagId.Hgroup, TagId.Hr, TagId.Html, TagId.Iframe, TagId.Img,
            TagId.Input, TagId.Keygen, TagId.Li, TagId.Link, TagId.Listing, TagId.Main, TagId.Marquee, TagId.Menu, TagId.Meta,
            TagId.Nav, TagId.Noembed, TagId.Noframes, TagId.Noscript, TagId.Object, TagId.Ol, TagId.P, TagId.Param,
            TagId.Plaintext, TagId.Pre, TagId.Script, TagId.Search, TagId.Section, TagId.Select, TagId.Source, TagId.Style,
            TagId.Summary, TagId.Table, TagId.Tbody, TagId.Td, TagId.Template, TagId.Textarea, TagId.Tfoot, TagId.Th,
            TagId.Thead, TagId.Title, TagId.Tr, TagId.Track, TagId.Ul, TagId.Wbr, TagId.Xmp,
        ];
        foreach (var tagId in special)
        {
            result[(int)tagId] = tagId is TagId.Address or TagId.Div or TagId.P ? Categories.Special : Categories.Special | Categories.ListItemBoundary;
        }

        ReadOnlySpan<TagId> scopeBoundaries = [TagId.Applet, TagId.Caption, TagId.Html, TagId.Table, TagId.Td, TagId.Th, TagId.Marquee, TagId.Object, TagId.Select, TagId.Template];
        foreach (var tagId in scopeBoundaries)
        {
            result[(int)tagId] |= Categories.ScopeBoundary;
        }

        ReadOnlySpan<TagId> insertionModes =
        [
            TagId.Td, TagId.Th, TagId.Tr, TagId.Tbody, TagId.Thead, TagId.Tfoot, TagId.Caption, TagId.Colgroup, TagId.Table,
            TagId.Template, TagId.Head, TagId.Body, TagId.Frameset, TagId.Html,
        ];
        foreach (var tagId in insertionModes)
        {
            result[(int)tagId] |= Categories.InsertionMode;
        }

        return result;
    }
}
