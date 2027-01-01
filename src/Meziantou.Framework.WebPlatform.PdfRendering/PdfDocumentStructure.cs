using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>
/// What the pages show of the elements of a document: where each element is painted first (the destinations of the links
/// and of the outline), the areas of the links, and the logical structure (ISO 32000-2, 14.7): a structure element for each
/// element that has a meaning (a heading, a paragraph, a list, a table, a figure, a link) and paints content.
/// </summary>
/// <remarks>
/// The pages are measured first (<see cref="Record"/>), so that the structure tree is built in the order of the document
/// (<see cref="BuildTree"/>) before the content refers to it. The drawings of the boxes (backgrounds, borders, decorations)
/// are artifacts, except in the figures (the shapes of an SVG image), as the copies of the content repeated in the pages (the
/// header of a table). The structure is read in the order of the document
/// (14.8.2.3), whereas the content is written in the order it is painted: the content and the children of each element are
/// sorted by their position in the document (its flat tree: the shadow trees, with the content of their slots) once the pages are written (<see cref="SortTree"/>).
/// </remarks>
internal sealed class PdfDocumentStructure
{
    private const string HtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string MathMLNamespace = "http://www.w3.org/1998/Math/MathML";
    private const string XLinkNamespace = "http://www.w3.org/1999/xlink";

    /// <summary>The largest spans of the cells of an HTML table (https://html.spec.whatwg.org/multipage/tables.html#dom-tdth-colspan).</summary>
    private const int MaxColumnSpan = 1000;
    private const int MaxRowSpan = 65534;

    /// <summary>The maximum length of the text of the annotation of a link: its accessible name may be the text of any element of the document.</summary>
    internal const int MaxLinkContentsLength = 4096;

    /// <summary>The role of an element that is not a structure element: its content belongs to its parent.</summary>
    private const string? Transparent = null;

    /// <summary>The role of an element whose content is an artifact (<c>aria-hidden</c>, a decorative image).</summary>
    private const string Hidden = "#hidden";

    /// <summary>The role of the root elements (<c>html</c>, <c>body</c>): the <c>Document</c> structure element.</summary>
    private const string Root = "#root";

    private static readonly PdfName KidsName = PdfName.Create("K");
    private static readonly PdfName StructureTypeName = PdfName.Create("S");

    private readonly Document _document;

    /// <summary>What is known of each node that is painted or that contains one that is, and of the nodes of the structure.</summary>
    private readonly ReferenceTable<Node, NodeState> _nodes = new();

    // The last node searched: the consecutive items often draw the same one
    private NodeState? _lastNode;
    private readonly ReferenceTable<PdfStructureElement, Kids> _kids = new();

    /// <summary>The content painted, by its source: its offset in a text, whether it is after the content of an element. The same one can be there several times.</summary>
    private readonly List<(Node Source, int Offset, bool IsAfterContent)> _contents = [];

    /// <summary>The text painted before each ellipsis: the ellipsis is at its place.</summary>
    private readonly Dictionary<DisplayItem, DisplayItem> _ellipsisTexts = new(ReferenceEqualityComparer.Instance);
    private readonly List<Element> _links = [];
    private readonly Dictionary<string, Uri?> _uris = new(StringComparer.Ordinal);

    // For each tree, the painted element after each element that is not painted: the destinations of the empty anchors
    private readonly Dictionary<Node, Dictionary<Element, Element>> _nextPaintedElements = new(ReferenceEqualityComparer.Instance);

    private readonly List<PdfStructureElement> _tables = [];

    /// <summary>The ancestors visited by <see cref="GetInfo"/>: the list is empty between two calls.</summary>
    private readonly List<Element> _ancestors = [];

    /// <summary>The structure elements added around a content that is not in the element it needs, by the element they are in: the cell of a text in a row.</summary>
    private readonly Dictionary<PdfStructureElement, (PdfStructureElement First, PdfStructureElement Content)> _wrappers = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the documents are the printed document, or are shown in it by an element (<c>iframe</c>).</summary>
    private readonly Dictionary<Document, bool> _documents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The page on which each item of a nested document is read: a document split between pages is painted on each of them.</summary>
    private readonly Dictionary<DisplayItem, (int PageIndex, bool IsVisible)> _nestedItemPages = new(ReferenceEqualityComparer.Instance);

    /// <summary>The alternative texts of the generated content (<c>content: "!" / "Warning"</c>), or null.</summary>
    private readonly Dictionary<(Element Element, string PseudoElement), string?> _generatedContentTexts = [];

    /// <summary>The structure elements of the generated content that has an alternative text (null until the tree is built), in the order it is painted.</summary>
    private readonly OrderedDictionary<(Element Element, string PseudoElement), (string Role, bool IsAfterContent, PdfStructureElement? StructureElement)> _generatedContents = [];

    private int _nextPosition;
    private DisplayItem? _lastContent;
    private PdfStructureElement? _root;

    // Whether every page of the document is printed (no page range)
    private readonly bool _hasAllPages;

    /// <summary>The check of the cancellation of the printing, called for each row of a table and for each link, or null.</summary>
    private readonly Action? _interruptCheck = RunningScript.InterruptCheck;

    public PdfDocumentStructure(Document document, bool tagged, bool hasAllPages)
    {
        _document = document;
        IsTagged = tagged;
        _hasAllPages = hasAllPages;
    }

    /// <summary>Whether the document is a tagged PDF.</summary>
    public bool IsTagged { get; }

    /// <summary>The index of the page being written.</summary>
    public int PageIndex { get; set; }

    /// <summary>Records an item of a page: the element it paints, its area on the page (in the CSS px of the page).</summary>
    /// <param name="pageIndex">The index of the page.</param>
    /// <param name="item">The item.</param>
    /// <param name="imageSource">The node whose image the item is a part of, or null (see <see cref="GetImageSource"/>).</param>
    /// <param name="bounds">The area of the item, or null when it is not known.</param>
    /// <param name="clip">The area of the page that is not clipped out.</param>
    public void Record(int pageIndex, DisplayItem item, Node? imageSource, PhysicalRect? bounds, PhysicalRect clip)
    {
        if (GetSource(item, imageSource) is not { } source || GetInfo(source) is not { } info)
            return;

        if (imageSource is null && source.NodeDocument != _document)
        {
            // The first page that shows the item, else the first one that paints it (a content scrolled out of its container)
            var isVisible = bounds is { } itemBounds && !PdfGeometry.Intersect(itemBounds, clip).IsEmpty;
            if (!_nestedItemPages.TryGetValue(item, out var page) || (isVisible && !page.IsVisible))
            {
                _nestedItemPages[item] = (pageIndex, isVisible);
            }
        }

        if (bounds is { IsEmpty: false } rect)
        {
            // The first area each element (and its ancestors) is painted in
            for (Element? element = info.Element; element is not null; element = GetParent(element))
            {
                var record = GetState(element);
                if (record.FirstPage >= 0)
                    break;

                record.FirstPage = pageIndex;
                record.FirstBounds = rect;
            }

            if (info.Link is { } link && item is not DrawPaintItem && PdfGeometry.Intersect(rect, clip) is { IsEmpty: false } area)
            {
                var record = GetState(link);
                if (record.LinkAreas is null)
                {
                    record.LinkAreas = new(1);
                    _links.Add(link);
                }

                record.LinkAreas.Add((pageIndex, area));
            }
        }

        if (info.StructureElement is null || item.IsRepeated)
            return;

        if (GetAlternateText(item, source) is { } alternateText)
        {
            if (alternateText.Length > 0 && item is not DrawGlyphsItem { IsDecoration: true })
            {
                GetState(info.StructureElement).HasContent = true;
                _generatedContents.TryAdd(((Element)source, item.GeneratedContent!), (item is DrawGlyphsItem && imageSource is null ? "Span" : "Figure", item.IsAfterContent, null));
            }

            return;
        }

        if (info.StructureElement is { } structureElement && IsContent(item, imageSource, info))
        {
            GetState(structureElement).HasContent = true;
            if (imageSource is null && item is DrawGlyphsItem { IsEllipsis: true })
            {
                if (_lastContent is not null)
                {
                    _ellipsisTexts[item] = _lastContent;
                }
            }
            else
            {
                GetState(source).IsContentSource = true;
                _contents.Add((source, GetOffset(item, imageSource), item.IsAfterContent));
                _lastContent = imageSource is null ? item : null;
            }
        }
    }

