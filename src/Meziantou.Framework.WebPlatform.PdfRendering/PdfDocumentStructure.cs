using System.Text;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Rendering;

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

    /// <summary>The role of an element that is not a structure element: its content belongs to its parent.</summary>
    private const string? Transparent = null;

    /// <summary>The role of an element whose content is an artifact (<c>aria-hidden</c>, a decorative image).</summary>
    private const string Hidden = "#hidden";

    /// <summary>The role of the root elements (<c>html</c>, <c>body</c>): the <c>Document</c> structure element.</summary>
    private const string Root = "#root";

    private static readonly PdfName KidsName = PdfName.Create("K");

    private readonly Document _document;
    private readonly Dictionary<Node, NodeInfo?> _nodes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Element, ElementRecord> _records = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Element, PdfStructureElement> _structureElements = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Element, PdfStructureElement> _contentElements = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Element, string?> _roles = new(ReferenceEqualityComparer.Instance);

    /// <summary>The structure element of the nodes whose content belongs to a part of the structure element of their element: the base text of a <c>ruby</c>.</summary>
    private readonly Dictionary<Node, PdfStructureElement> _nodeElements = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStructureElement, Kids> _kids = new(ReferenceEqualityComparer.Instance);

    /// <summary>The positions of the start and of the end of the nodes in the document (the nodes that paint content, and the structure elements).</summary>
    private readonly Dictionary<Node, (int Start, int End)> _positions = new(ReferenceEqualityComparer.Instance);

    /// <summary>The content painted, by its source: its offset in a text, whether it is after the content of an element.</summary>
    private readonly HashSet<(Node Source, int Offset, bool IsAfterContent)> _contents = [];

    /// <summary>The text painted before each ellipsis: the ellipsis is at its place.</summary>
    private readonly Dictionary<DisplayItem, DisplayItem> _ellipsisTexts = new(ReferenceEqualityComparer.Instance);
    private readonly List<Element> _links = [];
    private int _nextPosition;
    private DisplayItem? _lastContent;
    private PdfStructureElement? _root;

    public PdfDocumentStructure(Document document, bool tagged)
    {
        _document = document;
        IsTagged = tagged;
    }

    /// <summary>Whether the document is a tagged PDF.</summary>
    public bool IsTagged { get; }

    /// <summary>Records an item of a page: the element it paints, its area on the page (in the CSS px of the page).</summary>
    public void Record(int pageIndex, DisplayItem item, PhysicalRect? bounds)
    {
        if (item.Source is not { } source || GetInfo(source) is not { } info)
            return;

        if (bounds is { IsEmpty: false } rect)
        {
            // The first area each element (and its ancestors) is painted in
            for (Element? element = info.Element; element is not null; element = GetParent(element))
            {
                var record = GetRecord(element);
                if (record.FirstPage >= 0)
                    break;

                record.FirstPage = pageIndex;
                record.FirstBounds = rect;
            }

            if (info.Link is { } link && item is not DrawPaintItem)
            {
                var record = GetRecord(link);
                if (record.LinkAreas is null)
                {
                    record.LinkAreas = [];
                    _links.Add(link);
                }

                record.LinkAreas.Add((pageIndex, rect));
            }
        }

        if (info.StructureElement is { } structureElement && !item.IsRepeated && IsContent(item, info))
        {
            GetRecord(structureElement).HasContent = true;
            if (item is DrawGlyphsItem { IsEllipsis: true })
            {
                if (_lastContent is not null)
                {
                    _ellipsisTexts.Add(item, _lastContent);
                }
            }
            else
            {
                _contents.Add((source, GetOffset(item), item.IsAfterContent));
                _lastContent = item;
            }
        }
    }

    /// <summary>Builds the structure tree from the elements that paint content, in the order of the document.</summary>
    public void BuildTree(PdfDocument pdf)
    {
        if (!IsTagged || _document.DocumentElement is not { } documentElement)
            return;

        // An element is in the tree when it or one of its descendants paints content
        var needed = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        foreach (var (element, record) in _records)
        {
            if (!record.HasContent && record.LinkAreas is null)
                continue;

            for (Element? current = element; current is not null && needed.Add(current); current = GetParent(current))
            {
            }
        }

        _root = pdf.StructureTree.AddElement("Document");
        Build(documentElement, _root, needed, inheritedLanguage: documentElement.GetAttribute("lang"), contentElement: null);

        foreach (var (source, offset, isAfterContent) in _contents)
        {
            if (GetInfo(source)?.StructureElement is { } element && GetContentElement(source, element) is { } structureElement)
            {
                GetKids(structureElement).Expected.Add(GetPosition(source, offset, isAfterContent));
            }
        }

        foreach (var kids in _kids.Values)
        {
            kids.Expected.Sort();
        }
    }

    /// <summary>Returns the position in the document of the content an item paints.</summary>
    public long GetPosition(DisplayItem item)
    {
        item = _ellipsisTexts.GetValueOrDefault(item, item);
        return item.Source is { } source ? GetPosition(source, GetOffset(item), item.IsAfterContent) : 0;
    }

    /// <summary>Whether nothing of a structure element is between two positions of its content: its other content, its children.</summary>
    public bool IsContinuous(PdfStructureElement element, long position, long nextPosition)
    {
        if (nextPosition <= position)
            return nextPosition == position;

        var expected = GetKids(element).Expected;
        var index = expected.BinarySearch(position + 1);
        return (index >= 0 ? expected[index] : ~index < expected.Count ? expected[~index] : long.MaxValue) >= nextPosition;
    }

    /// <summary>Records the position of a marked-content sequence that was just added to a structure element.</summary>
    public void AddContent(PdfStructureElement element, long position) => GetKids(element).Positions.Add(position);

    /// <summary>Sorts the content and the children of the structure elements in the order of the document, once the pages are written.</summary>
    public void SortTree()
    {
        foreach (var (element, kids) in _kids)
        {
            var positions = kids.Positions;
            if (element.Dictionary[KidsName] is not PdfArray array || IsSorted(positions))
                continue;

            // The sort is stable: the parts of a text (its lines, its pages) stay in the order they are painted
            element.Dictionary[KidsName] = new PdfArray([.. Enumerable.Range(0, array.Count).OrderBy(index => positions[index]).Select(index => array[index])]);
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
    public PdfStructureElement? GetContentElement(DisplayItem item, out PdfArtifactType artifactType)
    {
        artifactType = item is DrawGlyphsItem ? PdfArtifactType.Pagination : PdfArtifactType.Background;
        if (item.Source is not { } source || GetInfo(source) is not { } info)
            return null;

        if (item.IsRepeated)
        {
            artifactType = PdfArtifactType.Pagination;
            return null;
        }

        artifactType = item is DrawLineItem or DrawGlyphsItem ? PdfArtifactType.Layout : PdfArtifactType.Background;
        if (info.StructureElement is not { } element || !IsContent(item, info))
            return null;

        return GetContentElement(source, element);
    }

    private PdfStructureElement? GetContentElement(Node source, Element element) => _nodeElements.GetValueOrDefault(source) ?? _contentElements.GetValueOrDefault(element) ?? _structureElements.GetValueOrDefault(element) ?? _root;

    private static int GetOffset(DisplayItem item) => item is DrawGlyphsItem glyphs ? glyphs.SourceOffset : 0;

    /// <summary>Returns the position of a content: the position of its node, then its offset in the text of the node.</summary>
    private long GetPosition(Node source, int offset, bool isAfterContent)
    {
        var (start, end) = _positions.GetValueOrDefault(source);
        return ToPosition(isAfterContent ? end : start) + offset;
    }

    private static long ToPosition(int nodePosition) => (long)nodePosition << 32;

    /// <summary>Returns the parent of a node in the flat tree, the tree that is painted.</summary>
    private static Element? GetParent(Node node) => HtmlElement.GetFlatTreeParent(node) as Element;

    private Kids GetKids(PdfStructureElement element)
    {
        if (!_kids.TryGetValue(element, out var kids))
        {
            kids = new Kids();
            _kids.Add(element, kids);
        }

        return kids;
    }

    /// <summary>Adds a child to a structure element, for an element that starts at a position of the document.</summary>
    private PdfStructureElement AddElement(PdfStructureElement parent, string role, int nodePosition)
    {
        var kids = GetKids(parent);
        kids.Positions.Add(ToPosition(nodePosition));
        kids.Expected.Add(ToPosition(nodePosition));
        return parent.AddElement(role);
    }

    /// <summary>Adds the link annotations of the links of the document.</summary>
    public void AddLinks(IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        foreach (var link in _links)
        {
            var areas = _records[link].LinkAreas!;
            var href = link.GetAttribute("href");
            if (href is null || !TryGetLinkTarget(link, href, pages, out var uri, out var destination))
                continue;

            var contents = GetText(link);
            if (contents.Length == 0)
            {
                contents = href;
            }

            _structureElements.TryGetValue(link, out var structureElement);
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
                        GetKids(parent).Positions.Add(long.MaxValue);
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
    /// <param name="needed">The elements that paint content, or that contain an element that does.</param>
    /// <param name="inheritedLanguage">The language of the parent.</param>
    /// <param name="contentElement">The structure element of the content that has no structure element of its own, when it is not the one of the nearest element that has one.</param>
    private void Build(Element element, PdfStructureElement parent, HashSet<Element> needed, string? inheritedLanguage, PdfStructureElement? contentElement)
    {
        var role = GetRole(element);
        var childParent = parent;
        var position = _nextPosition++;
        var language = element.GetAttribute("lang") is { Length: > 0 } lang ? lang : inheritedLanguage;
        if (role == Hidden)
        {
            // A hidden cell is empty: the cells after it stay in their column
            if (parent.Type == "TR" && GetTableRole(element) is { } cellRole and ("TH" or "TD") && IsDisplayed(element))
            {
                SetAttributes(element, cellRole, AddElement(parent, cellRole, position), isHidden: true);
            }

            return;
        }

        if (role == Root)
        {
            _structureElements[element] = parent;
        }
        else if (role is not null && (needed.Contains(element) || IsEmptyTablePart(element, role, parent)))
        {
            var structureElement = AddElement(parent, role, position);
            _structureElements[element] = structureElement;
            SetLanguage(structureElement, language, inheritedLanguage);
            SetAttributes(element, role, structureElement);
            childParent = structureElement;
            contentElement = null;
            if (role == "LI")
            {
                // The content of a list item is its body (14.8.4.3.3)
                childParent = AddElement(structureElement, "LBody", position);
                _contentElements[element] = childParent;
            }
            else if (role == "Ruby")
            {
                BuildRuby(element, parent, structureElement, needed, language, inheritedLanguage);
                _positions[element] = (position, _nextPosition++);
                return;
            }
        }
        else if (contentElement is not null)
        {
            _nodeElements[element] = contentElement;
        }

        foreach (var child in HtmlElement.GetFlatTreeChildren(element))
        {
            BuildNode(child, childParent, needed, language, contentElement);
        }

        _positions[element] = (position, _nextPosition++);
    }

    private void BuildNode(Node node, PdfStructureElement parent, HashSet<Element> needed, string? language, PdfStructureElement? contentElement)
    {
        if (node is Element element)
        {
            Build(element, parent, needed, language, contentElement);
        }
        else if (_nodes.ContainsKey(node))
        {
            _positions[node] = (_nextPosition, _nextPosition);
            _nextPosition++;
            if (contentElement is not null)
            {
                _nodeElements[node] = contentElement;
            }
        }
    }

    /// <summary>
    /// Builds the content of a <c>ruby</c> element (14.8.4.4.2): the base text is in a <c>RB</c> structure element, and each base
    /// text with its annotations in its own <c>Ruby</c> structure element.
    /// </summary>
    private void BuildRuby(Element element, PdfStructureElement parent, PdfStructureElement ruby, HashSet<Element> needed, string? language, string? inheritedLanguage)
    {
        PdfStructureElement? baseText = null;
        var isAnnotated = false;
        foreach (var child in HtmlElement.GetFlatTreeChildren(element))
        {
            var childRole = child is Element childElement ? GetRole(childElement) : null;
            if (childRole is "RT" or "RP" || !IsPainted(child, needed))
            {
                if (childRole is "RT" && needed.Contains((Element)child))
                {
                    isAnnotated = true;
                    baseText = null;
                }

                BuildNode(child, ruby, needed, language, contentElement: null);
                continue;
            }

            if (isAnnotated)
            {
                ruby = AddElement(parent, "Ruby", _nextPosition);
                SetLanguage(ruby, language, inheritedLanguage);
                isAnnotated = false;
            }

            if (childRole is "RB")
            {
                baseText = null;
                BuildNode(child, ruby, needed, language, contentElement: null);
                continue;
            }

            baseText ??= AddElement(ruby, "RB", _nextPosition);
            BuildNode(child, baseText, needed, language, baseText);
        }
    }

    /// <summary>Whether a node, or one of its descendants, is the source of something painted.</summary>
    private bool IsPainted(Node node, HashSet<Element> needed)
    {
        if (node is not Element element)
            return _nodes.ContainsKey(node) && !string.IsNullOrWhiteSpace(node.TextContent);

        if (needed.Contains(element) || _nodes.ContainsKey(element))
            return true;

        foreach (var child in HtmlElement.GetFlatTreeChildren(element))
        {
            if (IsPainted(child, needed))
                return true;
        }

        return false;
    }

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
        foreach (var child in HtmlElement.GetFlatTreeChildren(element))
        {
            if (child is not Element childElement)
                continue;

            var childRole = GetRole(childElement);
            if (childRole == role || childRole == otherRole ? IsDisplayed(childElement) : childRole == Transparent && HasDisplayedChild(childElement, role, otherRole))
                return true;
        }

        return false;
    }

    private static bool IsDisplayed(Element element)
    {
        for (var style = element.NodeDocument.GetStyleEngine().GetStyle(element); style is not null; style = style.Parent)
        {
            if (style.GetComputedValue("display") == "none")
                return false;
        }

        return true;
    }

    private static void SetLanguage(PdfStructureElement structureElement, string? language, string? inheritedLanguage)
    {
        if (language is not null && !string.Equals(language, inheritedLanguage, StringComparison.OrdinalIgnoreCase))
        {
            structureElement.Language = language;
        }
    }

    private void SetAttributes(Element element, string role, PdfStructureElement structureElement, bool isHidden = false)
    {
        switch (role)
        {
            case "Figure" or "Formula":
            {
                var ariaName = element.HasAttribute("aria-label") || element.HasAttribute("aria-labelledby") ? Accessibility.GetName(element) : null;
                var alternate = (string.IsNullOrWhiteSpace(ariaName) ? null : ariaName) ?? element.GetAttribute("alt") ?? GetSvgTitle(element) ?? element.GetAttribute("title");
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

                if (TryGetSpan(element, "rowspan", "aria-rowspan", out var rowSpan))
                {
                    structureElement.SetAttribute("Table", "RowSpan", PdfInteger.Get(rowSpan));
                }

                if (TryGetSpan(element, "colspan", "aria-colspan", out var colSpan))
                {
                    structureElement.SetAttribute("Table", "ColSpan", PdfInteger.Get(colSpan));
                }

                break;
            }
        }

        if (!isHidden && element.GetAttribute("aria-label") is { Length: > 0 } label && role is not ("Figure" or "Formula"))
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
    private static bool TryGetSpan(Element element, string name, string ariaName, out int value)
    {
        value = 0;
        var text = element.GetAttribute(element.LocalName is "td" or "th" ? name : ariaName);
        return text is not null && int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value > 1;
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
        if (!_roles.TryGetValue(element, out var role))
        {
            role = ComputeRole(element);
            _roles.Add(element, role);
        }

        return role;
    }

    private string? ComputeRole(Element element)
    {
        if (element.GetAttribute("aria-hidden") is { } ariaHidden && ariaHidden.Equals("true", StringComparison.OrdinalIgnoreCase))
            return Hidden;

        var ns = element.NamespaceUri;
        var isHtml = string.Equals(ns, HtmlNamespace, StringComparison.Ordinal);
        if (isHtml && element.LocalName is "html" or "body")
            return Root;

        // https://w3c.github.io/aria/#childrenArePresentational: an image has no other content than its alternate text
        var (parent, parentRole) = GetParentRole(element);
        if (parentRole == "Figure" && parent!.HasAttribute("role") && Accessibility.GetRole(parent) == "image")
            return isHtml && element.LocalName == "a" && element.HasAttribute("href") ? "Link" : Transparent;

        if (string.Equals(ns, SvgNamespace, StringComparison.Ordinal))
        {
            return (element.ParentElement is { } svgParent && string.Equals(svgParent.NamespaceUri, SvgNamespace, StringComparison.Ordinal))
                || (element.HasAttribute("role") && Accessibility.GetRole(element) == "none") ? Transparent : "Figure";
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
            var role => role,
        };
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
            "img" or "canvas" or "video" or "object" or "embed" => "Figure",
            "blockquote" => "BlockQuote",
            "q" => "Quote",
            "code" or "kbd" or "samp" => "Code",
            "ruby" => "Ruby",
            "rb" => "RB",
            "rt" or "rtc" => "RT",
            "rp" => "RP",
            "a" when element.HasAttribute("href") => "Link",
            "article" => "Art",
            "section" or "nav" or "aside" or "header" or "footer" or "main" => "Sect",
            "div" or "figure" or "form" or "fieldset" or "dl" or "details" or "summary" => "Div",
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

    /// <summary>Whether an item is content of its structure element: the text (not the emphasis marks) and the images, and every drawing of a figure.</summary>
    private static bool IsContent(DisplayItem item, NodeInfo info) => item is DrawGlyphsItem { DecorationText: null } or DrawImageItem || info.IsFigure;

    private ElementRecord GetRecord(Element element)
    {
        if (!_records.TryGetValue(element, out var record))
        {
            record = new ElementRecord();
            _records.Add(element, record);
        }

        return record;
    }

    /// <summary>Returns what a node painted by an item belongs to, or null when the node is not in the document.</summary>
    private NodeInfo? GetInfo(Node node)
    {
        if (_nodes.TryGetValue(node, out var info))
            return info;

        var element = node as Element ?? GetParent(node);
        if (element is null || element.OwnerDocument != _document)
        {
            info = null;
        }
        else
        {
            Element? structureElement = null;
            Element? link = null;
            var hidden = false;
            var isFigure = false;
            for (var current = element; current is not null; current = GetParent(current))
            {
                var role = GetRole(current);
                if (role == Hidden)
                {
                    hidden = true;
                    break;
                }

                if (structureElement is null && role is not null)
                {
                    structureElement = current;
                    isFigure = role is "Figure" or "Formula";
                }

                if (link is null && string.Equals(current.LocalName, "a", StringComparison.Ordinal) && current.HasAttribute("href") && string.Equals(current.NamespaceUri, HtmlNamespace, StringComparison.Ordinal))
                {
                    link = current;
                }
            }

            info = new NodeInfo(element, hidden ? null : structureElement, link, isFigure);
        }

        _nodes.Add(node, info);
        return info;
    }

    /// <summary>Returns the destination of the first area an element is painted in, or null when it is not painted.</summary>
    private PdfDestination? GetDestination(Element element, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages)
    {
        if (!_records.TryGetValue(element, out var record) || record.FirstPage < 0)
            return null;

        var (page, size) = pages[record.FirstPage];
        var rect = PdfGeometry.ToPdfRectangle(record.FirstBounds, size.Height);
        return PdfDestination.Xyz(page, rect.Left, rect.Top);
    }

    private bool TryGetLinkTarget(Element link, string href, IReadOnlyList<(PdfPage Page, PhysicalSize Size)> pages, out Uri? uri, out PdfDestination? destination)
    {
        uri = null;
        destination = null;
        if (!Uri.TryCreate(link.BaseUri, UriKind.Absolute, out var baseUri) || !Uri.TryCreate(baseUri, href.Trim(), out var target))
            return false;

        if (target.Scheme is "javascript" or "data")
            return false;

        // A fragment of the document: a destination in the PDF document
        if (target.Fragment.Length > 1 && Uri.TryCreate(_document.DocumentUri, UriKind.Absolute, out var documentUri) && Uri.Compare(target, documentUri, UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.Unescaped, StringComparison.Ordinal) == 0)
        {
            var id = Uri.UnescapeDataString(target.Fragment[1..]);
            var element = _document.GetElementById(id) ?? _document.QuerySelector("a[name=\"" + id.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"]");
            destination = element is null ? null : GetDestination(element, pages);
            return destination is not null;
        }

        uri = target;
        return true;
    }

    /// <summary>Merges the areas of a link that are on the same line of a page: one link annotation per line.</summary>
    private static List<(int Page, PhysicalRect Rect)> MergeLines(List<(int Page, PhysicalRect Rect)> areas)
    {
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
    private sealed record NodeInfo(Element Element, Element? StructureElement, Element? Link, bool IsFigure);

    /// <summary>The positions in the document of the content and of the children of a structure element.</summary>
    private sealed class Kids
    {
        /// <summary>The positions of the entries of the <c>/K</c> array, in its order.</summary>
        public List<long> Positions { get; } = [];

        /// <summary>The sorted positions of everything the element has in the document, known before the pages are written.</summary>
        public List<long> Expected { get; } = [];
    }

    private sealed class ElementRecord
    {
        public int FirstPage { get; set; } = -1;

        public PhysicalRect FirstBounds { get; set; }

        public bool HasContent { get; set; }

        public List<(int Page, PhysicalRect Rect)>? LinkAreas { get; set; }
    }
}