    /// <summary>Builds the structure tree from the elements that paint content, in the order of the document.</summary>
    public void BuildTree(PdfDocument pdf)
    {
        if (!IsTagged || _document.DocumentElement is not { } documentElement)
            return;

        // An element is in the tree when it or one of its descendants paints content
        var painted = new List<Element>();
        for (var state = _nodes.First; state is not null; state = state.NextAdded)
        {
            if (state.HasContent || state.LinkAreas is not null)
            {
                painted.Add((Element)state.Key);
            }
        }

        foreach (var element in painted)
        {
            for (Element? current = element; current is not null && GetState(current) is { IsNeeded: false } state; current = GetParent(current))
            {
                state.IsNeeded = true;
            }
        }

        _root = pdf.StructureTree.AddElement("Document");
        var language = documentElement.GetAttribute("lang");
        GetKids(_root).Language = language;
        Build(documentElement, _root, language, contentElement: null);
        BuildGeneratedContents();
        foreach (var table in _tables)
        {
            CompleteTable(table);
        }

        foreach (var (source, offset, isAfterContent) in _contents)
        {
            if (GetInfo(source)?.StructureElement is { } element && GetContentElement(source, element) is { } structureElement)
            {
                GetKids(structureElement).AddExpected(GetPosition(source, offset, isAfterContent));
            }
        }

        for (var kids = _kids.First; kids is not null; kids = kids.NextAdded)
        {
            kids.Expected?.Sort();
        }
    }

    /// <summary>Adds the structure elements of the generated content that has an alternative text, at its place in the document.</summary>
    private void BuildGeneratedContents()
    {
        for (var i = 0; i < _generatedContents.Count; i++)
        {
            var (key, (role, isAfterContent, _)) = _generatedContents.GetAt(i);
            if (GetInfo(key.Element)?.StructureElement is not { } element || GetContentElement(key.Element, element) is not { } parent)
                continue;

            var (start, end) = GetPositions(key.Element);
            var position = isAfterContent ? end : start;
            var structureElement = AddElement(GetValidParent(parent, role, position), role, position);
            structureElement.AlternateDescription = _generatedContentTexts[key];
            _generatedContents.SetAt(i, (role, isAfterContent, structureElement));
        }
    }

    /// <summary>Returns the alternative text of the generated content an item draws, empty when it is decorative, or null when it has none.</summary>
    private string? GetAlternateText(DisplayItem item, Node source)
    {
        if (item.GeneratedContent is not { } pseudoElement || source is not Element element)
            return null;

        if (!_generatedContentTexts.TryGetValue((element, pseudoElement), out var text))
        {
            text = Accessibility.GetGeneratedContentAlternateText(element, pseudoElement);
            _generatedContentTexts.Add((element, pseudoElement), text);
        }

        return text;
    }

    /// <summary>Returns the position in the document of the content an item paints.</summary>
    public long GetPosition(DisplayItem item, Node? imageSource)
    {
        if (imageSource is null)
        {
            item = _ellipsisTexts.GetValueOrDefault(item, item);
        }

        return GetSource(item, imageSource) is { } source ? GetPosition(source, GetOffset(item, imageSource), item.IsAfterContent) : 0;
    }

    /// <summary>Whether nothing of a structure element is between two positions of its content: its other content, its children.</summary>
    public bool IsContinuous(PdfStructureElement element, long position, long nextPosition)
    {
        if (nextPosition <= position)
            return nextPosition == position;

        if (GetKids(element).Expected is not { } expected)
            return true;

        var index = expected.BinarySearch(position + 1);
        return (index >= 0 ? expected[index] : ~index < expected.Count ? expected[~index] : long.MaxValue) >= nextPosition;
    }

    /// <summary>Records the position of a marked-content sequence that was just added to a structure element.</summary>
    public void AddContent(PdfStructureElement element, long position) => GetKids(element).AddPosition(position);

    /// <summary>Sorts the content and the children of the structure elements in the order of the document, once the pages are written.</summary>
    public void SortTree()
    {
        for (var kids = _kids.First; kids is not null; kids = kids.NextAdded)
        {
            var element = kids.Key;
            if (kids.Positions is { Count: > 1 } positions && element.Dictionary[KidsName] is PdfArray array && !IsSorted(positions))
            {
                element.Dictionary[KidsName] = Sort(array, positions);
            }
        }

        // The sort is stable: the parts of a text (its lines, its pages) stay in the order they are painted
        static PdfArray Sort(PdfArray array, List<long> positions)
        {
            var order = new (long Position, int Index)[array.Count];
            for (var i = 0; i < order.Length; i++)
            {
                order[i] = (positions[i], i);
            }

            Array.Sort(order, static (x, y) => x.Position != y.Position ? x.Position.CompareTo(y.Position) : x.Index.CompareTo(y.Index));
            var items = new PdfObject[order.Length];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = array[order[i].Index];
            }

            return new PdfArray(items);
        }

        static bool IsSorted(List<long> positions)
        {
            for (var i = 1; i < positions.Count; i++)
            {
                if (positions[i] < positions[i - 1])
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Returns the structure element whose content an item is, or null when the item is an artifact (with the type of
    /// the artifact).
    /// </summary>
    public PdfStructureElement? GetContentElement(DisplayItem item, Node? imageSource, out PdfArtifactType artifactType)
    {
        artifactType = item is DrawGlyphsItem ? PdfArtifactType.Pagination : PdfArtifactType.Background;
        if (GetSource(item, imageSource) is not { } source || GetInfo(source) is not { } info)
            return null;

        if (item.IsRepeated || (imageSource is null && _nestedItemPages.TryGetValue(item, out var page) && page.PageIndex != PageIndex))
        {
            artifactType = PdfArtifactType.Pagination;
            return null;
        }

        artifactType = item is DrawLineItem or DrawGlyphsItem ? PdfArtifactType.Layout : PdfArtifactType.Background;
        if (info.StructureElement is not { } element)
            return null;

        if (GetAlternateText(item, source) is not null)
            return item is DrawGlyphsItem { IsDecoration: true } ? null : _generatedContents.GetValueOrDefault(((Element)source, item.GeneratedContent!)).StructureElement;

        return IsContent(item, imageSource, info) ? GetContentElement(source, element) : null;
    }

    private PdfStructureElement? GetContentElement(Node source, Element element)
    {
        if (FindState(source)?.NodeElement is { } nodeElement)
            return nodeElement;

        var state = FindState(element);
        return state?.ContentElement ?? state?.StructureElement ?? _root;
    }

    /// <summary>
    /// Returns the node whose image the items of a scope of the display list are a part of: the element that shows an SVG
    /// image, whose nodes are not in the document. Returns null when the items are not the ones of an image.
    /// </summary>
    public Node? GetImageSource(SaveItem save, Node? current) => current is null && save.Source is { } source && GetInfo(source) is not null ? source : current;

    private static Node? GetSource(DisplayItem item, Node? imageSource) => imageSource ?? (item as DrawGlyphsItem)?.TextNode ?? item.Source;

    private static int GetOffset(DisplayItem item, Node? imageSource) => imageSource is null && item is DrawGlyphsItem glyphs ? glyphs.SourceOffset : 0;

    /// <summary>Returns the position of a content: the position of its node, then its offset in the text of the node.</summary>
    private long GetPosition(Node source, int offset, bool isAfterContent)
    {
        var (start, end) = GetPositions(source);
        return ToPosition(isAfterContent ? end : start) + offset;
    }

    /// <summary>Returns the positions of the start and of the end of a node in the document (the nodes that paint content, and the structure elements).</summary>
    private (int Start, int End) GetPositions(Node node) => FindState(node) is { } state ? (state.Start, state.End) : default;

    private static long ToPosition(int nodePosition) => (long)nodePosition << 32;

    /// <summary>Returns the parent of a node in the flat tree, the tree that is painted: the parent of the root of a nested document is the element that shows it.</summary>
    private Element? GetParent(Node node)
    {
        var parent = HtmlElement.GetFlatTreeParent(node);
        return parent is Document document && document != _document ? GetContainer(document) : parent as Element;
    }

    /// <summary>Returns the children of an element in the flat tree: the root of the document it shows (<c>iframe</c>), if any.</summary>
    private static IEnumerable<Node> GetChildren(Element element)
    {
        if (GetNestedRoot(element) is { } root)
        {
            yield return root;
            yield break;
        }

        foreach (var child in HtmlElement.GetFlatTreeChildren(element))
        {
            yield return child;
        }
    }

    /// <summary>Returns the element that shows a document (<c>iframe</c>, <c>object</c>...), or null.</summary>
    private static Element? GetContainer(Document document) => document.BrowsingContext?.Container is { } container && NavigableContainers.GetContentNavigable(container)?.Document == document ? container : null;

    /// <summary>Returns the root element of the document an element shows, or null.</summary>
    private static Element? GetNestedRoot(Element element) => NavigableContainers.GetContentNavigable(element)?.Document.DocumentElement;

    /// <summary>Whether a document is the printed one, or is shown in it.</summary>
    private bool IsShown(Document? document)
    {
        if (document is null)
            return false;

        if (!_documents.TryGetValue(document, out var result))
        {
            result = document == _document || (GetContainer(document) is { } container && container.NodeDocument != document && IsShown(container.NodeDocument));
            _documents.Add(document, result);
        }

        return result;
    }

    private Kids GetKids(PdfStructureElement element)
    {
        if (_kids.Find(element) is not { } kids)
        {
            kids = new Kids(element);
            _kids.Add(kids);
        }

        return kids;
    }

    /// <summary>Adds a child to a structure element, for an element that starts at a position of the document.</summary>
    private PdfStructureElement AddElement(PdfStructureElement parent, string role, int nodePosition)
    {
        var kids = GetKids(parent);
        kids.AddPosition(ToPosition(nodePosition));
        kids.AddExpected(ToPosition(nodePosition));
        var element = parent.AddElement(role);
        kids.AddElement(element);
        GetKids(element).Language = kids.Language;
        return element;
    }

    /// <summary>Adds the link annotations of the links of the document.</summary>
    public void AddLinks(IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        foreach (var link in _links)
        {
            _interruptCheck?.Invoke();
            var areas = GetState(link).LinkAreas!;
            var href = GetHref(link);
            if (href is null || !TryGetLinkTarget(link, href, pages, out var uri, out var destination))
                continue;

            // The name of the link: its text, or the alternate text of its image...
            var contents = Accessibility.GetName(link);
            if (contents.Length == 0)
            {
                contents = GetText(link) is { Length: > 0 } text ? text : href;
            }

            if (contents.Length > MaxLinkContentsLength)
            {
                contents = contents[..(char.IsHighSurrogate(contents[MaxLinkContentsLength - 1]) ? MaxLinkContentsLength - 1 : MaxLinkContentsLength)];
            }

            var structureElement = GetState(link).StructureElement;
            foreach (var (pageIndex, rect) in MergeLines(areas))
            {
                var (page, size) = pages[pageIndex];
                var rectangle = PdfGeometry.ToPdfRectangle(rect, size.Height);
                var annotation = uri is not null ? page.Annotations.AddLink(rectangle, uri) : page.Annotations.AddLink(rectangle, destination!);
                annotation.Contents = contents;
                if (IsTagged)
                {
                    if ((structureElement ?? _root) is { } parent)
                    {
                        parent.AddAnnotation(annotation);
                        GetKids(parent).AddPosition(long.MaxValue);
                    }
                }
            }
        }
    }

    /// <summary>Adds the headings of the document to its outline, nested by level.</summary>
    public void AddOutlines(PdfDocument pdf, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        if (_document.DocumentElement is not { } root)
            return;

        var stack = new List<(int Level, PdfOutlineItem Item)>();
        foreach (var element in Descendants(root))
        {
            if (GetOutlineLevel(element) is not { } level)
                continue;

            if (GetDestination(element, pages) is not { } destination)
                continue;

            var title = GetText(element);
            if (title.Length == 0)
                continue;

            while (stack.Count > 0 && stack[^1].Level >= level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            var item = stack.Count == 0 ? pdf.Outlines.Add(title, destination) : stack[^1].Item.Children.Add(title, destination);
            stack.Add((level, item));
        }
    }

    /// <summary>The level of an element that is a heading, even when it is hidden from the structure (<c>aria-hidden</c>), or null.</summary>
    private int? GetOutlineLevel(Element element)
    {
        var role = GetRole(element);
        if (role == Hidden && string.Equals(element.NamespaceUri, HtmlNamespace, StringComparison.Ordinal))
        {
            role = GetHtmlRole(element);
        }

        return role is ['H', >= '1' and <= '6' and var level] ? level - '0' : null;
    }

    /// <param name="element">The element.</param>
    /// <param name="parent">The structure element the element is in.</param>
    /// <param name="inheritedLanguage">The language of the parent.</param>
    /// <param name="contentElement">The structure element of the content that has no structure element of its own, when it is not the one of the nearest element that has one.</param>
    private void Build(Element element, PdfStructureElement parent, string? inheritedLanguage, PdfStructureElement? contentElement)
    {
        if (!StackGuard.HasSufficientStack)
        {
            BuildOnNewStack(element, parent, inheritedLanguage, contentElement);
            return;
        }

        var state = GetState(element);
        var role = GetRole(element);
        var childParent = parent;
        var position = _nextPosition++;
        var language = element.GetAttribute("lang") is { Length: > 0 } lang ? lang : inheritedLanguage;
        if (role == Hidden)
        {
            // A hidden cell is empty: the cells after it stay in their column
            if (parent.Type == "TR" && GetTableRole(element) is { } cellRole and ("TH" or "TD") && IsDisplayed(element))
            {
                parent = AddElement(parent, cellRole, position);
                SetAttributes(element, cellRole, parent, isHidden: true);
            }

            BuildHiddenLinks(element, parent, language);
            return;
        }

        if (role == Root)
        {
            state.StructureElement = parent;
        }
        else if (role is not null && (state.IsNeeded || IsEmptyTablePart(element, role, parent)))
        {
            // A table has one header and one footer: the other ones are ordinary groups (https://drafts.csswg.org/css-tables-3/#table-header-group)
            if (role is "THead" or "TFoot" && GetKids(parent).Elements.Exists(sibling => sibling.Type == role))
            {
                role = "TBody";
            }

            parent = GetValidParent(parent, role, position);
            var structureElement = AddElement(parent, role, position);
            state.StructureElement = structureElement;
            SetLanguage(structureElement, language);
            SetAttributes(element, role, structureElement);
            if (role == "Table")
            {
                _tables.Add(structureElement);
            }

            childParent = structureElement;
            contentElement = null;
            if (role == "LI")
            {
                // The content of a list item is its body (14.8.4.3.3)
                childParent = AddElement(structureElement, "LBody", position);
                state.ContentElement = childParent;
            }
            else if (role == "Ruby")
            {
                BuildRuby(element, parent, structureElement, language);
                (state.Start, state.End) = (position, _nextPosition++);
                return;
            }
        }
        else if (contentElement is not null)
        {
            state.NodeElement = contentElement;
        }

        if (GetNestedRoot(element) is { } root)
        {
            BuildNode(root, childParent, language, contentElement);
        }
        else
        {
            foreach (var child in HtmlElement.GetFlatTreeChildren(element))
            {
                BuildNode(child, childParent, language, contentElement);
            }
        }

        (state.Start, state.End) = (position, _nextPosition++);
    }

    // (in its own method: a lambda in Build would allocate its variables for each element)
    private void BuildOnNewStack(Element element, PdfStructureElement parent, string? inheritedLanguage, PdfStructureElement? contentElement)
        => StackGuard.RunOnNewStack(() =>
        {
            Build(element, parent, inheritedLanguage, contentElement);
            return true;
        });

    /// <summary>
    /// Adds the structure elements of the links of hidden content. They can be followed in the pages, so PDF/UA requires a
    /// structure element for their annotations (ISO 14289-1, 7.18.5), but their content is an artifact.
    /// </summary>
    private void BuildHiddenLinks(Element element, PdfStructureElement parent, string? language)
    {
        if (!StackGuard.HasSufficientStack)
        {
            StackGuard.RunOnNewStack(() =>
            {
                BuildHiddenLinks(element, parent, language);
                return true;
            });
            return;
        }

        if (!IsNeeded(element))
            return;

        if (!StackGuard.HasSufficientStack)
        {
            _ = StackGuard.RunOnNewStack(() =>
            {
                BuildHiddenLinks(element, parent, language);
                return true;
            });
            return;
        }

        // (the name of the link is read in the language of its element)
        if (element.GetAttribute("lang") is { Length: > 0 } lang)
        {
            language = lang;
        }

        var state = GetState(element);
        if (state.LinkAreas is not null)
        {
            var position = _nextPosition++;
            var link = AddElement(GetValidParent(parent, "Link", position), "Link", position);
            state.StructureElement = link;
            SetLanguage(link, language);
        }

        foreach (var child in GetChildren(element))
        {
            if (child is Element childElement)
            {
                BuildHiddenLinks(childElement, parent, language);
            }
        }
    }

    private void BuildNode(Node node, PdfStructureElement parent, string? language, PdfStructureElement? contentElement)
    {
        if (node is Element element)
        {
            Build(element, parent, language, contentElement);
        }
        else if (FindState(node) is { HasInfo: true } state)
        {
            if (contentElement is null && state.IsContentSource && GetValidParent(parent, role: null, _nextPosition) is var validParent && validParent != parent)
            {
                contentElement = validParent;
            }

            (state.Start, state.End) = (_nextPosition, _nextPosition);
            _nextPosition++;
            if (contentElement is not null)
            {
                state.NodeElement = contentElement;
            }
        }
    }

    /// <summary>
    /// Returns the structure element a child, or a text when the role is null, is added to: the tables, their rows and the
    /// lists only have rows, cells and items (14.8.4.3). The other content is in an anonymous cell or item, as the boxes
    /// CSS generates (https://drafts.csswg.org/css-tables-3/#fixup); the consecutive ones are in the same one.
    /// </summary>
    private PdfStructureElement GetValidParent(PdfStructureElement parent, string? role, int position)
    {
        var isValid = parent.Type switch
        {
            "Table" => role is "THead" or "TBody" or "TFoot" or "TR" || (role is "Caption" && GetKids(parent).Elements.Count == 0),
            "THead" or "TBody" or "TFoot" => role is "TR",
            "TR" => role is "TH" or "TD",
            "L" => role is "L" or "LI" or "Caption",
            _ => true,
        };
        if (isValid)
            return parent;

        if (_wrappers.TryGetValue(parent, out var wrapper) && GetKids(parent).Elements[^1] == wrapper.First)
            return wrapper.Content;

        PdfStructureElement first;
        PdfStructureElement content;
        if (parent.Type is "L")
        {
            first = AddElement(parent, "LI", position);
            content = AddElement(first, "LBody", position);
        }
        else
        {
            first = AddElement(parent, parent.Type is "TR" ? "TD" : "TR", position);
            content = parent.Type is "TR" ? first : AddElement(first, "TD", position);
            GetKids(content).Span = new CellSpan(1, 1);
        }

        _wrappers[parent] = (first, content);
        return content;
    }

    /// <summary>
    /// Builds the content of a <c>ruby</c> element (14.8.4.4.2): the base text is in a <c>RB</c> structure element, and each base
    /// text with its annotations in its own <c>Ruby</c> structure element.
    /// </summary>
    private void BuildRuby(Element element, PdfStructureElement parent, PdfStructureElement ruby, string? language)
    {
        PdfStructureElement? baseText = null;
        var isAnnotated = false;
        foreach (var child in GetChildren(element))
        {
            var childRole = child is Element childElement ? GetRole(childElement) : null;
            if (childRole is "RT" or "RP" || !IsPainted(child))
            {
                if (childRole is "RT" && IsNeeded((Element)child))
                {
                    isAnnotated = true;
                    baseText = null;
                }

                BuildNode(child, ruby, language, contentElement: null);
                continue;
            }

            if (isAnnotated)
            {
                ruby = AddElement(parent, "Ruby", _nextPosition);
                SetLanguage(ruby, language);
                isAnnotated = false;
            }

            if (childRole is "RB")
            {
                baseText = null;
                BuildNode(child, ruby, language, contentElement: null);
                continue;
            }

            baseText ??= AddElement(ruby, "RB", _nextPosition);
            BuildNode(child, baseText, language, baseText);
        }
    }

    /// <summary>Whether a node, or one of its descendants, is the source of something painted.</summary>
    private bool IsPainted(Node node)
    {
        if (!StackGuard.HasSufficientStack)
            return IsPaintedOnNewStack(node);

        if (node is not Element element)
            return FindState(node) is { HasInfo: true } && !string.IsNullOrWhiteSpace(node.TextContent);

        if (FindState(element) is { } state && (state.IsNeeded || state.HasInfo))
            return true;

        foreach (var child in GetChildren(element))
        {
            if (IsPainted(child))
                return true;
        }

        return false;
    }

    private bool IsPaintedOnNewStack(Node node) => StackGuard.RunOnNewStack(() => IsPainted(node));

    /// <summary>Whether an element paints content, or contains an element that does.</summary>
    private bool IsNeeded(Element element) => FindState(element) is { IsNeeded: true };

    /// <summary>
    /// Whether an element that paints nothing is a part of a table of the structure: without its empty cells, the rows of the
    /// table would have different numbers of columns, and the cells would not be under their headers (14.8.4.3.4).
    /// </summary>
    private bool IsEmptyTablePart(Element element, string role, PdfStructureElement parent) => role switch
    {
        "TH" or "TD" => parent.Type == "TR" && IsDisplayed(element),
        "TR" => parent.Type is "Table" or "THead" or "TBody" or "TFoot" && HasDisplayedChild(element, "TH", "TD"),
        "THead" or "TBody" or "TFoot" => parent.Type == "Table" && HasDisplayedChild(element, "TR", "TR"),
        _ => false,
    };

    private bool HasDisplayedChild(Element element, string role, string otherRole)
    {
        if (!StackGuard.HasSufficientStack)
            return HasDisplayedChildOnNewStack(element, role, otherRole);

        foreach (var child in GetChildren(element))
        {
            if (child is not Element childElement)
                continue;

            var childRole = GetRole(childElement);
            if (childRole == role || childRole == otherRole ? IsDisplayed(childElement) : childRole == Transparent && HasDisplayedChild(childElement, role, otherRole))
                return true;
        }

        return false;
    }

    private bool HasDisplayedChildOnNewStack(Element element, string role, string otherRole) => StackGuard.RunOnNewStack(() => HasDisplayedChild(element, role, otherRole));

    private static bool IsDisplayed(Element element)
    {
        for (var style = element.NodeDocument.GetStyleEngine().GetStyle(element); style is not null; style = style.Parent)
        {
            if (style.GetComputedValue("display") == "none")
                return false;
        }

        return true;
    }

    /// <summary>Sets the language of a structure element, unless it inherits it: the elements between it and its parent in the structure can have their own.</summary>
    private void SetLanguage(PdfStructureElement structureElement, string? language)
    {
        if (language is not null && GetKids(structureElement) is var kids && !string.Equals(language, kids.Language, StringComparison.OrdinalIgnoreCase))
        {
            structureElement.Language = language;
            kids.Language = language;
        }
    }

    private void SetAttributes(Element element, string role, PdfStructureElement structureElement, bool isHidden = false)
    {
        switch (role)
        {
            case "Figure" or "Formula":
            {
                var ariaName = element.HasAttribute("aria-label") || element.HasAttribute("aria-labelledby") ? Accessibility.GetName(element) : null;
                var alternate = (string.IsNullOrWhiteSpace(ariaName) ? null : ariaName) ?? element.GetAttribute(role == "Formula" ? "alttext" : "alt") ?? GetSvgTitle(element) ?? element.GetAttribute("title") ?? (GetNestedRoot(element) is { } nestedRoot ? GetSvgTitle(nestedRoot) : null);
                if (!string.IsNullOrWhiteSpace(alternate))
                {
                    structureElement.AlternateDescription = alternate.Trim();
                }
                else if (role == "Formula" && GetText(element) is { Length: > 0 } text)
                {
                    structureElement.AlternateDescription = text;
                }

                break;
            }

            case "TH" or "TD":
            {
                if (role == "TH")
                {
                    structureElement.SetAttribute("Table", "Scope", PdfName.Create(GetHeaderScope(element)));
                }

                GetKids(structureElement).Span = new CellSpan(GetSpan(element, "rowspan", "aria-rowspan", minimum: 0, MaxRowSpan), GetSpan(element, "colspan", "aria-colspan", minimum: 1, MaxColumnSpan));
                break;
            }
        }

        if (isHidden || role is "Figure" or "Formula")
            return;

        // The alternate description replaces the content of the element for the readers: the name of a group is its title
        var label = element.GetAttribute("aria-label") is { Length: > 0 } ariaLabel ? ariaLabel : null;
        if (role is "Div" or "Sect" or "Art" or "BlockQuote" or "Table" or "THead" or "TBody" or "TFoot" or "TR" or "L" or "LI")
        {
            structureElement.Title = label ?? (element is HtmlIFrameElement && element.GetAttribute("title") is { Length: > 0 } title ? title : null);
        }
        else if (label is not null)
        {
            structureElement.AlternateDescription = label;
        }
    }

    /// <summary>
    /// The scope of a header cell (14.8.5.7): its role or its <c>scope</c> attribute, a column in the header of the table or in
    /// a row of headers, a row in a row that has data. An empty cell at the start of a row of headers (the corner of the
    /// table) is not data.
    /// </summary>
    private static string GetHeaderScope(Element element)
    {
        if (element.HasAttribute("role"))
        {
            switch (Accessibility.GetRole(element))
            {
                case "rowheader":
                    return "Row";

                case "columnheader":
                    return "Column";
            }
        }

        switch (element.GetAttribute("scope")?.ToLowerInvariant())
        {
            case "row" or "rowgroup":
                return "Row";

            case "col" or "colgroup":
                return "Column";
        }

        if (element.ParentElement?.ParentElement is { LocalName: "thead" })
            return "Column";

        for (var cell = element.NextElementSibling; cell is not null; cell = cell.NextElementSibling)
        {
            if (cell.LocalName is "td")
                return "Row";
        }

        for (var cell = element.PreviousElementSibling; cell is not null; cell = cell.PreviousElementSibling)
        {
            if (cell.LocalName is "td" && (cell.FirstElementChild is not null || !string.IsNullOrWhiteSpace(cell.TextContent)))
                return "Row";
        }

        return "Column";
    }

    /// <summary>The span of a cell of an HTML table, or of an element with the role of a cell.</summary>
    private static int GetSpan(Element element, string name, string ariaName, int minimum, int maximum)
    {
        var text = element.GetAttribute(element.LocalName is "td" or "th" ? name : ariaName);
        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= minimum ? Math.Min(value, maximum) : 1;
    }

    /// <summary>
    /// Sets the spans of the cells of a table, and completes its short rows with empty cells, so that the rows have the same
    /// number of columns: the spans of a document can go past the last row of a group and past the last column.
    /// </summary>
    private void CompleteTable(PdfStructureElement table)
    {
        // A table that has a header or a footer needs a body (14.8.4.3.4): they are the body of a table without any other group
        var groups = GetKids(table).Elements;
        if (!groups.Exists(element => element.Type is "TBody") && (groups.Find(element => element.Type is "THead") ?? groups.Find(element => element.Type is "TFoot")) is { } body)
        {
            body.Dictionary[StructureTypeName] = PdfName.Create("TBody");
        }

        // The column of each cell (https://html.spec.whatwg.org/multipage/tables.html#forming-a-table), in each group of rows
        var rows = new List<(PdfStructureElement Element, List<TableCell> Cells, int ColumnCount)>();
        var group = new List<PdfStructureElement>();
        foreach (var child in GetKids(table).Elements)
        {
            if (child.Type is "TR")
            {
                group.Add(child);
                continue;
            }

            AddGroup(group);
            group.Clear();
            if (child.Type is "THead" or "TBody" or "TFoot")
            {
                AddGroup(GetKids(child).Elements.FindAll(element => element.Type is "TR"));
            }
        }

        AddGroup(group);
        if (rows.Count == 0)
            return;

        // The columns no cell starts in are only the end of a span, unless every row has them
        var columnCount = rows.Max(row => row.ColumnCount);
        if (rows.Exists(row => row.ColumnCount != columnCount))
        {
            columnCount = rows.Max(row => row.Cells.Count == 0 ? 0 : row.Cells[^1].Column + 1);
        }

        var coveredRows = new int[columnCount];
        foreach (var (row, cells, _) in rows)
        {
            _interruptCheck?.Invoke();
            foreach (var cell in cells)
            {
                var columnSpan = Math.Min(cell.ColumnSpan, columnCount - cell.Column);
                SetSpans(cell.Element, cell.RowSpan, columnSpan);
                coveredRows.AsSpan(cell.Column, columnSpan).Fill(cell.RowSpan);
            }

            for (var column = 0; column < columnCount; column++)
            {
                var start = column;
                while (column < columnCount && coveredRows[column] == 0)
                {
                    column++;
                }

                if (column > start)
                {
                    var position = GetKids(row).Positions is [.., var last] ? (int)(last >> 32) : 0;
                    SetSpans(AddElement(row, "TD", position), rowSpan: 1, column - start);
                }
            }

            for (var column = 0; column < columnCount; column++)
            {
                coveredRows[column] = Math.Max(0, coveredRows[column] - 1);
            }
        }

        void AddGroup(List<PdfStructureElement> elements)
        {
            var covered = new List<int>();
            for (var i = 0; i < elements.Count; i++)
            {
                _interruptCheck?.Invoke();
                var cells = new List<TableCell>();
                var column = 0;
                foreach (var element in GetKids(elements[i]).Elements)
                {
                    if (GetKids(element).Span is not { } span)
                        continue;

                    while (column < covered.Count && covered[column] > 0)
                    {
                        column++;
                    }

                    // A row span of 0 is the rest of the group; the cells do not overlap the ones of the rows above
                    var rowSpan = span.Rows == 0 ? elements.Count - i : Math.Min(span.Rows, elements.Count - i);

                    // The table has the columns of the layout: the cells past the last one are in it
                    column = Math.Min(column, TableGridModel.MaxColumns - 1);
                    var start = column;
                    var end = Math.Min(start + span.Columns, TableGridModel.MaxColumns);
                    if (column < covered.Count && covered[column] > 0)
                    {
                        cells.Add(new TableCell(element, start, RowSpan: 1, ColumnSpan: 1));
                        column++;
                        continue;
                    }

                    for (; column < end && (column >= covered.Count || covered[column] <= 0); column++)
                    {
                        if (column >= covered.Count)
                        {
                            covered.Add(0);
                        }

                        covered[column] = rowSpan;
                    }

                    cells.Add(new TableCell(element, start, rowSpan, column - start));
                }

                rows.Add((elements[i], cells, covered.FindLastIndex(value => value > 0) + 1));
                for (var c = 0; c < covered.Count; c++)
                {
                    covered[c]--;
                }
            }
        }

        static void SetSpans(PdfStructureElement element, int rowSpan, int columnSpan)
        {
            if (rowSpan > 1)
            {
                element.SetAttribute("Table", "RowSpan", PdfInteger.Get(rowSpan));
            }

            if (columnSpan > 1)
            {
                element.SetAttribute("Table", "ColSpan", PdfInteger.Get(columnSpan));
            }
        }
    }

    private static string? GetSvgTitle(Element element)
    {
        if (!string.Equals(element.NamespaceUri, SvgNamespace, StringComparison.Ordinal))
            return null;

        foreach (var child in element.ChildNodes)
        {
            if (child is Element { LocalName: "title" } title)
                return title.TextContent;
        }

        return null;
    }

    /// <summary>
    /// Returns the standard structure type of an element (ISO 32000-1, 14.8.4), <see cref="Transparent"/> when its content
    /// belongs to its parent, <see cref="Hidden"/> when its content is an artifact, or <see cref="Root"/>.
    /// </summary>
    private string? GetRole(Element element)
    {
        var state = GetState(element);
        if (state.HasRole)
            return state.Role;

        // The role of an element depends on the ones of its ancestors: they are computed first, from the outermost one (their
        // depth comes from the document)
        if (GetParent(element) is { } parent && !GetState(parent).HasRole)
        {
            var ancestors = new Stack<Element>();
            for (Element? current = parent; current is not null && !GetState(current).HasRole; current = GetParent(current))
            {
                ancestors.Push(current);
            }

            while (ancestors.TryPop(out var ancestor))
            {
                GetState(ancestor).SetRole(ComputeRole(ancestor));
            }
        }

        state.SetRole(ComputeRole(element));
        return state.Role;
    }

    private string? ComputeRole(Element element)
    {
        if (element.GetAttribute("aria-hidden") is { } ariaHidden && ariaHidden.Equals("true", StringComparison.OrdinalIgnoreCase))
            return Hidden;

        var ns = element.NamespaceUri;
        var isHtml = string.Equals(ns, HtmlNamespace, StringComparison.Ordinal);
        if (isHtml && element.LocalName is "html" or "body")
            return element.OwnerDocument == _document ? Root : Transparent;

        // https://w3c.github.io/aria/#childrenArePresentational: an image has no other content than its alternate text
        var (parent, parentRole) = GetParentRole(element);
        if (parentRole == "Figure" && parent!.HasAttribute("role") && Accessibility.GetRole(parent) == "image")
            return IsLink(element) ? "Link" : Transparent;

        if (string.Equals(ns, SvgNamespace, StringComparison.Ordinal))
        {
            if (IsLink(element))
                return "Link";

            // The root of an SVG document is the content of the figure of the element that shows it (object, embed)
            return (element.ParentElement is { } svgParent && string.Equals(svgParent.NamespaceUri, SvgNamespace, StringComparison.Ordinal))
                || (element.HasAttribute("role") && Accessibility.GetRole(element) == "none")
                || (parentRole == "Figure" && GetNestedRoot(parent!) == element) ? Transparent : "Figure";
        }

        if (string.Equals(ns, MathMLNamespace, StringComparison.Ordinal))
            return element.ParentElement is { } mathParent && string.Equals(mathParent.NamespaceUri, MathMLNamespace, StringComparison.Ordinal) ? Transparent : "Formula";

        if (!isHtml)
            return Transparent;

        // The elements that have a place in another one are only valid there: the rows in a table, the items in a list. The
        // elements without meaning between them are skipped, and the cells of a layout table are only blocks.
        return GetHtmlRole(element) switch
        {
            "THead" or "TBody" or "TFoot" when parentRole is not "Table" => Transparent,
            "TR" when parentRole is not ("Table" or "THead" or "TBody" or "TFoot") => Transparent,
            "TH" or "TD" when parentRole is not "TR" => "Div",
            "LI" when parentRole is not "L" => "Div",
            "Caption" when element.LocalName is "caption" && parentRole is not "Table" => "Div",
            "RB" or "RT" or "RP" when parentRole is not "Ruby" || parent != GetParent(element) => Transparent,
            "Div" when parentRole is "Table" or "THead" or "TBody" or "TFoot" or "TR" or "L" => Transparent,
            Transparent when parentRole is not ("Table" or "THead" or "TBody" or "TFoot" or "TR" or "L" or "Ruby" or "Figure" or "Formula") && HasTextInOtherLanguage(element) => "Span",
            var role => role,
        };
    }

    /// <summary>Whether an element has a text of its own in another language than the one of its parent: the text needs a structure element that has the language (14.9.2).</summary>
    private bool HasTextInOtherLanguage(Element element)
    {
        if (element.GetAttribute("lang") is not { Length: > 0 } language)
            return false;

        var hasText = false;
        foreach (var child in GetChildren(element))
        {
            hasText |= child is Text && !string.IsNullOrWhiteSpace(child.TextContent);
        }

        if (!hasText)
            return false;

        for (var parent = GetParent(element); parent is not null; parent = GetParent(parent))
        {
            if (parent.GetAttribute("lang") is { Length: > 0 } parentLanguage)
                return !string.Equals(language, parentLanguage, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    /// <summary>Returns the nearest ancestor that has a role, and its role.</summary>
    private (Element? Element, string? Role) GetParentRole(Element element)
    {
        for (var parent = GetParent(element); parent is not null; parent = GetParent(parent))
        {
            if (GetRole(parent) is { } role)
                return (parent, role);
        }

        return default;
    }

    /// <summary>Returns the role of an HTML element whatever its parent: the one of its <c>role</c> attribute when it has an equivalent, else the one of its type.</summary>
    private static string? GetHtmlRole(Element element)
    {
        if (GetTableRole(element) is { } tableRole)
            return tableRole;

        if (element.HasAttribute("role"))
        {
            switch (Accessibility.GetRole(element))
            {
                case "none":
                    return element.LocalName is "img" ? Hidden : Transparent;

                case "heading":
                    return "H" + Math.Min(Accessibility.GetHeadingLevel(element), 6).ToString(System.Globalization.CultureInfo.InvariantCulture);

                case "paragraph":
                    return "P";

                case "list":
                    return "L";

                case "listitem":
                    return "LI";

                case "table" or "grid" or "treegrid":
                    return "Table";

                case "caption":
                    return "Caption";

                case "image":
                    return "Figure";

                case "math":
                    return "Formula";

                case "blockquote":
                    return "BlockQuote";

                case "code":
                    return "Code";

                case "article":
                    return "Art";

                case "region" or "navigation" or "main" or "complementary" or "banner" or "contentinfo" or "search" or "form":
                    return "Sect";
            }
        }

        return element.LocalName switch
        {
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => "H" + element.LocalName[1..],
            "p" or "pre" or "address" or "dt" or "dd" => "P",
            "ul" or "ol" or "menu" => "L",
            "li" => "LI",
            "table" => "Table",
            "caption" or "figcaption" => "Caption",
            "img" when element.GetAttribute("alt") is "" && !element.HasAttribute("aria-label") && !element.HasAttribute("aria-labelledby") => Hidden,
            "object" or "embed" when GetNestedRoot(element) is { } root && !string.Equals(root.NamespaceUri, SvgNamespace, StringComparison.Ordinal) => "Div",

            // https://html.spec.whatwg.org/multipage/canvas.html#the-canvas-element: without scripts, it is its fallback content
            "canvas" when !element.NodeDocument.ScriptingEnabled => Transparent,
            "object" when element is HtmlObjectElement { IsShowingFallbackContent: true } => Transparent,
            "img" or "canvas" or "video" or "object" or "embed" => "Figure",
            "blockquote" => "BlockQuote",
            "q" => "Quote",
            "code" or "kbd" or "samp" => "Code",
            "ruby" => "Ruby",
            "rb" => "RB",
            "rt" or "rtc" => "RT",
            "rp" => "RP",
            "a" when IsLink(element) => "Link",
            "article" => "Art",
            "section" or "nav" or "aside" or "header" or "footer" or "main" => "Sect",
            "div" or "figure" or "form" or "fieldset" or "dl" or "details" or "summary" or "iframe" or "frame" => "Div",
            "hr" => Hidden,
            _ => Transparent,
        };
    }

    /// <summary>Returns the role of a part of a table, or null for the other elements. A part of an HTML table stays one whatever its <c>role</c> attribute, so that the rows keep their columns.</summary>
    private static string? GetTableRole(Element element)
    {
        var role = element.HasAttribute("role") ? Accessibility.GetRole(element) : null;
        return element.LocalName switch
        {
            "thead" => "THead",
            "tbody" => "TBody",
            "tfoot" => "TFoot",
            "tr" => "TR",
            "th" => role is "cell" or "gridcell" ? "TD" : "TH",
            "td" => role is "rowheader" or "columnheader" ? "TH" : "TD",
            _ => role switch
            {
                "rowgroup" => "TBody",
                "row" => "TR",
                "rowheader" or "columnheader" => "TH",
                "cell" or "gridcell" => "TD",
                _ => null,
            },
        };
    }

    /// <summary>Whether an element is a link, of HTML or of SVG.</summary>
    private static bool IsLink(Element element) => string.Equals(element.LocalName, "a", StringComparison.Ordinal) && element.NamespaceUri is HtmlNamespace or SvgNamespace && GetHref(element) is not null;

    private static string? GetHref(Element element) => element.GetAttribute("href") ?? (string.Equals(element.NamespaceUri, SvgNamespace, StringComparison.Ordinal) ? element.GetAttributeNS(XLinkNamespace, "href") : null);

    /// <summary>
    /// Whether an item is content of its structure element: the text (not its emphasis marks, its shadows...) and the images,
    /// and every drawing of a figure. An image drawn by several items is content of a figure, else it is a background.
    /// </summary>
    private static bool IsContent(DisplayItem item, Node? imageSource, NodeInfo info) => item switch
    {
        _ when imageSource is not null => info.IsFigure,
        DrawGlyphsItem glyphs => !glyphs.IsDecoration,
        DrawImageItem => true,
        _ => info.IsFigure,
    };

    private NodeState GetState(Node node)
    {
        if (FindState(node) is not { } state)
        {
            state = new NodeState(node);
            _nodes.Add(state);
            _lastNode = state;
        }

        return state;
    }

    private NodeState? FindState(Node node)
    {
        if (_lastNode is { } last && ReferenceEquals(last.Key, node))
            return last;

        var state = _nodes.Find(node);
        if (state is not null)
        {
            _lastNode = state;
        }

        return state;
    }

    /// <summary>Returns what a node painted by an item belongs to, or null when the node is not in the document.</summary>
    private NodeInfo? GetInfo(Node node)
    {
        var state = GetState(node);
        if (state.HasInfo)
            return state.Info;

        var element = node as Element ?? GetParent(node);
        if (element is null || !IsShown(element.OwnerDocument))
        {
            state.SetInfo(null);
            return null;
        }

        // What an element belongs to depends on its parent: the ancestors not known yet are done first, from the outermost
        // one (their depth comes from the document). A text belongs to what its parent belongs to
        NodeInfo? info = null;
        for (var current = element; current is not null; current = GetParent(current))
        {
            if (GetState(current) is { HasInfo: true } known)
            {
                info = known.Info;
                break;
            }

            _ancestors.Add(current);
        }

        for (var i = _ancestors.Count - 1; i >= 0; i--)
        {
            info = CreateInfo(_ancestors[i], info);
            GetState(_ancestors[i]).SetInfo(info);
        }

        _ancestors.Clear();
        state.SetInfo(info);
        return info;
    }

    private NodeInfo CreateInfo(Element element, NodeInfo? parent)
    {
        var role = GetRole(element);

        // (the link of hidden content, e.g. an icon, can still be followed)
        var isHidden = role == Hidden || parent is { IsHidden: true };
        var link = IsLink(element) ? element : parent?.Link;
        if (role is null)
            return new NodeInfo(element, parent?.NearestStructureElement, link, parent is { IsFigure: true }, isHidden);

        // (the shapes of a link of an SVG image are its content)
        var isFigure = role is "Figure" or "Formula" || (role is "Link" && string.Equals(element.NamespaceUri, SvgNamespace, StringComparison.Ordinal));
        return new NodeInfo(element, element, link, isFigure, isHidden);
    }

    /// <summary>Calls a method with the destination of each element of the printed document that a fragment of a URL names (see <see cref="PdfPrintOptions.AnchorCallback"/>).</summary>
    public void ReportAnchors(Action<string, PdfDestination> callback, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        if (_document.DocumentElement is not { } root)
            return;

        // The ids come first, as in https://html.spec.whatwg.org/multipage/browsing-the-web.html#find-a-potential-indicated-element
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in Descendants(root))
        {
            Report(element, element.GetAttribute("id"));
        }

        foreach (var element in Descendants(root))
        {
            if (element is { LocalName: "a", NamespaceUri: "http://www.w3.org/1999/xhtml" })
            {
                Report(element, element.GetAttribute("name"));
            }
        }

        void Report(Element element, string? name)
        {
            if (!string.IsNullOrEmpty(name) && names.Add(name) && GetAnchorDestination(element, pages) is { } destination)
            {
                callback(name, destination);
            }
        }
    }

    /// <summary>
    /// Returns the destination of an element a link goes to: the first area it is painted in, or, for an element that paints
    /// nothing (an empty <c>a</c> or <c>span</c> element before a paragraph), the one of the content after it. Returns null
    /// when nothing is painted after it.
    /// </summary>
    private PdfDestination? GetAnchorDestination(Element element, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        if (GetDestination(element, pages) is { } destination)
            return destination;

        // The element may be on a page that is not printed: the content after it is not its place
        if (!_hasAllPages)
            return null;

        var root = element.GetRootNode();
        if (!_nextPaintedElements.TryGetValue(root, out var nextPaintedElements))
        {
            nextPaintedElements = GetNextPaintedElements(root);
            _nextPaintedElements.Add(root, nextPaintedElements);
        }

        return nextPaintedElements.TryGetValue(element, out var next) ? GetDestination(next, pages) : null;
    }

    /// <summary>Gets, for each element of a tree that is not painted, the element painted by the content after it, in one pass from the end of the tree.</summary>
    private Dictionary<Element, Element> GetNextPaintedElements(Node root)
    {
        var result = new Dictionary<Element, Element>(ReferenceEqualityComparer.Instance);
        var nodes = new List<Node>();
        for (var node = root; node is not null; node = GetNextNode(node, root))
        {
            nodes.Add(node);
        }

        Element? next = null;
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            switch (nodes[i])
            {
                case Element element when IsPainted(element):
                    next = element;
                    break;
                case Element element when next is not null:
                    result[element] = next;
                    break;
                case Text { ParentElement: { } parent } text when IsPainted(parent) && !string.IsNullOrWhiteSpace(text.Data):
                    // The text after an empty element of a paragraph is an area of the paragraph
                    next = parent;
                    break;
            }
        }

        return result;

        bool IsPainted(Element element) => FindState(element) is { FirstPage: >= 0 };

        static Node? GetNextNode(Node node, Node root)
        {
            if (node.FirstChild is { } child)
                return child;

            for (Node? current = node; current is not null && current != root; current = current.ParentNode)
            {
                if (current.NextSibling is { } sibling)
                    return sibling;
            }

            return null;
        }
    }

    /// <summary>Returns the destination of the first area an element is painted in, or null when it is not painted.</summary>
    private PdfDestination? GetDestination(Element element, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        if (FindState(element) is not { FirstPage: >= 0 } record)
            return null;

        var (page, size) = pages[record.FirstPage];
        var rect = PdfGeometry.ToPdfRectangle(record.FirstBounds, size.Height);
        return PdfDestination.Xyz(page, rect.Left, rect.Top);
    }

    private bool TryGetLinkTarget(Element link, string href, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages, out Uri? uri, out PdfDestination? destination)
    {
        uri = null;
        destination = null;
        if (GetAbsoluteUri(link.BaseUri) is not { } baseUri || !Uri.TryCreate(baseUri, href.Trim(), out var target))
            return false;

        if (target.Scheme is "javascript" or "data")
            return false;

        // A fragment of the document of the link, or of the printed document: a destination in the PDF document
        var document = IsDocument(link.NodeDocument) ? link.NodeDocument : _document;
        if (target.Fragment.Length > 1 && IsDocument(document))
        {
            var element = HtmlElementStates.GetIndicatedElement(document, target.Fragment[1..]);
            destination = element is null ? null : GetAnchorDestination(element, pages);
            return destination is not null;
        }

        uri = target;
        return true;

        // (a fragment alone is always one of the document of the link: the base URL of a srcdoc document is the one of its container)
        bool IsDocument(Document document)
            => (href.AsSpan().TrimStart().StartsWith('#') && document == link.NodeDocument)
                || (GetAbsoluteUri(document.DocumentUri) is { } documentUri && Uri.Compare(target, documentUri, UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.Unescaped, StringComparison.Ordinal) == 0);
    }

    /// <summary>Parses the base URI of a link or the URI of a document: the links of a document have the same ones.</summary>
    private Uri? GetAbsoluteUri(string text)
    {
        if (!_uris.TryGetValue(text, out var uri))
        {
            _ = Uri.TryCreate(text, UriKind.Absolute, out uri);
            _uris.Add(text, uri);
        }

        return uri;
    }

    /// <summary>Merges the areas of a link that are on the same line of a page: one link annotation per line.</summary>
    private static List<(int Page, PhysicalRect Rect)> MergeLines(List<(int Page, PhysicalRect Rect)> areas)
    {
        if (areas.Count <= 1)
            return areas;

        var result = new List<(int Page, PhysicalRect Rect)>();
        foreach (var (page, rect) in areas)
        {
            var merged = false;
            for (var i = 0; i < result.Count; i++)
            {
                var (otherPage, other) = result[i];
                if (otherPage != page)
                    continue;

                // On the same line: the vertical ranges overlap by half of the smaller one
                var overlap = Math.Min(rect.Bottom, other.Bottom) - Math.Max(rect.Top, other.Top);
                if (overlap >= Math.Min(rect.Height, other.Height) / 2)
                {
                    result[i] = (page, rect.Union(other));
                    merged = true;
                    break;
                }
            }

            if (!merged)
            {
                result.Add((page, rect));
            }
        }

        return result;
    }

    /// <summary>Returns the text of an element, with its white space collapsed.</summary>
    private static string GetText(Element element)
    {
        var text = element.TextContent ?? "";
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static IEnumerable<Element> Descendants(Element root)
    {
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            yield return element;
            for (var child = element.LastElementChild; child is not null; child = child.PreviousElementSibling)
            {
                stack.Push(child);
            }
        }
    }

    /// <summary>What a node belongs to: its element, the element of its structure element (null for an artifact), its link.</summary>
    private sealed record NodeInfo(Element Element, Element? NearestStructureElement, Element? Link, bool IsFigure, bool IsHidden)
    {
        /// <summary>The element whose structure element has the content, or null when the content is an artifact.</summary>
        public Element? StructureElement => IsHidden ? null : NearestStructureElement;
    }

    /// <summary>The spans of a cell: the number of rows (0 for the rest of the group) and of columns.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct CellSpan(int Rows, int Columns);

    /// <summary>A cell at its place in a table.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TableCell(PdfStructureElement Element, int Column, int RowSpan, int ColumnSpan);

    /// <summary>The content and the children of a structure element. The lists are created when they have an item: most elements are the cells of a table or the parts of a text.</summary>
    private sealed class Kids(PdfStructureElement element) : ReferenceTable<PdfStructureElement, Kids>.Entry(element)
    {
        private static readonly List<PdfStructureElement> NoElements = [];

        private List<PdfStructureElement>? _elements;

        /// <summary>The positions in the document of the entries of the <c>/K</c> array, in its order.</summary>
        public List<long>? Positions { get; private set; }

        /// <summary>The sorted positions of everything the element has in the document, known before the pages are written.</summary>
        public List<long>? Expected { get; private set; }

        /// <summary>The child elements, in the order of the document (see <see cref="AddElement"/>).</summary>
        public List<PdfStructureElement> Elements => _elements ?? NoElements;

        /// <summary>The language of the element, its own or the one it inherits.</summary>
        public string? Language { get; set; }

        /// <summary>The spans of a cell, as the document sets them.</summary>
        public CellSpan? Span { get; set; }

        public void AddPosition(long position) => (Positions ??= new(1)).Add(position);

        public void AddExpected(long position) => (Expected ??= new(1)).Add(position);

        public void AddElement(PdfStructureElement element) => (_elements ??= []).Add(element);
    }

    /// <summary>What is known of a node.</summary>
    private sealed class NodeState(Node node) : ReferenceTable<Node, NodeState>.Entry(node)
    {
        /// <summary>What the node belongs to, once <see cref="HasInfo"/> is true: null when it is not in the document.</summary>
        public NodeInfo? Info { get; private set; }

        /// <summary>Whether the node is the source of an item.</summary>
        public bool HasInfo { get; private set; }

        /// <summary>The role of an element, once <see cref="HasRole"/> is true.</summary>
        public string? Role { get; private set; }

        public bool HasRole { get; private set; }

        /// <summary>The page an element is painted on first, or -1.</summary>
        public int FirstPage { get; set; } = -1;

        public PhysicalRect FirstBounds { get; set; }

        /// <summary>Whether an element is the structure element of a content that is painted.</summary>
        public bool HasContent { get; set; }

        /// <summary>Whether the node itself paints content.</summary>
        public bool IsContentSource { get; set; }

        /// <summary>Whether an element, or one of its descendants, paints content: it is in the structure.</summary>
        public bool IsNeeded { get; set; }

        public List<(int Page, PhysicalRect Rect)>? LinkAreas { get; set; }

        /// <summary>The structure element of an element.</summary>
        public PdfStructureElement? StructureElement { get; set; }

        /// <summary>The part of the structure element that has the content of an element: the body of a list item.</summary>
        public PdfStructureElement? ContentElement { get; set; }

        /// <summary>The structure element of a node whose content belongs to a part of the structure element of its element: the base text of a <c>ruby</c>.</summary>
        public PdfStructureElement? NodeElement { get; set; }

        /// <summary>The position of the start of the node in the document.</summary>
        public int Start { get; set; }

        /// <summary>The position of the end of the node in the document.</summary>
        public int End { get; set; }

        public void SetInfo(NodeInfo? info)
        {
            Info = info;
            HasInfo = true;
        }

        public void SetRole(string? role)
        {
            Role = role;
            HasRole = true;
        }
    }
}
